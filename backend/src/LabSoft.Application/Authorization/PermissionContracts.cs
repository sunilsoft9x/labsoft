namespace LabSoft.Application.Authorization;

public interface ICurrentUser
{
    Guid UserId { get; }
    bool IsStudent { get; }
}

public interface IPermissionService
{
    Task<bool> HasAsync(Guid userId, Guid labId, Perm perm, CancellationToken cancellationToken = default);
    Task<PermissionDecision> DecideAsync(Guid userId, Guid labId, Perm perm, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Guid>> LabsAsync(Guid userId, CancellationToken cancellationToken = default);
}

public sealed class ForbiddenException() : Exception("The current user is not allowed to perform this action.");

public sealed class LabGuard(ICurrentUser currentUser, IPermissionService permissions)
{
    public async Task<bool> RequireAsync(
        Guid resourceLabId,
        Perm permission,
        CancellationToken cancellationToken = default)
    {
        if (currentUser.IsStudent)
        {
            throw new ForbiddenException();
        }

        var decision = await permissions.DecideAsync(
            currentUser.UserId,
            resourceLabId,
            permission,
            cancellationToken);
        if (!decision.Allowed)
        {
            throw new ForbiddenException();
        }

        return decision.IsFallback;
    }
}
