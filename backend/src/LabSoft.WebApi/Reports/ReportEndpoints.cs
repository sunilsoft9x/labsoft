using System.Text.Json;
using LabSoft.Application.Authorization;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using LabSoft.Infrastructure.Reports;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.WebApi.Reports;

/// <summary>Filters accepted by report previews.</summary>
public sealed record ReportQuery
{
    public Guid? DepartmentId { get; init; }
    public Guid? LabId { get; init; }
    public Guid? CourseId { get; init; }
    public Guid? ItemId { get; init; }
    public string? Category { get; init; }
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }
    public string? Session { get; init; }
    public string? AcademicYear { get; init; }

    public ReportFilters ToFilters() =>
        new(DepartmentId, LabId, CourseId, ItemId, Category, From, To, Session, AcademicYear);
}

/// <summary>Request to generate an export in the background.</summary>
public sealed record ReportExportRequest(ReportFilters? Filters, string? Format);

/// <summary>Status of a requested report export.</summary>
public sealed record ReportExportResponse(Guid Id, string Status);

/// <summary>Summary of an export job owned by the current user.</summary>
public sealed record ReportExportSummaryResponse(
    Guid Id,
    string ReportType,
    string Format,
    string Status,
    DateTime CreatedAt,
    DateTime? CompletedAt);

public static class ReportEndpoints
{
    public static void MapReportEndpoints(this WebApplication app)
    {
        app.MapGet("/api/reports/{type}", Preview)
            .RequireAuthorization().WithName("PreviewReport").WithSummary("Preview a report");
        app.MapPost("/api/reports/{type}/exports", Export)
            .RequireAuthorization().WithName("CreateReportExport").WithSummary("Queue a report export");
        app.MapGet("/api/exports", ListExports)
            .RequireAuthorization().WithName("ListReportExports").WithSummary("List recent report exports");
        app.MapGet("/api/exports/{jobId:guid}", GetExport)
            .RequireAuthorization().WithName("GetReportExport").WithSummary("Get an export status or file");
    }

    private static async Task<IResult> Preview(string type, [AsParameters] ReportQuery query,
        ICurrentUser user, IPermissionService permissions, ReportService reports, AppDbContext db, CancellationToken ct)
    {
        if (!await IsStaff(user, db, ct)) return TypedResults.Forbid();
        try
        {
            var filters = query.ToFilters();
            ReportTypes.Validate(type, filters);
            _ = AcademicSession.Period(filters, DateTime.UtcNow);
            var labs = await ResolveLabs(user.UserId, filters.LabId, permissions, false, ct);
            if (labs is null) return TypedResults.NotFound();
            var costs = await CostLabs(user.UserId, labs, permissions, ct);
            return TypedResults.Ok(await reports.CreateAsync(type, filters, labs, costs, ct));
        }
        catch (ReportValidationException exception)
        {
            return TypedResults.Problem(statusCode: 400, title: exception.Code, detail: exception.Message);
        }
    }

    private static async Task<IResult> Export(string type, ReportExportRequest request,
        ICurrentUser user, IPermissionService permissions, AppDbContext db, IReportExportQueue queue,
        TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        if (!await IsStaff(user, db, ct)) return TypedResults.Forbid();
        try
        {
            var filters = request.Filters ?? new ReportFilters();
            ReportTypes.Validate(type, filters);
            _ = AcademicSession.Period(filters, clock.GetUtcNow().UtcDateTime);
            if (request.Format is not ("xlsx" or "pdf"))
                throw new ReportValidationException("invalid_format", "Format must be xlsx or pdf.");
            var labs = await ResolveLabs(user.UserId, filters.LabId, permissions, true, ct);
            if (labs is null) return TypedResults.Forbid();
            if (labs.Count == 0) return TypedResults.Forbid();
            var costs = await CostLabs(user.UserId, labs, permissions, ct);
            var job = new ReportExportJob
            {
                OwnerId = user.UserId, ReportType = type, Format = request.Format,
                FiltersJson = JsonSerializer.Serialize(filters), LabIds = labs.ToArray(),
                CostLabIds = costs.ToArray(), CreatedAt = clock.GetUtcNow().UtcDateTime
            };
            db.ReportExportJobs.Add(job);
            db.AdminAuditLog.Add(new AdminAuditLogEntry
            {
                ActorId = user.UserId, Action = "ReportExportRequested", Entity = "report_export_jobs",
                EntityId = job.Id, After = JsonSerializer.SerializeToDocument(new { type, request.Format, filters }),
                ClientIp = http.Connection.RemoteIpAddress
            });
            await db.SaveChangesAsync(ct);
            queue.Enqueue(job.Id);
            return TypedResults.Accepted($"/api/exports/{job.Id}", new ReportExportResponse(job.Id, job.Status));
        }
        catch (ReportValidationException exception)
        {
            return TypedResults.Problem(statusCode: 400, title: exception.Code, detail: exception.Message);
        }
    }

