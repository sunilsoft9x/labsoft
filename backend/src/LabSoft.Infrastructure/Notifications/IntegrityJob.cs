using System.Data;
using System.Security.Cryptography;
using System.Globalization;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Ledger;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LabSoft.Infrastructure.Notifications;

public sealed record IntegrityCheckResult(int LedgerRowsChecked, IReadOnlyList<string> Findings)
{
    public bool IsValid => Findings.Count == 0;
}

public sealed class IntegrityJob(
    AppDbContext db, TimeProvider clock, ILogger<IntegrityJob> logger)
{
    private static readonly TimeZoneInfo Ist = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");

    public async Task<IntegrityCheckResult> RunAsync(CancellationToken cancellationToken = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.RepeatableRead, cancellationToken);
        await db.Database.ExecuteSqlRawAsync(
            "SELECT set_config('app.bypass_rls', 'on', true)", cancellationToken);

        var findings = new List<string>();
        var ledgerRowsChecked = 0;
        Guid? currentItemId = null;
        var previousHash = new byte[32];
        await foreach (var row in db.StockLedger.AsNoTracking()
            .OrderBy(entry => entry.ItemId)
            .ThenBy(entry => entry.Sequence)
            .AsAsyncEnumerable()
            .WithCancellation(cancellationToken))
        {
            if (currentItemId != row.ItemId)
            {
                currentItemId = row.ItemId;
                previousHash = new byte[32];
            }

            ledgerRowsChecked++;
            var computedHash = LedgerHash.Compute(previousHash, row);
            if (!CryptographicOperations.FixedTimeEquals(row.PreviousHash, previousHash))
                findings.Add($"Ledger row {row.Sequence} has an invalid previous hash.");
            if (!CryptographicOperations.FixedTimeEquals(row.RowHash, computedHash))
                findings.Add($"Ledger row {row.Sequence} has an invalid row hash.");
            previousHash = computedHash;
        }

        var openIssueOut = await db.IssueLines.AsNoTracking()
            .Where(line => line.LineStatus == IssueLineStatus.Open)
            .GroupBy(line => line.ItemId)
            .Select(group => new
            {
                ItemId = group.Key,
                Quantity = group.Sum(line =>
                    line.QuantityIssued - line.QuantityReturned - line.QuantityConsumed - line.QuantityIncident)
            })
            .ToDictionaryAsync(group => group.ItemId, group => group.Quantity, cancellationToken);
        var reportedIncidentOut = await (
            from incident in db.Incidents.AsNoTracking()
            join line in db.IssueLines.AsNoTracking() on incident.IssueLineId equals line.Id
            where incident.Status == IncidentStatus.Reported
            group incident by line.ItemId into grouped
            select new { ItemId = grouped.Key, Quantity = grouped.Sum(incident => incident.Quantity) })
            .ToDictionaryAsync(grouped => grouped.ItemId, grouped => grouped.Quantity, cancellationToken);
        var items = await db.Items.AsNoTracking()
            .Select(item => new { item.Id, item.TotalQty, item.AvailableQty })
            .ToListAsync(cancellationToken);
        foreach (var item in items)
        {
            var actualOut = item.TotalQty - item.AvailableQty;
            var expectedOut = openIssueOut.GetValueOrDefault(item.Id) +
                reportedIncidentOut.GetValueOrDefault(item.Id);
            if (actualOut != expectedOut)
                findings.Add(
                    $"Item {item.Id} violates conservation: stock out {actualOut}, open issues and incidents {expectedOut}.");
        }

        var result = new IntegrityCheckResult(ledgerRowsChecked, findings);
        if (result.IsValid)
        {
            logger.LogInformation("Nightly stock integrity check passed for {LedgerRowsChecked} ledger rows and {ItemCount} items.",
                ledgerRowsChecked, items.Count);
        }
        else
        {
            logger.LogError("Nightly stock integrity check found {FindingCount} violations.", findings.Count);
            var now = clock.GetUtcNow().UtcDateTime;
            var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now, Ist))
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var administrators = await db.StaffUsers.AsNoTracking()
                .Where(user => user.IsActive && user.IsSuperAdmin)
                .OrderBy(user => user.Id)
                .Select(user => new { user.Id, user.Email })
                .ToListAsync(cancellationToken);
            var outbox = new Outbox(db);
            foreach (var administrator in administrators)
            {
                await outbox.EnqueuePayloadAsync(
                    $"integrity-failed:{localDate}:{administrator.Id:D}",
                    "IntegrityAlert",
                    administrator.Email,
                    [],
                    new
                    {
                        checkedAt = now,
                        findingCount = findings.Count,
                        findings = findings.Take(100).ToArray()
                    },
                    now,
                    cancellationToken);
            }
            if (administrators.Count == 0)
                logger.LogError("Integrity failures could not be emailed because no active SuperAdmin exists.");
        }

        await transaction.CommitAsync(cancellationToken);
        return result;
    }
}
