using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Infrastructure.Persistence;
using LabSoft.Infrastructure.Stock;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.WebApi.Inventory;

public sealed record HourlyIssueRequest(
    Guid StudentId, Guid? CourseId, string? IdentificationMethod,
    int? DurationMinutes, string? Purpose, IReadOnlyList<CreateIssueLine> Lines);
public sealed record ReturnRequest(decimal? QtyReturned);

public sealed record LabIssueLineResponse(
    Guid Id,
    Guid ItemId,
    string ItemSku,
    string ItemName,
    string UnitCode,
    bool AllowsFraction,
    string Kind,
    string Tracking,
    Guid? AssetUnitId,
    string? AssetTag,
    decimal QuantityIssued,
    decimal QuantityReturned,
    decimal QuantityConsumed,
    decimal QuantityIncident,
    string LineStatus);

public sealed record LabIssueResponse(
    Guid Id,
    long ReferenceNumber,
    Guid LabId,
    Guid StudentId,
    string StudentRollNo,
    string StudentFullName,
    string StudentProgram,
    string StudentBatch,
    string IssueType,
    string Status,
    string? Purpose,
    DateTime? IssuedAt,
    DateTime? DueAt,
    DateTime? ClosedAt,
    IReadOnlyList<LabIssueLineResponse> Lines);

public static class IssueEndpoints
{
    private const int DefaultIssueListLimit = 100;
    private const int MaxIssueListLimit = 500;

    public static void MapIssueEndpoints(this WebApplication app)
    {
        app.MapGet("/api/labs/{labId:guid}/issues", ListIssuesAsync)
            .RequireAuthorization()
            .WithName("ListLabIssues")
            .WithSummary("List issues and lines in a laboratory")
            .WithDescription("Returns lab issues ordered by due time (overdue first), capped at 500 rows.")
            .Produces<IReadOnlyList<LabIssueResponse>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);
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

    private static async Task<IResult> ListIssuesAsync(
        Guid labId,
        string? status,
        Guid? studentId,
        Guid? itemId,
        Guid? assetUnitId,
        int? limit,
        bool? includeArchived,
        ICurrentUser currentUser,
        IPermissionService permissions,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (currentUser.IsStudent || !await db.StaffUsers.AsNoTracking()
                .AnyAsync(user => user.Id == currentUser.UserId && user.IsActive, cancellationToken))
        {
            return TypedResults.Forbid();
        }

        if (!await db.Labs.AsNoTracking().AnyAsync(lab => lab.Id == labId, cancellationToken))
        {
            return TypedResults.NotFound();
        }

        var accessibleLabs = await permissions.LabsAsync(currentUser.UserId, cancellationToken);
        if (!accessibleLabs.Contains(labId))
        {
            return TypedResults.Forbid();
        }

        if (includeArchived != true && !string.Equals(status?.Trim(), "all", StringComparison.OrdinalIgnoreCase) &&
            await db.Labs.AsNoTracking().AnyAsync(lab => lab.Id == labId && lab.Status == LabStatus.Archived, cancellationToken))
        {
            return TypedResults.Ok<IReadOnlyList<LabIssueResponse>>([]);
        }

        var query =
            from issue in db.Issues.AsNoTracking()
            join student in db.Students.AsNoTracking() on issue.StudentId equals student.Id
            where issue.LabId == labId
            select new { Issue = issue, Student = student };

        var trimmedStatus = string.IsNullOrWhiteSpace(status) ? "open" : status.Trim();
        var isOpenFilter = string.Equals(trimmedStatus, "open", StringComparison.OrdinalIgnoreCase);

        if (isOpenFilter)
        {
            query = query.Where(row =>
                row.Issue.Status == IssueStatus.Issued ||
                row.Issue.Status == IssueStatus.PartiallyReturned);
        }
        else if (!string.Equals(trimmedStatus, "all", StringComparison.OrdinalIgnoreCase))
        {
            if (Enum.TryParse<IssueStatus>(trimmedStatus, ignoreCase: true, out var parsedStatus) &&
                Enum.GetNames<IssueStatus>().Contains(trimmedStatus, StringComparer.OrdinalIgnoreCase))
            {
                query = query.Where(row => row.Issue.Status == parsedStatus);
            }
            else
            {
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "invalid_status",
                    detail: "Invalid status filter.");
            }
        }

