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

public sealed class PurchaseOrderTests(PurchaseOrderFixture fixture) : IClassFixture<PurchaseOrderFixture>
{
    [Fact]
    public async Task RequestedPurchaseOrderCannotBeReceived()
    {
        var itemId = await fixture.CreateItemAsync(0, 0);
        var (purchaseOrderId, lineId) = await fixture.CreateOrderAsync(itemId, 5);
        await fixture.RequestAsync(purchaseOrderId);

        var error = await Assert.ThrowsAsync<PurchaseOrderConflictException>(() =>
            fixture.ReceiveAsync(purchaseOrderId, [new(lineId, 2, 3, null)]));

        Assert.Equal("purchase_order_not_approved", error.Code);
        await using var db = fixture.CreateDb();
        Assert.Equal(0, (await db.Items.SingleAsync(item => item.Id == itemId)).TotalQty);
        Assert.Empty(await db.StockLedger.Where(entry => entry.ItemId == itemId).ToListAsync());
        Assert.Equal(PurchaseOrderStatus.Requested,
            (await db.PurchaseOrders.SingleAsync(po => po.Id == purchaseOrderId)).Status);
    }

    [Fact]
    public async Task PartialReceiptsUpdateQuantitiesAndStatusUntilFullyReceived()
    {
        var itemId = await fixture.CreateItemAsync(0, 0);
        var (purchaseOrderId, lineId) = await fixture.CreateOrderAsync(itemId, 5);
        await fixture.RequestAsync(purchaseOrderId);
        await fixture.ApproveAsync(purchaseOrderId);

        var firstReceipt = await fixture.ReceiveAsync(purchaseOrderId, [new(lineId, 2, 3, null)]);
        Assert.Equal(PurchaseOrderStatus.PartiallyReceived, firstReceipt.Status);
        await using (var db = fixture.CreateDb())
        {
            Assert.Equal(2, (await db.PurchaseOrderLines.SingleAsync(line => line.Id == lineId)).QuantityReceived);
            Assert.Equal(2, (await db.Items.SingleAsync(item => item.Id == itemId)).TotalQty);
            Assert.Single(await db.StockLedger.Where(entry =>
                entry.ItemId == itemId && entry.Action == StockAction.GoodsReceipt).ToListAsync());
        }

        var finalReceipt = await fixture.ReceiveAsync(purchaseOrderId, [new(lineId, 3, 3, null)]);
        Assert.Equal(PurchaseOrderStatus.Received, finalReceipt.Status);
        await using var finalDb = fixture.CreateDb();
        var item = await finalDb.Items.SingleAsync(candidate => candidate.Id == itemId);
        Assert.Equal(5, item.TotalQty);
        Assert.Equal(5, item.AvailableQty);
        Assert.Equal(3, item.AverageUnitCost);
        Assert.Equal(2, await finalDb.StockLedger.CountAsync(entry =>
            entry.ItemId == itemId && entry.Action == StockAction.GoodsReceipt));
    }

    [Fact]
    public async Task ReceiptRecomputesMovingWeightedAverageCost()
    {
        var itemId = await fixture.CreateItemAsync(10, 2);
        var (purchaseOrderId, lineId) = await fixture.CreateOrderAsync(itemId, 5);
        await fixture.RequestAsync(purchaseOrderId);
        await fixture.ApproveAsync(purchaseOrderId);

        await fixture.ReceiveAsync(purchaseOrderId, [new(lineId, 5, 3, null)]);

        await using var db = fixture.CreateDb();
        Assert.Equal(2.3333m, (await db.Items.SingleAsync(item => item.Id == itemId)).AverageUnitCost);
        var receipt = await db.StockLedger.SingleAsync(entry =>
            entry.ItemId == itemId && entry.Action == StockAction.GoodsReceipt);
        Assert.EndsWith(": received 5 at 3 each", receipt.Notes);
        // The ordered (quoted) cost on the PO line is not overwritten by the actual receipt cost.
        Assert.Equal(1m, (await db.PurchaseOrderLines.SingleAsync(line => line.Id == lineId)).UnitCost);
    }

