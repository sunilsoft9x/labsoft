using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Ledger;
using LabSoft.Infrastructure.Reports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UglyToad.PdfPig;

namespace LabSoft.Api.Tests;

public sealed partial class AuthenticationTests
{
    [Fact]
    public async Task Reports_RespectSessionCourseAndCategoryFilters()
    {
        var (itemId, end) = await SeedReportAsync();
        using var admin = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(admin, IssueToken("admin@chitkara.edu.in", "report-filters"))).StatusCode);
        var to = Uri.EscapeDataString(end.ToString("O"));
        foreach (var type in new[] { "stock-register", "item-ledger", "defaulters", "consumption", "incidents", "procurement" })
        {
            using var response = await admin.GetAsync($"/api/reports/{type}?labId={labId}&itemId={itemId}&category=Test&session=Odd&academicYear=2026-27&to={to}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        using var matching = await admin.GetAsync(
            $"/api/reports/consumption?labId={labId}&courseId={courseId}&to={to}");
        using var matchingJson = JsonDocument.Parse(await matching.Content.ReadAsStringAsync());
        Assert.Single(matchingJson.RootElement.GetProperty("rows").EnumerateArray());
        using var other = await admin.GetAsync(
            $"/api/reports/consumption?labId={labId}&courseId={Guid.NewGuid()}&to={to}");
        using var otherJson = JsonDocument.Parse(await other.Content.ReadAsStringAsync());
        Assert.Empty(otherJson.RootElement.GetProperty("rows").EnumerateArray());
        using var unsupported = await admin.GetAsync(
            $"/api/reports/stock-register?labId={labId}&courseId={courseId}&to={to}");
        Assert.Equal(HttpStatusCode.BadRequest, unsupported.StatusCode);
        using var unsupportedJson = JsonDocument.Parse(await unsupported.Content.ReadAsStringAsync());
        Assert.Equal("filter_not_supported", unsupportedJson.RootElement.GetProperty("title").GetString());
        using var empty = await admin.GetAsync(
            $"/api/reports/stock-register?labId={labId}&session=Even&academicYear=2026-27&to={to}");
        using var emptyJson = JsonDocument.Parse(await empty.Content.ReadAsStringAsync());
        Assert.Empty(emptyJson.RootElement.GetProperty("rows").EnumerateArray());
        var odd = AcademicSession.Range("2026-27", "Odd");
        var even = AcademicSession.Range("2026-27", "Even");
        Assert.Equal(new DateTime(2026, 6, 30, 18, 30, 0, DateTimeKind.Utc), odd.Start);
        Assert.Equal(new DateTime(2026, 12, 31, 18, 30, 0, DateTimeKind.Utc), odd.End);
        Assert.Equal(odd.End, even.Start);
    }

    [Fact]
    public async Task Reports_IncludeOverdueHoldsIncidentsAndPurchaseOrders()
    {
        var (itemId, end) = await SeedReportAsync();
        await using (var db = NewOwnerContext())
        {
            var item = await db.Items.SingleAsync(i => i.Id == itemId);
            var issue = new Issue
            {
                LabId = labId, DepartmentId = departmentId, StudentId = studentId, CourseId = courseId,
                IssueType = IssueType.Days, Status = IssueStatus.Issued, IssuedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
                DueAt = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc), RequestedBy = instructorId, ApprovedBy = staffId
            };
            var line = new IssueLine
            {
                IssueId = issue.Id, ItemId = itemId, LabId = labId, QuantityIssued = 1,
                QuantityIncident = 1, LineStatus = IssueLineStatus.Closed
            };
            var incident = new Incident
            {
                LabId = labId, IssueLineId = line.Id, Type = IncidentType.Damaged, Quantity = 1,
                Notes = "test", Status = IncidentStatus.WrittenOff, ReportedBy = instructorId,
                ReportedAt = DateTime.UtcNow.AddSeconds(-1), DecidedBy = staffId, DecidedAt = DateTime.UtcNow
            };
            db.Issues.Add(issue);
            db.IssueLines.Add(line);
            db.Incidents.Add(incident);
            db.StudentHolds.Add(new StudentHold
            {
                StudentId = studentId, LabId = labId, Reason = StudentHoldReason.Overdue,
                SourceIssueId = issue.Id, PlacedAt = DateTime.UtcNow
            });
            var order = new PurchaseOrder
            {
                LabId = labId, PoNumber = "REPORT-PO", VendorName = "Report vendor",
                Status = PurchaseOrderStatus.Approved, RequestedBy = instructorId, ApprovedBy = staffId
            };
            db.PurchaseOrders.Add(order);
            db.PurchaseOrderLines.Add(new PurchaseOrderLine
            {
                PoId = order.Id, ItemId = itemId, QuantityOrdered = 5, UnitCost = 8
            });
            var ledger = new LedgerWriter(db);
            await ledger.ApplyAsync(item, null, StockAction.Issue, 0, -1, "issue_line", line.Id, departmentId);
            await ledger.ApplyAsync(item, null, StockAction.WriteOff, -1, 0, "incident", incident.Id, departmentId);
            await db.SaveChangesAsync();
        }
        using var admin = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(admin, IssueToken("admin@chitkara.edu.in", "report-content"))).StatusCode);
        var to = Uri.EscapeDataString(end.ToString("O"));
        foreach (var (type, expected) in new[]
                 { ("defaulters", "Overdue"), ("incidents", "WrittenOff"), ("procurement", "REPORT-PO"), ("item-ledger", "WriteOff") })
        {
            var itemFilter = type == "item-ledger" ? $"&itemId={itemId}" : "";
            using var response = await admin.GetAsync($"/api/reports/{type}?labId={labId}&to={to}{itemFilter}");
            var content = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK, content);
            Assert.Contains(expected, content);
        }
    }

    [Fact]
    public async Task Reports_UseLedgerSnapshotsHistoricalCostsAndArchivedLabs()
    {
        var (itemId, end) = await SeedReportAsync();
        using var admin = CreateClient();
        using var instructor = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(admin, IssueToken("admin@chitkara.edu.in", "report-admin"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(instructor, IssueToken("instructor@chitkara.edu.in", "report-instructor"))).StatusCode);
        var to = Uri.EscapeDataString(end.ToString("O"));
        var stockUrl = $"/api/reports/stock-register?labId={labId}&to={to}";
        using var stock = await admin.GetAsync(stockUrl);
        Assert.Equal(HttpStatusCode.OK, stock.StatusCode);
        using var stockJson = JsonDocument.Parse(await stock.Content.ReadAsStringAsync());
        var row = stockJson.RootElement.GetProperty("rows").EnumerateArray().Single();
        await using (var db = NewOwnerContext())
        {
            var last = await db.StockLedger.AsNoTracking().Where(e => e.ItemId == itemId)
                .OrderByDescending(e => e.Sequence).FirstAsync();
            Assert.Equal(last.TotalAfter, row.GetProperty("total").GetDecimal());
            Assert.Equal(last.AvailableAfter, row.GetProperty("available").GetDecimal());
            Assert.Equal(last.AvgCostAfter * last.TotalAfter, row.GetProperty("stockValue").GetDecimal());
        }

        using var withoutCost = await instructor.GetAsync(stockUrl);
        Assert.Equal(HttpStatusCode.OK, withoutCost.StatusCode);
        using var hiddenJson = JsonDocument.Parse(await withoutCost.Content.ReadAsStringAsync());
        var hidden = hiddenJson.RootElement.GetProperty("rows")[0];
        Assert.False(hidden.TryGetProperty("avgCost", out _));
        Assert.False(hidden.TryGetProperty("stockValue", out _));
        Assert.DoesNotContain(hiddenJson.RootElement.GetProperty("columns").EnumerateArray(),
            column => column.GetString() == "avgCost" || column.GetString() == "stockValue");

        using var consumption = await admin.GetAsync($"/api/reports/consumption?labId={labId}&to={to}");
        Assert.Equal(HttpStatusCode.OK, consumption.StatusCode);
        using var consumptionJson = JsonDocument.Parse(await consumption.Content.ReadAsStringAsync());
        var consumed = consumptionJson.RootElement.GetProperty("rows").EnumerateArray().Single();
        Assert.Equal(2m, consumed.GetProperty("quantity").GetDecimal());
        Assert.Equal(8m, consumed.GetProperty("cost").GetDecimal());
        Assert.True(consumed.GetProperty("periodDays").GetInt32() >= 1);

        var quietFrom = Uri.EscapeDataString(end.AddDays(1).ToString("O"));
        var quietTo = Uri.EscapeDataString(end.AddDays(2).ToString("O"));
        using var quiet = await admin.GetAsync($"/api/reports/stock-register?labId={labId}&from={quietFrom}&to={quietTo}");
        Assert.Equal(HttpStatusCode.OK, quiet.StatusCode);
        using var quietJson = JsonDocument.Parse(await quiet.Content.ReadAsStringAsync());
        Assert.Equal(row.GetProperty("total").GetDecimal(),
            quietJson.RootElement.GetProperty("rows").EnumerateArray().Single().GetProperty("total").GetDecimal());

        var beforeArchive = DateTimeOffset.UtcNow;
        await using (var db = NewOwnerContext())
        {
            var lab = await db.Labs.SingleAsync(l => l.Id == labId);
            lab.Status = LabStatus.Archived;
            lab.ArchivedAt = beforeArchive.UtcDateTime.AddSeconds(1);
            await db.SaveChangesAsync();
        }
        var from = Uri.EscapeDataString(end.AddMinutes(-2).ToString("O"));
        var asOf = Uri.EscapeDataString(beforeArchive.ToString("O"));
        using var historical = await admin.GetAsync(
            $"/api/reports/stock-register?labId={labId}&from={from}&to={asOf}");
        Assert.Equal(HttpStatusCode.OK, historical.StatusCode);
        using var historicalJson = JsonDocument.Parse(await historical.Content.ReadAsStringAsync());
        Assert.EndsWith("(archived)", historicalJson.RootElement.GetProperty("rows")[0].GetProperty("lab").GetString());
        var after = Uri.EscapeDataString(end.AddDays(1).ToString("O"));
        var later = Uri.EscapeDataString(end.AddDays(2).ToString("O"));
        using var afterArchive = await admin.GetAsync(
            $"/api/reports/stock-register?labId={labId}&from={after}&to={later}");
        using var afterJson = JsonDocument.Parse(await afterArchive.Content.ReadAsStringAsync());
        Assert.Empty(afterJson.RootElement.GetProperty("rows").EnumerateArray());
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("pdf")]
    public async Task Exports_AreOwnerOnlyAndOmitCostColumnsWithoutPermission(string format)
    {
        var (_, end) = await SeedReportAsync();
        await using (var db = NewOwnerContext())
        {
            db.StaffPermissionOverrides.Add(new StaffPermissionOverride
            {
                UserId = instructorId, LabId = labId, Permission = "reports.export",
                Effect = PermissionEffect.Grant, SetBy = staffId
            });
            await db.SaveChangesAsync();
        }
        using var instructor = CreateClient();
        using var admin = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(instructor, IssueToken("instructor@chitkara.edu.in", "export-instructor"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(admin, IssueToken("admin@chitkara.edu.in", "export-admin"))).StatusCode);
        using var created = await Mutate(instructor, HttpMethod.Post, "/api/reports/stock-register/exports",
            new { filters = new { labId, to = end }, format });
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        var job = await created.Content.ReadFromJsonAsync<JsonElement>();
        var jobId = job.GetProperty("id").GetGuid();
        using var denied = await admin.GetAsync($"/api/exports/{jobId}");
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        using (var scope = factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ReportExportWorker>().RunAsync(jobId, CancellationToken.None);
        using var download = await instructor.GetAsync($"/api/exports/{jobId}");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        var bytes = await download.Content.ReadAsByteArrayAsync();
        if (format == "xlsx")
        {
            using var workbook = new XLWorkbook(new MemoryStream(bytes));
            var text = string.Join(" ", workbook.Worksheets.SelectMany(sheet =>
                sheet.CellsUsed().Select(cell => cell.GetString())));
            Assert.Contains("REPORT-SKU", text);
            Assert.DoesNotContain("avgCost", text);
            Assert.DoesNotContain("stockValue", text);
        }
        else
        {
            using var pdf = PdfDocument.Open(bytes);
            var text = string.Join(" ", pdf.GetPages().Select(page => page.Text));
            Assert.Contains("REPORT-SKU", text);
            Assert.DoesNotContain("avgCost", text);
            Assert.DoesNotContain("stockValue", text);
        }
        await using (var db = NewOwnerContext())
            await db.ReportExportJobs.Where(job => job.Id == jobId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(job => job.CompletedAt,
                    new DateTime(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc)));
        using var expired = await instructor.GetAsync($"/api/exports/{jobId}");
        Assert.Equal(HttpStatusCode.Gone, expired.StatusCode);
        using (var scope = factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ReportExportWorker>().DeleteOneAsync(jobId, CancellationToken.None);
        await using var verify = NewOwnerContext();
        Assert.False(await verify.ReportExportJobs.AnyAsync(job => job.Id == jobId));
    }

    [Fact]
    public async Task Exports_RejectUnfilteredRequestsWhenAnyVisibleLabCannotBeExported()
    {
        await SeedReportAsync();
        await using (var db = NewOwnerContext())
        {
            db.Labs.Add(new Lab
            {
                Id = transferLabId, DepartmentId = departmentId, Code = "REPORT-LAB",
                ShortCode = "RPT", Name = "Report lab", Location = "Test"
            });
            db.StaffLabRoles.Add(new StaffLabRole { UserId = instructorId, LabId = transferLabId, Role = LabRole.LabInstructor });
            db.StaffPermissionOverrides.Add(new StaffPermissionOverride
            {
                UserId = instructorId, LabId = labId, Permission = "reports.export",
                Effect = PermissionEffect.Grant, SetBy = staffId
            });
            await db.SaveChangesAsync();
        }
        using var instructor = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(instructor, IssueToken("instructor@chitkara.edu.in", "partial-export"))).StatusCode);
        using var unfiltered = await Mutate(instructor, HttpMethod.Post, "/api/reports/stock-register/exports",
            new { format = "xlsx" });
        Assert.Equal(HttpStatusCode.Forbidden, unfiltered.StatusCode);
        using var filtered = await Mutate(instructor, HttpMethod.Post, "/api/reports/stock-register/exports",
            new { filters = new { labId }, format = "xlsx" });
        Assert.Equal(HttpStatusCode.Accepted, filtered.StatusCode);
    }

    [Fact]
    public async Task MixedLabExport_SeparatesCostColumnsByPermission()
    {
        var (_, end) = await SeedReportAsync();
        await using (var db = NewOwnerContext())
        {
            db.Labs.Add(new Lab
            {
                Id = transferLabId, DepartmentId = departmentId, Code = "REPORT-LAB",
                ShortCode = "RPT", Name = "Report lab", Location = "Test"
            });
            db.StaffLabRoles.Add(new StaffLabRole { UserId = instructorId, LabId = transferLabId, Role = LabRole.LabInstructor });
            foreach (var id in new[] { labId, transferLabId })
                db.StaffPermissionOverrides.Add(new StaffPermissionOverride
                {
                    UserId = instructorId, LabId = id, Permission = "reports.export",
                    Effect = PermissionEffect.Grant, SetBy = staffId
                });
            db.StaffPermissionOverrides.Add(new StaffPermissionOverride
            {
                UserId = instructorId, LabId = transferLabId, Permission = "cost.view",
                Effect = PermissionEffect.Grant, SetBy = staffId
            });
            var item = new Item
            {
                LabId = transferLabId, Sku = "COST-SKU", Name = "Cost item", Category = "Test",
                Kind = ItemKind.Consumable, Tracking = ItemTracking.Bulk, UnitCode = "pcs", AverageUnitCost = 9
            };
            db.Items.Add(item);
            await new LedgerWriter(db).ApplyAsync(item, null, StockAction.OpeningBalance, 1, 1,
                "test", item.Id, departmentId);
            await db.SaveChangesAsync();
        }
        using var instructor = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(instructor, IssueToken("instructor@chitkara.edu.in", "mixed-export"))).StatusCode);
        using var created = await Mutate(instructor, HttpMethod.Post, "/api/reports/stock-register/exports",
            new { filters = new { to = end }, format = "xlsx" });
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        var jobId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using (var scope = factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ReportExportWorker>().RunAsync(jobId, CancellationToken.None);
        using var response = await instructor.GetAsync($"/api/exports/{jobId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var workbook = new XLWorkbook(new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
        Assert.Equal(2, workbook.Worksheets.Count);
        var sheets = workbook.Worksheets.Select(sheet => string.Join(" ", sheet.CellsUsed().Select(cell => cell.GetString()))).ToArray();
        var allowed = Assert.Single(sheets, sheet => sheet.Contains("COST-SKU", StringComparison.Ordinal));
        var denied = Assert.Single(sheets, sheet => sheet.Contains("REPORT-SKU", StringComparison.Ordinal));
        Assert.Contains("avgCost", allowed);
        Assert.DoesNotContain("avgCost", denied);
        Assert.DoesNotContain("stockValue", denied);
    }

    private async Task<(Guid ItemId, DateTimeOffset End)> SeedReportAsync()
    {
        await using var db = NewOwnerContext();
        db.Units.Add(new Unit { Code = "pcs", Label = "Pieces", AllowsFraction = false });
        var item = new Item
        {
            LabId = labId, Sku = "REPORT-SKU", Name = "Report item", Category = "Test",
            Kind = ItemKind.Consumable, Tracking = ItemTracking.Bulk, UnitCode = "pcs", AverageUnitCost = 4m
        };
        var issue = new Issue
        {
            LabId = labId, DepartmentId = departmentId, StudentId = studentId, CourseId = courseId,
            IssueType = IssueType.Hourly, Status = IssueStatus.Closed, IdentificationMethod = IdentificationMethod.RollNoTyped,
            IssuedAt = DateTime.UtcNow.AddHours(-2), DueAt = DateTime.UtcNow.AddHours(-1), ClosedAt = DateTime.UtcNow
        };
        var line = new IssueLine
        {
            LabId = labId, ItemId = item.Id, IssueId = issue.Id, QuantityIssued = 4,
            QuantityReturned = 2, QuantityConsumed = 2, LineStatus = IssueLineStatus.Closed
        };
        db.Items.Add(item);
        db.Issues.Add(issue);
        db.IssueLines.Add(line);
        var ledger = new LedgerWriter(db);
        await ledger.ApplyAsync(item, null, StockAction.OpeningBalance, 10, 10, "test", item.Id, departmentId);
        await ledger.ApplyAsync(item, null, StockAction.Issue, 0, -4, "issue_line", line.Id, departmentId);
        await ledger.ApplyAsync(item, null, StockAction.Return, 0, 2, "issue_line", line.Id, departmentId);
        await ledger.ApplyAsync(item, null, StockAction.Consume, -2, 0, "issue_line", line.Id, departmentId);
        item.AverageUnitCost = 7.3333m;
        await ledger.ApplyAsync(item, null, StockAction.GoodsReceipt, 10, 10, "test", item.Id, departmentId);
        await db.SaveChangesAsync();
        return (item.Id, DateTimeOffset.UtcNow.AddMinutes(1));
    }
}
