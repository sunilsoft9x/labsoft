using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Infrastructure.Stock;

namespace LabSoft.WebApi.Inventory;

/// <summary>One bulk count or a set of scanned serialised assets in a stocktake.</summary>
public sealed record StocktakeLineRequest(Guid ItemId, decimal? CountedQty, IReadOnlyList<Guid>? AssetUnitIds);

/// <summary>Counts submitted for review as a stocktake draft.</summary>
public sealed record CreateStocktakeRequest(
    Guid? LocationId, string? Notes, IReadOnlyList<StocktakeLineRequest>? Lines);

/// <summary>The required reason for applying a reviewed stocktake.</summary>
public sealed record ApplyStocktakeRequest(string? Reason);

/// <summary>A stocktake's identity, lifecycle and audit fields.</summary>
public sealed record StocktakeResponse(
    Guid Id, Guid LabId, Guid? LocationId, string Status, Guid CountedBy, DateTimeOffset CountedAt,
    Guid? AppliedBy, DateTimeOffset? AppliedAt, string? Reason, string? Notes);

/// <summary>A counted item with its count-time baseline and current stock.</summary>
public sealed record StocktakeLineResponse(
    Guid ItemId, string Sku, string Name, decimal CountedQty, decimal ExpectedAvailable,
    decimal Delta, decimal CurrentAvailable, bool MovedSinceCount, IReadOnlyList<Guid> AssetUnitIds);

/// <summary>A stocktake together with its item counts.</summary>
public sealed record StocktakeDetailResponse(StocktakeResponse Stocktake, IReadOnlyList<StocktakeLineResponse> Lines);

/// <summary>A stock change made while applying a stocktake.</summary>
public sealed record StocktakeAdjustmentResponse(
    Guid ItemId, string Sku, decimal Expected, decimal Counted, decimal Applied, IReadOnlyList<Guid> AssetUnitIds);

/// <summary>A scanned asset that could not be adjusted because it was issued or under repair.</summary>
public sealed record StocktakeWarningResponse(
    Guid ItemId, string Sku, Guid AssetUnitId, string AssetTag, string Status);

/// <summary>The result of applying a stocktake.</summary>
public sealed record StocktakeApplyResponse(
    StocktakeResponse Stocktake, IReadOnlyList<StocktakeAdjustmentResponse> Adjustments,
    IReadOnlyList<StocktakeWarningResponse> Warnings);

