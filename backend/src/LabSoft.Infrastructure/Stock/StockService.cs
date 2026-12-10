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
public sealed record ReportIncidentCommand(IncidentType Type, decimal Quantity, string Notes);
public sealed record DecideIncidentCommand(IncidentDecision Decision, string? Notes);
public sealed record IncidentResult(Guid Id, Guid IssueLineId, IncidentType Type, decimal Quantity, IncidentStatus Status);
public sealed record IncidentDecisionResult(Guid Id, IncidentStatus Status);
public sealed record LineResult(
    Guid Id, Guid IssueId, decimal QuantityIssued, decimal QuantityReturned,
    decimal QuantityConsumed, decimal QuantityIncident, IssueLineStatus LineStatus,
    IssueStatus IssueStatus, decimal TotalQty, decimal AvailableQty);

public sealed class IssueConflictException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public enum IncidentDecision { WriteOff, Recovered, Reject }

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

        var lab = await db.Labs.FromSqlInterpolated($"SELECT * FROM labs WHERE id = {labId} FOR SHARE")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken)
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

    public async Task<IncidentResult> ReportIncidentAsync(
        Guid lineId, ReportIncidentCommand command, IPAddress? clientIp = null,
        CancellationToken cancellationToken = default)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Reporting an incident requires an active scoped transaction.");

        var target = await db.IssueLines.AsNoTracking()
            .Where(line => line.Id == lineId)
            .Select(line => new { line.IssueId, line.LabId, line.ItemId })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new IssueConflictException("issue_line_not_found", "Issue line not found.");
        await guard.RequireAsync(target.LabId, Perm.IncidentReport, cancellationToken);

        var issue = await db.Issues
            .FromSqlInterpolated($"SELECT * FROM issues WHERE id = {target.IssueId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new IssueConflictException("issue_not_found", "Issue not found.");
        var item = await db.Items
            .FromSqlInterpolated($"SELECT * FROM items WHERE id = {target.ItemId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new IssueConflictException("item_not_found", "Item not found.");
        var line = await db.IssueLines
            .FromSqlInterpolated($"SELECT * FROM issue_lines WHERE id = {lineId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new IssueConflictException("issue_line_not_found", "Issue line not found.");

        if (line.LabId != target.LabId || item.LabId != target.LabId || line.ItemId != item.Id)
            throw new IssueConflictException("invalid_issue_line", "Issue line is not valid for this laboratory.");
        if (command.Notes is null ||
            !Enum.IsDefined(command.Type) ||
            command.Quantity <= 0 ||
            command.Quantity > StockMath.Out(line) ||
            decimal.Round(command.Quantity, 3) != command.Quantity ||
            command.Quantity >= 1_000_000_000m)
            throw new DomainException("Invalid incident details.");
        if (line.LineStatus == IssueLineStatus.Closed)
            throw new IssueConflictException("line_closed", "Issue line is already settled.");

        line.QuantityIncident += command.Quantity;
        var now = clock.GetUtcNow().UtcDateTime;
        var incident = new Incident
        {
            LabId = line.LabId,
            IssueLineId = line.Id,
            Type = command.Type,
            Quantity = command.Quantity,
            Notes = command.Notes,
            ReportedBy = currentUser.UserId,
            ReportedAt = now
        };
        db.Incidents.Add(incident);

        AssetUnit? asset = null;
        if (line.AssetUnitId is Guid assetId)
        {
            asset = await db.AssetUnits
                .FromSqlInterpolated($"SELECT * FROM asset_units WHERE id = {assetId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken)
                ?? throw new IssueConflictException("invalid_asset", "Asset unit not found.");
            if (asset.ItemId != item.Id || asset.LabId != target.LabId ||
                asset.Status != AssetUnitStatus.Issued)
                throw new IssueConflictException("invalid_asset", "Asset is not issued for this line.");
            asset.Status = AssetUnitStatus.UnderRepair;
        }

        await ledger.ApplyAsync(item, asset, StockAction.IncidentReported, 0, 0,
            "incident", incident.Id, issue.DepartmentId, currentUser.UserId, clientIp,
            cancellationToken: cancellationToken);
        if (StockMath.Out(line) == 0)
            line.LineStatus = IssueLineStatus.Closed;
        await RecomputeIssueAsync(issue, now, cancellationToken);

        var department = await db.Departments.AsNoTracking()
            .Where(candidate => candidate.Id == issue.DepartmentId)
            .Select(candidate => new { candidate.HodEmail, candidate.WriteoffEscalationValue })
            .SingleAsync(cancellationToken);
        var cc = department.HodEmail is not null &&
                 department.WriteoffEscalationValue is decimal threshold &&
                 command.Quantity * item.AverageUnitCost > threshold
            ? new[] { department.HodEmail }
            : [];
        var inchargeEmails = await (
            from role in db.StaffLabRoles.AsNoTracking()
            join user in db.StaffUsers.AsNoTracking() on role.UserId equals user.Id
            where role.LabId == line.LabId &&
                  role.Role == LabRole.LabIncharge &&
                  user.IsActive &&
                  (role.AbsentUntil == null || role.AbsentUntil <= now)
            select user.Email).Distinct().ToListAsync(cancellationToken);
        var recipients = inchargeEmails.Count > 0
            ? inchargeEmails
            : await (
                from role in db.StaffDepartmentRoles.AsNoTracking()
                join user in db.StaffUsers.AsNoTracking() on role.UserId equals user.Id
                where role.DepartmentId == issue.DepartmentId &&
                      role.Role == DepartmentRole.DepartmentHead &&
                      user.IsActive
                select user.Email).Distinct().ToListAsync(cancellationToken);
        var outbox = new Outbox(db);
        foreach (var address in recipients)
        {
            var ccAddresses = cc.Where(ccAddress =>
                !string.Equals(ccAddress, address, StringComparison.OrdinalIgnoreCase)).ToArray();
            await outbox.EnqueueIncidentReportedAsync(
                $"incident:{incident.Id}:{address}", address, incident.Id, ccAddresses, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        return new IncidentResult(incident.Id, incident.IssueLineId, incident.Type,
            incident.Quantity, incident.Status);
    }

    public async Task<IncidentDecisionResult> DecideIncidentAsync(
        Guid incidentId, DecideIncidentCommand command, IPAddress? clientIp = null,
        CancellationToken cancellationToken = default)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Deciding an incident requires an active scoped transaction.");
        if (!Enum.IsDefined(command.Decision))
            throw new DomainException("Invalid incident decision.");

        var incident = await db.Incidents
            .FromSqlInterpolated($"SELECT * FROM incidents WHERE id = {incidentId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new IssueConflictException("incident_not_found", "Incident not found.");
        await guard.RequireAsync(incident.LabId, Perm.IncidentApprove, cancellationToken);
        if (incident.Status != IncidentStatus.Reported)
            throw new IssueConflictException("incident_already_decided", "Incident has already been decided.");
        if (incident.ReportedBy == currentUser.UserId)
            throw new IssueConflictException("reporter_cannot_decide", "Reporter cannot decide their own incident.");

        var target = await db.IssueLines.AsNoTracking()
            .Where(line => line.Id == incident.IssueLineId)
            .Select(line => new { line.IssueId, line.ItemId, line.LabId })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new IssueConflictException("issue_line_not_found", "Issue line not found.");
        var issue = await db.Issues
            .FromSqlInterpolated($"SELECT * FROM issues WHERE id = {target.IssueId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new IssueConflictException("issue_not_found", "Issue not found.");
        var item = await db.Items
            .FromSqlInterpolated($"SELECT * FROM items WHERE id = {target.ItemId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new IssueConflictException("item_not_found", "Item not found.");
        var line = await db.IssueLines
            .FromSqlInterpolated($"SELECT * FROM issue_lines WHERE id = {incident.IssueLineId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new IssueConflictException("issue_line_not_found", "Issue line not found.");
        if (incident.LabId != target.LabId || line.ItemId != item.Id || item.LabId != target.LabId)
            throw new IssueConflictException("invalid_incident", "Incident is not valid for this laboratory.");

        AssetUnit? asset = null;
        if (line.AssetUnitId is Guid assetId)
        {
            asset = await db.AssetUnits
                .FromSqlInterpolated($"SELECT * FROM asset_units WHERE id = {assetId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken)
                ?? throw new IssueConflictException("invalid_asset", "Asset unit not found.");
            if (asset.ItemId != item.Id || asset.LabId != target.LabId)
                throw new IssueConflictException("invalid_asset", "Asset is not valid for this issue line.");
        }

        switch (command.Decision)
        {
            case IncidentDecision.WriteOff:
                await ledger.ApplyAsync(item, asset, StockAction.WriteOff, -incident.Quantity, 0,
                    "incident", incident.Id, issue.DepartmentId, currentUser.UserId, clientIp,
                    cancellationToken: cancellationToken);
                if (asset is not null) asset.Status = AssetUnitStatus.WrittenOff;
                incident.Status = IncidentStatus.WrittenOff;
                break;
            case IncidentDecision.Recovered:
                line.QuantityIncident -= incident.Quantity;
                line.QuantityReturned += incident.Quantity;
                await ledger.ApplyAsync(item, asset, StockAction.IncidentRecovered, 0, incident.Quantity,
                    "incident", incident.Id, issue.DepartmentId, currentUser.UserId, clientIp,
                    cancellationToken: cancellationToken);
                if (asset is not null) asset.Status = AssetUnitStatus.Available;
                incident.Status = IncidentStatus.Recovered;
                break;
            case IncidentDecision.Reject:
                line.QuantityIncident -= incident.Quantity;
                line.LineStatus = IssueLineStatus.Open;
                if (asset is not null) asset.Status = AssetUnitStatus.Issued;
                incident.Status = IncidentStatus.Rejected;
                break;
            default:
                throw new DomainException("Invalid incident decision.");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        incident.DecidedBy = currentUser.UserId;
        incident.DecidedAt = now;
        incident.DecisionNotes = command.Notes;
        await RecomputeIssueAsync(issue, now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new IncidentDecisionResult(incident.Id, incident.Status);
    }

    private async Task RecomputeIssueAsync(Issue issue, DateTime now, CancellationToken cancellationToken)
    {
        var lines = await db.IssueLines.Where(line => line.IssueId == issue.Id)
            .ToListAsync(cancellationToken);
        issue.Status = IssueStateMachine.Recompute(issue, lines);
        issue.ClosedAt = issue.Status == IssueStatus.Closed ? now : null;
    }
}
