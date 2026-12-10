using LabSoft.Application.Authorization;
using LabSoft.Infrastructure.Stock;

namespace LabSoft.WebApi.Organization;

/// <summary>Stock transferred between laboratories.</summary>
public sealed record TransferRequest(Guid FromItemId, Guid ToLabId, decimal? Qty, Guid? AssetUnitId, string? Reason);
/// <summary>Shelf stock to write off.</summary>
public sealed record ShelfWriteOffRequest(decimal? Qty, IReadOnlyList<Guid>? AssetUnitIds, string? Reason);
/// <summary>Stock disposal choices for lab archive.</summary>
public sealed record LabArchiveRequest(string? Disposal, Guid? TargetLabId, string? Reason);
/// <summary>A completed transfer.</summary>
public sealed record TransferResponse(Guid Id);

public static class LabLifecycleEndpoints
{
    public static void MapLabLifecycleEndpoints(this WebApplication app)
    {
        app.MapPost("/api/transfers", TransferAsync).RequireAuthorization()
            .WithName("TransferStock").WithSummary("Transfer shelf stock between labs");
        app.MapPost("/api/labs/{labId:guid}/items/{itemId:guid}/shelf-writeoffs", WriteOffAsync).RequireAuthorization()
            .WithName("WriteOffShelfStock").WithSummary("Write off shelf stock");
        app.MapPost("/api/labs/{labId:guid}/archive", ArchiveAsync).RequireAuthorization()
            .WithName("ArchiveLab").WithSummary("Archive a lab after disposing of stock");
        app.MapPost("/api/labs/{labId:guid}/merge-into/{targetLabId:guid}", MergeAsync).RequireAuthorization()
            .WithName("MergeLab").WithSummary("Merge a lab into another lab");
    }

    private static async Task<IResult> TransferAsync(TransferRequest request, ICurrentUser user,
        LabLifecycleService service, HttpContext http, CancellationToken ct)
    {
        if (user.IsStudent) return TypedResults.Forbid();
        try
        {
            var id = await service.TransferAsync(new LabTransferCommand(request.FromItemId, request.ToLabId,
                request.Qty, request.AssetUnitId, request.Reason), http.Connection.RemoteIpAddress, ct);
            return TypedResults.Created($"/api/transfers/{id}", new TransferResponse(id));
        }
        catch (LabLifecycleException exception) { return Problem(exception); }
    }

    private static async Task<IResult> WriteOffAsync(Guid labId, Guid itemId, ShelfWriteOffRequest request,
        ICurrentUser user, LabLifecycleService service, HttpContext http, CancellationToken ct)
    {
        if (user.IsStudent) return TypedResults.Forbid();
        try
        {
            await service.WriteOffAsync(labId, itemId,
                new ShelfWriteOffCommand(request.Qty, request.AssetUnitIds, request.Reason), http.Connection.RemoteIpAddress, ct);
            return TypedResults.Ok();
        }
        catch (LabLifecycleException exception) { return Problem(exception); }
    }

    private static async Task<IResult> ArchiveAsync(Guid labId, LabArchiveRequest? request,
        ICurrentUser user, LabLifecycleService service, HttpContext http, CancellationToken ct)
    {
        if (user.IsStudent) return TypedResults.Forbid();
        try
        {
            var lab = await service.ArchiveAsync(labId,
                request is null ? null : new LabArchiveCommand(request.Disposal, request.TargetLabId, request.Reason),
                http.Connection.RemoteIpAddress, ct);
            return TypedResults.Ok(new LabResponse(lab.Id, lab.DepartmentId, lab.Code, lab.ShortCode,
                lab.Name, lab.Description, lab.Location, lab.Status.ToString()));
        }
        catch (LabLifecycleException exception) { return Problem(exception); }
    }

    private static async Task<IResult> MergeAsync(Guid labId, Guid targetLabId, ICurrentUser user,
        LabLifecycleService service, HttpContext http, CancellationToken ct)
    {
        if (user.IsStudent) return TypedResults.Forbid();
        try { return TypedResults.Ok(await service.MergeAsync(labId, targetLabId, http.Connection.RemoteIpAddress, ct)); }
        catch (LabLifecycleException exception) { return Problem(exception); }
    }

    private static IResult Problem(LabLifecycleException exception) => TypedResults.Problem(
        statusCode: exception.Code.EndsWith("_not_found", StringComparison.Ordinal) ? 404 : 409,
        title: exception.Code, detail: exception.Message);
}
