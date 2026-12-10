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

public sealed class StocktakeTests(StocktakeFixture fixture) : IClassFixture<StocktakeFixture>
{
    [Fact]
    public async Task ApplyBulkCounts_ReconcilesAndWritesOneLedgerRowPerChangedItem()
    {
        var reduced = await fixture.CreateBulkItemAsync(10, 10);
        var increased = await fixture.CreateBulkItemAsync(10, 10);
        var unchanged = await fixture.CreateBulkItemAsync(10, 10);
        var stocktakeId = await fixture.CreateStocktakeAsync([
            new(reduced, 3, null),
            new(increased, 11, null),
            new(unchanged, 10, null)
        ]);

        var result = await fixture.ApplyAsync(stocktakeId, fixture.InchargeId, "Verified shelf count");

        await using var db = fixture.CreateDb();
        var quantities = await db.Items.AsNoTracking().Where(item =>
                item.Id == reduced || item.Id == increased || item.Id == unchanged)
            .ToDictionaryAsync(item => item.Id, item => (item.TotalQty, item.AvailableQty));
        Assert.Equal((3m, 3m), quantities[reduced]);
        Assert.Equal((11m, 11m), quantities[increased]);
        Assert.Equal((10m, 10m), quantities[unchanged]);
        Assert.Equal(2, result.Adjustments.Count);

        var entries = await db.StockLedger.AsNoTracking()
            .Where(entry => entry.ReferenceType == "Stocktake" && entry.ReferenceId == stocktakeId)
            .ToListAsync();
        Assert.Equal(2, entries.Count);
        Assert.Equal(new[] { reduced, increased }.Order().ToArray(),
            entries.Select(entry => entry.ItemId).Order().ToArray());
        Assert.All(entries, entry =>
        {
            Assert.Equal(StockAction.StocktakeAdjustment, entry.Action);
            Assert.Equal(entry.DeltaTotal, entry.DeltaAvailable);
            Assert.Contains("Verified shelf count", entry.Notes, StringComparison.Ordinal);
        });
        Assert.Equal(1, await db.AdminAuditLog.CountAsync(entry =>
            entry.Entity == "stocktakes" && entry.EntityId == stocktakeId && entry.Action == "StocktakeApplied"));
    }

    [Fact]
    public async Task ApplySerialisedCounts_WritesOneLedgerRowPerChangedAssetAndReturnsWarnings()
    {
        var assets = await fixture.CreateSerialisedItemAsync();
        var stocktakeId = await fixture.CreateStocktakeAsync([
            new(assets.ItemId, null, [assets.Available[0], assets.Available[1], assets.WrittenOff, assets.Issued])
        ]);

        var result = await fixture.ApplyAsync(stocktakeId, fixture.InchargeId, "Reconcile scanned assets");

        await using var db = fixture.CreateDb();
        var states = await db.AssetUnits.AsNoTracking().Where(asset =>
                asset.Id == assets.Available[2] || asset.Id == assets.WrittenOff || asset.Id == assets.Issued)
            .ToDictionaryAsync(asset => asset.Id, asset => asset.Status);
        Assert.Equal(AssetUnitStatus.WrittenOff, states[assets.Available[2]]);
        Assert.Equal(AssetUnitStatus.Available, states[assets.WrittenOff]);
        Assert.Equal(AssetUnitStatus.Issued, states[assets.Issued]);
        Assert.Single(result.Warnings);
        Assert.Equal(assets.Issued, result.Warnings[0].AssetUnitId);

        var entries = await db.StockLedger.AsNoTracking()
            .Where(entry => entry.ReferenceType == "Stocktake" && entry.ReferenceId == stocktakeId)
            .ToListAsync();
        Assert.Equal(2, entries.Count);
        Assert.All(entries, entry => Assert.NotNull(entry.AssetUnitId));
        Assert.Equal(new[] { assets.Available[2], assets.WrittenOff }.Order().ToArray(),
            entries.Select(entry => entry.AssetUnitId!.Value).Order().ToArray());
        Assert.Equal(new[] { -1m, 1m }, entries.Select(entry => entry.DeltaAvailable).Order().ToArray());
        Assert.Equal(3m, (await db.Items.SingleAsync(item => item.Id == assets.ItemId)).AvailableQty);
    }

