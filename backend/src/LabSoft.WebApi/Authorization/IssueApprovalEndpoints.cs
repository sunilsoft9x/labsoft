using System.Text.Json;
using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Notifications;
using LabSoft.Infrastructure.Persistence;
using LabSoft.Infrastructure.Stock;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.WebApi.Authorization;

/// <summary>An item and quantity requested for a Days loan.</summary>
public sealed record DaysRequestLine(Guid ItemId, decimal Qty);
/// <summary>A line in a Days loan request with item metadata.</summary>
public sealed record DaysIssueRequestLineResponse(
    Guid Id,
    Guid ItemId,
    string ItemSku,
    string ItemName,
    string UnitCode,
    bool AllowsFraction,
    string Tracking,
    decimal QuantityRequested,
    decimal AvailableQty);
/// <summary>A Days loan request summary for approval queues.</summary>
public sealed record DaysIssueRequestResponse(
    Guid Id,
    long ReferenceNumber,
    Guid LabId,
    Guid StudentId,
    string StudentRollNo,
    string StudentFullName,
    string StudentProgram,
    string StudentBatch,
    Guid? CourseId,
    string Status,
    int DurationDays,
    string? Purpose,
    string? ProjectGuideEmail,
    Guid? RequestedBy,
    string? RequestedByName,
    DateTime? RequestedAt,
    Guid? ApprovedBy,
    string? ApprovedByName,
    DateTime? ApprovedAt,
    bool IsFallback,
    IReadOnlyList<Guid> RequestEditorIds,
    IReadOnlyList<DaysIssueRequestLineResponse> Lines);
/// <summary>A Days loan request.</summary>
public sealed record CreateDaysRequest(Guid StudentId, Guid? CourseId, string? IdentificationMethod,
    int? DurationDays, string? Purpose, string? ProjectGuideEmail, IReadOnlyList<DaysRequestLine> Lines);
/// <summary>Replacement quantities and duration for a Days request.</summary>
public sealed record EditDaysRequest(int DurationDays, IReadOnlyList<DaysRequestLine> Lines);
/// <summary>Items and scanned assets to hand over.</summary>
public sealed record HandoverRequest(IReadOnlyList<CreateIssueLine> Lines);
/// <summary>Number of days to extend a loan.</summary>
public sealed record ExtendDaysRequest(int Days);
/// <summary>A newly created Days request.</summary>
public sealed record DaysRequestResponse(Guid Id, long ReferenceNumber);

public static class IssueApprovalEndpoints
{
    public static void MapIssueApprovalEndpoints(this WebApplication app)
    {
        app.MapGet("/api/labs/{labId:guid}/issue-requests", ListAsync).RequireAuthorization();
        app.MapPost("/api/labs/{labId:guid}/issue-requests", CreateAsync).RequireAuthorization();
        app.MapPut("/api/issue-requests/{issueId:guid}", EditAsync).RequireAuthorization();
        app.MapPost("/api/issue-requests/{issueId:guid}/approve", ApproveDaysIssueAsync)
            .RequireAuthorization().WithName("ApproveDaysIssue");
        app.MapPost("/api/issue-requests/{issueId:guid}/reject", RejectAsync).RequireAuthorization();
        app.MapPost("/api/issue-requests/{issueId:guid}/cancel", CancelAsync).RequireAuthorization();
        app.MapPost("/api/issue-requests/{issueId:guid}/handover", HandoverAsync).RequireAuthorization();
        app.MapPost("/api/issues/{issueId:guid}/extend", ExtendAsync).RequireAuthorization();
    }

    private static Task<Issue?> LockIssue(AppDbContext db, Guid id, CancellationToken ct) =>
        db.Issues.FromSqlInterpolated($"SELECT * FROM issues WHERE id = {id} FOR UPDATE").SingleOrDefaultAsync(ct);

    private static async Task<LabSettings> Settings(AppDbContext db, Guid labId, CancellationToken ct) =>
        await db.LabSettings.AsNoTracking().Where(s => s.LabId == labId || s.LabId == null)
            .OrderByDescending(s => s.LabId != null).FirstOrDefaultAsync(ct)
        ?? throw new InvalidOperationException("Lab settings and global defaults are missing.");

