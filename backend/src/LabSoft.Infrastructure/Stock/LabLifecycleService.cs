using System.Net;
using System.Text.Json;
using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Ledger;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.Infrastructure.Stock;

public sealed record ShelfWriteOffCommand(decimal? Quantity, IReadOnlyList<Guid>? AssetUnitIds, string? Reason);
public sealed record LabTransferCommand(Guid FromItemId, Guid ToLabId, decimal? Quantity, Guid? AssetUnitId, string? Reason);
public sealed record LabArchiveCommand(string? Disposal, Guid? TargetLabId, string? Reason);
public sealed record LabRelocation(string Sku, Guid? FromLocationId, Guid? ToLocationId, decimal Qty);
public sealed record LabMergeResult(Guid SourceLabId, Guid TargetLabId, IReadOnlyList<LabRelocation> Relocations);

public sealed class LabLifecycleException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed class LabLifecycleService(
    AppDbContext db, LedgerWriter ledger, LabGuard guard, ICurrentUser user)
{
    public async Task<Guid> TransferAsync(LabTransferCommand command, IPAddress? clientIp, CancellationToken ct)
    {
        RequireTransaction();
        var source = await db.Items.AsNoTracking().SingleOrDefaultAsync(i => i.Id == command.FromItemId, ct)
            ?? throw Error("item_not_found", "Source item not found.");
        var labs = await LockLabsAsync(source.LabId, command.ToLabId, ct);
        await RequireTransferAsync(labs.Source, labs.Target, ct);
        if (string.IsNullOrWhiteSpace(command.Reason))
            throw Error("invalid_transfer", "A reason is required.");
        var quantity = command.AssetUnitId is not null ? 1m : command.Quantity ?? 0m;
        if (command.AssetUnitId is not null && command.Quantity is not null && command.Quantity != 1)
            throw Error("invalid_transfer", "A serialised transfer must have quantity one.");
        return await TransferItemAsync(labs.Source, labs.Target, source.Id, quantity, command.AssetUnitId,
            command.Reason.Trim(), false, clientIp, ct);
    }

    public async Task WriteOffAsync(Guid labId, Guid itemId, ShelfWriteOffCommand command, IPAddress? clientIp, CancellationToken ct)
    {
        RequireTransaction();
        var lab = await LockLabAsync(labId, ct);
        await guard.RequireAsync(lab.Id, Perm.IncidentApprove, ct);
        EnsureActive(lab);
        if (string.IsNullOrWhiteSpace(command.Reason))
            throw Error("invalid_writeoff", "A reason is required.");
        var item = await LockItemAsync(itemId, ct);
        if (item.LabId != lab.Id) throw Error("item_not_found", "Item not found.");
        await WriteOffItemAsync(lab, item, command.Quantity, command.AssetUnitIds, command.Reason.Trim(), clientIp, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task<Lab> ArchiveAsync(Guid labId, LabArchiveCommand? command, IPAddress? clientIp, CancellationToken ct)
    {
        RequireTransaction();
        var targetId = command?.TargetLabId;
        Lab lab;
        Lab? target = null;
        if (targetId is Guid id)
        {
            var labs = await LockLabsAsync(labId, id, ct);
            lab = labs.Source;
            target = labs.Target;
        }
        else lab = await LockLabAsync(labId, ct);
        await guard.RequireAsync(lab.Id, Perm.LabsManage, ct);
        if (lab.Status == LabStatus.Archived) return lab;
        await CheckOpenAsync(lab.Id, ct);
        var transferDisposal = string.Equals(command?.Disposal, "transfer", StringComparison.OrdinalIgnoreCase) && target is not null;
        if (transferDisposal) await RequireTransferAsync(lab, target!, ct);
        var items = transferDisposal
            ? await LockMoveItemsAsync(lab, target!, false, ct)
            : await LockLabItemsAsync(lab.Id, ct);
        if (items.Any(i => i.TotalQty != i.AvailableQty))
            throw Error("stock_remaining", "Stock not on the shelf cannot be disposed.");
        if (items.Any(i => i.TotalQty > 0))
        {
            if (string.IsNullOrWhiteSpace(command?.Reason))
                throw Error("stock_remaining", "A disposal method and reason are required.");
            if (string.Equals(command.Disposal, "transfer", StringComparison.OrdinalIgnoreCase) && target is not null)
            {
                foreach (var item in items.Where(i => i.TotalQty > 0))
                    await TransferAllAsync(lab, target, item, command.Reason.Trim(), false, clientIp, ct);
            }
            else if (string.Equals(command.Disposal, "writeoff", StringComparison.OrdinalIgnoreCase))
            {
                await guard.RequireAsync(lab.Id, Perm.IncidentApprove, ct);
                foreach (var item in items.Where(i => i.TotalQty > 0))
                {
                    var ids = item.Tracking == ItemTracking.Serialised
                        ? await db.AssetUnits.Where(a => a.ItemId == item.Id && a.LabId == lab.Id &&
                            a.Status == AssetUnitStatus.Available).Select(a => a.Id).ToArrayAsync(ct)
                        : null;
                    await WriteOffItemAsync(lab, item, item.TotalQty, ids, command.Reason.Trim(), clientIp, ct);
                }
            }
            else throw Error("stock_remaining", "Choose transfer or writeoff to dispose of stock.");
        }
        await db.SaveChangesAsync(ct);
        if (await db.AssetUnits.AnyAsync(a => a.LabId == lab.Id && a.Status != AssetUnitStatus.WrittenOff, ct))
            throw Error("stock_remaining", "Asset units remain in the lab.");
        await FinishArchiveAsync(lab, null, clientIp, ct);
        await db.SaveChangesAsync(ct);
        return lab;
    }

    public async Task<LabMergeResult> MergeAsync(Guid labId, Guid targetLabId, IPAddress? clientIp, CancellationToken ct)
    {
        RequireTransaction();
        var (source, target) = await LockLabsAsync(labId, targetLabId, ct);
        await guard.RequireAsync(source.Id, Perm.LabsManage, ct);
        await guard.RequireAsync(target.Id, Perm.LabsManage, ct);
        await RequireTransferAsync(source, target, ct);
        await CheckOpenAsync(source.Id, ct);
        var items = await LockMoveItemsAsync(source, target, true, ct);
        if (items.Any(i => i.TotalQty != i.AvailableQty))
            throw Error("stock_remaining", "Stock not on the shelf cannot be merged.");
        var relocations = new List<LabRelocation>();
        foreach (var item in items)
        {
            var destination = await db.Items.AsNoTracking().SingleOrDefaultAsync(
                i => i.LabId == target.Id && i.Sku == item.Sku, ct);
            if (destination is not null) RequireMatching(item, destination);
            if (destination is not null && destination.LocationId != item.LocationId)
                relocations.Add(new LabRelocation(item.Sku, item.LocationId, destination.LocationId, item.TotalQty));
            if (item.TotalQty > 0)
                await TransferAllAsync(source, target, item, "Lab merge", true, clientIp, ct);
            else if (destination is null)
                await CreateDestinationAsync(item, target.Id, true, ct);
        }
        if (await db.AssetUnits.AnyAsync(a => a.LabId == source.Id && a.Status != AssetUnitStatus.WrittenOff, ct))
            throw Error("stock_remaining", "Asset units remain in the lab.");
        var locations = await db.StorageLocations.Where(l => l.LabId == source.Id).ToListAsync(ct);
        foreach (var location in locations) location.LabId = target.Id;
        await FinishArchiveAsync(source, target.Id, clientIp, ct);
        await db.SaveChangesAsync(ct);
        return new LabMergeResult(source.Id, target.Id, relocations);
    }

    private async Task TransferAllAsync(Lab source, Lab target, Item item, string reason, bool merge, IPAddress? ip, CancellationToken ct)
    {
        if (item.Tracking == ItemTracking.Bulk)
        {
            await TransferItemAsync(source, target, item.Id, item.TotalQty, null, reason, merge, ip, ct);
            return;
        }
        var assetIds = await db.AssetUnits.Where(a => a.ItemId == item.Id && a.LabId == source.Id &&
            a.Status == AssetUnitStatus.Available).OrderBy(a => a.Id).Select(a => a.Id).ToArrayAsync(ct);
        if (assetIds.Length != item.TotalQty)
            throw Error("stock_remaining", "Available asset units do not match item stock.");
        var existing = await db.Items.AsNoTracking().SingleOrDefaultAsync(
            i => i.LabId == target.Id && i.Sku == item.Sku, ct);
        var oldQuantity = existing?.TotalQty ?? 0;
        var oldAverage = existing?.AverageUnitCost ?? item.AverageUnitCost;
        foreach (var id in assetIds)
            await TransferItemAsync(source, target, item.Id, 1, id, reason, merge, ip, ct);
        if (assetIds.Length > 0)
        {
            var destination = await db.Items.SingleAsync(i => i.LabId == target.Id && i.Sku == item.Sku, ct);
            destination.AverageUnitCost = decimal.Round(
                (oldQuantity * oldAverage + assetIds.Length * item.AverageUnitCost) /
                (oldQuantity + assetIds.Length), 4, MidpointRounding.AwayFromZero);
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task<Guid> TransferItemAsync(Lab source, Lab target, Guid itemId, decimal quantity, Guid? assetId,
        string reason, bool merge, IPAddress? ip, CancellationToken ct)
    {
        var sourceItem = await db.Items.AsNoTracking().SingleOrDefaultAsync(i => i.Id == itemId && i.LabId == source.Id, ct)
            ?? throw Error("item_not_found", "Source item not found.");
        var destination = await db.Items.AsNoTracking().SingleOrDefaultAsync(i => i.LabId == target.Id && i.Sku == sourceItem.Sku, ct);
        if (destination is null) destination = await CreateDestinationAsync(sourceItem, target.Id, merge, ct);
        var ids = new[] { itemId, destination.Id }.Order().ToArray();
        var locked = await db.Items.FromSqlInterpolated(
            $"SELECT * FROM items WHERE id = ANY({ids}) ORDER BY id FOR UPDATE").ToDictionaryAsync(i => i.Id, ct);
        var from = locked[itemId];
        var to = locked[destination.Id];
        RequireMatching(from, to);
        if (!to.IsActive)
        {
            to.IsActive = true;
            db.AdminAuditLog.Add(new AdminAuditLogEntry
            {
                ActorId = user.UserId, Action = "TransferItemReactivated", Entity = "items", EntityId = to.Id,
                Before = JsonSerializer.SerializeToDocument(new { isActive = false }),
                After = JsonSerializer.SerializeToDocument(new { isActive = true }), ClientIp = ip
            });
        }
        var unit = await db.Units.SingleAsync(u => u.Code == from.UnitCode, ct);
        if (quantity <= 0 || quantity >= 1_000_000_000m || decimal.Round(quantity, 3) != quantity ||
            (!unit.AllowsFraction && decimal.Truncate(quantity) != quantity) || quantity > from.AvailableQty)
            throw Error("invalid_quantity", "Quantity must be valid and available on the shelf.");
        if ((from.Tracking == ItemTracking.Serialised) != assetId.HasValue)
            throw Error("invalid_asset", "Serialised transfers require an asset; bulk transfers must not name one.");
        AssetUnit? asset = null;
        if (assetId is Guid id)
        {
            if (quantity != 1) throw Error("invalid_asset", "An asset transfer has quantity one.");
            asset = await db.AssetUnits.FromSqlInterpolated($"SELECT * FROM asset_units WHERE id = {id} FOR UPDATE")
                .SingleOrDefaultAsync(ct);
            if (asset is null || asset.ItemId != from.Id || asset.LabId != source.Id || asset.Status != AssetUnitStatus.Available)
                throw Error("invalid_asset", "Asset is not available in the source item.");
        }
        if (to.TotalQty + quantity >= 1_000_000_000m)
            throw Error("invalid_quantity", "Destination stock exceeds the supported precision.");
        var transfer = new LabTransfer
        {
            FromLabId = source.Id, ToLabId = target.Id, FromItemId = from.Id, ToItemId = to.Id,
            AssetUnitId = assetId, Quantity = quantity, Reason = reason, PerformedBy = user.UserId
        };
        db.LabTransfers.Add(transfer);
        var cost = from.AverageUnitCost;
        to.AverageUnitCost = decimal.Round((to.TotalQty * to.AverageUnitCost + quantity * cost) /
            (to.TotalQty + quantity), 4, MidpointRounding.AwayFromZero);
        var notes = FormattableString.Invariant($"Transfer {transfer.Id}: {quantity} at {cost} each, {source.ShortCode} -> {target.ShortCode}");
        await ledger.ApplyAsync(from, asset, StockAction.TransferOut, -quantity, -quantity, "LabTransfer",
            transfer.Id, source.DepartmentId, user.UserId, ip, notes, ct);
        if (asset is not null) { asset.ItemId = to.Id; asset.LabId = target.Id; }
        await ledger.ApplyAsync(to, asset, StockAction.TransferIn, quantity, quantity, "LabTransfer",
            transfer.Id, target.DepartmentId, user.UserId, ip, notes, ct);
        if (from.AvailableQty < from.MinThreshold) from.BelowThresholdSince ??= DateTime.UtcNow;
        if (to.AvailableQty >= to.MinThreshold) to.BelowThresholdSince = null;
        await db.SaveChangesAsync(ct);
        return transfer.Id;
    }

    private async Task<Item> CreateDestinationAsync(Item source, Guid targetId, bool merge, CancellationToken ct)
    {
        var item = new Item
        {
            LabId = targetId, Sku = source.Sku, Name = source.Name, Description = source.Description,
            Category = source.Category, Kind = source.Kind, Tracking = source.Tracking, UnitCode = source.UnitCode,
            BatchNo = source.BatchNo, ExpiryDate = source.ExpiryDate, AverageUnitCost = source.AverageUnitCost,
            LocationId = merge ? source.LocationId : null
        };
        db.Items.Add(item);
        await db.SaveChangesAsync(ct);
        return item;
    }

    private async Task WriteOffItemAsync(Lab lab, Item item, decimal? quantity, IReadOnlyList<Guid>? ids,
        string reason, IPAddress? ip, CancellationToken ct)
    {
        var unit = await db.Units.SingleAsync(u => u.Code == item.UnitCode, ct);
        var assetIds = ids?.ToArray() ?? [];
        var q = quantity ?? (item.Tracking == ItemTracking.Serialised ? assetIds.Length : 0);
        if (q <= 0 || q >= 1_000_000_000m || decimal.Round(q, 3) != q ||
            (!unit.AllowsFraction && decimal.Truncate(q) != q) || q > item.AvailableQty)
            throw Error("invalid_quantity", "Quantity must be valid and available on the shelf.");
        if ((item.Tracking == ItemTracking.Bulk && assetIds.Length != 0) ||
            (item.Tracking == ItemTracking.Serialised && (q != assetIds.Length || assetIds.Distinct().Count() != assetIds.Length)))
            throw Error("invalid_asset", "Serialised write-offs require distinct asset units matching the quantity.");
        var referenceId = Guid.CreateVersion7();
        if (item.Tracking == ItemTracking.Bulk)
            await ledger.ApplyAsync(item, null, StockAction.WriteOff, -q, -q, "ShelfWriteOff",
                referenceId, lab.DepartmentId, user.UserId, ip, reason, ct);
        else
        {
            var assets = await db.AssetUnits.FromSqlInterpolated(
                $"SELECT * FROM asset_units WHERE id = ANY({assetIds}) ORDER BY id FOR UPDATE").ToListAsync(ct);
            if (assets.Count != assetIds.Length || assets.Any(a => a.ItemId != item.Id || a.LabId != lab.Id || a.Status != AssetUnitStatus.Available))
                throw Error("invalid_asset", "Every asset must be available in the item.");
            foreach (var asset in assets)
            {
                await ledger.ApplyAsync(item, asset, StockAction.WriteOff, -1, -1, "ShelfWriteOff",
                    referenceId, lab.DepartmentId, user.UserId, ip, reason, ct);
                asset.Status = AssetUnitStatus.WrittenOff;
            }
        }
        db.AdminAuditLog.Add(new AdminAuditLogEntry
        {
            ActorId = user.UserId, Action = "ShelfWriteOff", Entity = "items", EntityId = item.Id,
            After = JsonSerializer.SerializeToDocument(new { labId = lab.Id, quantity = q, assetUnitIds = assetIds, reason }),
            ClientIp = ip
        });
        if (item.AvailableQty < item.MinThreshold) item.BelowThresholdSince ??= DateTime.UtcNow;
    }

    private async Task RequireTransferAsync(Lab source, Lab target, CancellationToken ct)
    {
        EnsureActive(source);
        EnsureActive(target);
        await guard.RequireAsync(source.Id, Perm.TransferApprove, ct);
        await guard.RequireAsync(target.Id, Perm.TransferApprove, ct);
        if (source.DepartmentId == target.DepartmentId) return;
        var isAdmin = await db.StaffUsers.AnyAsync(u => u.Id == user.UserId && u.IsActive && u.IsSuperAdmin, ct);
        var bothIncharge = await db.StaffLabRoles.CountAsync(r => r.UserId == user.UserId &&
            (r.LabId == source.Id || r.LabId == target.Id) && r.Role == LabRole.LabIncharge, ct) == 2;
        if (!isAdmin && !bothIncharge) throw new ForbiddenException();
    }

    private async Task CheckOpenAsync(Guid labId, CancellationToken ct)
    {
        if (await db.Issues.AnyAsync(i => i.LabId == labId && (i.Status == IssueStatus.Requested ||
            i.Status == IssueStatus.Approved || i.Status == IssueStatus.Issued || i.Status == IssueStatus.PartiallyReturned), ct))
            throw Error("open_issues", "The lab has open issues or requests.");
        if (await db.Incidents.AnyAsync(i => i.LabId == labId && i.Status == IncidentStatus.Reported, ct))
            throw Error("open_incidents", "The lab has unresolved incidents.");
        if (await db.PurchaseOrders.AnyAsync(p => p.LabId == labId &&
            p.Status != PurchaseOrderStatus.Received && p.Status != PurchaseOrderStatus.Cancelled, ct))
            throw Error("open_purchase_orders", "The lab has open purchase orders.");
    }

    private async Task FinishArchiveAsync(Lab lab, Guid? mergedInto, IPAddress? ip, CancellationToken ct)
    {
        lab.Status = LabStatus.Archived;
        lab.ArchivedAt = DateTime.UtcNow;
        lab.ArchivedBy = user.UserId;
        lab.UpdatedAt = lab.ArchivedAt.Value;
        lab.MergedIntoLabId = mergedInto;
        db.AdminAuditLog.Add(new AdminAuditLogEntry
        {
            ActorId = user.UserId, Action = "LabArchived", Entity = "labs", EntityId = lab.Id,
            After = JsonSerializer.SerializeToDocument(new { labId = lab.Id, mergedIntoLabId = mergedInto }),
            ClientIp = ip
        });
        var roles = await db.StaffLabRoles.Where(r => r.LabId == lab.Id).ToListAsync(ct);
        foreach (var role in roles)
            db.AdminAuditLog.Add(new AdminAuditLogEntry
            {
                ActorId = user.UserId, Action = "LabAssignmentEnded", Entity = "staff_lab_roles",
                EntityId = role.UserId, Before = JsonSerializer.SerializeToDocument(new { labId = lab.Id, role = role.Role.ToString() }),
                ClientIp = ip
            });
        var overrides = await db.StaffPermissionOverrides.Where(o => o.LabId == lab.Id).ToListAsync(ct);
        foreach (var entry in overrides)
            db.AdminAuditLog.Add(new AdminAuditLogEntry
            {
                ActorId = user.UserId, Action = "LabPermissionOverrideRemoved", Entity = "staff_permission_overrides",
                EntityId = entry.UserId, Before = JsonSerializer.SerializeToDocument(new { labId = lab.Id, entry.Permission, effect = entry.Effect.ToString() }),
                ClientIp = ip
            });
        db.StaffPermissionOverrides.RemoveRange(overrides);
        db.StaffLabRoles.RemoveRange(roles);
    }

    private async Task<(Lab Source, Lab Target)> LockLabsAsync(Guid sourceId, Guid targetId, CancellationToken ct)
    {
        if (sourceId == targetId) throw Error("invalid_target", "Source and destination labs must differ.");
        var ids = new[] { sourceId, targetId }.Order().ToArray();
        var labs = await db.Labs.FromSqlInterpolated($"SELECT * FROM labs WHERE id = ANY({ids}) ORDER BY id FOR UPDATE")
            .ToDictionaryAsync(l => l.Id, ct);
        if (!labs.TryGetValue(sourceId, out var source) || !labs.TryGetValue(targetId, out var target))
            throw Error("lab_not_found", "Laboratory not found.");
        return (source, target);
    }

    private async Task<Lab> LockLabAsync(Guid id, CancellationToken ct) =>
        await db.Labs.FromSqlInterpolated($"SELECT * FROM labs WHERE id = {id} FOR UPDATE").SingleOrDefaultAsync(ct)
        ?? throw Error("lab_not_found", "Laboratory not found.");
    private async Task<Item> LockItemAsync(Guid id, CancellationToken ct) =>
        await db.Items.FromSqlInterpolated($"SELECT * FROM items WHERE id = {id} FOR UPDATE").SingleOrDefaultAsync(ct)
        ?? throw Error("item_not_found", "Item not found.");
    private Task<List<Item>> LockLabItemsAsync(Guid labId, CancellationToken ct) =>
        db.Items.FromSqlInterpolated($"SELECT * FROM items WHERE lab_id = {labId} ORDER BY id FOR UPDATE").ToListAsync(ct);

    private async Task<List<Item>> LockMoveItemsAsync(Lab source, Lab target, bool merge, CancellationToken ct)
    {
        var sources = await db.Items.AsNoTracking().Where(i => i.LabId == source.Id).OrderBy(i => i.Id).ToListAsync(ct);
        var skus = sources.Select(i => i.Sku).ToArray();
        var destinations = await db.Items.AsNoTracking().Where(i => i.LabId == target.Id && skus.Contains(i.Sku))
            .ToDictionaryAsync(i => i.Sku, ct);
        var ids = sources.Select(i => i.Id).ToList();
        foreach (var item in sources.Where(i => merge || i.TotalQty > 0))
        {
            if (!destinations.TryGetValue(item.Sku, out var destination))
                destination = await CreateDestinationAsync(item, target.Id, merge, ct);
            else
                RequireMatching(item, destination);
            ids.Add(destination.Id);
        }
        var itemIds = ids.ToArray();
        var locked = await db.Items.FromSqlInterpolated(
            $"SELECT * FROM items WHERE id = ANY({itemIds}) ORDER BY id FOR UPDATE").ToListAsync(ct);
        return locked.Where(i => i.LabId == source.Id).ToList();
    }
    private static void EnsureActive(Lab lab)
    {
        if (lab.Status != LabStatus.Active) throw Error("lab_archived", "Laboratory is archived.");
    }
    private static void RequireMatching(Item source, Item target)
    {
        var differences = new List<string>();
        if (source.Kind != target.Kind) differences.Add("kind");
        if (source.Tracking != target.Tracking) differences.Add("tracking");
        if (source.UnitCode != target.UnitCode) differences.Add("unit_code");
        if (differences.Count > 0) throw Error("item_mismatch", string.Join(", ", differences));
    }
    private void RequireTransaction()
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Lab lifecycle operations require a scoped transaction.");
    }
    private static LabLifecycleException Error(string code, string message) => new(code, message);
}
