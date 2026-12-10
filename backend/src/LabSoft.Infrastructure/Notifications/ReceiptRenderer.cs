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
