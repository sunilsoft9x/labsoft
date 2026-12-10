using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Stock;

namespace LabSoft.WebApi.Inventory;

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
