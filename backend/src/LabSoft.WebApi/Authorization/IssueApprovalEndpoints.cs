using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.WebApi.Authorization;

public static class IssueApprovalEndpoints
{
    public static void MapIssueApprovalEndpoints(this WebApplication app)
    {
        app.MapPost("/api/issue-requests/{issueId:guid}/approve", ApproveDaysIssueAsync)
            .RequireAuthorization()
            .WithName("ApproveDaysIssue");
    }

    private static async Task<IResult> ApproveDaysIssueAsync(
        Guid issueId,
        ICurrentUser currentUser,
        LabGuard guard,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        var issue = await db.Issues.SingleOrDefaultAsync(issue => issue.Id == issueId, cancellationToken);
        if (issue is null)
        {
            return TypedResults.NotFound();
        }

        var isFallback = await guard.RequireAsync(
            issue.LabId,
            Perm.IssueDaysApprove,
            cancellationToken);
        if (issue.IssueType != IssueType.Days || issue.Status != IssueStatus.Requested)
        {
            return TypedResults.Conflict();
        }

        if (issue.RequestedBy == currentUser.UserId)
        {
            return TypedResults.Conflict();
        }

        issue.Status = IssueStatus.Approved;
        issue.ApprovedBy = currentUser.UserId;
        issue.ApprovedAt = DateTime.UtcNow;
        issue.IsFallback = isFallback;
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }
}
