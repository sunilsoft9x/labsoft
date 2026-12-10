using Hangfire;
using LabSoft.Infrastructure.Reports;

namespace LabSoft.WebApi.Reports;

public sealed class HangfireReportExportQueue(IBackgroundJobClient jobs) : IReportExportQueue
{
    public void Enqueue(Guid jobId) =>
        jobs.Enqueue<ReportExportWorker>(worker => worker.RunAsync(jobId, CancellationToken.None));

    public void ScheduleDeletion(Guid jobId) =>
        jobs.Schedule<ReportExportWorker>(worker => worker.DeleteOneAsync(jobId, CancellationToken.None),
            TimeSpan.FromDays(7));
}
