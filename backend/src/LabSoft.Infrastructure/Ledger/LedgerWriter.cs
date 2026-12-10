using System.Net;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.Infrastructure.Ledger;

public sealed class LedgerWriter(AppDbContext db)
{
    /// <summary>
    /// Applies a stock change and appends its ledger row. The caller must hold a row lock on the
    /// item (SELECT ... FOR UPDATE) for the whole transaction; the transaction runner in T-08/T-14
    /// is responsible for this. This writer does not lock the item.
    /// </summary>
    public async Task<StockLedgerEntry> ApplyAsync(
        Item item,
        AssetUnit? unit,
        StockAction action,
        decimal deltaTotal,
        decimal deltaAvailable,
        string referenceType,
        Guid referenceId,
        Guid departmentId,
        Guid? actorId = null,
        IPAddress? clientIp = null,
        string? notes = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentException.ThrowIfNullOrWhiteSpace(referenceType);
        if (db.Entry(item).State == EntityState.Detached)
        {
            throw new InvalidOperationException("The item must be tracked by the ledger writer's DbContext.");
        }

        if (unit is not null && (unit.ItemId != item.Id || unit.LabId != item.LabId))
        {
            throw new DomainException("The asset unit must belong to the item being changed.");
        }

        var totalAfter = item.TotalQty + deltaTotal;
        var availableAfter = item.AvailableQty + deltaAvailable;
        StockMath.ValidateStockBounds(totalAfter, availableAfter);

        var previousHash = db.StockLedger.Local
            .Where(entry => entry.ItemId == item.Id && db.Entry(entry).State == EntityState.Added)
            .LastOrDefault()?.RowHash;
        previousHash ??= await db.StockLedger
            .Where(entry => entry.ItemId == item.Id)
            .OrderByDescending(entry => entry.Sequence)
            .Select(entry => entry.RowHash)
            .FirstOrDefaultAsync(cancellationToken) ?? new byte[32];

        var now = DateTime.UtcNow;
        var createdAt = new DateTime(now.Ticks - now.Ticks % 10, DateTimeKind.Utc);
        var row = new StockLedgerEntry
        {
            LabId = item.LabId,
            DepartmentId = departmentId,
            ItemId = item.Id,
            AssetUnitId = unit?.Id,
            Action = action,
            DeltaTotal = deltaTotal,
            DeltaAvailable = deltaAvailable,
            TotalAfter = totalAfter,
            AvailableAfter = availableAfter,
            AvgCostAfter = item.AverageUnitCost,
            ReferenceType = referenceType,
            ReferenceId = referenceId,
            ActorId = actorId,
            ClientIp = clientIp,
            Notes = notes,
            CreatedAt = createdAt,
            PreviousHash = previousHash,
            RowHash = []
        };

        row.RowHash = LedgerHash.Compute(previousHash, row);
        item.TotalQty = totalAfter;
        item.AvailableQty = availableAfter;
        if (availableAfter < item.MinThreshold)
            item.BelowThresholdSince ??= createdAt;
        else
            item.BelowThresholdSince = null;
        db.StockLedger.Add(row);
        return row;
    }
}
