using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Testcontainers.PostgreSql;

namespace LabSoft.Integration.Tests;

public sealed class MigrationSecurityTests
{
    [Fact]
    public async Task MigrationExtras_ProtectLedgerAndScopeItemsToAssignedLabs()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:18.7-bookworm")
            .WithDatabase("labsoft")
            .WithUsername("labsoft_owner")
            .WithPassword("labsoft_test_password")
            .Build();
        await postgres.StartAsync();

        var connectionString = postgres.GetConnectionString();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention()
            .Options;

        await using (var db = new AppDbContext(options))
        {
            await db.Database.MigrateAsync();
        }

        var departmentId = Guid.CreateVersion7();
        var labAId = Guid.CreateVersion7();
        var labBId = Guid.CreateVersion7();
        var itemAId = Guid.CreateVersion7();
        var itemBId = Guid.CreateVersion7();
        var studentId = Guid.CreateVersion7();
        var issueAId = Guid.CreateVersion7();
        var issueBId = Guid.CreateVersion7();
        var stocktakeAId = Guid.CreateVersion7();
        var stocktakeBId = Guid.CreateVersion7();
        var staffId = Guid.CreateVersion7();

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await ExecuteAsync(
            connection,
            "INSERT INTO departments (id, code, name) VALUES (@id, 'TEST', 'Test Department')",
            ("id", departmentId));
        await ExecuteAsync(
            connection,
            """
            INSERT INTO labs (id, department_id, code, short_code, name, location)
            VALUES (@lab_a, @department_id, 'LAB-A', 'A', 'Lab A', 'A'),
                   (@lab_b, @department_id, 'LAB-B', 'B', 'Lab B', 'B')
            """,
            ("lab_a", labAId),
            ("lab_b", labBId),
            ("department_id", departmentId));
        await ExecuteAsync(connection,
            "INSERT INTO staff_users (id, email, full_name) VALUES (@id, 'stocktake@chitkara.edu.in', 'Stocktake staff')",
            ("id", staffId));
        await ExecuteAsync(connection, "INSERT INTO units (code, label, allows_fraction) VALUES ('pcs', 'pieces', false)");
        await ExecuteAsync(
            connection,
            """
            INSERT INTO items (id, lab_id, sku, name, category, kind, tracking, unit_code)
            VALUES (@item_a, @lab_a, 'SKU-A', 'Item A', 'Test', 'Consumable', 'Bulk', 'pcs'),
                   (@item_b, @lab_b, 'SKU-B', 'Item B', 'Test', 'Consumable', 'Bulk', 'pcs')
            """,
            ("item_a", itemAId),
            ("lab_a", labAId),
            ("item_b", itemBId),
            ("lab_b", labBId));
        await ExecuteAsync(connection,
            """
            INSERT INTO stocktakes (id, lab_id, counted_by) VALUES
                (@stocktake_a, @lab_a, @staff_id), (@stocktake_b, @lab_b, @staff_id);
            INSERT INTO stocktake_lines (stocktake_id, item_id, counted_qty, expected_available, snapshot_sequence)
            VALUES (@stocktake_a, @item_a, 1, 0, 0), (@stocktake_b, @item_b, 1, 0, 0);
            """,
            ("stocktake_a", stocktakeAId), ("stocktake_b", stocktakeBId),
            ("lab_a", labAId), ("lab_b", labBId), ("staff_id", staffId),
            ("item_a", itemAId), ("item_b", itemBId));

