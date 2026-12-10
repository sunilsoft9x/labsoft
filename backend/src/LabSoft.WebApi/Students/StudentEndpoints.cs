using System.Security.Claims;
using System.Text.Json;
using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using LabSoft.WebApi;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.WebApi.Students;

public sealed record StudentHoldResponse(Guid? LabId, StudentHoldReason Reason, DateTime PlacedAt);
public sealed record StudentIssueResponse(
    Guid Id,
    long ReferenceNumber,
    IssueType Type,
    IssueStatus Status,
    DateTime? IssuedAt,
    DateTime? DueAt);
public sealed record StudentProfileResponse(
    Guid Id,
    string RollNo,
    string Email,
    string FullName,
    string Program,
    string Batch,
    int? Semester,
    string? Phone,
    JsonElement NotifyPrefs,
    IReadOnlyList<StudentHoldResponse> ActiveHolds);
public sealed record StudentLookupResponse(
    Guid Id,
    string RollNo,
    string FullName,
    string Email,
    string Program,
    string Batch,
    int? Semester,
    IReadOnlyList<StudentHoldResponse> ActiveHolds,
    IReadOnlyList<StudentIssueResponse> OpenIssues);
public sealed record StudentSearchResponse(
    Guid Id,
    string RollNo,
    string FullName,
    string Program,
    string Batch,
    int? Semester);
public sealed record StudentProfilePatch(JsonElement Phone, JsonElement NotifyPrefs);

public sealed record StudentPortalIssueLineResponse(
    Guid Id,
    Guid ItemId,
    string ItemSku,
    string ItemName,
    string UnitCode,
    string Kind,
    string Tracking,
    Guid? AssetUnitId,
    string? AssetTag,
    decimal QuantityIssued,
    decimal QuantityReturned,
    decimal QuantityConsumed,
    decimal QuantityIncident,
    string LineStatus);

public sealed record StudentPortalIssueResponse(
    Guid Id,
    long ReferenceNumber,
    Guid LabId,
    string LabName,
    string IssueType,
    string Status,
    string? Purpose,
    DateTime? RequestedAt,
    DateTime? ApprovedAt,
    DateTime? IssuedAt,
    DateTime? DueAt,
    DateTime? ClosedAt,
    IReadOnlyList<StudentPortalIssueLineResponse> Lines);

public sealed record StudentRegistryStatusResponse(
    int TotalStudents,
    int ActiveStudents,
    int InactiveStudents,
    DateTime? LastSyncedAt);

public static class StudentEndpoints
{
    public static void MapStudentEndpoints(this WebApplication app)
    {
        var routes = app.MapGroup("/api/students").RequireAuthorization();
        routes.MapGet("/search", SearchAsync).WithName("SearchStudents");
        routes.MapGet("/lookup", LookupAsync)
            .RequireRateLimiting("student-lookup")
            .WithName("LookupStudent");
        routes.MapGet("/me", GetProfileAsync).WithName("GetStudentProfile");
        routes.MapPatch("/me", UpdateProfileAsync).WithName("UpdateStudentProfile");
        routes.MapGet("/me/issues", GetMyIssuesAsync).WithName("GetStudentIssues");
        app.MapGet("/api/admin/registry-status", GetRegistryStatusAsync)
            .RequireAuthorization()
            .WithName("GetStudentRegistryStatus");
    }

