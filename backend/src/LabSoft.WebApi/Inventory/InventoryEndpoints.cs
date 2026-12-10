using System.Text.Json.Serialization;
using System.Text.Json;
using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using LabSoft.WebApi;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LabSoft.WebApi.Inventory;

/// <summary>Fields that staff may set when creating or updating an item.</summary>
public sealed record ItemRequest(
    string? Sku,
    string? Name,
    string? Description,
    string? Category,
    string? Kind,
    string? Tracking,
    string? UnitCode,
    Guid? LocationId,
    decimal MinThreshold,
    string? BatchNo,
    DateOnly? ExpiryDate,
    decimal? MaxQtyPerStudent = null);

/// <summary>Fields that staff may set when creating a storage location.</summary>
public sealed record StorageLocationRequest(
    string? Level,
    Guid? ParentId,
    string? Code,
    string? Description);

/// <summary>An item returned by the inventory API.</summary>
public sealed record ItemResponse(
    Guid Id,
    Guid LabId,
    string Sku,
    string Name,
    string? Description,
    string Category,
    string Kind,
    string Tracking,
    string UnitCode,
    Guid? LocationId,
    decimal TotalQty,
    decimal AvailableQty,
    decimal MinThreshold,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? AverageUnitCost,
    string? BatchNo,
    DateOnly? ExpiryDate,
    bool IsActive,
    decimal? MaxQtyPerStudent);

/// <summary>A storage location and its active child locations.</summary>
public sealed record StorageLocationResponse(
    Guid Id,
    Guid LabId,
    string Level,
    Guid? ParentId,
    string Code,
    string? Description,
    IReadOnlyList<StorageLocationResponse> Children);

/// <summary>A unit of measurement from the catalogue.</summary>
public sealed record UnitResponse(string Code, string Label, bool AllowsFraction);

/// <summary>An append-only stock ledger entry for an item.</summary>
public sealed record StockLedgerEntryResponse(
    long Sequence,
    Guid LabId,
    Guid ItemId,
    Guid? AssetUnitId,
    string? AssetTag,
    string Action,
    decimal DeltaTotal,
    decimal DeltaAvailable,
    decimal TotalAfter,
    decimal AvailableAfter,
    string ReferenceType,
    Guid ReferenceId,
    Guid? ActorId,
    string? ActorName,
    string? Notes,
    DateTime CreatedAt);

/// <summary>A serialised asset returned by the scan API.</summary>
public sealed record AssetUnitResponse(
    Guid Id,
    Guid ItemId,
    Guid LabId,
    string AssetTag,
    string? SerialNo,
    string Status,
    string ItemSku,
    string ItemName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? AcquisitionCost);

/// <summary>A student returned by the scan API.</summary>
public sealed record StudentScanResponse(
    Guid Id,
    string RollNo,
    string FullName,
    string Program,
    string Batch);

/// <summary>The discriminated result returned when scanning a supported code.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ItemScanResult), "item")]
[JsonDerivedType(typeof(AssetScanResult), "asset")]
[JsonDerivedType(typeof(LocationScanResult), "location")]
[JsonDerivedType(typeof(StudentScanResult), "student")]
public abstract record ScanResult;

/// <summary>A scanned catalogue item.</summary>
public sealed record ItemScanResult(ItemResponse Item) : ScanResult;

/// <summary>A scanned serialised asset.</summary>
public sealed record AssetScanResult(AssetUnitResponse AssetUnit) : ScanResult;

/// <summary>A scanned storage location.</summary>
public sealed record LocationScanResult(StorageLocationResponse Location) : ScanResult;

/// <summary>A scanned student roll number or ID-card barcode value.</summary>
public sealed record StudentScanResult(StudentScanResponse Student) : ScanResult;

