using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Ledger;
using LabSoft.Infrastructure.Notifications;
using LabSoft.Infrastructure.Persistence;
using LabSoft.Infrastructure.Reports;
using LabSoft.Infrastructure.Seeding;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Testcontainers.PostgreSql;

namespace LabSoft.Integration.Tests;

public sealed class SeedCommandTests
{
    [Fact]
    public async Task SeededStockRegister_MatchesLatestLedgerBalances()
    {
        await using var postgres = await StartPostgresAsync();
        await using var db = CreateDbContext(postgres.GetConnectionString());
        await db.Database.MigrateAsync();
        var seed = await RunDevelopmentCommandAsync(postgres.GetConnectionString());
        Assert.True(seed.ExitCode == 0, seed.Output);
        var labs = await db.Labs.Select(lab => lab.Id).ToArrayAsync();
        var report = await new ReportService(db, TimeProvider.System).CreateAsync(
            "stock-register", new ReportFilters(To: DateTimeOffset.UtcNow.AddMinutes(1)), labs, labs,
            CancellationToken.None);
        var entries = await db.StockLedger.AsNoTracking().OrderByDescending(entry => entry.Sequence).ToListAsync();
        var latest = entries.GroupBy(entry => entry.ItemId).ToDictionary(group => group.Key, group => group.First());
        Assert.Equal(latest.Count, report.Rows.Count);
        foreach (var row in report.Rows)
        {
            var entry = latest[Assert.IsType<Guid>(row["itemId"])];
            Assert.Equal(entry.TotalAfter, Assert.IsType<decimal>(row["total"]));
            Assert.Equal(entry.AvailableAfter, Assert.IsType<decimal>(row["available"]));
        }
    }

