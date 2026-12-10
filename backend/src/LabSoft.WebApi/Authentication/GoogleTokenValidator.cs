using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace LabSoft.WebApi.Authentication;

public sealed record GoogleIdentity(string Subject, string Email);

public interface IGoogleTokenValidator
{
    Task<GoogleIdentity?> ValidateAsync(string token, CancellationToken cancellationToken);
}

public sealed class GoogleTokenValidator(
    IConfiguration configuration,
    IConfigurationManager<OpenIdConnectConfiguration> discovery) : IGoogleTokenValidator
{
    /// <summary>
    /// Client IDs accepted as the token audience. compose.yaml always sets three slots (web, Android,
    /// iOS) and leaves unused ones empty, so blank entries are skipped rather than treated as an error.
    /// </summary>
    public static string[] ConfiguredAudiences(IConfiguration configuration)
    {
        var audiences = (configuration.GetSection("Google:ClientIds").Get<string?[]>() ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id!.Trim())
            .ToArray();
        return audiences.Length > 0
            ? audiences
            : throw new InvalidOperationException("Google:ClientIds must contain at least one client ID.");
    }

    public async Task<GoogleIdentity?> ValidateAsync(string token, CancellationToken cancellationToken)
    {
        var audiences = ConfiguredAudiences(configuration);
        var hostedDomain = configuration["Authentication:GoogleHostedDomain"] ?? "chitkara.edu.in";

        var metadata = await discovery.GetConfigurationAsync(cancellationToken);
        var handler = new JsonWebTokenHandler();
        var parameters = new TokenValidationParameters
        {
            ValidIssuers = ["accounts.google.com", "https://accounts.google.com"],
            ValidAudiences = audiences,
            IssuerSigningKeys = metadata.SigningKeys,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateIssuerSigningKey = true,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ClockSkew = TimeSpan.Zero
        };
        var result = await handler.ValidateTokenAsync(token, parameters);
        if (!result.IsValid && result.Exception is SecurityTokenSignatureKeyNotFoundException)
        {
            discovery.RequestRefresh();
            metadata = await discovery.GetConfigurationAsync(cancellationToken);
            parameters.IssuerSigningKeys = metadata.SigningKeys;
            result = await handler.ValidateTokenAsync(token, parameters);
        }

        if (!result.IsValid)
        {
            return null;
        }

        var claims = result.ClaimsIdentity;
        var subject = claims.FindFirst("sub")?.Value;
        var email = claims.FindFirst("email")?.Value;
        if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(email) ||
            !string.Equals(claims.FindFirst("hd")?.Value, hostedDomain, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(claims.FindFirst("email_verified")?.Value, "true", StringComparison.OrdinalIgnoreCase) ||
            !email.EndsWith("@" + hostedDomain, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return new GoogleIdentity(subject, email.ToLowerInvariant());
    }
}
