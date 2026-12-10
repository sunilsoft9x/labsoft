using System.Globalization;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LabSoft.Infrastructure.Notifications;

public sealed class LowStockDigestJob(
    AppDbContext db, TimeProvider clock, ILogger<LowStockDigestJob> logger)
{
    private static readonly TimeZoneInfo Ist = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync(
            "SELECT set_config('app.bypass_rls', 'on', true)", cancellationToken);

        var now = clock.GetUtcNow().UtcDateTime;
        var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now, Ist))
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var labs = await db.Labs.AsNoTracking()
            .Where(lab => lab.Status == LabStatus.Active)
            .OrderBy(lab => lab.Id)
            .Select(lab => new { lab.Id, lab.Name })
            .ToListAsync(cancellationToken);
        var outbox = new Outbox(db);

        foreach (var lab in labs)
        {
            var digestPrefix = $"lowstock:{lab.Id:D}:";
            var lastDigestAt = await db.NotificationOutbox.AsNoTracking()
                .Where(message => message.Template == "LowStockDigest" &&
                    message.DedupeKey.StartsWith(digestPrefix))
                .OrderByDescending(message => message.CreatedAt)
                .Select(message => (DateTime?)message.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken);

            var itemsQuery = db.Items.AsNoTracking()
                .Where(item => item.LabId == lab.Id && item.IsActive && item.BelowThresholdSince != null);
            if (lastDigestAt is DateTime previousDigestAt)
                itemsQuery = itemsQuery.Where(item => item.BelowThresholdSince > previousDigestAt);
            var items = await itemsQuery.OrderBy(item => item.Name).ThenBy(item => item.Id)
                .Select(item => new
                {
                    item.Id,
                    item.Sku,
                    item.Name,
                    item.UnitCode,
                    item.AvailableQty,
                    item.MinThreshold,
                    CrossedAt = item.BelowThresholdSince
                })
                .ToListAsync(cancellationToken);
            if (items.Count == 0) continue;

            var incharges = await (
                from role in db.StaffLabRoles.AsNoTracking()
                join user in db.StaffUsers.AsNoTracking() on role.UserId equals user.Id
                where role.LabId == lab.Id && role.Role == LabRole.LabIncharge && user.IsActive
                orderby user.Email
                select user.Email)
                .Distinct()
                .ToListAsync(cancellationToken);
            if (incharges.Count == 0)
            {
                logger.LogWarning(
                    "Low-stock digest for lab {LabId} was not queued because it has no active Incharge.",
                    lab.Id);
                continue;
            }

            var itemIds = items.Select(item => item.Id).ToArray();
            var burnTotals = await db.StockLedger.AsNoTracking()
                .Where(entry => itemIds.Contains(entry.ItemId) &&
                    entry.Action == StockAction.Consume &&
                    entry.CreatedAt >= now.AddDays(-30) && entry.CreatedAt <= now)
                .GroupBy(entry => entry.ItemId)
                .Select(group => new { ItemId = group.Key, Quantity = group.Sum(entry => -entry.DeltaTotal) })
                .ToDictionaryAsync(entry => entry.ItemId, entry => entry.Quantity, cancellationToken);

            var digestItems = items.Select(item => new
            {
                item.Sku,
                item.Name,
                item.UnitCode,
                availableQty = item.AvailableQty,
                minThreshold = item.MinThreshold,
                crossedAt = item.CrossedAt,
                burnRatePerDay = burnTotals.GetValueOrDefault(item.Id) / 30m,
                purchaseOrderUrl = $"/purchase-orders?labId={lab.Id:D}"
            }).ToArray();
            await outbox.EnqueuePayloadAsync(
                $"lowstock:{lab.Id:D}:{localDate}",
                "LowStockDigest",
                incharges[0],
                incharges.Skip(1).ToArray(),
                new { labName = lab.Name, date = localDate, items = digestItems },
                now,
                cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }
}
