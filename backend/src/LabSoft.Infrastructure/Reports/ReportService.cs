using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.Infrastructure.Reports;

public sealed class ReportService(AppDbContext db, TimeProvider clock)
{
    public async Task<ReportResponse> CreateAsync(
        string type, ReportFilters filters, IReadOnlyCollection<Guid> labIds,
        IReadOnlyCollection<Guid> costLabIds, CancellationToken ct)
    {
        ReportTypes.Validate(type, filters);
        var period = AcademicSession.Period(filters, clock.GetUtcNow().UtcDateTime);
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        if (period.Empty) return new ReportResponse(type, [], rows);
        var labs = labIds.ToArray();
        var costs = costLabIds.ToHashSet();
        var items = db.Items.AsNoTracking().Where(i => labs.Contains(i.LabId) &&
            (filters.LabId == null || i.LabId == filters.LabId) &&
            (filters.ItemId == null || i.Id == filters.ItemId) &&
            (filters.Category == null || i.Category == filters.Category));
        var ledger = from entry in db.StockLedger.AsNoTracking()
                     join item in items on entry.ItemId equals item.Id
                     join lab in db.Labs.AsNoTracking() on entry.LabId equals lab.Id
                     where (filters.DepartmentId == null || entry.DepartmentId == filters.DepartmentId)
                     select new { Entry = entry, Item = item, Lab = lab };

        switch (type)
        {
            case "stock-register":
            {
                var candidates = await ledger.Where(x => x.Entry.CreatedAt < period.End)
                    .OrderBy(x => x.Entry.ItemId).ThenByDescending(x => x.Entry.CreatedAt)
                    .ThenByDescending(x => x.Entry.Sequence).ToListAsync(ct);
                foreach (var x in candidates.GroupBy(x => x.Item.Id).Select(g => g.First()))
                {
                    // A snapshot lists every lab that existed at the as-of time, with or without
                    // movements in the period; a lab archived by then no longer holds stock.
                    if (x.Lab.ArchivedAt is DateTime archivedAt && archivedAt <= period.End) continue;
                    var row = Row(("lab", LabName(x.Lab)), ("itemId", x.Item.Id), ("sku", x.Item.Sku),
                        ("item", x.Item.Name), ("category", x.Item.Category), ("unit", x.Item.UnitCode),
                        ("total", x.Entry.TotalAfter), ("available", x.Entry.AvailableAfter),
                        ("out", x.Entry.TotalAfter - x.Entry.AvailableAfter), ("threshold", x.Item.MinThreshold),
                        ("status", x.Entry.AvailableAfter < x.Item.MinThreshold ? "Low" : "OK"));
                    AddCost(row, costs, x.Lab.Id, x.Entry, x.Item, "stockValue", x.Entry.TotalAfter);
                    rows.Add(row);
                }
                break;
            }
            case "item-ledger":
            {
                var entries = await ledger.Where(x => x.Entry.CreatedAt < period.End &&
                        (period.Start == null || x.Entry.CreatedAt >= period.Start))
                    .OrderBy(x => x.Entry.Sequence).ToListAsync(ct);
                var actorIds = entries.Where(x => x.Entry.ActorId != null).Select(x => x.Entry.ActorId!.Value).Distinct().ToArray();
                var actors = await db.StaffUsers.AsNoTracking().Where(x => actorIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, x => x.FullName, ct);
                foreach (var x in entries)
                {
                    var e = x.Entry;
                    var row = Row(("lab", LabName(x.Lab)), ("itemId", x.Item.Id), ("sku", x.Item.Sku),
                        ("sequence", e.Sequence), ("at", e.CreatedAt), ("action", e.Action.ToString()),
                        ("totalBefore", e.TotalAfter - e.DeltaTotal), ("totalAfter", e.TotalAfter),
                        ("availableBefore", e.AvailableAfter - e.DeltaAvailable), ("availableAfter", e.AvailableAfter),
                        ("actor", e.ActorId is Guid actor ? actors.GetValueOrDefault(actor) : null),
                        ("ip", e.ClientIp?.ToString()), ("referenceType", e.ReferenceType), ("referenceId", e.ReferenceId));
                    AddCost(row, costs, x.Lab.Id, e, x.Item, null, 0);
                    rows.Add(row);
                }
                break;
            }
            case "consumption":
            {
                var query = from x in ledger
                            join line in db.IssueLines.AsNoTracking() on x.Entry.ReferenceId equals line.Id
                            join issue in db.Issues.AsNoTracking() on line.IssueId equals issue.Id
                            where x.Entry.Action == StockAction.Consume && x.Entry.CreatedAt < period.End &&
                                  (period.Start == null || x.Entry.CreatedAt >= period.Start) &&
                                  (filters.CourseId == null || issue.CourseId == filters.CourseId)
                            select new { x.Entry, x.Item, x.Lab, issue.CourseId };
                var data = await query.ToListAsync(ct);
                var firstRows = await db.StockLedger.AsNoTracking()
                    .Where(e => labs.Contains(e.LabId) && e.CreatedAt < period.End)
                    .GroupBy(e => e.ItemId).Select(g => new { ItemId = g.Key, First = g.Min(e => e.CreatedAt) })
                    .ToDictionaryAsync(x => x.ItemId, x => x.First, ct);
                foreach (var group in data.GroupBy(x => new { ItemId = x.Item.Id, x.CourseId, LabId = x.Lab.Id }))
                {
                    var x = group.First();
                    var quantity = group.Sum(v => -v.Entry.DeltaTotal);
                    var days = AcademicSession.Days(period.Start ?? firstRows[x.Item.Id], period.End.AddTicks(-1));
                    var row = Row(("lab", LabName(x.Lab)), ("itemId", x.Item.Id), ("sku", x.Item.Sku),
                        ("item", x.Item.Name), ("courseId", x.CourseId), ("quantity", quantity),
                        ("unit", x.Item.UnitCode), ("periodDays", days), ("burnRate", quantity / days));
                    if (costs.Contains(x.Lab.Id))
                    {
                        row["cost"] = group.Sum(v => -v.Entry.DeltaTotal * (v.Entry.AvgCostAfter ?? v.Item.AverageUnitCost));
                        row["costEstimated"] = group.Any(v => v.Entry.AvgCostAfter is null);
                    }
                    rows.Add(row);
                }
                break;
            }
            case "defaulters":
            {
                var now = clock.GetUtcNow().UtcDateTime;
                var query = from issue in db.Issues.AsNoTracking()
                            join lab in db.Labs.AsNoTracking() on issue.LabId equals lab.Id
                            join student in db.Students.AsNoTracking() on issue.StudentId equals student.Id
                            where labs.Contains(issue.LabId) && (filters.LabId == null || issue.LabId == filters.LabId) &&
                                (filters.DepartmentId == null || issue.DepartmentId == filters.DepartmentId) &&
                                (filters.CourseId == null || issue.CourseId == filters.CourseId) &&
                                issue.DueAt < now && issue.DueAt < period.End &&
                                (period.Start == null || issue.DueAt >= period.Start) &&
                                (issue.Status == IssueStatus.Issued || issue.Status == IssueStatus.PartiallyReturned) &&
                                db.IssueLines.Any(l => l.IssueId == issue.Id && items.Any(i => i.Id == l.ItemId))
                            select new { issue, lab, student };
                var data = await query.ToListAsync(ct);
                foreach (var x in data)
                {
                    var holds = await db.StudentHolds.AsNoTracking().Where(h => h.StudentId == x.student.Id &&
                        (h.LabId == x.lab.Id || h.LabId == null) && h.ClearedAt == null)
                        .Select(h => h.Reason).ToArrayAsync(ct);
                    var days = AcademicSession.Days(x.issue.DueAt!.Value, now) - 1;
                    rows.Add(Row(("lab", LabName(x.lab)), ("issueId", x.issue.Id), ("reference", x.issue.ReferenceNumber),
                        ("student", x.student.FullName), ("roll", x.student.RollNo), ("track", x.issue.IssueType.ToString()),
                        ("dueAt", x.issue.DueAt), ("elapsedHours", (now - x.issue.DueAt.Value).TotalHours),
                        ("holds", string.Join(", ", holds.Select(h => h.ToString()))),
                        ("escalation", x.issue.IssueType == IssueType.Days && days >= 7 ? "DepartmentHead" :
                            x.issue.IssueType == IssueType.Days && days >= 3 ? "Incharge" : "None")));
                }
                if (filters.CourseId is null && filters.ItemId is null && filters.Category is null)
                {
                    var holds = await (from hold in db.StudentHolds.AsNoTracking()
                                       join student in db.Students.AsNoTracking() on hold.StudentId equals student.Id
                                       where (hold.LabId == null || labs.Contains(hold.LabId.Value)) &&
                                             (filters.LabId == null || hold.LabId == null || hold.LabId == filters.LabId) &&
                                             hold.PlacedAt < period.End &&
                                             (period.Start == null || hold.PlacedAt >= period.Start)
                                       select new { hold, student }).ToListAsync(ct);
                    var labNames = await db.Labs.AsNoTracking().Where(l => labs.Contains(l.Id))
                        .ToDictionaryAsync(l => l.Id, l => LabName(l), ct);
                    foreach (var x in holds)
                    {
                        if (x.hold.LabId is null && labs.Length == 0) continue;
                        if (filters.DepartmentId is not null && x.hold.LabId is Guid heldLab &&
                            !await db.Labs.AnyAsync(l => l.Id == heldLab && l.DepartmentId == filters.DepartmentId, ct))
                            continue;
                        rows.Add(Row(("lab", x.hold.LabId is Guid id ? labNames.GetValueOrDefault(id) : "University-wide"),
                            ("student", x.student.FullName), ("roll", x.student.RollNo), ("holdId", x.hold.Id),
                            ("holdReason", x.hold.Reason.ToString()), ("placedAt", x.hold.PlacedAt),
                            ("clearedAt", x.hold.ClearedAt)));
                    }
                }
                break;
            }
            case "incidents":
            {
                var query = from incident in db.Incidents.AsNoTracking()
                            join line in db.IssueLines.AsNoTracking() on incident.IssueLineId equals line.Id
                            join issue in db.Issues.AsNoTracking() on line.IssueId equals issue.Id
                            join item in items on line.ItemId equals item.Id
                            join lab in db.Labs.AsNoTracking() on incident.LabId equals lab.Id
                            where (filters.DepartmentId == null || issue.DepartmentId == filters.DepartmentId) &&
                                (filters.CourseId == null || issue.CourseId == filters.CourseId) &&
                                ((incident.ReportedAt < period.End && (period.Start == null || incident.ReportedAt >= period.Start)) ||
                                 (incident.DecidedAt < period.End && incident.DecidedAt >= period.Start))
                            select new { incident, item, lab };
                var data = await query.ToListAsync(ct);
                var ids = data.Select(x => x.incident.Id).ToArray();
                var writeoffs = await db.StockLedger.AsNoTracking().Where(e => e.Action == StockAction.WriteOff &&
                    e.ReferenceType == "incident" && ids.Contains(e.ReferenceId) && e.CreatedAt < period.End &&
                    (period.Start == null || e.CreatedAt >= period.Start)).ToListAsync(ct);
                foreach (var x in data)
                {
                    var entries = writeoffs.Where(e => e.ReferenceId == x.incident.Id).ToArray();
                    var row = Row(("lab", LabName(x.lab)), ("item", x.item.Name), ("incidentId", x.incident.Id),
                        ("type", x.incident.Type.ToString()), ("status", x.incident.Status.ToString()),
                        ("quantity", x.incident.Quantity), ("reportedAt", x.incident.ReportedAt), ("decidedAt", x.incident.DecidedAt));
                    if (costs.Contains(x.lab.Id))
                    {
                        row["writeoffValue"] = entries.Sum(e => -e.DeltaTotal * (e.AvgCostAfter ?? x.item.AverageUnitCost));
                        row["costEstimated"] = entries.Any(e => e.AvgCostAfter is null);
                    }
                    rows.Add(row);
                }
                if (filters.CourseId is null)
                {
                    var shelf = await ledger.Where(x => x.Entry.Action == StockAction.WriteOff &&
                        x.Entry.ReferenceType == "ShelfWriteOff" && x.Entry.CreatedAt < period.End &&
                        (period.Start == null || x.Entry.CreatedAt >= period.Start)).ToListAsync(ct);
                    foreach (var x in shelf)
                    {
                        var row = Row(("lab", LabName(x.Lab)), ("item", x.Item.Name),
                            ("incidentId", (Guid?)null), ("type", "ShelfWriteOff"), ("status", "WrittenOff"),
                            ("quantity", -x.Entry.DeltaTotal), ("reportedAt", x.Entry.CreatedAt),
                            ("decidedAt", x.Entry.CreatedAt));
                        if (costs.Contains(x.Lab.Id))
                        {
                            row["writeoffValue"] = -x.Entry.DeltaTotal * (x.Entry.AvgCostAfter ?? x.Item.AverageUnitCost);
                            row["costEstimated"] = x.Entry.AvgCostAfter is null;
                        }
                        rows.Add(row);
                    }
                }
                break;
            }
            case "procurement":
            {
                var query = from order in db.PurchaseOrders.AsNoTracking()
                            join line in db.PurchaseOrderLines.AsNoTracking() on order.Id equals line.PoId
                            join item in items on line.ItemId equals item.Id
                            join lab in db.Labs.AsNoTracking() on order.LabId equals lab.Id
                            where order.CreatedAt < period.End && (period.Start == null || order.CreatedAt >= period.Start)
                            select new { order, line, item, lab };
                var data = await query.ToListAsync(ct);
                var moves = await db.AdminAuditLog.AsNoTracking()
                    .Where(e => e.Action == "LabMoved" && e.Entity == "labs" &&
                        e.EntityId != null && labs.Contains(e.EntityId.Value))
                    .OrderBy(e => e.CreatedAt).ToListAsync(ct);
                var ids = data.Select(x => x.order.Id).Distinct().ToArray();
                var receipts = await db.StockLedger.AsNoTracking().Where(e => e.Action == StockAction.GoodsReceipt &&
                    e.ReferenceType == "purchase_order" && ids.Contains(e.ReferenceId))
                    .GroupBy(e => e.ReferenceId).Select(g => new { Id = g.Key, Last = g.Max(e => e.CreatedAt) })
                    .ToDictionaryAsync(x => x.Id, x => x.Last, ct);
                foreach (var x in data)
                {
                    var moveAfter = moves.FirstOrDefault(e => e.EntityId == x.lab.Id && e.CreatedAt > x.order.CreatedAt);
                    var departmentId = moveAfter?.Before is { } before &&
                        before.RootElement.TryGetProperty("departmentId", out var previous)
                        ? previous.GetGuid() : x.lab.DepartmentId;
                    if (filters.DepartmentId is Guid department && department != departmentId) continue;
                    var row = Row(("lab", LabName(x.lab)), ("po", x.order.PoNumber), ("vendor", x.order.VendorName),
                        ("status", x.order.Status.ToString()), ("createdAt", x.order.CreatedAt), ("item", x.item.Name),
                        ("ordered", x.line.QuantityOrdered), ("received", x.line.QuantityReceived),
                        ("leadDays", receipts.TryGetValue(x.order.Id, out var last) ? (last - x.order.CreatedAt).TotalDays : null));
                    if (costs.Contains(x.lab.Id)) row["orderedUnitCost"] = x.line.UnitCost;
                    rows.Add(row);
                }
                break;
            }
        }

        var columns = rows.SelectMany(row => row.Keys).Distinct(StringComparer.Ordinal).ToArray();
        return new ReportResponse(type, columns, rows);
    }

    private static string LabName(Lab lab) => lab.Status == LabStatus.Archived ? $"{lab.Name} (archived)" : lab.Name;

    private static Dictionary<string, object?> Row(params (string Name, object? Value)[] values) =>
        values.ToDictionary(value => value.Name, value => value.Value, StringComparer.Ordinal);

    private static void AddCost(Dictionary<string, object?> row, HashSet<Guid> costs, Guid labId,
        StockLedgerEntry entry, Item item, string? valueName, decimal quantity)
    {
        if (!costs.Contains(labId)) return;
        var average = entry.AvgCostAfter ?? item.AverageUnitCost;
        row["avgCost"] = average;
        if (valueName is not null) row[valueName] = quantity * average;
        row["costEstimated"] = entry.AvgCostAfter is null;
    }
}
