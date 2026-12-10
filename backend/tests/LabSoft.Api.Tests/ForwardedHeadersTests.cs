using System.Net;
using LabSoft.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;

namespace LabSoft.Api.Tests;

/// <summary>
/// T-33: the API trusts X-Forwarded-For / X-Forwarded-Proto only from nginx (Proxy:NginxIp) and never
/// reads CF-Connecting-IP itself. Audit rows (ClientIp) and the rate limiter both use
/// HttpContext.Connection.RemoteIpAddress, so the auth rate limiter is the observable here: requests the
/// API attributes to one client share one 10-per-minute partition.
/// </summary>
public sealed class ForwardedHeadersTests : IAsyncLifetime
{
    private const string NginxIp = "172.30.0.10";
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:18.7-bookworm")
        .WithDatabase("labsoft").WithUsername("labsoft_owner").WithPassword("labsoft_test_password").Build();
    private string appConnection = null!;

    public async Task InitializeAsync()
    {
        await postgres.StartAsync();
        var owner = postgres.GetConnectionString();
        await using (var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                         .UseNpgsql(owner).UseSnakeCaseNamingConvention().Options))
        {
            await db.Database.MigrateAsync();
            await db.Database.ExecuteSqlRawAsync("ALTER ROLE labsoft_app WITH PASSWORD 'labsoft_test_password'");
        }

        appConnection = new NpgsqlConnectionStringBuilder(owner)
        {
            Username = "labsoft_app",
            Password = "labsoft_test_password"
        }.ConnectionString;
    }

    public Task DisposeAsync() => postgres.DisposeAsync().AsTask();

    /// <summary>A host whose TCP peer is <paramref name="peer"/>, as nginx (or something else) would be.</summary>
    private WebApplicationFactory<Program> CreateFactory(string peer, string? nginxIp = NginxIp) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Db"] = appConnection,
                ["Proxy:NginxIp"] = nginxIp,
                ["Smtp:Host"] = "localhost",
                ["Smtp:From"] = "labsoft-noreply@chitkara.edu.in"
            }));
            builder.ConfigureServices(services =>
            {
                services.Remove(services.Single(d => d.ImplementationType == typeof(LabSoft.WebApi.OutboxScheduler)));
                services.AddSingleton<IStartupFilter>(new PeerAddressFilter(IPAddress.Parse(peer)));
            });
        });

    private static async Task<List<HttpStatusCode>> SignInAttempts(HttpClient client, Func<int, (string Header, string Value)[]> headers, int count = 11)
    {
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < count; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/google")
            {
                Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
            };
            foreach (var (header, value) in headers(i))
            {
                request.Headers.TryAddWithoutValidation(header, value);
            }

            statuses.Add((await client.SendAsync(request)).StatusCode);
        }

        return statuses;
    }

    [Fact]
    public async Task ForgedCfConnectingIp_IsIgnored_ClientIpIsWhatNginxForwards()
    {
        await using var factory = CreateFactory(NginxIp);
        using var client = factory.CreateClient();

        // LAN listener: nginx overwrites X-Forwarded-For with the TCP peer, whatever CF-Connecting-IP says.
        var statuses = await SignInAttempts(client, i =>
        [
            ("X-Forwarded-For", "10.20.4.77"),
            ("CF-Connecting-IP", $"203.0.113.{i + 1}")
        ]);

        Assert.All(statuses.Take(10), status => Assert.NotEqual(HttpStatusCode.TooManyRequests, status));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[10]);
    }

    [Fact]
    public async Task ForwardedFor_FromNginx_IsTheClientIp()
    {
        await using var factory = CreateFactory(NginxIp);
        using var client = factory.CreateClient();

        // Tunnel listener: nginx sets X-Forwarded-For from CF-Connecting-IP, one value per real client.
        var statuses = await SignInAttempts(client, i => [("X-Forwarded-For", $"198.51.100.{i + 1}")]);

        Assert.DoesNotContain(HttpStatusCode.TooManyRequests, statuses);
    }

    [Fact]
    public async Task ForwardedFor_FromAnyoneButNginx_IsIgnored()
    {
        await using var factory = CreateFactory("172.30.0.99");
        using var client = factory.CreateClient();

        var statuses = await SignInAttempts(client, i => [("X-Forwarded-For", $"198.51.100.{i + 1}")]);

        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[10]);
    }

    [Fact]
    public async Task WithoutNginxIp_NoForwardedHeaderIsTrusted()
    {
        await using var factory = CreateFactory(NginxIp, nginxIp: null);
        using var client = factory.CreateClient();

        var statuses = await SignInAttempts(client, i => [("X-Forwarded-For", $"198.51.100.{i + 1}")]);

        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[10]);
    }

    [Fact]
    public async Task ForwardedProtoHttps_FromNginx_LetsSecureCookiesWork()
    {
        await using var factory = CreateFactory(NginxIp);
        using var client = factory.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/antiforgery");
        request.Headers.Add("X-Forwarded-For", "10.20.4.77");
        request.Headers.Add("X-Forwarded-Proto", "https");
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), cookie => cookie.Contains("secure", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ForwardedProtoHttps_FromAnyoneButNginx_IsIgnored()
    {
        await using var factory = CreateFactory("172.30.0.99");
        using var client = factory.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/antiforgery");
        request.Headers.Add("X-Forwarded-Proto", "https");

        // Still plain HTTP to the API, so the Secure-only antiforgery cookie is refused.
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            var response = await client.SendAsync(request);
            Assert.True(response.IsSuccessStatusCode);
        });
    }

    private sealed class PeerAddressFilter(IPAddress peer) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((HttpContext context, RequestDelegate nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = peer;
                return nextMiddleware(context);
            });
            next(app);
        };
    }
}
