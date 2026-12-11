using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace LabSoft.WebApi.Cloudflare;

public sealed class CloudflareAccessOptions
{
    public const string Section = "CloudflareAccess";

    /// <summary>https://&lt;team&gt;.cloudflareaccess.com (Zero Trust → Settings → Custom pages / team domain).</summary>
    public string? TeamDomain { get; set; }

    /// <summary>Application Audience (AUD) tag of the LabSoft Access application.</summary>
    public string? Audience { get; set; }

    /// <summary>
    /// True when the stack is tunnel-only (the default): any request that did not come through the tunnel
    /// listener is refused, except the container health probes. False when the optional LAN listener is on.
    /// </summary>
    public bool RequireTunnel { get; set; }

    /// <summary>
    /// True (the default) to require a valid Cloudflare Access token on tunnel requests to non-bypassed paths.
    /// False only for the interim period before the IT department has set up the Access application: the
    /// tunnel-only rule, the mobile-path rules and LabSoft's own sign-in and authorisation still apply, but
    /// staff pages are then protected by LabSoft's Google sign-in alone. Tunnel responses on non-bypassed paths then
    /// carry <c>X-LabSoft-Access-Check: off</c> and the API logs a warning at startup. See docs/runbook.md.
    /// </summary>
    public bool AccessCheckOn => enforce;

    private bool enforce = true;

    /// <summary>
    /// Fail safe: only an explicit "false" turns the Access check off. A missing, empty or mistyped value keeps
    /// it on, and none of them stops the API from starting. So it is read here rather than by the configuration
    /// binder, which is also why the property is not named Enforce.
    /// </summary>
    public void ReadEnforce(IConfiguration section) =>
        enforce = !string.Equals(section["Enforce"]?.Trim(), "false", StringComparison.OrdinalIgnoreCase);

    public bool IsConfigured => Issuer is not null && !string.IsNullOrWhiteSpace(Audience);

    /// <summary>The normalised issuer, or null when TeamDomain is missing or not a cloudflareaccess.com URL.</summary>
    public string? Issuer =>
        Uri.TryCreate(TeamDomain?.Trim().TrimEnd('/'), UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && uri.AbsolutePath == "/" && string.IsNullOrEmpty(uri.Query) &&
        uri.Host.EndsWith(".cloudflareaccess.com", StringComparison.OrdinalIgnoreCase)
            ? $"https://{uri.Host.ToLowerInvariant()}"
            : null;

    public string CertsUrl => $"{Issuer}/cdn-cgi/access/certs";
}

/// <summary>
/// Origin check for the Cloudflare Tunnel (Spec 7.2, Guide 4.1). nginx's tunnel listener marks requests
/// with X-LabSoft-Via: tunnel (the optional LAN listener strips it). For such a request on any path that
/// is not in the shared bypass list, a valid Cf-Access-Jwt-Assertion is required (RS256, team issuer,
/// application AUD, not expired), and its email must match the signed-in LabSoft user. Otherwise 403.
/// </summary>
public sealed class CloudflareAccessMiddleware(RequestDelegate next, CloudflareAccessOptions options,
    AccessBypassList bypass, ICloudflareAccessKeys keys, TimeProvider clock, ILogger<CloudflareAccessMiddleware> logger)
{
    public const string ViaHeader = "X-LabSoft-Via";
    public const string AssertionHeader = "Cf-Access-Jwt-Assertion";
    public const string ClientHeader = "X-LabSoft-Client";
    public const string AccessCheckHeader = "X-LabSoft-Access-Check";
    private readonly JsonWebTokenHandler handler = new() { MapInboundClaims = false };

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;
        var viaTunnel = string.Equals(context.Request.Headers[ViaHeader].ToString(), "tunnel", StringComparison.Ordinal);

        if (!viaTunnel)
        {
            // Container health probes and the backup service's status report (which proves itself with the
            // backup_host_token Docker secret) call the API directly; everything else must come through nginx.
            var backupStatusReport = HttpMethods.IsPost(context.Request.Method) &&
                path.Equals("/api/admin/backup-status", StringComparison.Ordinal);
            if (options.RequireTunnel && !path.StartsWithSegments("/health") && !backupStatusReport)
            {
                await Deny(context, "Requests must arrive through the Cloudflare Tunnel.");
                return;
            }

            await next(context);
            return;
        }

        // Android app path (/m/api/* in Cloudflare, bypassing Access; nginx rewrites it to /api/* and sets
        // X-LabSoft-Client: mobile). Only the app's own staff Bearer tokens are accepted there, never the web
        // session cookie, so the bypass cannot be used to reach staff APIs with a browser session.
        if (string.Equals(context.Request.Headers[ClientHeader].ToString(), "mobile", StringComparison.Ordinal))
        {
            var signIn = bypass.MobileSignInPaths.Contains(path.Value ?? "", StringComparer.Ordinal);
            var bearer = context.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);
            // With a Bearer header the policy scheme authenticates through the mobile JWT handler only.
            var mobileUser = context.User.Identity?.IsAuthenticated == true &&
                             string.Equals(context.User.FindFirstValue("kind"), "staff", StringComparison.Ordinal);
            if (path.StartsWithSegments("/api") && !signIn && bearer && context.User.Identity?.IsAuthenticated != true)
            {
                // An expired (or otherwise invalid) mobile access token must answer 401, not 403: the app
                // refreshes its 15-minute token on 401 and retries once. Nothing is let through.
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
                await context.Response.WriteAsJsonAsync(new { title = "The access token is invalid or has expired." });
                return;
            }

            if (!path.StartsWithSegments("/api") || (!signIn && !(bearer && mobileUser)))
            {
                await Deny(context, "The mobile path accepts only LabSoft mobile tokens (Cloudflare Access bypass).");
                return;
            }

            await next(context);
            return;
        }