    [Fact]
    public async Task IssueAndReturnBetweenCountAndApply_ArePreserved()
    {
        var issueItem = await fixture.CreateBulkItemAsync(8, 6);
        var returnItem = await fixture.CreateBulkItemAsync(5, 4);
        var issueStocktake = await fixture.CreateStocktakeAsync([new(issueItem, 5, null)]);
        var returnStocktake = await fixture.CreateStocktakeAsync([new(returnItem, 5, null)]);
        await fixture.ApplyStockChangeAsync(issueItem, StockAction.Issue, 0, -1);
        await fixture.ApplyStockChangeAsync(returnItem, StockAction.Return, 0, 1);

        var reviewed = await fixture.GetAsync(issueStocktake);
        Assert.True(Assert.Single(reviewed.Lines).MovedSinceCount);
        await fixture.ApplyAsync(issueStocktake, fixture.InchargeId, "Apply after issue");
        await fixture.ApplyAsync(returnStocktake, fixture.InchargeId, "Apply after return");

        await using var db = fixture.CreateDb();
        var issued = await db.Items.AsNoTracking().SingleAsync(item => item.Id == issueItem);
        var returned = await db.Items.AsNoTracking().SingleAsync(item => item.Id == returnItem);
        Assert.Equal((7m, 4m), (issued.TotalQty, issued.AvailableQty));
        Assert.Equal((6m, 6m), (returned.TotalQty, returned.AvailableQty));
    }

    [Fact]
    public async Task ApplySecondStocktake_AfterAnotherStocktakeAdjustedItem_ThrowsSuperseded()
    {
        var itemId = await fixture.CreateBulkItemAsync(5, 5);
        var earlier = await fixture.CreateStocktakeAsync([new(itemId, 4, null)]);
        var later = await fixture.CreateStocktakeAsync([new(itemId, 3, null)]);

        await fixture.ApplyAsync(earlier, fixture.InchargeId, "Apply first count");
        var exception = await Assert.ThrowsAsync<StocktakeException>(
            () => fixture.ApplyAsync(later, fixture.InchargeId, "Apply stale count"));

        Assert.Equal("stocktake_superseded", exception.Code);
        await using var db = fixture.CreateDb();
        var item = await db.Items.AsNoTracking().SingleAsync(record => record.Id == itemId);
        Assert.Equal((4m, 4m), (item.TotalQty, item.AvailableQty));
        Assert.Equal(1, await db.StockLedger.CountAsync(entry =>
            entry.ItemId == itemId && entry.Action == StockAction.StocktakeAdjustment));
        Assert.Equal(StocktakeStatus.Draft, (await db.Stocktakes.AsNoTracking()
            .SingleAsync(record => record.Id == later)).Status);
    }

    [Fact]
    public async Task CreateStocktake_WithAssetScannedUnderAnotherItem_IsRefused()
    {
        var first = await fixture.CreateSerialisedItemAsync();
        var second = await fixture.CreateSerialisedItemAsync();

        var exception = await Assert.ThrowsAsync<StocktakeException>(() => fixture.CreateStocktakeAsync([
            new(first.ItemId, null, [first.Available[0], second.Available[0]]),
            new(second.ItemId, null, [second.Available[1], second.Available[2]])
        ]));

        Assert.Equal("invalid_asset_units", exception.Code);
    }
}

