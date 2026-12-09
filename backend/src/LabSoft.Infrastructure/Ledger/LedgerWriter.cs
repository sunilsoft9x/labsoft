using System.Net;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.Infrastructure.Ledger;

public sealed class LedgerWriter(AppDbContext db)
{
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

        var previousHash = await db.StockLedger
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
        db.StockLedger.Add(row);
        return row;
    }
}
