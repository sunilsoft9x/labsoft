using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Authorization;
using LabSoft.Infrastructure.Persistence;
using LabSoft.WebApi.Authentication;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;

namespace LabSoft.Integration.Tests;

public sealed class PermissionServiceTests(PermissionDatabaseFixture fixture) : IClassFixture<PermissionDatabaseFixture>
{
    private static readonly (Perm Permission, PermissionMode SuperAdmin, PermissionMode DepartmentHead,
        PermissionMode Incharge, PermissionMode Instructor, PermissionMode Attendant)[] Matrix =
    [
        (Perm.DepartmentsManage, PermissionMode.Full, PermissionMode.None, PermissionMode.None, PermissionMode.None, PermissionMode.None),
        (Perm.LabsManage, PermissionMode.Full, PermissionMode.Full, PermissionMode.None, PermissionMode.None, PermissionMode.None),
        (Perm.StaffManage, PermissionMode.Full, PermissionMode.Full, PermissionMode.Full, PermissionMode.None, PermissionMode.None),
        (Perm.TransferApprove, PermissionMode.Full, PermissionMode.Full, PermissionMode.Full, PermissionMode.None, PermissionMode.None),
        (Perm.SettingsEdit, PermissionMode.Full, PermissionMode.Full, PermissionMode.Full, PermissionMode.None, PermissionMode.None),
        (Perm.PermissionsOverride, PermissionMode.Full, PermissionMode.Full, PermissionMode.Full, PermissionMode.None, PermissionMode.None),
        (Perm.ItemsEdit, PermissionMode.Full, PermissionMode.View, PermissionMode.Full, PermissionMode.None, PermissionMode.None),
        (Perm.IssueHourly, PermissionMode.Full, PermissionMode.View, PermissionMode.Full, PermissionMode.Full, PermissionMode.Full),
        (Perm.IssueDaysRequest, PermissionMode.Full, PermissionMode.View, PermissionMode.Full, PermissionMode.Full, PermissionMode.None),
        (Perm.IssueDaysApprove, PermissionMode.Full, PermissionMode.Fallback, PermissionMode.Full, PermissionMode.None, PermissionMode.None),
        (Perm.ReturnProcess, PermissionMode.Full, PermissionMode.View, PermissionMode.Full, PermissionMode.Full, PermissionMode.Full),
        (Perm.IncidentReport, PermissionMode.Full, PermissionMode.View, PermissionMode.Full, PermissionMode.Full, PermissionMode.Full),
        (Perm.IncidentApprove, PermissionMode.Full, PermissionMode.Fallback, PermissionMode.Full, PermissionMode.None, PermissionMode.None),
        (Perm.PoRequest, PermissionMode.Full, PermissionMode.View, PermissionMode.Full, PermissionMode.Full, PermissionMode.None),
        (Perm.PoApprove, PermissionMode.Full, PermissionMode.Fallback, PermissionMode.Full, PermissionMode.None, PermissionMode.None),
        (Perm.PoReceive, PermissionMode.Full, PermissionMode.View, PermissionMode.Full, PermissionMode.Full, PermissionMode.None),
        (Perm.AuditStocktake, PermissionMode.Full, PermissionMode.View, PermissionMode.Full, PermissionMode.Full, PermissionMode.Full),
        (Perm.CostView, PermissionMode.Full, PermissionMode.Full, PermissionMode.Full, PermissionMode.None, PermissionMode.None),
        (Perm.ReportsExport, PermissionMode.Full, PermissionMode.Full, PermissionMode.Full, PermissionMode.None, PermissionMode.None),
        (Perm.HoldsManage, PermissionMode.Full, PermissionMode.Full, PermissionMode.Full, PermissionMode.Full, PermissionMode.None)
    ];

