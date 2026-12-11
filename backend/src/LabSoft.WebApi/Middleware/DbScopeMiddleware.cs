using System.Security.Claims;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Primitives;

namespace LabSoft.WebApi.Middleware;

public sealed class DbScopeMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(
        HttpContext context,
        AppDbContext db,
        TxRunner txRunner)
    {
        var cancellationToken = context.RequestAborted;
        var scope = await ResolveScopeAsync(context.User, db, cancellationToken);
        var commitOnUnauthorized =
            context.GetEndpoint()?.Metadata.GetMetadata<CommitOnUnauthorizedAttribute>() is not null;
        context.Request.EnableBuffering();
        var originalBody = context.Response.Body;

        var response = await txRunner.RunAsync(
            scope,
            async token =>
            {
                context.Request.Body.Position = 0;
                await using var body = new MemoryStream();
                context.Response.Body = body;
                context.Response.Clear();

                try
                {
                    await next(context);
                    return new BufferedResponse(
                        context.Response.StatusCode,
                        context.Response.Headers.ToDictionary(
                            header => header.Key,
                            header => new StringValues(header.Value.ToArray()),
                            StringComparer.OrdinalIgnoreCase),
                        body.ToArray());
                }
                finally
                {
                    context.Response.Body = originalBody;
                }
            },
            cancellationToken,
            shouldCommit: bufferedResponse =>
                bufferedResponse.StatusCode is >= StatusCodes.Status200OK and < StatusCodes.Status300MultipleChoices ||
                commitOnUnauthorized && bufferedResponse.StatusCode == StatusCodes.Status401Unauthorized);

        context.Response.Clear();
        context.Response.StatusCode = response.StatusCode;
        foreach (var header in response.Headers)
        {
            context.Response.Headers[header.Key] = header.Value;
        }

        context.Response.Body = originalBody;
        if (response.Body.Length > 0)
        {
            await originalBody.WriteAsync(response.Body, cancellationToken);
        }
    }

    private static async Task<DatabaseScope> ResolveScopeAsync(
        ClaimsPrincipal principal,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (principal.Identity?.IsAuthenticated != true)
        {
            return new DatabaseScope([], BypassRls: false);
        }

        var userIdClaim = principal.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? principal.FindFirstValue("sub");
        if (!Guid.TryParse(userIdClaim, out var userId))
        {
            throw new InvalidOperationException("The authenticated user must have a GUID identifier claim.");
        }

        var user = await db.StaffUsers
            .AsNoTracking()
            .Where(staff => staff.Id == userId && staff.IsActive)
            .Select(staff => new { staff.Id, staff.IsSuperAdmin })
            .SingleOrDefaultAsync(cancellationToken);
        if (user is null)
        {
            if (string.Equals(principal.FindFirstValue("kind"), "student", StringComparison.Ordinal) &&
                await db.Students.AsNoTracking().AnyAsync(
                    student => student.Id == userId && student.IsActive,
                    cancellationToken))
            {
                return new DatabaseScope([], BypassRls: false, StudentId: userId, UserId: userId);
            }

            return new DatabaseScope([], BypassRls: false);
        }

        if (user.IsSuperAdmin)
        {
            return new DatabaseScope([], BypassRls: true, UserId: userId);
        }

        var assignedLabs = await db.StaffLabRoles
            .AsNoTracking()
            .Where(role => role.UserId == userId)
            .Select(role => role.LabId)
            .ToListAsync(cancellationToken);
        var departmentIds = await db.StaffDepartmentRoles
            .AsNoTracking()
            .Where(role => role.UserId == userId && role.Role == DepartmentRole.DepartmentHead)
            .Select(role => role.DepartmentId)
            .ToListAsync(cancellationToken);
        var departmentLabs = await db.Labs
            .AsNoTracking()
            .Where(lab => departmentIds.Contains(lab.DepartmentId))
            .Select(lab => lab.Id)
            .ToListAsync(cancellationToken);

        return new DatabaseScope(assignedLabs.Concat(departmentLabs).Distinct().ToArray(), BypassRls: false, UserId: userId);
    }

    private sealed record BufferedResponse(int StatusCode, Dictionary<string, StringValues> Headers, byte[] Body);
}

internal sealed class CommitOnUnauthorizedAttribute : Attribute;
