using System.Text.Json.Serialization;
using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Infrastructure.Persistence;
using LabSoft.Infrastructure.Stock;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.WebApi.Inventory;

/// <summary>An incident listed for laboratory review.</summary>
public sealed record LabIncidentResponse(
    Guid Id,
    Guid LabId,
    Guid IssueLineId,
    Guid IssueId,
    long IssueReferenceNumber,
    Guid ItemId,
    string ItemSku,
    string ItemName,
    string UnitCode,
    Guid? AssetUnitId,
    string? AssetTag,
    string StudentRollNo,
    string StudentFullName,
    string Type,
    decimal Quantity,
    string Notes,
    string Status,
    Guid ReportedBy,
    string? ReportedByName,
    DateTime ReportedAt,
    Guid? DecidedBy,
    string? DecidedByName,
    DateTime? DecidedAt,
    string? DecisionNotes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? EstimatedValue);

/// <summary>Payload for reporting an incident against an issued line.</summary>
public sealed record IncidentReportRequest
{
    public required string Type { get; init; }
    public required decimal Quantity { get; init; }
    public required string Notes { get; init; }
}

/// <summary>Payload for deciding a reported incident.</summary>
public sealed record IncidentDecisionRequest
{
    public required string Decision { get; init; }
    public string? Notes { get; init; }
}

/// <summary>An incident created from an issued line.</summary>
public sealed record IncidentReportResponse(
    Guid Id, Guid IssueLineId, string Type, decimal Quantity, string Status);

/// <summary>The result of deciding a reported incident.</summary>
public sealed record IncidentDecisionResponse(Guid Id, string Status);

public static class IncidentEndpoints
{
    public static void MapIncidentEndpoints(this WebApplication app)
    {
        app.MapGet("/api/labs/{labId:guid}/incidents", ListAsync)
            .RequireAuthorization()
            .WithName("ListLabIncidents")
            .WithSummary("List incidents reported in a laboratory")
            .Produces<IReadOnlyList<LabIncidentResponse>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);
        app.MapPost("/api/issue-lines/{id:guid}/incidents", ReportAsync)
            .RequireAuthorization()
            .WithName("ReportIssueLineIncident")
            .WithSummary("Report damage or loss for an issued line")
            .WithDescription("Records a reported incident without changing stock quantities.")
            .Produces<IncidentReportResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        app.MapPost("/api/incidents/{id:guid}/decision", DecideAsync)
            .RequireAuthorization()
            .WithName("DecideIncident")
            .WithSummary("Write off, recover, or reject a reported incident")
            .WithDescription("Applies the incident decision and its stock ledger changes atomically.")
            .Produces<IncidentDecisionResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> ListAsync(
        Guid labId,
        string? status,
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

        var trimmedStatus = string.IsNullOrWhiteSpace(status) ? "Reported" : status.Trim();
        var query =
            from incident in db.Incidents.AsNoTracking()
            join line in db.IssueLines.AsNoTracking() on incident.IssueLineId equals line.Id
            join issue in db.Issues.AsNoTracking() on line.IssueId equals issue.Id
            join student in db.Students.AsNoTracking() on issue.StudentId equals student.Id
            join item in db.Items.AsNoTracking() on line.ItemId equals item.Id
            join asset in db.AssetUnits.AsNoTracking() on line.AssetUnitId equals asset.Id into assetGroup
            from asset in assetGroup.DefaultIfEmpty()
            where incident.LabId == labId
            select new { Incident = incident, Line = line, Issue = issue, Student = student, Item = item, Asset = asset };

        if (!string.Equals(trimmedStatus, "all", StringComparison.OrdinalIgnoreCase))
        {
            if (Enum.TryParse<IncidentStatus>(trimmedStatus, ignoreCase: true, out var parsedStatus) &&
                Enum.GetNames<IncidentStatus>().Contains(trimmedStatus, StringComparer.OrdinalIgnoreCase))
            {
                query = query.Where(row => row.Incident.Status == parsedStatus);
            }
            else
            {
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "invalid_status",
                    detail: "Invalid incident status filter.");
            }
        }

        var rows = await query
            .OrderByDescending(row => row.Incident.ReportedAt)
            .Take(200)
            .ToListAsync(cancellationToken);

        var canViewCost = await permissions.HasAsync(currentUser.UserId, labId, Perm.CostView, cancellationToken);
        var staffIds = rows
            .SelectMany(row => new Guid?[] { row.Incident.ReportedBy, row.Incident.DecidedBy })
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToArray();
        var staffNames = staffIds.Length == 0
            ? new Dictionary<Guid, string>()
            : await db.StaffUsers.AsNoTracking()
                .Where(staff => staffIds.Contains(staff.Id))
                .ToDictionaryAsync(staff => staff.Id, staff => staff.FullName, cancellationToken);