    [Fact]
    public async Task PermissionMatrix_MatchesEveryRoleAndPermissionCell()
    {
        await using var db = fixture.CreateDbContext();
        var meService = new MeService(db);
        var permissionService = new PermissionService(db, new PermissionCache());
        var users = new[]
        {
            ("SuperAdmin", fixture.SuperAdminId),
            ("DepartmentHead", fixture.DepartmentHeadId),
            ("Incharge", fixture.InchargeId),
            ("Instructor", fixture.InstructorId),
            ("Attendant", fixture.AttendantId)
        };

        foreach (var (roleName, userId) in users)
        {
            var response = await meService.GetAsync(userId, "staff", CancellationToken.None);
            var permissions = Assert.Single(response!.Labs, lab => lab.Id == fixture.LabId).Permissions;
            foreach (var cell in Matrix)
            {
                var expectedMode = roleName switch
                {
                    "SuperAdmin" => cell.SuperAdmin,
                    "DepartmentHead" => cell.DepartmentHead,
                    "Incharge" => cell.Incharge,
                    "Instructor" => cell.Instructor,
                    "Attendant" => cell.Attendant,
                    _ => throw new InvalidOperationException($"Unknown matrix role '{roleName}'.")
                };
                var key = cell.Permission.Key();
                if (expectedMode == PermissionMode.None)
                {
                    Assert.False(
                        permissions.ContainsKey(key),
                        $"{roleName} unexpectedly has {key}. Returned: {string.Join(", ", permissions.Keys)}");
                }
                else
                {
                    Assert.Equal(expectedMode.ToString().ToLowerInvariant(), permissions[key]);
                }

                var decision = await permissionService.DecideAsync(userId, fixture.LabId, cell.Permission);
                Assert.Equal(expectedMode is PermissionMode.Full or PermissionMode.Fallback, decision.Allowed);
                Assert.Equal(expectedMode == PermissionMode.Fallback, decision.IsFallback);
            }
        }
    }

    [Fact]
    public async Task PermissionOverrides_GrantOnlyGrantablePermissionsAndDenyDefaults()
    {
        await using var db = fixture.CreateDbContext();
        db.StaffPermissionOverrides.AddRange(
            new StaffPermissionOverride
            {
                UserId = fixture.GrantableInstructorId,
                LabId = fixture.LabId,
                Permission = Perm.ItemsEdit.Key(),
                Effect = PermissionEffect.Grant,
                SetBy = fixture.InchargeId
            },
            new StaffPermissionOverride
            {
                UserId = fixture.GrantableInstructorId,
                LabId = fixture.LabId,
                Permission = Perm.IssueHourly.Key(),
                Effect = PermissionEffect.Deny,
                SetBy = fixture.InchargeId
            },
            new StaffPermissionOverride
            {
                UserId = fixture.GrantableAttendantId,
                LabId = fixture.LabId,
                Permission = Perm.PoReceive.Key(),
                Effect = PermissionEffect.Grant,
                SetBy = fixture.InchargeId
            });
        await db.SaveChangesAsync();

        var service = new PermissionService(db, new PermissionCache());
        Assert.True(await service.HasAsync(fixture.GrantableInstructorId, fixture.LabId, Perm.ItemsEdit));
        Assert.False(await service.HasAsync(fixture.GrantableInstructorId, fixture.LabId, Perm.IssueHourly));
        Assert.True(await service.HasAsync(fixture.GrantableAttendantId, fixture.LabId, Perm.PoReceive));

        var response = await new MeService(db).GetAsync(fixture.GrantableInstructorId, "staff", CancellationToken.None);
        var lab = Assert.Single(response!.Labs, result => result.Id == fixture.LabId);
        Assert.Equal("full", lab.Permissions[Perm.ItemsEdit.Key()]);
        Assert.False(lab.Permissions.ContainsKey(Perm.IssueHourly.Key()));
    }

