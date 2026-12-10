using System.Collections.Concurrent;
using LabSoft.Application.Authorization;

namespace LabSoft.Infrastructure.Authorization;

public sealed class PermissionCache
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);
    private readonly ConcurrentDictionary<(Guid UserId, Guid LabId, Guid? DepartmentId), CacheEntry> entries = new();

    public async Task<IReadOnlyDictionary<Perm, PermissionMode>> GetAsync(
        Guid userId,
        Guid labId,
        Guid? departmentId,
        Func<Task<IReadOnlyDictionary<Perm, PermissionMode>>> loadAsync)
    {
        var key = (userId, labId, departmentId);
        var now = DateTimeOffset.UtcNow;
        if (entries.TryGetValue(key, out var cached) && cached.ExpiresAt > now)
        {
            return cached.Permissions;
        }

        var expiresAt = now + Lifetime;
        var permissions = await loadAsync();
        if (expiresAt > DateTimeOffset.UtcNow)
        {
            entries[key] = new CacheEntry(permissions, expiresAt);
        }

        return permissions;
    }

    public void InvalidateUser(Guid userId)
    {
        foreach (var key in entries.Keys)
        {
            if (key.UserId == userId)
            {
                entries.TryRemove(key, out _);
            }
        }
    }

    private sealed record CacheEntry(
        IReadOnlyDictionary<Perm, PermissionMode> Permissions,
        DateTimeOffset ExpiresAt);
}