        if (bypass.IsBypassed(path))
        {
            await next(context);
            return;
        }

        if (!options.AccessCheckOn)
        {
            // Interim mode (CloudflareAccess:Enforce=false): no Access token is checked, so the request goes on
            // to LabSoft's own sign-in and authorisation. The header makes the mode visible from outside.
            context.Response.Headers[AccessCheckHeader] = "off";
            await next(context);
            return;
        }

        var assertion = context.Request.Headers[AssertionHeader].ToString();
        if (string.IsNullOrWhiteSpace(assertion))
        {
            await Deny(context, "Cloudflare Access token missing.");
            return;
        }

        if (!options.IsConfigured)
        {
            logger.LogError("CloudflareAccess:TeamDomain and CloudflareAccess:Audience must be set; refusing tunnel request.");
            await Deny(context, "Cloudflare Access is not configured.");
            return;
        }

        var accessEmail = await ValidateAsync(assertion, context.RequestAborted);
        if (accessEmail is null)
        {
            await Deny(context, "Cloudflare Access token invalid.");
            return;
        }

        if (context.User.Identity?.IsAuthenticated == true)
        {
            var userEmail = context.User.FindFirstValue("email");
            if (!string.Equals(userEmail, accessEmail, StringComparison.OrdinalIgnoreCase))
            {
                logger.LogWarning("Cloudflare Access identity does not match the LabSoft user.");
                await Deny(context, "Cloudflare Access identity does not match the signed-in user.");
                return;
            }
        }

        await next(context);
    }

    private async Task<string?> ValidateAsync(string assertion, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var signingKeys = await keys.GetKeysAsync(refresh: attempt > 0, cancellationToken);
            if (signingKeys.Count == 0)
            {
                continue;
            }

            var result = await handler.ValidateTokenAsync(assertion, new TokenValidationParameters
            {
                ValidIssuer = options.Issuer,
                ValidAudience = options.Audience,
                IssuerSigningKeys = signingKeys,
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                RequireSignedTokens = true,
                RequireExpirationTime = true,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromSeconds(30),
                LifetimeValidator = (notBefore, expires, _, _) =>
                {
                    var now = clock.GetUtcNow().UtcDateTime;
                    return expires is { } exp && exp > now.AddSeconds(-30) &&
                           (notBefore is not { } nbf || nbf <= now.AddSeconds(30));
                }
            });

            if (result.IsValid)
            {
                var email = result.ClaimsIdentity.FindFirst("email")?.Value;
                return string.IsNullOrWhiteSpace(email) ? null : email; // service tokens carry no email
            }

            // Unknown kid: keys may have rotated; refetch once.
            if (result.Exception is not SecurityTokenSignatureKeyNotFoundException)
            {
                return null;
            }
        }

        return null;
    }

    private static Task Deny(HttpContext context, string title)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.Headers.CacheControl = "no-store";
        return context.Response.WriteAsJsonAsync(new { title });
    }
}

public static class CloudflareAccessSetup
{
    public static IServiceCollection AddCloudflareAccess(this IServiceCollection services)
    {
        services.AddHttpClient(nameof(CloudflareAccessKeys));
        services.AddSingleton(sp =>
        {
            var options = new CloudflareAccessOptions();
            var section = sp.GetRequiredService<IConfiguration>().GetSection(CloudflareAccessOptions.Section);
            section.Bind(options);
            options.ReadEnforce(section);
            return options;
        });
        services.AddSingleton(_ => AccessBypassList.LoadEmbedded());
        services.AddSingleton<ICloudflareAccessKeys, CloudflareAccessKeys>();
        return services;
    }
}
