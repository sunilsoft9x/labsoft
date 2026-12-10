using LabSoft.Application.Authorization;
using LabSoft.Infrastructure.Labels;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.WebApi.Inventory;

/// <summary>Request payload for generating barcode label PDFs.</summary>
public sealed record LabelsRequest(
    IReadOnlyList<Guid>? ItemIds,
    IReadOnlyList<Guid>? AssetIds,
    IReadOnlyList<Guid>? LocationIds,
    string? Format);

public static class LabelEndpoints
{
    private const int MaxLabelsPerRequest = 500;

    public static void MapLabelEndpoints(this WebApplication app)
    {
        app.MapPost("/api/labels", GenerateLabelsAsync)
            .RequireAuthorization()
            .WithName("GenerateLabels")
            .WithSummary("Generate a PDF of QR and Code-128 labels")
            .WithDescription("Generates 50x25 mm thermal or A4 65-up label PDFs for items, serialised assets, and storage locations.")
            .Produces<byte[]>(StatusCodes.Status200OK, "application/pdf")
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> GenerateLabelsAsync(
        LabelsRequest request,
        ICurrentUser currentUser,
        LabGuard labGuard,
        AppDbContext db,
        LabelPdfRenderer renderer,
        CancellationToken cancellationToken)
    {
        if (currentUser.IsStudent || !await db.StaffUsers.AsNoTracking()
                .AnyAsync(user => user.Id == currentUser.UserId && user.IsActive, cancellationToken))
        {
            return TypedResults.Forbid();
        }

        if (!TryParseFormat(request.Format, out var format, out var fileSlug))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Format must be '50x25' or 'a4'.");
        }

        var itemIds = request.ItemIds ?? [];
        var assetIds = request.AssetIds ?? [];
        var locationIds = request.LocationIds ?? [];
        var totalRequested = itemIds.Count + assetIds.Count + locationIds.Count;
        if (totalRequested == 0)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "At least one item, asset, or location id is required.");
        }

        if (totalRequested > MaxLabelsPerRequest)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: $"At most {MaxLabelsPerRequest} labels can be generated per request.");
        }

        var distinctItemIds = itemIds.Distinct().ToArray();
        var distinctAssetIds = assetIds.Distinct().ToArray();
        var distinctLocationIds = locationIds.Distinct().ToArray();

        var itemsById = distinctItemIds.Length == 0
            ? new Dictionary<Guid, ItemLabelRow>()
            : await (
                from item in db.Items.AsNoTracking()
                join lab in db.Labs.AsNoTracking() on item.LabId equals lab.Id
                join location in db.StorageLocations.AsNoTracking() on item.LocationId equals location.Id into locations
                from location in locations.DefaultIfEmpty()
                where distinctItemIds.Contains(item.Id) && item.IsActive
                select new ItemLabelRow(
                    item.Id,
                    item.LabId,
                    lab.ShortCode,
                    item.Sku,
                    item.Name,
                    item.UnitCode,
                    location != null ? location.Code : null))
                .ToDictionaryAsync(row => row.Id, cancellationToken);
        if (itemsById.Count != distinctItemIds.Length)
        {
            return TypedResults.NotFound();
        }

        var assetsById = distinctAssetIds.Length == 0
            ? new Dictionary<Guid, AssetLabelRow>()
            : await (
                from asset in db.AssetUnits.AsNoTracking()
                join item in db.Items.AsNoTracking() on asset.ItemId equals item.Id
                join lab in db.Labs.AsNoTracking() on asset.LabId equals lab.Id
                where distinctAssetIds.Contains(asset.Id) && item.IsActive && asset.LabId == item.LabId
                select new AssetLabelRow(
                    asset.Id,
                    asset.LabId,
                    lab.ShortCode,
                    asset.AssetTag,
                    asset.SerialNo,
                    item.Sku,
                    item.Name))
                .ToDictionaryAsync(row => row.Id, cancellationToken);
        if (assetsById.Count != distinctAssetIds.Length)
        {
            return TypedResults.NotFound();
        }

        var locationsById = distinctLocationIds.Length == 0
            ? new Dictionary<Guid, LocationLabelRow>()
            : await (
                from location in db.StorageLocations.AsNoTracking()
                join lab in db.Labs.AsNoTracking() on location.LabId equals lab.Id
                where distinctLocationIds.Contains(location.Id) && location.IsActive
                select new LocationLabelRow(
                    location.Id,
                    location.LabId,
                    lab.ShortCode,
                    location.Level.ToString(),
                    location.Code,
                    location.Description))
                .ToDictionaryAsync(row => row.Id, cancellationToken);
        if (locationsById.Count != distinctLocationIds.Length)
        {
            return TypedResults.NotFound();
        }

        var resolvedLabIds = itemsById.Values.Select(row => row.LabId)
            .Concat(assetsById.Values.Select(row => row.LabId))
            .Concat(locationsById.Values.Select(row => row.LabId))
            .Distinct();
        foreach (var labId in resolvedLabIds)
        {
            await labGuard.RequireAsync(labId, Perm.ItemsEdit, cancellationToken);
        }

        var labels = new List<LabelSpec>(totalRequested);
        foreach (var id in itemIds)
        {
            var item = itemsById[id];
            var payload = $"LS1:I:{item.Sku}";
            var subtitle = string.IsNullOrWhiteSpace(item.LocationCode)
                ? $"{item.LabShortCode} · {item.UnitCode}"
                : $"{item.LabShortCode} · {item.LocationCode}";
            labels.Add(new LabelSpec(payload, item.Name, subtitle, payload));
        }

        foreach (var id in assetIds)
        {
            var asset = assetsById[id];
            var payload = $"LS1:A:{asset.AssetTag}";
            var subtitle = !string.IsNullOrWhiteSpace(asset.SerialNo)
                ? $"{asset.LabShortCode} · S/N {asset.SerialNo}"
                : $"{asset.LabShortCode} · {asset.ItemSku}";
            labels.Add(new LabelSpec(payload, asset.ItemName, subtitle, payload));
        }

        foreach (var id in locationIds)
        {
            var location = locationsById[id];
            var payload = $"LS1:L:{location.Code}";
            var subtitle = !string.IsNullOrWhiteSpace(location.Description)
                ? $"{location.LabShortCode} · {location.Description}"
                : location.LabShortCode;
            labels.Add(new LabelSpec(payload, $"{location.Level}: {location.Code}", subtitle, payload));
        }

        if (labels.Any(label => !IsPrintableAscii(label.Payload)))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status422UnprocessableEntity,
                title: "Barcode payloads must contain printable ASCII characters only.");
        }

        var pdfBytes = renderer.Render(labels, format);
        return TypedResults.File(pdfBytes, "application/pdf", fileDownloadName: $"labels-{fileSlug}.pdf");
    }

    private static bool TryParseFormat(string? value, out LabelFormat format, out string fileSlug)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "50x25":
            case "50x25mm":
            case "thermal":
                format = LabelFormat.Thermal50x25;
                fileSlug = "50x25";
                return true;
            case "a4":
            case "a4-65":
                format = LabelFormat.A4MultiUp65;
                fileSlug = "a4";
                return true;
            default:
                format = default;
                fileSlug = string.Empty;
                return false;
        }
    }

    private static bool IsPrintableAscii(string value) =>
        value.All(ch => ch is >= ' ' and <= '~');

    private sealed record ItemLabelRow(
        Guid Id,
        Guid LabId,
        string LabShortCode,
        string Sku,
        string Name,
        string UnitCode,
        string? LocationCode);

    private sealed record AssetLabelRow(
        Guid Id,
        Guid LabId,
        string LabShortCode,
        string AssetTag,
        string? SerialNo,
        string ItemSku,
        string ItemName);

    private sealed record LocationLabelRow(
        Guid Id,
        Guid LabId,
        string LabShortCode,
        string Level,
        string Code,
        string? Description);
}