    [Fact]
    public async Task DevelopmentSeed_IsIdempotent_WritesOpeningBalancesAndPreservesConservation()
    {
        await using var postgres = await StartPostgresAsync();
        await using var db = CreateDbContext(postgres.GetConnectionString());
        await db.Database.MigrateAsync();

        var firstRun = await RunDevelopmentCommandAsync(postgres.GetConnectionString());
        Assert.True(firstRun.ExitCode == 0, firstRun.Output);

        var firstCounts = await GetSeedCountsAsync(db);
        Assert.Equal(4, firstCounts.Departments);
        Assert.Equal(10, firstCounts.Labs);
        Assert.Equal(20, firstCounts.Courses);
        Assert.Equal(3, firstCounts.Students);
        Assert.Equal(4, firstCounts.Items);
        Assert.Equal(20, firstCounts.Assets);
        Assert.Equal(4, firstCounts.Ledger);
        var firstItems = await db.Items
            .OrderBy(item => item.Sku)
            .Select(item => new { item.Sku, item.TotalQty, item.AvailableQty })
            .ToListAsync();
        var openingBalances = await db.StockLedger
            .Where(entry => entry.Action == StockAction.OpeningBalance)
            .OrderBy(entry => entry.ItemId)
            .Select(entry => new
            {
                entry.DeltaTotal,
                entry.DeltaAvailable,
                entry.TotalAfter,
                entry.AvailableAfter,
                entry.PreviousHash,
                entry.RowHash
            })
            .ToListAsync();

        var secondRun = await RunDevelopmentCommandAsync(postgres.GetConnectionString());
        Assert.True(secondRun.ExitCode == 0, secondRun.Output);

        Assert.Equal(firstCounts, await GetSeedCountsAsync(db));
        Assert.Equal(firstItems, await db.Items
            .OrderBy(item => item.Sku)
            .Select(item => new { item.Sku, item.TotalQty, item.AvailableQty })
            .ToListAsync());
        Assert.Equal(4, openingBalances.Count);
        Assert.All(openingBalances, entry =>
        {
            Assert.Equal(entry.DeltaTotal, entry.DeltaAvailable);
            Assert.Equal(entry.DeltaTotal, entry.TotalAfter);
            Assert.Equal(entry.DeltaAvailable, entry.AvailableAfter);
            Assert.Equal(32, entry.PreviousHash.Length);
            Assert.Equal(32, entry.RowHash.Length);
            Assert.NotEqual(new byte[32], entry.RowHash);
        });

        var openingTotals = await db.Items
            .Join(db.StockLedger.Where(entry => entry.Action == StockAction.OpeningBalance),
                item => item.Id,
                entry => entry.ItemId,
                (item, entry) => new { item.Sku, entry.DeltaTotal })
            .ToDictionaryAsync(entry => entry.Sku, entry => entry.DeltaTotal);
        Assert.Equal(20m, openingTotals["IOT01-DSO-TBS1102"]);
        Assert.Equal(50m, openingTotals["IOT01-ESP32-WROOM"]);
        Assert.Equal(500m, openingTotals["IOT01-SOLDER-6040"]);
        Assert.Equal(1000m, openingTotals["IOT01-RES-10K"]);
        var itemTotals = firstItems.ToDictionary(item => item.Sku, item => item.TotalQty);
        foreach (var openingBalance in openingTotals)
        {
            Assert.Equal(itemTotals[openingBalance.Key], openingBalance.Value);
        }

        foreach (var item in await db.Items.ToListAsync())
        {
            var openIssueQuantity = await db.IssueLines
                .Where(line => line.ItemId == item.Id && line.LineStatus == IssueLineStatus.Open)
                .SumAsync(line =>
                    line.QuantityIssued -
                    line.QuantityReturned -
                    line.QuantityConsumed -
                    line.QuantityIncident);
            var reportedIncidentQuantity = await (
                    from incident in db.Incidents
                    join line in db.IssueLines on incident.IssueLineId equals line.Id
                    where line.ItemId == item.Id && incident.Status == IncidentStatus.Reported
                    select incident.Quantity)
                .SumAsync();

            Assert.Equal(item.TotalQty - item.AvailableQty, openIssueQuantity + reportedIncidentQuantity);
        }

        var sampleItem = await db.Items.SingleAsync(item => item.Sku == "IOT01-DSO-TBS1102");
        var sampleDepartmentId = await db.Labs
            .Where(lab => lab.Id == sampleItem.LabId)
            .Select(lab => lab.DepartmentId)
            .SingleAsync();
        var chainDelta = StockMath.GoodsReceipt(0.125m);
        await new LedgerWriter(db).ApplyAsync(
            sampleItem,
            unit: null,
            StockAction.OpeningBalance,
            chainDelta.Total,
            chainDelta.Available,
            "Seed",
            Guid.CreateVersion7(),
            sampleDepartmentId,
            notes: "Chain verification");
        await db.SaveChangesAsync();

        await using var freshLedgerDb = CreateDbContext(postgres.GetConnectionString());
        var persistedLedger = await freshLedgerDb.StockLedger
            .AsNoTracking()
            .OrderBy(entry => entry.ItemId)
            .ThenBy(entry => entry.Sequence)
            .ToListAsync();
        var itemLedgerGroups = persistedLedger.GroupBy(entry => entry.ItemId).ToList();
        Assert.Equal(5, persistedLedger.Count);
        Assert.Contains(itemLedgerGroups, itemLedger => itemLedger.Count() == 2);
        foreach (var itemLedger in itemLedgerGroups)
        {
            var previousHash = new byte[32];
            foreach (var entry in itemLedger)
            {
                Assert.Equal(previousHash, entry.PreviousHash);
                Assert.Equal(LedgerHash.Compute(entry.PreviousHash, entry), entry.RowHash);
                Assert.Equal(0, entry.CreatedAt.Ticks % 10);
                previousHash = entry.RowHash;
            }
        }
    }

