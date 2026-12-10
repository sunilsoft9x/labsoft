using System.Net;
using System.Text.Json;
using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Ledger;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.Infrastructure.Stock;

public sealed record StocktakeLineInput(Guid ItemId, decimal? CountedQty, IReadOnlyList<Guid>? AssetUnitIds);
public sealed record CreateStocktakeCommand(
    Guid? LocationId, string? Notes, IReadOnlyList<StocktakeLineInput>? Lines);
public sealed record StocktakeSummary(
    Guid Id, Guid LabId, Guid? LocationId, string Status, Guid CountedBy, DateTime CountedAt,
    Guid? AppliedBy, DateTime? AppliedAt, string? Reason, string? Notes);
public sealed record StocktakeLineDetail(
    Guid ItemId, string Sku, string Name, decimal CountedQty, decimal ExpectedAvailable,
    decimal Delta, decimal CurrentAvailable, bool MovedSinceCount, IReadOnlyList<Guid> AssetUnitIds);
public sealed record StocktakeDetail(StocktakeSummary Stocktake, IReadOnlyList<StocktakeLineDetail> Lines);
public sealed record StocktakeAdjustmentResult(
    Guid ItemId, string Sku, decimal Expected, decimal Counted, decimal Applied, IReadOnlyList<Guid> AssetUnitIds);
public sealed record StocktakeWarning(Guid ItemId, string Sku, Guid AssetUnitId, string AssetTag, string Status);
public sealed record StocktakeApplyResult(
    StocktakeSummary Stocktake, IReadOnlyList<StocktakeAdjustmentResult> Adjustments,
    IReadOnlyList<StocktakeWarning> Warnings);

public interface IStocktakeService
{
    Task<StocktakeDetail> CreateAsync(
        Guid labId, CreateStocktakeCommand command, IPAddress? clientIp, CancellationToken cancellationToken);
    Task<IReadOnlyList<StocktakeSummary>> ListAsync(
        Guid labId, StocktakeStatus? status, CancellationToken cancellationToken);
    Task<StocktakeDetail> GetAsync(Guid stocktakeId, CancellationToken cancellationToken);
    Task<StocktakeApplyResult> ApplyAsync(
        Guid stocktakeId, string? reason, IPAddress? clientIp, CancellationToken cancellationToken);
    Task CancelAsync(Guid stocktakeId, IPAddress? clientIp, CancellationToken cancellationToken);
}

