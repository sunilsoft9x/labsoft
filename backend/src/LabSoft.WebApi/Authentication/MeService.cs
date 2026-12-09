using LabSoft.Domain;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.WebApi.Authentication;

/// <summary>Identity and lab access for the current session.</summary>
public sealed record MeResponse(Guid Id, string Kind, string Email, string Name, bool IsSuperAdmin, IReadOnlyList<MeLabResponse> Labs);

/// <summary>Lab access and role-default permission modes.</summary>
public sealed record MeLabResponse(Guid Id, string Name, Guid DepartmentId, bool InchargeAvailable, IReadOnlyDictionary<string, string> Permissions);

public interface IMeService
{
    Task<MeResponse?> GetAsync(Guid id, string kind, CancellationToken cancellationToken);
}

public sealed class MeService(AppDbContext db) : IMeService
{
    private static readonly string[] AllPermissions =
    [
        "departments.manage", "labs.manage", "staff.manage", "transfer.approve", "settings.edit",
        "permissions.override", "items.edit", "issue.hourly", "issue.days.request", "issue.days.approve",
        "return.process", "incident.report", "incident.approve", "po.request", "po.approve", "po.receive",
        "audit.stocktake", "cost.view", "reports.export", "holds.manage"
    ];

    private static readonly string[] InstructorPermissions =
    [
        "issue.hourly", "issue.days.request", "return.process", "incident.report",
        "po.request", "po.receive", "audit.stocktake", "holds.manage"
    ];

    private static readonly string[] AttendantPermissions =
    [
        "issue.hourly", "return.process", "incident.report", "audit.stocktake"
    ];

    private static readonly string[] HeadFullPermissions =
    [
        "labs.manage", "staff.manage", "transfer.approve", "settings.edit",
        "permissions.override", "cost.view", "reports.export", "holds.manage"
    ];

    private static readonly string[] HeadViewPermissions =
    [
        "items.edit", "issue.hourly", "issue.days.request", "return.process",
        "incident.report", "po.request", "po.receive", "audit.stocktake"
    ];

    private static readonly string[] HeadFallbackPermissions =
    [
        "issue.days.approve", "incident.approve", "po.approve"
    ];

    public async Task<MeResponse?> GetAsync(Guid id, string kind, CancellationToken cancellationToken)
    {
        if (kind == "student")
        {
            var student = await db.Students.AsNoTracking()
                .SingleOrDefaultAsync(s => s.Id == id && s.IsActive, cancellationToken);
            return student is null ? null : new MeResponse(student.Id, kind, student.Email, student.FullName, false, []);
        }

        if (kind != "staff")
        {
            return null;
        }

        var staff = await db.StaffUsers.AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == id && s.IsActive, cancellationToken);
        if (staff is null)
        {
            return null;
        }

        var roles = await db.StaffLabRoles.AsNoTracking().Where(r => r.UserId == id).ToListAsync(cancellationToken);
        var departmentIds = await db.StaffDepartmentRoles.AsNoTracking()
            .Where(r => r.UserId == id && r.Role == DepartmentRole.DepartmentHead)
            .Select(r => r.DepartmentId).ToListAsync(cancellationToken);
        var assignedIds = roles.Select(r => r.LabId).ToArray();
        var labs = await db.Labs.AsNoTracking()
            .Where(l => staff.IsSuperAdmin || assignedIds.Contains(l.Id) || departmentIds.Contains(l.DepartmentId))
            .OrderBy(l => l.Name).ThenBy(l => l.Id).ToListAsync(cancellationToken);
        var labIds = labs.Select(l => l.Id).ToArray();
        var availableIncharges = await (
            from role in db.StaffLabRoles.AsNoTracking()
            join user in db.StaffUsers.AsNoTracking() on role.UserId equals user.Id
            where labIds.Contains(role.LabId) && role.Role == LabRole.LabIncharge && user.IsActive
            select role.LabId).Distinct().ToListAsync(cancellationToken);

        var result = new List<MeLabResponse>();
        foreach (var lab in labs)
        {
            var permissions = new Dictionary<string, string>(StringComparer.Ordinal);
            if (staff.IsSuperAdmin)
            {
                Add(permissions, AllPermissions, "full");
            }
            if (departmentIds.Contains(lab.DepartmentId))
            {
                Add(permissions, HeadViewPermissions, "view");
                Add(permissions, HeadFallbackPermissions, "fallback");
                Add(permissions, HeadFullPermissions, "full");
            }
            foreach (var role in roles.Where(r => r.LabId == lab.Id))
            {
                var defaults = role.Role switch
                {
                    LabRole.LabIncharge => AllPermissions.Except(["departments.manage", "labs.manage"]),
                    LabRole.LabInstructor => InstructorPermissions,
                    LabRole.LabAttendant => AttendantPermissions,
                    _ => throw new InvalidOperationException("Unknown lab role.")
                };
                Add(permissions, defaults, "full");
            }

            result.Add(new MeLabResponse(lab.Id, lab.Name, lab.DepartmentId,
                availableIncharges.Contains(lab.Id), permissions));
        }
        return new MeResponse(staff.Id, kind, staff.Email, staff.FullName, staff.IsSuperAdmin, result);
    }

    private static void Add(Dictionary<string, string> permissions, IEnumerable<string> keys, string mode)
    {
        foreach (var key in keys)
        {
            if (!permissions.TryGetValue(key, out var existing) || Rank(mode) > Rank(existing))
            {
                permissions[key] = mode;
            }
        }
    }

    private static int Rank(string mode) => mode switch { "full" => 3, "fallback" => 2, "view" => 1, _ => 0 };
}
