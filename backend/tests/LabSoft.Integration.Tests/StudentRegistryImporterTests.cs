using System.Text;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using LabSoft.Infrastructure.Registry;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;

namespace LabSoft.Integration.Tests;

public sealed class StudentRegistryImporterTests
{
    [Fact]
    public async Task Import_UpsertsByRollNumberAndDeactivatesMissingStudents()
    {
        await using var postgres = await StartPostgresAsync();
        await using var db = CreateDbContext(postgres.GetConnectionString());
        await db.Database.MigrateAsync();

        var existingId = Guid.CreateVersion7();
        var missingId = Guid.CreateVersion7();
        db.Students.AddRange(
            new Student
            {
                Id = existingId,
                RollNo = "2110999001",
                Email = "old-address@chitkara.edu.in",
                GoogleSub = "existing-google-sub",
                FullName = "Old Name",
                Program = "Old Program",
                Batch = "2024",
                Semester = 2,
                Phone = "+919876543210",
                NotifyPrefs = System.Text.Json.JsonDocument.Parse("""{"email":false}""")
            },
            new Student
            {
                Id = missingId,
                RollNo = "2110999002",
                Email = "missing@chitkara.edu.in",
                FullName = "Missing Student",
                Program = "Program",
                Batch = "2024"
            });
        await db.SaveChangesAsync();

        await using var csv = Csv(
            "roll_no,email,full_name,program,batch,semester\n" +
            "2110999001,updated@chitkara.edu.in,Updated Name,New Program,2026,6\n" +
            "2110999003,new@chitkara.edu.in,New Student,New Program,2027,\n");

        var result = await new StudentRegistryImporter(db).ImportAsync(csv);

        Assert.Equal(new StudentRegistryImportResult(1, 1, 1), result);
        var updated = await db.Students.AsNoTracking().SingleAsync(student => student.Id == existingId);
        Assert.Equal("updated@chitkara.edu.in", updated.Email);
        Assert.Equal("Updated Name", updated.FullName);
        Assert.Equal("New Program", updated.Program);
        Assert.Equal("2026", updated.Batch);
        Assert.Equal(6, updated.Semester);
        Assert.True(updated.IsActive);
        Assert.NotNull(updated.RegistrySyncedAt);
        Assert.Equal("existing-google-sub", updated.GoogleSub);
        Assert.Equal("+919876543210", updated.Phone);
        Assert.False(updated.NotifyPrefs.RootElement.GetProperty("email").GetBoolean());

        var added = await db.Students.AsNoTracking().SingleAsync(student => student.RollNo == "2110999003");
        Assert.Equal("new@chitkara.edu.in", added.Email);
        Assert.Null(added.Semester);
        Assert.True(added.IsActive);
        Assert.NotNull(added.RegistrySyncedAt);
        Assert.False((await db.Students.AsNoTracking().SingleAsync(student => student.Id == missingId)).IsActive);
    }

    [Fact]
    public async Task InvalidImport_DoesNotDeactivateExistingStudents()
    {
        await using var postgres = await StartPostgresAsync();
        await using var db = CreateDbContext(postgres.GetConnectionString());
        await db.Database.MigrateAsync();
        var student = new Student
        {
            RollNo = "2110999001",
            Email = "existing@chitkara.edu.in",
            FullName = "Existing Student",
            Program = "Program",
            Batch = "2026"
        };
        db.Students.Add(student);
        await db.SaveChangesAsync();

        await using var csv = Csv(
            "roll_no,email,full_name,program,batch,semester\n" +
            "2110999002,new@chitkara.edu.in,New Student,Program,2026,1\n" +
            "2110999002,duplicate@chitkara.edu.in,Duplicate Student,Program,2026,1\n");

        await Assert.ThrowsAsync<StudentRegistryImportException>(
            () => new StudentRegistryImporter(db).ImportAsync(csv));

        Assert.True(await db.Students.AsNoTracking().AnyAsync(record => record.Id == student.Id && record.IsActive));
        Assert.Equal(1, await db.Students.CountAsync());
    }

    private static async Task<PostgreSqlContainer> StartPostgresAsync()
    {
        var postgres = new PostgreSqlBuilder("postgres:18.7-bookworm")
            .WithDatabase("labsoft")
            .WithUsername("labsoft_owner")
            .WithPassword("labsoft_test_password")
            .Build();
        await postgres.StartAsync();
        return postgres;
    }

    private static AppDbContext CreateDbContext(string connectionString) =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention()
            .Options);

    private static MemoryStream Csv(string contents) =>
        new(Encoding.UTF8.GetBytes(contents));
}