    private static async Task<IResult> SearchAsync(
        string? q,
        ICurrentUser currentUser,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        var staff = await db.StaffUsers.AsNoTracking()
            .Where(user => user.Id == currentUser.UserId && user.IsActive)
            .Select(user => new { user.IsSuperAdmin })
            .SingleOrDefaultAsync(cancellationToken);
        if (currentUser.IsStudent || staff is null ||
            (!staff.IsSuperAdmin && !await db.StaffLabRoles.AsNoTracking()
                .AnyAsync(role => role.UserId == currentUser.UserId &&
                    db.Labs.Any(lab => lab.Id == role.LabId && lab.Status == LabStatus.Active), cancellationToken)))
        {
            return TypedResults.Forbid();
        }

        var query = q?.Trim();
        if (query is null || query.Length is < 3 or > 100)
        {
            return TypedResults.BadRequest(new { title = "Search query must contain 3 to 100 characters." });
        }

        // Digits search roll-number prefixes, anything else searches names. Keeping the two apart
        // lets each use its own index; an OR across both columns would fall back to a full scan.
        var students = db.Students.AsNoTracking().Where(student => student.IsActive);
        if (query.All(char.IsAsciiDigit))
        {
            var rollPrefix = $"{query}%";
            students = students.Where(student => EF.Functions.Like(student.RollNo, rollPrefix));
        }
        else
        {
            var containsPattern = TextSearchPattern.Contains(query);
            students = students.Where(student =>
                EF.Functions.ILike(student.FullName, containsPattern, TextSearchPattern.EscapeCharacter));
        }

        var results = await students
            .OrderBy(student => student.FullName)
            .ThenBy(student => student.RollNo)
            .Take(20)
            .Select(student => new StudentSearchResponse(
                student.Id,
                student.RollNo,
                student.FullName,
                student.Program,
                student.Batch,
                student.Semester))
            .ToListAsync(cancellationToken);

        return TypedResults.Ok<IReadOnlyList<StudentSearchResponse>>(results);
    }

    private static async Task<IResult> LookupAsync(
        string? roll,
        ICurrentUser currentUser,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (currentUser.IsStudent ||
            !await db.StaffUsers.AsNoTracking().AnyAsync(
                staff => staff.Id == currentUser.UserId && staff.IsActive,
                cancellationToken))
        {
            return TypedResults.Forbid();
        }

        if (roll is null || roll.Length != 10 || roll.Any(character => character is < '0' or > '9'))
        {
            return TypedResults.BadRequest(new { title = "Roll number must contain exactly 10 digits." });
        }

        var student = await db.Students.AsNoTracking()
            .SingleOrDefaultAsync(record => record.RollNo == roll && record.IsActive, cancellationToken);
        if (student is null)
        {
            return TypedResults.NotFound();
        }

        var holds = await ActiveHolds(db, student.Id, cancellationToken);
        var openIssues = await db.Issues.AsNoTracking()
            .Where(issue => issue.StudentId == student.Id &&
                (issue.Status == IssueStatus.Issued || issue.Status == IssueStatus.PartiallyReturned))
            .OrderByDescending(issue => issue.IssuedAt)
            .Select(issue => new StudentIssueResponse(
                issue.Id,
                issue.ReferenceNumber,
                issue.IssueType,
                issue.Status,
                issue.IssuedAt,
                issue.DueAt))
            .ToListAsync(cancellationToken);

        return TypedResults.Ok(new StudentLookupResponse(
            student.Id,
            student.RollNo,
            student.FullName,
            student.Email,
            student.Program,
            student.Batch,
            student.Semester,
            holds,
            openIssues));
    }

    private static async Task<IResult> GetProfileAsync(
        ClaimsPrincipal principal,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (!IsStudent(principal, out var studentId))
        {
            return TypedResults.Forbid();
        }

        var student = await db.Students.AsNoTracking()
            .SingleOrDefaultAsync(record => record.Id == studentId && record.IsActive, cancellationToken);
        if (student is null)
        {
            return TypedResults.Unauthorized();
        }

        var holds = await ActiveHolds(db, studentId, cancellationToken);
        return TypedResults.Ok(Profile(student, holds));
    }

    private static async Task<IResult> UpdateProfileAsync(
        StudentProfilePatch request,
        ClaimsPrincipal principal,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (!IsStudent(principal, out var studentId))
        {
            return TypedResults.Forbid();
        }

        if (request.Phone.ValueKind == JsonValueKind.Undefined &&
            request.NotifyPrefs.ValueKind == JsonValueKind.Undefined)
        {
            return TypedResults.BadRequest(new { title = "Provide phone or notifyPrefs to update." });
        }

        string? phone = null;
        if (request.Phone.ValueKind != JsonValueKind.Undefined)
        {
            if (request.Phone.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
            {
                return TypedResults.BadRequest(new { title = "Phone must be a string or null." });
            }

            phone = request.Phone.ValueKind == JsonValueKind.Null ? null : request.Phone.GetString();
            if (phone is not null && !IsE164Phone(phone))
            {
                return TypedResults.BadRequest(new { title = "Phone must use E.164 format." });
            }
        }

        if (request.NotifyPrefs.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Object))
        {
            return TypedResults.BadRequest(new { title = "notifyPrefs must be a JSON object." });
        }
        if (request.NotifyPrefs.ValueKind == JsonValueKind.Object &&
            request.NotifyPrefs.EnumerateObject().Any(property =>
                property.Name is not ("predue" or "receipts") ||
                property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)))
        {
            return TypedResults.BadRequest(
                new { title = "notifyPrefs may contain only boolean 'predue' and 'receipts' values." });
        }

