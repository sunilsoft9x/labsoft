using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Infrastructure.Stock;

namespace LabSoft.WebApi.Inventory;

public sealed record PurchaseOrderLineInput(Guid ItemId, decimal QuantityOrdered, decimal UnitCost);
public sealed record CreatePurchaseOrderRequest(
    string PoNumber, string VendorName, string? Notes, IReadOnlyList<PurchaseOrderLineInput>? Lines);
public sealed record UpdatePurchaseOrderRequest(
    string VendorName, string? Notes, IReadOnlyList<PurchaseOrderLineInput>? Lines);
public sealed record GoodsReceiptLineInput(
    Guid LineId, decimal QuantityReceived, decimal UnitCost, IReadOnlyList<string>? AssetTags);
public sealed record GoodsReceiptRequest(IReadOnlyList<GoodsReceiptLineInput>? Lines);
public sealed record PurchaseOrderResponse(Guid Id, string Status);

public static class PurchaseOrderEndpoints
{
    public static void MapPurchaseOrderEndpoints(this WebApplication app)
    {
        app.MapPost("/api/labs/{labId:guid}/purchase-orders", CreateAsync)
            .RequireAuthorization()
            .WithName("CreatePurchaseOrder")
            .WithSummary("Create a draft purchase order");
        app.MapPut("/api/purchase-orders/{id:guid}", UpdateDraftAsync)
            .RequireAuthorization()
            .WithName("UpdatePurchaseOrderDraft")
            .WithSummary("Edit a draft purchase order");
        app.MapPost("/api/purchase-orders/{id:guid}/request", RequestAsync)
            .RequireAuthorization()
            .WithName("RequestPurchaseOrder")
            .WithSummary("Submit a draft purchase order for approval");
        app.MapPost("/api/purchase-orders/{id:guid}/approve", ApproveAsync)
            .RequireAuthorization()
            .WithName("ApprovePurchaseOrder")
            .WithSummary("Approve a requested purchase order");
        app.MapPost("/api/purchase-orders/{id:guid}/receipts", ReceiveAsync)
            .RequireAuthorization()
            .WithName("ReceivePurchaseOrder")
            .WithSummary("Receive goods against an approved purchase order");
    }

    private static async Task<IResult> CreateAsync(
        Guid labId, CreatePurchaseOrderRequest request, ICurrentUser user, PurchaseOrderService service,
        CancellationToken cancellationToken)
    {
        if (user.IsStudent) return TypedResults.Forbid();
        if (request.Lines?.Any(line => line is null) == true)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "invalid_purchase_order");
        try
        {
            var result = await service.CreateAsync(labId, new CreatePurchaseOrderCommand(
                request.PoNumber, request.VendorName, request.Notes, ToDraftLines(request.Lines)), cancellationToken);
            return TypedResults.Created($"/api/purchase-orders/{result.Id}",
                new PurchaseOrderResponse(result.Id, result.Status.ToString()));
        }
        catch (PurchaseOrderConflictException exception)
        {
            return ConflictOrNotFound(exception);
        }
    }

    private static async Task<IResult> UpdateDraftAsync(
        Guid id, UpdatePurchaseOrderRequest request, ICurrentUser user, PurchaseOrderService service,
        CancellationToken cancellationToken)
    {
        if (user.IsStudent) return TypedResults.Forbid();
        if (request.Lines?.Any(line => line is null) == true)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "invalid_purchase_order");
        try
        {
            await service.UpdateDraftAsync(id, new UpdatePurchaseOrderCommand(
                request.VendorName, request.Notes, ToDraftLines(request.Lines)), cancellationToken);
            return TypedResults.NoContent();
        }
        catch (PurchaseOrderConflictException exception)
        {
            return ConflictOrNotFound(exception);
        }
    }

    private static async Task<IResult> RequestAsync(
        Guid id, ICurrentUser user, PurchaseOrderService service, CancellationToken cancellationToken)
    {
        if (user.IsStudent) return TypedResults.Forbid();
        try
        {
            await service.RequestAsync(id, cancellationToken);
            return TypedResults.NoContent();
        }
        catch (PurchaseOrderConflictException exception)
        {
            return ConflictOrNotFound(exception);
        }
    }

    private static async Task<IResult> ApproveAsync(
        Guid id, ICurrentUser user, PurchaseOrderService service, CancellationToken cancellationToken)
    {
        if (user.IsStudent) return TypedResults.Forbid();
        try
        {
            await service.ApproveAsync(id, cancellationToken);
            return TypedResults.NoContent();
        }
        catch (PurchaseOrderConflictException exception)
        {
            return ConflictOrNotFound(exception);
        }
    }

    private static async Task<IResult> ReceiveAsync(
        Guid id, GoodsReceiptRequest request, ICurrentUser user, PurchaseOrderService service, HttpContext context,
        CancellationToken cancellationToken)
    {
        if (user.IsStudent) return TypedResults.Forbid();
        if (request.Lines?.Any(line => line is null) == true)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "invalid_receipt");
        try
        {
            var result = await service.ReceiveAsync(id, new GoodsReceiptCommand(
                request.Lines?.Select(line => new GoodsReceiptLine(
                    line.LineId, line.QuantityReceived, line.UnitCost, line.AssetTags)).ToArray()),
                context.Connection.RemoteIpAddress, cancellationToken);
            return TypedResults.Ok(new PurchaseOrderResponse(result.Id, result.Status.ToString()));
        }
        catch (PurchaseOrderConflictException exception)
        {
            return ConflictOrNotFound(exception);
        }
        catch (DomainException exception)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
                title: "invalid_receipt", detail: exception.Message);
        }
    }

    private static IReadOnlyList<PurchaseOrderLineDraft>? ToDraftLines(IReadOnlyList<PurchaseOrderLineInput>? lines) =>
        lines?.Select(line => new PurchaseOrderLineDraft(line.ItemId, line.QuantityOrdered, line.UnitCost)).ToArray();

    private static IResult ConflictOrNotFound(PurchaseOrderConflictException exception) =>
        TypedResults.Problem(
            statusCode: exception.Code.EndsWith("_not_found", StringComparison.Ordinal)
                ? StatusCodes.Status404NotFound
                : StatusCodes.Status409Conflict,
            title: exception.Code,
            detail: exception.Message);
}
