using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Ledger;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.Api.Tests;

public sealed partial class AuthenticationTests
{
    [Fact]
    public async Task ApplyingSupersededStocktake_Returns409ProblemDetails()
    {
        using var client = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(client, IssueToken())).StatusCode);

        var itemId = Guid.CreateVersion7();
        var firstStocktakeId = Guid.CreateVersion7();
        var secondStocktakeId = Guid.CreateVersion7();
        await using (var db = NewOwnerContext())
        {
            if (!await db.Units.AnyAsync(unit => unit.Code == "pcs"))
                db.Units.Add(new Unit { Code = "pcs", Label = "pieces", AllowsFraction = false });
            var item = new Item
            {
                Id = itemId, LabId = labId, Sku = "STOCKTAKE-API", Name = "Stocktake API item",
                Category = "Test", Kind = ItemKind.Returnable, Tracking = ItemTracking.Bulk, UnitCode = "pcs"
            };
            db.Items.Add(item);
            await new LedgerWriter(db).ApplyAsync(item, null, StockAction.OpeningBalance,
                5, 5, "Test", itemId, departmentId, staffId);
            await db.SaveChangesAsync();
            var snapshotSequence = await db.StockLedger.Where(entry => entry.ItemId == itemId)
                .MaxAsync(entry => entry.Sequence);
            var countedAt = DateTime.UtcNow;
            db.Stocktakes.AddRange(
                new Stocktake
                {
                    Id = firstStocktakeId, LabId = labId, CountedBy = staffId, CountedAt = countedAt
                },
                new Stocktake
                {
                    Id = secondStocktakeId, LabId = labId, CountedBy = staffId, CountedAt = countedAt
                });
            db.StocktakeLines.AddRange(
                new StocktakeLine
                {
                    StocktakeId = firstStocktakeId, ItemId = itemId, CountedQty = 4,
                    ExpectedAvailable = 5, SnapshotSequence = snapshotSequence
                },
                new StocktakeLine
                {
                    StocktakeId = secondStocktakeId, ItemId = itemId, CountedQty = 3,
                    ExpectedAvailable = 5, SnapshotSequence = snapshotSequence
                });
            await db.SaveChangesAsync();
        }

        var first = await Mutate(client, HttpMethod.Post,
            $"/api/stocktakes/{firstStocktakeId}/apply", new { reason = "First verified count" });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        var second = await Mutate(client, HttpMethod.Post,
            $"/api/stocktakes/{secondStocktakeId}/apply", new { reason = "Stale count" });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        var problem = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("stocktake_superseded", problem.GetProperty("title").GetString());

        await using var verify = NewOwnerContext();
        var finalItem = await verify.Items.AsNoTracking().SingleAsync(item => item.Id == itemId);
        Assert.Equal((4m, 4m), (finalItem.TotalQty, finalItem.AvailableQty));
        Assert.Equal(1, await verify.StockLedger.CountAsync(entry =>
            entry.ItemId == itemId && entry.Action == StockAction.StocktakeAdjustment));
    }
}
