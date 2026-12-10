using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace LabSoft.WebApi.Hosting;

/// <summary>
/// Production hosting helpers for container deployment (Guide 6.1, Spec 7.6).
/// </summary>
public static class HostingConfiguration
{
    public const string ConnectionStringFileKey = "ConnectionStrings:DbFile";

    /// <summary>
    /// Resolves <c>ConnectionStrings:Db</c>, or reads it from the file named by <c>ConnectionStrings:DbFile</c>
    /// (a Docker secret such as <c>/run/secrets/db_app_conn</c>). An inline value wins.
    /// </summary>
    public static string? ResolveConnectionString(IConfiguration configuration)
    {
        var inline = configuration.GetConnectionString("Db");
        if (!string.IsNullOrWhiteSpace(inline))
        {
            return inline;
        }

        var file = configuration[ConnectionStringFileKey];
        if (string.IsNullOrWhiteSpace(file))
        {
            return null;
        }

        var value = File.ReadAllText(file).Trim();
        return value.Length == 0
            ? throw new InvalidOperationException($"{ConnectionStringFileKey} points to an empty file.")
            : value;
    }

    /// <summary>
    /// Sets the runtime role's password from a secret file during <c>migrate</c> (Guide 3: never in a migration).
    /// The literal is quoted by PostgreSQL's own <c>format(%L)</c>, so the secret cannot break out of the statement.
    /// </summary>
    public static async Task SetAppRolePasswordAsync(string ownerConnectionString, string passwordFile, CancellationToken ct = default)
    {
        var password = File.ReadAllText(passwordFile).Trim();
        if (password.Length < 16)
        {
            throw new InvalidOperationException("The labsoft_app password must be at least 16 characters.");
        }

        await using var connection = new NpgsqlConnection(ownerConnectionString);
        await connection.OpenAsync(ct);
        string statement;
        await using (var format = new NpgsqlCommand("SELECT format('ALTER ROLE labsoft_app WITH PASSWORD %L', @p)", connection))
        {
            format.Parameters.AddWithValue("p", password);
            statement = (string)(await format.ExecuteScalarAsync(ct))!;
        }

        await using var alter = new NpgsqlCommand(statement, connection);
        await alter.ExecuteNonQueryAsync(ct);
    }

    public static Task WriteReadinessResponse(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json";
        context.Response.Headers.CacheControl = "no-store";
        return context.Response.WriteAsync(JsonSerializer.Serialize(new
        {
            status = report.Status.ToString(),
            checks = report.Entries.ToDictionary(
                entry => entry.Key,
                entry => new { status = entry.Value.Status.ToString(), description = entry.Value.Description })
        }));
    }
}

/// <summary>Ready only when the runtime role can reach PostgreSQL and the schema is migrated.</summary>
public sealed class DatabaseReadinessCheck(IConfiguration configuration) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var connectionString = HostingConfiguration.ResolveConnectionString(configuration)
                ?? throw new InvalidOperationException("ConnectionStrings:Db is required.");
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(timeout.Token);
            await using var command = new NpgsqlCommand(
                "SELECT to_regclass('public.\"__EFMigrationsHistory\"') IS NOT NULL", connection);
            var migrated = (bool)(await command.ExecuteScalarAsync(timeout.Token))!;
            return migrated
                ? HealthCheckResult.Healthy("database reachable")
                : HealthCheckResult.Unhealthy("database not migrated");
        }
        catch (Exception exception) when (exception is NpgsqlException or OperationCanceledException or InvalidOperationException or IOException)
        {
            // Do not echo connection details; the type is enough for an operator.
            return HealthCheckResult.Unhealthy($"database unavailable ({exception.GetType().Name})");
        }
    }
}

/// <summary>
/// Outbox lag (Spec 7.6). A backlog older than the threshold reports Degraded: the API can still serve
/// requests, so the container stays ready, but the status is visible to the uptime check.
/// </summary>
public sealed class OutboxLagCheck(IConfiguration configuration, TimeProvider clock) : IHealthCheck
{
    public static readonly TimeSpan DefaultThreshold = TimeSpan.FromMinutes(30);

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var connectionString = HostingConfiguration.ResolveConnectionString(configuration)
                ?? throw new InvalidOperationException("ConnectionStrings:Db is required.");
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(timeout.Token);
            await using var command = new NpgsqlCommand(
                "SELECT min(created_at) FROM notification_outbox WHERE status = 'Pending'", connection);
            var oldest = await command.ExecuteScalarAsync(timeout.Token);
            if (oldest is not DateTime createdAt)
            {
                return HealthCheckResult.Healthy("outbox empty");
            }

            var threshold = configuration.GetValue("Health:OutboxLagMinutes", (int)DefaultThreshold.TotalMinutes);
            var lag = clock.GetUtcNow().UtcDateTime - DateTime.SpecifyKind(createdAt, DateTimeKind.Utc);
            return lag > TimeSpan.FromMinutes(threshold)
                ? HealthCheckResult.Degraded($"oldest pending mail is {(int)lag.TotalMinutes} min old")
                : HealthCheckResult.Healthy("outbox draining");
        }
        catch (Exception exception) when (exception is NpgsqlException or OperationCanceledException or InvalidOperationException or IOException)
        {
            return HealthCheckResult.Degraded($"outbox lag unknown ({exception.GetType().Name})");
        }
    }
}
