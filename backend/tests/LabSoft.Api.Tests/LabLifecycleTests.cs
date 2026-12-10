using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Ledger;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.Api.Tests;

public sealed partial class AuthenticationTests
{
    [Fact]
    public async Task Transfer_EnforcesMatchingPermissionsValuationAndReactivation()
    {
        var sourceId = Guid.CreateVersion7();
        var destinationId = Guid.CreateVersion7();
        await using (var db = NewOwnerContext())
        {
            db.Labs.Add(new Lab { Id = transferLabId, DepartmentId = departmentId, Code = "TARGET", ShortCode = "TG", Name = "Target", Location = "Test" });
            db.Units.Add(new Unit { Code = "pcs", Label = "Pieces" });
            var source = NewBulkItem(sourceId, labId, "SHARED", 5);
            var destination = NewBulkItem(destinationId, transferLabId, "SHARED", 20);
            destination.IsActive = false;
            destination.Kind = ItemKind.Returnable;
            db.Items.AddRange(source, destination);
            await db.SaveChangesAsync();
            var ledger = new LedgerWriter(db);
            await ledger.ApplyAsync(source, null, StockAction.OpeningBalance, 10, 10, "Test", sourceId, departmentId);
            await ledger.ApplyAsync(destination, null, StockAction.OpeningBalance, 5, 5, "Test", destinationId, departmentId);
            await db.SaveChangesAsync();
        }
        using var head = CreateClient();
        using var instructor = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(head, IssueToken("head@chitkara.edu.in", "head-transfer"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(instructor, IssueToken("instructor@chitkara.edu.in", "instructor-transfer"))).StatusCode);
        var body = new { fromItemId = sourceId, toLabId = transferLabId, qty = 5, reason = "Rebalance" };
        Assert.Equal(HttpStatusCode.Forbidden, (await Mutate(instructor, HttpMethod.Post, "/api/transfers", body)).StatusCode);
        var mismatch = await Mutate(head, HttpMethod.Post, "/api/transfers", body);
        Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
        Assert.Contains("kind", await mismatch.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        await using (var db = NewOwnerContext())
        {
            Assert.False((await db.Items.SingleAsync(i => i.Id == destinationId)).IsActive);
            Assert.Equal(0, await db.LabTransfers.CountAsync());
            await db.Items.Where(i => i.Id == destinationId).ExecuteUpdateAsync(s => s.SetProperty(i => i.Kind, ItemKind.Consumable));
        }
        var response = await Mutate(head, HttpMethod.Post, "/api/transfers", body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var transferId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await using var verify = NewOwnerContext();
        var from = await verify.Items.SingleAsync(i => i.Id == sourceId);
        var to = await verify.Items.SingleAsync(i => i.Id == destinationId);
        Assert.Equal(5, from.TotalQty);
        Assert.Equal(5, from.AvailableQty);
        Assert.Equal(5, from.AverageUnitCost);
        Assert.Equal(10, to.TotalQty);
        Assert.Equal(10, to.AvailableQty);
        Assert.Equal(12.5m, to.AverageUnitCost);
        Assert.True(to.IsActive);
        Assert.True(await verify.AdminAuditLog.AnyAsync(a => a.EntityId == to.Id && a.Action == "TransferItemReactivated"));
        var rows = await verify.StockLedger.Where(l => l.ReferenceId == transferId).OrderBy(l => l.Action).ToListAsync();
        Assert.Equal(2, rows.Count);
        var outgoing = Assert.Single(rows, r => r.Action == StockAction.TransferOut);
        var incoming = Assert.Single(rows, r => r.Action == StockAction.TransferIn);
        Assert.Equal(-5, outgoing.DeltaTotal);
        Assert.Equal(-5, outgoing.DeltaAvailable);
        Assert.Equal(5, incoming.DeltaTotal);
        Assert.Equal(5, incoming.DeltaAvailable);
        Assert.Equal(outgoing.Notes, incoming.Notes);
        Assert.Contains("at 5.0000 each", outgoing.Notes, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ShelfWriteoffAndArchive_PreserveHistoryAndEnforceBlockers()
    {
        var itemId = Guid.CreateVersion7();
        var assetId = Guid.CreateVersion7();
        var poId = Guid.CreateVersion7();
        await using (var db = NewOwnerContext())
        {
            db.Units.Add(new Unit { Code = "pcs", Label = "Pieces" });
            var item = new Item { Id = itemId, LabId = labId, Sku = "SERIAL", Name = "Serial",
                Category = "Test", Kind = ItemKind.Returnable, Tracking = ItemTracking.Serialised, UnitCode = "pcs" };
            db.Items.Add(item);
            db.AssetUnits.Add(new AssetUnit { Id = assetId, ItemId = itemId, LabId = labId, AssetTag = "SERIAL-1" });
            db.PurchaseOrders.Add(new PurchaseOrder { Id = poId, LabId = labId, PoNumber = "OPEN-PO",
                VendorName = "Vendor", Status = PurchaseOrderStatus.Draft, RequestedBy = staffId });
            await db.SaveChangesAsync();
            await new LedgerWriter(db).ApplyAsync(item, null, StockAction.OpeningBalance, 1, 1, "Test", itemId, departmentId);
            await db.SaveChangesAsync();
        }
        using var admin = CreateClient();
        using var head = CreateClient();
        using var incharge = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(admin, IssueToken("admin@chitkara.edu.in", "admin-archive"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(head, IssueToken("head@chitkara.edu.in", "head-archive"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(incharge, IssueToken("staff@chitkara.edu.in", "staff-writeoff"))).StatusCode);
        var archivePath = $"/api/labs/{labId}/archive";
        var openIssue = await Mutate(admin, HttpMethod.Post, archivePath);
        Assert.Equal(HttpStatusCode.Conflict, openIssue.StatusCode);
        Assert.Contains("open_issues", await openIssue.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        await using (var db = NewOwnerContext())
            await db.Issues.Where(i => i.Id == issueId).ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, IssueStatus.Rejected));
        var openPo = await Mutate(admin, HttpMethod.Post, archivePath);
        Assert.Equal(HttpStatusCode.Conflict, openPo.StatusCode);
        Assert.Contains("open_purchase_orders", await openPo.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        await using (var db = NewOwnerContext())
            await db.PurchaseOrders.Where(p => p.Id == poId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, PurchaseOrderStatus.Cancelled));
        var writeoffPath = $"/api/labs/{labId}/items/{itemId}/shelf-writeoffs";
        var body = new { qty = 1, assetUnitIds = new[] { assetId }, reason = "Damaged on shelf" };
        Assert.Equal(HttpStatusCode.Forbidden, (await Mutate(head, HttpMethod.Post, writeoffPath, body)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Mutate(incharge, HttpMethod.Post, writeoffPath, body)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Mutate(admin, HttpMethod.Post, archivePath)).StatusCode);
        await using (var verify = NewOwnerContext())
        {
            var item = await verify.Items.SingleAsync(i => i.Id == itemId);
            Assert.Equal(0, item.TotalQty);
            Assert.Equal(0, item.AvailableQty);
            Assert.Equal(AssetUnitStatus.WrittenOff, (await verify.AssetUnits.SingleAsync(a => a.Id == assetId)).Status);
            var row = await verify.StockLedger.SingleAsync(l => l.ItemId == itemId && l.Action == StockAction.WriteOff);
            Assert.Equal(-1, row.DeltaTotal);
            Assert.Equal(-1, row.DeltaAvailable);
            Assert.Equal("ShelfWriteOff", row.ReferenceType);
            Assert.Equal(assetId, row.AssetUnitId);
            Assert.True(await verify.AdminAuditLog.AnyAsync(a => a.Action == "ShelfWriteOff" && a.EntityId == itemId));
        }
        foreach (var client in new[] { admin, head })
        {
            var labs = await client.GetFromJsonAsync<JsonElement>($"/api/departments/{departmentId}/labs?includeArchived=true");
            Assert.Contains(labs.EnumerateArray(), l => l.GetProperty("id").GetGuid() == labId);
            var hiddenItems = await client.GetFromJsonAsync<JsonElement>($"/api/labs/{labId}/items");
            Assert.Empty(hiddenItems.EnumerateArray());
            var historicalItems = await client.GetFromJsonAsync<JsonElement>($"/api/labs/{labId}/items?includeArchived=true");
            Assert.Contains(historicalItems.EnumerateArray(), i => i.GetProperty("id").GetGuid() == itemId);
            var hiddenAssets = await client.GetFromJsonAsync<JsonElement>($"/api/labs/{labId}/items/{itemId}/assets");
            Assert.Empty(hiddenAssets.EnumerateArray());
            var historicalAssets = await client.GetFromJsonAsync<JsonElement>($"/api/labs/{labId}/items/{itemId}/assets?includeArchived=true");
            Assert.Contains(historicalAssets.EnumerateArray(), a => a.GetProperty("id").GetGuid() == assetId);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/labs/{labId}/scan/LS1:I:SERIAL")).StatusCode);
            var ledger = await client.GetFromJsonAsync<JsonElement>($"/api/labs/{labId}/items/{itemId}/ledger");
            Assert.Contains(ledger.EnumerateArray(), l => l.GetProperty("action").GetString() == "WriteOff");
            var issues = await client.GetFromJsonAsync<JsonElement>($"/api/labs/{labId}/issues?status=all");
            Assert.Contains(issues.EnumerateArray(), i => i.GetProperty("id").GetGuid() == issueId);
        }
    }

    [Fact]
    public async Task Merge_MovesLocationsAndStockAndReportsRelocations()
    {
        var sourceId = Guid.CreateVersion7();
        var destinationId = Guid.CreateVersion7();
        var sourceLocationId = Guid.CreateVersion7();
        var destinationLocationId = Guid.CreateVersion7();
        await using (var db = NewOwnerContext())
        {
            await db.Issues.Where(i => i.Id == issueId).ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, IssueStatus.Rejected));
            db.Labs.Add(new Lab { Id = transferLabId, DepartmentId = departmentId, Code = "MERGE", ShortCode = "MG", Name = "Target", Location = "Test" });
            db.Units.Add(new Unit { Code = "pcs", Label = "Pieces" });
            db.StorageLocations.AddRange(
                new StorageLocation { Id = sourceLocationId, LabId = labId, Code = "SRC-ALM", Level = StorageLocationLevel.Almirah },
                new StorageLocation { Id = destinationLocationId, LabId = transferLabId, Code = "DST-ALM", Level = StorageLocationLevel.Almirah });
            var source = NewBulkItem(sourceId, labId, "MERGE-ITEM", 5);
            var destination = NewBulkItem(destinationId, transferLabId, "MERGE-ITEM", 10);
            source.LocationId = sourceLocationId;
            destination.LocationId = destinationLocationId;
            db.Items.AddRange(source, destination);
            await db.SaveChangesAsync();
            var ledger = new LedgerWriter(db);
            await ledger.ApplyAsync(source, null, StockAction.OpeningBalance, 2, 2, "Test", sourceId, departmentId);
            await ledger.ApplyAsync(destination, null, StockAction.OpeningBalance, 2, 2, "Test", destinationId, departmentId);
            await db.SaveChangesAsync();
        }
        using var admin = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(admin, IssueToken("admin@chitkara.edu.in", "admin-merge"))).StatusCode);
        var response = await Mutate(admin, HttpMethod.Post, $"/api/labs/{labId}/merge-into/{transferLabId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var relocation = Assert.Single(body.GetProperty("relocations").EnumerateArray());
        Assert.Equal(sourceLocationId, relocation.GetProperty("fromLocationId").GetGuid());
        Assert.Equal(destinationLocationId, relocation.GetProperty("toLocationId").GetGuid());
        Assert.Equal(2, relocation.GetProperty("qty").GetDecimal());
        await using var verify = NewOwnerContext();
        var sourceItem = await verify.Items.SingleAsync(i => i.Id == sourceId);
        var destinationItem = await verify.Items.SingleAsync(i => i.Id == destinationId);
        Assert.Equal(0, sourceItem.TotalQty);
        Assert.Equal(sourceLocationId, sourceItem.LocationId);
        Assert.Equal(4, destinationItem.TotalQty);
        Assert.Equal(7.5m, destinationItem.AverageUnitCost);
        Assert.Equal(destinationLocationId, destinationItem.LocationId);
        Assert.Equal(transferLabId, (await verify.StorageLocations.SingleAsync(l => l.Id == sourceLocationId)).LabId);
        var lab = await verify.Labs.SingleAsync(l => l.Id == labId);
        Assert.Equal(LabStatus.Archived, lab.Status);
        Assert.Equal(transferLabId, lab.MergedIntoLabId);
    }

    [Fact]
    public async Task SerialTransfer_CreatesTargetAndPreservesAcquisitionCost()
    {
        var itemId = Guid.CreateVersion7();
        var assetId = Guid.CreateVersion7();
        await using (var db = NewOwnerContext())
        {
            db.Labs.Add(new Lab { Id = transferLabId, DepartmentId = departmentId, Code = "TARGET", ShortCode = "TG", Name = "Target", Location = "Test" });
            db.Units.Add(new Unit { Code = "pcs", Label = "Pieces" });
            var item = new Item { Id = itemId, LabId = labId, Sku = "SERIAL", Name = "Serial",
                Category = "Test", Kind = ItemKind.Returnable, Tracking = ItemTracking.Serialised, UnitCode = "pcs",
                AverageUnitCost = 8, MinThreshold = 2, MaxQtyPerStudent = 1 };
            db.Items.Add(item);
            db.AssetUnits.Add(new AssetUnit { Id = assetId, ItemId = itemId, LabId = labId,
                AssetTag = "SERIAL-1", AcquisitionCost = 11 });
            await db.SaveChangesAsync();
            await new LedgerWriter(db).ApplyAsync(item, null, StockAction.OpeningBalance, 1, 1, "Test", itemId, departmentId);
            await db.SaveChangesAsync();
        }
        using var admin = CreateClient();
        using var instructor = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(admin, IssueToken("admin@chitkara.edu.in", "admin-serial"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(instructor, IssueToken("instructor@chitkara.edu.in", "instructor-serial"))).StatusCode);
        var result = await Mutate(admin, HttpMethod.Post, "/api/transfers",
            new { fromItemId = itemId, toLabId = transferLabId, assetUnitId = assetId, reason = "Rebalance" });
        Assert.Equal(HttpStatusCode.Created, result.StatusCode);
        var transferId = (await result.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await using (var db = NewOwnerContext())
        {
            var target = await db.Items.SingleAsync(i => i.LabId == transferLabId && i.Sku == "SERIAL");
            Assert.Equal(1, target.TotalQty);
            Assert.Equal(8, target.AverageUnitCost);
            Assert.Equal(0, target.MinThreshold);
            Assert.Null(target.MaxQtyPerStudent);
            Assert.Null(target.LocationId);
            var asset = await db.AssetUnits.SingleAsync(a => a.Id == assetId);
            Assert.Equal(target.Id, asset.ItemId);
            Assert.Equal(transferLabId, asset.LabId);
            Assert.Equal(11, asset.AcquisitionCost);
            Assert.Equal(2, await db.StockLedger.CountAsync(l => l.ReferenceId == transferId && l.AssetUnitId == assetId));
        }
        var rows = await instructor.GetFromJsonAsync<JsonElement>($"/api/labs/{labId}/items/{itemId}/ledger");
        var transfer = Assert.Single(rows.EnumerateArray(), r => r.GetProperty("action").GetString() == "TransferOut");
        Assert.Equal(JsonValueKind.Null, transfer.GetProperty("notes").ValueKind);
    }

    [Fact]
    public async Task Archive_CanWriteOffShelfStockAtomically()
    {
        var itemId = Guid.CreateVersion7();
        var assetId = Guid.CreateVersion7();
        await using (var db = NewOwnerContext())
        {
            await db.Issues.Where(i => i.Id == issueId).ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, IssueStatus.Rejected));
            db.Units.Add(new Unit { Code = "pcs", Label = "Pieces" });
            var item = new Item { Id = itemId, LabId = labId, Sku = "SERIAL", Name = "Serial",
                Category = "Test", Kind = ItemKind.Returnable, Tracking = ItemTracking.Serialised, UnitCode = "pcs" };
            db.Items.Add(item);
            db.AssetUnits.Add(new AssetUnit { Id = assetId, ItemId = itemId, LabId = labId, AssetTag = "SERIAL-1" });
            await db.SaveChangesAsync();
            await new LedgerWriter(db).ApplyAsync(item, null, StockAction.OpeningBalance, 1, 1, "Test", itemId, departmentId);
            await db.SaveChangesAsync();
        }
        using var admin = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(admin, IssueToken("admin@chitkara.edu.in", "admin-disposal"))).StatusCode);
        var response = await Mutate(admin, HttpMethod.Post, $"/api/labs/{labId}/archive",
            new { disposal = "writeoff", reason = "Lab retirement" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var verify = NewOwnerContext();
        Assert.Equal(0, (await verify.Items.SingleAsync(i => i.Id == itemId)).AvailableQty);
        Assert.Equal(AssetUnitStatus.WrittenOff, (await verify.AssetUnits.SingleAsync(a => a.Id == assetId)).Status);
        Assert.Equal(LabStatus.Archived, (await verify.Labs.SingleAsync(l => l.Id == labId)).Status);
    }

    [Fact]
    public async Task Archive_TransfersSerialisedStockWithBatchWeightedAverage()
    {
        var sourceId = Guid.CreateVersion7();
        var targetId = Guid.CreateVersion7();
        var assetIds = new[] { Guid.CreateVersion7(), Guid.CreateVersion7() };
        await using (var db = NewOwnerContext())
        {
            await db.Issues.Where(i => i.Id == issueId).ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, IssueStatus.Rejected));
            db.Labs.Add(new Lab { Id = transferLabId, DepartmentId = departmentId, Code = "TARGET", ShortCode = "TG", Name = "Target", Location = "Test" });
            db.Units.Add(new Unit { Code = "pcs", Label = "Pieces" });
            var source = new Item { Id = sourceId, LabId = labId, Sku = "SERIAL", Name = "Serial",
                Category = "Test", Kind = ItemKind.Returnable, Tracking = ItemTracking.Serialised, UnitCode = "pcs",
                AverageUnitCost = 1m };
            var target = new Item { Id = targetId, LabId = transferLabId, Sku = "SERIAL", Name = "Serial",
                Category = "Test", Kind = ItemKind.Returnable, Tracking = ItemTracking.Serialised, UnitCode = "pcs",
                AverageUnitCost = 1.0001m };
            db.Items.AddRange(source, target);
            db.AssetUnits.AddRange(
                new AssetUnit { Id = assetIds[0], ItemId = sourceId, LabId = labId, AssetTag = "S-1", AcquisitionCost = 3 },
                new AssetUnit { Id = assetIds[1], ItemId = sourceId, LabId = labId, AssetTag = "S-2", AcquisitionCost = 4 },
                new AssetUnit { ItemId = targetId, LabId = transferLabId, AssetTag = "T-1" });
            await db.SaveChangesAsync();
            var ledger = new LedgerWriter(db);
            await ledger.ApplyAsync(source, null, StockAction.OpeningBalance, 2, 2, "Test", sourceId, departmentId);
            await ledger.ApplyAsync(target, null, StockAction.OpeningBalance, 1, 1, "Test", targetId, departmentId);
            await db.SaveChangesAsync();
        }
        using var admin = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(admin, IssueToken("admin@chitkara.edu.in", "admin-archive-transfer"))).StatusCode);
        var response = await Mutate(admin, HttpMethod.Post, $"/api/labs/{labId}/archive",
            new { disposal = "transfer", targetLabId = transferLabId, reason = "Lab retirement" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var verify = NewOwnerContext();
        var targetItem = await verify.Items.SingleAsync(i => i.Id == targetId);
        Assert.Equal(3, targetItem.TotalQty);
        Assert.Equal(1.0000m, targetItem.AverageUnitCost);
        var transferCosts = await verify.StockLedger.AsNoTracking()
            .Where(l => l.ItemId == targetId && l.Action == StockAction.TransferIn)
            .OrderBy(l => l.Sequence).Select(l => l.AvgCostAfter).ToArrayAsync();
        Assert.Equal(new decimal?[] { 1.0001m, 1.0000m }, transferCosts);
        Assert.Equal(2, await verify.AssetUnits.CountAsync(a => assetIds.Contains(a.Id) && a.LabId == transferLabId && a.ItemId == targetId));
        Assert.Equal(4, await verify.StockLedger.CountAsync(l => l.Action == StockAction.TransferIn || l.Action == StockAction.TransferOut));
        Assert.Equal(LabStatus.Archived, (await verify.Labs.SingleAsync(l => l.Id == labId)).Status);
    }

    [Fact]
    public async Task ConcurrentTransfers_DoNotOversellShelfStock()
    {
        var sourceId = Guid.CreateVersion7();
        await using (var db = NewOwnerContext())
        {
            db.Labs.Add(new Lab { Id = transferLabId, DepartmentId = departmentId, Code = "TARGET", ShortCode = "TG", Name = "Target", Location = "Test" });
            db.Units.Add(new Unit { Code = "pcs", Label = "Pieces" });
            var source = NewBulkItem(sourceId, labId, "BULK", 4);
            db.Items.Add(source);
            await db.SaveChangesAsync();
            await new LedgerWriter(db).ApplyAsync(source, null, StockAction.OpeningBalance, 5, 5, "Test", sourceId, departmentId);
            await db.SaveChangesAsync();
        }
        using var first = CreateClient();
        using var second = CreateClient();
        var token = IssueToken("admin@chitkara.edu.in", "admin-concurrent");
        Assert.Equal(HttpStatusCode.OK, (await Login(first, token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(second, token)).StatusCode);
        var body = new { fromItemId = sourceId, toLabId = transferLabId, qty = 4, reason = "Rebalance" };
        var responses = await Task.WhenAll(Mutate(first, HttpMethod.Post, "/api/transfers", body),
            Mutate(second, HttpMethod.Post, "/api/transfers", body));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
        await using var verify = NewOwnerContext();
        Assert.Equal(1, (await verify.Items.SingleAsync(i => i.Id == sourceId)).AvailableQty);
        Assert.Equal(4, (await verify.Items.SingleAsync(i => i.LabId == transferLabId && i.Sku == "BULK")).AvailableQty);
        Assert.Equal(1, await verify.LabTransfers.CountAsync());
        Assert.Equal(2, await verify.StockLedger.CountAsync(l => l.Action == StockAction.TransferIn || l.Action == StockAction.TransferOut));
    }

    [Fact]
    public async Task ShelfWriteoff_OnlyRemovesAvailableStockWhenSomeIsIssued()
    {
        var itemId = Guid.CreateVersion7();
        await using (var db = NewOwnerContext())
        {
            var now = DateTime.UtcNow;
            await db.Issues.Where(i => i.Id == issueId).ExecuteUpdateAsync(s => s
                .SetProperty(i => i.Status, IssueStatus.Issued)
                .SetProperty(i => i.IssuedBy, staffId)
                .SetProperty(i => i.IssuedAt, now)
                .SetProperty(i => i.DueAt, now.AddHours(1)));
            db.Units.Add(new Unit { Code = "pcs", Label = "Pieces" });
            var item = NewBulkItem(itemId, labId, "BULK", 4);
            db.Items.Add(item);
            db.IssueLines.Add(new IssueLine { IssueId = issueId, LabId = labId, ItemId = itemId, QuantityIssued = 2 });
            await db.SaveChangesAsync();
            var ledger = new LedgerWriter(db);
            await ledger.ApplyAsync(item, null, StockAction.OpeningBalance, 5, 5, "Test", itemId, departmentId);
            await ledger.ApplyAsync(item, null, StockAction.Issue, 0, -2, "Test", issueId, departmentId);
            await db.SaveChangesAsync();
        }
        using var incharge = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(incharge, IssueToken("staff@chitkara.edu.in", "staff-bulk"))).StatusCode);
        var path = $"/api/labs/{labId}/items/{itemId}/shelf-writeoffs";
        Assert.Equal(HttpStatusCode.OK, (await Mutate(incharge, HttpMethod.Post, path, new { qty = 2, reason = "Damaged" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Mutate(incharge, HttpMethod.Post, path, new { qty = 2, reason = "Too many" })).StatusCode);
        await using var verify = NewOwnerContext();
        var itemAfter = await verify.Items.SingleAsync(i => i.Id == itemId);
        Assert.Equal(3, itemAfter.TotalQty);
        Assert.Equal(1, itemAfter.AvailableQty);
        Assert.Equal(2, itemAfter.TotalQty - itemAfter.AvailableQty);
        Assert.Equal(1, await verify.StockLedger.CountAsync(l => l.ItemId == itemId && l.Action == StockAction.WriteOff));
    }

    [Fact]
    public async Task Merge_CopiesIsActiveFlagFromZeroStockSourceItem()
    {
        var inactiveItemId = Guid.CreateVersion7();
        await using (var db = NewOwnerContext())
        {
            db.Labs.Add(new Lab
            {
                Id = transferLabId,
                DepartmentId = departmentId,
                Code = "MERGE-TARGET",
                ShortCode = "MT",
                Name = "Merge target",
                Location = "Test"
            });
            db.Units.Add(new Unit { Code = "pcs", Label = "Pieces" });
            await db.Issues.Where(i => i.Id == issueId).ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, IssueStatus.Rejected));
            var inactive = NewBulkItem(inactiveItemId, labId, "INACTIVE-ZERO", 15);
            inactive.IsActive = false;
            db.Items.Add(inactive);
            await db.SaveChangesAsync();
        }

        using var admin = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(admin, IssueToken("admin@chitkara.edu.in", "admin-merge-inactive"))).StatusCode);
        var response = await Mutate(admin, HttpMethod.Post, $"/api/labs/{labId}/merge-into/{transferLabId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var verify = NewOwnerContext();
        var copied = await verify.Items.AsNoTracking().SingleAsync(i => i.LabId == transferLabId && i.Sku == "INACTIVE-ZERO");
        Assert.False(copied.IsActive);
        Assert.Equal(0m, copied.TotalQty);
    }

    private static Item NewBulkItem(Guid id, Guid lab, string sku, decimal cost) => new()
    {
        Id = id, LabId = lab, Sku = sku, Name = sku, Category = "Test",
        Kind = ItemKind.Consumable, Tracking = ItemTracking.Bulk, UnitCode = "pcs", AverageUnitCost = cost
    };
}
