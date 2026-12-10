using System.Net.Http.Json;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Notifications;
using LabSoft.Infrastructure.Persistence;
using LabSoft.Infrastructure.Reports;
using LabSoft.Infrastructure.Stock;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using Npgsql;
using Hangfire;

namespace LabSoft.Integration.Tests;

public sealed class OutboxTests(OutboxFixture fixture) : IClassFixture<OutboxFixture>
{
    [Fact]
    public async Task DuplicateKeys_SendOnceThroughMailpit_WithIssueAndReturnReceipts()
    {
        await fixture.ResetAsync();
        var item = await fixture.Stock.CreateItemAsync(10, kind: ItemKind.Consumable, unitCode: "m");
        var issue = await fixture.Stock.IssueAsync([new(item, 10, null)]);
        await fixture.Stock.ReturnAsync(await fixture.Stock.GetLineIdAsync(issue.Id, item), 6);
        await using var db = fixture.Stock.CreateDb();
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await new Outbox(db).EnqueueAsync($"issue-receipt:{issue.Id}", "IssueReceipt",
                "student@chitkara.edu.in", issue.Id);
            await tx.CommitAsync();
        }
        Assert.Equal(2, await db.NotificationOutbox.CountAsync());

        await fixture.DispatchAsync(new MailSender(fixture.Mailpit.Hostname,
            fixture.Mailpit.GetMappedPublicPort(1025), false));
        using var http = new HttpClient { BaseAddress = new Uri($"http://{fixture.Mailpit.Hostname}:{fixture.Mailpit.GetMappedPublicPort(8025)}") };
        using var listing = await http.GetFromJsonAsync<JsonDocument>("/api/v1/messages");
        Assert.NotNull(listing);
        Assert.Equal(2, listing.RootElement.GetProperty("total").GetInt32());
        var rawMessages = new List<string>();
        foreach (var entry in listing.RootElement.GetProperty("messages").EnumerateArray())
            rawMessages.Add(await http.GetStringAsync($"/api/v1/message/{entry.GetProperty("ID").GetString()}/raw"));
        var rows = await db.NotificationOutbox.AsNoTracking().ToListAsync();
        Assert.All(rows, row =>
        {
            Assert.Equal(NotificationStatus.Sent, row.Status);
            Assert.Contains(rawMessages, raw => raw.Contains($"Message-Id: <outbox-{row.Id:D}@labsoft>", StringComparison.OrdinalIgnoreCase));
        });
        Assert.Contains(rawMessages, raw => raw.Contains("Due: 2026-12-07 13:30 IST", StringComparison.Ordinal));
        Assert.Contains(rawMessages, raw => raw.Contains("returned 6, consumed 4", StringComparison.Ordinal));
        var digest = HMACSHA256.HashData(Encoding.UTF8.GetBytes("test-hmac-key"), Encoding.UTF8.GetBytes(issue.Id.ToString("D")));
        var expectedCode = Convert.ToHexString(digest.AsSpan(0, 8));
        Assert.All(rawMessages, raw =>
        {
            Assert.Contains($"Verification code: {expectedCode}", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("cost", raw, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public async Task Enqueue_RollsBackAndRequiresTransaction()
    {
        await fixture.ResetAsync();
        await using var db = fixture.Stock.CreateDb();
        var outbox = new Outbox(db);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            outbox.EnqueueAsync("rollback", "IssueReceipt", "student@chitkara.edu.in", Guid.NewGuid()));
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await outbox.EnqueueAsync("rollback", "IssueReceipt", "student@chitkara.edu.in", Guid.NewGuid());
            await tx.RollbackAsync();
        }
        Assert.Empty(await db.NotificationOutbox.ToListAsync());
    }

    [Fact]
    public async Task FailureInSecondMessage_PreservesFirstAndRetryHasSameMessageId()
    {
        await fixture.ResetAsync();
        var firstItem = await fixture.Stock.CreateItemAsync(1);
        var secondItem = await fixture.Stock.CreateItemAsync(1);
        await fixture.Stock.IssueAsync([new(firstItem, 1, null)]);
        await fixture.Stock.IssueAsync([new(secondItem, 1, null)]);
        var sender = new RecordingSender(failOnSend: 2);
        await fixture.DispatchAsync(sender);
        await using var db = fixture.Stock.CreateDb();
        var rows = await db.NotificationOutbox.AsNoTracking().OrderBy(row => row.Id).ToListAsync();
        Assert.Equal(NotificationStatus.Sent, rows[0].Status);
        Assert.Equal(NotificationStatus.Pending, rows[1].Status);
        Assert.Equal(1, sender.Opens);
        fixture.Clock.Now = new DateTimeOffset(rows[1].NextAttemptAt, TimeSpan.Zero);
        await fixture.DispatchAsync(sender);
        Assert.Equal(sender.MessageIds[1], sender.MessageIds[2]);
        Assert.Equal(2, await db.NotificationOutbox.CountAsync(row => row.Status == NotificationStatus.Sent));
    }

    [Fact]
    public async Task SmtpConnectionFailure_BacksOffAndFailsAfterEightAttempts()
    {
        await fixture.ResetAsync();
        var item = await fixture.Stock.CreateItemAsync(1);
        var issue = await fixture.Stock.IssueAsync([new(item, 1, null)]);
        await using (var setup = fixture.Stock.CreateDb())
        {
            setup.StaffUsers.Add(new StaffUser
            {
                Email = $"{Guid.NewGuid():N}@chitkara.edu.in", FullName = "Administrator", IsSuperAdmin = true
            });
            await setup.SaveChangesAsync();
        }
        var sender = new MailSender("127.0.0.1", 1, false);
        for (var attempt = 1; attempt <= 8; attempt++)
        {
            var before = fixture.Clock.Now.UtcDateTime;
            await fixture.DispatchAsync(sender);
            await using var db = fixture.Stock.CreateDb();
            var row = await db.NotificationOutbox.AsNoTracking().SingleAsync(row => row.DedupeKey == $"issue-receipt:{issue.Id}");
            Assert.Equal(attempt, row.Attempts);
            Assert.Equal(before.AddMinutes(Math.Pow(2, attempt)), row.NextAttemptAt);
            Assert.False(string.IsNullOrWhiteSpace(row.LastError));
            Assert.Equal(attempt == 8 ? NotificationStatus.Failed : NotificationStatus.Pending, row.Status);
            fixture.Clock.Now = new DateTimeOffset(row.NextAttemptAt, TimeSpan.Zero);
        }
        await using var verify = fixture.Stock.CreateDb();
        var failed = await verify.NotificationOutbox.SingleAsync(row => row.DedupeKey == $"issue-receipt:{issue.Id}");
        Assert.Single(await verify.NotificationOutbox.Where(row => row.DedupeKey.StartsWith($"outbox-failed:{failed.Id}")).ToListAsync());
    }

    [Fact]
    public async Task ConcurrentDispatchers_DoNotSendAClaimedMessageTwice()
    {
        await fixture.ResetAsync();
        var item = await fixture.Stock.CreateItemAsync(1);
        await fixture.Stock.IssueAsync([new(item, 1, null)]);
        var sender = new BlockingSender();
        var first = fixture.DispatchAsync(sender);
        try
        {
            await sender.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            fixture.Clock.Now = fixture.Clock.Now.AddMinutes(3);
            await fixture.DispatchAsync(sender);
            Assert.Equal(1, sender.SendCount);
        }
        finally
        {
            sender.Release.TrySetResult(true);
            await first;
        }
        await using var db = fixture.Stock.CreateDb();
        Assert.Equal(NotificationStatus.Sent, (await db.NotificationOutbox.SingleAsync()).Status);
    }

    [Fact]
    public async Task InterruptedSend_IsRetriedAfterBackoffWithSameMessageId()
    {
        await fixture.ResetAsync();
        var item = await fixture.Stock.CreateItemAsync(1);
        await fixture.Stock.IssueAsync([new(item, 1, null)]);
        using var cancellation = new CancellationTokenSource();
        var sender = new BlockingSender();
        var first = fixture.DispatchAsync(sender, cancellation.Token);
        await sender.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await using var db = fixture.Stock.CreateDb();
        var row = await db.NotificationOutbox.AsNoTracking().SingleAsync();
        Assert.Equal(NotificationStatus.Pending, row.Status);
        Assert.Equal(1, row.Attempts);
        Assert.Contains("interrupted", row.LastError, StringComparison.OrdinalIgnoreCase);
        var retry = new RecordingSender(failOnSend: 0);
        await fixture.DispatchAsync(retry);
        Assert.Empty(retry.MessageIds);
        fixture.Clock.Now = new DateTimeOffset(row.NextAttemptAt, TimeSpan.Zero);
        await fixture.DispatchAsync(retry);
        Assert.Equal($"outbox-{row.Id:D}@labsoft", Assert.Single(retry.MessageIds));
        Assert.Equal(NotificationStatus.Sent, (await db.NotificationOutbox.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task Migrate_ProvisionsHangfireForRuntimeRoleAndRegistersDispatcher()
    {
        await fixture.ResetAsync();
        await using var db = fixture.Stock.CreateDb();
        await db.Database.ExecuteSqlRawAsync("ALTER ROLE labsoft_app PASSWORD 'labsoft_test_password'");
        var ownerConnection = db.Database.GetConnectionString()!;
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("migrate");
        start.Environment["ConnectionStrings__Db"] = ownerConnection;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start migration.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, (await stdout) + (await stderr));

        var runtimeConnection = new NpgsqlConnectionStringBuilder(ownerConnection)
        {
            Username = "labsoft_app", Password = "labsoft_test_password"
        }.ConnectionString;
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Db"] = runtimeConnection,
                ["Smtp:Host"] = fixture.Mailpit.Hostname,
                ["Smtp:Port"] = fixture.Mailpit.GetMappedPublicPort(1025).ToString(),
                ["Smtp:UseStartTls"] = "false",
                ["Smtp:From"] = "labsoft-noreply@chitkara.edu.in",
                ["Receipt:HmacKey"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("test-hmac-key"))
            })));
        using var client = factory.CreateClient();
        using var connection = factory.Services.GetRequiredService<JobStorage>().GetConnection();
        var recurringJobs = connection.GetAllItemsFromSet("recurring-jobs");
        Assert.Contains("outbox", recurringJobs);
        Assert.Contains("hourly-reminders", recurringJobs);
        Assert.Contains("days-reminders", recurringJobs);
        Assert.Contains("report-export-cleanup", recurringJobs);
        var hourlySchedule = connection.GetAllEntriesFromHash("recurring-job:hourly-reminders");
        Assert.Equal("*/5 * * * *", hourlySchedule["Cron"]);
        Assert.Equal("Asia/Kolkata", hourlySchedule["TimeZoneId"]);
        var daysSchedule = connection.GetAllEntriesFromHash("recurring-job:days-reminders");
        Assert.Equal("0 9 * * *", daysSchedule["Cron"]);
        Assert.Equal("Asia/Kolkata", daysSchedule["TimeZoneId"]);
        var item = await fixture.Stock.CreateItemAsync(1);
        var issue = await fixture.Stock.IssueAsync([new(item, 1, null)]);
        factory.Services.GetRequiredService<IBackgroundJobClient>()
            .Enqueue<OutboxDispatcher>(job => job.RunAsync(CancellationToken.None));
        var until = DateTime.UtcNow.AddSeconds(45);
        NotificationStatus status;
        do
        {
            status = await db.NotificationOutbox.AsNoTracking()
                .Where(row => row.DedupeKey == $"issue-receipt:{issue.Id}")
                .Select(row => row.Status).SingleAsync();
            if (status == NotificationStatus.Sent) break;
            await Task.Delay(250);
        } while (DateTime.UtcNow < until);
        Assert.Equal(NotificationStatus.Sent, status);
        using var http = new HttpClient { BaseAddress = new Uri($"http://{fixture.Mailpit.Hostname}:{fixture.Mailpit.GetMappedPublicPort(8025)}") };
        using var listing = await http.GetFromJsonAsync<JsonDocument>("/api/v1/messages");
        Assert.Equal(1, listing!.RootElement.GetProperty("total").GetInt32());

        var labId = await db.Items.Where(value => value.Id == item).Select(value => value.LabId).SingleAsync();
        var export = new ReportExportJob
        {
            OwnerId = fixture.Stock.InchargeId, ReportType = "stock-register", Format = "xlsx",
            FiltersJson = JsonSerializer.Serialize(new ReportFilters(To: DateTimeOffset.UtcNow.AddMinutes(1))),
            LabIds = [labId], CostLabIds = [labId], CreatedAt = DateTime.UtcNow
        };
        db.ReportExportJobs.Add(export);
        await db.SaveChangesAsync();
        using (var scope = factory.Services.CreateScope())
            scope.ServiceProvider.GetRequiredService<IReportExportQueue>().Enqueue(export.Id);
        var exportDeadline = DateTime.UtcNow.AddSeconds(45);
        ReportExportJob? result;
        do
        {
            result = await db.ReportExportJobs.AsNoTracking().SingleAsync(job => job.Id == export.Id);
            if (result.Status == "Completed") break;
            await Task.Delay(250);
        } while (DateTime.UtcNow < exportDeadline);
        Assert.Equal("Completed", result.Status);
        Assert.NotEmpty(result.FileContents!);
    }

