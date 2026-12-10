using System.Net;
using System.Text.Json;
using LabSoft.Infrastructure.Persistence;
using LabSoft.WebApi.Hosting;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;

namespace LabSoft.Api.Tests;

/// <summary>T-32: readiness probe used by the container health checks, and the secret-file plumbing.</summary>
public sealed class HealthReadyTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:18.7-bookworm")
        .WithDatabase("labsoft").WithUsername("labsoft_owner").WithPassword("labsoft_test_password").Build();
    private readonly string secretsDir = Directory.CreateTempSubdirectory("labsoft-secrets-").FullName;
    private string ownerConnection = null!;
    private string appConnectionFile = null!;

    public async Task InitializeAsync()
    {
        await postgres.StartAsync();
        ownerConnection = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(ownerConnection).UseSnakeCaseNamingConvention().Options;
        await using (var db = new AppDbContext(options))
        {
            await db.Database.MigrateAsync();
        }

        // A quote and a backslash prove the password is passed as a quoted literal, not spliced into SQL.
        var passwordFile = Path.Combine(secretsDir, "pg_app_password");
        await File.WriteAllTextAsync(passwordFile, "s3cret'with\\quote-0123456789\n");
        await HostingConfiguration.SetAppRolePasswordAsync(ownerConnection, passwordFile);

        appConnectionFile = Path.Combine(secretsDir, "db_app_conn");
        var appConnection = new NpgsqlConnectionStringBuilder(ownerConnection)
        {
            Username = "labsoft_app",
            Password = "s3cret'with\\quote-0123456789"
        }.ConnectionString;
        await File.WriteAllTextAsync(appConnectionFile, appConnection + "\n");
    }

    public async Task DisposeAsync()
    {
        await postgres.DisposeAsync();
        Directory.Delete(secretsDir, recursive: true);
    }

    private WebApplicationFactory<Program> CreateFactory(IDictionary<string, string?> settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings));
            builder.ConfigureServices(services =>
                services.Remove(services.Single(d => d.ImplementationType == typeof(LabSoft.WebApi.OutboxScheduler))));
        });

    private Dictionary<string, string?> FileSettings() => new()
    {
        [HostingConfiguration.ConnectionStringFileKey] = appConnectionFile,
        ["DataProtection:KeysPath"] = Path.Combine(secretsDir, "keys"),
        ["Smtp:Host"] = "localhost",
        ["Smtp:From"] = "labsoft-noreply@chitkara.edu.in"
    };

    [Fact]
    public async Task Ready_IsOkForAppRoleReadingConnectionStringFromSecretFile()
    {
        await using var factory = CreateFactory(FileSettings());
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Healthy", body.RootElement.GetProperty("status").GetString());
        Assert.Equal("Healthy", body.RootElement.GetProperty("checks").GetProperty("database").GetProperty("status").GetString());
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Ready_ReportsOutboxLagAsDegradedButStaysReady()
    {
        await using (var connection = new NpgsqlConnection(ownerConnection))
        {
            await connection.OpenAsync();
            await using var insert = new NpgsqlCommand("""
                INSERT INTO notification_outbox (id, dedupe_key, template, to_addr, cc_addrs, payload, status, attempts, next_attempt_at, created_at)
                VALUES (gen_random_uuid(), 'health-lag', 'Receipt', 'someone@chitkara.edu.in', '{}', '{}'::jsonb, 'Pending', 0, now(), now() - interval '2 hours')
                """, connection);
            await insert.ExecuteNonQueryAsync();
        }

        try
        {
            await using var factory = CreateFactory(FileSettings());
            using var client = factory.CreateClient();

            var response = await client.GetAsync("/health/ready");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("Degraded", body.RootElement.GetProperty("status").GetString());
            Assert.Equal("Degraded", body.RootElement.GetProperty("checks").GetProperty("outbox").GetProperty("status").GetString());
        }
        finally
        {
            await using var connection = new NpgsqlConnection(ownerConnection);
            await connection.OpenAsync();
            await using var delete = new NpgsqlCommand("DELETE FROM notification_outbox WHERE dedupe_key = 'health-lag'", connection);
            await delete.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task Ready_Is503WhenDatabaseUnreachable_WhileLiveStaysOk()
    {
        var settings = FileSettings();
        settings["ConnectionStrings:Db"] = "Host=127.0.0.1;Port=1;Database=unavailable;Username=unavailable;Password=unavailable;Timeout=2";
        await using var factory = CreateFactory(settings);
        using var client = factory.CreateClient();

        var ready = await client.GetAsync("/health/ready");
        var live = await client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        var text = await ready.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Password", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }

    [Fact]
    public async Task Ready_Is503BeforeMigrations()
    {
        await using (var connection = new NpgsqlConnection(ownerConnection))
        {
            await connection.OpenAsync();
            await using var create = new NpgsqlCommand("CREATE DATABASE labsoft_empty", connection);
            await create.ExecuteNonQueryAsync();
        }

        var settings = FileSettings();
        settings["ConnectionStrings:Db"] = new NpgsqlConnectionStringBuilder(ownerConnection) { Database = "labsoft_empty" }.ConnectionString;
        await using var factory = CreateFactory(settings);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public void ConnectionString_InlineValueWinsOverFile_AndEmptyFileIsRejected()
    {
        var empty = Path.Combine(secretsDir, "empty");
        File.WriteAllText(empty, "  \n");
        var inline = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Db"] = "Host=inline",
            [HostingConfiguration.ConnectionStringFileKey] = empty
        }).Build();
        var fileOnly = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [HostingConfiguration.ConnectionStringFileKey] = empty
        }).Build();

        Assert.Equal("Host=inline", HostingConfiguration.ResolveConnectionString(inline));
        Assert.Throws<InvalidOperationException>(() => HostingConfiguration.ResolveConnectionString(fileOnly));
        Assert.Null(HostingConfiguration.ResolveConnectionString(new ConfigurationBuilder().Build()));
    }
}
