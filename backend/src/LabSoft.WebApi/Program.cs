using LabSoft.Application.Authorization;
using LabSoft.Infrastructure.Authorization;
using LabSoft.Infrastructure.Labels;
using LabSoft.Infrastructure.Persistence;
using LabSoft.Infrastructure.Registry;
using LabSoft.Infrastructure.Seeding;
using LabSoft.Infrastructure.Ledger;
using LabSoft.Infrastructure.Stock;
using LabSoft.Infrastructure.Notifications;
using LabSoft.Infrastructure.Reports;
using LabSoft.WebApi.Authorization;
using LabSoft.WebApi.Inventory;
using LabSoft.WebApi.Authentication;
using LabSoft.WebApi.Middleware;
using LabSoft.WebApi.Organization;
using LabSoft.WebApi.Students;
using LabSoft.WebApi.Reports;
using LabSoft.WebApi.Backups;
using LabSoft.WebApi.Registry;
using LabSoft.WebApi;
using LabSoft.WebApi.Hosting;
using LabSoft.WebApi.Cloudflare;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Hangfire;
using Hangfire.PostgreSql;
using Hangfire.PostgreSql.Factories;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOpenApi();

var migrate = args.Length > 0 && string.Equals(args[0], "migrate", StringComparison.OrdinalIgnoreCase);
var seed = args.Length > 0 && string.Equals(args[0], "seed", StringComparison.OrdinalIgnoreCase);
var integrityCheck = args.Length > 0 && string.Equals(args[0], "integrity-check", StringComparison.OrdinalIgnoreCase);
var importStudents = args.Length > 1 &&
    string.Equals(args[0], "students", StringComparison.OrdinalIgnoreCase) &&
    string.Equals(args[1], "import", StringComparison.OrdinalIgnoreCase);
SeedCommandOptions? seedOptions = null;
StudentRegistryImportOptions? studentImportOptions = null;
if (seed)
{
    try
    {
        seedOptions = SeedCommandOptions.Parse(args.Skip(1).ToArray());
    }
    catch (SeedException exception)
    {
        Console.Error.WriteLine(exception.Message);
        Environment.ExitCode = 1;
        return;
    }
}
if (importStudents)
{
    try
    {
        studentImportOptions = StudentRegistryImportOptions.Parse(args.Skip(2).ToArray());
    }
    catch (StudentRegistryImportException exception)
    {
        Console.Error.WriteLine(exception.Message);
        Environment.ExitCode = 1;
        return;
    }
}

// Read the connection string lazily from the built configuration. Reading it here, before
// Build(), misses configuration added later (WebApplicationFactory, key-per-file secrets).
// ConnectionStrings:DbFile names a Docker secret file holding the connection string (Guide 6.1).
static string RequireConnectionString(IServiceProvider services) =>
    HostingConfiguration.ResolveConnectionString(services.GetRequiredService<IConfiguration>())
    ?? throw new InvalidOperationException("ConnectionStrings:Db (or ConnectionStrings:DbFile) is required.");

