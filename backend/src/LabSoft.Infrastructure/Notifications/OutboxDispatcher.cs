using System.Text.Json;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace LabSoft.Infrastructure.Notifications;

public sealed class OutboxDispatcher(
    AppDbContext db, IMailSender mail, ReceiptRenderer renderer, TimeProvider clock,
    ILogger<OutboxDispatcher> logger)
{
    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        IMailSession? session = null;
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            for (var index = 0; index < 50; index++)
            {
                var message = await ClaimAsync(cancellationToken);
                if (message is null) break;
                try
                {
                    await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
                    await db.Database.ExecuteSqlRawAsync("SELECT set_config('app.bypass_rls', 'on', true)", cancellationToken);
                    if (message.Attempts > 8)
                    {
                        message.Attempts = 8;
                        await MarkFailedAsync(message, cancellationToken);
                    }
                    else
                    {
                        try
                        {
                            var rendered = await renderer.RenderAsync(message, cancellationToken);
                            session ??= await mail.OpenAsync(cancellationToken);
                            await session.SendAsync(rendered, cancellationToken);
                            message.Status = NotificationStatus.Sent;
                            message.SentAt = clock.GetUtcNow().UtcDateTime;
                            message.LastError = null;
                        }
                        catch (Exception exception) when (exception is not OperationCanceledException)
                        {
                            logger.LogError(exception, "Notification {OutboxId} delivery failed", message.Id);
                            if (session is not null)
                            {
                                await session.DisposeAsync();
                                session = null;
                            }
                            message.LastError = exception.Message[..Math.Min(exception.Message.Length, 500)];
                            if (message.Attempts >= 8) await MarkFailedAsync(message, cancellationToken);
                        }
                    }
                    await db.SaveChangesAsync(cancellationToken);
                    await tx.CommitAsync(cancellationToken);
                }
                finally
                {
                    await AdvisoryLockAsync(message.Id, release: true, CancellationToken.None);
                    db.ChangeTracker.Clear();
                }
            }
        }
        finally
        {
            if (session is not null) await session.DisposeAsync();
            await db.Database.CloseConnectionAsync();
        }
    }

    private async Task<NotificationOutboxMessage?> ClaimAsync(CancellationToken cancellationToken)
    {
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        var message = await db.NotificationOutbox.FromSqlInterpolated($"""
            SELECT * FROM notification_outbox
            WHERE status = 'Pending' AND next_attempt_at <= {now}
            ORDER BY next_attempt_at, id LIMIT 1 FOR UPDATE SKIP LOCKED
            """).SingleOrDefaultAsync(cancellationToken);
        if (message is null) return null;
        if (!await AdvisoryLockAsync(message.Id, release: false, cancellationToken)) return null;
        try
        {
            // Persist the attempt before SMTP; the session lock survives the commit until the outcome is saved.
            message.Attempts++;
            message.LastError = "Delivery outcome unknown: attempt interrupted.";
            message.NextAttemptAt = now.AddMinutes(Math.Min(Math.Pow(2, message.Attempts), 1440));
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return message;
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None);
            await AdvisoryLockAsync(message.Id, release: true, CancellationToken.None);
            throw;
        }
    }

    private async Task<bool> AdvisoryLockAsync(Guid id, bool release, CancellationToken cancellationToken)
    {
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = release
            ? "SELECT pg_advisory_unlock(hashtextextended(@id, 0))"
            : "SELECT pg_try_advisory_lock(hashtextextended(@id, 0))";
        command.Parameters.AddWithValue("id", id.ToString("D"));
        return (bool)(await command.ExecuteScalarAsync(cancellationToken)
            ?? throw new InvalidOperationException("Advisory lock returned no result."));
    }

    private async Task MarkFailedAsync(NotificationOutboxMessage message, CancellationToken cancellationToken)
    {
        message.Status = NotificationStatus.Failed;
        logger.LogError("Notification {OutboxId} permanently failed after 8 attempts", message.Id);
        if (message.Template == "OutboxFailure") return;
        var administrators = await db.StaffUsers.AsNoTracking()
            .Where(user => user.IsActive && user.IsSuperAdmin)
            .Select(user => user.Email).ToListAsync(cancellationToken);
        foreach (var address in administrators)
            db.NotificationOutbox.Add(new NotificationOutboxMessage
            {
                DedupeKey = $"outbox-failed:{message.Id}:{address}",
                Template = "OutboxFailure", ToAddress = address,
                Payload = JsonSerializer.SerializeToDocument(new { failedId = message.Id })
            });
    }
}
