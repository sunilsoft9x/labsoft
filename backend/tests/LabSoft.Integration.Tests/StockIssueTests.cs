using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Authorization;
using LabSoft.Infrastructure.Ledger;
using LabSoft.Infrastructure.Persistence;
using LabSoft.Infrastructure.Stock;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Testcontainers.PostgreSql;

namespace LabSoft.Integration.Tests;

public sealed class StockIssueTests(StockIssueFixture fixture) : IClassFixture<StockIssueFixture>
{
    [Fact]
    public async Task SingleAndMultiLineBaskets_WriteLinesLedgerAndReceipts()
    {
        var first = await fixture.CreateItemAsync(10);
        var second = await fixture.CreateItemAsync(10);
        var one = await fixture.IssueAsync([new(first, 1, null)]);
        var two = await fixture.IssueAsync([new(first, 2, null), new(second, 3, null)]);
        await using var db = fixture.CreateDb();
        Assert.Equal(7, (await db.Items.SingleAsync(i => i.Id == first)).AvailableQty);
        Assert.Equal(7, (await db.Items.SingleAsync(i => i.Id == second)).AvailableQty);
        Assert.Equal(3, await db.IssueLines.CountAsync(l => l.IssueId == one.Id || l.IssueId == two.Id));
        Assert.Equal(3, await db.StockLedger.CountAsync(l => l.Action == StockAction.Issue &&
            (l.ItemId == first || l.ItemId == second)));
        Assert.Equal(2, await db.NotificationOutbox.CountAsync(o =>
            o.DedupeKey == $"issue-receipt:{one.Id}" || o.DedupeKey == $"issue-receipt:{two.Id}"));
    }

    [Fact]
    public async Task Limits_SumSameItemLinesAndOutstanding_NullMeansUnlimited()
    {
        var item = await fixture.CreateItemAsync(30, 5);
        var unlimited = await fixture.CreateItemAsync(30);
        var sameBasket = await Assert.ThrowsAsync<IssueLimitExceededException>(
            () => fixture.IssueAsync([new(item, 3, null), new(item, 3, null)]));
        Assert.Equal(0, sameBasket.Outstanding);
        await fixture.IssueAsync([new(item, 3, null)]);
        var existing = await Assert.ThrowsAsync<IssueLimitExceededException>(
            () => fixture.IssueAsync([new(item, 3, null)]));
        Assert.Equal(3, existing.Outstanding);
        Assert.Equal(5, existing.Limit);
        await fixture.IssueAsync([new(unlimited, 20, null)]);
        await fixture.IssueAsync([new(unlimited, 10, null)]);
        await using var db = fixture.CreateDb();
        Assert.Equal(27, (await db.Items.SingleAsync(i => i.Id == item)).AvailableQty);
        Assert.Equal(1, await db.StockLedger.CountAsync(l => l.ItemId == item && l.Action == StockAction.Issue));
    }

    [Fact]
    public async Task FiftyParallelIssues_OnlyTenSucceed()
    {
        var item = await fixture.CreateItemAsync(10);
        var tasks = Enumerable.Range(0, 50).Select(_ => TryIssueAsync([new(item, 1, null)]));
        var results = await Task.WhenAll(tasks);
        Assert.Equal(10, results.Count(result => result));
        Assert.Equal(40, results.Count(result => !result));
        await using var db = fixture.CreateDb();
        Assert.Equal(0, (await db.Items.SingleAsync(i => i.Id == item)).AvailableQty);
        Assert.Equal(10, await db.StockLedger.CountAsync(l => l.ItemId == item && l.Action == StockAction.Issue));
    }

    [Fact]
    public async Task OppositeOrderBaskets_DoNotDeadlock()
    {
        var first = await fixture.CreateItemAsync(2);
        var second = await fixture.CreateItemAsync(2);
        await Task.WhenAll(
            fixture.IssueAsync([new(first, 1, null), new(second, 1, null)]),
            fixture.IssueAsync([new(second, 1, null), new(first, 1, null)]));
        await using var db = fixture.CreateDb();
        Assert.Equal(0, (await db.Items.SingleAsync(i => i.Id == first)).AvailableQty);
        Assert.Equal(0, (await db.Items.SingleAsync(i => i.Id == second)).AvailableQty);
    }

    [Fact]
    public async Task ConcurrentLimitRace_AllowsOnlyOneBasket()
    {
        var item = await fixture.CreateItemAsync(10, 1);
        var results = await Task.WhenAll(
            TryIssueAsync([new(item, 1, null)]),
            TryIssueAsync([new(item, 1, null)]));
        Assert.Single(results, result => result);
        Assert.Single(results, result => !result);
        await using var db = fixture.CreateDb();
        Assert.Equal(9, (await db.Items.SingleAsync(i => i.Id == item)).AvailableQty);
        Assert.Equal(1, await db.StockLedger.CountAsync(l => l.ItemId == item && l.Action == StockAction.Issue));
    }

    [Fact]
    public async Task ReportedIncidentQuantity_DoesNotCountTowardLimit()
    {
        var item = await fixture.CreateItemAsync(10, 5);
        var issue = await fixture.IssueAsync([new(item, 3, null)]);
        await fixture.ReportIncidentAsync(issue.Id, 1);
        await fixture.IssueAsync([new(item, 3, null)]);
        var error = await Assert.ThrowsAsync<IssueLimitExceededException>(
            () => fixture.IssueAsync([new(item, 1, null)]));
        Assert.Equal(5, error.Outstanding);
    }

