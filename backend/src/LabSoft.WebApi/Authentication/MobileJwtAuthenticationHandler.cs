using System.Security.Claims;
using System.Text.Encodings.Web;
using LabSoft.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;

namespace LabSoft.WebApi.Authentication;

public sealed class MobileJwtAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IConfiguration configuration,
    AppDbContext db,
    TimeProvider timeProvider)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var authorization = Request.Headers.Authorization.ToString();
        if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }

        var token = authorization["Bearer ".Length..].Trim();
        if (token.Length == 0)
        {
            return AuthenticateResult.Fail("Missing bearer token.");
        }

        var validation = await new JsonWebTokenHandler().ValidateTokenAsync(
            token,
            MobileJwtSettings.CreateValidationParameters(configuration, timeProvider));
        if (!validation.IsValid)
        {
            return AuthenticateResult.Fail("Invalid mobile access token.");
        }

        var identity = validation.ClaimsIdentity;
        var subject = identity.FindFirst("sub")?.Value;
        if (!Guid.TryParse(subject, out var staffId) ||
            !string.Equals(identity.FindFirst("kind")?.Value, "staff", StringComparison.Ordinal))
        {
            return AuthenticateResult.Fail("Invalid mobile access token claims.");
        }

        var isActive = await db.StaffUsers.AsNoTracking()
            .AnyAsync(user => user.Id == staffId && user.IsActive, Context.RequestAborted);
        if (!isActive)
        {
            return AuthenticateResult.Fail("The staff account is inactive.");
        }

        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }
}
