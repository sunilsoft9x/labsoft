using System.Security.Claims;
using LabSoft.Application.Authorization;

namespace LabSoft.WebApi.Authorization;

public sealed class CurrentUser(IHttpContextAccessor httpContextAccessor) : ICurrentUser
{
    private ClaimsPrincipal Principal => httpContextAccessor.HttpContext?.User
        ?? throw new InvalidOperationException("The current request has no authenticated principal.");

    public Guid UserId
    {
        get
        {
            var value = Principal.FindFirstValue("sub") ?? Principal.FindFirstValue(ClaimTypes.NameIdentifier);
            return Guid.TryParse(value, out var userId)
                ? userId
                : throw new InvalidOperationException("The authenticated principal has no valid user id.");
        }
    }

    public bool IsStudent => string.Equals(Principal.FindFirstValue("kind"), "student", StringComparison.Ordinal);
}