    [Fact]
    public void LedgerHash_UsesStableCanonicalJson()
    {
        var previousHash = Enumerable.Range(0, 32).Select(value => (byte)value).ToArray();
        var row = new StockLedgerEntry
        {
            LabId = Guid.Parse("00112233-4455-6677-8899-AABBCCDDEEFF"),
            DepartmentId = Guid.Parse("10112233-4455-6677-8899-AABBCCDDEEFF"),
            ItemId = Guid.Parse("20112233-4455-6677-8899-AABBCCDDEEFF"),
            Action = StockAction.OpeningBalance,
            DeltaTotal = 1.2m,
            DeltaAvailable = 0.015m,
            TotalAfter = 1.2m,
            AvailableAfter = 0.015m,
            ReferenceType = "Seed",
            ReferenceId = Guid.Parse("30112233-4455-6677-8899-AABBCCDDEEFF"),
            CreatedAt = new DateTime(2026, 12, 9, 16, 19, 49, DateTimeKind.Utc).AddTicks(1_234_560)
        };
        const string canonicalJson =
            "{\"lab_id\":\"00112233-4455-6677-8899-aabbccddeeff\",\"department_id\":\"10112233-4455-6677-8899-aabbccddeeff\",\"item_id\":\"20112233-4455-6677-8899-aabbccddeeff\",\"asset_unit_id\":null,\"action\":\"OpeningBalance\",\"delta_total\":\"1.200\",\"delta_available\":\"0.015\",\"total_after\":\"1.200\",\"available_after\":\"0.015\",\"ref_type\":\"Seed\",\"ref_id\":\"30112233-4455-6677-8899-aabbccddeeff\",\"actor_id\":null,\"client_ip\":null,\"notes\":null,\"created_at\":\"2026-12-09T16:19:49.123456Z\"}";
        var canonicalBytes = Encoding.UTF8.GetBytes(canonicalJson);
        var expectedHashInput = previousHash.Concat(canonicalBytes).ToArray();

        Assert.Equal(SHA256.HashData(expectedHashInput), LedgerHash.Compute(previousHash, row));

        row.AvgCostAfter = 12.3456m;
        var withCost = canonicalJson[..^1] + ",\"avg_cost_after\":\"12.3456\"}";
        Assert.Equal(SHA256.HashData(previousHash.Concat(Encoding.UTF8.GetBytes(withCost)).ToArray()),
            LedgerHash.Compute(previousHash, row));
    }

