using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Ledger;
using LabSoft.Infrastructure.Notifications;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Testcontainers.PostgreSql;

namespace LabSoft.Integration.Tests;

public sealed class LowStockAndIntegrityJobTests(LowStockAndIntegrityFixture fixture)
    : IClassFixture<LowStockAndIntegrityFixture>
{
    [Fact]
    public async Task LowStockDigest_IncludesNewCrossingOnce()
    {
        Guid itemId;
        DateTime crossedAt;
        await using (var db = fixture.CreateDb())
        {
            var item = new Item
            {
                LabId = fixture.LabId,
                Sku = "LOW-1",
                Name = "Low stock item",
                Category = "Test",
                Kind = ItemKind.Consumable,
                Tracking = ItemTracking.Bulk,
                UnitCode = "pcs",
                TotalQty = 10,
                AvailableQty = 10,
                MinThreshold = 5
            };
            var now = DateTime.UtcNow;
            var issue = new Issue
            {
                LabId = fixture.LabId,
                DepartmentId = fixture.DepartmentId,
                StudentId = fixture.StudentId,
                IssueType = IssueType.Hourly,
                Status = IssueStatus.Issued,
                IdentificationMethod = IdentificationMethod.RollNoTyped,
                IssuedAt = now,
                DueAt = now.AddHours(1)
            };
            db.Items.Add(item);
            db.Issues.Add(issue);
            db.IssueLines.Add(new IssueLine
            {
                IssueId = issue.Id,
                LabId = fixture.LabId,
                ItemId = item.Id,
                QuantityIssued = 6
            });
            await new LedgerWriter(db).ApplyAsync(
                item, null, StockAction.Issue, 0, -6, "test", Guid.CreateVersion7(),
                fixture.DepartmentId);
            await db.SaveChangesAsync();
            itemId = item.Id;
            crossedAt = item.BelowThresholdSince!.Value;
        }

        fixture.Clock.Now = new DateTimeOffset(crossedAt.AddMinutes(1));
        await fixture.RunLowStockAsync();
        await fixture.RunLowStockAsync();
        await using (var db = fixture.CreateDb())
        {
            var digest = await db.NotificationOutbox.SingleAsync(row => row.Template == "LowStockDigest");
            Assert.Equal("LowStockDigest", digest.Template);
            Assert.Equal("incharge@chitkara.edu.in", digest.ToAddress);
            Assert.Equal(1, digest.Payload.RootElement.GetProperty("items").GetArrayLength());
            Assert.Equal("LOW-1", digest.Payload.RootElement
                .GetProperty("items")[0].GetProperty("sku").GetString());
            var rendered = await new ReceiptRenderer(db, "noreply@chitkara.edu.in", [])
                .RenderAsync(digest, CancellationToken.None);
            var body = ((MimeKit.TextPart)rendered.Body!).Text;
            Assert.Contains("30-day burn rate", body);
            Assert.Contains("/purchase-orders?labId=", body);
        }

        fixture.Clock.Now = fixture.Clock.Now.AddDays(1);
        await fixture.RunLowStockAsync();
        await using var verify = fixture.CreateDb();
        Assert.Equal(1, await verify.NotificationOutbox.CountAsync(row => row.Template == "LowStockDigest"));
        Assert.True(await verify.Items.AnyAsync(item =>
            item.Id == itemId && item.BelowThresholdSince == crossedAt));
    }

    [Fact]
    public async Task IntegrityJob_DetectsTamperedLedgerRowAndQueuesSuperAdminAlert()
    {
        await using (var db = fixture.CreateDb())
        {
            var item = new Item
            {
                LabId = fixture.LabId,
                Sku = "INT-1",
                Name = "Integrity test item",
                Category = "Test",
                Kind = ItemKind.Consumable,
                Tracking = ItemTracking.Bulk,
                UnitCode = "pcs"
            };
            db.Items.Add(item);
            await new LedgerWriter(db).ApplyAsync(
                item, null, StockAction.OpeningBalance, 0, 0, "test", Guid.CreateVersion7(),
                fixture.DepartmentId);
            await db.SaveChangesAsync();
        }

        fixture.Clock.Now = DateTimeOffset.UtcNow.AddMinutes(1);
        var cleanResult = await fixture.RunIntegrityAsync();
        Assert.True(cleanResult.IsValid);
        Assert.True(cleanResult.LedgerRowsChecked >= 1);

        await using (var db = fixture.CreateDb())
        {
            await db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE stock_ledger DISABLE TRIGGER trg_ledger_ro");
            await db.Database.ExecuteSqlRawAsync("""
                UPDATE stock_ledger SET notes = 'tampered'
                WHERE item_id = (SELECT id FROM items WHERE sku = 'INT-1')
                """);
            await db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE stock_ledger ENABLE TRIGGER trg_ledger_ro");
        }

        var result = await fixture.RunIntegrityAsync();
        Assert.False(result.IsValid);
        Assert.Contains(result.Findings, finding => finding.Contains("invalid row hash", StringComparison.Ordinal));

        await using var verify = fixture.CreateDb();
        var alert = await verify.NotificationOutbox.SingleAsync(row => row.Template == "IntegrityAlert");
        Assert.Equal("IntegrityAlert", alert.Template);
        Assert.Equal("admin@chitkara.edu.in", alert.ToAddress);
        var rendered = await new ReceiptRenderer(verify, "noreply@chitkara.edu.in", [])
            .RenderAsync(alert, CancellationToken.None);
        Assert.Contains("integrity check found 1 violation", ((MimeKit.TextPart)rendered.Body!).Text);
        Assert.Contains("invalid row hash", ((MimeKit.TextPart)rendered.Body!).Text);
    }
}

