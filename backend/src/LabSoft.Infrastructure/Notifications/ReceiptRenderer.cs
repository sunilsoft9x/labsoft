using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using MimeKit;

namespace LabSoft.Infrastructure.Notifications;

public sealed class ReceiptRenderer(AppDbContext db, string from, byte[] hmacKey)
{
    private static readonly TimeZoneInfo Ist = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");

    public async Task<MimeMessage> RenderAsync(NotificationOutboxMessage message, CancellationToken cancellationToken)
    {
        var mail = new MimeMessage { MessageId = $"outbox-{message.Id:D}@labsoft" };
        mail.From.Add(MailboxAddress.Parse(from));
        mail.To.Add(MailboxAddress.Parse(message.ToAddress));
        foreach (var address in message.CcAddresses) mail.Cc.Add(MailboxAddress.Parse(address));

        if (message.Template == "OutboxFailure")
        {
            mail.Subject = "LabSoft notification delivery failed";
            mail.Body = new TextPart("plain") { Text = $"Notification {message.Payload.RootElement.GetProperty("failedId").GetGuid():D} failed after 8 attempts. Check the outbox." };
            return mail;
        }

        if (message.Template is "DaysApproved" or "DaysRejected")
        {
            var requestId = message.Payload.RootElement.GetProperty("issueId").GetGuid();
            var request = await db.Issues.AsNoTracking().SingleAsync(i => i.Id == requestId, cancellationToken);
            var decision = message.Template == "DaysApproved" ? "approved" : "rejected";
            mail.Subject = $"LabSoft Days request #{request.ReferenceNumber} {decision}";
            mail.Body = new TextPart("plain") { Text = $"Days request #{request.ReferenceNumber} was {decision}." };
            return mail;
        }

        if (message.Template == "IncidentReported")
        {
            var incidentId = message.Payload.RootElement.GetProperty("incidentId").GetGuid();
            var incident = await (
                from row in db.Incidents.AsNoTracking()
                join line in db.IssueLines.AsNoTracking() on row.IssueLineId equals line.Id
                join incidentIssue in db.Issues.AsNoTracking() on line.IssueId equals incidentIssue.Id
                join item in db.Items.AsNoTracking() on line.ItemId equals item.Id
                join incidentLab in db.Labs.AsNoTracking() on row.LabId equals incidentLab.Id
                where row.Id == incidentId
                select new
                {
                    row.Type,
                    row.Quantity,
                    row.Notes,
                    row.ReportedAt,
                    item.Name,
                    item.UnitCode,
                    LabName = incidentLab.Name,
                    incidentIssue.ReferenceNumber
                }).SingleAsync(cancellationToken);
            mail.Subject = $"LabSoft incident reported for issue #{incident.ReferenceNumber}";
            mail.Body = new TextPart("plain")
            {
                Text = $"Lab: {incident.LabName}{Environment.NewLine}" +
                    $"Issue reference: {incident.ReferenceNumber}{Environment.NewLine}" +
                    $"Item: {incident.Name}{Environment.NewLine}" +
                    $"Type: {incident.Type}{Environment.NewLine}" +
                    $"Quantity: {incident.Quantity.ToString("0.###", CultureInfo.InvariantCulture)} {incident.UnitCode}{Environment.NewLine}" +
                    $"Reported: {FormatIst(incident.ReportedAt)}{Environment.NewLine}" +
                    $"Notes: {incident.Notes}"
            };
            return mail;
        }

        if (message.Template == "LowStockDigest")
        {
            var payload = message.Payload.RootElement;
            var labName = payload.GetProperty("labName").GetString()
                ?? throw new InvalidOperationException("Low-stock digest has no laboratory name.");
            var date = payload.GetProperty("date").GetString()
                ?? throw new InvalidOperationException("Low-stock digest has no date.");
            var digestBody = new StringBuilder()
                .AppendLine($"Low-stock digest for {labName} ({date})")
                .AppendLine();
            foreach (var item in payload.GetProperty("items").EnumerateArray())
            {
                digestBody.AppendLine(
                    $"- {item.GetProperty("name").GetString()} ({item.GetProperty("sku").GetString()}): " +
                    $"{item.GetProperty("availableQty").GetDecimal().ToString("0.###", CultureInfo.InvariantCulture)} " +
                    $"{item.GetProperty("unitCode").GetString()} available; threshold " +
                    $"{item.GetProperty("minThreshold").GetDecimal().ToString("0.###", CultureInfo.InvariantCulture)}; " +
                    $"30-day burn rate {item.GetProperty("burnRatePerDay").GetDecimal().ToString("0.###", CultureInfo.InvariantCulture)} " +
                    $"{item.GetProperty("unitCode").GetString()}/day.");
                digestBody.AppendLine($"  Raise a purchase order: {item.GetProperty("purchaseOrderUrl").GetString()}");
            }

            mail.Subject = $"LabSoft low-stock digest for {labName}";
            mail.Body = new TextPart("plain") { Text = digestBody.ToString() };
            return mail;
        }

        if (message.Template == "IntegrityAlert")
        {
            var payload = message.Payload.RootElement;
            var checkedAt = payload.GetProperty("checkedAt").GetDateTime();
            var findings = payload.GetProperty("findings").EnumerateArray()
                .Select(finding => finding.GetString()
                    ?? throw new InvalidOperationException("Integrity alert contains an empty finding."))
                .ToArray();
            var alertBody = new StringBuilder()
                .AppendLine($"Nightly stock integrity check found {payload.GetProperty("findingCount").GetInt32()} violation(s).")
                .AppendLine($"Checked: {FormatIst(checkedAt)}");
            foreach (var finding in findings) alertBody.AppendLine($"- {finding}");

            mail.Subject = "LabSoft stock integrity check failed";
            mail.Body = new TextPart("plain") { Text = alertBody.ToString() };
            return mail;
        }

        if (message.Template is "HourlyPreDue" or "HourlyOverdue" or "DaysAdvance" or "DaysOverdue")
        {
            var reminderIssueId = message.Payload.RootElement.GetProperty("issueId").GetGuid();
            var reminder = await (
                from row in db.Issues.AsNoTracking()
                join reminderLab in db.Labs.AsNoTracking() on row.LabId equals reminderLab.Id
                where row.Id == reminderIssueId
                select new { row.ReferenceNumber, row.DueAt, LabName = reminderLab.Name }).SingleAsync(cancellationToken);
            if (reminder.DueAt is null) throw new InvalidOperationException("Reminder issue has no due date.");
            var overdueDays = message.Template == "DaysOverdue"
                ? message.Payload.RootElement.GetProperty("overdueDays").GetInt32()
                : 0;
            var description = message.Template switch
            {
                "HourlyPreDue" => "This hourly issue is due soon.",
                "HourlyOverdue" => "This hourly issue is overdue. Please return the items to the lab.",
                "DaysAdvance" => "This Days issue is due within the next 24 hours.",
                _ => $"This Days issue is overdue by {overdueDays} day(s). Please return the items to the lab."
            };
            var issueType = message.Template.StartsWith("Hourly", StringComparison.Ordinal) ? "hourly" : "Days";
            mail.Subject = $"LabSoft {issueType} reminder for issue #{reminder.ReferenceNumber}";
            mail.Body = new TextPart("plain")
            {
                Text = $"Lab: {reminder.LabName}{Environment.NewLine}" +
                    $"Issue reference: {reminder.ReferenceNumber}{Environment.NewLine}" +
                    $"Due: {FormatIst(reminder.DueAt.Value)}{Environment.NewLine}" +
                    description
            };
            return mail;
        }

        if (message.Template is not ("IssueReceipt" or "ReturnReceipt"))
            throw new InvalidOperationException($"Unknown notification template: {message.Template}");
        if (hmacKey.Length == 0) throw new InvalidOperationException("Receipt HMAC key is required.");
        var issueId = message.Payload.RootElement.GetProperty("issueId").GetGuid();
        var issue = await db.Issues.AsNoTracking().SingleAsync(i => i.Id == issueId, cancellationToken);
        var lab = await db.Labs.AsNoTracking().SingleAsync(l => l.Id == issue.LabId, cancellationToken);
        var lines = await (from line in db.IssueLines.AsNoTracking()
                           join item in db.Items.AsNoTracking() on line.ItemId equals item.Id
                           join asset in db.AssetUnits.AsNoTracking() on line.AssetUnitId equals asset.Id into assets
                           from asset in assets.DefaultIfEmpty()
                           where line.IssueId == issueId
                           orderby line.Id
                           select new { item.Name, item.UnitCode, AssetTag = asset == null ? null : asset.AssetTag,
                               line.QuantityIssued, line.QuantityReturned, line.QuantityConsumed }).ToListAsync(cancellationToken);
        var hash = HMACSHA256.HashData(hmacKey, Encoding.UTF8.GetBytes(issueId.ToString("D")));
        var code = Convert.ToHexString(hash.AsSpan(0, 8));
        var isReturn = message.Template == "ReturnReceipt";
        mail.Subject = $"LabSoft {(isReturn ? "return" : "issue")} receipt #{issue.ReferenceNumber}";
        var body = new StringBuilder()
            .AppendLine($"Lab: {lab.Name}")
            .AppendLine($"Issue reference: {issue.ReferenceNumber}")
            .AppendLine($"Verification code: {code}");
        if (issue.IssuedAt is DateTime issued) body.AppendLine($"Issued: {FormatIst(issued)}");
        if (issue.DueAt is DateTime due) body.AppendLine($"Due: {FormatIst(due)}");
        if (isReturn && issue.ClosedAt is DateTime closed) body.AppendLine($"Closed: {FormatIst(closed)}");
        foreach (var line in lines)
        {
            body.Append($"- {line.Name}");
            if (line.AssetTag is not null) body.Append($" ({line.AssetTag})");
            body.Append($": issued {line.QuantityIssued.ToString("0.###", CultureInfo.InvariantCulture)} {line.UnitCode}");
            if (isReturn)
                body.Append($", returned {line.QuantityReturned.ToString("0.###", CultureInfo.InvariantCulture)}, consumed {line.QuantityConsumed.ToString("0.###", CultureInfo.InvariantCulture)}");
            body.AppendLine();
        }
        mail.Body = new TextPart("plain") { Text = body.ToString() };
        return mail;
    }

    private static string FormatIst(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(utc, Ist).ToString("yyyy-MM-dd HH:mm 'IST'", CultureInfo.InvariantCulture);
}
