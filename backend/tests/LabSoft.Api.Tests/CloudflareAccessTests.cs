using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using LabSoft.WebApi.Cloudflare;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Testcontainers.PostgreSql;

namespace LabSoft.Api.Tests;

/// <summary>T-34: CloudflareAccessMiddleware and the shared Access bypass list (Spec 7.2, Guide 4.1).</summary>
public sealed class CloudflareAccessTests : IAsyncLifetime
{
    private const string Team = "https://labsoft-test.cloudflareaccess.com";
    private const string Aud = "4714c1358e65fe4b408ad6d432a5f878f08194bdb4752441fd56faefa9b2b6f2";
    private const string StaffEmail = "incharge@chitkara.edu.in";
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:18.7-bookworm")
        .WithDatabase("labsoft").WithUsername("labsoft_owner").WithPassword("labsoft_test_password").Build();
    private readonly RSA accessKey = RSA.Create(2048);
    private readonly RSA rotatedKey = RSA.Create(2048);
    private readonly RSA attackerKey = RSA.Create(2048);
    private readonly byte[] mobileKey = RandomNumberGenerator.GetBytes(48);
    private readonly Guid staffId = Guid.CreateVersion7();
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
            db.StaffUsers.Add(new StaffUser { Id = staffId, Email = StaffEmail, FullName = "Incharge", IsSuperAdmin = true });
            await db.SaveChangesAsync();
        }

        appConnection = new NpgsqlConnectionStringBuilder(owner)
        {
            Username = "labsoft_app",
            Password = "labsoft_test_password"
        }.ConnectionString;
    }

    public async Task DisposeAsync()
    {
        await postgres.DisposeAsync();
        accessKey.Dispose();
        rotatedKey.Dispose();
        attackerKey.Dispose();
    }

    private WebApplicationFactory<Program> CreateFactory(TestKeys keys, bool requireTunnel = false, bool configured = true,
        string? enforce = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Db"] = appConnection,
                ["Smtp:Host"] = "localhost",
                ["Smtp:From"] = "labsoft-noreply@chitkara.edu.in",
                ["Authentication:MobileJwtSigningKey"] = Convert.ToBase64String(mobileKey),
                ["CloudflareAccess:TeamDomain"] = configured ? Team + "/" : null,
                ["CloudflareAccess:Audience"] = configured ? Aud : null,
                ["CloudflareAccess:RequireTunnel"] = requireTunnel ? "true" : "false",
                ["CloudflareAccess:Enforce"] = enforce
            }));
            builder.ConfigureServices(services =>
            {
                services.Remove(services.Single(d => d.ImplementationType == typeof(LabSoft.WebApi.OutboxScheduler)));
                services.RemoveAll<ICloudflareAccessKeys>();
                services.AddSingleton<ICloudflareAccessKeys>(keys);
            });
        });

    private TestKeys Keys() => new([Rsa(accessKey, "k1")]);

    private static RsaSecurityKey Rsa(RSA rsa, string kid) => new(rsa.ExportParameters(false)) { KeyId = kid };

    private static string AccessToken(RSA key, string kid, string? email = StaffEmail, string issuer = Team,
        string audience = Aud, DateTime? expires = null, string algorithm = SecurityAlgorithms.RsaSha256)
    {
        var now = DateTime.UtcNow;
        var claims = new List<Claim> { new("sub", Guid.NewGuid().ToString()) };
        if (email is not null)
        {
            claims.Add(new Claim("email", email));
        }

        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            IssuedAt = now.AddMinutes(-1),
            NotBefore = now.AddMinutes(-1),
            Expires = expires ?? now.AddHours(1),
            Subject = new ClaimsIdentity(claims),
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(key) { KeyId = kid }, algorithm)
        });
    }

    private string MobileToken(string email, int expiresInMinutes = 15) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Issuer = "labsoft-api",
        Audience = "labsoft-mobile",
        IssuedAt = DateTime.UtcNow.AddMinutes(expiresInMinutes - 15),
        NotBefore = DateTime.UtcNow.AddMinutes(expiresInMinutes - 15),
        Expires = DateTime.UtcNow.AddMinutes(expiresInMinutes),
        Subject = new ClaimsIdentity([new Claim("sub", staffId.ToString("D")), new Claim("kind", "staff"), new Claim("email", email)]),
        SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(mobileKey), SecurityAlgorithms.HmacSha256)
    });

    private static async Task<HttpResponseMessage> Send(HttpClient client, string path, bool tunnel = true,
        string? assertion = null, string? bearer = null, bool mobile = false, HttpMethod? method = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, path);
        if (mobile)
        {
            request.Headers.Add(CloudflareAccessMiddleware.ClientHeader, "mobile");
        }

        if (method == HttpMethod.Post)
        {
            request.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
        }

        if (tunnel)
        {
            request.Headers.Add(CloudflareAccessMiddleware.ViaHeader, "tunnel");
        }

        if (assertion is not null)
        {
            request.Headers.Add(CloudflareAccessMiddleware.AssertionHeader, assertion);
        }

        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        return await client.SendAsync(request);
    }

    /// <summary>True when the 403 came from the Access check (not from LabSoft's own authorisation).</summary>
    private static async Task<bool> IsAccessDenial(HttpResponseMessage response)
    {
        if (response.StatusCode != HttpStatusCode.Forbidden)
        {
            return false;
        }

        var body = await response.Content.ReadAsStringAsync();
        return body.Contains("Cloudflare", StringComparison.Ordinal) || body.Contains("Tunnel", StringComparison.Ordinal);
    }

    [Fact]
    public async Task TunnelRequestToStaffApi_WithoutOrWithForgedAccessToken_Is403()
    {
        await using var factory = CreateFactory(Keys());
        using var client = factory.CreateClient();

        Assert.True(await IsAccessDenial(await Send(client, "/api/staff")));
        Assert.True(await IsAccessDenial(await Send(client, "/api/staff", assertion: "not-a-jwt")));
        Assert.True(await IsAccessDenial(await Send(client, "/api/staff", assertion: AccessToken(attackerKey, "k1"))));
        Assert.True(await IsAccessDenial(await Send(client, "/api/staff", assertion: AccessToken(attackerKey, "evil"))));
        Assert.True(await IsAccessDenial(await Send(client, "/api/staff", assertion: AccessToken(accessKey, "k1", audience: "other-app"))));
        Assert.True(await IsAccessDenial(await Send(client, "/api/staff",
            assertion: AccessToken(accessKey, "k1", issuer: "https://evil.cloudflareaccess.com"))));
        Assert.True(await IsAccessDenial(await Send(client, "/api/staff",
            assertion: AccessToken(accessKey, "k1", expires: DateTime.UtcNow.AddMinutes(-5)))));
        Assert.True(await IsAccessDenial(await Send(client, "/api/staff", assertion: AccessToken(accessKey, "k1", email: null))));
        Assert.True(await IsAccessDenial(await Send(client, "/desk")));
    }

    [Fact]
    public async Task ValidAccessToken_PassesToLabSoftAuthorisation()
    {
        await using var factory = CreateFactory(Keys());
        using var client = factory.CreateClient();

        var anonymous = await Send(client, "/api/staff", assertion: AccessToken(accessKey, "k1"));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode); // reached the app, which wants a session

        var signedIn = await Send(client, "/api/staff", assertion: AccessToken(accessKey, "k1", email: "INCHARGE@chitkara.edu.in"),
            bearer: MobileToken(StaffEmail));
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
    }

    [Fact]
    public async Task AccessIdentityMustMatchTheSignedInUser()
    {
        await using var factory = CreateFactory(Keys());
        using var client = factory.CreateClient();

        var response = await Send(client, "/api/staff", assertion: AccessToken(accessKey, "k1", email: "someone-else@chitkara.edu.in"),
            bearer: MobileToken(StaffEmail));

        Assert.True(await IsAccessDenial(response));
    }

    [Fact]
    public async Task BypassedStudentPaths_NeedNoAccessToken()
    {
        await using var factory = CreateFactory(Keys());
        using var client = factory.CreateClient();

        foreach (var path in new[] { "/api/me", "/api/students/me", "/api/students/me/issues", "/health/live" })
        {
            Assert.False(await IsAccessDenial(await Send(client, path)), path);
        }

        // Look-alikes of bypassed paths are not bypassed.
        foreach (var path in new[] { "/api/students/lookup", "/api/mex", "/api/students/me2", "/api/students/me/../lookup" })
        {
            Assert.True(await IsAccessDenial(await Send(client, path)), path);
        }
    }

    [Fact]
    public async Task RotatedKey_IsFetchedOnUnknownKid()
    {
        var keys = new TestKeys([Rsa(accessKey, "k1")], refreshed: [Rsa(accessKey, "k1"), Rsa(rotatedKey, "k2")]);
        await using var factory = CreateFactory(keys);
        using var client = factory.CreateClient();

        var response = await Send(client, "/api/staff", assertion: AccessToken(rotatedKey, "k2"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(1, keys.Refreshes);
    }

    [Fact]
    public async Task NotConfigured_FailsClosedForTunnelRequests()
    {
        await using var factory = CreateFactory(Keys(), configured: false);
        using var client = factory.CreateClient();

        Assert.True(await IsAccessDenial(await Send(client, "/api/staff", assertion: AccessToken(accessKey, "k1"))));
        Assert.False(await IsAccessDenial(await Send(client, "/api/me"))); // bypassed paths still work
    }

    [Fact]
    public async Task DirectRequests_AreRefusedWhenTheStackIsTunnelOnly_ExceptHealthProbes()
    {
        await using (var tunnelOnly = CreateFactory(Keys(), requireTunnel: true))
        {
            using var client = tunnelOnly.CreateClient();
            Assert.True(await IsAccessDenial(await Send(client, "/api/me", tunnel: false)));
            Assert.True(await IsAccessDenial(await Send(client, "/api/staff", tunnel: false)));
            Assert.Equal(HttpStatusCode.OK, (await Send(client, "/health/live", tunnel: false)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await Send(client, "/health/ready", tunnel: false)).StatusCode);
            // The backup service reports directly to the API; the endpoint itself demands the host token.
            var backupReport = await Send(client, "/api/admin/backup-status", tunnel: false, method: HttpMethod.Post);
            Assert.False(await IsAccessDenial(backupReport));
            Assert.Equal(HttpStatusCode.Unauthorized, backupReport.StatusCode);
            Assert.True(await IsAccessDenial(await Send(client, "/api/admin/backup-status", tunnel: false)));
        }

        await using var lanAllowed = CreateFactory(Keys(), requireTunnel: false);
        using var lanClient = lanAllowed.CreateClient();
        Assert.False(await IsAccessDenial(await Send(lanClient, "/api/staff", tunnel: false)));
    }

    [Fact]
    public async Task AccessCheck_IsEnforcedByDefault()
    {
        Assert.True(new CloudflareAccessOptions().AccessCheckOn);

        // Missing, empty or mistyped values keep the check on; only an explicit "false" turns it off.
        foreach (var value in new[] { null, "", "  ", "true", "no", "0", "flase" })
        {
            await using var factory = CreateFactory(Keys(), enforce: value);
            using var client = factory.CreateClient();
            var response = await Send(client, "/api/staff");

            Assert.True(await IsAccessDenial(response), value ?? "(missing)");
            Assert.False(response.Headers.Contains(CloudflareAccessMiddleware.AccessCheckHeader));
        }
    }

    [Fact]
    public async Task AccessCheckOff_LeavesLabSoftSignInAndAuthorisationInCharge()
    {
        await using var factory = CreateFactory(Keys(), enforce: "false");
        using var client = factory.CreateClient();

        // No Access token needed, but LabSoft still wants its own sign-in; the mode is visible in a header.
        var anonymous = await Send(client, "/api/staff");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal("off", Assert.Single(anonymous.Headers.GetValues(CloudflareAccessMiddleware.AccessCheckHeader)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(client, "/api/staff", assertion: "not-a-jwt")).StatusCode);

        var signedIn = await Send(client, "/api/staff", bearer: MobileToken(StaffEmail));
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Send(client, "/api/staff", bearer: MobileToken(StaffEmail, expiresInMinutes: -1))).StatusCode);

        // The mobile path still accepts only valid LabSoft mobile tokens.
        Assert.True(await IsAccessDenial(await Send(client, "/api/staff", mobile: true)));
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Send(client, "/api/staff", mobile: true, bearer: "forged.token.value")).StatusCode);
    }

    [Fact]
    public async Task AccessCheckOff_StillRefusesRequestsThatSkipTheTunnel()
    {
        await using var factory = CreateFactory(Keys(), requireTunnel: true, enforce: "false");
        using var client = factory.CreateClient();

        Assert.True(await IsAccessDenial(await Send(client, "/api/staff", tunnel: false)));
        Assert.True(await IsAccessDenial(await Send(client, "/api/me", tunnel: false)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(client, "/api/staff")).StatusCode);
    }

    [Fact]
    public async Task MobilePath_BypassesAccess_ButAcceptsOnlyMobileBearerTokens()
    {
        await using var factory = CreateFactory(Keys());
        using var client = factory.CreateClient();

        // No Access token needed with a valid LabSoft mobile token.
        Assert.Equal(HttpStatusCode.OK, (await Send(client, "/api/staff", mobile: true, bearer: MobileToken(StaffEmail))).StatusCode);

        // Without one, or with a forged one, the bypass gives nothing.
        Assert.True(await IsAccessDenial(await Send(client, "/api/staff", mobile: true)));
        Assert.True(await IsAccessDenial(await Send(client, "/api/me", mobile: true)));

        // An expired or forged Bearer token gets 401 (so the app refreshes once), never access.
        foreach (var token in new[] { MobileToken(StaffEmail, expiresInMinutes: -1), "forged.token.value" })
        {
            foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post })
            {
                var response = await Send(client, "/api/staff", mobile: true, bearer: token, method: method);
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
                Assert.Contains("invalid_token", response.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
            }
        }
        Assert.True(await IsAccessDenial(await Send(client, "/health/ready", mobile: true, bearer: MobileToken(StaffEmail))));

        // Sign-in and refresh are reachable so the app can obtain tokens (they fail here on the empty body).
        foreach (var path in new[] { "/api/auth/mobile/google", "/api/auth/mobile/refresh" })
        {
            Assert.False(await IsAccessDenial(await Send(client, path, mobile: true, method: HttpMethod.Post)), path);
        }
    }

    [Fact]
    public void BypassList_FollowsCloudflarePathRules()
    {
        var list = new AccessBypassList(["/student", "/student/*", "/api/me"]);

        Assert.True(list.IsBypassed("/student"));
        Assert.True(list.IsBypassed("/student/issues"));
        Assert.False(list.IsBypassed("/student/"[..^1] + "s"));
        Assert.False(list.IsBypassed("/students"));
        Assert.True(list.IsBypassed("/api/me"));
        Assert.False(list.IsBypassed("/api/me/"));
        Assert.False(list.IsBypassed("/student/%2e%2e/desk"));
        Assert.False(list.IsBypassed("/student/../desk"));
        Assert.False(list.IsBypassed("/Student"));
        Assert.Throws<InvalidOperationException>(() => new AccessBypassList(["/student*"]));
        Assert.Throws<InvalidOperationException>(() => new AccessBypassList(["api/me"]));
    }

    [Fact]
    public void SharedBypassFile_CoversStudentRoutesAndNoStaffRoute()
    {
        var shipped = AccessBypassList.LoadEmbedded();
        var file = Path.Combine(RepoRoot(), "ops", "cloudflare", "access-bypass.json");
        using var document = JsonDocument.Parse(File.ReadAllText(file));
        var inFile = document.RootElement.GetProperty("bypass").EnumerateArray().Select(e => e.GetString()!).ToArray();

        // The API ships exactly the file the dashboard setup prints.
        Assert.Equal(inFile, shipped.Patterns);

        // The mobile sign-in paths are exactly the T-36 endpoints, and they are not in the browser bypass list.
        var mobile = document.RootElement.GetProperty("mobile");
        Assert.Equal("/m/api/*", mobile.GetProperty("path").GetString());
        Assert.Equal(["/api/auth/mobile/google", "/api/auth/mobile/refresh"], shipped.MobileSignInPaths);
        Assert.All(shipped.MobileSignInPaths, path => Assert.False(shipped.IsBypassed(path)));
        var tunnelConf = File.ReadAllText(Path.Combine(RepoRoot(), "nginx", "conf.d", "tunnel.conf"));
        Assert.Contains("location /m/api/ {", tunnelConf, StringComparison.Ordinal);
        Assert.Contains("proxy_set_header X-LabSoft-Client mobile;", tunnelConf, StringComparison.Ordinal);

        // Every student route and the sign-in plumbing is reachable without Access.
        foreach (var path in new[] { "/student", "/student/history", "/login", "/index.html", "/assets/index-abc.js",
                     "/api/auth/google", "/api/auth/logout", "/api/antiforgery", "/api/me" })
        {
            Assert.True(shipped.IsBypassed(path), path);
        }

        foreach (var route in AuthorizationMatrixTests.Matrix.Where(r => r.Pattern.StartsWith("/api/", StringComparison.Ordinal)))
        {
            var concrete = route.Pattern.Replace("{labId:guid}", Guid.Empty.ToString())
                .Replace("{id:guid}", Guid.Empty.ToString()).Replace("{userId:guid}", Guid.Empty.ToString());
            var bypassed = shipped.IsBypassed(concrete);
            if (route.Access == AuthorizationMatrixTests.Access.Student)
            {
                Assert.True(bypassed, $"student route {route.Method} {route.Pattern} must bypass Access");
            }
            else if (bypassed)
            {
                Assert.Contains(route.Access, new[] { AuthorizationMatrixTests.Access.Public, AuthorizationMatrixTests.Access.AnyIdentity });
            }
        }

        // No staff screen of the SPA is bypassed.
        foreach (var path in new[] { "/", "/desk", "/desk/returns", "/items", "/storage", "/approvals", "/reports", "/admin", "/hangfire" })
        {
            Assert.False(shipped.IsBypassed(path), path);
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AGENTS.md")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private sealed class TestKeys(IReadOnlyCollection<SecurityKey> initial, IReadOnlyCollection<SecurityKey>? refreshed = null)
        : ICloudflareAccessKeys
    {
        public int Refreshes { get; private set; }

        public Task<IReadOnlyCollection<SecurityKey>> GetKeysAsync(bool refresh, CancellationToken cancellationToken)
        {
            if (refresh)
            {
                Refreshes++;
                return Task.FromResult(refreshed ?? initial);
            }

            return Task.FromResult(initial);
        }
    }
}
