using System.Net;
using System.Text.Json;
using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Ledger;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.Infrastructure.Stock;

public sealed record CreateIssueLine(Guid ItemId, decimal Qty, Guid? AssetUnitId);
public sealed record CreateIssueCommand(
    Guid StudentId, Guid? CourseId, IdentificationMethod IdentificationMethod,
    int? DurationMinutes, string? Purpose, IReadOnlyList<CreateIssueLine> Lines);
public sealed record IssueResult(Guid Id, long ReferenceNumber, DateTime DueAt);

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
        if (command.CourseId is Guid courseId &&
            !await db.Courses.AsNoTracking().AnyAsync(course => course.Id == courseId && course.IsActive, cancellationToken))
            throw new IssueConflictException("invalid_course", "Course not found or inactive.");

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
        var due = DueCalculator.Compute(IssueType.Hourly, now, command.DurationMinutes, null, settings);
        if (due.Kind == DueResultKind.LabClosed)
            throw new IssueConflictException("lab_closed", "The lab is closed.");
        var issue = new Issue
        {
            LabId = lab.Id, DepartmentId = lab.DepartmentId, StudentId = student.Id,
            CourseId = command.CourseId, IssueType = IssueType.Hourly, Status = IssueStatus.Issued,
            IssuedBy = currentUser.UserId, IssuedAt = now, DueAt = due.DueAt,
            IdentificationMethod = command.IdentificationMethod, Purpose = command.Purpose,
            IdempotencyKey = idempotencyKey
        };
        db.Issues.Add(issue);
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
                "issue_line", line.Id, lab.DepartmentId, currentUser.UserId, clientIp,
                cancellationToken: cancellationToken);
            if (item.AvailableQty < item.MinThreshold)
                item.BelowThresholdSince ??= now;
        }
        if (!student.NotifyPrefs.RootElement.TryGetProperty("receipts", out var preference) ||
            preference.ValueKind != JsonValueKind.False)
        {
            db.NotificationOutbox.Add(new NotificationOutboxMessage
            {
                DedupeKey = $"issue-receipt:{issue.Id}", Template = "IssueReceipt",
                ToAddress = student.Email, Payload = JsonSerializer.SerializeToDocument(new { issueId = issue.Id })
            });
        }
        await db.SaveChangesAsync(cancellationToken);
        return new IssueResult(issue.Id, issue.ReferenceNumber, issue.DueAt!.Value);
    }
}
