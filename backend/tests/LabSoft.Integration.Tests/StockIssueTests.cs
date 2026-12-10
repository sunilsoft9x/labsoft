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
using MimeKit;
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

    [Theory]
    [InlineData(IncidentDecision.WriteOff, IncidentStatus.WrittenOff)]
    [InlineData(IncidentDecision.Recovered, IncidentStatus.Recovered)]
    [InlineData(IncidentDecision.Reject, IncidentStatus.Rejected)]
    public async Task IncidentDecisions_PreserveConservation(
        IncidentDecision decision, IncidentStatus expectedStatus)
    {
        var item = await fixture.CreateItemAsync(10);
        var issue = await fixture.IssueAsync([new(item, 3, null)]);
        var incidentId = await fixture.ReportIncidentAsync(issue.Id, 1);
        await AssertConservationAsync(item);

        var result = await fixture.DecideIncidentAsync(incidentId, decision);

        Assert.Equal(expectedStatus, result.Status);
        Assert.Equal(fixture.InchargeId, result.DecidedBy);
        await AssertConservationAsync(item);

        await using var db = fixture.CreateDb();
        var savedItem = await db.Items.SingleAsync(candidate => candidate.Id == item);
        Assert.Equal(decision == IncidentDecision.WriteOff ? 9 : 10, savedItem.TotalQty);
        Assert.Equal(decision == IncidentDecision.Recovered ? 8 : 7, savedItem.AvailableQty);
        Assert.Equal(
            decision switch
            {
                IncidentDecision.WriteOff => StockAction.WriteOff,
                IncidentDecision.Recovered => StockAction.IncidentRecovered,
                IncidentDecision.Reject => StockAction.IncidentReported,
                _ => throw new ArgumentOutOfRangeException(nameof(decision))
            },
            await db.StockLedger.Where(entry => entry.ReferenceType == "incident" && entry.ReferenceId == incidentId)
                .OrderBy(entry => entry.Sequence).Select(entry => entry.Action).LastAsync());
    }

    [Fact]
    public async Task Reporter_CannotDecideOwnIncident()
    {
        var item = await fixture.CreateItemAsync(10);
        var issue = await fixture.IssueAsync([new(item, 3, null)]);
        var incidentId = await fixture.ReportIncidentAsync(issue.Id, 1, fixture.InchargeId);

        var error = await Assert.ThrowsAsync<IssueConflictException>(
            () => fixture.DecideIncidentAsync(incidentId, IncidentDecision.WriteOff, fixture.InchargeId));

        Assert.Equal("reporter_cannot_decide", error.Code);
        await using var db = fixture.CreateDb();
        var incident = await db.Incidents.SingleAsync(candidate => candidate.Id == incidentId);
        Assert.Equal(IncidentStatus.Reported, incident.Status);
        Assert.Null(incident.DecidedBy);
        await AssertConservationAsync(item);
    }

    [Fact]
    public async Task IncidentReport_CcDepartmentHeadAboveWriteoffThreshold()
    {
        var item = await fixture.CreateItemAsync(10, averageUnitCost: 10);
        var issue = await fixture.IssueAsync([new(item, 3, null)]);

        var incidentId = await fixture.ReportIncidentAsync(issue.Id, 2);

        await using var db = fixture.CreateDb();
        var message = await db.NotificationOutbox.SingleAsync(outbox =>
            outbox.DedupeKey == $"incident:{incidentId}:incharge@chitkara.edu.in");
        Assert.Contains("head@chitkara.edu.in", message.CcAddresses);
        var mail = await new ReceiptRenderer(db, "noreply@chitkara.edu.in", [])
            .RenderAsync(message, CancellationToken.None);
        Assert.Contains("head@chitkara.edu.in", mail.Cc.Mailboxes.Select(address => address.Address));
        Assert.Contains("Notes: test", Assert.IsType<TextPart>(mail.Body).Text);
    }

    [Fact]
    public async Task IncidentReport_SkipsAbsentInchargesAndFallsBackToDepartmentHead()
    {
        var item = await fixture.CreateItemAsync(10, averageUnitCost: 1);
        var issue = await fixture.IssueAsync([new(item, 2, null)]);
        var headId = Guid.CreateVersion7();

        await using (var db = fixture.CreateDb())
        {
            var dept = await db.Departments.SingleAsync();
            db.StaffUsers.Add(new StaffUser { Id = headId, Email = "head@chitkara.edu.in", FullName = "Head" });
            db.StaffDepartmentRoles.Add(new StaffDepartmentRole
            {
                UserId = headId,
                DepartmentId = dept.Id,
                Role = DepartmentRole.DepartmentHead
            });
            var role = await db.StaffLabRoles.SingleAsync(r => r.UserId == fixture.InchargeId);
            role.AbsentUntil = new DateTime(2026, 12, 9, 6, 0, 0, DateTimeKind.Utc);
            await db.SaveChangesAsync();
        }

        try
        {
            var incidentId = await fixture.ReportIncidentAsync(issue.Id, 1);

            await using var db = fixture.CreateDb();
            Assert.False(await db.NotificationOutbox.AnyAsync(outbox =>
                outbox.DedupeKey == $"incident:{incidentId}:incharge@chitkara.edu.in"));
            Assert.True(await db.NotificationOutbox.AnyAsync(outbox =>
                outbox.DedupeKey == $"incident:{incidentId}:head@chitkara.edu.in"));
        }
        finally
        {
            await using var db = fixture.CreateDb();
            var role = await db.StaffLabRoles.SingleAsync(r => r.UserId == fixture.InchargeId);
            role.AbsentUntil = null;
            var headRole = await db.StaffDepartmentRoles.SingleOrDefaultAsync(r => r.UserId == headId);
            if (headRole is not null) db.StaffDepartmentRoles.Remove(headRole);
            var headUser = await db.StaffUsers.SingleOrDefaultAsync(u => u.Id == headId);
            if (headUser is not null) db.StaffUsers.Remove(headUser);
            await db.SaveChangesAsync();
        }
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

    [Fact]
    public async Task ConsumableSettlement_RecordsReturnAndConsumptionOnce()
    {
        var item = await fixture.CreateItemAsync(500, kind: ItemKind.Consumable, unitCode: "m");
        var issue = await fixture.IssueAsync([new(item, 10, null)]);
        var lineId = await fixture.GetLineIdAsync(issue.Id, item);
        var result = await fixture.ReturnAsync(lineId, 6);
        Assert.Equal(4, result.QuantityConsumed);
        Assert.Equal(IssueLineStatus.Closed, result.LineStatus);
        Assert.Equal(IssueStatus.Closed, result.IssueStatus);
        var error = await Assert.ThrowsAsync<IssueConflictException>(() => fixture.ReturnAsync(lineId, 6));
        Assert.Equal("line_closed", error.Code);
        await using var db = fixture.CreateDb();
        var saved = await db.Items.SingleAsync(i => i.Id == item);
        Assert.Equal(496, saved.AvailableQty);
        Assert.Equal(496, saved.TotalQty);
        var ledger = await db.StockLedger.Where(l => l.ItemId == item && l.Action != StockAction.OpeningBalance)
            .OrderBy(l => l.Sequence).ToListAsync();
        Assert.Collection(ledger,
            row => { Assert.Equal(StockAction.Issue, row.Action); Assert.Equal(-10, row.DeltaAvailable); },
            row => { Assert.Equal(StockAction.Return, row.Action); Assert.Equal(6, row.DeltaAvailable); },
            row => { Assert.Equal(StockAction.Consume, row.Action); Assert.Equal(-4, row.DeltaTotal); });
        Assert.Single(await db.NotificationOutbox.Where(o => o.DedupeKey == $"return-receipt:{issue.Id}").ToListAsync());
    }

    [Fact]
    public async Task Returnables_RejectFractionsAndSupportPartialReturns()
    {
        var item = await fixture.CreateItemAsync(5);
        var issue = await fixture.IssueAsync([new(item, 3, null)]);
        var line = await fixture.GetLineIdAsync(issue.Id, item);
        await Assert.ThrowsAsync<DomainException>(() => fixture.ReturnAsync(line, 0.5m));
        var partial = await fixture.ReturnAsync(line, 1);
        Assert.Equal(IssueStatus.PartiallyReturned, partial.IssueStatus);
        Assert.Equal(IssueLineStatus.Open, partial.LineStatus);
        var closed = await fixture.ReturnAsync(line, 2);
        Assert.Equal(IssueStatus.Closed, closed.IssueStatus);
        await using var db = fixture.CreateDb();
        Assert.Equal(5, (await db.Items.SingleAsync(i => i.Id == item)).AvailableQty);
    }

    [Fact]
    public async Task SerialisedReturn_RestoresAssetAndRecordsItInLedger()
    {
        var (item, asset) = await fixture.CreateAssetAsync();
        var issue = await fixture.IssueAsync([new(item, 1, asset)]);
        await fixture.ReturnAsync(await fixture.GetLineIdAsync(issue.Id, item), 1);
        await using var db = fixture.CreateDb();
        Assert.Equal(AssetUnitStatus.Available, (await db.AssetUnits.SingleAsync(a => a.Id == asset)).Status);
        var row = await db.StockLedger.SingleAsync(l => l.ItemId == item && l.Action == StockAction.Return);
        Assert.Equal(asset, row.AssetUnitId);
    }

    [Fact]
    public async Task UnmappedCourse_ThrowsInvalidCourse_WhileMappedCourseSucceeds()
    {
        var item = await fixture.CreateItemAsync(5);
        var unmappedCourseId = await fixture.CreateCourseAsync("UNMAPPED-1", mapToLab: false);
        var mappedCourseId = await fixture.CreateCourseAsync("MAPPED-1", mapToLab: true);

        var error = await Assert.ThrowsAsync<IssueConflictException>(
            () => fixture.IssueAsync([new(item, 1, null)], courseId: unmappedCourseId));
        Assert.Equal("invalid_course", error.Code);

        var success = await fixture.IssueAsync([new(item, 1, null)], courseId: mappedCourseId);
        await using var db = fixture.CreateDb();
        var savedIssue = await db.Issues.SingleAsync(i => i.Id == success.Id);
        Assert.Equal(mappedCourseId, savedIssue.CourseId);
    }

    [Fact]
    public async Task ConcurrentSettlements_OnlyOneSucceeds()
    {
        var item = await fixture.CreateItemAsync(10, kind: ItemKind.Consumable, unitCode: "m");
        var issue = await fixture.IssueAsync([new(item, 10, null)]);
        var line = await fixture.GetLineIdAsync(issue.Id, item);
        async Task<bool> Settle()
        {
            try { await fixture.ReturnAsync(line, 6); return true; }
            catch (IssueConflictException e) when (e.Code == "line_closed") { return false; }
        }
        var results = await Task.WhenAll(Settle(), Settle());
        Assert.Single(results, x => x);
        Assert.Single(results, x => !x);
        await using var db = fixture.CreateDb();
        Assert.Equal(6, (await db.Items.SingleAsync(i => i.Id == item)).AvailableQty);
        Assert.Equal(1, await db.StockLedger.CountAsync(l => l.ItemId == item && l.Action == StockAction.Consume));
    }

    [Fact]
    public async Task ConcurrentReturnsOnDifferentLines_CloseIssueOnce()
    {
        var first = await fixture.CreateItemAsync(1);
        var second = await fixture.CreateItemAsync(1);
        var issue = await fixture.IssueAsync([new(first, 1, null), new(second, 1, null)]);
        var firstLine = await fixture.GetLineIdAsync(issue.Id, first);
        var secondLine = await fixture.GetLineIdAsync(issue.Id, second);
        await Task.WhenAll(fixture.ReturnAsync(firstLine, 1), fixture.ReturnAsync(secondLine, 1));
        await using var db = fixture.CreateDb();
        Assert.Equal(IssueStatus.Closed, (await db.Issues.SingleAsync(i => i.Id == issue.Id)).Status);
        Assert.Single(await db.NotificationOutbox.Where(o => o.DedupeKey == $"return-receipt:{issue.Id}").ToListAsync());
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

    private async Task AssertConservationAsync(Guid itemId)
    {
        await using var db = fixture.CreateDb();
        var item = await db.Items.SingleAsync(candidate => candidate.Id == itemId);
        var openLines = await db.IssueLines.Where(line =>
            line.ItemId == itemId && line.LineStatus == IssueLineStatus.Open).ToListAsync();
        var reportedIncidentQuantity = await db.Incidents
            .Where(incident => db.IssueLines.Any(line =>
                line.Id == incident.IssueLineId && line.ItemId == itemId) &&
                incident.Status == IncidentStatus.Reported)
            .SumAsync(incident => (decimal?)incident.Quantity) ?? 0;
        var outstanding = openLines.Sum(StockMath.Out) + reportedIncidentQuantity;

        Assert.InRange(item.AvailableQty, 0, item.TotalQty);
        Assert.Equal(item.TotalQty - item.AvailableQty, outstanding);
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
    private readonly Guid inchargeId = Guid.CreateVersion7();
    private static readonly TimeProvider Clock = new FixedClock();
    public Guid InchargeId => inchargeId;

    public async Task InitializeAsync()
    {
        await postgres.StartAsync();
        await using var db = CreateDb();
        await db.Database.MigrateAsync();
        db.Departments.Add(new Department
        {
            Id = departmentId, Code = "TEST", Name = "Test", HodEmail = "head@chitkara.edu.in",
            WriteoffEscalationValue = 15
        });
        db.Labs.Add(new Lab { Id = labId, DepartmentId = departmentId, Code = "TEST-LAB", ShortCode = "TEST", Name = "Test", Location = "Test" });
        db.Students.Add(new Student { Id = studentId, RollNo = "2110999999", Email = "student@chitkara.edu.in", FullName = "Student", Program = "Test", Batch = "2026" });
        db.StaffUsers.Add(new StaffUser { Id = staffId, Email = "staff@chitkara.edu.in", FullName = "Staff" });
        db.StaffUsers.Add(new StaffUser { Id = inchargeId, Email = "incharge@chitkara.edu.in", FullName = "Incharge" });
        db.StaffLabRoles.Add(new StaffLabRole { UserId = staffId, LabId = labId, Role = LabRole.LabAttendant });
        db.StaffLabRoles.Add(new StaffLabRole { UserId = inchargeId, LabId = labId, Role = LabRole.LabIncharge });
        db.Units.Add(new Unit { Code = "pcs", Label = "pieces", AllowsFraction = false });
        db.Units.Add(new Unit { Code = "m", Label = "metres", AllowsFraction = true });
        db.LabSettings.Add(new LabSettings { WorkingDays = [1, 2, 3, 4, 5, 6, 7] });
        await db.SaveChangesAsync();
    }

    public AppDbContext CreateDb() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseNpgsql(postgres.GetConnectionString()).UseSnakeCaseNamingConvention().Options);

    public async Task<Guid> CreateItemAsync(decimal quantity, decimal? limit = null,
        ItemKind kind = ItemKind.Returnable, string unitCode = "pcs", ItemTracking tracking = ItemTracking.Bulk,
        decimal averageUnitCost = 0)
    {
        await using var db = CreateDb();
        var item = new Item
        {
            LabId = labId, Sku = Guid.NewGuid().ToString("N"), Name = "Test item", Category = "Test",
            Kind = kind, Tracking = tracking, UnitCode = unitCode, MaxQtyPerStudent = limit,
            AverageUnitCost = averageUnitCost
        };
        db.Items.Add(item);
        await db.SaveChangesAsync();
        await new LedgerWriter(db).ApplyAsync(item, null, StockAction.OpeningBalance,
            quantity, quantity, "test", Guid.NewGuid(), departmentId);
        await db.SaveChangesAsync();
        return item.Id;
    }

    public async Task<(Guid Item, Guid Asset)> CreateAssetAsync()
    {
        var item = await CreateItemAsync(1, tracking: ItemTracking.Serialised);
        await using var db = CreateDb();
        var asset = new AssetUnit { ItemId = item, LabId = labId, AssetTag = Guid.NewGuid().ToString("N") };
        db.AssetUnits.Add(asset);
        await db.SaveChangesAsync();
        return (item, asset.Id);
    }

    public async Task<Guid> GetLineIdAsync(Guid issueId, Guid itemId)
    {
        await using var db = CreateDb();
        return await db.IssueLines.Where(l => l.IssueId == issueId && l.ItemId == itemId)
            .Select(l => l.Id).SingleAsync();
    }

    public async Task<LineResult> ReturnAsync(Guid lineId, decimal quantity)
    {
        await using var db = CreateDb();
        var current = new TestUser(staffId);
        var permissions = new PermissionService(db, new PermissionCache());
        var service = new StockService(db, new LabGuard(current, permissions), current, new LedgerWriter(db), Clock);
        var runner = new TxRunner(db, NullLogger<TxRunner>.Instance);
        return await runner.RunAsync(new DatabaseScope([labId], false),
            token => service.ReturnAsync(lineId, new ReturnCommand(quantity), cancellationToken: token));
    }

    public async Task<Guid> CreateCourseAsync(string code, bool mapToLab)
    {
        await using var db = CreateDb();
        var course = new Course
        {
            DepartmentId = departmentId,
            CourseCode = code,
            CourseName = $"Course {code}",
            Vertical = "Test",
            IsActive = true
        };
        db.Courses.Add(course);
        if (mapToLab)
        {
            db.LabCourseMappings.Add(new LabCourseMapping { LabId = labId, CourseId = course.Id });
        }

        await db.SaveChangesAsync();
        return course.Id;
    }

    public async Task<IssueResult> IssueAsync(IReadOnlyList<CreateIssueLine> lines, bool rollBack = false, Guid? courseId = null)
    {
        await using var db = CreateDb();
        var current = new TestUser(staffId);
        var permissions = new PermissionService(db, new PermissionCache());
        var service = new StockService(db, new LabGuard(current, permissions), current, new LedgerWriter(db), Clock);
        var runner = new TxRunner(db, NullLogger<TxRunner>.Instance);
        return await runner.RunAsync(new DatabaseScope([labId], false), async token =>
        {
            var result = await service.IssueAsync(labId, new CreateIssueCommand(studentId, courseId,
                IdentificationMethod.RollNoTyped, null, null, lines), cancellationToken: token);
            if (rollBack) throw new InvalidOperationException("Test rollback after save.");
            return result;
        });
    }

    public async Task<Guid> ReportIncidentAsync(Guid issueId, decimal quantity, Guid? actorId = null)
    {
        await using var db = CreateDb();
        var lineId = await db.IssueLines.Where(line => line.IssueId == issueId)
            .Select(line => line.Id).SingleAsync();
        var current = new TestUser(actorId ?? staffId);
        var permissions = new PermissionService(db, new PermissionCache());
        var service = new StockService(db, new LabGuard(current, permissions), current, new LedgerWriter(db), Clock);
        var runner = new TxRunner(db, NullLogger<TxRunner>.Instance);
        var incident = await runner.RunAsync(new DatabaseScope([labId], false),
            token => service.ReportIncidentAsync(lineId,
                new ReportIncidentCommand(IncidentType.Damaged, quantity, "test"),
                cancellationToken: token));
        return incident.Id;
    }

    public async Task<(IncidentStatus Status, Guid? DecidedBy)> DecideIncidentAsync(
        Guid incidentId, IncidentDecision decision, Guid? actorId = null)
    {
        await using var db = CreateDb();
        var current = new TestUser(actorId ?? inchargeId);
        var permissions = new PermissionService(db, new PermissionCache());
        var service = new StockService(db, new LabGuard(current, permissions), current, new LedgerWriter(db), Clock);
        var runner = new TxRunner(db, NullLogger<TxRunner>.Instance);
        var result = await runner.RunAsync(new DatabaseScope([labId], false),
            token => service.DecideIncidentAsync(incidentId,
                new DecideIncidentCommand(decision, "test decision"),
                cancellationToken: token));
        return (result.Status, actorId ?? inchargeId);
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