    private static async Task<bool> ValidLines(AppDbContext db, Guid labId, IReadOnlyList<DaysRequestLine>? lines, CancellationToken ct)
    {
        if (lines is null || lines.Count == 0 || lines.Any(l => l is null) ||
            lines.Select(l => l.ItemId).Distinct().Count() != lines.Count) return false;
        var ids = lines.Select(l => l.ItemId).ToArray();
        var items = await (from item in db.Items.AsNoTracking()
                           join unit in db.Units.AsNoTracking() on item.UnitCode equals unit.Code
                           where ids.Contains(item.Id) && item.LabId == labId && item.IsActive
                           select new { item.Id, unit.AllowsFraction }).ToDictionaryAsync(x => x.Id, ct);
        return items.Count == ids.Length && lines.All(l => l.Qty > 0 && l.Qty < 1_000_000_000m &&
            decimal.Round(l.Qty, 3) == l.Qty && (items[l.ItemId].AllowsFraction || decimal.Truncate(l.Qty) == l.Qty));
    }

    private static async Task<IResult> ListAsync(
        Guid labId,
        string? status,
        bool? includeArchived,
        ICurrentUser user,
        IPermissionService permissions,
        AppDbContext db,
        CancellationToken ct)
    {
        if (user.IsStudent || !await db.StaffUsers.AsNoTracking()
                .AnyAsync(staff => staff.Id == user.UserId && staff.IsActive, ct))
        {
            return TypedResults.Forbid();
        }

        var lab = await db.Labs.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == labId, ct);
        if (lab is null)
        {
            return TypedResults.NotFound();
        }

        var accessibleLabs = await permissions.LabsAsync(user.UserId, ct);
        if (!accessibleLabs.Contains(labId))
        {
            return TypedResults.Forbid();
        }

        var trimmedStatus = string.IsNullOrWhiteSpace(status) ? "Requested" : status.Trim();
        if (includeArchived != true &&
            !string.Equals(trimmedStatus, "all", StringComparison.OrdinalIgnoreCase) &&
            lab.Status == LabStatus.Archived)
        {
            return TypedResults.Ok<IReadOnlyList<DaysIssueRequestResponse>>([]);
        }

        var query =
            from issue in db.Issues.AsNoTracking()
            join student in db.Students.AsNoTracking() on issue.StudentId equals student.Id
            where issue.LabId == labId && issue.IssueType == IssueType.Days
            select new { Issue = issue, Student = student };

        if (!string.Equals(trimmedStatus, "all", StringComparison.OrdinalIgnoreCase))
        {
            if (Enum.TryParse<IssueStatus>(trimmedStatus, ignoreCase: true, out var parsedStatus) &&
                Enum.GetNames<IssueStatus>().Contains(trimmedStatus, StringComparer.OrdinalIgnoreCase))
            {
                query = query.Where(row => row.Issue.Status == parsedStatus);
            }
            else
            {
                return TypedResults.Problem(statusCode: 400, title: "invalid_status", detail: "Invalid status filter.");
            }
        }

        var issueRows = await query
            .OrderByDescending(row => row.Issue.RequestedAt)
            .ThenByDescending(row => row.Issue.ReferenceNumber)
            .Take(200)
            .ToListAsync(ct);

        var issueIds = issueRows.Select(row => row.Issue.Id).ToArray();
        var staffIds = issueRows
            .SelectMany(row => new[] { row.Issue.RequestedBy, row.Issue.ApprovedBy })
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToArray();
        var staffNames = staffIds.Length == 0
            ? new Dictionary<Guid, string>()
            : await db.StaffUsers.AsNoTracking()
                .Where(staff => staffIds.Contains(staff.Id))
                .ToDictionaryAsync(staff => staff.Id, staff => staff.FullName, ct);

