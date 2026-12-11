using System.Net.Mail;
using System.Text.Json;
using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Authorization;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LabSoft.WebApi.Authorization;

public sealed record SetInchargeAbsenceRequest(DateTimeOffset? Until);
public sealed record PermissionOverrideDto(string Permission, string Effect);
public sealed record UpdateLabStaffRequest(string Role, IReadOnlyList<PermissionOverrideDto>? Overrides);
public sealed record LabStaffMemberResponse(
    Guid UserId,
    string Email,
    string FullName,
    bool IsActive,
    string Role,
    DateTime? AbsentUntil,
    IReadOnlyList<PermissionOverrideDto> Overrides);
public sealed record CreateStaffUserRequest(string Email, string FullName, bool IsSuperAdmin, bool IsAdmin = false);
/// <summary>IsAdmin null keeps the current value, so older clients cannot demote an Admin by omission.</summary>
public sealed record UpdateStaffUserRequest(string FullName, bool IsSuperAdmin, bool IsActive, bool? IsAdmin = null);
public sealed record StaffDepartmentRoleSummary(Guid DepartmentId, string DepartmentName, string Role);
public sealed record StaffLabRoleSummary(Guid LabId, string LabName, string Role);
public sealed record StaffUserResponse(
    Guid Id,
    string Email,
    string FullName,
    bool IsSuperAdmin,
    bool IsActive,
    IReadOnlyList<StaffDepartmentRoleSummary> DepartmentRoles,
    IReadOnlyList<StaffLabRoleSummary> LabRoles,
    bool IsAdmin = false);

public static class PermissionEndpoints
{
    public static void MapPermissionEndpoints(this WebApplication app)
    {
        app.MapGet("/api/staff", ListStaffUsersAsync)
            .RequireAuthorization()
            .WithName("ListStaffUsers");
        app.MapPost("/api/staff", CreateStaffUserAsync)
            .RequireAuthorization()
            .WithName("CreateStaffUser");
        app.MapPut("/api/staff/{userId:guid}", UpdateStaffUserAsync)
            .RequireAuthorization()
            .WithName("UpdateStaffUser");
        app.MapGet("/api/labs/{labId:guid}/staff", ListLabStaffAsync)
            .RequireAuthorization()
            .WithName("ListLabStaff");
        app.MapPut("/api/labs/{labId:guid}/staff/{userId:guid}", PutLabStaffAsync)
            .RequireAuthorization()
            .WithName("UpsertLabStaff");
        app.MapDelete("/api/labs/{labId:guid}/staff/{userId:guid}", DeleteLabStaffAsync)
            .RequireAuthorization()
            .WithName("DeleteLabStaff");
        app.MapPut("/api/labs/{labId:guid}/staff/{userId:guid}/absence", SetInchargeAbsenceAsync)
            .RequireAuthorization()
            .WithName("SetInchargeAbsence");
    }

