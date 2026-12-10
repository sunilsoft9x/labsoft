using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace LabSoft.WebApi.Authentication;

/// <summary>Opaque refresh token supplied to obtain a new mobile token pair.</summary>
public sealed record MobileRefreshRequest(string RefreshToken);

/// <summary>Short-lived access token and its rotating refresh token.</summary>
public sealed record MobileTokenResponse(string AccessToken, string RefreshToken);

public interface IMobileAuthService
{
    Task<MobileTokenResponse> IssueAsync(Guid staffId, string email, CancellationToken cancellationToken);
    Task<MobileTokenResponse?> RefreshAsync(string? refreshToken, CancellationToken cancellationToken);
}

public sealed class MobileAuthService(
    AppDbContext db,
    IConfiguration configuration,
    TimeProvider timeProvider) : IMobileAuthService
{
    private static readonly TimeSpan AccessTokenLifetime = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan RefreshTokenLifetime = TimeSpan.FromDays(30);
    private readonly SymmetricSecurityKey signingKey = MobileJwtSettings.CreateSigningKey(configuration);

    public async Task<MobileTokenResponse> IssueAsync(
        Guid staffId,
        string email,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var familyId = Guid.CreateVersion7();
        var response = CreateTokenPair(staffId, email, familyId, now);
        await db.SaveChangesAsync(cancellationToken);
        return response;
    }

    public async Task<MobileTokenResponse?> RefreshAsync(
        string? refreshToken,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return null;
        }

        var tokenHash = SHA256.HashData(Encoding.UTF8.GetBytes(refreshToken));
        var storedToken = await db.RefreshTokens
            .FromSqlInterpolated($"SELECT * FROM refresh_tokens WHERE token_hash = {tokenHash} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (storedToken is null)
        {
            return null;
        }

        var now = timeProvider.GetUtcNow();
        if (storedToken.UsedAt is not null)
        {
            await RevokeFamilyAsync(storedToken.FamilyId, now.UtcDateTime, cancellationToken);
            return null;
        }

        if (storedToken.RevokedAt is not null || storedToken.ExpiresAt <= now.UtcDateTime)
        {
            return null;
        }

        var staff = await db.StaffUsers.AsNoTracking()
            .SingleOrDefaultAsync(user => user.Id == storedToken.UserId && user.IsActive, cancellationToken);
        if (staff is null)
        {
            await RevokeFamilyAsync(storedToken.FamilyId, now.UtcDateTime, cancellationToken);
            return null;
        }

        storedToken.UsedAt = now.UtcDateTime;
        var response = CreateTokenPair(staff.Id, staff.Email, storedToken.FamilyId, now);
        await db.SaveChangesAsync(cancellationToken);
        return response;
    }

    private MobileTokenResponse CreateTokenPair(Guid staffId, string email, Guid familyId, DateTimeOffset now)
    {
        var rawRefreshToken = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = staffId,
            FamilyId = familyId,
            TokenHash = SHA256.HashData(Encoding.UTF8.GetBytes(rawRefreshToken)),
            ExpiresAt = now.Add(RefreshTokenLifetime).UtcDateTime,
            CreatedAt = now.UtcDateTime
        });

        var accessToken = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = MobileJwtSettings.Issuer,
            Audience = MobileJwtSettings.Audience,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = now.Add(AccessTokenLifetime).UtcDateTime,
            Subject = new ClaimsIdentity([
                new Claim("sub", staffId.ToString("D")),
                new Claim("kind", "staff"),
                new Claim("email", email)
            ]),
            SigningCredentials = new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256)
        });

        return new MobileTokenResponse(accessToken, rawRefreshToken);
    }

    private async Task RevokeFamilyAsync(Guid familyId, DateTime revokedAt, CancellationToken cancellationToken)
    {
        await db.RefreshTokens
            .Where(token => token.FamilyId == familyId && token.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.RevokedAt, revokedAt), cancellationToken);
    }
}

internal static class MobileJwtSettings
{
    public const string Issuer = "labsoft-api";
    public const string Audience = "labsoft-mobile";

    public static SymmetricSecurityKey CreateSigningKey(IConfiguration configuration)
    {
        var configuredKey = configuration["Authentication:MobileJwtSigningKey"];
        var keyFile = configuration["Authentication:MobileJwtSigningKeyFile"] ?? "/run/secrets/jwt_signing_key";
        var base64Key = string.IsNullOrWhiteSpace(configuredKey)
            ? File.ReadAllText(keyFile).Trim()
            : configuredKey;
        byte[] keyBytes;
        try
        {
            keyBytes = Convert.FromBase64String(base64Key);
        }
        catch (FormatException exception)
        {
            throw new InvalidOperationException(
                "Authentication:MobileJwtSigningKey must be a base64-encoded key.", exception);
        }

        if (keyBytes.Length < 32)
        {
            throw new InvalidOperationException(
                "The mobile JWT signing key must contain at least 32 bytes.");
        }

        return new SymmetricSecurityKey(keyBytes);
    }

    public static TokenValidationParameters CreateValidationParameters(
        IConfiguration configuration,
        TimeProvider timeProvider) => new()
        {
            ValidIssuer = Issuer,
            ValidAudience = Audience,
            IssuerSigningKey = CreateSigningKey(configuration),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateIssuerSigningKey = true,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ClockSkew = TimeSpan.Zero,
            LifetimeValidator = (notBefore, expires, _, _) =>
            {
                var now = timeProvider.GetUtcNow().UtcDateTime;
                return expires is not null && expires > now &&
                       (notBefore is null || notBefore <= now);
            }
        };
}