        var linesByIssue = issueIds.Length == 0
            ? new Dictionary<Guid, List<DaysIssueRequestLineResponse>>()
            : (await (
                from line in db.IssueRequestLines.AsNoTracking()
                join item in db.Items.AsNoTracking() on line.ItemId equals item.Id
                join unit in db.Units.AsNoTracking() on item.UnitCode equals unit.Code
                where issueIds.Contains(line.IssueId)
                orderby item.Name
                select new
                {
                    line.IssueId,
                    Dto = new DaysIssueRequestLineResponse(
                        line.Id,
                        line.ItemId,
                        item.Sku,
                        item.Name,
                        item.UnitCode,
                        unit.AllowsFraction,
                        item.Tracking.ToString(),
                        line.QuantityRequested,
                        item.AvailableQty)
                })
                .ToListAsync(ct))
                .GroupBy(row => row.IssueId)
                .ToDictionary(group => group.Key, group => group.Select(entry => entry.Dto).ToList());

        var result = issueRows.Select(row => new DaysIssueRequestResponse(
            row.Issue.Id,
            row.Issue.ReferenceNumber,
            row.Issue.LabId,
            row.Issue.StudentId,
            row.Student.RollNo,
            row.Student.FullName,
            row.Student.Program,
            row.Student.Batch,
            row.Issue.CourseId,
            row.Issue.Status.ToString(),
            row.Issue.DurationDays ?? 1,
            row.Issue.Purpose,
            row.Issue.ProjectGuideEmail,
            row.Issue.RequestedBy,
            row.Issue.RequestedBy is Guid reqId ? staffNames.GetValueOrDefault(reqId) : null,
            row.Issue.RequestedAt is DateTime reqAt ? DateTime.SpecifyKind(reqAt, DateTimeKind.Utc) : null,
            row.Issue.ApprovedBy,
            row.Issue.ApprovedBy is Guid appId ? staffNames.GetValueOrDefault(appId) : null,
            row.Issue.ApprovedAt is DateTime appAt ? DateTime.SpecifyKind(appAt, DateTimeKind.Utc) : null,
            row.Issue.IsFallback,
            row.Issue.RequestEditorIds,
            linesByIssue.TryGetValue(row.Issue.Id, out var lines) ? lines : [])).ToList();

