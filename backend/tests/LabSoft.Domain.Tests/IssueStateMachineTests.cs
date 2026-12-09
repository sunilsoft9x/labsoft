using LabSoft.Domain.Entities;

namespace LabSoft.Domain.Tests;

public sealed class IssueStateMachineTests
{
    [Fact]
    public void DaysTransitionsRequireApprovalAndRequestedCanBeRejectedOrCancelled()
    {
        var issue = new Issue { IssueType = IssueType.Days, Status = IssueStatus.Requested };
        Assert.Throws<DomainException>(() => IssueStateMachine.Transition(issue, IssueStatus.Issued));
        IssueStateMachine.Transition(issue, IssueStatus.Approved);
        IssueStateMachine.Transition(issue, IssueStatus.Issued);
        IssueStateMachine.Transition(issue, IssueStatus.PartiallyReturned);
        IssueStateMachine.Transition(issue, IssueStatus.Closed);
        Assert.Throws<DomainException>(() => IssueStateMachine.Transition(issue, IssueStatus.Issued));
        foreach (var target in new[] { IssueStatus.Rejected, IssueStatus.Cancelled })
        {
            issue.Status = IssueStatus.Requested;
            IssueStateMachine.Transition(issue, target);
            Assert.Equal(target, issue.Status);
        }
        issue.IssueType = IssueType.Hourly;
        issue.Status = IssueStatus.Requested;
        Assert.Throws<DomainException>(() => IssueStateMachine.Transition(issue, IssueStatus.Approved));
    }

    [Fact]
    public void RecomputeUsesAllLinesAndCanReopenAfterRejectedIncident()
    {
        var issue = new Issue { IssueType = IssueType.Hourly, Status = IssueStatus.Issued };
        var a = new IssueLine { QuantityIssued = 2, QuantityReturned = 2, LineStatus = IssueLineStatus.Closed };
        var b = new IssueLine { QuantityIssued = 1 };
        Assert.Equal(IssueStatus.PartiallyReturned, IssueStateMachine.Recompute(issue, [a, b]));
        b.QuantityIncident = 1;
        b.LineStatus = IssueLineStatus.Closed;
        Assert.Equal(IssueStatus.Closed, IssueStateMachine.Recompute(issue, [a, b]));
        issue.Status = IssueStatus.Closed;
        b.QuantityIncident = 0;
        b.LineStatus = IssueLineStatus.Open;
        Assert.Equal(IssueStatus.PartiallyReturned, IssueStateMachine.Recompute(issue, [a, b]));
        b.LineStatus = IssueLineStatus.Closed;
        Assert.Throws<DomainException>(() => IssueStateMachine.Recompute(issue, [a, b]));
    }

    [Fact]
    public void OverdueIsDerivedAndStrictlyAfterDue()
    {
        var now = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        var issue = new Issue { Status = IssueStatus.Issued, DueAt = now };
        Assert.False(IssueStateMachine.IsOverdue(issue, now));
        Assert.True(IssueStateMachine.IsOverdue(issue, now.AddTicks(1)));
        issue.Status = IssueStatus.PartiallyReturned;
        Assert.True(IssueStateMachine.IsOverdue(issue, now.AddTicks(1)));
        issue.Status = IssueStatus.Closed;
        Assert.False(IssueStateMachine.IsOverdue(issue, now.AddTicks(1)));
    }
}
