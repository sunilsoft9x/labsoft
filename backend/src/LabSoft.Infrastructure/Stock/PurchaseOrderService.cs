using System.Net;
using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Ledger;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.Infrastructure.Stock;

public sealed record PurchaseOrderLineDraft(Guid ItemId, decimal QuantityOrdered, decimal UnitCost);
public sealed record CreatePurchaseOrderCommand(
    string PoNumber, string VendorName, string? Notes, IReadOnlyList<PurchaseOrderLineDraft>? Lines);
public sealed record UpdatePurchaseOrderCommand(
    string VendorName, string? Notes, IReadOnlyList<PurchaseOrderLineDraft>? Lines);
public sealed record GoodsReceiptLine(Guid LineId, decimal QuantityReceived, decimal UnitCost, IReadOnlyList<string>? AssetTags);
public sealed record GoodsReceiptCommand(IReadOnlyList<GoodsReceiptLine>? Lines);
public sealed record PurchaseOrderResult(Guid Id, PurchaseOrderStatus Status);
public sealed record GoodsReceiptResult(Guid Id, PurchaseOrderStatus Status);

public sealed class PurchaseOrderConflictException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed class PurchaseOrderService(
    AppDbContext db, LabGuard guard, ICurrentUser currentUser, LedgerWriter ledger, TimeProvider clock)
{
    public async Task<PurchaseOrderResult> CreateAsync(
        Guid labId, CreatePurchaseOrderCommand command, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        await guard.RequireAsync(labId, Perm.PoRequest, cancellationToken);
        var lab = await db.Labs.FromSqlInterpolated($"SELECT * FROM labs WHERE id = {labId} FOR SHARE")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken)
            ?? throw new PurchaseOrderConflictException("lab_not_found", "Laboratory not found.");
        if (lab.Status != LabStatus.Active)
            throw new PurchaseOrderConflictException("lab_archived", "Purchase orders cannot be created for an archived laboratory.");
        if (string.IsNullOrWhiteSpace(command.PoNumber) || string.IsNullOrWhiteSpace(command.VendorName) ||
            await db.PurchaseOrders.AnyAsync(po => po.PoNumber == command.PoNumber.Trim(), cancellationToken))
            throw new PurchaseOrderConflictException("invalid_purchase_order", "A unique PO number and vendor are required.");

        var lines = await ValidateDraftLinesAsync(labId, command.Lines, cancellationToken);
        var purchaseOrder = new PurchaseOrder
        {
            LabId = labId,
            PoNumber = command.PoNumber.Trim(),
            VendorName = command.VendorName.Trim(),
            Notes = command.Notes?.Trim(),
            Status = PurchaseOrderStatus.Draft,
            RequestedBy = currentUser.UserId
        };
        db.PurchaseOrders.Add(purchaseOrder);
        db.PurchaseOrderLines.AddRange(lines.Select(line => new PurchaseOrderLine
        {
            PoId = purchaseOrder.Id,
            ItemId = line.ItemId,
            QuantityOrdered = line.QuantityOrdered,
            UnitCost = line.UnitCost
        }));
        await db.SaveChangesAsync(cancellationToken);
        return new PurchaseOrderResult(purchaseOrder.Id, purchaseOrder.Status);
    }

    public async Task UpdateDraftAsync(
        Guid purchaseOrderId, UpdatePurchaseOrderCommand command, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        var purchaseOrder = await LockPurchaseOrderAsync(purchaseOrderId, cancellationToken);
        if (purchaseOrder is null)
            throw new PurchaseOrderConflictException("purchase_order_not_found", "Purchase order not found.");
        await guard.RequireAsync(purchaseOrder.LabId, Perm.PoRequest, cancellationToken);
        if (purchaseOrder.Status != PurchaseOrderStatus.Draft)
            throw new PurchaseOrderConflictException("purchase_order_not_draft", "Only draft purchase orders can be edited.");
        if (string.IsNullOrWhiteSpace(command.VendorName))
            throw new PurchaseOrderConflictException("invalid_purchase_order", "A vendor is required.");

        var lines = await ValidateDraftLinesAsync(purchaseOrder.LabId, command.Lines, cancellationToken);
        var existingLines = await db.PurchaseOrderLines.Where(line => line.PoId == purchaseOrder.Id)
            .ToListAsync(cancellationToken);
        db.PurchaseOrderLines.RemoveRange(existingLines);
        db.PurchaseOrderLines.AddRange(lines.Select(line => new PurchaseOrderLine
        {
            PoId = purchaseOrder.Id,
            ItemId = line.ItemId,
            QuantityOrdered = line.QuantityOrdered,
            UnitCost = line.UnitCost
        }));
        purchaseOrder.VendorName = command.VendorName.Trim();
        purchaseOrder.Notes = command.Notes?.Trim();
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task RequestAsync(Guid purchaseOrderId, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        var purchaseOrder = await LockPurchaseOrderAsync(purchaseOrderId, cancellationToken);
        if (purchaseOrder is null)
            throw new PurchaseOrderConflictException("purchase_order_not_found", "Purchase order not found.");
        await guard.RequireAsync(purchaseOrder.LabId, Perm.PoRequest, cancellationToken);
        if (purchaseOrder.Status != PurchaseOrderStatus.Draft ||
            !await db.PurchaseOrderLines.AnyAsync(line => line.PoId == purchaseOrder.Id, cancellationToken))
            throw new PurchaseOrderConflictException("purchase_order_not_requestable", "Only a non-empty draft can be requested.");
        purchaseOrder.Status = PurchaseOrderStatus.Requested;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task ApproveAsync(Guid purchaseOrderId, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        var purchaseOrder = await LockPurchaseOrderAsync(purchaseOrderId, cancellationToken);
        if (purchaseOrder is null)
            throw new PurchaseOrderConflictException("purchase_order_not_found", "Purchase order not found.");
        await guard.RequireAsync(purchaseOrder.LabId, Perm.PoApprove, cancellationToken);
        if (purchaseOrder.Status != PurchaseOrderStatus.Requested)
            throw new PurchaseOrderConflictException("purchase_order_not_requestable", "Only requested purchase orders can be approved.");
        if (purchaseOrder.RequestedBy == currentUser.UserId)
            throw new PurchaseOrderConflictException("requester_cannot_approve", "The requester cannot approve their own purchase order.");
        purchaseOrder.Status = PurchaseOrderStatus.Approved;
        purchaseOrder.ApprovedBy = currentUser.UserId;
        purchaseOrder.ApprovedAt = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<GoodsReceiptResult> ReceiveAsync(
        Guid purchaseOrderId, GoodsReceiptCommand command, IPAddress? clientIp = null,
        CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        var purchaseOrder = await LockPurchaseOrderAsync(purchaseOrderId, cancellationToken);
        if (purchaseOrder is null)
            throw new PurchaseOrderConflictException("purchase_order_not_found", "Purchase order not found.");
        await guard.RequireAsync(purchaseOrder.LabId, Perm.PoReceive, cancellationToken);
        if (purchaseOrder.Status is not (PurchaseOrderStatus.Approved or PurchaseOrderStatus.PartiallyReceived))
            throw new PurchaseOrderConflictException("purchase_order_not_approved", "Only approved purchase orders can be received.");
        if (command.Lines is null || command.Lines.Count == 0 ||
            command.Lines.Any(line => line is null) ||
            command.Lines.Select(line => line.LineId).Distinct().Count() != command.Lines.Count)
            throw new PurchaseOrderConflictException("invalid_receipt", "At least one unique purchase order line is required.");

        var lineIds = command.Lines.Select(line => line.LineId).ToArray();
        var orderLines = await db.PurchaseOrderLines
            .Where(line => line.PoId == purchaseOrder.Id && lineIds.Contains(line.Id))
            .ToDictionaryAsync(line => line.Id, cancellationToken);
        if (orderLines.Count != lineIds.Length)
            throw new PurchaseOrderConflictException("invalid_receipt", "A receipt line does not belong to this purchase order.");

        var itemIds = orderLines.Values.Select(line => line.ItemId).Distinct().Order().ToArray();
        var items = await db.Items
            .FromSqlInterpolated($"SELECT * FROM items WHERE id = ANY({itemIds}) ORDER BY id FOR UPDATE")
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        if (items.Count != itemIds.Length || items.Values.Any(item => item.LabId != purchaseOrder.LabId || !item.IsActive))
            throw new PurchaseOrderConflictException("invalid_receipt", "A receipt item is not active in this laboratory.");

        var unitCodes = items.Values.Select(item => item.UnitCode).Distinct().ToArray();
        var units = await db.Units.AsNoTracking().Where(unit => unitCodes.Contains(unit.Code))
            .ToDictionaryAsync(unit => unit.Code, cancellationToken);
        var receivedByItem = new Dictionary<Guid, decimal>();
        var receiptCostByItem = new Dictionary<Guid, decimal>();
        var assetTags = new List<(Guid ItemId, string Tag, decimal Cost)>();
        var allTags = new HashSet<string>(StringComparer.Ordinal);

        foreach (var receiptLine in command.Lines)
        {
            var orderLine = orderLines[receiptLine.LineId];
            var item = items[orderLine.ItemId];
            var tags = receiptLine.AssetTags ?? [];
            var remaining = orderLine.QuantityOrdered - orderLine.QuantityReceived;
            if (receiptLine.QuantityReceived <= 0 ||
                decimal.Round(receiptLine.QuantityReceived, 3) != receiptLine.QuantityReceived ||
                receiptLine.QuantityReceived >= 1_000_000_000m ||
                receiptLine.QuantityReceived > remaining ||
                receiptLine.UnitCost < 0 || receiptLine.UnitCost >= 10_000_000_000m ||
                decimal.Round(receiptLine.UnitCost, 4) != receiptLine.UnitCost ||
                !units.TryGetValue(item.UnitCode, out var unit) ||
                (!unit.AllowsFraction && decimal.Truncate(receiptLine.QuantityReceived) != receiptLine.QuantityReceived))
                throw new PurchaseOrderConflictException("invalid_receipt", "Receipt quantity or unit cost is invalid.");

            if (item.Tracking == ItemTracking.Serialised)
            {
                if (decimal.Truncate(receiptLine.QuantityReceived) != receiptLine.QuantityReceived ||
                    tags.Count != receiptLine.QuantityReceived ||
                    tags.Any(string.IsNullOrWhiteSpace) ||
                    tags.Select(tag => tag.Trim()).Distinct(StringComparer.Ordinal).Count() != tags.Count ||
                    tags.Any(tag => !allTags.Add(tag.Trim())))
                    throw new PurchaseOrderConflictException("invalid_asset_tags", "Serialised receipts require one unique asset tag per unit.");
                foreach (var tag in tags)
                    assetTags.Add((item.Id, tag.Trim(), receiptLine.UnitCost));
            }
            else if (tags.Count != 0)
            {
                throw new PurchaseOrderConflictException("invalid_asset_tags", "Asset tags are only accepted for serialised items.");
            }

            orderLine.QuantityReceived += receiptLine.QuantityReceived;
            receivedByItem[item.Id] = receivedByItem.GetValueOrDefault(item.Id) + receiptLine.QuantityReceived;
            receiptCostByItem[item.Id] = receiptCostByItem.GetValueOrDefault(item.Id) +
                receiptLine.QuantityReceived * receiptLine.UnitCost;
        }

        if (assetTags.Count > 0)
        {
            var tags = assetTags.Select(asset => asset.Tag).ToArray();
            if (await db.AssetUnits.AnyAsync(asset => tags.Contains(asset.AssetTag), cancellationToken))
                throw new PurchaseOrderConflictException("duplicate_asset_tag", "An asset tag already exists.");
        }

        var lab = await db.Labs.AsNoTracking().Where(row => row.Id == purchaseOrder.LabId)
            .Select(row => new { row.DepartmentId }).SingleAsync(cancellationToken);
        foreach (var itemId in itemIds)
        {
            var item = items[itemId];
            var quantity = receivedByItem[itemId];
            var totalCost = item.TotalQty * item.AverageUnitCost + receiptCostByItem[itemId];
            var newTotal = item.TotalQty + quantity;
            if (newTotal >= 1_000_000_000m)
                throw new PurchaseOrderConflictException("invalid_receipt", "Received quantity exceeds the item's supported stock precision.");
            item.AverageUnitCost = decimal.Round(totalCost / newTotal, 4, MidpointRounding.AwayFromZero);
            // The actual receipt cost is kept in the hash-chained ledger row (Guide 4.6); the PO line's
            // unit_cost stays as the ordered (quoted) cost.
            var receiptNotes = FormattableString.Invariant(
                $"PO {purchaseOrder.PoNumber}: received {quantity:0.###} at {receiptCostByItem[itemId] / quantity:0.####} each");
            await ledger.ApplyAsync(item, null, StockAction.GoodsReceipt, quantity, quantity,
                "purchase_order", purchaseOrder.Id, lab.DepartmentId, currentUser.UserId, clientIp,
                receiptNotes, cancellationToken);
            if (item.AvailableQty >= item.MinThreshold)
                item.BelowThresholdSince = null;
        }

        var acquiredOn = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        db.AssetUnits.AddRange(assetTags.Select(asset => new AssetUnit
        {
            ItemId = asset.ItemId,
            LabId = purchaseOrder.LabId,
            AssetTag = asset.Tag,
            Status = AssetUnitStatus.Available,
            AcquiredOn = acquiredOn,
            AcquisitionCost = decimal.Round(asset.Cost, 2, MidpointRounding.AwayFromZero)
        }));

        var allOrderLines = await db.PurchaseOrderLines
            .Where(line => line.PoId == purchaseOrder.Id).ToListAsync(cancellationToken);
        var allLinesReceived = allOrderLines.All(line => line.QuantityReceived == line.QuantityOrdered);
        purchaseOrder.Status = allLinesReceived
            ? PurchaseOrderStatus.Received
            : PurchaseOrderStatus.PartiallyReceived;
        await db.SaveChangesAsync(cancellationToken);
        return new GoodsReceiptResult(purchaseOrder.Id, purchaseOrder.Status);
    }

    private async Task<List<PurchaseOrderLineDraft>> ValidateDraftLinesAsync(
        Guid labId, IReadOnlyList<PurchaseOrderLineDraft>? lines, CancellationToken cancellationToken)
    {
        if (lines is null || lines.Count == 0 || lines.Any(line => line is null) ||
            lines.Select(line => line.ItemId).Distinct().Count() != lines.Count)
            throw new PurchaseOrderConflictException("invalid_purchase_order", "A purchase order requires unique item lines.");

        var itemIds = lines.Select(line => line.ItemId).ToArray();
        var itemRules = await (from item in db.Items.AsNoTracking()
                               join unit in db.Units.AsNoTracking() on item.UnitCode equals unit.Code
                               where itemIds.Contains(item.Id) && item.LabId == labId && item.IsActive
                               select new { item.Id, item.Tracking, unit.AllowsFraction })
            .ToDictionaryAsync(row => row.Id, cancellationToken);
        if (itemRules.Count != itemIds.Length)
            throw new PurchaseOrderConflictException("invalid_purchase_order", "Every item must be active in the purchase order's laboratory.");
        foreach (var line in lines)
        {
            var rules = itemRules[line.ItemId];
            if (line.QuantityOrdered <= 0 || line.QuantityOrdered >= 1_000_000_000m ||
                decimal.Round(line.QuantityOrdered, 3) != line.QuantityOrdered ||
                (!rules.AllowsFraction && decimal.Truncate(line.QuantityOrdered) != line.QuantityOrdered) ||
                (rules.Tracking == ItemTracking.Serialised &&
                 decimal.Truncate(line.QuantityOrdered) != line.QuantityOrdered) ||
                line.UnitCost < 0 || line.UnitCost >= 10_000_000_000m ||
                decimal.Round(line.UnitCost, 4) != line.UnitCost)
                throw new PurchaseOrderConflictException("invalid_purchase_order", "A purchase order line has an invalid quantity or unit cost.");
        }

        return lines.ToList();
    }

    private Task<PurchaseOrder?> LockPurchaseOrderAsync(Guid id, CancellationToken cancellationToken) =>
        db.PurchaseOrders.FromSqlInterpolated(
            $"SELECT * FROM purchase_orders WHERE id = {id} FOR UPDATE").SingleOrDefaultAsync(cancellationToken);

    private void RequireTransaction()
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Purchase order changes require an active scoped transaction.");
    }
}