    [Fact]
    public async Task IntegrityJob_VerifiesPreMigrationAndNewLedgerRows()
    {
        await using var postgres = await StartPostgresAsync();
        await using var db = CreateDbContext(postgres.GetConnectionString());
        await db.GetService<IMigrator>().MigrateAsync("20261210080140_T28Stocktakes");
        var department = new Department { Code = "LEGACY", Name = "Legacy" };
        var lab = new Lab
        {
            DepartmentId = department.Id, Code = "LEGACY", ShortCode = "LEGACY",
            Name = "Legacy lab", Location = "Test"
        };
        var item = new Item
        {
            LabId = lab.Id, Sku = "LEGACY", Name = "Legacy item", Category = "Test",
            Kind = ItemKind.Consumable, Tracking = ItemTracking.Bulk, UnitCode = "pcs"
        };
        db.Departments.Add(department);
        db.Labs.Add(lab);
        db.Units.Add(new Unit { Code = "pcs", Label = "pieces", AllowsFraction = false });
        db.Items.Add(item);
        await db.SaveChangesAsync();

        var row = new StockLedgerEntry
        {
            LabId = lab.Id, DepartmentId = department.Id, ItemId = item.Id,
            Action = StockAction.OpeningBalance, ReferenceType = "test", ReferenceId = item.Id,
            CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            PreviousHash = new byte[32]
        };
        row.RowHash = LedgerHash.Compute(row.PreviousHash, row);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_ledger (lab_id, department_id, item_id, action, delta_total,
                delta_available, total_after, available_after, ref_type, ref_id, created_at, prev_hash, row_hash)
            VALUES ({row.LabId}, {row.DepartmentId}, {row.ItemId}, {"OpeningBalance"}, {0m},
                {0m}, {0m}, {0m}, {row.ReferenceType}, {row.ReferenceId}, {row.CreatedAt}, {row.PreviousHash}, {row.RowHash})
            """);

        await db.Database.MigrateAsync();
        await new LedgerWriter(db).ApplyAsync(item, null, StockAction.GoodsReceipt, 1, 1,
            "test", item.Id, department.Id);
        await db.SaveChangesAsync();
        var result = await new IntegrityJob(db, TimeProvider.System, NullLogger<IntegrityJob>.Instance).RunAsync();
        Assert.True(result.IsValid, string.Join("; ", result.Findings));
        Assert.Equal(2, result.LedgerRowsChecked);
        var rows = await db.StockLedger.AsNoTracking().OrderBy(entry => entry.Sequence).ToArrayAsync();
        Assert.Null(rows[0].AvgCostAfter);
        Assert.Equal(0m, rows[1].AvgCostAfter);
        var historical = await new ReportService(db, TimeProvider.System).CreateAsync(
            "stock-register", new ReportFilters(To: DateTimeOffset.UtcNow.AddDays(-1)),
            [lab.Id], [lab.Id], CancellationToken.None);
        var legacy = Assert.Single(historical.Rows);
        Assert.True(Assert.IsType<bool>(legacy["costEstimated"]));
        Assert.Equal(0m, Assert.IsType<decimal>(legacy["avgCost"]));
    }

    [Fact]
    public async Task LedgerWriter_UpdatesStockOnceAndAppendsValidItemHashChain()
    {
        await using var postgres = await StartPostgresAsync();
        await using var db = CreateDbContext(postgres.GetConnectionString());
        await db.Database.MigrateAsync();
        var seed = await RunDevelopmentCommandAsync(postgres.GetConnectionString());
        Assert.True(seed.ExitCode == 0, seed.Output);

        var item = await db.Items.SingleAsync(value => value.Sku == "IOT01-SOLDER-6040");
        var departmentId = await db.Labs
            .Where(lab => lab.Id == item.LabId)
            .Select(lab => lab.DepartmentId)
            .SingleAsync();
        var originalTotal = item.TotalQty;
        var originalAvailable = item.AvailableQty;
        var originalLedgerCount = await db.StockLedger.CountAsync(entry => entry.ItemId == item.Id);
        var previousHash = await db.StockLedger
            .Where(entry => entry.ItemId == item.Id)
            .OrderByDescending(entry => entry.Sequence)
            .Select(entry => entry.RowHash)
            .SingleAsync();
        var delta = StockMath.Issue(1.25m);

        var entry = await new LedgerWriter(db).ApplyAsync(
            item,
            unit: null,
            StockAction.Issue,
            delta.Total,
            delta.Available,
            "test",
            Guid.CreateVersion7(),
            departmentId);
        await db.SaveChangesAsync();

        Assert.Equal(originalTotal + delta.Total, item.TotalQty);
        Assert.Equal(originalAvailable + delta.Available, item.AvailableQty);
        Assert.Equal(originalLedgerCount + 1, await db.StockLedger.CountAsync(value => value.ItemId == item.Id));
        Assert.Equal(originalTotal + delta.Total, entry.TotalAfter);
        Assert.Equal(originalAvailable + delta.Available, entry.AvailableAfter);
        Assert.Equal(previousHash, entry.PreviousHash);
        Assert.Equal(LedgerHash.Compute(previousHash, entry), entry.RowHash);
        Assert.Equal(0, entry.CreatedAt.Ticks % 10);
    }

    [Fact]
    public async Task LedgerWriter_ChainsMultipleUncommittedRowsInOneTransaction()
    {
        await using var postgres = await StartPostgresAsync();
        await using var db = CreateDbContext(postgres.GetConnectionString());
        await db.Database.MigrateAsync();
        var seed = await RunDevelopmentCommandAsync(postgres.GetConnectionString());
        Assert.True(seed.ExitCode == 0, seed.Output);

        var item = await db.Items.SingleAsync(value => value.Sku == "IOT01-SOLDER-6040");
        var departmentId = await db.Labs
            .Where(lab => lab.Id == item.LabId)
            .Select(lab => lab.DepartmentId)
            .SingleAsync();

        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            _ = await db.Items
                .FromSqlInterpolated($"SELECT * FROM items WHERE id = {item.Id} FOR UPDATE")
                .SingleAsync();

            var ledger = new LedgerWriter(db);
            var firstDelta = StockMath.Issue(3m);
            await ledger.ApplyAsync(
                item, null, StockAction.Issue, firstDelta.Total, firstDelta.Available,
                "test", Guid.CreateVersion7(), departmentId);

            var secondDelta = StockMath.Return(1m);
            await ledger.ApplyAsync(
                item, null, StockAction.Return, secondDelta.Total, secondDelta.Available,
                "test", Guid.CreateVersion7(), departmentId);

            var thirdDelta = StockMath.Issue(2m);
            await ledger.ApplyAsync(
                item, null, StockAction.Issue, thirdDelta.Total, thirdDelta.Available,
                "test", Guid.CreateVersion7(), departmentId);

            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        await using var verificationDb = CreateDbContext(postgres.GetConnectionString());
        var entries = await verificationDb.StockLedger
            .AsNoTracking()
            .Where(entry => entry.ItemId == item.Id)
            .OrderBy(entry => entry.Sequence)
            .ToListAsync();
        Assert.Equal(4, entries.Count);

        var previousHash = new byte[32];
        foreach (var entry in entries)
        {
            Assert.Equal(previousHash, entry.PreviousHash);
            Assert.Equal(LedgerHash.Compute(previousHash, entry), entry.RowHash);
            previousHash = entry.RowHash;
        }

        var lastEntry = entries[^1];
        var persistedItem = await verificationDb.Items.SingleAsync(value => value.Id == item.Id);
        Assert.Equal(lastEntry.TotalAfter, persistedItem.TotalQty);
        Assert.Equal(lastEntry.AvailableAfter, persistedItem.AvailableQty);
    }

    [Fact]
    public async Task LedgerWriter_NegativeAvailableAttemptThrowsAndLeavesStockAndLedgerUnchanged()
    {
        await using var postgres = await StartPostgresAsync();
        await using var db = CreateDbContext(postgres.GetConnectionString());
        await db.Database.MigrateAsync();
        var seed = await RunDevelopmentCommandAsync(postgres.GetConnectionString());
        Assert.True(seed.ExitCode == 0, seed.Output);

        var item = await db.Items.SingleAsync(value => value.Sku == "IOT01-SOLDER-6040");
        var departmentId = await db.Labs
            .Where(lab => lab.Id == item.LabId)
            .Select(lab => lab.DepartmentId)
            .SingleAsync();
        var originalTotal = item.TotalQty;
        var originalAvailable = item.AvailableQty;
        var originalLedgerCount = await db.StockLedger.CountAsync(entry => entry.ItemId == item.Id);
        var delta = StockMath.Issue(item.AvailableQty + 1m);

        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await Assert.ThrowsAsync<DomainException>(() => new LedgerWriter(db).ApplyAsync(
                item,
                unit: null,
                StockAction.Issue,
                delta.Total,
                delta.Available,
                "test",
                Guid.CreateVersion7(),
                departmentId));
            await transaction.RollbackAsync();
        }

        await using var verificationDb = CreateDbContext(postgres.GetConnectionString());
        var persistedItem = await verificationDb.Items.SingleAsync(value => value.Id == item.Id);
        Assert.Equal(originalTotal, persistedItem.TotalQty);
        Assert.Equal(originalAvailable, persistedItem.AvailableQty);
        Assert.Equal(originalLedgerCount, await verificationDb.StockLedger.CountAsync(entry => entry.ItemId == item.Id));
    }

    [Fact]
    public async Task ProductionSeed_ValidatesCsvAtomically_AndRefusesNonEmptyDatabase()
    {
        await using var postgres = await StartPostgresAsync();
        await using var db = CreateDbContext(postgres.GetConnectionString());
        await db.Database.MigrateAsync();

        var runner = new SeedRunner(db, "chitkara.edu.in");
        var invalidCsvPath = await WriteCsvAsync(
            """
            department_code,department_name,lab_code,lab_short_code,lab_name,location
            ECE,Electronics & Communication,LAB-A,A,Lab A,TBD
            ECE,Engineering,LAB-B,B,Lab B,TBD
            """);

        try
        {
            var missingEmailOptions = SeedCommandOptions.Parse(["--env", "prod", "--labs", invalidCsvPath]);
            await Assert.ThrowsAsync<SeedException>(
                () => runner.RunAsync(missingEmailOptions, configuredSuperAdminEmail: null, invalidCsvPath));
            var invalidEmailOptions = SeedCommandOptions.Parse(
                ["--env", "prod", "--labs", invalidCsvPath, "--superadmin-email", "admin@example.com"]);
            await Assert.ThrowsAsync<SeedException>(
                () => runner.RunAsync(invalidEmailOptions, configuredSuperAdminEmail: null, invalidCsvPath));

            var invalidOptions = SeedCommandOptions.Parse(
                ["--env", "prod", "--labs", invalidCsvPath, "--superadmin-email", "admin@chitkara.edu.in"]);
            await Assert.ThrowsAsync<SeedException>(
                () => runner.RunAsync(invalidOptions, configuredSuperAdminEmail: null, invalidCsvPath));
            Assert.Equal(0, await db.Departments.CountAsync());
            Assert.Equal(0, await db.Labs.CountAsync());
            Assert.Equal(0, await db.LabSettings.CountAsync());
            Assert.Equal(0, await db.Units.CountAsync());
            Assert.Equal(0, await db.StaffUsers.CountAsync());
        }
        finally
        {
            File.Delete(invalidCsvPath);
        }

        var validCsvPath = await WriteCsvAsync(
            """
            department_code,department_name,lab_code,lab_short_code,lab_name,location
             ECE , Electronics & Communication ,LAB-A,A,"Lab, A", TBD
            """);

        try
        {
            var options = SeedCommandOptions.Parse(["--env", "prod", "--labs", validCsvPath]);
            await runner.RunAsync(options, "admin@chitkara.edu.in", validCsvPath);

            Assert.Equal(1, await db.Departments.CountAsync());
            Assert.Equal(1, await db.Labs.CountAsync());
            Assert.Equal(1, await db.LabSettings.CountAsync());
            Assert.Equal(5, await db.Units.CountAsync());
            var admin = await db.StaffUsers.SingleAsync();
            Assert.Equal("admin@chitkara.edu.in", admin.Email);
            Assert.True(admin.IsSuperAdmin);
            Assert.Null(admin.GoogleSub);
            var lab = await db.Labs.SingleAsync();
            Assert.Equal("Lab, A", lab.Name);
            Assert.Equal("TBD", lab.Location);

            await Assert.ThrowsAsync<SeedException>(
                () => runner.RunAsync(options, "admin@chitkara.edu.in", validCsvPath));
            Assert.Equal(1, await db.Departments.CountAsync());
            Assert.Equal(1, await db.Labs.CountAsync());
            Assert.Equal(1, await db.LabSettings.CountAsync());
            Assert.Equal(5, await db.Units.CountAsync());
            Assert.Equal(1, await db.StaffUsers.CountAsync());
        }
        finally
        {
            File.Delete(validCsvPath);
        }
    }

    [Fact]
    public void SeedOptions_RequireProductionLabsAndRejectUnknownEnvironments()
    {
        Assert.Throws<SeedException>(() => SeedCommandOptions.Parse(["--env", "prod"]));
        Assert.Throws<SeedException>(() => SeedCommandOptions.Parse(["--env", "test"]));
        Assert.Throws<SeedException>(() => SeedCommandOptions.Parse(["--env", "dev", "--unknown"]));
    }

    private static async Task<PostgreSqlContainer> StartPostgresAsync()
    {
        var postgres = new PostgreSqlBuilder("postgres:18.7-bookworm")
            .WithDatabase("labsoft")
            .WithUsername("labsoft_owner")
            .WithPassword("labsoft_test_password")
            .Build();
        await postgres.StartAsync();
        return postgres;
    }

    private static AppDbContext CreateDbContext(string connectionString)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention()
            .Options;
        return new AppDbContext(options);
    }

    private static async Task<(int ExitCode, string Output)> RunDevelopmentCommandAsync(string connectionString)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Path.GetTempPath(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add(typeof(global::Program).Assembly.Location);
        startInfo.ArgumentList.Add("seed");
        startInfo.ArgumentList.Add("--env");
        startInfo.ArgumentList.Add("dev");
        startInfo.Environment["ConnectionStrings__Db"] = connectionString;

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start the LabSoft seed command.");
        var standardOutput = process.StandardOutput.ReadToEndAsync();
        var standardError = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        await process.WaitForExitAsync(timeout.Token);
        var output = $"{await standardOutput}{await standardError}";
        return (process.ExitCode, output);
    }

    private static async Task<string> WriteCsvAsync(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"labsoft-seed-{Guid.CreateVersion7():N}.csv");
        await File.WriteAllTextAsync(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    private static async Task<(int Departments, int Labs, int Settings, int Units, int Courses,
        int Mappings, int Staff, int DepartmentRoles, int LabRoles, int Students, int Locations,
        int Items, int Assets, int Ledger)> GetSeedCountsAsync(AppDbContext db) =>
        (await db.Departments.CountAsync(),
            await db.Labs.CountAsync(),
            await db.LabSettings.CountAsync(),
            await db.Units.CountAsync(),
            await db.Courses.CountAsync(),
            await db.LabCourseMappings.CountAsync(),
            await db.StaffUsers.CountAsync(),
            await db.StaffDepartmentRoles.CountAsync(),
            await db.StaffLabRoles.CountAsync(),
            await db.Students.CountAsync(),
            await db.StorageLocations.CountAsync(),
            await db.Items.CountAsync(),
            await db.AssetUnits.CountAsync(),
            await db.StockLedger.CountAsync());
}
