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
    public async Task DaysRequest_EditApprovalHandoverAndExtension()
    {
        var itemId = Guid.CreateVersion7();
        await using (var db = NewOwnerContext())
        {
            db.Units.Add(new Unit { Code = "pcs", Label = "pieces" });
            var item = new Item
            {
                Id = itemId, LabId = labId, Sku = "DAYS-ITEM", Name = "Days item", Category = "Test",
                Kind = ItemKind.Returnable, Tracking = ItemTracking.Bulk, UnitCode = "pcs", MaxQtyPerStudent = 3
            };
            db.Items.Add(item);
            await db.SaveChangesAsync();
            await new LedgerWriter(db).ApplyAsync(item, null, StockAction.OpeningBalance, 10, 10,
                "test", itemId, departmentId, actorId: staffId);
            await db.SaveChangesAsync();
        }

        using var requester = CreateClient();
        using var incharge = CreateClient();
        using var admin = CreateClient();
        using var attendant = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(requester, IssueToken("instructor@chitkara.edu.in", "days-instructor"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(incharge, IssueToken("staff@chitkara.edu.in", "days-incharge"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(admin, IssueToken("admin@chitkara.edu.in", "days-admin"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(attendant, IssueToken("attendant@chitkara.edu.in", "days-attendant"))).StatusCode);
        var created = await Mutate(requester, HttpMethod.Post, $"/api/labs/{labId}/issue-requests",
            new { studentId, identificationMethod = "RollNoTyped", durationDays = 7, lines = new[] { new { itemId, qty = 3 } } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var response = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = response.GetProperty("id").GetGuid();
        var path = $"/api/issue-requests/{id}";
        await using (var db = NewOwnerContext())
        {
            Assert.Equal(10, (await db.Items.SingleAsync(i => i.Id == itemId)).AvailableQty);
            Assert.Empty(await db.IssueLines.Where(l => l.IssueId == id).ToListAsync());
            Assert.Empty(await db.StockLedger.Where(l => l.ItemId == itemId && l.Action == StockAction.Issue).ToListAsync());
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await Mutate(requester, HttpMethod.Post, $"{path}/approve")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Mutate(admin, HttpMethod.Post, $"{path}/approve")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Mutate(requester, HttpMethod.Put, path,
            new { durationDays = 7, lines = new[] { new { itemId, qty = 2 } } })).StatusCode);
        await using (var db = NewOwnerContext())
            Assert.Equal(IssueStatus.Approved, (await db.Issues.SingleAsync(i => i.Id == id)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await Mutate(admin, HttpMethod.Put, path,
            new { durationDays = 7, lines = new[] { new { itemId, qty = 3 } } })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Mutate(requester, HttpMethod.Put, path,
            new { durationDays = 7, lines = new[] { new { itemId, qty = 3 } } })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Mutate(admin, HttpMethod.Post, $"{path}/approve")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Mutate(incharge, HttpMethod.Post, $"{path}/approve")).StatusCode);
        await using (var db = NewOwnerContext())
        {
            Assert.Equal(10, (await db.Items.SingleAsync(i => i.Id == itemId)).AvailableQty);
            Assert.Empty(await db.IssueLines.Where(l => l.IssueId == id).ToListAsync());
        }
        Assert.Equal(HttpStatusCode.Created, (await Mutate(attendant, HttpMethod.Post, $"/api/labs/{labId}/issues",
            new { studentId, identificationMethod = "RollNoTyped", lines = new[] { new { itemId, qty = 1 } } })).StatusCode);
        var overLimit = await Mutate(attendant, HttpMethod.Post, $"{path}/handover",
            new { lines = new[] { new { itemId, qty = 3 } } });
        Assert.Equal(HttpStatusCode.Conflict, overLimit.StatusCode);
        var problem = await overLimit.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("limit_exceeded", problem.GetProperty("title").GetString());
        Assert.Equal(1, problem.GetProperty("outstanding").GetDecimal());
        Assert.Equal(HttpStatusCode.OK, (await Mutate(attendant, HttpMethod.Post, $"{path}/handover",
            new { lines = new[] { new { itemId, qty = 2 } } })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Mutate(attendant, HttpMethod.Post, $"{path}/handover",
            new { lines = new[] { new { itemId, qty = 1 } } })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Mutate(incharge, HttpMethod.Post, $"/api/issues/{id}/extend", new { days = 54 })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Mutate(incharge, HttpMethod.Post, $"/api/issues/{id}/extend", new { days = 1 })).StatusCode);
        await using (var db = NewOwnerContext())
        {
            Assert.Equal(7, (await db.Items.SingleAsync(i => i.Id == itemId)).AvailableQty);
            Assert.Single(await db.IssueLines.Where(l => l.IssueId == id).ToListAsync());
            Assert.Equal(2, await db.StockLedger.CountAsync(l => l.ItemId == itemId && l.Action == StockAction.Issue));
            Assert.Single(await db.NotificationOutbox.Where(o => o.DedupeKey == $"issue-receipt:{id}").ToListAsync());
            Assert.Equal(3, await db.AdminAuditLog.CountAsync(a => a.EntityId == id && a.Action == "issue_request.edit"));
            Assert.Equal(4, await db.NotificationOutbox.CountAsync(o => o.Template == "DaysApproved"));
        }
    }

    [Fact]
    public async Task DaysRequest_RequesterWithApprovalPermissionCannotApproveOwnRequest()
    {
        var itemId = Guid.CreateVersion7();
        await using (var db = NewOwnerContext())
        {
            db.Units.Add(new Unit { Code = "pcs", Label = "pieces" });
            db.Items.Add(new Item { Id = itemId, LabId = labId, Sku = "SELF", Name = "Item", Category = "Test",
                Kind = ItemKind.Returnable, Tracking = ItemTracking.Bulk, UnitCode = "pcs" });
            await db.SaveChangesAsync();
        }
        using var incharge = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(incharge, IssueToken("staff@chitkara.edu.in", "self-incharge"))).StatusCode);
        var created = await Mutate(incharge, HttpMethod.Post, $"/api/labs/{labId}/issue-requests",
            new { studentId, identificationMethod = "RollNoTyped", durationDays = 7, lines = new[] { new { itemId, qty = 1 } } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Conflict, (await Mutate(incharge, HttpMethod.Post, $"/api/issue-requests/{id}/approve")).StatusCode);
        using var instructor = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(instructor, IssueToken("instructor@chitkara.edu.in", "cancel-instructor"))).StatusCode);
        var ownRequest = await Mutate(instructor, HttpMethod.Post, $"/api/labs/{labId}/issue-requests",
            new { studentId, identificationMethod = "RollNoTyped", durationDays = 7, lines = new[] { new { itemId, qty = 1 } } });
        Assert.Equal(HttpStatusCode.Created, ownRequest.StatusCode);
        var ownId = (await ownRequest.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await Mutate(instructor, HttpMethod.Post, $"/api/issue-requests/{ownId}/cancel")).StatusCode);
    }
}