    [Fact]
    public async Task DepartmentHeadFallbackRequiresNoAvailableInchargeAndIsReturnedForApprovalRecord()
    {
        await using var db = fixture.CreateDbContext();
        var service = new PermissionService(db, new PermissionCache());
        var guard = new LabGuard(new TestCurrentUser(fixture.FallbackDepartmentHeadId, isStudent: false), service);

        await db.StaffLabRoles.Where(role => role.UserId == fixture.FallbackInchargeId && role.LabId == fixture.FallbackLabId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(role => role.AbsentUntil, (DateTime?)null));
        var blocked = await service.DecideAsync(
            fixture.FallbackDepartmentHeadId,
            fixture.FallbackLabId,
            Perm.IssueDaysApprove);
        Assert.False(blocked.Allowed);
        await Assert.ThrowsAsync<ForbiddenException>(
            () => guard.RequireAsync(fixture.FallbackLabId, Perm.IssueDaysApprove));

        var absentUntil = DateTime.UtcNow.AddDays(1);
        await db.StaffLabRoles.Where(role => role.UserId == fixture.FallbackInchargeId && role.LabId == fixture.FallbackLabId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(role => role.AbsentUntil, absentUntil));
        var isFallback = await guard.RequireAsync(fixture.FallbackLabId, Perm.IssueDaysApprove);
        Assert.True(isFallback);

        var issue = new Issue
        {
            LabId = fixture.FallbackLabId,
            DepartmentId = fixture.OtherDepartmentId,
            StudentId = fixture.StudentId,
            IssueType = IssueType.Days,
            Status = IssueStatus.Approved,
            RequestedBy = fixture.InstructorId,
            ApprovedBy = fixture.FallbackDepartmentHeadId,
            ApprovedAt = DateTime.UtcNow,
            IsFallback = isFallback
        };
        db.Issues.Add(issue);
        await db.SaveChangesAsync();

        Assert.True(await db.Issues.AsNoTracking().Where(saved => saved.Id == issue.Id)
            .Select(saved => saved.IsFallback).SingleAsync());
    }

    [Fact]
    public async Task RevokedLabRole_ExpiresFromPermissionCacheWithinSixtySeconds()
    {
        await using var db = fixture.CreateDbContext();
        var service = new PermissionService(db, new PermissionCache());
        Assert.True(await service.HasAsync(fixture.RevokedInstructorId, fixture.LabId, Perm.IssueHourly));

        await db.StaffLabRoles
            .Where(role => role.UserId == fixture.RevokedInstructorId && role.LabId == fixture.LabId)
            .ExecuteDeleteAsync();

        Assert.True(await service.HasAsync(fixture.RevokedInstructorId, fixture.LabId, Perm.IssueHourly));
        await Task.Delay(TimeSpan.FromSeconds(61));
        Assert.False(await service.HasAsync(fixture.RevokedInstructorId, fixture.LabId, Perm.IssueHourly));
    }

    private sealed class TestCurrentUser(Guid userId, bool isStudent) : ICurrentUser
    {
        public Guid UserId { get; } = userId;
        public bool IsStudent { get; } = isStudent;
    }
}

