using Hangfire;
using Hangfire.Common;
using Hangfire.Storage;
using LabSoft.Infrastructure.Notifications;
using LabSoft.Infrastructure.Reports;

namespace LabSoft.WebApi;

public sealed class OutboxScheduler(
    IServiceProvider services, IConfiguration configuration, ILogger<OutboxScheduler> logger) : IHostedService
{
    private BackgroundJobServer? server;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(LabSoft.WebApi.Hosting.HostingConfiguration.ResolveConnectionString(configuration)))
        {
            logger.LogWarning("Background job server is disabled.");
            return Task.CompletedTask;
        }

        var mailEnabled = !string.IsNullOrWhiteSpace(configuration["Smtp:Host"]);
        if (mailEnabled)
        {
            using var scope = services.CreateScope();
            _ = scope.ServiceProvider.GetRequiredService<ReceiptRenderer>();
            _ = scope.ServiceProvider.GetRequiredService<IMailSender>();
        }
        var storage = services.GetRequiredService<JobStorage>();
        var manager = new RecurringJobManager(storage);
        var ist = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
        if (mailEnabled)
            manager.AddOrUpdate("outbox", Job.FromExpression<OutboxDispatcher>(
                job => job.RunAsync(CancellationToken.None)), "* * * * *",
                new RecurringJobOptions { TimeZone = ist });
        else
            manager.RemoveIfExists("outbox");
        manager.AddOrUpdate("hourly-reminders", Job.FromExpression<ReminderJobs>(
            job => job.HourlyAsync(CancellationToken.None)), "*/5 * * * *",
            new RecurringJobOptions { TimeZone = ist });
        manager.AddOrUpdate("days-reminders", Job.FromExpression<ReminderJobs>(
            job => job.DaysAsync(CancellationToken.None)), "0 9 * * *",
            new RecurringJobOptions { TimeZone = ist });
        manager.AddOrUpdate("lowstock", Job.FromExpression<LowStockDigestJob>(
            job => job.RunAsync(CancellationToken.None)), "0 16 * * *",
            new RecurringJobOptions { TimeZone = ist });
        manager.AddOrUpdate("integrity", Job.FromExpression<IntegrityJob>(
            job => job.RunAsync(CancellationToken.None)), "0 2 * * *",
            new RecurringJobOptions { TimeZone = ist });
        manager.AddOrUpdate("report-export-cleanup", Job.FromExpression<ReportExportWorker>(
            job => job.DeleteExpiredAsync(CancellationToken.None)), "0 3 * * *",
            new RecurringJobOptions { TimeZone = ist });
        server = new BackgroundJobServer(new BackgroundJobServerOptions
        {
            Activator = services.GetRequiredService<JobActivator>()
        }, storage);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (server is not { } running) return;
        server = null;
        // Stop the way Hangfire's own hosted service does: signal, then wait asynchronously and only
        // until the host's shutdown timeout. BackgroundJobServer.Dispose() alone waits with an
        // infinite timeout on a blocked thread, which hung the test host in CI (seen on T-29).
        running.SendStop();
        try
        {
            await running.WaitForShutdownAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("Outbox scheduler did not stop before the host shutdown timeout.");
        }
        finally
        {
            // WaitForShutdownAsync marks the server as awaited, so Dispose releases resources
            // without starting a second, unbounded wait.
            running.Dispose();
        }
    }
}
