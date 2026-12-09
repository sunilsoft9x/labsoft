using System.Text.Json;
using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.WebApi.Authorization;

public sealed record SetInchargeAbsenceRequest(DateTimeOffset? Until);

public static class PermissionEndpoints
{
    public static void MapPermissionEndpoints(this WebApplication app)
    {
        app.MapPut("/api/labs/{labId:guid}/staff/{userId:guid}/absence", SetInchargeAbsenceAsync)
            .RequireAuthorization()
            .WithName("SetInchargeAbsence");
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
