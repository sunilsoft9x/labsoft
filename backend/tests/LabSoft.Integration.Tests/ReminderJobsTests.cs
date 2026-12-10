using System.Text.Json;
using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Authorization;
using LabSoft.Infrastructure.Ledger;
using LabSoft.Infrastructure.Notifications;
using LabSoft.Infrastructure.Persistence;
using LabSoft.Infrastructure.Stock;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Testcontainers.PostgreSql;

namespace LabSoft.Integration.Tests;

public sealed class ReminderJobsTests(ReminderJobsFixture fixture) : IClassFixture<ReminderJobsFixture>
{
    [Fact]
    public async Task HourlyReminders_AreEnqueuedOnceAndOverdueHoldClearsOnReturn()
    {
        await fixture.ResetAsync();
        var dueAt = new DateTime(2026, 12, 10, 8, 30, 0, DateTimeKind.Utc);
        var issueId = await fixture.CreateIssueAsync(IssueType.Hourly, dueAt);
        fixture.Clock.Now = new DateTimeOffset(2026, 12, 10, 8, 15, 0, TimeSpan.Zero);

        await fixture.RunHourlyAsync();
        await fixture.RunHourlyAsync();
        await using (var db = fixture.CreateDb())
        {
            var preDue = await db.NotificationOutbox.SingleAsync(row => row.DedupeKey == $"predue:{issueId}");
            Assert.Equal("HourlyPreDue", preDue.Template);
            Assert.Empty(preDue.CcAddresses);
            var rendered = await new ReceiptRenderer(db, "labsoft-noreply@chitkara.edu.in", [])
                .RenderAsync(preDue, CancellationToken.None);
            Assert.Contains("Due: 2026-12-10 14:00 IST", ((MimeKit.TextPart)rendered.Body!).Text);
        }

        fixture.Clock.Now = new DateTimeOffset(2026, 12, 10, 8, 31, 0, TimeSpan.Zero);
        await fixture.RunHourlyAsync();
        await fixture.RunHourlyAsync();
        await using (var db = fixture.CreateDb())
        {
            var overdue = await db.NotificationOutbox.SingleAsync(row => row.DedupeKey == $"overdue:{issueId}");
            Assert.Equal("HourlyOverdue", overdue.Template);
            Assert.Equal(["attendant@chitkara.edu.in"], overdue.CcAddresses);
            Assert.Single(await db.StudentHolds.Where(hold =>
                hold.SourceIssueId == issueId && hold.ClearedAt == null).ToListAsync());
        }

        await fixture.ReturnIssueAsync(issueId);
        await using var verify = fixture.CreateDb();
        var hold = await verify.StudentHolds.SingleAsync(candidate => candidate.SourceIssueId == issueId);
        Assert.NotNull(hold.ClearedAt);
        Assert.Equal(2, await verify.NotificationOutbox.CountAsync(row =>
            row.DedupeKey == $"predue:{issueId}" || row.DedupeKey == $"overdue:{issueId}"));
    }

    [Fact]
    public async Task DaysAdvanceNotice_IsQueuedOnceWithProjectGuide()
    {
        await fixture.ResetAsync();
        var dueAt = new DateTime(2026, 12, 10, 4, 30, 0, DateTimeKind.Utc);
        var issueId = await fixture.CreateIssueAsync(IssueType.Days, dueAt, "guide@chitkara.edu.in");
        fixture.Clock.Now = new DateTimeOffset(2026, 12, 10, 3, 30, 0, TimeSpan.Zero);

        await fixture.RunDaysAsync();
        await fixture.RunDaysAsync();

        await using var db = fixture.CreateDb();
        var advance = await db.NotificationOutbox.SingleAsync(row =>
            row.DedupeKey == $"days-advance:{issueId}");
        Assert.Equal("DaysAdvance", advance.Template);
        Assert.Equal(["guide@chitkara.edu.in"], advance.CcAddresses);
    }

    [Fact]
    public async Task DaysOverdue_SendsOneNoticePerIstDateAndEscalatesOnDaysThreeAndSeven()
    {
        await fixture.ResetAsync();
        var dueAt = new DateTime(2026, 12, 1, 11, 30, 0, DateTimeKind.Utc);
        var issueId = await fixture.CreateIssueAsync(IssueType.Days, dueAt, "guide@chitkara.edu.in");
        fixture.Clock.Now = new DateTimeOffset(2026, 12, 4, 3, 30, 0, TimeSpan.Zero);

        await fixture.RunDaysAsync();
        await fixture.RunDaysAsync();
        await using (var db = fixture.CreateDb())
        {
            var dayThree = await db.NotificationOutbox.SingleAsync(row =>
                row.DedupeKey == $"days-overdue:{issueId}:2026-12-04");
            Assert.Equal("DaysOverdue", dayThree.Template);
            Assert.Equal(
                ["guide@chitkara.edu.in", "incharge@chitkara.edu.in"],
                dayThree.CcAddresses.Order().ToArray());
            Assert.Equal(3, dayThree.Payload.RootElement.GetProperty("overdueDays").GetInt32());
        }

        fixture.Clock.Now = new DateTimeOffset(2026, 12, 8, 3, 30, 0, TimeSpan.Zero);
        await fixture.RunDaysAsync();
        await fixture.RunDaysAsync();
        await using var verify = fixture.CreateDb();
        var daySeven = await verify.NotificationOutbox.SingleAsync(row =>
            row.DedupeKey == $"days-overdue:{issueId}:2026-12-08");
        Assert.Equal(
            ["guide@chitkara.edu.in", "head@chitkara.edu.in", "hod-office@chitkara.edu.in", "incharge@chitkara.edu.in"],
            daySeven.CcAddresses.Order().ToArray());
        Assert.Equal(7, daySeven.Payload.RootElement.GetProperty("overdueDays").GetInt32());
        Assert.Equal(2, await verify.NotificationOutbox.CountAsync(row =>
            row.DedupeKey.StartsWith($"days-overdue:{issueId}:")));
    }
}

