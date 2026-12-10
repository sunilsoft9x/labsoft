using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace LabSoft.Infrastructure.Persistence;

public sealed record DatabaseScope(IReadOnlyCollection<Guid> LabIds, bool BypassRls, Guid? StudentId = null, Guid? UserId = null);

public sealed class TxRunner(AppDbContext db, ILogger<TxRunner> logger)
{
    private const int MaxRetries = 3;

    public async Task<T> RunAsync<T>(
        DatabaseScope scope,
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default,
        Func<T, bool>? shouldCommit = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(operation);

        for (var attempt = 1; ; attempt++)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                var labIds = string.Join(
                    ',',
                    scope.LabIds.Order().Select(labId => labId.ToString("D")));
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT set_config('app.lab_ids', {labIds}, true)",
                    cancellationToken);
                var bypassRls = scope.BypassRls ? "on" : "off";
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT set_config('app.bypass_rls', {bypassRls}, true)",
                    cancellationToken);
                var studentId = scope.StudentId?.ToString("D") ?? string.Empty;
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT set_config('app.student_id', {studentId}, true)",
                    cancellationToken);
                var userId = scope.UserId?.ToString("D") ?? string.Empty;
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT set_config('app.user_id', {userId}, true)",
                    cancellationToken);

                var result = await operation(cancellationToken);
                if (shouldCommit is null || shouldCommit(result))
                {
                    await transaction.CommitAsync(cancellationToken);
                }
                else
                {
                    await transaction.RollbackAsync(cancellationToken);
                }

                return result;
            }
            catch (Exception exception) when (attempt <= MaxRetries && IsRetryable(exception))
            {
                logger.LogWarning(
                    exception,
                    "Retrying transaction after PostgreSQL {SqlState} failure (retry {Retry} of {MaxRetries}).",
                    FindPostgresException(exception)!.SqlState,
                    attempt,
                    MaxRetries);
                await transaction.RollbackAsync(CancellationToken.None);
                db.ChangeTracker.Clear();
                await Task.Delay(Random.Shared.Next(20, 101), cancellationToken);
            }
        }
    }

    private static bool IsRetryable(Exception exception)
    {
        var postgresException = FindPostgresException(exception);
        return postgresException?.SqlState is PostgresErrorCodes.SerializationFailure
            or PostgresErrorCodes.DeadlockDetected;
    }

    private static PostgresException? FindPostgresException(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException postgresException)
            {
                return postgresException;
            }
        }

        return null;
    }
}
