using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Ledger;
using LabSoft.Infrastructure.Persistence;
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

public sealed class ReturnsApiTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:18.7-bookworm")
        .WithDatabase("labsoft")
        .WithUsername("labsoft_owner")
        .WithPassword("labsoft_test_password")
        .Build();
    private readonly RSA rsa = RSA.Create(2048);
    private readonly Guid departmentId = Guid.CreateVersion7();
    private readonly Guid labAId = Guid.CreateVersion7();
    private readonly Guid labBId = Guid.CreateVersion7();
    private readonly Guid attendantId = Guid.CreateVersion7();
    private readonly Guid outsiderStaffId = Guid.CreateVersion7();
    private readonly Guid student1Id = Guid.CreateVersion7();
    private readonly Guid student2Id = Guid.CreateVersion7();
    private readonly Guid consumableItemId = Guid.CreateVersion7();
    private readonly Guid serialItemId = Guid.CreateVersion7();
    private readonly Guid assetUnitId = Guid.CreateVersion7();
    private readonly Guid otherLabItemId = Guid.CreateVersion7();
    private readonly Guid issueOverdueId = Guid.CreateVersion7();
    private readonly Guid issueUpcomingId = Guid.CreateVersion7();
    private readonly Guid issuePartialId = Guid.CreateVersion7();
    private readonly Guid issueClosedId = Guid.CreateVersion7();
    private readonly Guid issueOtherLabId = Guid.CreateVersion7();
    private readonly Guid consumableLineId = Guid.CreateVersion7();
    private readonly Guid serialLineId = Guid.CreateVersion7();

    private WebApplicationFactory<Program> factory = null!;
    private string ownerConnection = null!;

    public async Task InitializeAsync()
    {
        await postgres.StartAsync();
        ownerConnection = postgres.GetConnectionString();
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(ownerConnection)
            .UseSnakeCaseNamingConvention()
            .Options;

        await using (var db = new AppDbContext(dbOptions))
        {
            await db.Database.MigrateAsync();
            await db.Database.ExecuteSqlRawAsync("ALTER ROLE labsoft_app WITH PASSWORD 'labsoft_test_password'");

            db.Units.AddRange(
                new Unit { Code = "pcs", Label = "pieces", AllowsFraction = false },
                new Unit { Code = "m", Label = "metres", AllowsFraction = true });
            db.Departments.Add(new Department { Id = departmentId, Code = "ECE", Name = "Electronics" });
            db.Labs.AddRange(
                new Lab { Id = labAId, DepartmentId = departmentId, Code = "ECE-A", ShortCode = "EA", Name = "IoT Lab", Location = "Block A" },
                new Lab { Id = labBId, DepartmentId = departmentId, Code = "ECE-B", ShortCode = "EB", Name = "VLSI Lab", Location = "Block B" });
            db.LabSettings.Add(new LabSettings());
            db.StaffUsers.AddRange(
                new StaffUser { Id = attendantId, Email = "attendant@chitkara.edu.in", FullName = "Lab Attendant" },
                new StaffUser { Id = outsiderStaffId, Email = "outsider@chitkara.edu.in", FullName = "Outsider Staff" });
            db.StaffLabRoles.AddRange(
                new StaffLabRole { UserId = attendantId, LabId = labAId, Role = LabRole.LabAttendant },
                new StaffLabRole { UserId = outsiderStaffId, LabId = labBId, Role = LabRole.LabIncharge });

            db.Students.AddRange(
                new Student
                {
                    Id = student1Id,
                    RollNo = "2110000011",
                    Email = "student.1@chitkara.edu.in",
                    FullName = "Student One",
                    Program = "BE CSE",
                    Batch = "2026",
                    Semester = 5
                },
                new Student
                {
                    Id = student2Id,
                    RollNo = "2110000012",
                    Email = "student.2@chitkara.edu.in",
                    FullName = "Student Two",
                    Program = "BE ECE",
                    Batch = "2026",
                    Semester = 5
                });

            var consumable = new Item
            {
                Id = consumableItemId,
                LabId = labAId,
                Sku = "EA-SOLDER-01",
                Name = "Solder wire 0.8 mm",
                Category = "Consumables",
                Kind = ItemKind.Consumable,
                Tracking = ItemTracking.Bulk,
                UnitCode = "m"
            };
            var serialItem = new Item
            {
                Id = serialItemId,
                LabId = labAId,
                Sku = "EA-DSO-01",
                Name = "Tektronix 100 MHz DSO",
                Category = "Instruments",
                Kind = ItemKind.Returnable,
                Tracking = ItemTracking.Serialised,
                UnitCode = "pcs"
            };
            var otherLabItem = new Item
            {
                Id = otherLabItemId,
                LabId = labBId,
                Sku = "EB-SCOPE-01",
                Name = "VLSI Analyzer",
                Category = "Instruments",
                Kind = ItemKind.Returnable,
                Tracking = ItemTracking.Bulk,
                UnitCode = "pcs"
            };
            db.Items.AddRange(consumable, serialItem, otherLabItem);

            var asset = new AssetUnit
            {
                Id = assetUnitId,
                ItemId = serialItemId,
                LabId = labAId,
                AssetTag = "EA-DSO-0001",
                SerialNo = "SN-001",
                Status = AssetUnitStatus.Issued
            };
            db.AssetUnits.Add(asset);

            var ledger = new LedgerWriter(db);
            await ledger.ApplyAsync(consumable, null, StockAction.OpeningBalance, 500m, 500m, "Seed", Guid.CreateVersion7(), departmentId, actorId: attendantId);
            await ledger.ApplyAsync(consumable, null, StockAction.Issue, 0m, -10m, "Issue", issueUpcomingId, departmentId, actorId: attendantId);
            await ledger.ApplyAsync(consumable, null, StockAction.Issue, 0m, -5m, "Issue", issueOverdueId, departmentId, actorId: attendantId);
            await ledger.ApplyAsync(serialItem, null, StockAction.OpeningBalance, 2m, 2m, "Seed", Guid.CreateVersion7(), departmentId, actorId: attendantId);
            await ledger.ApplyAsync(serialItem, asset, StockAction.Issue, 0m, -1m, "Issue", issuePartialId, departmentId, actorId: attendantId);
            await ledger.ApplyAsync(otherLabItem, null, StockAction.OpeningBalance, 5m, 5m, "Seed", Guid.CreateVersion7(), departmentId, actorId: outsiderStaffId);
            await ledger.ApplyAsync(otherLabItem, null, StockAction.Issue, 0m, -1m, "Issue", issueOtherLabId, departmentId, actorId: outsiderStaffId);

            var now = DateTime.UtcNow;
            db.Issues.AddRange(
                new Issue
                {
                    Id = issueOverdueId,
                    LabId = labAId,
                    DepartmentId = departmentId,
                    StudentId = student2Id,
                    IssueType = IssueType.Hourly,
                    Status = IssueStatus.Issued,
                    IdentificationMethod = IdentificationMethod.RollNoTyped,
                    IssuedBy = attendantId,
                    IssuedAt = now.AddHours(-4),
                    DueAt = now.AddHours(-1)
                },
                new Issue
                {
                    Id = issuePartialId,
                    LabId = labAId,
                    DepartmentId = departmentId,
                    StudentId = student1Id,
                    IssueType = IssueType.Hourly,
                    Status = IssueStatus.PartiallyReturned,
                    IdentificationMethod = IdentificationMethod.IdCardScan,
                    IssuedBy = attendantId,
                    IssuedAt = now.AddMinutes(-45),
                    DueAt = now.AddMinutes(30)
                },
                new Issue
                {
                    Id = issueUpcomingId,
                    LabId = labAId,
                    DepartmentId = departmentId,
                    StudentId = student1Id,
                    IssueType = IssueType.Hourly,
                    Status = IssueStatus.Issued,
                    IdentificationMethod = IdentificationMethod.IdCardScan,
                    IssuedBy = attendantId,
                    IssuedAt = now.AddMinutes(-15),
                    DueAt = now.AddHours(2)
                },
                new Issue
                {
                    Id = issueClosedId,
                    LabId = labAId,
                    DepartmentId = departmentId,
                    StudentId = student1Id,
                    IssueType = IssueType.Hourly,
                    Status = IssueStatus.Closed,
                    IdentificationMethod = IdentificationMethod.RollNoTyped,
                    IssuedBy = attendantId,
                    IssuedAt = now.AddDays(-1),
                    DueAt = now.AddDays(-1).AddHours(2),
                    ClosedAt = now.AddDays(-1).AddHours(1)
                },
                new Issue
                {
                    Id = issueOtherLabId,
                    LabId = labBId,
                    DepartmentId = departmentId,
                    StudentId = student2Id,
                    IssueType = IssueType.Hourly,
                    Status = IssueStatus.Issued,
                    IdentificationMethod = IdentificationMethod.RollNoTyped,
                    IssuedBy = outsiderStaffId,
                    IssuedAt = now.AddHours(-1),
                    DueAt = now.AddHours(1)
                });

            db.IssueLines.AddRange(
                new IssueLine
                {
                    LabId = labAId,
                    IssueId = issueOverdueId,
                    ItemId = consumableItemId,
                    QuantityIssued = 5m,
                    LineStatus = IssueLineStatus.Open
                },
                new IssueLine
                {
                    Id = serialLineId,
                    LabId = labAId,
                    IssueId = issuePartialId,
                    ItemId = serialItemId,
                    AssetUnitId = assetUnitId,
                    QuantityIssued = 1m,
                    LineStatus = IssueLineStatus.Open
                },
                new IssueLine
                {
                    Id = consumableLineId,
                    LabId = labAId,
                    IssueId = issueUpcomingId,
                    ItemId = consumableItemId,
                    QuantityIssued = 10m,
                    LineStatus = IssueLineStatus.Open
                },
                new IssueLine
                {
                    LabId = labAId,
                    IssueId = issueClosedId,
                    ItemId = consumableItemId,
                    QuantityIssued = 2m,
                    QuantityReturned = 1m,
                    QuantityConsumed = 1m,
                    LineStatus = IssueLineStatus.Closed
                },
                new IssueLine
                {
                    LabId = labBId,
                    IssueId = issueOtherLabId,
                    ItemId = otherLabItemId,
                    QuantityIssued = 1m,
                    LineStatus = IssueLineStatus.Open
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
                ["Authentication:GoogleHostedDomain"] = "chitkara.edu.in"
            }));
            builder.ConfigureServices(services =>
            {
                services.Remove(services.Single(descriptor => descriptor.ImplementationType == typeof(LabSoft.WebApi.OutboxScheduler)));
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
    public async Task ListLabIssues_EnforcesAuthorizationOrderingFiltersAndLimit()
    {
        using var anonymous = CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/labs/{labAId}/issues")).StatusCode);

        using var student = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(student, IssueToken("student.1@chitkara.edu.in", "sub-stu-1"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await student.GetAsync($"/api/labs/{labAId}/issues")).StatusCode);

        using var outsider = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(outsider, IssueToken("outsider@chitkara.edu.in", "sub-outsider"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync($"/api/labs/{labAId}/issues")).StatusCode);

        using var attendant = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(attendant, IssueToken("attendant@chitkara.edu.in", "sub-attendant"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await attendant.GetAsync($"/api/labs/{labBId}/issues")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await attendant.GetAsync($"/api/labs/{Guid.CreateVersion7()}/issues")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await attendant.GetAsync($"/api/labs/{labAId}/issues?status=bogus")).StatusCode);

        // Default status=open returns open issues ordered by DueAt ascending (overdue first)
        var openIssues = await attendant.GetFromJsonAsync<JsonElement>($"/api/labs/{labAId}/issues");
        var openIds = openIssues.EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToArray();
        Assert.Equal([issueOverdueId, issuePartialId, issueUpcomingId], openIds);

        // Verify limit cap works
        var limited = await attendant.GetFromJsonAsync<JsonElement>($"/api/labs/{labAId}/issues?limit=2");
        var limitedIds = limited.EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToArray();
        Assert.Equal([issueOverdueId, issuePartialId], limitedIds);

        // Filter by studentId, itemId, assetUnitId
        var byStudent = await attendant.GetFromJsonAsync<JsonElement>($"/api/labs/{labAId}/issues?studentId={student1Id}");
        Assert.Equal([issuePartialId, issueUpcomingId], byStudent.EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToArray());

        var byItem = await attendant.GetFromJsonAsync<JsonElement>($"/api/labs/{labAId}/issues?itemId={consumableItemId}");
        Assert.Equal([issueOverdueId, issueUpcomingId], byItem.EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToArray());

        var byAsset = await attendant.GetFromJsonAsync<JsonElement>($"/api/labs/{labAId}/issues?assetUnitId={assetUnitId}");
        var assetIssue = Assert.Single(byAsset.EnumerateArray());
        Assert.Equal(issuePartialId, assetIssue.GetProperty("id").GetGuid());
        var assetLine = Assert.Single(assetIssue.GetProperty("lines").EnumerateArray());
        Assert.Equal("EA-DSO-0001", assetLine.GetProperty("assetTag").GetString());
        Assert.False(assetLine.GetProperty("allowsFraction").GetBoolean());

        // Settle consumable and return serialised asset via ReturnIssueLine endpoint
        var settleResponse = await Mutate(attendant, HttpMethod.Post, $"/api/issue-lines/{consumableLineId}/return", new { qtyReturned = 6m });
        Assert.Equal(HttpStatusCode.OK, settleResponse.StatusCode);
        var settleJson = await settleResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(6m, settleJson.GetProperty("quantityReturned").GetDecimal());
        Assert.Equal(4m, settleJson.GetProperty("quantityConsumed").GetDecimal());
        Assert.Equal((int)IssueLineStatus.Closed, settleJson.GetProperty("lineStatus").GetInt32());
        Assert.Equal((int)IssueStatus.Closed, settleJson.GetProperty("issueStatus").GetInt32());

        var serialResponse = await Mutate(attendant, HttpMethod.Post, $"/api/issue-lines/{serialLineId}/return", new { qtyReturned = 1m });
        Assert.Equal(HttpStatusCode.OK, serialResponse.StatusCode);
        var serialJson = await serialResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1m, serialJson.GetProperty("quantityReturned").GetDecimal());
        Assert.Equal((int)IssueLineStatus.Closed, serialJson.GetProperty("lineStatus").GetInt32());
        Assert.Equal((int)IssueStatus.Closed, serialJson.GetProperty("issueStatus").GetInt32());

        // Only the overdue issue remains open in lab A
        var remaining = await attendant.GetFromJsonAsync<JsonElement>($"/api/labs/{labAId}/issues");
        var remainingIssue = Assert.Single(remaining.EnumerateArray());
        Assert.Equal(issueOverdueId, remainingIssue.GetProperty("id").GetGuid());

        await using var verifyDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(ownerConnection).UseSnakeCaseNamingConvention().Options);
        var savedConsumable = await verifyDb.Items.SingleAsync(i => i.Id == consumableItemId);
        Assert.Equal(491m, savedConsumable.AvailableQty);
        Assert.Equal(496m, savedConsumable.TotalQty);
        Assert.Equal(AssetUnitStatus.Available, (await verifyDb.AssetUnits.SingleAsync(a => a.Id == assetUnitId)).Status);
    }

    private static async Task<HttpResponseMessage> Mutate(HttpClient client, HttpMethod method, string path, object? body = null)
    {
        var antiforgery = await client.GetFromJsonAsync<AntiforgeryResponse>("/api/antiforgery");
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("X-CSRF-TOKEN", antiforgery!.RequestToken);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return await client.SendAsync(request);
    }

    private HttpClient CreateClient() => factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false,
        HandleCookies = true
    });

    private Task<HttpResponseMessage> Login(HttpClient client, string token) =>
        client.PostAsJsonAsync("/api/auth/google", new { idToken = token });

    private string IssueToken(string email, string subject)
    {
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = "https://accounts.google.com",
            Audience = "web-client",
            IssuedAt = DateTime.UtcNow.AddMinutes(-2),
            NotBefore = DateTime.UtcNow.AddMinutes(-2),
            Expires = DateTime.UtcNow.AddMinutes(10),
            Subject = new ClaimsIdentity([
                new Claim("sub", subject),
                new Claim("email", email),
                new Claim("hd", "chitkara.edu.in"),
                new Claim("email_verified", "true", ClaimValueTypes.Boolean)
            ]),
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(rsa) { KeyId = "test-key" }, SecurityAlgorithms.RsaSha256)
        };
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    private sealed record AntiforgeryResponse(string RequestToken);

    private sealed class TestDiscovery(OpenIdConnectConfiguration configuration) : IConfigurationManager<OpenIdConnectConfiguration>
    {
        public Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel) => Task.FromResult(configuration);
        public void RequestRefresh() { }
    }
}