    private static async Task<IResult> ListStaffUsersAsync(
        ICurrentUser currentUser,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (currentUser.IsStudent)
        {
            return TypedResults.Forbid();
        }

        var caller = await db.StaffUsers.AsNoTracking()
            .Where(staff => staff.Id == currentUser.UserId && staff.IsActive)
            .Select(staff => new { staff.IsSuperAdmin })
            .SingleOrDefaultAsync(cancellationToken);
        if (caller is null)
        {
            return TypedResults.Forbid();
        }

        var canManageStaff = caller.IsSuperAdmin ||
            await db.StaffDepartmentRoles.AsNoTracking().AnyAsync(
                role => role.UserId == currentUser.UserId && role.Role == DepartmentRole.DepartmentHead,
                cancellationToken) ||
            await db.StaffLabRoles.AsNoTracking().AnyAsync(
                role => role.UserId == currentUser.UserId && role.Role == LabRole.LabIncharge,
                cancellationToken);
        if (!canManageStaff)
        {
            return TypedResults.Forbid();
        }

        var users = await db.StaffUsers.AsNoTracking()
            .OrderBy(staff => staff.FullName)
            .ThenBy(staff => staff.Email)
            .ToListAsync(cancellationToken);

        var deptRoles = await (
            from role in db.StaffDepartmentRoles.AsNoTracking()
            join dept in db.Departments.AsNoTracking() on role.DepartmentId equals dept.Id
            select new { role.UserId, role.DepartmentId, dept.Name, Role = role.Role.ToString() })
            .ToListAsync(cancellationToken);
        var labRoles = await (
            from role in db.StaffLabRoles.AsNoTracking()
            join lab in db.Labs.AsNoTracking() on role.LabId equals lab.Id
            select new { role.UserId, role.LabId, lab.Name, Role = role.Role.ToString() })
            .ToListAsync(cancellationToken);

        var deptByUser = deptRoles.GroupBy(x => x.UserId).ToDictionary(
            g => g.Key,
            g => (IReadOnlyList<StaffDepartmentRoleSummary>)g.Select(x =>
                new StaffDepartmentRoleSummary(x.DepartmentId, x.Name, x.Role)).ToList());
        var labByUser = labRoles.GroupBy(x => x.UserId).ToDictionary(
            g => g.Key,
            g => (IReadOnlyList<StaffLabRoleSummary>)g.Select(x =>
                new StaffLabRoleSummary(x.LabId, x.Name, x.Role)).ToList());

        var result = users.Select(staff => new StaffUserResponse(
            staff.Id,
            staff.Email,
            staff.FullName,
            staff.IsSuperAdmin,
            staff.IsActive,
            deptByUser.GetValueOrDefault(staff.Id, []),
            labByUser.GetValueOrDefault(staff.Id, []),
            staff.IsAdmin)).ToList();

        return TypedResults.Ok<IReadOnlyList<StaffUserResponse>>(result);
    }

