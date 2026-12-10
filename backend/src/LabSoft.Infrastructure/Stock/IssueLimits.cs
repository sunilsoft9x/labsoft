using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.Infrastructure.Stock;

public sealed class IssueLimitExceededException(Item item, decimal outstanding)
    : Exception($"The limit for {item.Name} is {item.MaxQtyPerStudent}; {outstanding} is already out.")
{
    public Guid ItemId { get; } = item.Id;
    public string ItemName { get; } = item.Name;
    public decimal Limit { get; } = item.MaxQtyPerStudent!.Value;
    public decimal Outstanding { get; } = outstanding;
}

public static class IssueLimits
{
    public static async Task EnforceAsync(
        AppDbContext db, Guid labId, Guid studentId, IEnumerable<Item> items,
        IReadOnlyDictionary<Guid, decimal> basket, CancellationToken cancellationToken = default)
    {
        var limitedItems = items.Where(item => item.MaxQtyPerStudent is not null).ToArray();
        if (limitedItems.Length == 0) return;

        var ids = limitedItems.Select(item => item.Id).ToArray();
        var lines = await (
            from line in db.IssueLines.AsNoTracking()
            join issue in db.Issues.AsNoTracking() on line.IssueId equals issue.Id
            where line.LabId == labId && issue.StudentId == studentId &&
                line.LineStatus != IssueLineStatus.Closed && ids.Contains(line.ItemId)
            select line).ToListAsync(cancellationToken);
        var outstanding = lines.GroupBy(line => line.ItemId)
            .ToDictionary(group => group.Key, group => group.Sum(StockMath.Out));

        foreach (var item in limitedItems)
        {
            var quantityOut = outstanding.GetValueOrDefault(item.Id);
            if (quantityOut + basket[item.Id] > item.MaxQtyPerStudent)
                throw new IssueLimitExceededException(item, quantityOut);
        }
    }
}