        await ExecuteAsync(connection, "SELECT set_config('app.bypass_rls', 'on', false)");
        await ExecuteAsync(connection,
            """
            INSERT INTO students (id, roll_no, email, full_name, program, batch)
            VALUES (@student_id, '2110999999', 'student@chitkara.edu.in', 'Student', 'Test', '2026');
            INSERT INTO issues (id, lab_id, department_id, student_id, issue_type, status)
            VALUES (@issue_a, @lab_a, @department_id, @student_id, 'Days', 'Requested'),
                   (@issue_b, @lab_b, @department_id, @student_id, 'Days', 'Requested');
            INSERT INTO issue_request_lines (issue_id, lab_id, item_id, qty_requested)
            VALUES (@issue_a, @lab_a, @item_a, 1), (@issue_b, @lab_b, @item_b, 1);
            """,
            ("student_id", studentId), ("issue_a", issueAId), ("issue_b", issueBId),
            ("lab_a", labAId), ("lab_b", labBId), ("department_id", departmentId),
            ("item_a", itemAId), ("item_b", itemBId));
        var ledgerSequence = await ExecuteScalarAsync<long>(
            connection,
            """
            INSERT INTO stock_ledger (
                lab_id, department_id, item_id, action, delta_total, delta_available,
                total_after, available_after, ref_type, ref_id, prev_hash, row_hash)
            VALUES (
                @lab_id, @department_id, @item_id, 'OpeningBalance', 0, 0,
                0, 0, 'test', @ref_id, decode('00', 'hex'), decode('00', 'hex'))
            RETURNING seq
            """,
            ("lab_id", labAId),
            ("department_id", departmentId),
            ("item_id", itemAId),
            ("ref_id", Guid.CreateVersion7()));
        var auditSequence = await ExecuteScalarAsync<long>(
            connection,
            """
            INSERT INTO admin_audit_log (action, entity)
            VALUES ('Test', 'items')
            RETURNING seq
            """);

        await AssertPostgresFailureAsync(
            connection,
            "UPDATE stock_ledger SET notes = 'changed' WHERE seq = @seq",
            "P0001",
            ("seq", ledgerSequence));
        await AssertPostgresFailureAsync(
            connection,
            "DELETE FROM stock_ledger WHERE seq = @seq",
            "P0001",
            ("seq", ledgerSequence));
        await AssertPostgresFailureAsync(
            connection,
            "UPDATE admin_audit_log SET action = 'changed' WHERE seq = @seq",
            "P0001",
            ("seq", auditSequence));
        await AssertPostgresFailureAsync(
            connection,
            "DELETE FROM admin_audit_log WHERE seq = @seq",
            "P0001",
            ("seq", auditSequence));

        await ExecuteAsync(connection, "SET ROLE labsoft_app");
        Assert.Equal("labsoft_app", await ExecuteScalarAsync<string>(connection, "SELECT current_user"));
        await AssertPostgresFailureAsync(
            connection,
            "UPDATE stock_ledger SET notes = 'changed' WHERE seq = @seq",
            "42501",
            ("seq", ledgerSequence));
        await AssertPostgresFailureAsync(
            connection,
            "DELETE FROM stock_ledger WHERE seq = @seq",
            "42501",
            ("seq", ledgerSequence));
        await AssertPostgresFailureAsync(
            connection,
            "UPDATE admin_audit_log SET action = 'changed' WHERE seq = @seq",
            "42501",
            ("seq", auditSequence));
        await AssertPostgresFailureAsync(
            connection,
            "DELETE FROM admin_audit_log WHERE seq = @seq",
            "42501",
            ("seq", auditSequence));

        await ExecuteAsync(connection, "SELECT set_config('app.bypass_rls', 'off', false)");
        await ExecuteAsync(
            connection,
            "SELECT set_config('app.lab_ids', @lab_id, false)",
            ("lab_id", labAId.ToString()));

        var visibleAssignedItems = await ExecuteScalarAsync<long>(
            connection,
            "SELECT count(*) FROM items WHERE lab_id = @lab_id",
            ("lab_id", labAId));
        Assert.Equal(1, visibleAssignedItems);

