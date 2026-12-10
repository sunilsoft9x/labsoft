using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.Infrastructure.Notifications;

public sealed class Outbox(AppDbContext db)
{
    public async Task EnqueueAsync(string dedupeKey, string template, string to, Guid issueId,
        CancellationToken cancellationToken = default)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Enqueueing mail requires an active transaction.");

        var id = Guid.CreateVersion7();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO notification_outbox (id, dedupe_key, template, to_addr, cc_addrs, payload)
            VALUES ({id}, {dedupeKey}, {template}, {to}, ARRAY[]::text[], jsonb_build_object('issueId', {issueId}))
            ON CONFLICT (dedupe_key) DO NOTHING
            """, cancellationToken);
    }

    public async Task EnqueueIncidentReportedAsync(
        string dedupeKey, string to, Guid incidentId, IReadOnlyCollection<string> ccAddresses,
        CancellationToken cancellationToken = default)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Enqueueing mail requires an active transaction.");

        var id = Guid.CreateVersion7();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO notification_outbox (id, dedupe_key, template, to_addr, cc_addrs, payload)
            VALUES ({id}, {dedupeKey}, 'IncidentReported', {to}, {ccAddresses.ToArray()},
                    jsonb_build_object('incidentId', {incidentId}))
            ON CONFLICT (dedupe_key) DO NOTHING
            """, cancellationToken);
    }
}
