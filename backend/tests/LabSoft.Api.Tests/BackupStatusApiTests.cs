using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace LabSoft.Api.Tests;

public sealed class BackupStatusApiTests : IAsyncLifetime
{
    private const string HostToken = "test-backup-host-token";
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:18.7-bookworm")
        .WithDatabase("labsoft").WithUsername("labsoft_owner").WithPassword("labsoft_test_password").Build();
    private readonly string secretsDir = Directory.CreateTempSubdirectory("labsoft-backup-secrets-").FullName;
    private string tokenFile = null!;

    public async Task InitializeAsync()
    {
        await postgres.StartAsync();
        await using var db = CreateDbContext();
        await db.Database.MigrateAsync();
        tokenFile = Path.Combine(secretsDir, "backup_host_token");
        await File.WriteAllTextAsync(tokenFile, HostToken);
    }

    public async Task DisposeAsync()
    {
        await postgres.DisposeAsync();
        Directory.Delete(secretsDir, recursive: true);
    }

    [Fact]
    public async Task Post_RequiresHostToken_AndKeepsLastSuccessfulBackupAfterAFailure()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var unauthorized = await client.PostAsJsonAsync("/api/admin/backup-status", new
        {
            destination = "gdrive",
            ok = true,
            sizeBytes = 100L,
            fileName = "labsoft_20261210_010000.dump.age"
        });
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", HostToken);
        var successful = await client.PostAsJsonAsync("/api/admin/backup-status", new
        {
            destination = "gdrive",
            ok = true,
            sizeBytes = 100L,
            fileName = "labsoft_20261210_010000.dump.age"
        });
        Assert.Equal(HttpStatusCode.NoContent, successful.StatusCode);

        var failed = await client.PostAsJsonAsync("/api/admin/backup-status", new
        {
            destination = "gdrive",
            ok = false,
            sizeBytes = 100L,
            error = "remote check failed"
        });
        Assert.Equal(HttpStatusCode.NoContent, failed.StatusCode);

        await using var db = CreateDbContext();
        var status = await db.BackupDestinationStatuses.SingleAsync();
        Assert.False(status.LastAttemptOk);
        Assert.Equal("remote check failed", status.LastAttemptError);
        Assert.Equal("labsoft_20261210_010000.dump.age", status.LastSuccessFileName);
        Assert.Equal(100L, status.LastSuccessSizeBytes);
        Assert.NotNull(status.LastSuccessAt);
    }

    [Fact]
    public async Task Post_RejectsInvalidDestinationAndWrongToken()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "wrong-token");

        var wrongToken = await client.PostAsJsonAsync("/api/admin/backup-status", new
        {
            destination = "gdrive",
            ok = true,
            sizeBytes = 100L,
            fileName = "labsoft_20261210_010000.dump.age"
        });
        Assert.Equal(HttpStatusCode.Unauthorized, wrongToken.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", HostToken);
        var invalidDestination = await client.PostAsJsonAsync("/api/admin/backup-status", new
        {
            destination = "../gdrive",
            ok = true,
            sizeBytes = 100L,
            fileName = "labsoft_20261210_010000.dump.age"
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalidDestination.StatusCode);
    }

    [Fact]
    public async Task Get_RequiresAuthenticatedSuperAdmin()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/admin/backup-status");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private AppDbContext CreateDbContext() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseNpgsql(postgres.GetConnectionString())
        .UseSnakeCaseNamingConvention()
        .Options);

    private WebApplicationFactory<Program> CreateFactory() =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Db"] = postgres.GetConnectionString(),
                ["Backup:HostTokenFile"] = tokenFile,
                ["Authentication:MobileJwtSigningKey"] = Convert.ToBase64String(new byte[32]),
                ["DataProtection:KeysPath"] = Path.Combine(secretsDir, "keys"),
                ["Smtp:Host"] = "localhost",
                ["Smtp:From"] = "labsoft-noreply@chitkara.edu.in"
            }));
            builder.ConfigureServices(services =>
                services.Remove(services.Single(d => d.ImplementationType == typeof(LabSoft.WebApi.OutboxScheduler))));
        });
}