        return TypedResults.Ok<IReadOnlyList<DaysIssueRequestResponse>>(result);
    }

    private static async Task<IResult> CreateAsync(Guid labId, CreateDaysRequest request, ICurrentUser user,
        LabGuard guard, AppDbContext db, TimeProvider clock, HttpContext context, CancellationToken ct)
    {
        await guard.RequireAsync(labId, Perm.IssueDaysRequest, ct);
        var lab = await db.Labs.FromSqlInterpolated($"SELECT * FROM labs WHERE id = {labId} FOR SHARE")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if (lab is null || lab.Status != LabStatus.Active) return TypedResults.Conflict();
        if (!await db.Students.AnyAsync(s => s.Id == request.StudentId && s.IsActive, ct) ||
            !Enum.TryParse<IdentificationMethod>(request.IdentificationMethod, true, out var method) ||
            !Enum.IsDefined(method) ||
            !Enum.GetNames<IdentificationMethod>().Contains(request.IdentificationMethod, StringComparer.OrdinalIgnoreCase) ||
            !await ValidLines(db, labId, request.Lines, ct))
            return TypedResults.Problem(statusCode: 400, title: "invalid_request");
        if (request.CourseId is Guid courseId && !await db.LabCourseMappings.AnyAsync(
                m => m.LabId == labId && m.CourseId == courseId &&
                     db.Courses.Any(c => c.Id == courseId && c.IsActive), ct))
            return TypedResults.Problem(statusCode: 400, title: "invalid_course");
        var settings = await Settings(db, labId, ct);
        var days = request.DurationDays ?? settings.DaysDefault;
        if (days < 1 || days > settings.DaysMax) return TypedResults.Problem(statusCode: 400, title: "invalid_duration");
        var issue = new Issue
        {
            LabId = labId, DepartmentId = lab.DepartmentId, StudentId = request.StudentId, CourseId = request.CourseId,
            IssueType = IssueType.Days, Status = IssueStatus.Requested, RequestedBy = user.UserId,
            RequestedAt = clock.GetUtcNow().UtcDateTime, DurationDays = days, IdentificationMethod = method,
            Purpose = request.Purpose, ProjectGuideEmail = request.ProjectGuideEmail,
            IdempotencyKey = context.Request.Headers["Idempotency-Key"].ToString()
        };
        db.Issues.Add(issue);
        db.IssueRequestLines.AddRange(request.Lines.Select(l =>
            new IssueRequestLine { IssueId = issue.Id, LabId = labId, ItemId = l.ItemId, QuantityRequested = l.Qty }));
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/issue-requests/{issue.Id}", new DaysRequestResponse(issue.Id, issue.ReferenceNumber));
    }

    private static async Task<IResult> EditAsync(Guid issueId, EditDaysRequest request, ICurrentUser user,
        LabGuard guard, AppDbContext db, HttpContext context, CancellationToken ct)
    {
        if (user.IsStudent) return TypedResults.Forbid();
        var issue = await LockIssue(db, issueId, ct);
        if (issue is null) return TypedResults.NotFound();
        await guard.RequireAsync(issue.LabId, Perm.IssueDaysRequest, ct);
        if (issue.IssueType != IssueType.Days || issue.Status is not (IssueStatus.Requested or IssueStatus.Approved))
            return TypedResults.Conflict();
        var settings = await Settings(db, issue.LabId, ct);
        if (request.DurationDays < 1 || request.DurationDays > settings.DaysMax ||
            !await ValidLines(db, issue.LabId, request.Lines, ct))
            return TypedResults.Problem(statusCode: 400, title: "invalid_request");
        var old = await db.IssueRequestLines.Where(l => l.IssueId == issueId).ToListAsync(ct);
        var oldQuantities = old.ToDictionary(l => l.ItemId, l => l.QuantityRequested);
        var before = JsonSerializer.SerializeToDocument(new { issue.DurationDays, Lines = oldQuantities });
        var requiresApproval = request.DurationDays != issue.DurationDays ||
            request.Lines.Any(l => !oldQuantities.TryGetValue(l.ItemId, out var q) || l.Qty > q);
        var newQuantities = request.Lines.ToDictionary(l => l.ItemId, l => l.Qty);
        foreach (var line in old)
        {
            if (newQuantities.TryGetValue(line.ItemId, out var quantity)) line.QuantityRequested = quantity;
            else db.IssueRequestLines.Remove(line);
        }
        db.IssueRequestLines.AddRange(request.Lines.Where(l => !oldQuantities.ContainsKey(l.ItemId))
            .Select(l => new IssueRequestLine { IssueId = issue.Id, LabId = issue.LabId, ItemId = l.ItemId, QuantityRequested = l.Qty }));
        issue.DurationDays = request.DurationDays;
        if (requiresApproval)
        {
            if (issue.Status == IssueStatus.Approved) issue.RequestEditorIds = [];
            issue.Status = IssueStatus.Requested;
            issue.ApprovedBy = null;
            issue.ApprovedAt = null;
            issue.IsFallback = false;
        }
        if (issue.Status == IssueStatus.Requested && !issue.RequestEditorIds.Contains(user.UserId))
            issue.RequestEditorIds = [.. issue.RequestEditorIds, user.UserId];
        db.AdminAuditLog.Add(new AdminAuditLogEntry
        {
            ActorId = user.UserId, Action = "issue_request.edit", Entity = "issues", EntityId = issue.Id,
            Before = before, After = JsonSerializer.SerializeToDocument(new { issue.DurationDays, Lines = newQuantities }),
            ClientIp = context.Connection.RemoteIpAddress
        });
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static Task<IResult> ApproveDaysIssueAsync(Guid issueId, ICurrentUser currentUser, LabGuard guard,
        AppDbContext db, TimeProvider clock, CancellationToken cancellationToken) =>
        DecideAsync(issueId, true, currentUser, guard, db, clock, cancellationToken);

    private static Task<IResult> RejectAsync(Guid issueId, ICurrentUser currentUser, LabGuard guard,
        AppDbContext db, TimeProvider clock, CancellationToken cancellationToken) =>
        DecideAsync(issueId, false, currentUser, guard, db, clock, cancellationToken);

    private static async Task<IResult> DecideAsync(Guid issueId, bool approve, ICurrentUser user,
        LabGuard guard, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (user.IsStudent) return TypedResults.Forbid();
        var issue = await LockIssue(db, issueId, ct);
        if (issue is null) return TypedResults.NotFound();
        var fallback = await guard.RequireAsync(issue.LabId, Perm.IssueDaysApprove, ct);
        if (issue.IssueType != IssueType.Days || issue.Status != IssueStatus.Requested ||
            issue.RequestedBy == user.UserId || (approve && issue.RequestEditorIds.Contains(user.UserId)))
            return TypedResults.Conflict();
        issue.Status = approve ? IssueStatus.Approved : IssueStatus.Rejected;
        issue.ApprovedBy = user.UserId;
        issue.ApprovedAt = clock.GetUtcNow().UtcDateTime;
        issue.IsFallback = fallback;
        var requester = await db.StaffUsers.Where(s => s.Id == issue.RequestedBy).Select(s => s.Email).SingleAsync(ct);
        var student = await db.Students.Where(s => s.Id == issue.StudentId).Select(s => s.Email).SingleAsync(ct);
        var template = approve ? "DaysApproved" : "DaysRejected";
        var decisionId = Guid.CreateVersion7();
        var outbox = new Outbox(db);
        await outbox.EnqueueAsync($"{template}:{decisionId}:{requester}", template, requester, issue.Id, ct);
        await outbox.EnqueueAsync($"{template}:{decisionId}:{student}", template, student, issue.Id, ct);
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> CancelAsync(Guid issueId, ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        if (user.IsStudent) return TypedResults.Forbid();
        var issue = await LockIssue(db, issueId, ct);
        if (issue is null) return TypedResults.NotFound();
        var allowed = !user.IsStudent && await db.StaffUsers.AnyAsync(s => s.Id == user.UserId && s.IsActive &&
            (s.IsSuperAdmin || s.Id == issue.RequestedBy || db.StaffLabRoles.Any(r =>
                r.UserId == s.Id && r.LabId == issue.LabId && r.Role == LabRole.LabIncharge)), ct);
        if (!allowed) return TypedResults.Forbid();
        if (issue.IssueType != IssueType.Days || issue.Status is not (IssueStatus.Requested or IssueStatus.Approved))
            return TypedResults.Conflict();
        issue.Status = IssueStatus.Cancelled;
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> HandoverAsync(Guid issueId, HandoverRequest request, HttpContext context,
        ICurrentUser user, StockService stock, CancellationToken ct)
    {
        if (user.IsStudent) return TypedResults.Forbid();
        try { return TypedResults.Ok(await stock.HandoverAsync(issueId, request.Lines, context.Connection.RemoteIpAddress, ct)); }
        catch (IssueLimitExceededException e)
        {
            return TypedResults.Problem(statusCode: 409, title: "limit_exceeded", detail: e.Message,
                extensions: new Dictionary<string, object?> { ["itemId"] = e.ItemId, ["itemName"] = e.ItemName, ["limit"] = e.Limit, ["outstanding"] = e.Outstanding });
        }
        catch (IssueConflictException e) { return TypedResults.Problem(statusCode: e.Code == "issue_not_found" ? 404 : 409, title: e.Code, detail: e.Message); }
        catch (DomainException e) { return TypedResults.Problem(statusCode: 400, title: "invalid_issue", detail: e.Message); }
    }

    private static async Task<IResult> ExtendAsync(Guid issueId, ExtendDaysRequest request, ICurrentUser user,
        LabGuard guard, AppDbContext db, CancellationToken ct)
    {
        if (user.IsStudent) return TypedResults.Forbid();
        var issue = await LockIssue(db, issueId, ct);
        if (issue is null) return TypedResults.NotFound();
        await guard.RequireAsync(issue.LabId, Perm.IssueDaysApprove, ct);
        if (issue.IssueType != IssueType.Days || issue.Status is not (IssueStatus.Issued or IssueStatus.PartiallyReturned) ||
            issue.IssuedAt is null || issue.DueAt is null) return TypedResults.Conflict();
        try
        {
            var result = DueCalculator.ExtendDays(issue.IssuedAt.Value, issue.DueAt.Value, request.Days, await Settings(db, issue.LabId, ct));
            issue.DueAt = result.DueAt;
            await db.SaveChangesAsync(ct);
            return TypedResults.Ok(new { issue.Id, issue.DueAt });
        }
        catch (DomainException e) { return TypedResults.Problem(statusCode: 409, title: "invalid_extension", detail: e.Message); }
    }
}