    [Fact]
    public async Task SerialisedReceiptCreatesOneAvailableAssetPerTag()
    {
        var itemId = await fixture.CreateItemAsync(0, 0, ItemTracking.Serialised);
        var (purchaseOrderId, lineId) = await fixture.CreateOrderAsync(itemId, 2);
        await fixture.RequestAsync(purchaseOrderId);
        await fixture.ApproveAsync(purchaseOrderId);

        await fixture.ReceiveAsync(purchaseOrderId,
            [new(lineId, 2, 125.50m, ["ASSET-PO-001", "ASSET-PO-002"])]);

        await using var db = fixture.CreateDb();
        var assets = await db.AssetUnits.Where(asset => asset.ItemId == itemId).OrderBy(asset => asset.AssetTag).ToListAsync();
        Assert.Equal(["ASSET-PO-001", "ASSET-PO-002"], assets.Select(asset => asset.AssetTag));
        Assert.All(assets, asset =>
        {
            Assert.Equal(AssetUnitStatus.Available, asset.Status);
            Assert.Equal(125.50m, asset.AcquisitionCost);
        });
        Assert.Single(await db.StockLedger.Where(entry =>
            entry.ItemId == itemId && entry.Action == StockAction.GoodsReceipt).ToListAsync());
    }

    [Fact]
    public async Task RequesterCannotApproveAndUnauthorizedRoleCannotRequest()
    {
        var itemId = await fixture.CreateItemAsync(0, 0);
        await Assert.ThrowsAsync<ForbiddenException>(() => fixture.CreateAsAttendantAsync(itemId));

        var (purchaseOrderId, _) = await fixture.CreateOrderAsInchargeAsync(itemId);
        await fixture.RequestAsInchargeAsync(purchaseOrderId);
        var error = await Assert.ThrowsAsync<PurchaseOrderConflictException>(() =>
            fixture.ApproveAsInchargeAsync(purchaseOrderId));
        Assert.Equal("requester_cannot_approve", error.Code);
    }
}

