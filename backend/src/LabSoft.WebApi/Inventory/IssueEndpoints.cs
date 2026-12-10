using LabSoft.Domain;
using LabSoft.Infrastructure.Stock;

namespace LabSoft.WebApi.Inventory;

public sealed record HourlyIssueRequest(
    Guid StudentId, Guid? CourseId, string? IdentificationMethod,
    int? DurationMinutes, string? Purpose, IReadOnlyList<CreateIssueLine> Lines);
public sealed record ReturnRequest(decimal? QtyReturned);

public static class IssueEndpoints
{
    public static void MapIssueEndpoints(this WebApplication app)
    {
        app.MapPost("/api/labs/{labId:guid}/issues", IssueAsync)
            .RequireAuthorization()
            .WithName("IssueHourlyBasket")
            .Produces<IssueResult>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);
        app.MapPost("/api/issue-lines/{id:guid}/return", ReturnAsync)
            .RequireAuthorization()
            .WithName("ReturnIssueLine")
            .Produces<LineResult>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> ReturnAsync(
        Guid id, ReturnRequest request, HttpContext context,
        StockService service, CancellationToken cancellationToken)
    {
        if (request.QtyReturned is not decimal quantity)
            return TypedResults.Problem(statusCode: 400, title: "invalid_return", detail: "Quantity returned is required.");
        try
        {
            return TypedResults.Ok(await service.ReturnAsync(id, new ReturnCommand(quantity),
                context.Connection.RemoteIpAddress, cancellationToken));
        }
        catch (IssueConflictException exception)
        {
            return TypedResults.Problem(statusCode: exception.Code == "line_not_found" ? 404 : 409,
                title: exception.Code, detail: exception.Message);
        }
        catch (DomainException exception)
        {
            return TypedResults.Problem(statusCode: 400, title: "invalid_return", detail: exception.Message);
        }
    }

    private static async Task<IResult> IssueAsync(
        Guid labId, HourlyIssueRequest request, HttpContext context,
        StockService service, CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<IdentificationMethod>(request.IdentificationMethod, true, out var method) ||
            !Enum.IsDefined(method) ||
            !Enum.GetNames<IdentificationMethod>().Contains(request.IdentificationMethod, StringComparer.OrdinalIgnoreCase))
            return TypedResults.Problem(statusCode: 400, title: "invalid_identification_method");

        try
        {
            var result = await service.IssueAsync(labId,
                new CreateIssueCommand(request.StudentId, request.CourseId, method,
                    request.DurationMinutes, request.Purpose, request.Lines),
                context.Request.Headers["Idempotency-Key"].ToString(),
                context.Connection.RemoteIpAddress, cancellationToken);
            return TypedResults.Created($"/api/issues/{result.Id}", result);
        }
        catch (IssueLimitExceededException exception)
        {
            return TypedResults.Problem(statusCode: 409, title: "limit_exceeded", detail: exception.Message,
                extensions: new Dictionary<string, object?>
                {
                    ["itemId"] = exception.ItemId, ["itemName"] = exception.ItemName,
                    ["limit"] = exception.Limit, ["outstanding"] = exception.Outstanding
                });
        }
        catch (IssueConflictException exception)
        {
            return TypedResults.Problem(statusCode: 409, title: exception.Code, detail: exception.Message);
        }
        catch (DomainException exception)
        {
            return TypedResults.Problem(statusCode: 400, title: "invalid_issue", detail: exception.Message);
        }
    }
}
