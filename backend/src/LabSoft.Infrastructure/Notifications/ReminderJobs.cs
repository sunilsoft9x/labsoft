using System.Globalization;
using System.Text.Json;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.Infrastructure.Notifications;

public sealed class ReminderJobs(AppDbContext db, TimeProvider clock)
{
    private static readonly TimeZoneInfo Ist = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");

    public async Task HourlyAsync(CancellationToken cancellationToken = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await EnableRlsBypassAsync(cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        var issues = await db.Issues.FromSqlInterpolated($"""
            SELECT * FROM issues
            WHERE issue_type = 'Hourly' AND status IN ('Issued', 'PartiallyReturned')
              AND due_at <= {now.AddMinutes(15)}
            ORDER BY due_at, id
            FOR UPDATE SKIP LOCKED
            """).ToListAsync(cancellationToken);
        var outbox = new Outbox(db);

        foreach (var issue in issues)
        {
            if (issue.DueAt is not DateTime dueAt) continue;

            var student = await db.Students.AsNoTracking()
                .SingleAsync(candidate => candidate.Id == issue.StudentId, cancellationToken);
            if (dueAt > now)
            {
                if (Enabled(student.NotifyPrefs, "predue"))
                    await outbox.EnqueueReminderAsync(
                        $"predue:{issue.Id}", "HourlyPreDue", student.Email, issue.Id, [], cancellationToken);
                continue;
            }

            if (dueAt >= now) continue;

            var attendants = await (
                from role in db.StaffLabRoles.AsNoTracking()
                join user in db.StaffUsers.AsNoTracking() on role.UserId equals user.Id
                where role.LabId == issue.LabId && role.Role == LabRole.LabAttendant && user.IsActive
                select user.Email).Distinct().ToListAsync(cancellationToken);
            var cc = DistinctAddresses(attendants, student.Email);
            await outbox.EnqueueReminderAsync(
                $"overdue:{issue.Id}", "HourlyOverdue", student.Email, issue.Id, cc, cancellationToken);

            if (!await db.StudentHolds.AnyAsync(hold =>
                    hold.StudentId == issue.StudentId && hold.LabId == issue.LabId &&
                    hold.SourceIssueId == issue.Id && hold.Reason == StudentHoldReason.Overdue &&
                    hold.ClearedAt == null, cancellationToken))
            {
                db.StudentHolds.Add(new StudentHold
                {
                    StudentId = issue.StudentId,
                    LabId = issue.LabId,
                    Reason = StudentHoldReason.Overdue,
                    SourceIssueId = issue.Id,
                    PlacedAt = now
                });
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task DaysAsync(CancellationToken cancellationToken = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await EnableRlsBypassAsync(cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        var outbox = new Outbox(db);

        var advanceIssues = await db.Issues.FromSqlInterpolated($"""
            SELECT * FROM issues
            WHERE issue_type = 'Days' AND status IN ('Issued', 'PartiallyReturned')
              AND due_at > {now} AND due_at <= {now.AddHours(24)}
            ORDER BY due_at, id
            FOR UPDATE SKIP LOCKED
            """).ToListAsync(cancellationToken);

        foreach (var issue in advanceIssues)
        {
            var student = await db.Students.AsNoTracking()
                .SingleAsync(candidate => candidate.Id == issue.StudentId, cancellationToken);
            if (!Enabled(student.NotifyPrefs, "predue")) continue;
            var cc = issue.ProjectGuideEmail is null ? [] : new[] { issue.ProjectGuideEmail };
            await outbox.EnqueueReminderAsync(
                $"days-advance:{issue.Id}", "DaysAdvance", student.Email, issue.Id,
                DistinctAddresses(cc, student.Email), cancellationToken);
        }

        var overdueIssues = await db.Issues.FromSqlInterpolated($"""
            SELECT * FROM issues
            WHERE issue_type = 'Days' AND status IN ('Issued', 'PartiallyReturned')
              AND due_at < {now}
            ORDER BY due_at, id
            FOR UPDATE SKIP LOCKED
            """).ToListAsync(cancellationToken);

        var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now, Ist));
        foreach (var issue in overdueIssues)
        {
            var student = await db.Students.AsNoTracking()
                .SingleAsync(candidate => candidate.Id == issue.StudentId, cancellationToken);
            var dueDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(issue.DueAt!.Value, Ist));
            var overdueDays = Math.Max(1, localDate.DayNumber - dueDate.DayNumber);
            var cc = new List<string>();
            if (issue.ProjectGuideEmail is not null) cc.Add(issue.ProjectGuideEmail);

            if (overdueDays >= 3)
            {
                cc.AddRange(await (
                    from role in db.StaffLabRoles.AsNoTracking()
                    join user in db.StaffUsers.AsNoTracking() on role.UserId equals user.Id
                    where role.LabId == issue.LabId && role.Role == LabRole.LabIncharge && user.IsActive
                    select user.Email).ToListAsync(cancellationToken));
            }

            if (overdueDays >= 7)
            {
                var department = await db.Departments.AsNoTracking()
                    .Where(candidate => candidate.Id == issue.DepartmentId)
                    .Select(candidate => candidate.HodEmail)
                    .SingleAsync(cancellationToken);
                if (department is not null) cc.Add(department);
                cc.AddRange(await (
                    from role in db.StaffDepartmentRoles.AsNoTracking()
                    join user in db.StaffUsers.AsNoTracking() on role.UserId equals user.Id
                    where role.DepartmentId == issue.DepartmentId &&
                          role.Role == DepartmentRole.DepartmentHead && user.IsActive
                    select user.Email).ToListAsync(cancellationToken));
            }

            var dedupeDate = localDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            await outbox.EnqueueReminderAsync(
                $"days-overdue:{issue.Id}:{dedupeDate}", "DaysOverdue", student.Email, issue.Id,
                DistinctAddresses(cc, student.Email), cancellationToken, overdueDays);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private Task EnableRlsBypassAsync(CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlRawAsync(
            "SELECT set_config('app.bypass_rls', 'on', true)", cancellationToken);

    private static bool Enabled(JsonDocument preferences, string name) =>
        !preferences.RootElement.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.False;

    private static string[] DistinctAddresses(IEnumerable<string> addresses, string toAddress)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { toAddress };
        return addresses.Where(address => seen.Add(address)).ToArray();
    }
}
