using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.WebApi.Backups;

/// <summary>Validated backup worker result persisted for a destination.</summary>
public sealed record BackupStatusReport(
    string Destination,
    bool Ok,
    long SizeBytes,
    string? Error,
    string? FileName);

/// <summary>Latest backup attempt and most recent successful backup for one destination.</summary>
public sealed record BackupDestinationResponse(
    string Destination,
    bool LastAttemptOk,
    long LastAttemptSizeBytes,
    string? LastAttemptError,
    DateTimeOffset LastAttemptAt,
    string? LastSuccessFileName,
    long? LastSuccessSizeBytes,
    DateTimeOffset? LastSuccessAt);

public interface IBackupStatusService
{
    Task RecordAsync(BackupStatusReport report, CancellationToken cancellationToken);
    Task<IReadOnlyList<BackupDestinationResponse>> GetAllAsync(CancellationToken cancellationToken);
}

public sealed class BackupStatusService(AppDbContext db, TimeProvider clock) : IBackupStatusService
{
    public async Task RecordAsync(BackupStatusReport report, CancellationToken cancellationToken)
    {
        var status = await db.BackupDestinationStatuses.SingleOrDefaultAsync(
            item => item.Destination == report.Destination, cancellationToken);
        if (status is null)
        {
            status = new BackupDestinationStatus { Destination = report.Destination };
            db.BackupDestinationStatuses.Add(status);
        }

        var now = clock.GetUtcNow();
        status.LastAttemptOk = report.Ok;
        status.LastAttemptSizeBytes = report.SizeBytes;
        status.LastAttemptError = report.Ok ? null : report.Error;
        status.LastAttemptAt = now.UtcDateTime;
        if (report.Ok)
        {
            status.LastSuccessFileName = report.FileName;
            status.LastSuccessSizeBytes = report.SizeBytes;
            status.LastSuccessAt = now.UtcDateTime;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<BackupDestinationResponse>> GetAllAsync(CancellationToken cancellationToken)
    {
        var statuses = await db.BackupDestinationStatuses.AsNoTracking()
            .OrderBy(item => item.Destination)
            .ToListAsync(cancellationToken);

        return statuses.Select(item => new BackupDestinationResponse(
            item.Destination,
            item.LastAttemptOk,
            item.LastAttemptSizeBytes,
            item.LastAttemptError,
            new DateTimeOffset(DateTime.SpecifyKind(item.LastAttemptAt, DateTimeKind.Utc)),
            item.LastSuccessFileName,
            item.LastSuccessSizeBytes,
            item.LastSuccessAt is { } successAt
                ? new DateTimeOffset(DateTime.SpecifyKind(successAt, DateTimeKind.Utc))
                : null)).ToArray();
    }
}
