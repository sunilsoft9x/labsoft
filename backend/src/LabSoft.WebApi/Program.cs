using LabSoft.Infrastructure.Persistence;
using LabSoft.Infrastructure.Seeding;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var migrate = args.Length > 0 && string.Equals(args[0], "migrate", StringComparison.OrdinalIgnoreCase);
var seed = args.Length > 0 && string.Equals(args[0], "seed", StringComparison.OrdinalIgnoreCase);
SeedCommandOptions? seedOptions = null;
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

if (migrate || seed)
{
    builder.Services.AddDbContext<AppDbContext>(options =>
    {
        var connectionString = builder.Configuration.GetConnectionString("Db")
            ?? throw new InvalidOperationException("ConnectionStrings:Db is required for database commands.");

        options.UseNpgsql(connectionString).UseSnakeCaseNamingConvention();
    });
}

var app = builder.Build();

if (migrate)
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.MigrateAsync();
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

app.MapGet("/health/live", () => Results.Ok(new { status = "ok" }));

app.Run();

public partial class Program;