    [Fact]
    public async Task FailedTransaction_RollsBackIssueLedgerStockAndOutbox()
    {
        var item = await fixture.CreateItemAsync(2);
        await using var before = fixture.CreateDb();
        var outboxCount = await before.NotificationOutbox.CountAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.IssueAsync([new(item, 1, null)], rollBack: true));
        await using var db = fixture.CreateDb();
        Assert.Equal(2, (await db.Items.SingleAsync(i => i.Id == item)).AvailableQty);
        Assert.Empty(await db.IssueLines.Where(l => l.ItemId == item).ToListAsync());
        Assert.Empty(await db.StockLedger.Where(l => l.ItemId == item && l.Action == StockAction.Issue).ToListAsync());
        Assert.Equal(outboxCount, await db.NotificationOutbox.CountAsync());
    }

    private async Task<bool> TryIssueAsync(IReadOnlyList<CreateIssueLine> lines)
    {
        try
        {
            await fixture.IssueAsync(lines);
            return true;
        }
        catch (IssueLimitExceededException) { return false; }
        catch (IssueConflictException exception) when (exception.Code == "insufficient_stock") { return false; }
    }
}

public sealed class StockIssueFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:18.7-bookworm")
        .WithDatabase("labsoft").WithUsername("labsoft_owner").WithPassword("labsoft_test_password").Build();
    private readonly Guid departmentId = Guid.CreateVersion7();
    private readonly Guid labId = Guid.CreateVersion7();
    private readonly Guid studentId = Guid.CreateVersion7();
    private readonly Guid staffId = Guid.CreateVersion7();
    private static readonly TimeProvider Clock = new FixedClock();

    public async Task InitializeAsync()
    {
        await postgres.StartAsync();
        await using var db = CreateDb();
        await db.Database.MigrateAsync();
        db.Departments.Add(new Department { Id = departmentId, Code = "TEST", Name = "Test" });
        db.Labs.Add(new Lab { Id = labId, DepartmentId = departmentId, Code = "TEST-LAB", ShortCode = "TEST", Name = "Test", Location = "Test" });
        db.Students.Add(new Student { Id = studentId, RollNo = "2110999999", Email = "student@chitkara.edu.in", FullName = "Student", Program = "Test", Batch = "2026" });
        db.StaffUsers.Add(new StaffUser { Id = staffId, Email = "staff@chitkara.edu.in", FullName = "Staff" });
        db.StaffLabRoles.Add(new StaffLabRole { UserId = staffId, LabId = labId, Role = LabRole.LabAttendant });
        db.Units.Add(new Unit { Code = "pcs", Label = "pieces", AllowsFraction = false });
        db.LabSettings.Add(new LabSettings { WorkingDays = [1, 2, 3, 4, 5, 6, 7] });
        await db.SaveChangesAsync();
    }

    public AppDbContext CreateDb() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseNpgsql(postgres.GetConnectionString()).UseSnakeCaseNamingConvention().Options);

    public async Task<Guid> CreateItemAsync(decimal quantity, decimal? limit = null)
    {
        await using var db = CreateDb();
        var item = new Item
        {
            LabId = labId, Sku = Guid.NewGuid().ToString("N"), Name = "Test item", Category = "Test",
            Kind = ItemKind.Returnable, Tracking = ItemTracking.Bulk, UnitCode = "pcs", MaxQtyPerStudent = limit
        };
        db.Items.Add(item);
        await db.SaveChangesAsync();
        await new LedgerWriter(db).ApplyAsync(item, null, StockAction.OpeningBalance,
            quantity, quantity, "test", Guid.NewGuid(), departmentId);
        await db.SaveChangesAsync();
        return item.Id;
    }

    public async Task<IssueResult> IssueAsync(IReadOnlyList<CreateIssueLine> lines, bool rollBack = false)
    {
        await using var db = CreateDb();
        var current = new TestUser(staffId);
        var permissions = new PermissionService(db, new PermissionCache());
        var service = new StockService(db, new LabGuard(current, permissions), current, new LedgerWriter(db), Clock);
        var runner = new TxRunner(db, NullLogger<TxRunner>.Instance);
        return await runner.RunAsync(new DatabaseScope([labId], false), async token =>
        {
            var result = await service.IssueAsync(labId, new CreateIssueCommand(studentId, null,
                IdentificationMethod.RollNoTyped, null, null, lines), cancellationToken: token);
            if (rollBack) throw new InvalidOperationException("Test rollback after save.");
            return result;
        });
    }

    public async Task ReportIncidentAsync(Guid issueId, decimal quantity)
    {
        await using var db = CreateDb();
        var line = await db.IssueLines.SingleAsync(line => line.IssueId == issueId);
        line.QuantityIncident = quantity;
        db.Incidents.Add(new Incident
        {
            LabId = labId, IssueLineId = line.Id, Type = IncidentType.Damaged,
            Quantity = quantity, Notes = "test", Status = IncidentStatus.Reported,
            ReportedBy = staffId, ReportedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync() => await postgres.DisposeAsync();

    private sealed class TestUser(Guid id) : ICurrentUser
    {
        public Guid UserId => id;
        public bool IsStudent => false;
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 7, 6, 0, 0, TimeSpan.Zero);
    }
}
