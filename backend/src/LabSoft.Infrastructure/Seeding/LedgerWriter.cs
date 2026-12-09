using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.Infrastructure.Seeding;

public sealed class LedgerWriter(AppDbContext db)
{
    public async Task ApplyOpeningBalanceAsync(
        Item item,
        Guid departmentId,
        decimal quantity,
        string notes,
        CancellationToken cancellationToken = default)
    {
        if (quantity <= 0)
        {
            throw new SeedException("An opening balance must be greater than zero.");
        }

        var totalAfter = item.TotalQty + quantity;
        var availableAfter = item.AvailableQty + quantity;
        if (totalAfter < 0 || availableAfter < 0 || availableAfter > totalAfter)
        {
            throw new SeedException($"Opening balance would violate stock bounds for item '{item.Sku}'.");
        }

        var previousHash = await db.StockLedger
            .Where(entry => entry.ItemId == item.Id)
            .OrderByDescending(entry => entry.Sequence)
            .Select(entry => entry.RowHash)
            .FirstOrDefaultAsync(cancellationToken) ?? new byte[32];

        var now = DateTime.UtcNow;
        var createdAt = new DateTime(now.Ticks - now.Ticks % 10, DateTimeKind.Utc);
        var referenceId = Guid.CreateVersion7();
        var row = new StockLedgerEntry
        {
            LabId = item.LabId,
            DepartmentId = departmentId,
            ItemId = item.Id,
            Action = StockAction.OpeningBalance,
            DeltaTotal = quantity,
            DeltaAvailable = quantity,
            TotalAfter = totalAfter,
            AvailableAfter = availableAfter,
            ReferenceType = "Seed",
            ReferenceId = referenceId,
            Notes = notes,
            CreatedAt = createdAt,
            PreviousHash = previousHash,
            RowHash = []
        };

        row.RowHash = LedgerHash.Compute(previousHash, row);
        item.TotalQty = totalAfter;
        item.AvailableQty = availableAfter;
        db.StockLedger.Add(row);
    }
}