    private static async Task<IResult> ListExports(
        ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        if (!await IsStaff(user, db, ct)) return TypedResults.Forbid();
        var jobs = await db.ReportExportJobs.AsNoTracking()
            .Where(job => job.OwnerId == user.UserId)
            .OrderByDescending(job => job.CreatedAt)
            .Take(25)
            .Select(job => new ReportExportSummaryResponse(
                job.Id,
                job.ReportType,
                job.Format,
                job.Status,
                DateTime.SpecifyKind(job.CreatedAt, DateTimeKind.Utc),
                job.CompletedAt == null ? null : DateTime.SpecifyKind(job.CompletedAt.Value, DateTimeKind.Utc)))
            .ToListAsync(ct);
        return TypedResults.Ok<IReadOnlyList<ReportExportSummaryResponse>>(jobs);
    }

    private static async Task<IResult> GetExport(Guid jobId, ICurrentUser user, IPermissionService permissions,
        AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (!await IsStaff(user, db, ct)) return TypedResults.Forbid();
        var job = await db.ReportExportJobs.AsNoTracking().SingleOrDefaultAsync(
            candidate => candidate.Id == jobId && candidate.OwnerId == user.UserId, ct);
        if (job is null) return TypedResults.NotFound();
        var visible = (await permissions.LabsAsync(user.UserId, ct)).ToHashSet();
        foreach (var lab in job.LabIds)
            if (!visible.Contains(lab) || !await permissions.HasAsync(user.UserId, lab, Perm.ReportsExport, ct) ||
                (job.CostLabIds.Contains(lab) && !await permissions.HasAsync(user.UserId, lab, Perm.CostView, ct)))
                return TypedResults.Forbid();
        if (job.CompletedAt is DateTime completed && completed <= clock.GetUtcNow().UtcDateTime.AddDays(-7))
            return TypedResults.StatusCode(StatusCodes.Status410Gone);
        if (job.Status != "Completed")
            return TypedResults.Ok(new ReportExportResponse(job.Id, job.Status));
        if (job.FileContents is null) throw new InvalidOperationException("Completed export has no file.");
        var mime = job.Format == "pdf" ? "application/pdf" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
        return TypedResults.File(job.FileContents, mime, $"{job.ReportType}.{job.Format}");
    }

    private static async Task<bool> IsStaff(ICurrentUser user, AppDbContext db, CancellationToken ct) =>
        !user.IsStudent && await db.StaffUsers.AsNoTracking().AnyAsync(s => s.Id == user.UserId && s.IsActive, ct);

    private static async Task<IReadOnlyList<Guid>?> ResolveLabs(Guid userId, Guid? requested,
        IPermissionService permissions, bool export, CancellationToken ct)
    {
        var visible = await permissions.LabsAsync(userId, ct);
        if (requested is Guid id && !visible.Contains(id)) return null;
        var selected = requested is Guid lab ? new[] { lab } : visible.ToArray();
        if (!export) return selected;
        foreach (var selectedId in selected)
            if (!await permissions.HasAsync(userId, selectedId, Perm.ReportsExport, ct)) return null;
        return selected;
    }

    private static async Task<IReadOnlyList<Guid>> CostLabs(Guid userId, IReadOnlyList<Guid> labs,
        IPermissionService permissions, CancellationToken ct)
    {
        var allowed = new List<Guid>();
        foreach (var lab in labs)
            if (await permissions.HasAsync(userId, lab, Perm.CostView, ct)) allowed.Add(lab);
        return allowed;
    }
}
