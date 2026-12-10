using Hangfire;
using Hangfire.Common;
using Hangfire.Storage;
using LabSoft.Infrastructure.Notifications;

namespace LabSoft.WebApi;

public sealed class OutboxScheduler(
    IServiceProvider services, IConfiguration configuration, ILogger<OutboxScheduler> logger) : IHostedService
{
    private BackgroundJobServer? server;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(configuration["Smtp:Host"]))
        {
            logger.LogWarning("Outbox scheduler is disabled because Smtp:Host is not configured.");
            return Task.CompletedTask;
        }

        using (var scope = services.CreateScope())
        {
            _ = scope.ServiceProvider.GetRequiredService<ReceiptRenderer>();
            _ = scope.ServiceProvider.GetRequiredService<IMailSender>();
        }
        var storage = services.GetRequiredService<JobStorage>();
        var manager = new RecurringJobManager(storage);
        manager.AddOrUpdate("outbox", Job.FromExpression<OutboxDispatcher>(
            job => job.RunAsync(CancellationToken.None)), "* * * * *",
            new RecurringJobOptions { TimeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata") });
        server = new BackgroundJobServer(new BackgroundJobServerOptions
        {
            Activator = services.GetRequiredService<JobActivator>()
        }, storage);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        server?.Dispose();
        return Task.CompletedTask;
    }
}
