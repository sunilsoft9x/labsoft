using System.Globalization;
using System.Security.Claims;
using LabSoft.Infrastructure.Persistence;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.WebApi.Authentication;

/// <summary>Google ID token supplied by Google Identity Services.</summary>
public sealed record GoogleLoginRequest(string IdToken);

/// <summary>Request token for the X-CSRF-TOKEN header.</summary>
public sealed record AntiforgeryResponse(string RequestToken);

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this WebApplication app)
    {
        app.MapPost("/api/auth/google", SignInAsync)
            .RequireRateLimiting("auth")
            .WithName("GoogleSignIn");
        app.MapGet("/api/antiforgery", (HttpContext http, IAntiforgery antiforgery) =>
        {
            var tokens = antiforgery.GetAndStoreTokens(http);
            return TypedResults.Ok(new AntiforgeryResponse(tokens.RequestToken
                ?? throw new InvalidOperationException("Antiforgery request token was not generated.")));
        }).WithName("GetAntiforgeryToken");
        app.MapGet("/api/me", GetMeAsync).RequireAuthorization().WithName("GetMe");
        app.MapPost("/api/auth/logout", async Task<NoContent> (HttpContext http) =>
        {
            await http.SignOutAsync("web");
            return TypedResults.NoContent();
        }).RequireAuthorization().WithName("SignOut");
    }

    private static async Task<IResult> SignInAsync(
        GoogleLoginRequest request, IGoogleTokenValidator validator, IMeService meService,
        AppDbContext db, HttpContext http, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.IdToken))
        {
            return TypedResults.Unauthorized();
        }

        var identity = await validator.ValidateAsync(request.IdToken, cancellationToken);
        if (identity is null)
        {
            return TypedResults.Unauthorized();
        }

        var staff = await db.StaffUsers.AsNoTracking()
            .SingleOrDefaultAsync(u => u.Email == identity.Email && u.IsActive, cancellationToken);
        var student = staff is null
            ? await db.Students.AsNoTracking().SingleOrDefaultAsync(s => s.Email == identity.Email && s.IsActive, cancellationToken)
            : null;
        if (staff is null && student is null)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Not registered in LabSoft. Contact your lab.");
        }

        var id = staff?.Id ?? student!.Id;
        var kind = staff is null ? "student" : "staff";
        var bound = staff is not null
            ? await db.StaffUsers.Where(u => u.Id == id && u.IsActive && (u.GoogleSub == null || u.GoogleSub == identity.Subject))
                .ExecuteUpdateAsync(setters => setters.SetProperty(u => u.GoogleSub, identity.Subject), cancellationToken)
            : await db.Students.Where(s => s.Id == id && s.IsActive && (s.GoogleSub == null || s.GoogleSub == identity.Subject))
                .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.GoogleSub, identity.Subject), cancellationToken);
        if (bound != 1)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Account binding mismatch.");
        }

        var me = await meService.GetAsync(id, kind, cancellationToken);
        if (me is null)
        {
            return TypedResults.Forbid();
        }

        var now = DateTimeOffset.UtcNow;
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("sub", id.ToString()),
            new Claim("kind", kind),
            new Claim("email", identity.Email)
        ], "web"));
        var properties = new AuthenticationProperties { IssuedUtc = now, ExpiresUtc = now.AddHours(8) };
        properties.Items[PostgresTicketStore.AbsoluteExpiryKey] = now.AddHours(12).ToString("O", CultureInfo.InvariantCulture);
        await http.SignInAsync("web", principal, properties);
        return TypedResults.Ok(me);
    }

    private static async Task<IResult> GetMeAsync(
        ClaimsPrincipal principal, IMeService meService, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(principal.FindFirstValue("sub"), out var id))
        {
            return TypedResults.Unauthorized();
        }

        var me = await meService.GetAsync(id, principal.FindFirstValue("kind") ?? "", cancellationToken);
        return me is null ? TypedResults.Unauthorized() : TypedResults.Ok(me);
    }
}
