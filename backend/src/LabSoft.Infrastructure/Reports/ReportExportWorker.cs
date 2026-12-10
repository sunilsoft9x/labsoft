using System.Text.Json;
using LabSoft.Application.Authorization;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LabSoft.Infrastructure.Reports;

public interface IReportExportQueue
{
    void Enqueue(Guid jobId);
    void ScheduleDeletion(Guid jobId);
}

public sealed class ReportExportWorker(
    AppDbContext db, TxRunner tx, IPermissionService permissions, ReportService reports,
    ReportRenderer renderer, IReportExportQueue queue, TimeProvider clock, ILogger<ReportExportWorker> logger)
{
    public async Task RunAsync(Guid jobId, CancellationToken ct)
    {
        try
        {
            await tx.RunAsync(new DatabaseScope([], true), async token =>
            {
                var job = await db.ReportExportJobs.FromSqlInterpolated(
                        $"SELECT * FROM report_export_jobs WHERE id = {jobId} FOR UPDATE")
                    .SingleOrDefaultAsync(token)
                    ?? throw new InvalidOperationException($"Export job {jobId} is not committed.");
                if (job.Status == "Completed") return true;
                var visible = (await permissions.LabsAsync(job.OwnerId, token)).ToHashSet();
                if (!job.LabIds.All(visible.Contains))
                    throw new InvalidOperationException("The export owner no longer has access to every requested laboratory.");
                foreach (var labId in job.LabIds)
                {
                    if (!await permissions.HasAsync(job.OwnerId, labId, Perm.ReportsExport, token))
                        throw new InvalidOperationException("The export owner no longer has export permission.");
                    if (job.CostLabIds.Contains(labId) &&
                        !await permissions.HasAsync(job.OwnerId, labId, Perm.CostView, token))
                        throw new InvalidOperationException("The export owner no longer has cost permission.");
                }

                var labScope = string.Join(',', job.LabIds.Select(id => id.ToString("D")));
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT set_config('app.lab_ids', {labScope}, true)", token);
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT set_config('app.user_id', {job.OwnerId.ToString("D")}, true)", token);
                await db.Database.ExecuteSqlRawAsync("SELECT set_config('app.bypass_rls', 'off', true)", token);
                var filters = JsonSerializer.Deserialize<ReportFilters>(job.FiltersJson)
                    ?? throw new InvalidOperationException("Stored report filters are invalid.");
                var result = await reports.CreateAsync(job.ReportType, filters, job.LabIds, job.CostLabIds, token);
                job.FileContents = renderer.Render(result, job.Format);
                job.CompletedAt = clock.GetUtcNow().UtcDateTime;
                job.Status = "Completed";
                await db.SaveChangesAsync(token);
                queue.ScheduleDeletion(job.Id);
                return true;
            }, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Report export {JobId} failed.", jobId);
            db.ChangeTracker.Clear();
            await tx.RunAsync(new DatabaseScope([], true), async token =>
            {
                var failed = await db.ReportExportJobs.SingleOrDefaultAsync(job => job.Id == jobId, token);
                if (failed is not null && failed.Status != "Completed")
                {
                    failed.Status = "Failed";
                    await db.SaveChangesAsync(token);
                }
                return true;
            }, CancellationToken.None);
            throw;
        }
    }

    public async Task DeleteExpiredAsync(CancellationToken ct)
    {
        var cutoff = clock.GetUtcNow().UtcDateTime.AddDays(-7);
        await tx.RunAsync(new DatabaseScope([], true), async token =>
        {
            await db.ReportExportJobs.Where(job => job.CompletedAt != null && job.CompletedAt <= cutoff)
                .ExecuteDeleteAsync(token);
            return true;
        }, ct);
    }

    public async Task DeleteOneAsync(Guid jobId, CancellationToken ct)
    {
        var cutoff = clock.GetUtcNow().UtcDateTime.AddDays(-7);
        await tx.RunAsync(new DatabaseScope([], true), async token =>
        {
            await db.ReportExportJobs.Where(job => job.Id == jobId && job.CompletedAt != null &&
                job.CompletedAt <= cutoff).ExecuteDeleteAsync(token);
            return true;
        }, ct);
    }
}