public sealed class StocktakeFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:18.7-bookworm")
        .WithDatabase("labsoft").WithUsername("labsoft_owner").WithPassword("labsoft_test_password").Build();
    private readonly Guid departmentId = Guid.CreateVersion7();
    private readonly Guid labId = Guid.CreateVersion7();
    private readonly Guid attendantId = Guid.CreateVersion7();
    private readonly Guid inchargeId = Guid.CreateVersion7();
    public Guid InchargeId => inchargeId;

    public async Task InitializeAsync()
    {
        await postgres.StartAsync();
        await using var db = CreateDb();
        await db.Database.MigrateAsync();
        db.Departments.Add(new Department { Id = departmentId, Code = "STOCKTAKE", Name = "Stocktake" });
        db.Labs.Add(new Lab
        {
            Id = labId, DepartmentId = departmentId, Code = "STOCKTAKE-LAB", ShortCode = "ST",
            Name = "Stocktake lab", Location = "Test"
        });
        db.StaffUsers.AddRange(
            new StaffUser { Id = attendantId, Email = "attendant@chitkara.edu.in", FullName = "Attendant" },
            new StaffUser { Id = inchargeId, Email = "incharge@chitkara.edu.in", FullName = "Incharge" });
        db.StaffLabRoles.AddRange(
            new StaffLabRole { UserId = attendantId, LabId = labId, Role = LabRole.LabAttendant },
            new StaffLabRole { UserId = inchargeId, LabId = labId, Role = LabRole.LabIncharge });
        db.Units.Add(new Unit { Code = "pcs", Label = "pieces", AllowsFraction = false });
        await db.SaveChangesAsync();
    }

    public AppDbContext CreateDb() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseNpgsql(postgres.GetConnectionString()).UseSnakeCaseNamingConvention().Options);

    public async Task<Guid> CreateBulkItemAsync(decimal total, decimal available)
    {
        var itemId = Guid.CreateVersion7();
        await WithServiceAsync(attendantId, async (db, _, _, writer, token) =>
        {
            var item = new Item
            {
                Id = itemId, LabId = labId, Sku = Guid.NewGuid().ToString("N"), Name = "Bulk item",
                Category = "Test", Kind = ItemKind.Returnable, Tracking = ItemTracking.Bulk, UnitCode = "pcs"
            };
            db.Items.Add(item);
            await writer.ApplyAsync(item, null, StockAction.OpeningBalance, total, available,
                "Test", itemId, departmentId, attendantId, cancellationToken: token);
            await db.SaveChangesAsync(token);
            return true;
        });
        return itemId;
    }

    public async Task<SerialisedItem> CreateSerialisedItemAsync()
    {
        var itemId = Guid.CreateVersion7();
        var availableIds = Enumerable.Range(0, 3).Select(_ => Guid.CreateVersion7()).ToArray();
        var issuedId = Guid.CreateVersion7();
        var writtenOffId = Guid.CreateVersion7();
        await WithServiceAsync(attendantId, async (db, _, _, writer, token) =>
        {
            var item = new Item
            {
                Id = itemId, LabId = labId, Sku = Guid.NewGuid().ToString("N"), Name = "Serialised item",
                Category = "Test", Kind = ItemKind.Returnable, Tracking = ItemTracking.Serialised, UnitCode = "pcs"
            };
            db.Items.Add(item);
            db.AssetUnits.AddRange(
                availableIds.Select((id, index) => new AssetUnit
                {
                    Id = id, LabId = labId, ItemId = itemId, AssetTag = $"AVAILABLE-{index}-{itemId:N}"
                }).Append(new AssetUnit
                {
                    Id = issuedId, LabId = labId, ItemId = itemId, AssetTag = $"ISSUED-{itemId:N}",
                    Status = AssetUnitStatus.Issued
                }).Append(new AssetUnit
                {
                    Id = writtenOffId, LabId = labId, ItemId = itemId, AssetTag = $"WRITTEN-OFF-{itemId:N}",
                    Status = AssetUnitStatus.WrittenOff
                }));
            await writer.ApplyAsync(item, null, StockAction.OpeningBalance, 4, 3,
                "Test", itemId, departmentId, attendantId, cancellationToken: token);
            await db.SaveChangesAsync(token);
            return true;
        });
        return new SerialisedItem(itemId, availableIds, issuedId, writtenOffId);
    }

    public async Task<Guid> CreateStocktakeAsync(IReadOnlyList<StocktakeLineInput> lines)
    {
        var result = await WithServiceAsync(attendantId, (db, service, runner, _, token) =>
            runner.RunAsync(new DatabaseScope([labId], false),
                cancellationToken => service.CreateAsync(labId,
                    new CreateStocktakeCommand(null, "Integration test", lines), null, cancellationToken), token));
        return result.Stocktake.Id;
    }

    public Task<StocktakeApplyResult> ApplyAsync(Guid id, Guid actorId, string reason) =>
        WithServiceAsync(actorId, (db, service, runner, _, token) =>
            runner.RunAsync(new DatabaseScope([labId], false),
                cancellationToken => service.ApplyAsync(id, reason, null, cancellationToken), token));

    public Task<StocktakeDetail> GetAsync(Guid id) =>
        WithServiceAsync(attendantId, (db, service, runner, _, token) =>
            runner.RunAsync(new DatabaseScope([labId], false),
                cancellationToken => service.GetAsync(id, cancellationToken), token));

    public Task<bool> ApplyStockChangeAsync(Guid itemId, StockAction action, decimal deltaTotal, decimal deltaAvailable) =>
        WithServiceAsync(attendantId, async (db, _, runner, writer, token) =>
            await runner.RunAsync(new DatabaseScope([labId], false), async cancellationToken =>
            {
                var item = await db.Items.FromSqlInterpolated(
                        $"SELECT * FROM items WHERE id = {itemId} FOR UPDATE")
                    .SingleAsync(cancellationToken);
                await writer.ApplyAsync(item, null, action, deltaTotal, deltaAvailable, "TestChange",
                    Guid.CreateVersion7(), departmentId, attendantId, cancellationToken: cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                return true;
            }, token));

    private async Task<T> WithServiceAsync<T>(
        Guid actorId,
        Func<AppDbContext, StocktakeService, TxRunner, LedgerWriter, CancellationToken, Task<T>> operation)
    {
        await using var db = CreateDb();
        var user = new TestUser(actorId);
        var permissionService = new PermissionService(db, new PermissionCache());
        var service = new StocktakeService(db, new LabGuard(user, permissionService), permissionService,
            user, new LedgerWriter(db), TimeProvider.System);
        var runner = new TxRunner(db, NullLogger<TxRunner>.Instance);
        return await operation(db, service, runner, new LedgerWriter(db), CancellationToken.None);
    }

    public async Task DisposeAsync() => await postgres.DisposeAsync();

    private sealed class TestUser(Guid id) : ICurrentUser
    {
        public Guid UserId => id;
        public bool IsStudent => false;
    }

    public sealed record SerialisedItem(Guid ItemId, Guid[] Available, Guid Issued, Guid WrittenOff);
}