public sealed class PurchaseOrderFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:18.7-bookworm")
        .WithDatabase("labsoft").WithUsername("labsoft_owner").WithPassword("labsoft_test_password").Build();
    private readonly Guid departmentId = Guid.CreateVersion7();
    private readonly Guid labId = Guid.CreateVersion7();
    private readonly Guid instructorId = Guid.CreateVersion7();
    private readonly Guid inchargeId = Guid.CreateVersion7();
    private readonly Guid attendantId = Guid.CreateVersion7();
    private readonly TimeProvider clock = new PurchaseOrderClock();

    public async Task InitializeAsync()
    {
        await postgres.StartAsync();
        await using var db = CreateDb();
        await db.Database.MigrateAsync();
        db.Departments.Add(new Department { Id = departmentId, Code = "PO-TEST", Name = "PO test" });
        db.Labs.Add(new Lab
        {
            Id = labId, DepartmentId = departmentId, Code = "PO-LAB", ShortCode = "PO",
            Name = "PO lab", Location = "Test"
        });
        db.StaffUsers.AddRange(
            new StaffUser { Id = instructorId, Email = "po-instructor@chitkara.edu.in", FullName = "Requester" },
            new StaffUser { Id = inchargeId, Email = "po-incharge@chitkara.edu.in", FullName = "Approver" },
            new StaffUser { Id = attendantId, Email = "po-attendant@chitkara.edu.in", FullName = "Attendant" });
        db.StaffLabRoles.AddRange(
            new StaffLabRole { UserId = instructorId, LabId = labId, Role = LabRole.LabInstructor },
            new StaffLabRole { UserId = inchargeId, LabId = labId, Role = LabRole.LabIncharge },
            new StaffLabRole { UserId = attendantId, LabId = labId, Role = LabRole.LabAttendant });
        db.Units.Add(new Unit { Code = "pcs", Label = "pieces", AllowsFraction = false });
        await db.SaveChangesAsync();
    }

    public AppDbContext CreateDb() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseNpgsql(postgres.GetConnectionString()).UseSnakeCaseNamingConvention().Options);

    public async Task<Guid> CreateItemAsync(decimal quantity, decimal averageCost, ItemTracking tracking = ItemTracking.Bulk)
    {
        await using var db = CreateDb();
        var item = new Item
        {
            LabId = labId, Sku = Guid.NewGuid().ToString("N"), Name = "Purchase item", Category = "Test",
            Kind = ItemKind.Returnable, Tracking = tracking, UnitCode = "pcs", AverageUnitCost = averageCost
        };
        db.Items.Add(item);
        await db.SaveChangesAsync();
        if (quantity > 0)
        {
            await new LedgerWriter(db).ApplyAsync(item, null, StockAction.OpeningBalance,
                quantity, quantity, "test", Guid.NewGuid(), departmentId);
            await db.SaveChangesAsync();
        }
        return item.Id;
    }

    public async Task<(Guid PurchaseOrderId, Guid LineId)> CreateOrderAsync(Guid itemId, decimal quantity)
        => await CreateOrderAsync(instructorId, itemId, quantity);

    public async Task<(Guid PurchaseOrderId, Guid LineId)> CreateOrderAsInchargeAsync(Guid itemId)
        => await CreateOrderAsync(inchargeId, itemId, 1);

    private async Task<(Guid PurchaseOrderId, Guid LineId)> CreateOrderAsync(
        Guid requesterId, Guid itemId, decimal quantity)
    {
        var result = await RunAsAsync(requesterId, async (service, token) =>
        {
            var purchaseOrder = await service.CreateAsync(labId, new CreatePurchaseOrderCommand(
                $"PO-{Guid.NewGuid():N}", "Test vendor", null, [new(itemId, quantity, 1)]), token);
            await service.UpdateDraftAsync(purchaseOrder.Id,
                new UpdatePurchaseOrderCommand("Updated vendor", "Draft edit", [new(itemId, quantity, 1)]), token);
            return purchaseOrder.Id;
        });
        await using var db = CreateDb();
        return (result, await db.PurchaseOrderLines.Where(line => line.PoId == result)
            .Select(line => line.Id).SingleAsync());
    }

    public Task RequestAsync(Guid id) =>
        RunAsAsync(instructorId, (service, token) => service.RequestAsync(id, token));

    public Task RequestAsInchargeAsync(Guid id) =>
        RunAsAsync(inchargeId, (service, token) => service.RequestAsync(id, token));

    public Task ApproveAsync(Guid id) =>
        RunAsAsync(inchargeId, (service, token) => service.ApproveAsync(id, token));

    public Task<GoodsReceiptResult> ReceiveAsync(Guid id, IReadOnlyList<GoodsReceiptLine> lines) =>
        RunAsAsync(inchargeId,
            (service, token) => service.ReceiveAsync(id, new GoodsReceiptCommand(lines), cancellationToken: token));

    public Task<PurchaseOrderResult> CreateAsAttendantAsync(Guid itemId) =>
        RunAsAsync(attendantId, (service, token) => service.CreateAsync(labId, new CreatePurchaseOrderCommand(
            $"PO-{Guid.NewGuid():N}", "Test vendor", null, [new(itemId, 1, 1)]), token));

    public Task ApproveAsInchargeAsync(Guid id) =>
        RunAsAsync(inchargeId, (service, token) => service.ApproveAsync(id, token));

    private async Task<T> RunAsAsync<T>(
        Guid userId, Func<PurchaseOrderService, CancellationToken, Task<T>> operation)
    {
        await using var db = CreateDb();
        var currentUser = new TestUser(userId);
        var guard = new LabGuard(currentUser, new PermissionService(db, new PermissionCache()));
        var service = new PurchaseOrderService(db, guard, currentUser, new LedgerWriter(db), clock);
        return await new TxRunner(db, NullLogger<TxRunner>.Instance).RunAsync(
            new DatabaseScope([labId], false), token => operation(service, token));
    }

    private Task RunAsAsync(Guid userId, Func<PurchaseOrderService, CancellationToken, Task> operation) =>
        RunAsAsync<object?>(userId, async (service, token) =>
        {
            await operation(service, token);
            return null;
        });

    public async Task DisposeAsync() => await postgres.DisposeAsync();

    private sealed class TestUser(Guid id) : ICurrentUser
    {
        public Guid UserId => id;
        public bool IsStudent => false;
    }

    private sealed class PurchaseOrderClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 10, 5, 0, 0, TimeSpan.Zero);
    }
}
