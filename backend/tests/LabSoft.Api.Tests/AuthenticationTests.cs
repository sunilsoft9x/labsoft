using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using LabSoft.WebApi.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Testcontainers.PostgreSql;

namespace LabSoft.Api.Tests;

public sealed class AuthenticationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:18.7-bookworm")
        .WithDatabase("labsoft").WithUsername("labsoft_owner").WithPassword("labsoft_test_password").Build();
    private readonly RSA rsa = RSA.Create(2048);
    private readonly Guid staffId = Guid.CreateVersion7();
    private readonly Guid headId = Guid.CreateVersion7();
    private readonly Guid observerId = Guid.CreateVersion7();
    private readonly Guid labId = Guid.CreateVersion7();
    private readonly Guid departmentId = Guid.CreateVersion7();
    private readonly Guid studentId = Guid.CreateVersion7();
    private readonly Guid issueId = Guid.CreateVersion7();
    private WebApplicationFactory<Program> factory = null!;
    private string ownerConnection = null!;

    public async Task InitializeAsync()
    {
        await postgres.StartAsync();
        ownerConnection = postgres.GetConnectionString();
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(ownerConnection).UseSnakeCaseNamingConvention().Options;
        await using (var db = new AppDbContext(dbOptions))
        {
            await db.Database.MigrateAsync();
            await db.Database.ExecuteSqlRawAsync("ALTER ROLE labsoft_app WITH PASSWORD 'labsoft_test_password'");
            db.Departments.Add(new Department { Id = departmentId, Code = "TEST", Name = "Test" });
            db.Labs.Add(new Lab { Id = labId, DepartmentId = departmentId, Code = "TEST-LAB", ShortCode = "T", Name = "Test lab", Location = "Test" });
            db.StaffUsers.AddRange(
                new StaffUser { Id = staffId, Email = "staff@chitkara.edu.in", FullName = "Staff" },
                new StaffUser { Id = headId, Email = "head@chitkara.edu.in", FullName = "Head" },
                new StaffUser { Id = observerId, Email = "observer@chitkara.edu.in", FullName = "Observer" });
            db.StaffLabRoles.Add(new StaffLabRole { UserId = staffId, LabId = labId, Role = LabRole.LabIncharge });
            db.StaffDepartmentRoles.Add(new StaffDepartmentRole { UserId = headId, DepartmentId = departmentId, Role = DepartmentRole.DepartmentHead });
            db.Students.Add(new Student
            {
                Id = studentId,
                RollNo = "2110999999",
                Email = "student@chitkara.edu.in",
                FullName = "Test Student",
                Program = "Test",
                Batch = "2026"
            });
            db.Issues.Add(new Issue
            {
                Id = issueId,
                LabId = labId,
                DepartmentId = departmentId,
                StudentId = studentId,
                IssueType = IssueType.Days,
                Status = IssueStatus.Requested,
                RequestedBy = staffId
            });
            await db.SaveChangesAsync();
        }

        var applicationConnection = new NpgsqlConnectionStringBuilder(ownerConnection)
        {
            Username = "labsoft_app",
            Password = "labsoft_test_password"
        }.ConnectionString;
        var configuration = new OpenIdConnectConfiguration();
        configuration.SigningKeys.Add(new RsaSecurityKey(rsa) { KeyId = "test-key" });
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Db"] = applicationConnection,
                ["Google:ClientIds:0"] = "web-client",
                ["Google:ClientIds:1"] = "android-client",
                ["Authentication:GoogleHostedDomain"] = "chitkara.edu.in"
            }));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IConfigurationManager<OpenIdConnectConfiguration>>();
                services.AddSingleton<IConfigurationManager<OpenIdConnectConfiguration>>(new TestDiscovery(configuration));
            });
        });
    }

    public async Task DisposeAsync()
    {
        await factory.DisposeAsync();
        rsa.Dispose();
        await postgres.DisposeAsync();
    }

    [Fact]
    public async Task GoogleLogin_ValidatesSignedClaimsAndAccountBinding()
    {
        using var client = CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, IssueToken(hostedDomain: "other.edu"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, IssueToken(verified: false))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, IssueToken(audience: "wrong-client"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, IssueToken(issuer: "https://evil.example"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, IssueToken(expires: DateTime.UtcNow.AddMinutes(-1)))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Login(client, IssueToken(email: "unknown@chitkara.edu.in"))).StatusCode);

        var success = await Login(client, IssueToken());
        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
        var cookie = Assert.Single(success.Headers.GetValues("Set-Cookie"), x => x.StartsWith("__Host-labsoft=", StringComparison.Ordinal));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
        var body = await success.Content.ReadAsStringAsync();
        Assert.DoesNotContain("token", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("subject-one", body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await Login(client, IssueToken(subject: "subject-two"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task Me_ReturnsDepartmentHeadModesAndActiveInchargeAvailability()
    {
        using var client = CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(client, IssueToken(email: "head@chitkara.edu.in"))).StatusCode);
        var me = await client.GetFromJsonAsync<MeResponse>("/api/me");
        var lab = Assert.Single(me!.Labs);
        Assert.Equal(labId, lab.Id);
        Assert.True(lab.InchargeAvailable);
        Assert.Equal("view", lab.Permissions["items.edit"]);
        Assert.Equal("fallback", lab.Permissions["issue.days.approve"]);
        Assert.Equal("full", lab.Permissions["cost.view"]);
        Assert.DoesNotContain("departments.manage", lab.Permissions.Keys);
        await using (var db = NewOwnerContext())
        {
            await db.StaffUsers.Where(u => u.Id == staffId).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false));
        }
        me = await client.GetFromJsonAsync<MeResponse>("/api/me");
        Assert.False(Assert.Single(me!.Labs).InchargeAvailable);
    }

    [Fact]
    public async Task Session_RequiresAntiforgeryAndLogoutRevokesStoredTicket()
    {
        using var client = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(client, IssueToken(audience: "android-client"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/auth/logout", null)).StatusCode);
        var csrf = await client.GetFromJsonAsync<AntiforgeryResponse>("/api/antiforgery");
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        request.Headers.Add("X-CSRF-TOKEN", csrf!.RequestToken);
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(request)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
        await using var db = NewOwnerContext();
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM auth_sessions").SingleAsync());
    }

    [Fact]
    public async Task Login_IsRateLimited()
    {
        using var client = CreateClient();
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, IssueToken(verified: false))).StatusCode);
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Login(client, IssueToken())).StatusCode);
    }

    [Fact]
    public async Task InchargeAbsence_AuthorizesDepartmentHeadAuditsChangesAndUpdatesAvailability()
    {
        using var client = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(client, IssueToken(email: "head@chitkara.edu.in"))).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await ApproveIssueAsync(client, "head-approve-while-incharge-available")).StatusCode);

        var absentUntil = DateTimeOffset.UtcNow.AddDays(1);
        Assert.Equal(HttpStatusCode.NoContent,
            (await SetAbsenceAsync(client, "head-set-absence", absentUntil)).StatusCode);
        var me = await client.GetFromJsonAsync<MeResponse>("/api/me");
        Assert.False(Assert.Single(me!.Labs).InchargeAvailable);

        Assert.Equal(HttpStatusCode.NoContent,
            (await ApproveIssueAsync(client, "head-approve-as-fallback")).StatusCode);
        await using (var db = NewOwnerContext())
        {
            var issue = await db.Issues.AsNoTracking().SingleAsync(record => record.Id == issueId);
            Assert.Equal(IssueStatus.Approved, issue.Status);
            Assert.Equal(headId, issue.ApprovedBy);
            Assert.True(issue.IsFallback);

            var audit = await db.AdminAuditLog.AsNoTracking()
                .Where(entry => entry.ActorId == headId && entry.EntityId == staffId)
                .OrderBy(entry => entry.Sequence)
                .ToListAsync();
            var entry = Assert.Single(audit);
            Assert.Equal("InchargeAbsenceChanged", entry.Action);
            Assert.Equal("staff_lab_roles", entry.Entity);
            Assert.Equal(staffId, entry.EntityId);
            Assert.Equal(
                absentUntil.ToUnixTimeMilliseconds(),
                new DateTimeOffset(entry.After!.RootElement.GetProperty("absentUntil").GetDateTime()).ToUnixTimeMilliseconds());
        }

        Assert.Equal(HttpStatusCode.BadRequest,
            (await SetAbsenceAsync(client, "head-invalid-absence", DateTimeOffset.UtcNow.AddDays(61))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await SetAbsenceAsync(client, "head-clear-absence", null)).StatusCode);
        me = await client.GetFromJsonAsync<MeResponse>("/api/me");
        Assert.True(Assert.Single(me!.Labs).InchargeAvailable);

        await using (var db = NewOwnerContext())
        {
            Assert.Equal(2, await db.AdminAuditLog.AsNoTracking()
                .CountAsync(entry => entry.ActorId == headId && entry.EntityId == staffId));
        }

        using var observer = CreateClient();
        Assert.Equal(HttpStatusCode.OK,
            (await Login(observer, IssueToken(email: "observer@chitkara.edu.in", subject: "observer-subject"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await SetAbsenceAsync(observer, "observer-set-absence", absentUntil)).StatusCode);
    }

    private HttpClient CreateClient() => factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false,
        HandleCookies = true
    });

    private AppDbContext NewOwnerContext() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseNpgsql(ownerConnection).UseSnakeCaseNamingConvention().Options);

    private static Task<HttpResponseMessage> Login(HttpClient client, string token) =>
        client.PostAsJsonAsync("/api/auth/google", new { idToken = token });

    private async Task<HttpResponseMessage> SetAbsenceAsync(
        HttpClient client,
        string idempotencyKey,
        DateTimeOffset? until)
    {
        var antiforgery = await client.GetFromJsonAsync<AntiforgeryResponse>("/api/antiforgery");
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/labs/{labId}/staff/{staffId}/absence")
        {
            Content = JsonContent.Create(new { until })
        };
        request.Headers.Add("X-CSRF-TOKEN", antiforgery!.RequestToken);
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        return await client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> ApproveIssueAsync(HttpClient client, string idempotencyKey)
    {
        var antiforgery = await client.GetFromJsonAsync<AntiforgeryResponse>("/api/antiforgery");
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/issue-requests/{issueId}/approve");
        request.Headers.Add("X-CSRF-TOKEN", antiforgery!.RequestToken);
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        return await client.SendAsync(request);
    }

    private string IssueToken(
        string email = "staff@chitkara.edu.in", string subject = "subject-one", string hostedDomain = "chitkara.edu.in",
        bool verified = true, string audience = "web-client", string issuer = "https://accounts.google.com", DateTime? expires = null)
    {
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            IssuedAt = DateTime.UtcNow.AddMinutes(-2),
            NotBefore = DateTime.UtcNow.AddMinutes(-2),
            Expires = expires ?? DateTime.UtcNow.AddMinutes(10),
            Subject = new ClaimsIdentity([
                new Claim("sub", subject),
                new Claim("email", email),
                new Claim("hd", hostedDomain),
                new Claim("email_verified", verified ? "true" : "false", ClaimValueTypes.Boolean)
            ]),
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(rsa) { KeyId = "test-key" }, SecurityAlgorithms.RsaSha256)
        };
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    private sealed class TestDiscovery(OpenIdConnectConfiguration configuration) : IConfigurationManager<OpenIdConnectConfiguration>
    {
        public Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel) => Task.FromResult(configuration);
        public void RequestRefresh() { }
    }
}