    private sealed class BlockingSender : IMailSender, IMailSession
    {
        public TaskCompletionSource<bool> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int SendCount { get; private set; }
        public Task<IMailSession> OpenAsync(CancellationToken cancellationToken) => Task.FromResult<IMailSession>(this);
        public async Task SendAsync(MimeMessage message, CancellationToken cancellationToken)
        {
            SendCount++;
            Started.TrySetResult(true);
            await Release.Task.WaitAsync(cancellationToken);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class RecordingSender(int failOnSend) : IMailSender
    {
        public int Opens { get; private set; }
        public List<string> MessageIds { get; } = [];
        public Task<IMailSession> OpenAsync(CancellationToken cancellationToken)
        {
            Opens++;
            return Task.FromResult<IMailSession>(new Session(this, failOnSend));
        }

        private sealed class Session(RecordingSender sender, int failOnSend) : IMailSession
        {
            public Task SendAsync(MimeMessage message, CancellationToken cancellationToken)
            {
                sender.MessageIds.Add(message.MessageId ?? throw new InvalidOperationException("Message-ID missing."));
                if (sender.MessageIds.Count == failOnSend) throw new IOException("simulated SMTP failure");
                return Task.CompletedTask;
            }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}

public sealed class OutboxFixture : IAsyncLifetime
{
    public StockIssueFixture Stock { get; } = new();
    public IContainer Mailpit { get; } = new ContainerBuilder("axllent/mailpit:v1.34.1")
        .WithPortBinding(1025, true).WithPortBinding(8025, true)
        .WithWaitStrategy(Wait.ForUnixContainer()
            .UntilExternalTcpPortIsAvailable(1025)
            // The tests also call Mailpit's HTTP API (port 8025), which can start after SMTP.
            .UntilHttpRequestIsSucceeded(request => request.ForPort(8025).ForPath("/api/v1/info")))
        .Build();
    public MutableClock Clock { get; } = new();

    public async Task InitializeAsync()
    {
        await Stock.InitializeAsync();
        await Mailpit.StartAsync();
    }

    public async Task ResetAsync()
    {
        Clock.Now = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).AddMinutes(1);
        await using var db = Stock.CreateDb();
        await db.NotificationOutbox.ExecuteDeleteAsync();
        using var http = new HttpClient { BaseAddress = new Uri($"http://{Mailpit.Hostname}:{Mailpit.GetMappedPublicPort(8025)}") };
        using var response = await http.DeleteAsync("/api/v1/messages");
        response.EnsureSuccessStatusCode();
    }

    public async Task DispatchAsync(IMailSender sender, CancellationToken cancellationToken = default)
    {
        await using var db = Stock.CreateDb();
        var renderer = new ReceiptRenderer(db, "labsoft-noreply@chitkara.edu.in", Encoding.UTF8.GetBytes("test-hmac-key"));
        await new OutboxDispatcher(db, sender, renderer, Clock, NullLogger<OutboxDispatcher>.Instance).RunAsync(cancellationToken);
    }

    public async Task DisposeAsync()
    {
        await Mailpit.DisposeAsync();
        await Stock.DisposeAsync();
    }

    public sealed class MutableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
