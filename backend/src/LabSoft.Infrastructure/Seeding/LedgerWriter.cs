using System.Security.Cryptography;
using System.Text.Json;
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

        var createdAt = DateTime.UtcNow;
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

        row.RowHash = HashRow(row);
        item.TotalQty = totalAfter;
        item.AvailableQty = availableAfter;
        db.StockLedger.Add(row);
    }

    private static byte[] HashRow(StockLedgerEntry row)
    {
        var canonicalRow = JsonSerializer.SerializeToUtf8Bytes(new
        {
            row.LabId,
            row.DepartmentId,
            row.ItemId,
            row.AssetUnitId,
            Action = row.Action.ToString(),
            row.DeltaTotal,
            row.DeltaAvailable,
            row.TotalAfter,
            row.AvailableAfter,
            row.ReferenceType,
            row.ReferenceId,
            row.ActorId,
            row.ClientIp,
            row.Notes,
            row.CreatedAt
        });

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(row.PreviousHash);
        hash.AppendData(canonicalRow);
        return hash.GetHashAndReset();
    }
}
