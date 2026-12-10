using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using LabSoft.WebApi.Cloudflare;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;

namespace LabSoft.Api.Tests;

/// <summary>T-34: Access signing keys are fetched from the team JWKS, cached, and refetched at most once a minute.</summary>
public sealed class CloudflareAccessKeysTests
{
    private static string Jwks(params (RSA Key, string Kid)[] keys) => JsonSerializer.Serialize(new
    {
        keys = keys.Select(k =>
        {
            var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(k.Key.ExportParameters(false)) { KeyId = k.Kid });
            return new { kty = "RSA", alg = "RS256", use = "sig", kid = k.Kid, n = jwk.N, e = jwk.E };
        })
    });

    [Fact]
    public async Task FetchesCachesAndRateLimitsRefreshes()
    {
        using var k1 = RSA.Create(2048);
        using var k2 = RSA.Create(2048);
        var handler = new StubHandler(Jwks((k1, "k1")));
        var clock = new ManualClock(DateTimeOffset.Parse("2026-12-10T10:00:00Z"));
        var keys = new CloudflareAccessKeys(new Factory(handler),
            new CloudflareAccessOptions { TeamDomain = "https://team.cloudflareaccess.com", Audience = "aud" },
            clock, NullLogger<CloudflareAccessKeys>.Instance);

        var first = await keys.GetKeysAsync(refresh: false, CancellationToken.None);
        Assert.Equal(["k1"], first.Select(k => k.KeyId));
        Assert.Equal("https://team.cloudflareaccess.com/cdn-cgi/access/certs", handler.Requests.Single());

        handler.Body = Jwks((k1, "k1"), (k2, "k2"));
        await keys.GetKeysAsync(refresh: true, CancellationToken.None);   // within a minute: no refetch
        Assert.Single(handler.Requests);

        clock.Advance(TimeSpan.FromMinutes(2));
        var refreshed = await keys.GetKeysAsync(refresh: true, CancellationToken.None);
        Assert.Equal(["k1", "k2"], refreshed.Select(k => k.KeyId));
        Assert.Equal(2, handler.Requests.Count);

        // A failed fetch keeps the last good keys, and is not retried within the minute.
        clock.Advance(TimeSpan.FromHours(2));
        handler.Status = HttpStatusCode.InternalServerError;
        Assert.Equal(2, (await keys.GetKeysAsync(refresh: false, CancellationToken.None)).Count);
        Assert.Equal(2, (await keys.GetKeysAsync(refresh: true, CancellationToken.None)).Count);
        Assert.Equal(3, handler.Requests.Count);
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset current = now;
        public override DateTimeOffset GetUtcNow() => current;
        public void Advance(TimeSpan by) => current += by;
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StubHandler(string body) : HttpMessageHandler
    {
        public string Body { get; set; } = body;
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Body) });
        }
    }
}