        var visibleForeignItems = await ExecuteScalarAsync<long>(
            connection,
            "SELECT count(*) FROM items WHERE lab_id = @lab_id",
            ("lab_id", labBId));
        Assert.Equal(0, visibleForeignItems);
        Assert.Equal(1, await ExecuteScalarAsync<long>(connection, "SELECT count(*) FROM issue_request_lines WHERE lab_id = @lab_id", ("lab_id", labAId)));
        Assert.Equal(0, await ExecuteScalarAsync<long>(connection, "SELECT count(*) FROM issue_request_lines WHERE lab_id = @lab_id", ("lab_id", labBId)));
        await AssertPostgresFailureAsync(connection,
            "INSERT INTO issue_request_lines (issue_id, lab_id, item_id, qty_requested) VALUES (@issue_id, @lab_id, @item_id, 1)",
            "42501", ("issue_id", issueBId), ("lab_id", labBId), ("item_id", itemBId));
        Assert.Equal(1, await ExecuteScalarAsync<long>(connection,
            "SELECT count(*) FROM stocktakes WHERE lab_id = @lab_id", ("lab_id", labAId)));
        Assert.Equal(0, await ExecuteScalarAsync<long>(connection,
            "SELECT count(*) FROM stocktakes WHERE lab_id = @lab_id", ("lab_id", labBId)));
        Assert.Equal(1, await ExecuteScalarAsync<long>(connection,
            "SELECT count(*) FROM stocktake_lines WHERE item_id = @item_id", ("item_id", itemAId)));
        Assert.Equal(0, await ExecuteScalarAsync<long>(connection,
            "SELECT count(*) FROM stocktake_lines WHERE item_id = @item_id", ("item_id", itemBId)));
        await AssertPostgresFailureAsync(connection,
            """
            INSERT INTO stocktakes (id, lab_id, counted_by)
            VALUES (@id, @lab_id, @staff_id)
            """,
            "42501", ("id", Guid.CreateVersion7()), ("lab_id", labBId), ("staff_id", staffId));
        await AssertPostgresFailureAsync(connection,
            """
            INSERT INTO stocktake_lines (stocktake_id, item_id, counted_qty, expected_available, snapshot_sequence)
            VALUES (@stocktake_id, @item_id, 1, 0, 0)
            """,
            "42501", ("stocktake_id", stocktakeBId), ("item_id", itemBId));

        await ExecuteAsync(
            connection,
            """
            INSERT INTO items (id, lab_id, sku, name, category, kind, tracking, unit_code)
            VALUES (@item_id, @lab_id, 'SKU-A-INSERT', 'Inserted Item A', 'Test', 'Consumable', 'Bulk', 'pcs')
            """,
            ("item_id", Guid.CreateVersion7()),
            ("lab_id", labAId));

        await AssertPostgresFailureAsync(
            connection,
            """
            INSERT INTO items (id, lab_id, sku, name, category, kind, tracking, unit_code)
            VALUES (@item_id, @lab_id, 'SKU-B-INSERT', 'Inserted Item B', 'Test', 'Consumable', 'Bulk', 'pcs')
            """,
            "42501",
            ("item_id", Guid.CreateVersion7()),
            ("lab_id", labBId));

        await ExecuteAsync(connection, "RESET ROLE");
        await using var rollbackDb = new AppDbContext(options);
        await rollbackDb.Database.GetService<IMigrator>().MigrateAsync("0");
    }

    private static async Task ExecuteAsync(
        NpgsqlConnection connection,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var command = CreateCommand(connection, sql, parameters);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<T> ExecuteScalarAsync<T>(
        NpgsqlConnection connection,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var command = CreateCommand(connection, sql, parameters);
        var result = await command.ExecuteScalarAsync();
        return (T)Convert.ChangeType(result!, typeof(T));
    }

    private static async Task AssertPostgresFailureAsync(
        NpgsqlConnection connection,
        string sql,
        string expectedSqlState,
        params (string Name, object Value)[] parameters)
    {
        await using var command = CreateCommand(connection, sql, parameters);
        var exception = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal(expectedSqlState, exception.SqlState);
    }

    private static NpgsqlCommand CreateCommand(
        NpgsqlConnection connection,
        string sql,
        (string Name, object Value)[] parameters)
    {
        var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }
}