public static class StocktakeEndpoints
{
    public static void MapStocktakeEndpoints(this WebApplication app)
    {
        app.MapPost("/api/labs/{labId:guid}/stocktakes", CreateAsync)
            .RequireAuthorization()
            .WithName("CreateStocktake")
            .WithSummary("Save a shelf count for Incharge review")
            .WithDescription("Stores count-time quantity and asset snapshots without changing stock.")
            .Produces<StocktakeDetailResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        app.MapGet("/api/labs/{labId:guid}/stocktakes", ListAsync)
            .RequireAuthorization()
            .WithName("ListLabStocktakes")
            .WithSummary("List stocktake drafts and results for a laboratory")
            .WithDescription("Optionally filters stocktakes by lifecycle status.")
            .Produces<IReadOnlyList<StocktakeResponse>>()
            .Produces(StatusCodes.Status403Forbidden);
        app.MapGet("/api/stocktakes/{id:guid}", GetAsync)
            .RequireAuthorization()
            .WithName("GetStocktake")
            .WithSummary("Review count-time and current stocktake quantities")
            .WithDescription("Shows count deltas and whether ledger activity occurred since the count.")
            .Produces<StocktakeDetailResponse>()
            .Produces(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        app.MapPost("/api/stocktakes/{id:guid}/apply", ApplyAsync)
            .RequireAuthorization()
            .WithName("ApplyStocktake")
            .WithSummary("Apply reviewed stocktake adjustments")
            .WithDescription("Applies count-time discrepancies atomically through the stock ledger.")
            .Produces<StocktakeApplyResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        app.MapPost("/api/stocktakes/{id:guid}/cancel", CancelAsync)
            .RequireAuthorization()
            .WithName("CancelStocktake")
            .WithSummary("Cancel a stocktake draft")
            .WithDescription("Cancels a draft without changing stock quantities.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> CreateAsync(
        Guid labId, CreateStocktakeRequest request, ICurrentUser user, IStocktakeService service,
        HttpContext context, CancellationToken cancellationToken)
    {
        if (user.IsStudent) return TypedResults.Forbid();
        try
        {
            var result = await service.CreateAsync(labId,
                new CreateStocktakeCommand(request.LocationId, request.Notes,
                    request.Lines?.Select(line => line is null
                        ? null!
                        : new StocktakeLineInput(line.ItemId, line.CountedQty, line.AssetUnitIds)).ToArray()),
                context.Connection.RemoteIpAddress, cancellationToken);
            return TypedResults.Created($"/api/stocktakes/{result.Stocktake.Id}", ToResponse(result));
        }
        catch (StocktakeException exception) { return Problem(exception); }
    }

    private static async Task<IResult> ListAsync(
        Guid labId, string? status, ICurrentUser user, IStocktakeService service, CancellationToken cancellationToken)
    {
        if (user.IsStudent) return TypedResults.Forbid();
        if (status is not null &&
            (!Enum.TryParse<StocktakeStatus>(status, true, out _) ||
             !Enum.GetNames<StocktakeStatus>().Contains(status, StringComparer.OrdinalIgnoreCase)))
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "invalid_stocktake_status");
        StocktakeStatus? parsedStatus = status is null ? null : Enum.Parse<StocktakeStatus>(status, true);
        try
        {
            var results = await service.ListAsync(labId, parsedStatus, cancellationToken);
            return TypedResults.Ok<IReadOnlyList<StocktakeResponse>>(results.Select(ToResponse).ToArray());
        }
        catch (ForbiddenException) { return TypedResults.Forbid(); }
    }

    private static async Task<IResult> GetAsync(
        Guid id, ICurrentUser user, IStocktakeService service, CancellationToken cancellationToken)
    {
        if (user.IsStudent) return TypedResults.Forbid();
        try
        {
            return TypedResults.Ok(ToResponse(await service.GetAsync(id, cancellationToken)));
        }
        catch (StocktakeException exception) { return Problem(exception); }
    }

    private static async Task<IResult> ApplyAsync(
        Guid id, ApplyStocktakeRequest request, ICurrentUser user, IStocktakeService service,
        HttpContext context, CancellationToken cancellationToken)
    {
        if (user.IsStudent) return TypedResults.Forbid();
        try
        {
            var result = await service.ApplyAsync(id, request.Reason, context.Connection.RemoteIpAddress, cancellationToken);
            return TypedResults.Ok(new StocktakeApplyResponse(
                ToResponse(result.Stocktake), result.Adjustments.Select(ToResponse).ToArray(),
                result.Warnings.Select(ToResponse).ToArray()));
        }
        catch (StocktakeException exception) { return Problem(exception); }
    }

    private static async Task<IResult> CancelAsync(
        Guid id, ICurrentUser user, IStocktakeService service, HttpContext context,
        CancellationToken cancellationToken)
    {
        if (user.IsStudent) return TypedResults.Forbid();
        try
        {
            await service.CancelAsync(id, context.Connection.RemoteIpAddress, cancellationToken);
            return TypedResults.NoContent();
        }
        catch (StocktakeException exception) { return Problem(exception); }
    }

    private static StocktakeDetailResponse ToResponse(StocktakeDetail detail) =>
        new(ToResponse(detail.Stocktake), detail.Lines.Select(line => new StocktakeLineResponse(
            line.ItemId, line.Sku, line.Name, line.CountedQty, line.ExpectedAvailable, line.Delta,
            line.CurrentAvailable, line.MovedSinceCount, line.AssetUnitIds)).ToArray());

    private static StocktakeResponse ToResponse(StocktakeSummary stocktake) =>
        new(stocktake.Id, stocktake.LabId, stocktake.LocationId, stocktake.Status, stocktake.CountedBy,
            new DateTimeOffset(DateTime.SpecifyKind(stocktake.CountedAt, DateTimeKind.Utc)),
            stocktake.AppliedBy, stocktake.AppliedAt is DateTime appliedAt
                ? new DateTimeOffset(DateTime.SpecifyKind(appliedAt, DateTimeKind.Utc)) : null,
            stocktake.Reason, stocktake.Notes);

    private static StocktakeAdjustmentResponse ToResponse(StocktakeAdjustmentResult adjustment) =>
        new(adjustment.ItemId, adjustment.Sku, adjustment.Expected, adjustment.Counted,
            adjustment.Applied, adjustment.AssetUnitIds);

    private static StocktakeWarningResponse ToResponse(StocktakeWarning warning) =>
        new(warning.ItemId, warning.Sku, warning.AssetUnitId, warning.AssetTag, warning.Status);

    private static IResult Problem(StocktakeException exception)
    {
        var status = exception.Code switch
        {
            "stocktake_not_found" or "lab_not_found" => StatusCodes.Status404NotFound,
            "reason_required" => StatusCodes.Status400BadRequest,
            "invalid_stocktake" or "invalid_count" or "invalid_asset_units" or "asset_units_required" or
                "location_not_found" or "item_not_found" => StatusCodes.Status422UnprocessableEntity,
            _ => StatusCodes.Status409Conflict
        };
        return TypedResults.Problem(statusCode: status, title: exception.Code, detail: exception.Message);
    }
}