        if (studentId is Guid filterStudentId)
        {
            query = query.Where(row => row.Issue.StudentId == filterStudentId);
        }

        if (itemId is Guid filterItemId)
        {
            query = query.Where(row => db.IssueLines.Any(line =>
                line.IssueId == row.Issue.Id &&
                line.ItemId == filterItemId &&
                (!isOpenFilter || line.LineStatus == IssueLineStatus.Open)));
        }

        if (assetUnitId is Guid filterAssetUnitId)
        {
            query = query.Where(row => db.IssueLines.Any(line =>
                line.IssueId == row.Issue.Id &&
                line.AssetUnitId == filterAssetUnitId &&
                (!isOpenFilter || line.LineStatus == IssueLineStatus.Open)));
        }

        var take = Math.Clamp(limit ?? DefaultIssueListLimit, 1, MaxIssueListLimit);
        var issueRows = await query
            .OrderBy(row => row.Issue.DueAt == null)
            .ThenBy(row => row.Issue.DueAt)
            .ThenByDescending(row => row.Issue.IssuedAt)
            .ThenByDescending(row => row.Issue.ReferenceNumber)
            .Take(take)
            .ToListAsync(cancellationToken);

        var issueIds = issueRows.Select(row => row.Issue.Id).ToArray();
        var linesByIssue = issueIds.Length == 0
            ? new Dictionary<Guid, List<LabIssueLineResponse>>()
            : (await (
                from line in db.IssueLines.AsNoTracking()
                join item in db.Items.AsNoTracking() on line.ItemId equals item.Id
                join unit in db.Units.AsNoTracking() on item.UnitCode equals unit.Code
                join asset in db.AssetUnits.AsNoTracking() on line.AssetUnitId equals asset.Id into assetGroup
                from asset in assetGroup.DefaultIfEmpty()
                where issueIds.Contains(line.IssueId)
                orderby item.Name, asset != null ? asset.AssetTag : string.Empty
                select new
                {
                    line.IssueId,
                    Dto = new LabIssueLineResponse(
                        line.Id,
                        line.ItemId,
                        item.Sku,
                        item.Name,
                        item.UnitCode,
                        unit.AllowsFraction,
                        item.Kind.ToString(),
                        item.Tracking.ToString(),
                        line.AssetUnitId,
                        asset != null ? asset.AssetTag : null,
                        line.QuantityIssued,
                        line.QuantityReturned,
                        line.QuantityConsumed,
                        line.QuantityIncident,
                        line.LineStatus.ToString())
                })
                .ToListAsync(cancellationToken))
                .GroupBy(row => row.IssueId)
                .ToDictionary(group => group.Key, group => group.Select(entry => entry.Dto).ToList());

        var result = issueRows.Select(row => new LabIssueResponse(
            row.Issue.Id,
            row.Issue.ReferenceNumber,
            row.Issue.LabId,
            row.Issue.StudentId,
            row.Student.RollNo,
            row.Student.FullName,
            row.Student.Program,
            row.Student.Batch,
            row.Issue.IssueType.ToString(),
            row.Issue.Status.ToString(),
            row.Issue.Purpose,
            row.Issue.IssuedAt,
            row.Issue.DueAt,
            row.Issue.ClosedAt,
            linesByIssue.TryGetValue(row.Issue.Id, out var lines)
                ? lines
                : [])).ToList();

        return TypedResults.Ok<IReadOnlyList<LabIssueResponse>>(result);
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