public sealed class ReminderJobsFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:18.7-bookworm")
        .WithDatabase("labsoft").WithUsername("labsoft_owner").WithPassword("labsoft_test_password").Build();
    private readonly Guid departmentId = Guid.CreateVersion7();
    private readonly Guid labId = Guid.CreateVersion7();
    private readonly Guid studentId = Guid.CreateVersion7();
    private readonly Guid attendantId = Guid.CreateVersion7();
    private readonly Guid inchargeId = Guid.CreateVersion7();
    private readonly Guid departmentHeadId = Guid.CreateVersion7();

    public MutableClock Clock { get; } = new();

    public async Task InitializeAsync()
    {
        await postgres.StartAsync();
        await using var db = CreateDb();
        await db.Database.MigrateAsync();
        db.Departments.Add(new Department
        {
            Id = departmentId, Code = "REM", Name = "Reminder tests", HodEmail = "hod-office@chitkara.edu.in"
        });
        db.Labs.Add(new Lab
        {
            Id = labId, DepartmentId = departmentId, Code = "REM-LAB", ShortCode = "REM",
            Name = "Reminder Lab", Location = "Test"
        });
        db.Students.Add(new Student
        {
            Id = studentId, RollNo = "2110999999", Email = "student@chitkara.edu.in",
            FullName = "Student", Program = "Test", Batch = "2026"
        });
        db.StaffUsers.AddRange(
            new StaffUser { Id = attendantId, Email = "attendant@chitkara.edu.in", FullName = "Attendant" },
            new StaffUser { Id = inchargeId, Email = "incharge@chitkara.edu.in", FullName = "Incharge" },
            new StaffUser { Id = departmentHeadId, Email = "head@chitkara.edu.in", FullName = "Department Head" });
        db.StaffLabRoles.AddRange(
            new StaffLabRole { UserId = attendantId, LabId = labId, Role = LabRole.LabAttendant },
            new StaffLabRole { UserId = inchargeId, LabId = labId, Role = LabRole.LabIncharge });
        db.StaffDepartmentRoles.Add(new StaffDepartmentRole
        {
            UserId = departmentHeadId, DepartmentId = departmentId, Role = DepartmentRole.DepartmentHead
        });
        db.LabSettings.Add(new LabSettings { WorkingDays = [1, 2, 3, 4, 5, 6, 7] });
        db.Units.Add(new Unit { Code = "pcs", Label = "pieces", AllowsFraction = false });
        await db.SaveChangesAsync();
    }

    public async Task ResetAsync()
    {
        await using var db = CreateDb();
        await db.StudentHolds.ExecuteDeleteAsync();
        await db.NotificationOutbox.ExecuteDeleteAsync();
        await db.Issues.ExecuteDeleteAsync();
    }

    public async Task<Guid> CreateIssueAsync(IssueType type, DateTime dueAt, string? projectGuideEmail = null)
    {
        await using var db = CreateDb();
        var item = new Item
        {
            LabId = labId, Sku = Guid.NewGuid().ToString("N"), Name = "Reminder test item",
            Category = "Test", Kind = ItemKind.Returnable, Tracking = ItemTracking.Bulk,
            UnitCode = "pcs", TotalQty = 1, AvailableQty = 0
        };
        var issue = new Issue
        {
            LabId = labId, DepartmentId = departmentId, StudentId = studentId,
            IssueType = type, Status = IssueStatus.Issued, IssuedAt = dueAt.AddHours(-2),
            DueAt = dueAt, IdentificationMethod = IdentificationMethod.RollNoTyped,
            ProjectGuideEmail = projectGuideEmail
        };
        db.Items.Add(item);
        db.Issues.Add(issue);
        db.IssueLines.Add(new IssueLine
        {
            IssueId = issue.Id, LabId = labId, ItemId = item.Id, QuantityIssued = 1
        });
        await db.SaveChangesAsync();
        return issue.Id;
    }

    public async Task RunHourlyAsync()
    {
        await using var db = CreateDb();
        await new ReminderJobs(db, Clock).HourlyAsync();
    }

    public async Task RunDaysAsync()
    {
        await using var db = CreateDb();
        await new ReminderJobs(db, Clock).DaysAsync();
    }

    public async Task ReturnIssueAsync(Guid issueId)
    {
        await using var db = CreateDb();
        var user = new TestUser(attendantId);
        var permissions = new PermissionService(db, new PermissionCache());
        var service = new StockService(db, new LabGuard(user, permissions), user, new LedgerWriter(db), Clock);
        var runner = new TxRunner(db, NullLogger<TxRunner>.Instance);
        var lineId = await db.IssueLines.Where(line => line.IssueId == issueId)
            .Select(line => line.Id).SingleAsync();
        await runner.RunAsync(new DatabaseScope([labId], false), token =>
            service.ReturnAsync(lineId, new ReturnCommand(1), cancellationToken: token));
    }

    public AppDbContext CreateDb() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseNpgsql(postgres.GetConnectionString()).UseSnakeCaseNamingConvention().Options);

    public async Task DisposeAsync() => await postgres.DisposeAsync();

    private sealed class TestUser(Guid id) : ICurrentUser
    {
        public Guid UserId => id;
        public bool IsStudent => false;
    }

    public sealed class MutableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
