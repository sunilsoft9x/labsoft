using System.Text.Json;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.Infrastructure.Notifications;

public sealed class Outbox(AppDbContext db)
{
    public async Task EnqueuePayloadAsync(
        string dedupeKey, string template, string to, IReadOnlyCollection<string> ccAddresses,
        object payload, DateTime createdAt, CancellationToken cancellationToken = default)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Enqueueing mail requires an active transaction.");

        var id = Guid.CreateVersion7();
        var payloadJson = JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO notification_outbox (id, dedupe_key, template, to_addr, cc_addrs, payload, created_at)
            VALUES ({id}, {dedupeKey}, {template}, {to}, {ccAddresses.ToArray()}, {payloadJson}::jsonb, {createdAt})
            ON CONFLICT (dedupe_key) DO NOTHING
            """, cancellationToken);
    }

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

    public async Task EnqueueReminderAsync(string dedupeKey, string template, string to, Guid issueId,
        IReadOnlyCollection<string> ccAddresses, CancellationToken cancellationToken = default, int? overdueDays = null)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Enqueueing mail requires an active transaction.");

        var id = Guid.CreateVersion7();
        var daysOverdue = overdueDays ?? 0;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO notification_outbox (id, dedupe_key, template, to_addr, cc_addrs, payload)
            VALUES ({id}, {dedupeKey}, {template}, {to}, {ccAddresses.ToArray()},
                    jsonb_build_object('issueId', {issueId}) ||
                    CASE WHEN {daysOverdue} > 0
                         THEN jsonb_build_object('overdueDays', {daysOverdue})
                         ELSE jsonb_build_object() END)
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