public static class InventoryEndpoints
{
    public static void MapInventoryEndpoints(this WebApplication app)
    {
        var routes = app.MapGroup("/api").RequireAuthorization();

        routes.MapGet("/units", ListUnitsAsync)
            .WithName("ListUnits")
            .WithSummary("List configured units of measurement")
            .WithDescription("Returns units of measurement visible to active staff.")
            .Produces<IReadOnlyList<UnitResponse>>()
            .Produces(StatusCodes.Status403Forbidden);

        routes.MapGet("/labs/{labId:guid}/scan/{code}", ScanAsync)
            .WithName("ScanCode")
            .WithSummary("Resolve an inventory label, asset label, storage label, or student ID")
            .WithDescription("Resolves codes only in the specified readable lab, or resolves a 10-digit student roll number.")
            .Produces<ScanResult>()
            .Produces(StatusCodes.Status404NotFound);

        routes.MapGet("/labs/{labId:guid}/items", ListItemsAsync)
            .WithName("ListLabItems")
            .WithSummary("List items in a laboratory")
            .WithDescription("Returns active items visible to staff assigned to the laboratory.")
            .Produces<IReadOnlyList<ItemResponse>>()
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);
        routes.MapGet("/labs/{labId:guid}/items/{itemId:guid}", GetItemAsync)
            .WithName("GetLabItem")
            .WithSummary("Get an item in a laboratory")
            .WithDescription("Returns an active item, including cost only when the caller has cost.view.")
            .Produces<ItemResponse>()
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);
        routes.MapPost("/labs/{labId:guid}/items", CreateItemAsync)
            .WithName("CreateLabItem")
            .WithSummary("Create an item in a laboratory")
            .WithDescription("Creates an item with zero stock; stock quantities are changed only through LedgerWriter.")
            .Produces<ItemResponse>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);
        routes.MapPut("/labs/{labId:guid}/items/{itemId:guid}", UpdateItemAsync)
            .WithName("UpdateLabItem")
            .WithSummary("Update an item in a laboratory")
            .WithDescription("Updates catalogue fields without changing stock quantities or cost.")
            .Produces<ItemResponse>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);
        routes.MapGet("/labs/{labId:guid}/items/{itemId:guid}/ledger", GetItemLedgerAsync)
            .WithName("GetLabItemLedger")
            .WithSummary("Get stock ledger entries for an item")
            .WithDescription("Returns append-only stock ledger rows for the item in a readable laboratory.")
            .Produces<IReadOnlyList<StockLedgerEntryResponse>>()
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);
        routes.MapGet("/labs/{labId:guid}/items/{itemId:guid}/assets", ListItemAssetsAsync)
            .WithName("ListLabItemAssets")
            .WithSummary("List serialised asset units for an item")
            .WithDescription("Returns serialised asset units for an item, including cost only when the caller has cost.view.")
            .Produces<IReadOnlyList<AssetUnitResponse>>()
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);

        routes.MapGet("/labs/{labId:guid}/locations", ListLocationsAsync)
            .WithName("ListLabLocations")
            .WithSummary("Get the storage location tree for a laboratory")
            .WithDescription("Returns active almirahs with nested shelves and boxes.")
            .Produces<IReadOnlyList<StorageLocationResponse>>()
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);
        routes.MapPost("/labs/{labId:guid}/locations", CreateLocationAsync)
            .WithName("CreateLabLocation")
            .WithSummary("Create an almirah, shelf, or box")
            .WithDescription("Creates an active location with a parent in the immediately higher level of the same lab.")
            .Produces<StorageLocationResponse>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> ListUnitsAsync(
        ICurrentUser currentUser,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (!await IsStaffAsync(currentUser, db, cancellationToken))
        {
            return TypedResults.Forbid();
        }

        var units = await db.Units.AsNoTracking()
            .OrderBy(unit => unit.Code)
            .Select(unit => new UnitResponse(unit.Code, unit.Label, unit.AllowsFraction))
            .ToListAsync(cancellationToken);
        return TypedResults.Ok<IReadOnlyList<UnitResponse>>(units);
    }

    private static async Task<IResult> ScanAsync(
        Guid labId,
        string code,
        ICurrentUser currentUser,
        IPermissionService permissions,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (!await IsStaffAsync(currentUser, db, cancellationToken))
        {
            return TypedResults.Forbid();
        }

        if (!await CanReadLabAsync(labId, currentUser, permissions, db, cancellationToken))
        {
            return TypedResults.NotFound();
        }
        if (!await db.Labs.AsNoTracking().AnyAsync(l => l.Id == labId && l.Status == LabStatus.Active, cancellationToken))
        {
            return TypedResults.NotFound();
        }

        if (code.StartsWith("LS1:I:", StringComparison.Ordinal))
        {
            var sku = code["LS1:I:".Length..];
            if (string.IsNullOrWhiteSpace(sku))
            {
                return TypedResults.NotFound();
            }

            var item = await db.Items.AsNoTracking()
                .SingleOrDefaultAsync(
                    record => record.LabId == labId && record.Sku == sku && record.IsActive,
                    cancellationToken);
            if (item is null)
            {
                return TypedResults.NotFound();
            }

            var canViewCost = await permissions.HasAsync(
                currentUser.UserId, labId, Perm.CostView, cancellationToken);
            return TypedResults.Ok<ScanResult>(new ItemScanResult(ItemDto(item, canViewCost)));
        }

        if (code.StartsWith("LS1:A:", StringComparison.Ordinal))
        {
            var assetTag = code["LS1:A:".Length..];
            if (string.IsNullOrWhiteSpace(assetTag))
            {
                return TypedResults.NotFound();
            }

            var match = await (
                from asset in db.AssetUnits.AsNoTracking()
                join item in db.Items.AsNoTracking() on asset.ItemId equals item.Id
                where asset.AssetTag == assetTag &&
                    asset.LabId == labId &&
                    item.LabId == labId &&
                    item.IsActive
                select new { Asset = asset, Item = item })
                .SingleOrDefaultAsync(cancellationToken);
            if (match is null)
            {
                return TypedResults.NotFound();
            }

            var canViewCost = await permissions.HasAsync(
                currentUser.UserId, labId, Perm.CostView, cancellationToken);
            return TypedResults.Ok<ScanResult>(new AssetScanResult(new AssetUnitResponse(
                match.Asset.Id,
                match.Asset.ItemId,
                match.Asset.LabId,
                match.Asset.AssetTag,
                match.Asset.SerialNo,
                match.Asset.Status.ToString(),
                match.Item.Sku,
                match.Item.Name,
                canViewCost ? match.Asset.AcquisitionCost : null)));
        }

        if (code.StartsWith("LS1:L:", StringComparison.Ordinal))
        {
            var locationCode = code["LS1:L:".Length..];
            if (string.IsNullOrWhiteSpace(locationCode))
            {
                return TypedResults.NotFound();
            }

            var location = await db.StorageLocations.AsNoTracking()
                .SingleOrDefaultAsync(
                    record => record.LabId == labId &&
                        record.Code == locationCode &&
                        record.IsActive,
                    cancellationToken);
            if (location is null)
            {
                return TypedResults.NotFound();
            }

            var locations = await db.StorageLocations.AsNoTracking()
                .Where(record => record.LabId == labId && record.IsActive)
                .OrderBy(record => record.Code)
                .ToListAsync(cancellationToken);
            var rootLocations = BuildLocationTree(locations, null);
            var scannedLocation = FindLocation(rootLocations, location.Id);
            return scannedLocation is null
                ? TypedResults.NotFound()
                : TypedResults.Ok<ScanResult>(new LocationScanResult(scannedLocation));
        }

        if (code.Length == 10 && code.All(character => character is >= '0' and <= '9'))
        {
            var student = await db.Students.AsNoTracking()
                .SingleOrDefaultAsync(
                    record => record.RollNo == code && record.IsActive,
                    cancellationToken);
            return student is null
                ? TypedResults.NotFound()
                : TypedResults.Ok<ScanResult>(new StudentScanResult(new StudentScanResponse(
                    student.Id,
                    student.RollNo,
                    student.FullName,
                    student.Program,
                    student.Batch)));
        }

        return TypedResults.NotFound();
    }

    private static async Task<IResult> ListItemsAsync(
        Guid labId,
        string? search,
        Guid? locationId,
        bool? includeArchived,
        ICurrentUser currentUser,
        IPermissionService permissions,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        var lab = await db.Labs.AsNoTracking().SingleOrDefaultAsync(record => record.Id == labId, cancellationToken);
        if (lab is null)
        {
            return TypedResults.NotFound();
        }

        if (!await CanReadLabAsync(labId, currentUser, permissions, db, cancellationToken))
        {
            return TypedResults.Forbid();
        }
        if (lab.Status == LabStatus.Archived && includeArchived != true)
        {
            return TypedResults.Ok<IReadOnlyList<ItemResponse>>([]);
        }

        var items = db.Items.AsNoTracking().Where(item => item.LabId == labId && item.IsActive);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = TextSearchPattern.Contains(search.Trim());
            items = items.Where(item =>
                EF.Functions.ILike(item.Sku, pattern, TextSearchPattern.EscapeCharacter) ||
                EF.Functions.ILike(item.Name, pattern, TextSearchPattern.EscapeCharacter));
        }

        if (locationId is not null)
        {
            items = items.Where(item => item.LocationId == locationId);
        }

        var canViewCost = await permissions.HasAsync(
            currentUser.UserId, labId, Perm.CostView, cancellationToken);
        var result = await items.OrderBy(item => item.Name)
            .Select(item => new ItemResponse(
                item.Id,
                item.LabId,
                item.Sku,
                item.Name,
                item.Description,
                item.Category,
                item.Kind.ToString(),
                item.Tracking.ToString(),
                item.UnitCode,
                item.LocationId,
                item.TotalQty,
                item.AvailableQty,
                item.MinThreshold,
                canViewCost ? item.AverageUnitCost : null,
                item.BatchNo,
                item.ExpiryDate,
                item.IsActive,
                item.MaxQtyPerStudent))
            .ToListAsync(cancellationToken);
        return TypedResults.Ok<IReadOnlyList<ItemResponse>>(result);
    }

    private static async Task<IResult> GetItemAsync(
        Guid labId,
        Guid itemId,
        ICurrentUser currentUser,
        IPermissionService permissions,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (!await CanReadLabAsync(labId, currentUser, permissions, db, cancellationToken))
        {
            return TypedResults.Forbid();
        }

        var item = await db.Items.AsNoTracking()
            .SingleOrDefaultAsync(record =>
                record.Id == itemId && record.LabId == labId && record.IsActive,
                cancellationToken);
        if (item is null)
        {
            return TypedResults.NotFound();
        }

        if (!await CanReadLabAsync(item.LabId, currentUser, permissions, db, cancellationToken))
        {
            return TypedResults.Forbid();
        }

        var canViewCost = await permissions.HasAsync(
            currentUser.UserId, item.LabId, Perm.CostView, cancellationToken);
        return TypedResults.Ok(ItemDto(item, canViewCost));
    }

    private static async Task<IResult> CreateItemAsync(
        Guid labId,
        ItemRequest request,
        ICurrentUser currentUser,
        LabGuard labGuard,
        IPermissionService permissions,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        var lab = await db.Labs.FromSqlInterpolated($"SELECT * FROM labs WHERE id = {labId} FOR SHARE")
            .SingleOrDefaultAsync(cancellationToken);
        if (lab is null)
        {
            return TypedResults.NotFound();
        }

        await labGuard.RequireAsync(lab.Id, Perm.ItemsEdit, cancellationToken);
        if (lab.Status != LabStatus.Active)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "lab_archived");
        }

        if (!TryParseItem(request, out var kind, out var tracking))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid item fields.");
        }

        if (!await db.Units.AnyAsync(unit => unit.Code == request.UnitCode, cancellationToken))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Unknown unit code.");
        }

        if (!await IsValidLocationAsync(db, labId, request.LocationId, cancellationToken))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Location must be active and belong to this lab.");
        }

        var now = DateTime.UtcNow;
        var item = new Item
        {
            LabId = lab.Id,
            Sku = request.Sku!.Trim(),
            Name = request.Name!.Trim(),
            Description = request.Description,
            Category = request.Category!.Trim(),
            Kind = kind,
            Tracking = tracking,
            UnitCode = request.UnitCode!.Trim(),
            LocationId = request.LocationId,
            MinThreshold = request.MinThreshold,
            MaxQtyPerStudent = request.MaxQtyPerStudent,
            BatchNo = request.BatchNo,
            ExpiryDate = request.ExpiryDate,
            BelowThresholdSince = 0 < request.MinThreshold ? now : null,
            CreatedAt = now,
            UpdatedAt = now
        };
        db.Items.Add(item);
        if (item.MaxQtyPerStudent is not null)
        {
            AuditLimit(db, currentUser.UserId, item, null, item.MaxQtyPerStudent);
        }
        if (!await SaveUniqueAsync(db, cancellationToken))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "duplicate_sku");
        }

        var canViewCost = await permissions.HasAsync(
            currentUser.UserId, labId, Perm.CostView, cancellationToken);
        return TypedResults.Created(
            $"/api/labs/{labId}/items/{item.Id}",
            ItemDto(item, canViewCost));
    }

    private static async Task<IResult> UpdateItemAsync(
        Guid labId,
        Guid itemId,
        ItemRequest request,
        LabGuard labGuard,
        IPermissionService permissions,
        ICurrentUser currentUser,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (!await CanReadLabAsync(labId, currentUser, permissions, db, cancellationToken))
        {
            return TypedResults.Forbid();
        }

        var lab = await db.Labs.FromSqlInterpolated($"SELECT * FROM labs WHERE id = {labId} FOR SHARE")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var item = await db.Items.FromSqlInterpolated($"SELECT * FROM items WHERE id = {itemId} AND lab_id = {labId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (item is null)
        {
            return TypedResults.NotFound();
        }

        await labGuard.RequireAsync(item.LabId, Perm.ItemsEdit, cancellationToken);
        if (lab is null || lab.Status != LabStatus.Active || !item.IsActive)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "item_or_lab_inactive");
        }

        if (!TryParseItem(request, out var kind, out var tracking))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid item fields.");
        }

        if (!await db.Units.AnyAsync(unit => unit.Code == request.UnitCode, cancellationToken))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Unknown unit code.");
        }

        if (!await IsValidLocationAsync(db, labId, request.LocationId, cancellationToken))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Location must be active and belong to this lab.");
        }

        var classificationChanged = item.Kind != kind ||
            item.Tracking != tracking ||
            !string.Equals(item.UnitCode, request.UnitCode, StringComparison.Ordinal);
        if (classificationChanged &&
            (item.TotalQty != 0 ||
             await db.AssetUnits.AnyAsync(asset => asset.ItemId == itemId, cancellationToken) ||
             await db.IssueLines.AnyAsync(line => line.ItemId == itemId, cancellationToken) ||
             await db.StockLedger.AnyAsync(entry => entry.ItemId == itemId, cancellationToken)))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "item_classification_has_stock_history");
        }

        if (item.MaxQtyPerStudent != request.MaxQtyPerStudent)
        {
            AuditLimit(db, currentUser.UserId, item, item.MaxQtyPerStudent, request.MaxQtyPerStudent);
        }
        var now = DateTime.UtcNow;
        item.Sku = request.Sku!.Trim();
        item.Name = request.Name!.Trim();
        item.Description = request.Description;
        item.Category = request.Category!.Trim();
        item.Kind = kind;
        item.Tracking = tracking;
        item.UnitCode = request.UnitCode!.Trim();
        item.LocationId = request.LocationId;
        item.MinThreshold = request.MinThreshold;
        item.BelowThresholdSince = item.AvailableQty < item.MinThreshold
            ? item.BelowThresholdSince ?? now
            : null;
        item.MaxQtyPerStudent = request.MaxQtyPerStudent;
        item.BatchNo = request.BatchNo;
        item.ExpiryDate = request.ExpiryDate;
        item.UpdatedAt = now;

        if (!await SaveUniqueAsync(db, cancellationToken))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "duplicate_sku");
        }

        var canViewCost = await permissions.HasAsync(
            currentUser.UserId, item.LabId, Perm.CostView, cancellationToken);
        return TypedResults.Ok(ItemDto(item, canViewCost));
    }

    private static async Task<IResult> GetItemLedgerAsync(
        Guid labId,
        Guid itemId,
        int? limit,
        ICurrentUser currentUser,
        IPermissionService permissions,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (!await IsStaffAsync(currentUser, db, cancellationToken))
        {
            return TypedResults.Forbid();
        }

        var accessibleLabs = await permissions.LabsAsync(currentUser.UserId, cancellationToken);
        if (!accessibleLabs.Contains(labId))
        {
            return TypedResults.NotFound();
        }

        var itemExists = await db.Items.AsNoTracking()
            .AnyAsync(record => record.Id == itemId && record.LabId == labId, cancellationToken);
        if (!itemExists)
        {
            return TypedResults.NotFound();
        }

        var take = Math.Clamp(limit ?? 200, 1, 500);
        var canViewCost = await permissions.HasAsync(currentUser.UserId, labId, Perm.CostView, cancellationToken);
        var entries = await (
            from entry in db.StockLedger.AsNoTracking()
            where entry.LabId == labId && entry.ItemId == itemId
            join asset in db.AssetUnits.AsNoTracking() on entry.AssetUnitId equals asset.Id into assetGroup
            from asset in assetGroup.DefaultIfEmpty()
            join actor in db.StaffUsers.AsNoTracking() on entry.ActorId equals actor.Id into actorGroup
            from actor in actorGroup.DefaultIfEmpty()
            orderby entry.Sequence descending
            select new StockLedgerEntryResponse(
                entry.Sequence,
                entry.LabId,
                entry.ItemId,
                entry.AssetUnitId,
                asset != null ? asset.AssetTag : null,
                entry.Action.ToString(),
                entry.DeltaTotal,
                entry.DeltaAvailable,
                entry.TotalAfter,
                entry.AvailableAfter,
                entry.ReferenceType,
                entry.ReferenceId,
                entry.ActorId,
                actor != null ? actor.FullName : null,
                !canViewCost && (entry.Action == StockAction.TransferOut || entry.Action == StockAction.TransferIn)
                    ? null : entry.Notes,
                entry.CreatedAt))
            .Take(take)
            .ToListAsync(cancellationToken);

        return TypedResults.Ok<IReadOnlyList<StockLedgerEntryResponse>>(entries);
    }

    private static async Task<IResult> ListItemAssetsAsync(
        Guid labId,
        Guid itemId,
        bool? includeArchived,
        ICurrentUser currentUser,
        IPermissionService permissions,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (!await IsStaffAsync(currentUser, db, cancellationToken))
        {
            return TypedResults.Forbid();
        }

        var accessibleLabs = await permissions.LabsAsync(currentUser.UserId, cancellationToken);
        if (!accessibleLabs.Contains(labId))
        {
            return TypedResults.NotFound();
        }

        var item = await db.Items.AsNoTracking()
            .SingleOrDefaultAsync(record => record.Id == itemId && record.LabId == labId, cancellationToken);
        if (item is null)
        {
            return TypedResults.NotFound();
        }
        if (includeArchived != true && await db.Labs.AsNoTracking()
                .AnyAsync(l => l.Id == labId && l.Status == LabStatus.Archived, cancellationToken))
        {
            return TypedResults.Ok<IReadOnlyList<AssetUnitResponse>>([]);
        }

        var canViewCost = await permissions.HasAsync(
            currentUser.UserId, labId, Perm.CostView, cancellationToken);
        var assets = await db.AssetUnits.AsNoTracking()
            .Where(asset => asset.LabId == labId && asset.ItemId == itemId)
            .OrderBy(asset => asset.AssetTag)
            .Select(asset => new AssetUnitResponse(
                asset.Id,
                asset.ItemId,
                asset.LabId,
                asset.AssetTag,
                asset.SerialNo,
                asset.Status.ToString(),
                item.Sku,
                item.Name,
                canViewCost ? asset.AcquisitionCost : null))
            .ToListAsync(cancellationToken);

        return TypedResults.Ok<IReadOnlyList<AssetUnitResponse>>(assets);
    }

    private static async Task<IResult> ListLocationsAsync(
        Guid labId,
        bool? includeArchived,
        ICurrentUser currentUser,
        IPermissionService permissions,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (!await db.Labs.AsNoTracking().AnyAsync(record => record.Id == labId, cancellationToken))
        {
            return TypedResults.NotFound();
        }

        if (!await CanReadLabAsync(labId, currentUser, permissions, db, cancellationToken))
        {
            return TypedResults.Forbid();
        }
        if (includeArchived != true && await db.Labs.AsNoTracking()
                .AnyAsync(l => l.Id == labId && l.Status == LabStatus.Archived, cancellationToken))
        {
            return TypedResults.Ok<IReadOnlyList<StorageLocationResponse>>([]);
        }

        var locations = await db.StorageLocations.AsNoTracking()
            .Where(location => location.LabId == labId && location.IsActive)
            .OrderBy(location => location.Code)
            .ToListAsync(cancellationToken);
        return TypedResults.Ok<IReadOnlyList<StorageLocationResponse>>(
            BuildLocationTree(locations, null));
    }

    private static async Task<IResult> CreateLocationAsync(
        Guid labId,
        StorageLocationRequest request,
        LabGuard labGuard,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        var lab = await db.Labs.FromSqlInterpolated($"SELECT * FROM labs WHERE id = {labId} FOR SHARE")
            .SingleOrDefaultAsync(cancellationToken);
        if (lab is null)
        {
            return TypedResults.NotFound();
        }

        await labGuard.RequireAsync(lab.Id, Perm.ItemsEdit, cancellationToken);
        if (lab.Status != LabStatus.Active)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "lab_archived");
        }

        if (!TryParseLevel(request.Level, out var level) ||
            string.IsNullOrWhiteSpace(request.Code) ||
            !await IsValidParentAsync(db, labId, level, request.ParentId, cancellationToken))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid storage location or parent.");
        }

        var location = new StorageLocation
        {
            LabId = labId,
            Level = level,
            ParentId = request.ParentId,
            Code = request.Code.Trim(),
            Description = request.Description
        };
        db.StorageLocations.Add(location);
        if (!await SaveUniqueAsync(db, cancellationToken))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "duplicate_location_code");
        }

        return TypedResults.Created(
            $"/api/labs/{labId}/scan/LS1:L:{Uri.EscapeDataString(location.Code)}",
            new StorageLocationResponse(
                location.Id, location.LabId, location.Level.ToString(), location.ParentId,
                location.Code, location.Description, []));
    }

    private static bool TryParseItem(ItemRequest request, out ItemKind kind, out ItemTracking tracking)
    {
        kind = default;
        tracking = default;
        return !string.IsNullOrWhiteSpace(request.Sku) &&
            !string.IsNullOrWhiteSpace(request.Name) &&
            !string.IsNullOrWhiteSpace(request.Category) &&
            request.MinThreshold >= 0 &&
            (request.MaxQtyPerStudent is null || (request.MaxQtyPerStudent > 0 &&
                request.MaxQtyPerStudent < 1_000_000_000m &&
                decimal.Round(request.MaxQtyPerStudent.Value, 3) == request.MaxQtyPerStudent)) &&
            TryParseEnum(request.Kind, out kind) &&
            TryParseEnum(request.Tracking, out tracking) &&
            (tracking != ItemTracking.Serialised || (kind == ItemKind.Returnable && request.UnitCode == "pcs"));
    }

    private static bool TryParseLevel(string? value, out StorageLocationLevel level) =>
        TryParseEnum(value, out level);

    private static bool TryParseEnum<TEnum>(string? value, out TEnum result)
        where TEnum : struct, Enum
    {
        result = default;
        return !string.IsNullOrWhiteSpace(value) &&
            Enum.GetNames<TEnum>().Contains(value, StringComparer.OrdinalIgnoreCase) &&
            Enum.TryParse(value, ignoreCase: true, out result);
    }

    private static async Task<bool> IsValidLocationAsync(
        AppDbContext db,
        Guid labId,
        Guid? locationId,
        CancellationToken cancellationToken) =>
        locationId is null || await db.StorageLocations.AnyAsync(
            location => location.Id == locationId &&
                location.LabId == labId &&
                location.IsActive,
            cancellationToken);

    private static async Task<bool> IsValidParentAsync(
        AppDbContext db,
        Guid labId,
        StorageLocationLevel level,
        Guid? parentId,
        CancellationToken cancellationToken)
    {
        if (level == StorageLocationLevel.Almirah)
        {
            return parentId is null;
        }

        if (parentId is null)
        {
            return false;
        }

        var requiredParentLevel = level == StorageLocationLevel.Shelf
            ? StorageLocationLevel.Almirah
            : StorageLocationLevel.Shelf;
        return await db.StorageLocations.AnyAsync(
            parent => parent.Id == parentId &&
                parent.LabId == labId &&
                parent.Level == requiredParentLevel &&
                parent.IsActive,
            cancellationToken);
    }

    private static async Task<bool> IsStaffAsync(
        ICurrentUser currentUser,
        AppDbContext db,
        CancellationToken cancellationToken) =>
        !currentUser.IsStudent && await db.StaffUsers.AsNoTracking()
            .AnyAsync(user => user.Id == currentUser.UserId && user.IsActive, cancellationToken);

    private static async Task<bool> CanReadLabAsync(
        Guid labId,
        ICurrentUser currentUser,
        IPermissionService permissions,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (!await IsStaffAsync(currentUser, db, cancellationToken))
        {
            return false;
        }

        var accessibleLabs = await permissions.LabsAsync(currentUser.UserId, cancellationToken);
        return accessibleLabs.Contains(labId);
    }

    private static ItemResponse ItemDto(Item item, bool canViewCost) =>
        new(
            item.Id,
            item.LabId,
            item.Sku,
            item.Name,
            item.Description,
            item.Category,
            item.Kind.ToString(),
            item.Tracking.ToString(),
            item.UnitCode,
            item.LocationId,
            item.TotalQty,
            item.AvailableQty,
            item.MinThreshold,
            canViewCost ? item.AverageUnitCost : null,
            item.BatchNo,
            item.ExpiryDate,
            item.IsActive,
            item.MaxQtyPerStudent);

    private static void AuditLimit(AppDbContext db, Guid actorId, Item item, decimal? before, decimal? after)
    {
        db.AdminAuditLog.Add(new AdminAuditLogEntry
        {
            ActorId = actorId,
            Action = "item.limit.update",
            Entity = "item",
            EntityId = item.Id,
            Before = JsonSerializer.SerializeToDocument(new { item.LabId, maxQtyPerStudent = before }),
            After = JsonSerializer.SerializeToDocument(new { item.LabId, maxQtyPerStudent = after })
        });
    }

    private static IReadOnlyList<StorageLocationResponse> BuildLocationTree(
        IReadOnlyList<StorageLocation> locations,
        Guid? parentId) =>
        locations.Where(location => location.ParentId == parentId)
            .Select(location => new StorageLocationResponse(
                location.Id,
                location.LabId,
                location.Level.ToString(),
                location.ParentId,
                location.Code,
                location.Description,
                BuildLocationTree(locations, location.Id)))
            .ToArray();

    private static StorageLocationResponse? FindLocation(
        IReadOnlyList<StorageLocationResponse> locations,
        Guid id)
    {
        foreach (var location in locations)
        {
            if (location.Id == id)
            {
                return location;
            }

            var match = FindLocation(location.Children, id);
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    private static async Task<bool> SaveUniqueAsync(
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return false;
        }
    }
}