public sealed class PermissionDatabaseFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:18.7-bookworm")
        .WithDatabase("labsoft")
        .WithUsername("labsoft_owner")
        .WithPassword("labsoft_test_password")
        .Build();

    public Guid DepartmentId { get; } = Guid.CreateVersion7();
    public Guid OtherDepartmentId { get; } = Guid.CreateVersion7();
    public Guid LabId { get; } = Guid.CreateVersion7();
    public Guid OtherLabId { get; } = Guid.CreateVersion7();
    public Guid FallbackLabId { get; } = Guid.CreateVersion7();
    public Guid SuperAdminId { get; } = Guid.CreateVersion7();
    public Guid DepartmentHeadId { get; } = Guid.CreateVersion7();
    public Guid FallbackDepartmentHeadId { get; } = Guid.CreateVersion7();
    public Guid InchargeId { get; } = Guid.CreateVersion7();
    public Guid FallbackInchargeId { get; } = Guid.CreateVersion7();
    public Guid InstructorId { get; } = Guid.CreateVersion7();
    public Guid GrantableInstructorId { get; } = Guid.CreateVersion7();
    public Guid AttendantId { get; } = Guid.CreateVersion7();
    public Guid GrantableAttendantId { get; } = Guid.CreateVersion7();
    public Guid RevokedInstructorId { get; } = Guid.CreateVersion7();
    public Guid StudentId { get; } = Guid.CreateVersion7();

    public async Task InitializeAsync()
    {
        await postgres.StartAsync();
        await using var db = CreateDbContext();
        await db.Database.MigrateAsync();

        db.Departments.AddRange(
            new Department { Id = DepartmentId, Code = "PERM", Name = "Permissions" },
            new Department { Id = OtherDepartmentId, Code = "OTHER", Name = "Other" });
        db.Labs.AddRange(
            new Lab
            {
                Id = LabId,
                DepartmentId = DepartmentId,
                Code = "PERM-LAB",
                ShortCode = "PERM",
                Name = "Permission Lab",
                Location = "Test"
            },
            new Lab
            {
                Id = OtherLabId,
                DepartmentId = OtherDepartmentId,
                Code = "OTHER-LAB",
                ShortCode = "OTHER",
                Name = "Other Lab",
                Location = "Test"
            },
            new Lab
            {
                Id = FallbackLabId,
                DepartmentId = OtherDepartmentId,
                Code = "FALLBACK-LAB",
                ShortCode = "FBACK",
                Name = "Fallback Lab",
                Location = "Test"
            });
        db.StaffUsers.AddRange(
            new StaffUser { Id = SuperAdminId, Email = "super@chitkara.edu.in", FullName = "SuperAdmin", IsSuperAdmin = true },
            new StaffUser { Id = DepartmentHeadId, Email = "head@chitkara.edu.in", FullName = "Department Head" },
            new StaffUser { Id = FallbackDepartmentHeadId, Email = "fallback-head@chitkara.edu.in", FullName = "Fallback Department Head" },
            new StaffUser { Id = InchargeId, Email = "incharge@chitkara.edu.in", FullName = "Incharge" },
            new StaffUser { Id = FallbackInchargeId, Email = "fallback-incharge@chitkara.edu.in", FullName = "Fallback Incharge" },
            new StaffUser { Id = InstructorId, Email = "instructor@chitkara.edu.in", FullName = "Instructor" },
            new StaffUser { Id = GrantableInstructorId, Email = "grantable-instructor@chitkara.edu.in", FullName = "Grantable Instructor" },
            new StaffUser { Id = AttendantId, Email = "attendant@chitkara.edu.in", FullName = "Attendant" },
            new StaffUser { Id = GrantableAttendantId, Email = "grantable-attendant@chitkara.edu.in", FullName = "Grantable Attendant" },
            new StaffUser { Id = RevokedInstructorId, Email = "revoked@chitkara.edu.in", FullName = "Revoked Instructor" });
        db.StaffDepartmentRoles.Add(new StaffDepartmentRole
        {
            UserId = DepartmentHeadId,
            DepartmentId = DepartmentId,
            Role = DepartmentRole.DepartmentHead
        });
        db.StaffDepartmentRoles.Add(new StaffDepartmentRole
        {
            UserId = FallbackDepartmentHeadId,
            DepartmentId = OtherDepartmentId,
            Role = DepartmentRole.DepartmentHead
        });
        var absentUntil = DateTime.UtcNow.AddDays(1);
        db.StaffLabRoles.AddRange(
            new StaffLabRole { UserId = InchargeId, LabId = LabId, Role = LabRole.LabIncharge, AbsentUntil = absentUntil },
            new StaffLabRole { UserId = FallbackInchargeId, LabId = FallbackLabId, Role = LabRole.LabIncharge },
            new StaffLabRole { UserId = InstructorId, LabId = LabId, Role = LabRole.LabInstructor },
            new StaffLabRole { UserId = GrantableInstructorId, LabId = LabId, Role = LabRole.LabInstructor },
            new StaffLabRole { UserId = AttendantId, LabId = LabId, Role = LabRole.LabAttendant },
            new StaffLabRole { UserId = GrantableAttendantId, LabId = LabId, Role = LabRole.LabAttendant },
            new StaffLabRole { UserId = RevokedInstructorId, LabId = LabId, Role = LabRole.LabInstructor });
        db.Students.Add(new Student
        {
            Id = StudentId,
            RollNo = "2110999999",
            Email = "student@chitkara.edu.in",
            FullName = "Test Student",
            Program = "Test",
            Batch = "2026"
        });
        await db.SaveChangesAsync();
    }

    public AppDbContext CreateDbContext() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseNpgsql(postgres.GetConnectionString())
        .UseSnakeCaseNamingConvention()
        .Options);

    public async Task DisposeAsync() => await postgres.DisposeAsync();
}