{
    builder.Services.AddDbContext<AppDbContext>((services, options) =>
        options.UseNpgsql(RequireConnectionString(services)).UseSnakeCaseNamingConvention());

    if (!migrate && !seed && !importStudents && !integrityCheck)
    {
        builder.Services.AddScoped<TxRunner>();
        // The API container's root filesystem is read-only, so the key ring lives on a mounted volume
        // (DataProtection:KeysPath). Without it, sessions and antiforgery tokens break on every restart.
        var dataProtection = builder.Services.AddDataProtection().SetApplicationName("LabSoft");
        if (builder.Configuration["DataProtection:KeysPath"] is { Length: > 0 } keysPath)
        {
            dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keysPath));
        }
        builder.Services.AddNginxForwardedHeaders();
        builder.Services.AddCloudflareAccess();
        builder.Services.AddHealthChecks()
            .AddCheck<DatabaseReadinessCheck>("database", tags: ["ready"])
            .AddCheck<OutboxLagCheck>("outbox", tags: ["ready"]);
        builder.Services.AddScoped<LedgerWriter>();
        builder.Services.AddScoped<StockService>();
        builder.Services.AddScoped<PurchaseOrderService>();
        builder.Services.AddScoped<LabLifecycleService>();
        builder.Services.AddScoped<IStocktakeService, StocktakeService>();
        builder.Services.AddSingleton<LabelPdfRenderer>();
        builder.Services.AddScoped<OutboxDispatcher>();
        builder.Services.AddScoped<ReminderJobs>();
        builder.Services.AddScoped<LowStockDigestJob>();
        builder.Services.AddScoped<IntegrityJob>();
        builder.Services.AddScoped<ReportService>();
        builder.Services.AddScoped<IBackupStatusService, BackupStatusService>();
        builder.Services.AddScoped<ReportExportWorker>();
        builder.Services.AddSingleton<ReportRenderer>();
        builder.Services.AddScoped<IReportExportQueue, HangfireReportExportQueue>();
        builder.Services.AddScoped<IMailSender>(sp =>
        {
            var configuration = sp.GetRequiredService<IConfiguration>();
            return new MailSender(configuration["Smtp:Host"] ?? throw new InvalidOperationException("Smtp:Host is required."),
                configuration.GetValue("Smtp:Port", 587), configuration.GetValue("Smtp:UseStartTls", true));
        });
        builder.Services.AddScoped(sp =>
        {
            var configuration = sp.GetRequiredService<IConfiguration>();
            var key = configuration["Receipt:HmacKey"] ??
                File.ReadAllText(configuration["Receipt:HmacKeyFile"] ?? "/run/secrets/receipt_hmac_key").Trim();
            var hmacKey = Convert.FromBase64String(key);
            if (hmacKey.Length == 0) throw new InvalidOperationException("Receipt HMAC key is required.");
            return new ReceiptRenderer(sp.GetRequiredService<AppDbContext>(),
                configuration["Smtp:From"] ?? throw new InvalidOperationException("Smtp:From is required."), hmacKey);
        });
        builder.Services.AddHangfire((sp, configuration) =>
            configuration.UsePostgreSqlStorage(
                options => options.UseNpgsqlConnection(RequireConnectionString(sp)),
                new PostgreSqlStorageOptions { PrepareSchemaIfNecessary = false }));
        builder.Services.AddHostedService<OutboxScheduler>();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddScoped<IMeService, MeService>();
        builder.Services.AddScoped<IMobileAuthService, MobileAuthService>();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<ICurrentUser, CurrentUser>();
        builder.Services.AddSingleton<PermissionCache>();
        builder.Services.AddScoped<IPermissionService, PermissionService>();
        builder.Services.AddScoped<LabGuard>();
        builder.Services.AddScoped<IGoogleTokenValidator, GoogleTokenValidator>();
        builder.Services.AddGoogleOidcConfiguration();
        builder.Services.AddSingleton(sp => new PostgresTicketStore(
            sp.GetRequiredService<IConfiguration>(), sp.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>()));
        builder.Services.AddAuthentication(options =>
            {
                options.DefaultScheme = "session-or-mobile";
                options.DefaultChallengeScheme = "session-or-mobile";
            })
            .AddPolicyScheme("session-or-mobile", null, options =>
            {
                options.ForwardDefaultSelector = context =>
                    context.Request.Headers.Authorization.ToString().StartsWith(
                        "Bearer ", StringComparison.OrdinalIgnoreCase)
                        ? "mobile"
                        : "web";
            })
            .AddCookie("web", options =>
        {
            options.Cookie.Name = "__Host-labsoft";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.ExpireTimeSpan = TimeSpan.FromHours(8);
            options.SlidingExpiration = true;
            options.Events.OnRedirectToLogin = context =>
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            };
            options.Events.OnRedirectToAccessDenied = context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            };
            options.Events.OnValidatePrincipal = async context =>
            {
                var principal = context.Principal;
                var validExpiry = context.Properties.Items.TryGetValue(PostgresTicketStore.AbsoluteExpiryKey, out var value)
                    && DateTimeOffset.TryParse(value, out var expiry) && expiry > DateTimeOffset.UtcNow;
                var validId = Guid.TryParse(principal?.FindFirstValue("sub"), out var id);
                var kind = principal?.FindFirstValue("kind");
                var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
                var active = validId && kind switch
                {
                    "staff" => await db.StaffUsers.AsNoTracking().AnyAsync(u => u.Id == id && u.IsActive, context.HttpContext.RequestAborted),
                    "student" => await db.Students.AsNoTracking().AnyAsync(s => s.Id == id && s.IsActive, context.HttpContext.RequestAborted),
                    _ => false
                };
                if (!validExpiry || !active)
                {
                    context.RejectPrincipal();
                    await context.HttpContext.SignOutAsync("web");
                }
            };
        })
            .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, MobileJwtAuthenticationHandler>(
                "mobile", _ => { });
        builder.Services.AddOptions<CookieAuthenticationOptions>("web")
            .Configure<PostgresTicketStore>((options, store) => options.SessionStore = store);
        builder.Services.AddAuthorization();
        builder.Services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        });
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy("auth", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 10,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0
                }));
            options.AddPolicy("student-lookup", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 10,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0
                }));
        });
    }
}

var app = builder.Build();

if (app.Environment.IsDevelopment() && !migrate && !seed && !importStudents && !integrityCheck)
{
    app.MapOpenApi();
}

if (!migrate && !seed && !importStudents && !integrityCheck)
{
    app.ValidateDiscoveryUrl();

    if (!app.Services.GetRequiredService<CloudflareAccessOptions>().AccessCheckOn)
    {
        app.Logger.LogWarning(
            "CloudflareAccess:Enforce is false: tunnel requests are NOT checked for a Cloudflare Access token. " +
            "Staff pages are protected by LabSoft sign-in only. Set CF_ACCESS_ENFORCE=true once the Access " +
            "application is set up (docs/runbook.md).");
    }
}

