using System.Net;
using System.Text.Json;
using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Ledger;
using LabSoft.Infrastructure.Notifications;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.Infrastructure.Stock;

public sealed record CreateIssueLine(Guid ItemId, decimal Qty, Guid? AssetUnitId);
public sealed record CreateIssueCommand(
    Guid StudentId, Guid? CourseId, IdentificationMethod IdentificationMethod,
    int? DurationMinutes, string? Purpose, IReadOnlyList<CreateIssueLine> Lines);
public sealed record IssueResult(Guid Id, long ReferenceNumber, DateTime DueAt);
public sealed record ReturnCommand(decimal QtyReturned);
public sealed record LineResult(
    Guid Id, Guid IssueId, decimal QuantityIssued, decimal QuantityReturned,
    decimal QuantityConsumed, decimal QuantityIncident, IssueLineStatus LineStatus,
    IssueStatus IssueStatus, decimal TotalQty, decimal AvailableQty);

public sealed class IssueConflictException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed class StockService(
    AppDbContext db, LabGuard guard, ICurrentUser currentUser, LedgerWriter ledger, TimeProvider clock)
{
    public async Task<IssueResult> IssueAsync(
        Guid labId, CreateIssueCommand command, string? idempotencyKey = null,
        IPAddress? clientIp = null, CancellationToken cancellationToken = default)
        => await IssueCoreAsync(labId, command, null, idempotencyKey, clientIp, cancellationToken);

    public async Task<IssueResult> HandoverAsync(
        Guid issueId, IReadOnlyList<CreateIssueLine> lines, IPAddress? clientIp = null,
        CancellationToken cancellationToken = default)
    {
        var issue = await db.Issues
            .FromSqlInterpolated($"SELECT * FROM issues WHERE id = {issueId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new IssueConflictException("issue_not_found", "Request not found.");
        await guard.RequireAsync(issue.LabId, Perm.IssueHourly, cancellationToken);
        if (issue.IssueType != IssueType.Days || issue.Status != IssueStatus.Approved)
            throw new IssueConflictException("not_approved", "Request is not approved.");
        if (lines is null || lines.Count == 0 || lines.Any(line => line is null))
            throw new IssueConflictException("invalid_issue", "A basket is required.");
        var approved = await db.IssueRequestLines.AsNoTracking().Where(line => line.IssueId == issue.Id)
            .ToDictionaryAsync(line => line.ItemId, line => line.QuantityRequested, cancellationToken);
        foreach (var group in lines.GroupBy(line => line.ItemId))
            if (!approved.TryGetValue(group.Key, out var quantity) || group.Sum(line => line.Qty) > quantity)
                throw new IssueConflictException("exceeds_approval", "Basket exceeds the approved quantities.");
        var command = new CreateIssueCommand(issue.StudentId, issue.CourseId,
            issue.IdentificationMethod ?? throw new IssueConflictException("invalid_issue", "Identification method is required."),
            null, issue.Purpose, lines);
        return await IssueCoreAsync(issue.LabId, command, issue, null, clientIp, cancellationToken);
    }

    private async Task<IssueResult> IssueCoreAsync(
        Guid labId, CreateIssueCommand command, Issue? approvedIssue, string? idempotencyKey,
        IPAddress? clientIp, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Issuing stock requires an active scoped transaction.");

        var lab = await db.Labs.AsNoTracking().SingleOrDefaultAsync(l => l.Id == labId, cancellationToken)
            ?? throw new IssueConflictException("lab_not_found", "Lab not found.");
        await guard.RequireAsync(lab.Id, Perm.IssueHourly, cancellationToken);
        if (lab.Status != LabStatus.Active)
            throw new IssueConflictException("lab_archived", "Lab is not active.");
        var student = await db.Students.AsNoTracking().SingleOrDefaultAsync(
            s => s.Id == command.StudentId && s.IsActive, cancellationToken)
            ?? throw new IssueConflictException("student_not_found", "Student not found or inactive.");
        if (await db.StudentHolds.AnyAsync(h => h.StudentId == student.Id && h.ClearedAt == null &&
                (h.LabId == null || h.LabId == lab.Id), cancellationToken))
            throw new IssueConflictException("student_hold", "Student has an active hold.");
        if (command.Lines is null || command.Lines.Count == 0 || command.Lines.Any(line => line is null) ||
            !Enum.IsDefined(command.IdentificationMethod))
            throw new IssueConflictException("invalid_issue", "A basket and identification method are required.");

        var itemIds = command.Lines.Select(line => line.ItemId).Distinct().Order().ToArray();
        var items = await db.Items
            .FromSqlInterpolated($"SELECT * FROM items WHERE id = ANY({itemIds}) ORDER BY id FOR UPDATE")
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        if (items.Count != itemIds.Length || items.Values.Any(item => item.LabId != lab.Id || !item.IsActive))
            throw new IssueConflictException("invalid_item", "One or more items are not active in this lab.");

        var unitCodes = items.Values.Select(item => item.UnitCode).Distinct().ToArray();
        var units = await db.Units.AsNoTracking().Where(unit => unitCodes.Contains(unit.Code))
            .ToDictionaryAsync(unit => unit.Code, cancellationToken);
        foreach (var line in command.Lines)
        {
            var item = items[line.ItemId];
            StockMath.ValidateQuantity(line.Qty, units[item.UnitCode].AllowsFraction);
            if (decimal.Round(line.Qty, 3) != line.Qty || line.Qty >= 1_000_000_000m)
                throw new IssueConflictException("invalid_quantity", "Quantity exceeds the supported precision.");
            if ((item.Tracking == ItemTracking.Serialised &&
                 (line.AssetUnitId is null || line.Qty != 1)) ||
                (item.Tracking == ItemTracking.Bulk && line.AssetUnitId is not null))
                throw new IssueConflictException("invalid_asset", "Serialised lines must identify one asset.");
        }
        var assetIds = command.Lines.Where(line => line.AssetUnitId.HasValue)
            .Select(line => line.AssetUnitId!.Value).ToArray();
        if (assetIds.Distinct().Count() != assetIds.Length)
            throw new IssueConflictException("invalid_asset", "An asset cannot occur twice in a basket.");
        if (command.CourseId is Guid courseId)
        {
            if (!await db.Courses.AsNoTracking().AnyAsync(course => course.Id == courseId && course.IsActive, cancellationToken))
                throw new IssueConflictException("invalid_course", "Course not found or inactive.");
            if (!await db.LabCourseMappings.AsNoTracking().AnyAsync(
                    mapping => mapping.LabId == lab.Id && mapping.CourseId == courseId,
                    cancellationToken))
                throw new IssueConflictException("invalid_course", "Course is not mapped to this lab.");
        }

        var basket = command.Lines.GroupBy(line => line.ItemId)
            .ToDictionary(group => group.Key, group => group.Sum(line => line.Qty));
        await IssueLimits.EnforceAsync(db, lab.Id, student.Id, items.Values, basket, cancellationToken);
        foreach (var (itemId, quantity) in basket)
            if (items[itemId].AvailableQty < quantity)
                throw new IssueConflictException("insufficient_stock", $"Insufficient stock of {items[itemId].Name}.");

        var assets = await db.AssetUnits
            .FromSqlInterpolated($"SELECT * FROM asset_units WHERE id = ANY({assetIds}) ORDER BY id FOR UPDATE")
            .ToDictionaryAsync(asset => asset.Id, cancellationToken);
        foreach (var line in command.Lines.Where(line => line.AssetUnitId.HasValue))
            if (!assets.TryGetValue(line.AssetUnitId!.Value, out var asset) ||
                asset.ItemId != line.ItemId || asset.LabId != lab.Id || asset.Status != AssetUnitStatus.Available)
                throw new IssueConflictException("invalid_asset", "Asset is not available for this item.");

        var settings = await db.LabSettings.AsNoTracking()
            .Where(s => s.LabId == lab.Id || s.LabId == null)
            .OrderByDescending(s => s.LabId != null).FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Lab settings and global defaults are missing.");
        var now = clock.GetUtcNow().UtcDateTime;
        var due = DueCalculator.Compute(approvedIssue?.IssueType ?? IssueType.Hourly, now,
            command.DurationMinutes, approvedIssue?.DurationDays, settings);
        if (due.Kind == DueResultKind.LabClosed)
            throw new IssueConflictException("lab_closed", "The lab is closed.");
        var issue = approvedIssue ?? new Issue
        {
            LabId = lab.Id, DepartmentId = lab.DepartmentId, StudentId = student.Id,
            CourseId = command.CourseId, IssueType = IssueType.Hourly,
            IdentificationMethod = command.IdentificationMethod, Purpose = command.Purpose,
            IdempotencyKey = idempotencyKey
        };
        issue.Status = IssueStatus.Issued;
        issue.IssuedBy = currentUser.UserId;
        issue.IssuedAt = now;
        issue.DueAt = due.DueAt;
        if (approvedIssue is null) db.Issues.Add(issue);
        foreach (var requestLine in command.Lines)
        {
            var item = items[requestLine.ItemId];
            var asset = requestLine.AssetUnitId is Guid assetId ? assets[assetId] : null;
            if (asset is not null) asset.Status = AssetUnitStatus.Issued;
            var line = new IssueLine
            {
                IssueId = issue.Id, LabId = lab.Id, ItemId = item.Id,
                AssetUnitId = asset?.Id, QuantityIssued = requestLine.Qty
            };
            db.IssueLines.Add(line);
            await ledger.ApplyAsync(item, asset, StockAction.Issue, 0, -requestLine.Qty,
                "issue_line", line.Id, issue.DepartmentId, currentUser.UserId, clientIp,
                cancellationToken: cancellationToken);
            if (item.AvailableQty < item.MinThreshold)
                item.BelowThresholdSince ??= now;
        }
        if (!student.NotifyPrefs.RootElement.TryGetProperty("receipts", out var preference) ||
            preference.ValueKind != JsonValueKind.False)
        {
            await new Outbox(db).EnqueueAsync($"issue-receipt:{issue.Id}", "IssueReceipt",
                student.Email, issue.Id, cancellationToken);
        }
        await db.SaveChangesAsync(cancellationToken);
        return new IssueResult(issue.Id, issue.ReferenceNumber, issue.DueAt!.Value);
    }

    public async Task<LineResult> ReturnAsync(
        Guid lineId, ReturnCommand command, IPAddress? clientIp = null,
        CancellationToken cancellationToken = default)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Returning stock requires an active scoped transaction.");

        var target = await db.IssueLines.AsNoTracking()
            .Where(line => line.Id == lineId)
            .Select(line => new { line.IssueId, line.LabId, line.ItemId })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new IssueConflictException("line_not_found", "Issue line not found.");
        await guard.RequireAsync(target.LabId, Perm.ReturnProcess, cancellationToken);

        // The issue lock serializes returns on different lines before recomputing its status.
        var issue = await db.Issues
            .FromSqlInterpolated($"SELECT * FROM issues WHERE id = {target.IssueId} FOR UPDATE")
            .SingleAsync(cancellationToken);
        var item = await db.Items
            .FromSqlInterpolated($"SELECT * FROM items WHERE id = {target.ItemId} FOR UPDATE")
            .SingleAsync(cancellationToken);
        var line = await db.IssueLines
            .FromSqlInterpolated($"SELECT * FROM issue_lines WHERE id = {lineId} FOR UPDATE")
            .SingleAsync(cancellationToken);
        if (line.LineStatus == IssueLineStatus.Closed)
            throw new IssueConflictException("line_closed", "Issue line is already settled.");
        if (decimal.Round(command.QtyReturned, 3) != command.QtyReturned ||
            command.QtyReturned >= 1_000_000_000m)
            throw new DomainException("Quantity exceeds the supported precision.");

        var outQty = StockMath.Out(line);
        AssetUnit? asset = null;
        if (line.AssetUnitId is Guid assetId)
        {
            asset = await db.AssetUnits
                .FromSqlInterpolated($"SELECT * FROM asset_units WHERE id = {assetId} FOR UPDATE")
                .SingleAsync(cancellationToken);
            if (asset.ItemId != item.Id || asset.LabId != target.LabId || asset.Status != AssetUnitStatus.Issued)
                throw new IssueConflictException("invalid_asset", "Asset is not issued for this line.");
        }

        if (item.Kind == ItemKind.Consumable)
        {
            var allowsFraction = await db.Units.Where(unit => unit.Code == item.UnitCode)
                .Select(unit => unit.AllowsFraction).SingleAsync(cancellationToken);
            if (!allowsFraction && decimal.Truncate(command.QtyReturned) != command.QtyReturned)
                throw new DomainException("This unit requires a whole quantity.");
            var (returned, consumed) = StockMath.SettleConsumable(outQty, command.QtyReturned);
            line.QuantityReturned += returned;
            line.QuantityConsumed += consumed;
            if (returned > 0)
                await ledger.ApplyAsync(item, null, StockAction.Return, 0, returned, "issue_line", line.Id,
                    issue.DepartmentId, currentUser.UserId, clientIp, cancellationToken: cancellationToken);
            if (consumed > 0)
                await ledger.ApplyAsync(item, null, StockAction.Consume, -consumed, 0, "issue_line", line.Id,
                    issue.DepartmentId, currentUser.UserId, clientIp, cancellationToken: cancellationToken);
        }
        else
        {
            StockMath.ValidateWholeReturn(outQty, command.QtyReturned);
            line.QuantityReturned += command.QtyReturned;
            if (asset is not null) asset.Status = AssetUnitStatus.Available;
            await ledger.ApplyAsync(item, asset, StockAction.Return, 0, command.QtyReturned, "issue_line", line.Id,
                issue.DepartmentId, currentUser.UserId, clientIp, cancellationToken: cancellationToken);
        }

        if (StockMath.Out(line) == 0) line.LineStatus = IssueLineStatus.Closed;
        var lines = await db.IssueLines.Where(candidate => candidate.IssueId == issue.Id).ToListAsync(cancellationToken);
        issue.Status = IssueStateMachine.Recompute(issue, lines);
        var now = clock.GetUtcNow().UtcDateTime;
        if (item.AvailableQty >= item.MinThreshold) item.BelowThresholdSince = null;
        if (issue.Status == IssueStatus.Closed)
        {
            issue.ClosedAt = now;
            var holds = await db.StudentHolds.Where(hold => hold.SourceIssueId == issue.Id &&
                hold.Reason == StudentHoldReason.Overdue && hold.ClearedAt == null).ToListAsync(cancellationToken);
            foreach (var hold in holds)
            {
                hold.ClearedAt = now;
                hold.ClearedBy = currentUser.UserId;
            }
            var student = await db.Students.AsNoTracking().SingleAsync(s => s.Id == issue.StudentId, cancellationToken);
            if (!student.NotifyPrefs.RootElement.TryGetProperty("receipts", out var preference) ||
                preference.ValueKind != JsonValueKind.False)
            {
                await new Outbox(db).EnqueueAsync($"return-receipt:{issue.Id}", "ReturnReceipt",
                    student.Email, issue.Id, cancellationToken);
            }
        }
        await db.SaveChangesAsync(cancellationToken);
        return new LineResult(line.Id, line.IssueId, line.QuantityIssued, line.QuantityReturned,
            line.QuantityConsumed, line.QuantityIncident, line.LineStatus, issue.Status, item.TotalQty, item.AvailableQty);
    }
}
