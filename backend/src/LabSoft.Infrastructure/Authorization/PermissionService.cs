using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.Infrastructure.Authorization;

public sealed class PermissionService(AppDbContext db, PermissionCache cache) : IPermissionService
{
    public async Task<bool> HasAsync(
        Guid userId,
        Guid labId,
        Perm perm,
        CancellationToken cancellationToken = default) =>
        (await DecideAsync(userId, labId, perm, cancellationToken)).Allowed;

    public async Task<PermissionDecision> DecideAsync(
        Guid userId,
        Guid labId,
        Perm perm,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(perm))
        {
            throw new ArgumentOutOfRangeException(nameof(perm), perm, "Unknown permission.");
        }

        var departmentId = await db.Labs.AsNoTracking().Where(lab => lab.Id == labId)
            .Select(lab => (Guid?)lab.DepartmentId).SingleOrDefaultAsync(cancellationToken);
        var permissions = await cache.GetAsync(
            userId,
            labId,
            departmentId,
            () => LoadAsync(userId, labId, cancellationToken));
        var mode = permissions[perm];
        if (mode == PermissionMode.Full)
        {
            return new PermissionDecision(true, false);
        }

        if (mode != PermissionMode.Fallback || await HasAvailableInchargeAsync(labId, cancellationToken))
        {
            return new PermissionDecision(false, false);
        }

        return new PermissionDecision(true, true);
    }

    public async Task<IReadOnlyList<Guid>> LabsAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var user = await db.StaffUsers.AsNoTracking()
            .Where(staff => staff.Id == userId && staff.IsActive)
            .Select(staff => new { staff.Id, staff.IsSuperAdmin })
            .SingleOrDefaultAsync(cancellationToken);
        if (user is null)
        {
            return [];
        }

        if (user.IsSuperAdmin)
        {
            return await db.Labs.AsNoTracking().OrderBy(lab => lab.Id)
                .Select(lab => lab.Id).ToListAsync(cancellationToken);
        }

        var departmentIds = await db.StaffDepartmentRoles.AsNoTracking()
            .Where(role => role.UserId == userId && role.Role == DepartmentRole.DepartmentHead)
            .Select(role => role.DepartmentId)
            .ToListAsync(cancellationToken);
        var assignedLabIds = await db.StaffLabRoles.AsNoTracking()
            .Where(role => role.UserId == userId)
            .Select(role => role.LabId)
            .ToListAsync(cancellationToken);
        var departmentLabIds = await db.Labs.AsNoTracking()
            .Where(lab => departmentIds.Contains(lab.DepartmentId))
            .Select(lab => lab.Id)
            .ToListAsync(cancellationToken);

        return assignedLabIds.Concat(departmentLabIds).Distinct().Order().ToArray();
    }

    private async Task<IReadOnlyDictionary<Perm, PermissionMode>> LoadAsync(
        Guid userId,
        Guid labId,
        CancellationToken cancellationToken)
    {
        var user = await db.StaffUsers.AsNoTracking()
            .Where(staff => staff.Id == userId && staff.IsActive)
            .Select(staff => new { staff.Id, staff.IsSuperAdmin })
            .SingleOrDefaultAsync(cancellationToken);
        if (user is null)
        {
            return PermissionCatalog.CreateDefaults(false, false, null);
        }

        if (user.IsSuperAdmin)
        {
            return PermissionCatalog.CreateDefaults(true, false, null);
        }

        var departmentId = await db.Labs.AsNoTracking()
            .Where(lab => lab.Id == labId)
            .Select(lab => (Guid?)lab.DepartmentId)
            .SingleOrDefaultAsync(cancellationToken);
        if (departmentId is null)
        {
            return PermissionCatalog.CreateDefaults(false, false, null);
        }

        var isDepartmentHead = await db.StaffDepartmentRoles.AsNoTracking()
            .AnyAsync(role =>
                role.UserId == userId &&
                role.DepartmentId == departmentId &&
                role.Role == DepartmentRole.DepartmentHead,
                cancellationToken);
        var labRole = await db.StaffLabRoles.AsNoTracking()
            .Where(role => role.UserId == userId && role.LabId == labId)
            .Select(role => (LabRole?)role.Role)
            .SingleOrDefaultAsync(cancellationToken);

        var permissions = PermissionCatalog.CreateDefaults(false, isDepartmentHead, labRole);
        if (labRole is null)
        {
            return permissions;
        }

        var overrides = await db.StaffPermissionOverrides.AsNoTracking()
            .Where(permissionOverride => permissionOverride.UserId == userId && permissionOverride.LabId == labId)
            .ToListAsync(cancellationToken);
        foreach (var permissionOverride in overrides)
        {
            PermissionCatalog.ApplyOverride(
                permissions,
                labRole,
                PermissionCatalog.ParseKey(permissionOverride.Permission),
                permissionOverride.Effect);
        }

        return permissions;
    }

    private async Task<bool> HasAvailableInchargeAsync(Guid labId, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        return await (
            from role in db.StaffLabRoles.AsNoTracking()
            join user in db.StaffUsers.AsNoTracking() on role.UserId equals user.Id
            where role.LabId == labId &&
                  role.Role == LabRole.LabIncharge &&
                  user.IsActive &&
                  (role.AbsentUntil == null || role.AbsentUntil <= now)
            select role.UserId).AnyAsync(cancellationToken);
    }
}
