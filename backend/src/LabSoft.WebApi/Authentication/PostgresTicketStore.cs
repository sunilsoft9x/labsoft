using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace LabSoft.WebApi.Authentication;

public sealed class PostgresTicketStore(IConfiguration configuration, IDataProtectionProvider protectionProvider) : ITicketStore
{
    // Resolved on use, so requests that never touch a session (e.g. /health) do not need a database.
    // ConnectionStrings:DbFile (a Docker secret) counts too: production never sets ConnectionStrings:Db.
    private string ConnectionString => LabSoft.WebApi.Hosting.HostingConfiguration.ResolveConnectionString(configuration)
        ?? throw new InvalidOperationException("ConnectionStrings:Db (or ConnectionStrings:DbFile) is required.");

    public const string AbsoluteExpiryKey = "labsoft.absolute-expiry";
    private readonly IDataProtector protector = protectionProvider.CreateProtector("LabSoft.AuthSessions.v1");

    public async Task<string> StoreAsync(AuthenticationTicket ticket)
    {
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "INSERT INTO auth_sessions (session_key, ticket, expires_at) VALUES (@key, @ticket, @expires)", connection);
        AddParameters(command, key, ticket);
        await command.ExecuteNonQueryAsync();
        return key;
    }

    public async Task RenewAsync(string key, AuthenticationTicket ticket)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "UPDATE auth_sessions SET ticket = @ticket, expires_at = @expires WHERE session_key = @key AND expires_at > now()", connection);
        AddParameters(command, key, ticket);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<AuthenticationTicket?> RetrieveAsync(string key)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT ticket FROM auth_sessions WHERE session_key = @key AND expires_at > now()", connection);
        command.Parameters.AddWithValue("key", key);
        var bytes = await command.ExecuteScalarAsync() as byte[];
        return bytes is null ? null : TicketSerializer.Default.Deserialize(protector.Unprotect(bytes));
    }

    public async Task RemoveAsync(string key)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("DELETE FROM auth_sessions WHERE session_key = @key", connection);
        command.Parameters.AddWithValue("key", key);
        await command.ExecuteNonQueryAsync();
    }

    private void AddParameters(NpgsqlCommand command, string key, AuthenticationTicket ticket)
    {
        var expiry = ticket.Properties.ExpiresUtc
            ?? throw new InvalidOperationException("The authentication ticket must have an expiry.");
        if (!ticket.Properties.Items.TryGetValue(AbsoluteExpiryKey, out var value) ||
            !DateTimeOffset.TryParse(value, out var absoluteExpiry))
        {
            throw new InvalidOperationException("The authentication ticket must have an absolute expiry.");
        }

        command.Parameters.AddWithValue("key", key);
        command.Parameters.AddWithValue("ticket", protector.Protect(TicketSerializer.Default.Serialize(ticket)));
        command.Parameters.AddWithValue("expires", (expiry < absoluteExpiry ? expiry : absoluteExpiry).UtcDateTime);
    }
}
