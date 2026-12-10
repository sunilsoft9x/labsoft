using Microsoft.IdentityModel.Tokens;

namespace LabSoft.WebApi.Cloudflare;

/// <summary>Signing keys of the Cloudflare Access team (JWKS at /cdn-cgi/access/certs).</summary>
public interface ICloudflareAccessKeys
{
    Task<IReadOnlyCollection<SecurityKey>> GetKeysAsync(bool refresh, CancellationToken cancellationToken);
}

/// <summary>
/// Fetches the team's JWKS, caches it for an hour, and refetches when a token names an unknown kid
/// (Cloudflare rotates every 6 weeks; old keys stay valid 7 days). Refetches are limited to one per minute.
/// </summary>
public sealed class CloudflareAccessKeys(IHttpClientFactory httpClientFactory, CloudflareAccessOptions options,
    TimeProvider clock, ILogger<CloudflareAccessKeys> logger) : ICloudflareAccessKeys
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromHours(1);
    private static readonly TimeSpan MinRefreshInterval = TimeSpan.FromMinutes(1);
    private readonly SemaphoreSlim gate = new(1, 1);
    private IReadOnlyCollection<SecurityKey> keys = [];
    private DateTimeOffset fetchedAt = DateTimeOffset.MinValue;
    private DateTimeOffset lastAttempt = DateTimeOffset.MinValue;

    public async Task<IReadOnlyCollection<SecurityKey>> GetKeysAsync(bool refresh, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (keys.Count > 0 && now - fetchedAt < CacheFor && (!refresh || now - fetchedAt < MinRefreshInterval))
        {
            return keys;
        }

        await gate.WaitAsync(cancellationToken);
        try
        {
            now = clock.GetUtcNow();
            // At most one fetch per minute, successful or not, so forged tokens cannot drive outbound traffic.
            if (now - lastAttempt < MinRefreshInterval)
            {
                return keys;
            }

            lastAttempt = now;

            using var client = httpClientFactory.CreateClient(nameof(CloudflareAccessKeys));
            client.Timeout = TimeSpan.FromSeconds(10);
            var json = await client.GetStringAsync(options.CertsUrl, cancellationToken);
            var set = new JsonWebKeySet(json);
            keys = set.GetSigningKeys().ToArray();
            fetchedAt = now;
            logger.LogInformation("Loaded {Count} Cloudflare Access signing keys.", keys.Count);
            return keys;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or ArgumentException)
        {
            logger.LogWarning(exception, "Could not fetch Cloudflare Access signing keys.");
            return keys; // keep the last good set; an empty set fails closed
        }
        finally
        {
            gate.Release();
        }
    }
}