        var student = await db.Students
            .SingleOrDefaultAsync(record => record.Id == studentId && record.IsActive, cancellationToken);
        if (student is null)
        {
            return TypedResults.Unauthorized();
        }

        if (request.Phone.ValueKind != JsonValueKind.Undefined)
        {
            student.Phone = phone;
        }

        if (request.NotifyPrefs.ValueKind == JsonValueKind.Object)
        {
            var currentPrefs = student.NotifyPrefs.RootElement;
            student.NotifyPrefs = JsonSerializer.SerializeToDocument(new
            {
                predue = PatchedPreference(request.NotifyPrefs, currentPrefs, "predue"),
                receipts = PatchedPreference(request.NotifyPrefs, currentPrefs, "receipts")
            });
        }

        student.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);

        var holds = await ActiveHolds(db, studentId, cancellationToken);
        return TypedResults.Ok(Profile(student, holds));
    }

    private static async Task<IResult> GetMyIssuesAsync(
        string? status,
        ClaimsPrincipal principal,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (!IsStudent(principal, out var studentId))
        {
            return TypedResults.Forbid();
        }

        var activeStudent = await db.Students.AsNoTracking()
            .AnyAsync(record => record.Id == studentId && record.IsActive, cancellationToken);
        if (!activeStudent)
        {
            return TypedResults.Unauthorized();
        }

        var issuesQuery =
            from issue in db.Issues.AsNoTracking()
            join lab in db.Labs.AsNoTracking() on issue.LabId equals lab.Id
            where issue.StudentId == studentId
            select new { Issue = issue, LabName = lab.Name };

        if (!string.IsNullOrWhiteSpace(status))
        {
            var trimmed = status.Trim();
            if (string.Equals(trimmed, "open", StringComparison.OrdinalIgnoreCase))
            {
                issuesQuery = issuesQuery.Where(row =>
                    row.Issue.Status == IssueStatus.Requested ||
                    row.Issue.Status == IssueStatus.Approved ||
                    row.Issue.Status == IssueStatus.Issued ||
                    row.Issue.Status == IssueStatus.PartiallyReturned);
            }
            else if (string.Equals(trimmed, "history", StringComparison.OrdinalIgnoreCase))
            {
                issuesQuery = issuesQuery.Where(row =>
                    row.Issue.Status == IssueStatus.Closed ||
                    row.Issue.Status == IssueStatus.Rejected ||
                    row.Issue.Status == IssueStatus.Cancelled);
            }
            else if (Enum.TryParse<IssueStatus>(trimmed, ignoreCase: true, out var parsedStatus) &&
                     Enum.GetNames<IssueStatus>().Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            {
                issuesQuery = issuesQuery.Where(row => row.Issue.Status == parsedStatus);
            }
            else
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid status filter.");
            }
        }

        var issueRows = await issuesQuery
            .OrderByDescending(row => row.Issue.IssuedAt ?? row.Issue.RequestedAt ?? row.Issue.CreatedAt)
            .ToListAsync(cancellationToken);

        var issueIds = issueRows.Select(row => row.Issue.Id).ToArray();
        var linesByIssue = issueIds.Length == 0
            ? new Dictionary<Guid, List<StudentPortalIssueLineResponse>>()
            : (await (
                from line in db.IssueLines.AsNoTracking()
                join item in db.Items.AsNoTracking() on line.ItemId equals item.Id
                join asset in db.AssetUnits.AsNoTracking() on line.AssetUnitId equals asset.Id into assetGroup
                from asset in assetGroup.DefaultIfEmpty()
                where issueIds.Contains(line.IssueId)
                orderby item.Name
                select new
                {
                    line.IssueId,
                    Dto = new StudentPortalIssueLineResponse(
                        line.Id,
                        line.ItemId,
                        item.Sku,
                        item.Name,
                        item.UnitCode,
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

        var result = issueRows.Select(row => new StudentPortalIssueResponse(
            row.Issue.Id,
            row.Issue.ReferenceNumber,
            row.Issue.LabId,
            row.LabName,
            row.Issue.IssueType.ToString(),
            row.Issue.Status.ToString(),
            row.Issue.Purpose,
            row.Issue.RequestedAt,
            row.Issue.ApprovedAt,
            row.Issue.IssuedAt,
            row.Issue.DueAt,
            row.Issue.ClosedAt,
            linesByIssue.TryGetValue(row.Issue.Id, out var lines)
                ? lines
                : [])).ToList();

        return TypedResults.Ok<IReadOnlyList<StudentPortalIssueResponse>>(result);
    }

    private static async Task<IResult> GetRegistryStatusAsync(
        ICurrentUser currentUser,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (currentUser.IsStudent)
        {
            return TypedResults.Forbid();
        }

        var staff = await db.StaffUsers.AsNoTracking()
            .Where(user => user.Id == currentUser.UserId && user.IsActive)
            .Select(user => new { user.IsSuperAdmin })
            .SingleOrDefaultAsync(cancellationToken);
        if (staff is null)
        {
            return TypedResults.Forbid();
        }

        var isDepartmentHead = !staff.IsSuperAdmin && await db.StaffDepartmentRoles.AsNoTracking()
            .AnyAsync(role => role.UserId == currentUser.UserId && role.Role == DepartmentRole.DepartmentHead,
                cancellationToken);
        if (!staff.IsSuperAdmin && !isDepartmentHead)
        {
            return TypedResults.Forbid();
        }

        var total = await db.Students.AsNoTracking().CountAsync(cancellationToken);
        var active = await db.Students.AsNoTracking().CountAsync(s => s.IsActive, cancellationToken);
        var lastSyncedAt = await db.Students.AsNoTracking()
            .Select(s => s.RegistrySyncedAt)
            .MaxAsync(cancellationToken);

        return TypedResults.Ok(new StudentRegistryStatusResponse(
            total,
            active,
            total - active,
            lastSyncedAt is DateTime synced ? DateTime.SpecifyKind(synced, DateTimeKind.Utc) : null));
    }

    private static bool IsStudent(ClaimsPrincipal principal, out Guid studentId)
    {
        studentId = Guid.Empty;
        return string.Equals(principal.FindFirstValue("kind"), "student", StringComparison.Ordinal) &&
            Guid.TryParse(principal.FindFirstValue("sub"), out studentId);
    }

    private static bool IsE164Phone(string phone) =>
        phone.Length is >= 9 and <= 16 &&
        phone[0] == '+' &&
        phone[1] is >= '1' and <= '9' &&
        phone[2..].All(character => character is >= '0' and <= '9');

    private static async Task<IReadOnlyList<StudentHoldResponse>> ActiveHolds(
        AppDbContext db,
        Guid studentId,
        CancellationToken cancellationToken) =>
        await db.StudentHolds.AsNoTracking()
            .Where(hold => hold.StudentId == studentId && hold.ClearedAt == null)
            .OrderByDescending(hold => hold.PlacedAt)
            .Select(hold => new StudentHoldResponse(hold.LabId, hold.Reason, hold.PlacedAt))
            .ToListAsync(cancellationToken);

    private static StudentProfileResponse Profile(
        Student student,
        IReadOnlyList<StudentHoldResponse> holds)
    {
        var notifyPrefs = student.NotifyPrefs.RootElement;
        var predue = ReadPreference(notifyPrefs, "predue");
        var receipts = ReadPreference(notifyPrefs, "receipts");
        var effectivePrefs = JsonSerializer.SerializeToElement(new { predue, receipts });

        return new(
            student.Id,
            student.RollNo,
            student.Email,
            student.FullName,
            student.Program,
            student.Batch,
            student.Semester,
            student.Phone,
            effectivePrefs,
            holds);
    }

    private static bool PatchedPreference(JsonElement patch, JsonElement current, string name) =>
        patch.TryGetProperty(name, out var value)
            ? value.GetBoolean()
            : ReadPreference(current, name);

    private static bool ReadPreference(JsonElement preferences, string name) =>
        preferences.ValueKind == JsonValueKind.Object &&
        preferences.TryGetProperty(name, out var value) &&
        value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : true;
}
