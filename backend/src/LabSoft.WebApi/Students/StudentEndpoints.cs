using System.Security.Claims;
using System.Text.Json;
using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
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
public sealed record StudentProfilePatch(JsonElement Phone, JsonElement NotifyPrefs);

public static class StudentEndpoints
{
    public static void MapStudentEndpoints(this WebApplication app)
    {
        var routes = app.MapGroup("/api/students").RequireAuthorization();
        routes.MapGet("/lookup", LookupAsync)
            .RequireRateLimiting("student-lookup")
            .WithName("LookupStudent");
        routes.MapGet("/me", GetProfileAsync).WithName("GetStudentProfile");
        routes.MapPatch("/me", UpdateProfileAsync).WithName("UpdateStudentProfile");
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
