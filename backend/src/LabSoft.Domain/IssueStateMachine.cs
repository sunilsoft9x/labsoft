using LabSoft.Domain.Entities;

namespace LabSoft.Domain;

public static class IssueStateMachine
{
    public static void Transition(Issue issue, IssueStatus next)
    {
        ArgumentNullException.ThrowIfNull(issue);
        var allowed = (issue.IssueType, issue.Status, next) switch
        {
            (IssueType.Days, IssueStatus.Requested, IssueStatus.Approved or IssueStatus.Rejected or IssueStatus.Cancelled) => true,
            (IssueType.Days, IssueStatus.Approved, IssueStatus.Issued) => true,
            (IssueType.Hourly or IssueType.Days, IssueStatus.Issued, IssueStatus.PartiallyReturned or IssueStatus.Closed) => true,
            (IssueType.Hourly or IssueType.Days, IssueStatus.PartiallyReturned, IssueStatus.Closed) => true,
            _ => false
        };
        if (!allowed) throw new DomainException("Invalid issue status transition.");
        issue.Status = next;
    }

    public static IssueStatus Recompute(Issue issue, IReadOnlyCollection<IssueLine> lines)
    {
        ArgumentNullException.ThrowIfNull(issue);
        ArgumentNullException.ThrowIfNull(lines);
        if (issue.Status is not (IssueStatus.Issued or IssueStatus.PartiallyReturned or IssueStatus.Closed) || lines.Count == 0)
            throw new DomainException("Only handed-over issues with lines can be recomputed.");
        if (lines.Any(line => StockMath.Out(line) < 0 ||
            (line.LineStatus == IssueLineStatus.Closed) != (StockMath.Out(line) == 0)))
            throw new DomainException("Issue line status does not match its outstanding quantity.");

        return lines.All(line => line.LineStatus == IssueLineStatus.Closed)
            ? IssueStatus.Closed
            : lines.Any(line => line.QuantityReturned > 0 || line.QuantityConsumed > 0 || line.QuantityIncident > 0)
                ? IssueStatus.PartiallyReturned
                : IssueStatus.Issued;
    }

    public static bool IsOverdue(Issue issue, DateTime now) =>
        issue.Status is IssueStatus.Issued or IssueStatus.PartiallyReturned && issue.DueAt < now;
}