        var result = rows.Select(row => new LabIncidentResponse(
            row.Incident.Id,
            row.Incident.LabId,
            row.Incident.IssueLineId,
            row.Issue.Id,
            row.Issue.ReferenceNumber,
            row.Item.Id,
            row.Item.Sku,
            row.Item.Name,
            row.Item.UnitCode,
            row.Line.AssetUnitId,
            row.Asset?.AssetTag,
            row.Student.RollNo,
            row.Student.FullName,
            row.Incident.Type.ToString(),
            row.Incident.Quantity,
            row.Incident.Notes,
            row.Incident.Status.ToString(),
            row.Incident.ReportedBy,
            staffNames.GetValueOrDefault(row.Incident.ReportedBy),
            DateTime.SpecifyKind(row.Incident.ReportedAt, DateTimeKind.Utc),
            row.Incident.DecidedBy,
            row.Incident.DecidedBy is Guid decidedId ? staffNames.GetValueOrDefault(decidedId) : null,
            row.Incident.DecidedAt is DateTime decidedAt ? DateTime.SpecifyKind(decidedAt, DateTimeKind.Utc) : null,
            row.Incident.DecisionNotes,
            canViewCost ? decimal.Round(row.Incident.Quantity * row.Item.AverageUnitCost, 2, MidpointRounding.AwayFromZero) : null))
            .ToList();

        return TypedResults.Ok<IReadOnlyList<LabIncidentResponse>>(result);
    }

    private static async Task<IResult> ReportAsync(
        Guid id, IncidentReportRequest request, ICurrentUser currentUser, HttpContext context,
        StockService service, CancellationToken cancellationToken)
    {
        if (currentUser.IsStudent)
            return TypedResults.Forbid();
        if (request.Notes is null)
            return TypedResults.Problem(statusCode: 400, title: "invalid_incident", detail: "Incident notes are required.");
        if (!Enum.TryParse<IncidentType>(request.Type, true, out var type) ||
            !Enum.GetNames<IncidentType>().Contains(request.Type, StringComparer.OrdinalIgnoreCase))
            return TypedResults.Problem(statusCode: 400, title: "invalid_incident_type");

        try
        {
            var incident = await service.ReportIncidentAsync(id,
                new ReportIncidentCommand(type, request.Quantity, request.Notes),
                context.Connection.RemoteIpAddress, cancellationToken);
            return TypedResults.Created($"/api/incidents/{incident.Id}",
                new IncidentReportResponse(incident.Id, incident.IssueLineId,
                    incident.Type.ToString(), incident.Quantity, incident.Status.ToString()));
        }
        catch (IssueConflictException exception)
        {
            return TypedResults.Problem(
                statusCode: exception.Code.EndsWith("_not_found", StringComparison.Ordinal) ? 404 : 409,
                title: exception.Code, detail: exception.Message);
        }
        catch (DomainException exception)
        {
            return TypedResults.Problem(statusCode: 400, title: "invalid_incident", detail: exception.Message);
        }
    }

    private static async Task<IResult> DecideAsync(
        Guid id, IncidentDecisionRequest request, ICurrentUser currentUser, HttpContext context,
        StockService service, CancellationToken cancellationToken)
    {
        if (currentUser.IsStudent)
            return TypedResults.Forbid();
        if (!Enum.TryParse<IncidentDecision>(request.Decision, true, out var decision) ||
            !Enum.GetNames<IncidentDecision>().Contains(request.Decision, StringComparer.OrdinalIgnoreCase))
            return TypedResults.Problem(statusCode: 400, title: "invalid_incident_decision");

        try
        {
            var result = await service.DecideIncidentAsync(id,
                new DecideIncidentCommand(decision, request.Notes),
                context.Connection.RemoteIpAddress, cancellationToken);
            return TypedResults.Ok(new IncidentDecisionResponse(result.Id, result.Status.ToString()));
        }
        catch (IssueConflictException exception)
        {
            return TypedResults.Problem(
                statusCode: exception.Code.EndsWith("_not_found", StringComparison.Ordinal) ? 404 : 409,
                title: exception.Code, detail: exception.Message);
        }
        catch (DomainException exception)
        {
            return TypedResults.Problem(statusCode: 400, title: "invalid_incident_decision", detail: exception.Message);
        }
    }
}
