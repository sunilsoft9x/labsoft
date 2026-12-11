using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.WebApi.Authentication;

/// <summary>Identity and lab access for the current session.</summary>
public sealed record MeResponse(
    Guid Id,
    string Kind,
    string Email,
    string Name,
    bool IsSuperAdmin,
    IReadOnlyList<MeLabResponse> Labs,
    bool IsAdmin = false);

/// <summary>Lab access and role-default permission modes.</summary>
public sealed record MeLabResponse(
    Guid Id,
    string Name,
    Guid DepartmentId,
    bool InchargeAvailable,
    IReadOnlyDictionary<string, string> Permissions,
    string? Role = null);

public interface IMeService
{
    Task<MeResponse?> GetAsync(Guid id, string kind, CancellationToken cancellationToken);
}

public sealed class MeService(AppDbContext db) : IMeService
{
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
        var overrides = await db.StaffPermissionOverrides.AsNoTracking()
            .Where(permissionOverride => permissionOverride.UserId == id)
            .ToListAsync(cancellationToken);
        var assignedIds = roles.Select(r => r.LabId).ToArray();
        var labs = await db.Labs.AsNoTracking()
            .Where(l => staff.IsSuperAdmin || assignedIds.Contains(l.Id) || departmentIds.Contains(l.DepartmentId))
            .OrderBy(l => l.Name).ThenBy(l => l.Id).ToListAsync(cancellationToken);
        var labIds = labs.Select(l => l.Id).ToArray();
        var now = DateTime.UtcNow;
        var availableIncharges = await (
            from role in db.StaffLabRoles.AsNoTracking()
            join user in db.StaffUsers.AsNoTracking() on role.UserId equals user.Id
            where labIds.Contains(role.LabId) &&
                  role.Role == LabRole.LabIncharge &&
                  user.IsActive &&
                  (role.AbsentUntil == null || role.AbsentUntil <= now)
            select role.LabId).Distinct().ToListAsync(cancellationToken);

        var result = new List<MeLabResponse>();
        foreach (var lab in labs)
        {
            var labRole = roles.SingleOrDefault(role => role.LabId == lab.Id)?.Role;
            var permissionModes = PermissionCatalog.CreateDefaults(
                staff.IsSuperAdmin,
                departmentIds.Contains(lab.DepartmentId),
                labRole);
            if (!staff.IsSuperAdmin)
            {
                foreach (var permissionOverride in overrides.Where(permissionOverride => permissionOverride.LabId == lab.Id))
                {
                    PermissionCatalog.ApplyOverride(
                        permissionModes,
                        labRole,
                        PermissionCatalog.ParseKey(permissionOverride.Permission),
                        permissionOverride.Effect);
                }
            }

            var permissions = permissionModes
                .Where(permission => permission.Value != PermissionMode.None)
                .ToDictionary(
                    permission => permission.Key.Key(),
                    permission => permission.Value.ToString().ToLowerInvariant(),
                    StringComparer.Ordinal);
            result.Add(new MeLabResponse(lab.Id, lab.Name, lab.DepartmentId,
                availableIncharges.Contains(lab.Id), permissions, labRole?.ToString()));
        }
        return new MeResponse(staff.Id, kind, staff.Email, staff.FullName, staff.IsSuperAdmin, result, staff.IsAdmin);
    }
}
