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
    public async Task StaffAndOverrides_EnforceHierarchySelfProtectionAuditAndImmediateCacheInvalidation()
    {
        using var admin = CreateClient();
        using var head = CreateClient();
        using var incharge = CreateClient();
        using var instructor = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(admin, IssueToken("admin@chitkara.edu.in", "gov-admin"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(head, IssueToken("head@chitkara.edu.in", "gov-head"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(incharge, IssueToken("staff@chitkara.edu.in", "gov-incharge"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(instructor, IssueToken("instructor@chitkara.edu.in", "gov-instructor"))).StatusCode);

        // Warm instructor permission cache before override is added.
        using (var unitBefore = await instructor.GetAsync("/api/me"))
        {
            Assert.Equal(HttpStatusCode.OK, unitBefore.StatusCode);
        }

        // Self-modification is rejected even for SuperAdmin / Incharge.
        var selfPut = await Mutate(incharge, HttpMethod.Put, $"/api/labs/{labId}/staff/{staffId}",
            new { role = "LabIncharge", overrides = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.Conflict, selfPut.StatusCode);
        Assert.Equal("self_modification_forbidden", (await selfPut.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());

        var selfAdminPut = await Mutate(admin, HttpMethod.Put, $"/api/labs/{labId}/staff/{adminId}",
            new { role = "LabIncharge", overrides = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.Conflict, selfAdminPut.StatusCode);

        // Reject non-grantable permissions at write time with 400.
        var nonGrantable = await Mutate(incharge, HttpMethod.Put, $"/api/labs/{labId}/staff/{instructorId}",
            new { role = "LabInstructor", overrides = new[] { new { permission = "issue.days.approve", effect = "grant" } } });
        Assert.Equal(HttpStatusCode.BadRequest, nonGrantable.StatusCode);

        var attendantCostGrant = await Mutate(incharge, HttpMethod.Put, $"/api/labs/{labId}/staff/{attendantId}",
            new { role = "LabAttendant", overrides = new[] { new { permission = "cost.view", effect = "grant" } } });
        Assert.Equal(HttpStatusCode.BadRequest, attendantCostGrant.StatusCode);

        // Incharge cannot assign LabIncharge or remove another LabIncharge.
        var assignIncharge = await Mutate(incharge, HttpMethod.Put, $"/api/labs/{labId}/staff/{instructorId}",
            new { role = "LabIncharge", overrides = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.Forbidden, assignIncharge.StatusCode);

        // Incharge grants items.edit to Instructor -> audited & PermissionCache invalidated immediately.
        var grantItems = await Mutate(incharge, HttpMethod.Put, $"/api/labs/{labId}/staff/{instructorId}",
            new { role = "LabInstructor", overrides = new[] { new { permission = "items.edit", effect = "grant" } } });
        Assert.Equal(HttpStatusCode.OK, grantItems.StatusCode);

        await using (var db = NewOwnerContext())
        {
            Assert.True(await db.AdminAuditLog.AnyAsync(a =>
                a.Action == "LabStaffUpdated" && a.EntityId == instructorId && a.Before != null && a.After != null));
            db.Units.Add(new Unit { Code = "pcs", Label = "pieces", AllowsFraction = false });
            await db.SaveChangesAsync();
        }

        var createItemNow = await Mutate(instructor, HttpMethod.Post, $"/api/labs/{labId}/items",
            new
            {
                sku = "GOV-OVERRIDE-ITEM",
                name = "Override Item",
                category = "Test",
                kind = "Returnable",
                tracking = "Bulk",
                unitCode = "pcs",
                minThreshold = 0
            });
        Assert.Equal(HttpStatusCode.Created, createItemNow.StatusCode);

        // Department Head can assign LabIncharge, and Incharge cannot remove LabIncharge.
        var promoteByHead = await Mutate(head, HttpMethod.Put, $"/api/labs/{labId}/staff/{instructorId}",
            new { role = "LabIncharge", overrides = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.OK, promoteByHead.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await Mutate(incharge, HttpMethod.Delete, $"/api/labs/{labId}/staff/{instructorId}")).StatusCode);

        // Department Head removes instructor assignment -> immediate cache invalidation blocks items.edit.
        Assert.Equal(HttpStatusCode.NoContent,
            (await Mutate(head, HttpMethod.Delete, $"/api/labs/{labId}/staff/{instructorId}")).StatusCode);
        var afterDelete = await Mutate(instructor, HttpMethod.Post, $"/api/labs/{labId}/items",
            new
            {
                sku = "GOV-AFTER-DELETE",
                name = "Denied Item",
                category = "Test",
                kind = "Returnable",
                tracking = "Bulk",
                unitCode = "pcs",
                minThreshold = 0
            });
        Assert.Equal(HttpStatusCode.Forbidden, afterDelete.StatusCode);
    }

    [Fact]
    public async Task StaffProvisioning_EnforcesDomainLastSuperAdminAndDepartmentHeadRemoval()
    {
        using var admin = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(admin, IssueToken("admin@chitkara.edu.in", "prov-admin"))).StatusCode);

        // Domain check
        var badEmail = await Mutate(admin, HttpMethod.Post, "/api/staff",
            new { email = "external@gmail.com", fullName = "External User", isSuperAdmin = false });
        Assert.Equal(HttpStatusCode.BadRequest, badEmail.StatusCode);

        // Refuse to demote or deactivate the last active SuperAdmin.
        var demoteLast = await Mutate(admin, HttpMethod.Put, $"/api/staff/{adminId}",
            new { fullName = "Admin", isSuperAdmin = false, isActive = true });
        Assert.Equal(HttpStatusCode.Conflict, demoteLast.StatusCode);
        Assert.Equal("last_superadmin", (await demoteLast.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());

        var deactivateLast = await Mutate(admin, HttpMethod.Put, $"/api/staff/{adminId}",
            new { fullName = "Admin", isSuperAdmin = true, isActive = false });
        Assert.Equal(HttpStatusCode.Conflict, deactivateLast.StatusCode);
        Assert.Equal("last_superadmin", (await deactivateLast.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());

        // Provision a second SuperAdmin; now first can be updated and second can be deactivated.
        var createdResp = await Mutate(admin, HttpMethod.Post, "/api/staff",
            new { email = "second.admin@chitkara.edu.in", fullName = "Second Admin", isSuperAdmin = true });
        Assert.Equal(HttpStatusCode.Created, createdResp.StatusCode);
        var created = await createdResp.Content.ReadFromJsonAsync<JsonElement>();
        var secondId = created.GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.OK, (await Mutate(admin, HttpMethod.Put, $"/api/staff/{secondId}",
            new { fullName = "Second Admin Updated", isSuperAdmin = false, isActive = true })).StatusCode);

        // Department Head appoint & remove
        Assert.Equal(HttpStatusCode.OK, (await Mutate(admin, HttpMethod.Put, $"/api/departments/{departmentId}/heads/{secondId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Mutate(admin, HttpMethod.Delete, $"/api/departments/{departmentId}/heads/{secondId}")).StatusCode);
        await using var db = NewOwnerContext();
        Assert.False(await db.StaffDepartmentRoles.AnyAsync(r => r.UserId == secondId && r.DepartmentId == departmentId));
        Assert.True(await db.AdminAuditLog.AnyAsync(a => a.Action == "DepartmentHeadRemoved" && a.EntityId == secondId));
    }

    [Fact]
    public async Task DepartmentHead_Gets404ForOtherDepartmentLabAndGovernanceReadApisRespectScope()
    {
        var otherLabId = Guid.CreateVersion7();
        var itemId = Guid.CreateVersion7();
        await using (var db = NewOwnerContext())
        {
            db.Labs.Add(new Lab
            {
                Id = otherLabId,
                DepartmentId = otherDepartmentId,
                Code = "OTHER-LAB",
                ShortCode = "OL",
                Name = "Other Dept Lab",
                Location = "Block Z"
            });
            db.Units.Add(new Unit { Code = "pcs", Label = "pieces", AllowsFraction = false });
            var item = new Item
            {
                Id = itemId,
                LabId = labId,
                Sku = "GOV-READ-ITEM",
                Name = "Gov Read Item",
                Category = "Test",
                Kind = ItemKind.Returnable,
                Tracking = ItemTracking.Bulk,
                UnitCode = "pcs",
                AverageUnitCost = 250m
            };
            db.Items.Add(item);
            await db.SaveChangesAsync();
            await new LedgerWriter(db).ApplyAsync(item, null, StockAction.OpeningBalance, 10, 10, "Seed", itemId, departmentId);

            var line = new IssueLine
            {
                IssueId = issueId,
                LabId = labId,
                ItemId = itemId,
                QuantityIssued = 2
            };
            db.IssueLines.Add(line);
            db.Incidents.Add(new Incident
            {
                LabId = labId,
                IssueLineId = line.Id,
                Type = IncidentType.Damaged,
                Quantity = 1,
                Notes = "Cracked casing",
                ReportedBy = instructorId,
                ReportedAt = DateTime.UtcNow
            });
            var po = new PurchaseOrder
            {
                LabId = labId,
                PoNumber = "GOV-PO-1",
                VendorName = "Gov Vendor",
                Status = PurchaseOrderStatus.Requested,
                RequestedBy = instructorId
            };
            db.PurchaseOrders.Add(po);
            db.PurchaseOrderLines.Add(new PurchaseOrderLine
            {
                PoId = po.Id,
                ItemId = itemId,
                QuantityOrdered = 5,
                UnitCost = 100m
            });
            await db.SaveChangesAsync();
        }

        using var head = CreateClient();
        using var attendant = CreateClient();
        using var instructor = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(head, IssueToken("head@chitkara.edu.in", "dh-scope-head"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(attendant, IssueToken("attendant@chitkara.edu.in", "dh-scope-att"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(instructor, IssueToken("instructor@chitkara.edu.in", "dh-scope-inst"))).StatusCode);

        // DH gets 404 when referencing another department's lab under their own department, and 403 on the other department.
        Assert.Equal(HttpStatusCode.NotFound, (await head.GetAsync($"/api/departments/{departmentId}/labs/{otherLabId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await head.GetAsync($"/api/departments/{otherDepartmentId}/labs/{otherLabId}")).StatusCode);

        // Incidents list hides estimatedValue without cost.view and exposes it with cost.view.
        var attIncidents = await attendant.GetFromJsonAsync<JsonElement>($"/api/labs/{labId}/incidents?status=Reported");
        Assert.Single(attIncidents.EnumerateArray());
        Assert.False(attIncidents[0].TryGetProperty("estimatedValue", out _));

        var headIncidents = await head.GetFromJsonAsync<JsonElement>($"/api/labs/{labId}/incidents?status=Reported");
        Assert.Single(headIncidents.EnumerateArray());
        Assert.Equal(250m, headIncidents[0].GetProperty("estimatedValue").GetDecimal());

        // PO list hides unitCost from Attendant without po.*/cost.view, shows it to Instructor.
        var attPos = await attendant.GetFromJsonAsync<JsonElement>($"/api/labs/{labId}/purchase-orders");
        Assert.Single(attPos.EnumerateArray());
        Assert.False(attPos[0].GetProperty("lines")[0].TryGetProperty("unitCost", out _));

        var instPos = await instructor.GetFromJsonAsync<JsonElement>($"/api/labs/{labId}/purchase-orders");
        Assert.Equal(100m, instPos[0].GetProperty("lines")[0].GetProperty("unitCost").GetDecimal());

        // Registry status is accessible to DH and returns counts.
        var regStatus = await head.GetFromJsonAsync<JsonElement>("/api/admin/registry-status");
        Assert.True(regStatus.GetProperty("totalStudents").GetInt32() >= 1);
    }
}