    private static async Task<IResult> CreateStaffUserAsync(
        CreateStaffUserRequest request,
        ICurrentUser currentUser,
        AppDbContext db,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (currentUser.IsStudent || !await db.StaffUsers.AsNoTracking()
                .AnyAsync(staff => staff.Id == currentUser.UserId && staff.IsActive && staff.IsSuperAdmin, cancellationToken))
        {
            return TypedResults.Forbid();
        }

        if (string.IsNullOrWhiteSpace(request.FullName) || !TryNormalizeChitkaraEmail(request.Email, out var normalizedEmail))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "invalid_staff_user",
                detail: "A full name and a valid @chitkara.edu.in email address are required.");
        }

        if (await db.StaffUsers.AsNoTracking().AnyAsync(staff => staff.Email == normalizedEmail, cancellationToken))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "duplicate_email",
                detail: "A staff user with this email already exists.");
        }

        var now = DateTime.UtcNow;
        var staffUser = new StaffUser
        {
            Email = normalizedEmail,
            FullName = request.FullName.Trim(),
            IsSuperAdmin = request.IsSuperAdmin,
            IsAdmin = request.IsAdmin,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        };
        db.StaffUsers.Add(staffUser);
        db.AdminAuditLog.Add(new AdminAuditLogEntry
        {
            ActorId = currentUser.UserId,
            Action = "StaffProvisioned",
            Entity = "staff_users",
            EntityId = staffUser.Id,
            After = JsonSerializer.SerializeToDocument(new
            {
                staffUser.Email,
                staffUser.FullName,
                staffUser.IsSuperAdmin,
                staffUser.IsAdmin,
                staffUser.IsActive
            }),
            ClientIp = httpContext.Connection.RemoteIpAddress
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "duplicate_email",
                detail: "A staff user with this email already exists.");
        }

        return TypedResults.Created($"/api/staff/{staffUser.Id}",
            new StaffUserResponse(staffUser.Id, staffUser.Email, staffUser.FullName, staffUser.IsSuperAdmin, staffUser.IsActive, [], [], staffUser.IsAdmin));
    }

    private static async Task<IResult> UpdateStaffUserAsync(
        Guid userId,
        UpdateStaffUserRequest request,
        ICurrentUser currentUser,
        AppDbContext db,
        PermissionCache permissionCache,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (currentUser.IsStudent || !await db.StaffUsers.AsNoTracking()
                .AnyAsync(staff => staff.Id == currentUser.UserId && staff.IsActive && staff.IsSuperAdmin, cancellationToken))
        {
            return TypedResults.Forbid();
        }

        if (string.IsNullOrWhiteSpace(request.FullName))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "invalid_staff_user",
                detail: "Full name is required.");
        }

        var staffUser = await db.StaffUsers
            .FromSqlInterpolated($"SELECT * FROM staff_users WHERE id = {userId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (staffUser is null)
        {
            return TypedResults.NotFound();
        }

        var removesSuperAdminCapability = staffUser.IsActive && staffUser.IsSuperAdmin &&
            (!request.IsActive || !request.IsSuperAdmin);
        if (removesSuperAdminCapability)
        {
            var otherActiveSuperAdmins = await db.StaffUsers
                .FromSqlInterpolated($"SELECT * FROM staff_users WHERE is_super_admin = true AND is_active = true FOR UPDATE")
                .Where(other => other.Id != userId)
                .CountAsync(cancellationToken);
            if (otherActiveSuperAdmins == 0)
            {
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "last_superadmin",
                    detail: "Cannot deactivate or demote the last active SuperAdmin.");
            }
        }

        var before = JsonSerializer.SerializeToDocument(new
        {
            staffUser.FullName,
            staffUser.IsSuperAdmin,
            staffUser.IsAdmin,
            staffUser.IsActive
        });

        staffUser.FullName = request.FullName.Trim();
        staffUser.IsSuperAdmin = request.IsSuperAdmin;
        staffUser.IsAdmin = request.IsAdmin ?? staffUser.IsAdmin;
        staffUser.IsActive = request.IsActive;
        staffUser.UpdatedAt = DateTime.UtcNow;

        var after = JsonSerializer.SerializeToDocument(new
        {
            staffUser.FullName,
            staffUser.IsSuperAdmin,
            staffUser.IsAdmin,
            staffUser.IsActive
        });

        db.AdminAuditLog.Add(new AdminAuditLogEntry
        {
            ActorId = currentUser.UserId,
            Action = "StaffUpdated",
            Entity = "staff_users",
            EntityId = staffUser.Id,
            Before = before,
            After = after,
            ClientIp = httpContext.Connection.RemoteIpAddress
        });

        await db.SaveChangesAsync(cancellationToken);
        permissionCache.InvalidateUser(userId);

        var deptRoles = await (
            from role in db.StaffDepartmentRoles.AsNoTracking()
            join dept in db.Departments.AsNoTracking() on role.DepartmentId equals dept.Id
            where role.UserId == userId
            select new StaffDepartmentRoleSummary(role.DepartmentId, dept.Name, role.Role.ToString()))
            .ToListAsync(cancellationToken);
        var labRoles = await (
            from role in db.StaffLabRoles.AsNoTracking()
            join lab in db.Labs.AsNoTracking() on role.LabId equals lab.Id
            where role.UserId == userId
            select new StaffLabRoleSummary(role.LabId, lab.Name, role.Role.ToString()))
            .ToListAsync(cancellationToken);

        return TypedResults.Ok(new StaffUserResponse(
            staffUser.Id,
            staffUser.Email,
            staffUser.FullName,
            staffUser.IsSuperAdmin,
            staffUser.IsActive,
            deptRoles,
            labRoles,
            staffUser.IsAdmin));
    }

    private static async Task<IResult> ListLabStaffAsync(
        Guid labId,
        ICurrentUser currentUser,
        IPermissionService permissions,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (currentUser.IsStudent || !await db.StaffUsers.AsNoTracking()
                .AnyAsync(staff => staff.Id == currentUser.UserId && staff.IsActive, cancellationToken))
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

        var assignments = await (
            from role in db.StaffLabRoles.AsNoTracking()
            join user in db.StaffUsers.AsNoTracking() on role.UserId equals user.Id
            where role.LabId == labId
            orderby role.Role, user.FullName
            select new { role, user })
            .ToListAsync(cancellationToken);

        var overrides = await db.StaffPermissionOverrides.AsNoTracking()
            .Where(o => o.LabId == labId)
            .OrderBy(o => o.Permission)
            .ToListAsync(cancellationToken);
        var overridesByUser = overrides
            .GroupBy(o => o.UserId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<PermissionOverrideDto>)g.Select(o =>
                    new PermissionOverrideDto(o.Permission, o.Effect == PermissionEffect.Grant ? "grant" : "deny")).ToList());

        var result = assignments.Select(entry => new LabStaffMemberResponse(
            entry.user.Id,
            entry.user.Email,
            entry.user.FullName,
            entry.user.IsActive,
            entry.role.Role.ToString(),
            entry.role.AbsentUntil is DateTime absent ? DateTime.SpecifyKind(absent, DateTimeKind.Utc) : null,
            overridesByUser.GetValueOrDefault(entry.user.Id, []))).ToList();

        return TypedResults.Ok<IReadOnlyList<LabStaffMemberResponse>>(result);
    }

    private static async Task<IResult> PutLabStaffAsync(
        Guid labId,
        Guid userId,
        UpdateLabStaffRequest request,
        ICurrentUser currentUser,
        LabGuard guard,
        IPermissionService permissions,
        PermissionCache permissionCache,
        AppDbContext db,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (currentUser.IsStudent)
        {
            return TypedResults.Forbid();
        }

        var actor = await db.StaffUsers.AsNoTracking()
            .Where(staff => staff.Id == currentUser.UserId && staff.IsActive)
            .Select(staff => new { staff.IsSuperAdmin })
            .SingleOrDefaultAsync(cancellationToken);
        if (actor is null)
        {
            return TypedResults.Forbid();
        }

        var lab = await db.Labs
            .FromSqlInterpolated($"SELECT * FROM labs WHERE id = {labId} FOR SHARE")
            .AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken);
        if (lab is null)
        {
            return TypedResults.NotFound();
        }

        await guard.RequireAsync(labId, Perm.StaffManage, cancellationToken);

        if (userId == currentUser.UserId)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "self_modification_forbidden",
                detail: "You cannot change your own role or permission overrides.");
        }

        if (lab.Status != LabStatus.Active)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "lab_archived",
                detail: "Staff assignments cannot be changed on an archived laboratory.");
        }

        if (string.IsNullOrWhiteSpace(request.Role) ||
            !Enum.TryParse<LabRole>(request.Role.Trim(), ignoreCase: true, out var newRole) ||
            !Enum.GetNames<LabRole>().Contains(request.Role.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "invalid_role",
                detail: "Role must be LabIncharge, LabInstructor, or LabAttendant.");
        }

        var targetUser = await db.StaffUsers.AsNoTracking()
            .SingleOrDefaultAsync(staff => staff.Id == userId, cancellationToken);
        if (targetUser is null)
        {
            return TypedResults.NotFound();
        }
        if (!targetUser.IsActive)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "staff_inactive",
                detail: "Inactive staff users cannot be assigned to a laboratory.");
        }

        var existingRole = await db.StaffLabRoles
            .FromSqlInterpolated($"SELECT * FROM staff_lab_roles WHERE user_id = {userId} AND lab_id = {labId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        var existingOverrides = await db.StaffPermissionOverrides
            .Where(o => o.UserId == userId && o.LabId == labId)
            .OrderBy(o => o.Permission)
            .ToListAsync(cancellationToken);

        var isDepartmentHead = await db.StaffDepartmentRoles.AsNoTracking()
            .AnyAsync(role =>
                role.UserId == currentUser.UserId &&
                role.DepartmentId == lab.DepartmentId &&
                role.Role == DepartmentRole.DepartmentHead,
                cancellationToken);
        var canManageIncharge = actor.IsSuperAdmin || isDepartmentHead;
        if ((newRole == LabRole.LabIncharge || existingRole?.Role == LabRole.LabIncharge) && !canManageIncharge)
        {
            return TypedResults.Forbid();
        }

        var overrideInputs = request.Overrides ?? [];
        var parsedOverrides = new List<(Perm Perm, string Key, PermissionEffect Effect)>();
        var seenPermissions = new HashSet<Perm>();
        foreach (var item in overrideInputs)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Permission) || string.IsNullOrWhiteSpace(item.Effect))
            {
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "invalid_override",
                    detail: "Each override requires a permission and effect.");
            }

            var permissionKey = item.Permission.Trim();
            if (!PermissionCatalog.TryParseKey(permissionKey, out var perm))
            {
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "invalid_permission",
                    detail: $"Unknown permission '{permissionKey}'.");
            }

            if (!seenPermissions.Add(perm))
            {
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "duplicate_permission_override",
                    detail: $"Permission '{permissionKey}' appears more than once.");
            }

            PermissionEffect effect;
            if (string.Equals(item.Effect.Trim(), "grant", StringComparison.OrdinalIgnoreCase))
            {
                effect = PermissionEffect.Grant;
            }
            else if (string.Equals(item.Effect.Trim(), "deny", StringComparison.OrdinalIgnoreCase))
            {
                effect = PermissionEffect.Deny;
            }
            else
            {
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "invalid_override_effect",
                    detail: "Override effect must be 'grant' or 'deny'.");
            }

            if (effect == PermissionEffect.Grant)
            {
                if (!PermissionCatalog.IsGrantable(newRole, perm))
                {
                    return TypedResults.Problem(
                        statusCode: StatusCodes.Status400BadRequest,
                        title: "non_grantable_permission",
                        detail: $"Permission '{permissionKey}' cannot be granted to role '{newRole}'.");
                }

                if (!actor.IsSuperAdmin && !await permissions.HasAsync(currentUser.UserId, labId, perm, cancellationToken))
                {
                    return TypedResults.Forbid();
                }
            }

            parsedOverrides.Add((perm, perm.Key(), effect));
        }

        var before = JsonSerializer.SerializeToDocument(new
        {
            labId,
            userId,
            role = existingRole?.Role.ToString(),
            overrides = existingOverrides.Select(o => new
            {
                permission = o.Permission,
                effect = o.Effect == PermissionEffect.Grant ? "grant" : "deny"
            }).ToArray()
        });

        DateTime? absentUntil = existingRole?.AbsentUntil;
        if (existingRole is null)
        {
            existingRole = new StaffLabRole { UserId = userId, LabId = labId, Role = newRole };
            db.StaffLabRoles.Add(existingRole);
        }
        else
        {
            existingRole.Role = newRole;
            if (newRole != LabRole.LabIncharge)
            {
                existingRole.AbsentUntil = null;
                absentUntil = null;
            }
        }

        if (existingOverrides.Count > 0)
        {
            db.StaffPermissionOverrides.RemoveRange(existingOverrides);
        }

        var now = DateTime.UtcNow;
        var newOverrideEntities = parsedOverrides
            .OrderBy(o => o.Key, StringComparer.Ordinal)
            .Select(o => new StaffPermissionOverride
            {
                UserId = userId,
                LabId = labId,
                Permission = o.Key,
                Effect = o.Effect,
                SetBy = currentUser.UserId,
                SetAt = now
            })
            .ToList();
        if (newOverrideEntities.Count > 0)
        {
            db.StaffPermissionOverrides.AddRange(newOverrideEntities);
        }

        var after = JsonSerializer.SerializeToDocument(new
        {
            labId,
            userId,
            role = newRole.ToString(),
            overrides = newOverrideEntities.Select(o => new
            {
                permission = o.Permission,
                effect = o.Effect == PermissionEffect.Grant ? "grant" : "deny"
            }).ToArray()
        });

        db.AdminAuditLog.Add(new AdminAuditLogEntry
        {
            ActorId = currentUser.UserId,
            Action = "LabStaffUpdated",
            Entity = "staff_lab_roles",
            EntityId = userId,
            Before = before,
            After = after,
            ClientIp = httpContext.Connection.RemoteIpAddress
        });

        await db.SaveChangesAsync(cancellationToken);
        permissionCache.InvalidateUser(userId);

        return TypedResults.Ok(new LabStaffMemberResponse(
            targetUser.Id,
            targetUser.Email,
            targetUser.FullName,
            targetUser.IsActive,
            newRole.ToString(),
            absentUntil is DateTime absent ? DateTime.SpecifyKind(absent, DateTimeKind.Utc) : null,
            newOverrideEntities.Select(o => new PermissionOverrideDto(
                o.Permission, o.Effect == PermissionEffect.Grant ? "grant" : "deny")).ToList()));
    }

    private static async Task<IResult> DeleteLabStaffAsync(
        Guid labId,
        Guid userId,
        ICurrentUser currentUser,
        LabGuard guard,
        PermissionCache permissionCache,
        AppDbContext db,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (currentUser.IsStudent)
        {
            return TypedResults.Forbid();
        }

        var actor = await db.StaffUsers.AsNoTracking()
            .Where(staff => staff.Id == currentUser.UserId && staff.IsActive)
            .Select(staff => new { staff.IsSuperAdmin })
            .SingleOrDefaultAsync(cancellationToken);
        if (actor is null)
        {
            return TypedResults.Forbid();
        }

        var lab = await db.Labs
            .FromSqlInterpolated($"SELECT * FROM labs WHERE id = {labId} FOR SHARE")
            .AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken);
        if (lab is null)
        {
            return TypedResults.NotFound();
        }

        await guard.RequireAsync(labId, Perm.StaffManage, cancellationToken);

        if (userId == currentUser.UserId)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "self_modification_forbidden",
                detail: "You cannot remove your own lab assignment.");
        }

        if (lab.Status != LabStatus.Active)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "lab_archived",
                detail: "Staff assignments cannot be removed from an archived laboratory.");
        }

        var existingRole = await db.StaffLabRoles
            .FromSqlInterpolated($"SELECT * FROM staff_lab_roles WHERE user_id = {userId} AND lab_id = {labId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (existingRole is null)
        {
            return TypedResults.NotFound();
        }

        var isDepartmentHead = await db.StaffDepartmentRoles.AsNoTracking()
            .AnyAsync(role =>
                role.UserId == currentUser.UserId &&
                role.DepartmentId == lab.DepartmentId &&
                role.Role == DepartmentRole.DepartmentHead,
                cancellationToken);
        if (existingRole.Role == LabRole.LabIncharge && !actor.IsSuperAdmin && !isDepartmentHead)
        {
            return TypedResults.Forbid();
        }

        var existingOverrides = await db.StaffPermissionOverrides
            .Where(o => o.UserId == userId && o.LabId == labId)
            .OrderBy(o => o.Permission)
            .ToListAsync(cancellationToken);

        var before = JsonSerializer.SerializeToDocument(new
        {
            labId,
            userId,
            role = existingRole.Role.ToString(),
            overrides = existingOverrides.Select(o => new
            {
                permission = o.Permission,
                effect = o.Effect == PermissionEffect.Grant ? "grant" : "deny"
            }).ToArray()
        });

        if (existingOverrides.Count > 0)
        {
            db.StaffPermissionOverrides.RemoveRange(existingOverrides);
        }
        db.StaffLabRoles.Remove(existingRole);
        db.AdminAuditLog.Add(new AdminAuditLogEntry
        {
            ActorId = currentUser.UserId,
            Action = "LabStaffRemoved",
            Entity = "staff_lab_roles",
            EntityId = userId,
            Before = before,
            After = null,
            ClientIp = httpContext.Connection.RemoteIpAddress
        });

        await db.SaveChangesAsync(cancellationToken);
        permissionCache.InvalidateUser(userId);
        return TypedResults.NoContent();
    }

    private static bool TryNormalizeChitkaraEmail(string? rawEmail, out string normalizedEmail)
    {
        normalizedEmail = string.Empty;
        if (string.IsNullOrWhiteSpace(rawEmail))
        {
            return false;
        }

        var trimmed = rawEmail.Trim();
        try
        {
            var address = new MailAddress(trimmed);
            if (!string.Equals(address.Address, trimmed, StringComparison.OrdinalIgnoreCase) ||
                !address.Address.EndsWith("@chitkara.edu.in", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var atIndex = address.Address.LastIndexOf('@');
            if (atIndex <= 0)
            {
                return false;
            }

            normalizedEmail = $"{address.Address[..atIndex]}@chitkara.edu.in";
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static async Task<IResult> SetInchargeAbsenceAsync(
        Guid labId,
        Guid userId,
        SetInchargeAbsenceRequest request,
        ICurrentUser currentUser,
        AppDbContext db,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (currentUser.IsStudent)
        {
            return TypedResults.Forbid();
        }

        var target = await (
            from role in db.StaffLabRoles
            join lab in db.Labs on role.LabId equals lab.Id
            where role.UserId == userId && role.LabId == labId && role.Role == LabRole.LabIncharge
            select new { Role = role, lab.DepartmentId }).SingleOrDefaultAsync(cancellationToken);
        if (target is null)
        {
            return TypedResults.NotFound();
        }

        var actor = await db.StaffUsers.AsNoTracking()
            .Where(staff => staff.Id == currentUser.UserId && staff.IsActive)
            .Select(staff => new { staff.IsSuperAdmin })
            .SingleOrDefaultAsync(cancellationToken);
        if (actor is null)
        {
            return TypedResults.Forbid();
        }

        var isDepartmentHead = await db.StaffDepartmentRoles.AsNoTracking()
            .AnyAsync(role =>
                role.UserId == currentUser.UserId &&
                role.DepartmentId == target.DepartmentId &&
                role.Role == DepartmentRole.DepartmentHead,
                cancellationToken);
        if (!actor.IsSuperAdmin && currentUser.UserId != userId && !isDepartmentHead)
        {
            return TypedResults.Forbid();
        }

        DateTime? absentUntil = null;
        if (request.Until is { } until)
        {
            var now = DateTimeOffset.UtcNow;
            if (until <= now || until > now.AddDays(60))
            {
                return TypedResults.BadRequest(new { title = "Absence must be in the future and no more than 60 days ahead." });
            }

            absentUntil = until.UtcDateTime;
        }

        var previousUntil = target.Role.AbsentUntil;
        if (previousUntil == absentUntil)
        {
            return TypedResults.NoContent();
        }

        target.Role.AbsentUntil = absentUntil;
        db.AdminAuditLog.Add(new AdminAuditLogEntry
        {
            ActorId = currentUser.UserId,
            Action = "InchargeAbsenceChanged",
            Entity = "staff_lab_roles",
            EntityId = userId,
            Before = JsonSerializer.SerializeToDocument(new { labId, userId, absentUntil = previousUntil }),
            After = JsonSerializer.SerializeToDocument(new { labId, userId, absentUntil }),
            ClientIp = httpContext.Connection.RemoteIpAddress
        });
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }
}
