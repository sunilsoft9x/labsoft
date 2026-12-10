using System.Text.Json.Serialization;
using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Infrastructure.Persistence;
using LabSoft.Infrastructure.Stock;
using Microsoft.EntityFrameworkCore;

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
public sealed record PurchaseOrderLineDetailResponse(
    Guid Id,
    Guid ItemId,
    string ItemSku,
    string ItemName,
    string UnitCode,
    string Tracking,
    bool AllowsFraction,
    decimal QuantityOrdered,
    decimal QuantityReceived,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? UnitCost);
public sealed record PurchaseOrderDetailResponse(
    Guid Id,
    Guid LabId,
    string PoNumber,
    string VendorName,
    string Status,
    Guid RequestedBy,
    string? RequestedByName,
    Guid? ApprovedBy,
    string? ApprovedByName,
    DateTime? ApprovedAt,
    string? Notes,
    DateTime CreatedAt,
    IReadOnlyList<PurchaseOrderLineDetailResponse> Lines);

public static class PurchaseOrderEndpoints
{
    public static void MapPurchaseOrderEndpoints(this WebApplication app)
    {
        app.MapGet("/api/labs/{labId:guid}/purchase-orders", ListAsync)
            .RequireAuthorization()
            .WithName("ListLabPurchaseOrders")
            .WithSummary("List purchase orders for a laboratory")
            .Produces<IReadOnlyList<PurchaseOrderDetailResponse>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);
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

    private static async Task<IResult> ListAsync(
        Guid labId,
        string? status,
        ICurrentUser user,
        IPermissionService permissions,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (user.IsStudent || !await db.StaffUsers.AsNoTracking()
                .AnyAsync(staff => staff.Id == user.UserId && staff.IsActive, cancellationToken))
        {
            return TypedResults.Forbid();
        }

        if (!await db.Labs.AsNoTracking().AnyAsync(lab => lab.Id == labId, cancellationToken))
        {
            return TypedResults.NotFound();
        }

        var accessibleLabs = await permissions.LabsAsync(user.UserId, cancellationToken);
        if (!accessibleLabs.Contains(labId))
        {
            return TypedResults.Forbid();
        }

        var query = db.PurchaseOrders.AsNoTracking().Where(po => po.LabId == labId);
        var trimmedStatus = string.IsNullOrWhiteSpace(status) ? "all" : status.Trim();
        if (!string.Equals(trimmedStatus, "all", StringComparison.OrdinalIgnoreCase))
        {
            if (Enum.TryParse<PurchaseOrderStatus>(trimmedStatus, ignoreCase: true, out var parsedStatus) &&
                Enum.GetNames<PurchaseOrderStatus>().Contains(trimmedStatus, StringComparer.OrdinalIgnoreCase))
            {
                query = query.Where(po => po.Status == parsedStatus);
            }
            else
            {
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "invalid_status",
                    detail: "Invalid purchase order status filter.");
            }
        }

        var orders = await query
            .OrderByDescending(po => po.CreatedAt)
            .Take(200)
            .ToListAsync(cancellationToken);

        var showCost =
            await permissions.HasAsync(user.UserId, labId, Perm.CostView, cancellationToken) ||
            await permissions.HasAsync(user.UserId, labId, Perm.PoRequest, cancellationToken) ||
            await permissions.HasAsync(user.UserId, labId, Perm.PoReceive, cancellationToken) ||
            await permissions.HasAsync(user.UserId, labId, Perm.PoApprove, cancellationToken);

        var orderIds = orders.Select(po => po.Id).ToArray();
        var staffIds = orders
            .SelectMany(po => new Guid?[] { po.RequestedBy, po.ApprovedBy })
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToArray();
        var staffNames = staffIds.Length == 0
            ? new Dictionary<Guid, string>()
            : await db.StaffUsers.AsNoTracking()
                .Where(staff => staffIds.Contains(staff.Id))
                .ToDictionaryAsync(staff => staff.Id, staff => staff.FullName, cancellationToken);

        var linesByOrder = orderIds.Length == 0
            ? new Dictionary<Guid, List<PurchaseOrderLineDetailResponse>>()
            : (await (
                from line in db.PurchaseOrderLines.AsNoTracking()
                join item in db.Items.AsNoTracking() on line.ItemId equals item.Id
                join unit in db.Units.AsNoTracking() on item.UnitCode equals unit.Code
                where orderIds.Contains(line.PoId)
                orderby item.Name
                select new
                {
                    line.PoId,
                    Dto = new PurchaseOrderLineDetailResponse(
                        line.Id,
                        line.ItemId,
                        item.Sku,
                        item.Name,
                        item.UnitCode,
                        item.Tracking.ToString(),
                        unit.AllowsFraction,
                        line.QuantityOrdered,
                        line.QuantityReceived,
                        showCost ? line.UnitCost : null)
                })
                .ToListAsync(cancellationToken))
                .GroupBy(row => row.PoId)
                .ToDictionary(group => group.Key, group => group.Select(entry => entry.Dto).ToList());

        var result = orders.Select(po => new PurchaseOrderDetailResponse(
            po.Id,
            po.LabId,
            po.PoNumber,
            po.VendorName,
            po.Status.ToString(),
            po.RequestedBy,
            staffNames.GetValueOrDefault(po.RequestedBy),
            po.ApprovedBy,
            po.ApprovedBy is Guid approvedBy ? staffNames.GetValueOrDefault(approvedBy) : null,
            po.ApprovedAt is DateTime approvedAt ? DateTime.SpecifyKind(approvedAt, DateTimeKind.Utc) : null,
            po.Notes,
            DateTime.SpecifyKind(po.CreatedAt, DateTimeKind.Utc),
            linesByOrder.TryGetValue(po.Id, out var lines) ? lines : [])).ToList();

        return TypedResults.Ok<IReadOnlyList<PurchaseOrderDetailResponse>>(result);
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
