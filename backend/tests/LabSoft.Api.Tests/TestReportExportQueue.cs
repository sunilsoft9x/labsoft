using LabSoft.Infrastructure.Reports;

namespace LabSoft.Api.Tests;

internal sealed class TestReportExportQueue : IReportExportQueue
{
    public List<Guid> Jobs { get; } = [];
    public void Enqueue(Guid jobId) => Jobs.Add(jobId);
    public void ScheduleDeletion(Guid jobId) { }
}