public sealed class LowStockAndIntegrityFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:18.7-bookworm")
        .WithDatabase("labsoft").WithUsername("labsoft_owner").WithPassword("labsoft_test_password").Build();
    private readonly Guid inchargeId = Guid.CreateVersion7();
    private readonly Guid superAdminId = Guid.CreateVersion7();
    private readonly Guid studentId = Guid.CreateVersion7();

    public Guid DepartmentId { get; } = Guid.CreateVersion7();
    public Guid LabId { get; } = Guid.CreateVersion7();
    public Guid StudentId => studentId;
    public MutableClock Clock { get; } = new();

    public async Task InitializeAsync()
    {
        await postgres.StartAsync();
        await using var db = CreateDb();
        await db.Database.MigrateAsync();
        db.Departments.Add(new Department { Id = DepartmentId, Code = "JOB", Name = "Job tests" });
        db.Labs.Add(new Lab
        {
            Id = LabId,
            DepartmentId = DepartmentId,
            Code = "JOB-LAB",
            ShortCode = "JOB",
            Name = "Job test lab",
            Location = "Test"
        });
        db.StaffUsers.AddRange(
            new StaffUser
            {
                Id = inchargeId,
                Email = "incharge@chitkara.edu.in",
                FullName = "Incharge"
            },
            new StaffUser
            {
                Id = superAdminId,
                Email = "admin@chitkara.edu.in",
                FullName = "SuperAdmin",
                IsSuperAdmin = true
            });
        db.Students.Add(new Student
        {
            Id = studentId,
            RollNo = "2110999998",
            Email = "student@chitkara.edu.in",
            FullName = "Test student",
            Program = "Test",
            Batch = "2026"
        });
        db.StaffLabRoles.Add(new StaffLabRole
        {
            UserId = inchargeId,
            LabId = LabId,
            Role = LabRole.LabIncharge
        });
        db.Units.Add(new Unit { Code = "pcs", Label = "pieces", AllowsFraction = false });
        await db.SaveChangesAsync();
    }

    public async Task RunLowStockAsync()
    {
        await using var db = CreateDb();
        await new LowStockDigestJob(db, Clock, NullLogger<LowStockDigestJob>.Instance).RunAsync();
    }

    public async Task<IntegrityCheckResult> RunIntegrityAsync()
    {
        await using var db = CreateDb();
        return await new IntegrityJob(db, Clock, NullLogger<IntegrityJob>.Instance).RunAsync();
    }

    public AppDbContext CreateDb() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseNpgsql(postgres.GetConnectionString())
        .UseSnakeCaseNamingConvention()
        .Options);

    public async Task DisposeAsync() => await postgres.DisposeAsync();

    public sealed class MutableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
