using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Ledger;
using LabSoft.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Testcontainers.PostgreSql;

namespace LabSoft.Api.Tests;

public sealed class InventoryAndStudentPortalTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:18.7-bookworm")
        .WithDatabase("labsoft")
        .WithUsername("labsoft_owner")
        .WithPassword("labsoft_test_password")
        .Build();
    private readonly RSA rsa = RSA.Create(2048);
    private readonly Guid departmentId = Guid.CreateVersion7();
    private readonly Guid labAId = Guid.CreateVersion7();
    private readonly Guid labBId = Guid.CreateVersion7();
    private readonly Guid inchargeId = Guid.CreateVersion7();
    private readonly Guid instructorId = Guid.CreateVersion7();
    private readonly Guid outsiderStaffId = Guid.CreateVersion7();
    private readonly Guid studentAId = Guid.CreateVersion7();
    private readonly Guid studentBId = Guid.CreateVersion7();
    private readonly Guid itemAId = Guid.CreateVersion7();
    private readonly Guid itemBId = Guid.CreateVersion7();
    private readonly Guid assetAId = Guid.CreateVersion7();
    private readonly Guid assetBId = Guid.CreateVersion7();
    private readonly Guid issueAOpenId = Guid.CreateVersion7();
    private readonly Guid issueAClosedId = Guid.CreateVersion7();
    private readonly Guid issueBOpenId = Guid.CreateVersion7();

    private WebApplicationFactory<Program> factory = null!;
    private string ownerConnection = null!;

    public async Task InitializeAsync()
    {
        await postgres.StartAsync();
        ownerConnection = postgres.GetConnectionString();
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(ownerConnection)
            .UseSnakeCaseNamingConvention()
            .Options;

        await using (var db = new AppDbContext(dbOptions))
        {
            await db.Database.MigrateAsync();
            await db.Database.ExecuteSqlRawAsync("ALTER ROLE labsoft_app WITH PASSWORD 'labsoft_test_password'");

            db.Units.AddRange(
                new Unit { Code = "pcs", Label = "pieces", AllowsFraction = false },
                new Unit { Code = "m", Label = "metres", AllowsFraction = true });
            db.Departments.Add(new Department { Id = departmentId, Code = "ECE", Name = "Electronics" });
            db.Labs.AddRange(
                new Lab { Id = labAId, DepartmentId = departmentId, Code = "ECE-A", ShortCode = "EA", Name = "IoT Lab", Location = "Block A" },
                new Lab { Id = labBId, DepartmentId = departmentId, Code = "ECE-B", ShortCode = "EB", Name = "VLSI Lab", Location = "Block B" });
            db.LabSettings.Add(new LabSettings());
            db.StaffUsers.AddRange(
                new StaffUser { Id = inchargeId, Email = "incharge@chitkara.edu.in", FullName = "Lab Incharge" },
                new StaffUser { Id = instructorId, Email = "instructor@chitkara.edu.in", FullName = "Lab Instructor" },
                new StaffUser { Id = outsiderStaffId, Email = "outsider@chitkara.edu.in", FullName = "Outsider Staff" });
            db.StaffLabRoles.AddRange(
                new StaffLabRole { UserId = inchargeId, LabId = labAId, Role = LabRole.LabIncharge },
                new StaffLabRole { UserId = instructorId, LabId = labAId, Role = LabRole.LabInstructor },
                new StaffLabRole { UserId = outsiderStaffId, LabId = labBId, Role = LabRole.LabIncharge });

            db.Students.AddRange(
                new Student
                {
                    Id = studentAId,
                    RollNo = "2110000001",
                    Email = "student.a@chitkara.edu.in",
                    FullName = "Student A",
                    Program = "BE CSE",
                    Batch = "2026",
                    Semester = 5
                },
                new Student
                {
                    Id = studentBId,
                    RollNo = "2110000002",
                    Email = "student.b@chitkara.edu.in",
                    FullName = "Student B",
                    Program = "BE ECE",
                    Batch = "2026",
                    Semester = 5
                });

            var itemA = new Item
            {
                Id = itemAId,
                LabId = labAId,
                Sku = "EA-DSO-01",
                Name = "Oscilloscope A",
                Category = "Instruments",
                Kind = ItemKind.Returnable,
                Tracking = ItemTracking.Serialised,
                UnitCode = "pcs",
                AverageUnitCost = 45000.00m
            };
            var itemB = new Item
            {
                Id = itemBId,
                LabId = labBId,
                Sku = "EB-FPGA-01",
                Name = "FPGA Board B",
                Category = "Boards",
                Kind = ItemKind.Returnable,
                Tracking = ItemTracking.Serialised,
                UnitCode = "pcs",
                AverageUnitCost = 18500.00m
            };
            db.Items.AddRange(itemA, itemB);

            var assetA = new AssetUnit
            {
                Id = assetAId,
                ItemId = itemAId,
                LabId = labAId,
                AssetTag = "EA-DSO-0001",
                SerialNo = "SN-A1",
                Status = AssetUnitStatus.Issued,
                AcquisitionCost = 45000.00m
            };
            var assetB = new AssetUnit
            {
                Id = assetBId,
                ItemId = itemBId,
                LabId = labBId,
                AssetTag = "EB-FPGA-0001",
                SerialNo = "SN-B1",
                Status = AssetUnitStatus.Issued,
                AcquisitionCost = 18500.00m
            };
            db.AssetUnits.AddRange(assetA, assetB);

            var ledger = new LedgerWriter(db);
            await ledger.ApplyAsync(
                itemA,
                unit: null,
                StockAction.OpeningBalance,
                deltaTotal: 2m,
                deltaAvailable: 2m,
                "Seed",
                Guid.CreateVersion7(),
                departmentId,
                actorId: inchargeId,
                notes: "Initial stock");
            await ledger.ApplyAsync(
                itemA,
                assetA,
                StockAction.Issue,
                deltaTotal: 0m,
                deltaAvailable: -1m,
                "Issue",
                issueAOpenId,
                departmentId,
                actorId: inchargeId,
                notes: "Issued to Student A");
            await ledger.ApplyAsync(
                itemB,
                unit: null,
                StockAction.OpeningBalance,
                deltaTotal: 1m,
                deltaAvailable: 1m,
                "Seed",
                Guid.CreateVersion7(),
                departmentId,
                actorId: outsiderStaffId,
                notes: "Initial stock B");
            await ledger.ApplyAsync(
                itemB,
                assetB,
                StockAction.Issue,
                deltaTotal: 0m,
                deltaAvailable: -1m,
                "Issue",
                issueBOpenId,
                departmentId,
                actorId: outsiderStaffId,
                notes: "Issued to Student B");

            var now = DateTime.UtcNow;
            db.Issues.AddRange(
                new Issue
                {
                    Id = issueAOpenId,
                    LabId = labAId,
                    DepartmentId = departmentId,
                    StudentId = studentAId,
                    IssueType = IssueType.Hourly,
                    Status = IssueStatus.Issued,
                    IdentificationMethod = IdentificationMethod.RollNoTyped,
                    IssuedBy = inchargeId,
                    IssuedAt = now.AddMinutes(-30),
                    DueAt = now.AddMinutes(90),
                    Purpose = "Lab experiment A"
                },
                new Issue
                {
                    Id = issueAClosedId,
                    LabId = labAId,
                    DepartmentId = departmentId,
                    StudentId = studentAId,
                    IssueType = IssueType.Hourly,
                    Status = IssueStatus.Closed,
                    IdentificationMethod = IdentificationMethod.RollNoTyped,
                    IssuedBy = inchargeId,
                    IssuedAt = now.AddDays(-2),
                    DueAt = now.AddDays(-2).AddHours(2),
                    ClosedAt = now.AddDays(-2).AddHours(1),
                    Purpose = "Completed experiment A"
                },
                new Issue
                {
                    Id = issueBOpenId,
                    LabId = labBId,
                    DepartmentId = departmentId,
                    StudentId = studentBId,
                    IssueType = IssueType.Days,
                    Status = IssueStatus.Issued,
                    IdentificationMethod = IdentificationMethod.IdCardScan,
                    IssuedBy = outsiderStaffId,
                    IssuedAt = now.AddHours(-3),
                    DueAt = now.AddDays(5),
                    Purpose = "Secret project B"
                });

            db.IssueLines.AddRange(
                new IssueLine
                {
                    LabId = labAId,
                    IssueId = issueAOpenId,
                    ItemId = itemAId,
                    AssetUnitId = assetAId,
                    QuantityIssued = 1m,
                    LineStatus = IssueLineStatus.Open
                },
                new IssueLine
                {
                    LabId = labAId,
                    IssueId = issueAClosedId,
                    ItemId = itemAId,
                    QuantityIssued = 1m,
                    QuantityReturned = 1m,
                    LineStatus = IssueLineStatus.Closed
                },
                new IssueLine
                {
                    LabId = labBId,
                    IssueId = issueBOpenId,
                    ItemId = itemBId,
                    AssetUnitId = assetBId,
                    QuantityIssued = 1m,
                    LineStatus = IssueLineStatus.Open
                });

            await db.SaveChangesAsync();
        }

        var applicationConnection = new NpgsqlConnectionStringBuilder(ownerConnection)
        {
            Username = "labsoft_app",
            Password = "labsoft_test_password"
        }.ConnectionString;
        var configuration = new OpenIdConnectConfiguration();
        configuration.SigningKeys.Add(new RsaSecurityKey(rsa) { KeyId = "test-key" });

        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Db"] = applicationConnection,
                ["Google:ClientIds:0"] = "web-client",
                ["Authentication:GoogleHostedDomain"] = "chitkara.edu.in"
            }));
            builder.ConfigureServices(services =>
            {
                services.Remove(services.Single(descriptor => descriptor.ImplementationType == typeof(LabSoft.WebApi.OutboxScheduler)));
                services.RemoveAll<IConfigurationManager<OpenIdConnectConfiguration>>();
                services.AddSingleton<IConfigurationManager<OpenIdConnectConfiguration>>(new TestDiscovery(configuration));
            });
        });
    }

    public async Task DisposeAsync()
    {
        await factory.DisposeAsync();
        rsa.Dispose();
        await postgres.DisposeAsync();
    }

    [Fact]
    public async Task FastTextSearchEscapesWildcardsLimitsStudentResultsAndUsesTrigramIndexes()
    {
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(ownerConnection)
            .UseSnakeCaseNamingConvention()
            .Options;
        var specialItemId = Guid.CreateVersion7();
        await using (var db = new AppDbContext(dbOptions))
        {
            db.Items.AddRange(
                new Item
                {
                    Id = specialItemId,
                    LabId = labAId,
                    Sku = "EA-%_SPECIAL",
                    Name = "Probe %_Case",
                    Category = "Test",
                    Kind = ItemKind.Returnable,
                    Tracking = ItemTracking.Bulk,
                    UnitCode = "pcs"
                },
                new Item
                {
                    LabId = labAId,
                    Sku = "EA-AB-DECOY",
                    Name = "Probe AB Case",
                    Category = "Test",
                    Kind = ItemKind.Returnable,
                    Tracking = ItemTracking.Bulk,
                    UnitCode = "pcs"
                });
            db.Students.AddRange(Enumerable.Range(0, 22).Select(index => new Student
            {
                Id = Guid.CreateVersion7(),
                RollNo = (3_000_000_000L + index).ToString(),
                Email = $"search.target.{index:D2}@chitkara.edu.in",
                FullName = $"Search Target {index:D2}",
                Program = "BE CSE",
                Batch = "2026",
                Semester = 5
            }));
            db.Students.Add(new Student
            {
                RollNo = "3999999999",
                Email = "inactive.search.target@chitkara.edu.in",
                FullName = "Inactive Search Target",
                Program = "BE CSE",
                Batch = "2026",
                Semester = 5,
                IsActive = false
            });
            await db.SaveChangesAsync();
        }

        using var incharge = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(incharge, IssueToken("incharge@chitkara.edu.in", "sub-incharge"))).StatusCode);

        var caseInsensitiveItems = await incharge.GetFromJsonAsync<JsonElement>(
            $"/api/labs/{labAId}/items?search={Uri.EscapeDataString("oscilloscope")}");
        Assert.Contains(caseInsensitiveItems.EnumerateArray(),
            item => item.GetProperty("id").GetGuid() == itemAId);

        var literalWildcards = await incharge.GetFromJsonAsync<JsonElement>(
            $"/api/labs/{labAId}/items?search={Uri.EscapeDataString("%_")}");
        var literalWildcardItem = Assert.Single(literalWildcards.EnumerateArray());
        Assert.Equal(specialItemId, literalWildcardItem.GetProperty("id").GetGuid());

        var students = await incharge.GetFromJsonAsync<JsonElement>(
            $"/api/students/search?q={Uri.EscapeDataString("  SEARCH TARGET  ")}");
        Assert.Equal(20, students.GetArrayLength());
        Assert.Equal("Search Target 00", students[0].GetProperty("fullName").GetString());
        Assert.Equal("Search Target 19", students[19].GetProperty("fullName").GetString());
        Assert.False(students[0].TryGetProperty("email", out _));
        Assert.False(students[0].TryGetProperty("phone", out _));
        var inactiveStudents = await incharge.GetFromJsonAsync<JsonElement>(
            "/api/students/search?q=inactive");
        Assert.Empty(inactiveStudents.EnumerateArray());

        var rollPrefix = await incharge.GetFromJsonAsync<JsonElement>(
            "/api/students/search?q=30000000");
        Assert.Equal(20, rollPrefix.GetArrayLength());
        Assert.StartsWith("30000000", rollPrefix[0].GetProperty("rollNo").GetString());
        Assert.Equal(HttpStatusCode.BadRequest,
            (await incharge.GetAsync("/api/students/search?q=ab")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await incharge.GetAsync($"/api/students/search?q={new string('a', 101)}")).StatusCode);

        using var student = CreateClient();
        Assert.Equal(HttpStatusCode.OK,
            (await Login(student, IssueToken("student.a@chitkara.edu.in", "sub-student-a"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await student.GetAsync("/api/students/search?q=student")).StatusCode);

        await using var connection = new NpgsqlConnection(ownerConnection);
        await connection.OpenAsync();
        await using (var setSeqScan = new NpgsqlCommand("SET enable_seqscan = off", connection))
        {
            await setSeqScan.ExecuteNonQueryAsync();
        }
        await using (var analyze = new NpgsqlCommand("ANALYZE items; ANALYZE students;", connection))
        {
            await analyze.ExecuteNonQueryAsync();
        }

        var itemPlan = await ExplainAsync(connection, """
            EXPLAIN SELECT id FROM items
            WHERE name ILIKE '%oscilloscope%' ESCAPE '\' OR sku ILIKE '%oscilloscope%' ESCAPE '\'
            """);
        Assert.Contains("ix_items_name_trgm", itemPlan, StringComparison.Ordinal);

        var studentPlan = await ExplainAsync(connection, """
            EXPLAIN SELECT id FROM students WHERE full_name ILIKE '%search target%' ESCAPE '\'
            """);
        Assert.Contains("ix_students_full_name_trgm", studentPlan, StringComparison.Ordinal);

        var rollPlan = await ExplainAsync(connection, """
            EXPLAIN SELECT id FROM students WHERE roll_no LIKE '30000000%'
            """);
        Assert.Contains("Index Cond", rollPlan, StringComparison.Ordinal);
        Assert.Contains("roll_no", rollPlan, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnitsLedgerAndAssets_ReturnDataRespectCostsAndHideUnreadableLabs()
    {
        using var incharge = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(incharge, IssueToken("incharge@chitkara.edu.in", "sub-incharge"))).StatusCode);

        using var instructor = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(instructor, IssueToken("instructor@chitkara.edu.in", "sub-instructor"))).StatusCode);

        using var outsider = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(outsider, IssueToken("outsider@chitkara.edu.in", "sub-outsider"))).StatusCode);

        using var student = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(student, IssueToken("student.a@chitkara.edu.in", "sub-student-a"))).StatusCode);

        var units = await incharge.GetFromJsonAsync<JsonElement>("/api/units");
        Assert.Equal(2, units.GetArrayLength());
        Assert.Equal("m", units[0].GetProperty("code").GetString());
        Assert.True(units[0].GetProperty("allowsFraction").GetBoolean());

        var ledger = await incharge.GetFromJsonAsync<JsonElement>($"/api/labs/{labAId}/items/{itemAId}/ledger");
        Assert.Equal(2, ledger.GetArrayLength());
        Assert.Equal("Issue", ledger[0].GetProperty("action").GetString());
        Assert.Equal("EA-DSO-0001", ledger[0].GetProperty("assetTag").GetString());
        Assert.Equal("Lab Incharge", ledger[0].GetProperty("actorName").GetString());
        Assert.Equal(-1m, ledger[0].GetProperty("deltaAvailable").GetDecimal());
        Assert.Equal("OpeningBalance", ledger[1].GetProperty("action").GetString());
        Assert.Equal(2m, ledger[1].GetProperty("totalAfter").GetDecimal());

        var inchargeAssets = await incharge.GetFromJsonAsync<JsonElement>($"/api/labs/{labAId}/items/{itemAId}/assets");
        var assetRow = Assert.Single(inchargeAssets.EnumerateArray());
        Assert.Equal("EA-DSO-0001", assetRow.GetProperty("assetTag").GetString());
        Assert.Equal(45000.00m, assetRow.GetProperty("acquisitionCost").GetDecimal());

        var instructorAssets = await instructor.GetFromJsonAsync<JsonElement>($"/api/labs/{labAId}/items/{itemAId}/assets");
        var instructorAssetRow = Assert.Single(instructorAssets.EnumerateArray());
        Assert.False(instructorAssetRow.TryGetProperty("acquisitionCost", out _));

        // Staff who cannot read lab A must get 404 (not 403), matching the scan route.
        Assert.Equal(HttpStatusCode.NotFound,
            (await outsider.GetAsync($"/api/labs/{labAId}/items/{itemAId}/ledger")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await outsider.GetAsync($"/api/labs/{labAId}/items/{itemAId}/assets")).StatusCode);

        // Students must get 403 on every staff API.
        Assert.Equal(HttpStatusCode.Forbidden, (await student.GetAsync("/api/units")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await student.GetAsync($"/api/labs/{labAId}/items")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await student.GetAsync($"/api/labs/{labAId}/items/{itemAId}/ledger")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await student.GetAsync($"/api/labs/{labAId}/items/{itemAId}/assets")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await student.GetAsync($"/api/labs/{labAId}/locations")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await student.GetAsync("/api/departments")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await student.GetAsync("/api/students/lookup?roll=2110000001")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Mutate(student, HttpMethod.Post, $"/api/labs/{labAId}/items", new
        {
            sku = "FORBIDDEN",
            name = "Forbidden",
            category = "Test",
            kind = "Consumable",
            tracking = "Bulk",
            unitCode = "pcs",
            minThreshold = 0m
        })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Mutate(student, HttpMethod.Post, $"/api/labs/{labAId}/locations", new
        {
            level = "Almirah",
            code = "FORBIDDEN-ALM"
        })).StatusCode);
    }

    [Fact]
    public async Task StudentIssues_IsolatesByStudentExcludesCostAndEnforcesPostgresRls()
    {
        using var studentA = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(studentA, IssueToken("student.a@chitkara.edu.in", "sub-student-a"))).StatusCode);

        using var incharge = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(incharge, IssueToken("incharge@chitkara.edu.in", "sub-incharge"))).StatusCode);

        // Staff cannot call student portal issues endpoint.
        Assert.Equal(HttpStatusCode.Forbidden, (await incharge.GetAsync("/api/students/me/issues")).StatusCode);

        var allIssues = await studentA.GetFromJsonAsync<JsonElement>("/api/students/me/issues");
        Assert.Equal(2, allIssues.GetArrayLength());

        var rawJson = await studentA.GetStringAsync("/api/students/me/issues");
        Assert.DoesNotContain("Secret project B", rawJson, StringComparison.Ordinal);
        Assert.DoesNotContain("EB-FPGA-01", rawJson, StringComparison.Ordinal);
        Assert.DoesNotContain("EB-FPGA-0001", rawJson, StringComparison.Ordinal);
        Assert.DoesNotContain("averageUnitCost", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("avgUnitCost", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("acquisitionCost", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("unitCost", rawJson, StringComparison.OrdinalIgnoreCase);

        var openIssues = await studentA.GetFromJsonAsync<JsonElement>("/api/students/me/issues?status=open");
        var openIssue = Assert.Single(openIssues.EnumerateArray());
        Assert.Equal(issueAOpenId, openIssue.GetProperty("id").GetGuid());
        Assert.Equal("IoT Lab", openIssue.GetProperty("labName").GetString());
        var openLine = Assert.Single(openIssue.GetProperty("lines").EnumerateArray());
        Assert.Equal("EA-DSO-01", openLine.GetProperty("itemSku").GetString());
        Assert.Equal("EA-DSO-0001", openLine.GetProperty("assetTag").GetString());

        var historyIssues = await studentA.GetFromJsonAsync<JsonElement>("/api/students/me/issues?status=history");
        var historyIssue = Assert.Single(historyIssues.EnumerateArray());
        Assert.Equal(issueAClosedId, historyIssue.GetProperty("id").GetGuid());

        Assert.Equal(HttpStatusCode.BadRequest, (await studentA.GetAsync("/api/students/me/issues?status=notastatus")).StatusCode);

        // Verify PostgreSQL RLS directly as labsoft_app with only app.student_id = studentAId.
        var appConnection = new NpgsqlConnectionStringBuilder(ownerConnection)
        {
            Username = "labsoft_app",
            Password = "labsoft_test_password"
        }.ConnectionString;

        await using var conn = new NpgsqlConnection(appConnection);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await ExecuteAsync(conn, tx, "SELECT set_config('app.bypass_rls', 'off', true)");
        await ExecuteAsync(conn, tx, "SELECT set_config('app.lab_ids', '', true)");
        await ExecuteAsync(conn, tx, "SELECT set_config('app.student_id', @sid, true)", ("sid", studentAId.ToString()));

        Assert.Equal(2L, await ScalarAsync<long>(conn, tx, "SELECT count(*) FROM issues"));
        Assert.Equal(0L, await ScalarAsync<long>(conn, tx, "SELECT count(*) FROM issues WHERE student_id = @other", ("other", studentBId)));
        Assert.Equal(2L, await ScalarAsync<long>(conn, tx, "SELECT count(*) FROM issue_lines"));
        Assert.Equal(0L, await ScalarAsync<long>(conn, tx, "SELECT count(*) FROM issue_lines WHERE issue_id = @other", ("other", issueBOpenId)));
        Assert.Equal(1L, await ScalarAsync<long>(conn, tx, "SELECT count(*) FROM items"));
        Assert.Equal(0L, await ScalarAsync<long>(conn, tx, "SELECT count(*) FROM items WHERE id = @other", ("other", itemBId)));
        Assert.Equal(1L, await ScalarAsync<long>(conn, tx, "SELECT count(*) FROM asset_units"));
        Assert.Equal(0L, await ScalarAsync<long>(conn, tx, "SELECT count(*) FROM asset_units WHERE id = @other", ("other", assetBId)));

        // Student RLS must never permit mutations (DELETE matches 0 rows because lab_scope requires lab_ids/bypass).
        await using var deleteCmd = new NpgsqlCommand("DELETE FROM issues WHERE id = @id", conn, tx);
        deleteCmd.Parameters.AddWithValue("id", issueAOpenId);
        Assert.Equal(0, await deleteCmd.ExecuteNonQueryAsync());
    }

    private static async Task ExecuteAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, params (string Name, object Value)[] parameters)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value);
        }

        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, params (string Name, object Value)[] parameters)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value);
        }

        return (T)(await cmd.ExecuteScalarAsync())!;
    }

    private static async Task<string> ExplainAsync(
        NpgsqlConnection connection,
        string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);

        var plan = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            plan.Add(reader.GetString(0));
        }

        return string.Join(Environment.NewLine, plan);
    }

    private static async Task<HttpResponseMessage> Mutate(HttpClient client, HttpMethod method, string path, object? body = null)
    {
        var antiforgery = await client.GetFromJsonAsync<AntiforgeryResponse>("/api/antiforgery");
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("X-CSRF-TOKEN", antiforgery!.RequestToken);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return await client.SendAsync(request);
    }

    private HttpClient CreateClient() => factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false,
        HandleCookies = true
    });

    private Task<HttpResponseMessage> Login(HttpClient client, string token) =>
        client.PostAsJsonAsync("/api/auth/google", new { idToken = token });

    private string IssueToken(string email, string subject)
    {
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = "https://accounts.google.com",
            Audience = "web-client",
            IssuedAt = DateTime.UtcNow.AddMinutes(-2),
            NotBefore = DateTime.UtcNow.AddMinutes(-2),
            Expires = DateTime.UtcNow.AddMinutes(10),
            Subject = new ClaimsIdentity([
                new Claim("sub", subject),
                new Claim("email", email),
                new Claim("hd", "chitkara.edu.in"),
                new Claim("email_verified", "true", ClaimValueTypes.Boolean)
            ]),
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(rsa) { KeyId = "test-key" }, SecurityAlgorithms.RsaSha256)
        };
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    private sealed record AntiforgeryResponse(string RequestToken);

    private sealed class TestDiscovery(OpenIdConnectConfiguration configuration) : IConfigurationManager<OpenIdConnectConfiguration>
    {
        public Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel) => Task.FromResult(configuration);
        public void RequestRefresh() { }
    }
}