public sealed class StocktakeException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed class StocktakeService(
    AppDbContext db,
    LabGuard guard,
    IPermissionService permissions,
    ICurrentUser currentUser,
    LedgerWriter ledger,
    TimeProvider clock) : IStocktakeService
{
    public async Task<StocktakeDetail> CreateAsync(
        Guid labId, CreateStocktakeCommand command, IPAddress? clientIp, CancellationToken cancellationToken)
    {
        RequireTransaction();
        await guard.RequireAsync(labId, Perm.AuditStocktake, cancellationToken);
        var lab = await db.Labs.FromSqlInterpolated($"SELECT * FROM labs WHERE id = {labId} FOR SHARE")
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw Error("lab_not_found", "Laboratory not found.");
        if (lab.Status != LabStatus.Active)
            throw Error("lab_archived", "A stocktake cannot be started for an archived laboratory.");
        if (command.LocationId is Guid locationId &&
            !await db.StorageLocations.AnyAsync(location =>
                location.Id == locationId && location.LabId == labId && location.IsActive, cancellationToken))
            throw Error("location_not_found", "Storage location not found.");
        if (command.Lines is null || command.Lines.Count == 0 ||
            command.Lines.Any(line => line is null) ||
            command.Lines.Select(line => line.ItemId).Distinct().Count() != command.Lines.Count)
            throw Error("invalid_stocktake", "A stocktake requires one count for each item.");

        var itemIds = command.Lines.Select(line => line.ItemId).Order().ToArray();
        var items = await db.Items.FromSqlInterpolated(
                $"SELECT * FROM items WHERE id = ANY({itemIds}) ORDER BY id FOR UPDATE")
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        if (items.Count != itemIds.Length || items.Values.Any(item =>
                item.LabId != labId || !item.IsActive ||
                (command.LocationId is Guid requestedLocation && item.LocationId != requestedLocation)))
            throw Error("item_not_found", "Every counted item must be active in this laboratory and location.");

        var unitCodes = items.Values.Select(item => item.UnitCode).Distinct().ToArray();
        var units = await db.Units.AsNoTracking()
            .Where(unit => unitCodes.Contains(unit.Code))
            .ToDictionaryAsync(unit => unit.Code, cancellationToken);
        var countedAssetIds = new HashSet<Guid>();
        var scannedUnder = new Dictionary<Guid, Guid>();
        foreach (var input in command.Lines)
        {
            var item = items[input.ItemId];
            if (item.Tracking == ItemTracking.Serialised)
            {
                if (input.CountedQty is not null || input.AssetUnitIds is null)
                    throw Error("asset_units_required", "Serialised items must be counted by scanned asset unit IDs.");
                if (input.AssetUnitIds.Distinct().Count() != input.AssetUnitIds.Count ||
                    input.AssetUnitIds.Any(id => !countedAssetIds.Add(id)))
                    throw Error("invalid_asset_units", "Asset unit IDs must be distinct across the stocktake.");
                foreach (var assetId in input.AssetUnitIds) scannedUnder[assetId] = input.ItemId;
            }
            else
            {
                if (input.CountedQty is not decimal quantity || input.AssetUnitIds is not null)
                    throw Error("invalid_count", "Bulk items require a counted quantity and cannot include asset IDs.");
                ValidateCountedQuantity(quantity, units[item.UnitCode].AllowsFraction);
            }
        }

        var assetItems = countedAssetIds.Count == 0
            ? new Dictionary<Guid, AssetUnit>()
            : await db.AssetUnits.AsNoTracking()
                .Where(asset => countedAssetIds.Contains(asset.Id))
                .ToDictionaryAsync(asset => asset.Id, cancellationToken);
        if (assetItems.Count != countedAssetIds.Count ||
            assetItems.Values.Any(asset => asset.LabId != labId || scannedUnder[asset.Id] != asset.ItemId))
            throw Error("invalid_asset_units", "Every scanned asset must belong to the item it was counted under, in this laboratory.");

        var sequences = await db.StockLedger.AsNoTracking()
            .Where(entry => itemIds.Contains(entry.ItemId))
            .GroupBy(entry => entry.ItemId)
            .Select(group => new { ItemId = group.Key, Sequence = group.Max(entry => entry.Sequence) })
            .ToDictionaryAsync(entry => entry.ItemId, entry => entry.Sequence, cancellationToken);
        var expectedAssets = await db.AssetUnits.AsNoTracking()
            .Where(asset => itemIds.Contains(asset.ItemId) && asset.Status == AssetUnitStatus.Available)
            .GroupBy(asset => asset.ItemId)
            .Select(group => new { ItemId = group.Key, Ids = group.Select(asset => asset.Id).ToArray() })
            .ToDictionaryAsync(entry => entry.ItemId, entry => entry.Ids, cancellationToken);

        var stocktake = new Stocktake
        {
            LabId = labId,
            LocationId = command.LocationId,
            CountedBy = currentUser.UserId,
            CountedAt = clock.GetUtcNow().UtcDateTime,
            Notes = command.Notes?.Trim()
        };
        db.Stocktakes.Add(stocktake);
        foreach (var input in command.Lines)
        {
            var item = items[input.ItemId];
            var assetIds = input.AssetUnitIds?.Order().ToArray() ?? [];
            db.StocktakeLines.Add(new StocktakeLine
            {
                StocktakeId = stocktake.Id,
                ItemId = item.Id,
                CountedQty = item.Tracking == ItemTracking.Serialised ? assetIds.Length : input.CountedQty!.Value,
                ExpectedAvailable = item.AvailableQty,
                SnapshotSequence = sequences.GetValueOrDefault(item.Id),
                CountedAssetUnitIds = assetIds,
                ExpectedAssetUnitIds = expectedAssets.GetValueOrDefault(item.Id) ?? []
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(stocktake.Id, cancellationToken);
    }

    public async Task<IReadOnlyList<StocktakeSummary>> ListAsync(
        Guid labId, StocktakeStatus? status, CancellationToken cancellationToken)
    {
        var accessibleLabs = await permissions.LabsAsync(currentUser.UserId, cancellationToken);
        if (!accessibleLabs.Contains(labId))
            throw new ForbiddenException();
        var query = db.Stocktakes.AsNoTracking().Where(stocktake => stocktake.LabId == labId);
        if (status is not null)
            query = query.Where(stocktake => stocktake.Status == status);
        var stocktakes = await query.OrderByDescending(stocktake => stocktake.CountedAt)
            .ThenByDescending(stocktake => stocktake.Id)
            .ToListAsync(cancellationToken);
        return stocktakes.Select(ToSummary).ToArray();
    }

    public async Task<StocktakeDetail> GetAsync(Guid stocktakeId, CancellationToken cancellationToken)
    {
        var stocktake = await db.Stocktakes.AsNoTracking()
            .SingleOrDefaultAsync(record => record.Id == stocktakeId, cancellationToken)
            ?? throw Error("stocktake_not_found", "Stocktake not found.");
        var summary = ToSummary(stocktake);
        var lines = await (
            from line in db.StocktakeLines.AsNoTracking()
            join item in db.Items.AsNoTracking() on line.ItemId equals item.Id
            where line.StocktakeId == stocktakeId
            orderby item.Id
            select new
            {
                line.ItemId,
                item.Sku,
                item.Name,
                line.CountedQty,
                line.ExpectedAvailable,
                line.SnapshotSequence,
                item.AvailableQty,
                line.CountedAssetUnitIds
            }).ToListAsync(cancellationToken);
        var latestSequences = lines.Count == 0
            ? new Dictionary<Guid, long>()
            : await db.StockLedger.AsNoTracking()
                .Where(entry => lines.Select(line => line.ItemId).Contains(entry.ItemId))
                .GroupBy(entry => entry.ItemId)
                .Select(group => new { ItemId = group.Key, Sequence = group.Max(entry => entry.Sequence) })
                .ToDictionaryAsync(entry => entry.ItemId, entry => entry.Sequence, cancellationToken);
        return new StocktakeDetail(summary, lines.Select(line => new StocktakeLineDetail(
            line.ItemId, line.Sku, line.Name, line.CountedQty, line.ExpectedAvailable,
            line.CountedQty - line.ExpectedAvailable, line.AvailableQty,
            latestSequences.GetValueOrDefault(line.ItemId) > line.SnapshotSequence,
            line.CountedAssetUnitIds)).ToArray());
    }

    public async Task<StocktakeApplyResult> ApplyAsync(
        Guid stocktakeId, string? reason, IPAddress? clientIp, CancellationToken cancellationToken)
    {
        RequireTransaction();
        if (string.IsNullOrWhiteSpace(reason))
            throw Error("reason_required", "A reason is required to apply a stocktake.");
        var stocktake = await LockStocktakeAsync(stocktakeId, cancellationToken);
        if (stocktake is null)
            throw Error("stocktake_not_found", "Stocktake not found.");
        if (stocktake.Status != StocktakeStatus.Draft)
            throw Error("not_draft", "Only a draft stocktake can be applied.");
        var isFallback = await RequireApplyPermissionsAsync(stocktake.LabId, cancellationToken);
        await EnsureActiveLabAsync(stocktake.LabId, cancellationToken);

        var lines = await db.StocktakeLines.Where(line => line.StocktakeId == stocktake.Id)
            .OrderBy(line => line.ItemId).ToListAsync(cancellationToken);
        var itemIds = lines.Select(line => line.ItemId).Order().ToArray();
        var items = itemIds.Length == 0
            ? new Dictionary<Guid, Item>()
            : await db.Items.FromSqlInterpolated(
                    $"SELECT * FROM items WHERE id = ANY({itemIds}) ORDER BY id FOR UPDATE")
                .ToDictionaryAsync(item => item.Id, cancellationToken);
        if (items.Count != itemIds.Length)
            throw Error("item_not_found", "A counted item is no longer available in this laboratory.");

        var latestAdjustments = itemIds.Length == 0
            ? new Dictionary<Guid, long>()
            : await db.StockLedger.AsNoTracking()
                .Where(entry => itemIds.Contains(entry.ItemId) && entry.Action == StockAction.StocktakeAdjustment)
                .GroupBy(entry => entry.ItemId)
                .Select(group => new { ItemId = group.Key, Sequence = group.Max(entry => entry.Sequence) })
                .ToDictionaryAsync(entry => entry.ItemId, entry => entry.Sequence, cancellationToken);
        var superseded = lines.Where(line =>
                latestAdjustments.GetValueOrDefault(line.ItemId) > line.SnapshotSequence)
            .Select(line => items[line.ItemId].Sku).ToArray();
        if (superseded.Length > 0)
            throw Error("stocktake_superseded",
                $"Another stocktake was applied after this count for: {string.Join(", ", superseded)}.");

        var assetIdsToLock = lines.SelectMany(line => line.ExpectedAssetUnitIds.Concat(line.CountedAssetUnitIds))
            .Distinct().Order().ToArray();
        var assets = assetIdsToLock.Length == 0
            ? []
            : await db.AssetUnits.FromSqlInterpolated(
                    $"SELECT * FROM asset_units WHERE id = ANY({assetIdsToLock}) ORDER BY id FOR UPDATE")
                .ToListAsync(cancellationToken);
        var assetsById = assets.ToDictionary(asset => asset.Id);
        var now = clock.GetUtcNow().UtcDateTime;
        var adjustments = new List<StocktakeAdjustmentResult>();
        var warnings = new List<StocktakeWarning>();
        var noteReason = reason.Trim();
        var departmentId = await DepartmentIdAsync(stocktake.LabId, cancellationToken);

        foreach (var line in lines)
        {
            var item = items[line.ItemId];
            if (item.Tracking == ItemTracking.Bulk)
            {
                var delta = line.CountedQty - line.ExpectedAvailable;
                if (delta == 0)
                    continue;
                if (item.AvailableQty + delta < 0)
                    throw Error("negative_stock", $"Applying the count would make {item.Sku} stock negative.");
                if (item.TotalQty + delta >= 1_000_000_000m)
                    throw Error("quantity_overflow", $"Applying the count would exceed the supported quantity for {item.Sku}.");
                var notes = BuildLedgerNotes(stocktake.Id, line.CountedQty, line.ExpectedAvailable, delta, noteReason);
                await ledger.ApplyAsync(item, null, StockAction.StocktakeAdjustment, delta, delta,
                    "Stocktake", stocktake.Id, departmentId,
                    currentUser.UserId, clientIp, notes, cancellationToken);
                adjustments.Add(new StocktakeAdjustmentResult(
                    item.Id, item.Sku, line.ExpectedAvailable, line.CountedQty, delta, []));
                continue;
            }

            var changedAssets = new List<Guid>();
            decimal applied = 0;
            foreach (var assetId in line.ExpectedAssetUnitIds.Except(line.CountedAssetUnitIds).Order())
            {
                if (!assetsById.TryGetValue(assetId, out var asset) || asset.ItemId != item.Id || asset.LabId != stocktake.LabId)
                    continue;
                if (asset.Status != AssetUnitStatus.Available)
                    continue;
                var notes = BuildLedgerNotes(stocktake.Id, line.CountedQty, line.ExpectedAvailable, -1, noteReason);
                await ledger.ApplyAsync(item, asset, StockAction.StocktakeAdjustment, -1, -1,
                    "Stocktake", stocktake.Id, departmentId,
                    currentUser.UserId, clientIp, notes, cancellationToken);
                asset.Status = AssetUnitStatus.WrittenOff;
                changedAssets.Add(asset.Id);
                applied -= 1;
            }

            foreach (var assetId in line.CountedAssetUnitIds.Order())
            {
                if (!assetsById.TryGetValue(assetId, out var asset) || asset.ItemId != item.Id || asset.LabId != stocktake.LabId)
                    continue;
                if (asset.Status == AssetUnitStatus.WrittenOff)
                {
                    var notes = BuildLedgerNotes(stocktake.Id, line.CountedQty, line.ExpectedAvailable, 1, noteReason);
                    await ledger.ApplyAsync(item, asset, StockAction.StocktakeAdjustment, 1, 1,
                        "Stocktake", stocktake.Id, departmentId,
                        currentUser.UserId, clientIp, notes, cancellationToken);
                    asset.Status = AssetUnitStatus.Available;
                    changedAssets.Add(asset.Id);
                    applied += 1;
                }
                else if (asset.Status is AssetUnitStatus.Issued or AssetUnitStatus.UnderRepair)
                {
                    warnings.Add(new StocktakeWarning(item.Id, item.Sku, asset.Id, asset.AssetTag, asset.Status.ToString()));
                }
            }

            if (changedAssets.Count > 0)
                adjustments.Add(new StocktakeAdjustmentResult(
                    item.Id, item.Sku, line.ExpectedAvailable, line.CountedQty, applied, changedAssets));
        }

        stocktake.Status = StocktakeStatus.Applied;
        stocktake.AppliedBy = currentUser.UserId;
        stocktake.AppliedAt = now;
        stocktake.Reason = noteReason;
        AddAppliedAudit(stocktake, clientIp, isFallback, adjustments);
        await db.SaveChangesAsync(cancellationToken);
        return new StocktakeApplyResult(ToSummary(stocktake), adjustments, warnings);
    }

    public async Task CancelAsync(Guid stocktakeId, IPAddress? clientIp, CancellationToken cancellationToken)
    {
        RequireTransaction();
        var stocktake = await LockStocktakeAsync(stocktakeId, cancellationToken);
        if (stocktake is null)
            throw Error("stocktake_not_found", "Stocktake not found.");
        if (stocktake.Status != StocktakeStatus.Draft)
            throw Error("not_draft", "Only a draft stocktake can be cancelled.");

        if (stocktake.CountedBy != currentUser.UserId)
            await RequireApplyPermissionsAsync(stocktake.LabId, cancellationToken);
        else
            await guard.RequireAsync(stocktake.LabId, Perm.AuditStocktake, cancellationToken);

        stocktake.Status = StocktakeStatus.Cancelled;
        await db.SaveChangesAsync(cancellationToken);
    }

    private void AddAppliedAudit(
        Stocktake stocktake, IPAddress? clientIp, bool isFallback,
        IReadOnlyList<StocktakeAdjustmentResult> adjustments)
    {
        db.AdminAuditLog.Add(new AdminAuditLogEntry
        {
            ActorId = currentUser.UserId,
            Action = "StocktakeApplied",
            Entity = "stocktakes",
            EntityId = stocktake.Id,
            Before = JsonSerializer.SerializeToDocument(new { status = StocktakeStatus.Draft.ToString() }),
            After = JsonSerializer.SerializeToDocument(new
            {
                stocktake.LabId,
                stocktake.LocationId,
                stocktake.CountedBy,
                stocktake.AppliedBy,
                stocktake.AppliedAt,
                stocktake.Reason,
                isFallback,
                adjustments
            }),
            ClientIp = clientIp
        });
    }

    private async Task<bool> RequireApplyPermissionsAsync(Guid labId, CancellationToken cancellationToken)
    {
        var fallback = await guard.RequireAsync(labId, Perm.IncidentApprove, cancellationToken);
        var itemsEdit = await permissions.DecideAsync(currentUser.UserId, labId, Perm.ItemsEdit, cancellationToken);
        if (!itemsEdit.Allowed && !fallback)
            throw new ForbiddenException();
        return fallback;
    }

    private async Task EnsureActiveLabAsync(Guid labId, CancellationToken cancellationToken)
    {
        var status = await db.Labs.Where(lab => lab.Id == labId)
            .Select(lab => (LabStatus?)lab.Status).SingleOrDefaultAsync(cancellationToken);
        if (status is null)
            throw Error("lab_not_found", "Laboratory not found.");
        if (status != LabStatus.Active)
            throw Error("lab_archived", "Stock cannot be adjusted in an archived laboratory.");
    }

    private async Task<Guid> DepartmentIdAsync(Guid labId, CancellationToken cancellationToken) =>
        await db.Labs.Where(lab => lab.Id == labId).Select(lab => lab.DepartmentId)
            .SingleAsync(cancellationToken);

    private async Task<Stocktake?> LockStocktakeAsync(Guid stocktakeId, CancellationToken cancellationToken) =>
        await db.Stocktakes.FromSqlInterpolated(
                $"SELECT * FROM stocktakes WHERE id = {stocktakeId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);

    private static StocktakeSummary ToSummary(Stocktake stocktake) =>
        new(stocktake.Id, stocktake.LabId, stocktake.LocationId, stocktake.Status.ToString(),
            stocktake.CountedBy, stocktake.CountedAt, stocktake.AppliedBy, stocktake.AppliedAt,
            stocktake.Reason, stocktake.Notes);

    private static string BuildLedgerNotes(Guid stocktakeId, decimal counted, decimal expected, decimal delta, string reason) =>
        FormattableString.Invariant(
            $"Stocktake {stocktakeId}: counted {counted}, expected {expected}, adjusted {delta}. {reason}");

    private static void ValidateCountedQuantity(decimal quantity, bool allowsFraction)
    {
        if (quantity < 0 || quantity >= 1_000_000_000m || decimal.Round(quantity, 3) != quantity ||
            (!allowsFraction && decimal.Truncate(quantity) != quantity))
            throw Error("invalid_count", "Counted quantity must be non-negative and valid for the item's unit.");
    }

    private void RequireTransaction()
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Stocktake changes require an active scoped transaction.");
    }

    private static StocktakeException Error(string code, string message) => new(code, message);
}