if (migrate)
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.MigrateAsync();
    var storageOptions = new PostgreSqlStorageOptions { PrepareSchemaIfNecessary = true };
    _ = new PostgreSqlStorage(
        new NpgsqlConnectionFactory(RequireConnectionString(scope.ServiceProvider), storageOptions), storageOptions);
    await db.Database.ExecuteSqlRawAsync("""
        GRANT USAGE ON SCHEMA hangfire TO labsoft_app;
        GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA hangfire TO labsoft_app;
        GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA hangfire TO labsoft_app;
        """);
    if (builder.Configuration["Database:AppPasswordFile"] is { Length: > 0 } appPasswordFile)
    {
        await HostingConfiguration.SetAppRolePasswordAsync(RequireConnectionString(scope.ServiceProvider), appPasswordFile);
        Console.WriteLine("Set the labsoft_app role password from the secret file.");
    }
    return;
}

if (seed)
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var labsPath = seedOptions!.Environment == SeedEnvironment.Production
        ? seedOptions.LabsPath
        : Path.Combine(AppContext.BaseDirectory, "seed", "labs.sample.csv");
    var domain = builder.Configuration["Authentication:GoogleHostedDomain"] ?? "chitkara.edu.in";

    try
    {
        await new SeedRunner(db, domain).RunAsync(
            seedOptions,
            builder.Configuration["Seed:SuperAdminEmail"],
            labsPath);
        Console.WriteLine($"Seeded {seedOptions.Environment.ToString().ToLowerInvariant()} data.");
    }
    catch (SeedException exception)
    {
        Console.Error.WriteLine($"Seed failed: {exception.Message}");
        Environment.ExitCode = 1;
    }

    return;
}

if (importStudents)
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var importer = new StudentRegistryImporter(db);
    try
    {
        await using var csv = File.OpenRead(studentImportOptions!.CsvPath);
        var result = await importer.ImportAsync(
            csv,
            allowMassDeactivation: studentImportOptions!.AllowMassDeactivation);
        Console.WriteLine(
            $"Student registry imported: {result.Added} added, {result.Updated} updated, {result.Deactivated} deactivated.");
    }
    catch (StudentRegistryImportException exception)
    {
        Console.Error.WriteLine($"Student registry import failed: {exception.Message}");
        foreach (var error in exception.Errors.Skip(1))
        {
            Console.Error.WriteLine($"  {error}");
        }

        if (exception.TotalErrors > exception.Errors.Count)
        {
            Console.Error.WriteLine($"  ... and {exception.TotalErrors - exception.Errors.Count} more.");
        }

        Environment.ExitCode = 1;
    }

    return;
}

if (integrityCheck)
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var result = await new IntegrityJob(
        db,
        TimeProvider.System,
        scope.ServiceProvider.GetRequiredService<ILogger<IntegrityJob>>())
        .RunAsync();
    foreach (var finding in result.Findings)
    {
        Console.Error.WriteLine(finding);
    }

    Console.WriteLine(
        $"Integrity check {(result.IsValid ? "passed" : "failed")}: {result.LedgerRowsChecked} ledger rows checked.");
    if (!result.IsValid)
    {
        Environment.ExitCode = 1;
    }

    return;
}

app.MapGet("/health/live", () => Results.Ok(new { status = "ok" }));

if (!migrate && !seed)
{
    app.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("ready"),
            ResponseWriter = HostingConfiguration.WriteReadinessResponse
        })
        .WithMetadata(new HttpMethodMetadata(["GET"]));
    // First: client IP and scheme come from nginx (Proxy:NginxIp) only, never from the client (Guide 6.2).
    app.UseForwardedHeaders();
    app.UseMiddleware<LabAuthorizationExceptionMiddleware>();
    app.UseRouting();
    app.UseRateLimiter();
    app.UseAuthentication();
    // Tunnel requests need a valid Cloudflare Access token on non-bypassed paths (Spec 7.2).
    app.UseMiddleware<CloudflareAccessMiddleware>();
    app.UseAuthorization();
    app.UseMiddleware<CsrfMiddleware>();
    app.UseWhen(
        context => !context.Request.Path.StartsWithSegments("/health"),
        branch =>
        {
            branch.UseMiddleware<DbScopeMiddleware>();
            branch.UseMiddleware<IdempotencyMiddleware>();
        });
    app.MapAuthEndpoints();
    app.MapPermissionEndpoints();
    app.MapIssueApprovalEndpoints();
    app.MapOrganizationEndpoints();
    app.MapStudentEndpoints();
    app.MapInventoryEndpoints();
    app.MapLabelEndpoints();
    app.MapIssueEndpoints();
    app.MapIncidentEndpoints();
    app.MapPurchaseOrderEndpoints();
    app.MapLabLifecycleEndpoints();
    app.MapStocktakeEndpoints();
    app.MapReportEndpoints();
    app.MapBackupStatusEndpoints();
    app.MapRegistryImportEndpoints();
}

app.Run();

public partial class Program;
