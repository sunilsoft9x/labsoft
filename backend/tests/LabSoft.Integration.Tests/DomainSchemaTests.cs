using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace LabSoft.Integration.Tests;

public sealed class DomainSchemaTests
{
    private static readonly string[] EnumColumns =
    [
        "departments.status", "labs.status", "staff_department_roles.role", "staff_lab_roles.role",
        "staff_permission_overrides.effect", "student_holds.reason", "storage_locations.level",
        "items.kind", "items.tracking", "asset_units.status", "purchase_orders.status",
        "issues.issue_type", "issues.status", "issues.identification_method", "issue_lines.line_status",
        "stocktakes.status",
        "incidents.type", "incidents.status", "stock_ledger.action", "notification_outbox.status"
    ];

    private static readonly IReadOnlyDictionary<string, string[]> ExpectedColumns =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["admin_audit_log"] = ["seq", "actor_id", "action", "entity", "entity_id", "before", "after", "client_ip", "created_at"],
            ["asset_units"] = ["id", "item_id", "lab_id", "asset_tag", "serial_no", "status", "acquired_on", "acquisition_cost", "notes"],
            ["auth_sessions"] = ["session_key", "ticket", "expires_at"],
            ["backup_destination_status"] = ["destination", "last_attempt_ok", "last_attempt_size_bytes", "last_attempt_error", "last_attempt_at", "last_success_file_name", "last_success_size_bytes", "last_success_at"],
            ["courses"] = ["id", "course_code", "course_name", "vertical", "department_id", "is_active"],
            ["departments"] = ["id", "code", "name", "hod_email", "writeoff_escalation_value", "status", "archived_at", "archived_by", "created_at", "updated_at"],
            ["idempotency_records"] = ["key", "user_id", "request_hash", "response_status", "response_body", "created_at"],
            ["incidents"] = ["id", "lab_id", "issue_line_id", "type", "qty", "notes", "status", "reported_by", "reported_at", "decided_by", "decided_at", "decision_notes"],
            ["issue_lines"] = ["id", "issue_id", "lab_id", "item_id", "asset_unit_id", "qty_issued", "qty_returned", "qty_consumed", "qty_incident", "line_status"],
            ["issue_request_lines"] = ["id", "issue_id", "lab_id", "item_id", "qty_requested"],
            ["issues"] = ["id", "ref_no", "lab_id", "department_id", "student_id", "course_id", "issue_type", "status", "identification_method", "requested_by", "approved_by", "issued_by", "requested_at", "approved_at", "issued_at", "due_at", "closed_at", "purpose", "project_guide_email", "decision_notes", "idempotency_key", "created_at", "updated_at", "is_fallback", "duration_days", "request_editor_ids"],
            ["lab_course_mappings"] = ["lab_id", "course_id", "is_primary"],
            ["lab_settings"] = ["id", "lab_id", "hourly_default_min", "hourly_max_extension_min", "days_default", "days_max", "open_time", "close_time", "working_days", "updated_by", "updated_at"],
            ["lab_transfers"] = ["id", "from_lab_id", "to_lab_id", "from_item_id", "to_item_id", "asset_unit_id", "qty", "reason", "performed_by", "performed_at"],
            ["labs"] = ["id", "department_id", "code", "short_code", "name", "description", "location", "status", "archived_at", "archived_by", "merged_into_lab_id", "created_at", "updated_at"],
            ["items"] = ["id", "lab_id", "sku", "name", "description", "category", "kind", "tracking", "unit_code", "location_id", "total_qty", "available_qty", "min_threshold", "max_qty_per_student", "avg_unit_cost", "batch_no", "expiry_date", "below_threshold_since", "is_active", "created_at", "updated_at"],
            ["notification_outbox"] = ["id", "dedupe_key", "template", "to_addr", "cc_addrs", "payload", "status", "attempts", "next_attempt_at", "sent_at", "last_error", "created_at"],
            ["purchase_order_lines"] = ["id", "po_id", "item_id", "qty_ordered", "qty_received", "unit_cost"],
            ["purchase_orders"] = ["id", "lab_id", "po_number", "vendor_name", "status", "requested_by", "approved_by", "approved_at", "invoice_number", "invoice_date", "notes", "created_at"],
            ["report_export_jobs"] = ["id", "owner_id", "report_type", "format", "filters_json", "lab_ids", "cost_lab_ids", "status", "created_at", "completed_at", "file_contents"],
            ["refresh_tokens"] = ["id", "user_id", "family_id", "token_hash", "expires_at", "used_at", "revoked_at", "device_label", "created_at"],
            ["staff_department_roles"] = ["user_id", "department_id", "role"],
            ["staff_lab_roles"] = ["user_id", "lab_id", "role", "absent_until"],
            ["staff_permission_overrides"] = ["user_id", "lab_id", "permission", "effect", "set_by", "set_at"],
            ["staff_users"] = ["id", "email", "google_sub", "full_name", "is_super_admin", "is_admin", "is_active", "created_at", "updated_at"],
            ["stock_ledger"] = ["seq", "lab_id", "department_id", "item_id", "asset_unit_id", "action", "delta_total", "delta_available", "total_after", "available_after", "avg_cost_after", "ref_type", "ref_id", "actor_id", "client_ip", "notes", "created_at", "prev_hash", "row_hash"],
            ["stocktake_lines"] = ["stocktake_id", "item_id", "counted_qty", "expected_available", "snapshot_sequence", "counted_asset_unit_ids", "expected_asset_unit_ids"],
            ["stocktakes"] = ["id", "lab_id", "location_id", "status", "counted_by", "counted_at", "applied_by", "applied_at", "reason", "notes"],
            ["storage_locations"] = ["id", "lab_id", "level", "parent_id", "code", "description", "is_active"],
            ["student_holds"] = ["id", "student_id", "lab_id", "reason", "source_issue_id", "notes", "placed_by", "placed_at", "cleared_by", "cleared_at"],
            ["students"] = ["id", "roll_no", "email", "google_sub", "full_name", "program", "batch", "semester", "phone", "notify_prefs", "is_active", "registry_synced_at", "created_at", "updated_at"],
            ["units"] = ["code", "label", "allows_fraction"]
        };

    private static readonly string[] ExpectedCheckConstraints =
    [
        "ck_asset_units_status",
        "ck_backup_destination_status_attempt_size", "ck_backup_destination_status_destination",
        "ck_backup_destination_status_error", "ck_backup_destination_status_success_fields",
        "ck_backup_destination_status_success_size",
        "ck_departments_hod_email", "ck_departments_status",
        "ck_incidents_decider", "ck_incidents_qty", "ck_incidents_status", "ck_incidents_type",
        "ck_issue_lines_asset_qty", "ck_issue_lines_closed_qty", "ck_issue_lines_line_status",
        "ck_issue_lines_qty_consumed", "ck_issue_lines_qty_incident", "ck_issue_lines_qty_issued",
        "ck_issue_lines_qty_returned", "ck_issue_lines_qty_total",
        "ck_issue_request_lines_qty",
        "ck_issues_approver", "ck_issues_days_status", "ck_issues_identification_method",
        "ck_issues_issue_type", "ck_issues_issued_due", "ck_issues_status",
        "ck_items_avg_unit_cost", "ck_items_kind", "ck_items_min_threshold", "ck_items_max_qty_per_student", "ck_items_tracking",
        "ck_lab_settings_days_default", "ck_lab_settings_days_max", "ck_lab_settings_days_order",
        "ck_lab_settings_hourly_default_min", "ck_lab_settings_hourly_max_extension_min",
        "ck_lab_settings_time_order", "ck_lab_transfers_labs", "ck_lab_transfers_qty",
        "ck_labs_status", "ck_notification_outbox_status",
        "ck_purchase_order_lines_qty_ordered", "ck_purchase_order_lines_qty_received",
        "ck_purchase_order_lines_unit_cost", "ck_purchase_orders_approver", "ck_purchase_orders_status",
        "ck_report_export_jobs_status",
        "ck_serialised", "ck_staff_department_roles_role", "ck_staff_lab_roles_role",
        "ck_staff_permission_overrides_effect", "ck_staff_users_email",
        "ck_stocktake_lines_counted_qty", "ck_stocktakes_status",
        "ck_stock_ledger_action", "ck_storage_locations_level", "ck_storage_locations_parent",
        "ck_student_holds_reason", "ck_students_email", "ck_students_phone", "ck_students_roll_no",
        "ck_students_semester", "ck_qty"
    ];

    [Fact]
    public async Task InitialMigration_MatchesReferenceSchema()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:18.7-bookworm")
            .WithDatabase("labsoft")
            .WithUsername("labsoft_owner")
            .WithPassword("labsoft_test_password")
            .Build();
        await postgres.StartAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(postgres.GetConnectionString())
            .UseSnakeCaseNamingConvention()
            .Options;

        await using (var db = new AppDbContext(options))
        {
            await db.Database.MigrateAsync();
        }

        var actualColumns = await ReadTableColumns(postgres.GetConnectionString());
        Assert.Equal(ExpectedColumns.Keys.Order(), actualColumns.Keys.Order());
        foreach (var (table, expectedColumns) in ExpectedColumns)
        {
            Assert.Equal(expectedColumns.Order(), actualColumns[table].Order());
        }

        var actualChecks = await ReadCheckConstraints(postgres.GetConnectionString());
        Assert.Equal(ExpectedCheckConstraints.Order(), actualChecks.Order());

        var actualUniqueIndexes = await ReadIndexes(postgres.GetConnectionString(), "AND index_row.indisunique AND NOT index_row.indisprimary");
        Assert.Equal(
            new[]
            {
                "asset_units|asset_tag",
                "courses|course_code",
                "departments|code",
                "issue_request_lines|issue_id,item_id",
                "issues|idempotency_key",
                "issues|ref_no",
                "items|lab_id,sku",
                "lab_settings|lab_id",
                "labs|code",
                "labs|short_code",
                "notification_outbox|dedupe_key",
                "purchase_orders|po_number",
                "refresh_tokens|token_hash",
                "staff_users|email",
                "staff_users|google_sub",
                "students|email",
                "students|google_sub",
                "students|roll_no",
                "storage_locations|code"
            }.Order(),
            actualUniqueIndexes.Where(index => index != "issue_lines|asset_unit_id").Order());
        Assert.Contains("issue_lines|asset_unit_id", actualUniqueIndexes);

        var actualIndexes = await ReadIndexNames(
            postgres.GetConnectionString(),
            "AND NOT index_row.indisunique AND NOT index_row.indisprimary");
        var expectedIndexes = new[]
        {
            "ix_holds_active", "ix_issues_open", "ix_issues_student", "ix_ledger_item", "ix_outbox_due",
            "ix_stocktake_lines_item_id", "ix_stocktakes_applied_by", "ix_stocktakes_counted_by",
            "ix_stocktakes_lab_id", "ix_stocktakes_location_id"
        };
        Assert.All(expectedIndexes, index => Assert.Contains(index, actualIndexes));

        var labSettingsIndex = await ReadIndexDefinition(postgres.GetConnectionString(), "uq_lab_settings");
        Assert.True(labSettingsIndex.Unique);
        Assert.True(labSettingsIndex.NullsNotDistinct);
        Assert.Contains("NULLS NOT DISTINCT", labSettingsIndex.Definition, StringComparison.OrdinalIgnoreCase);

        var openAssetIndex = await ReadIndexDefinition(postgres.GetConnectionString(), "ux_asset_open_line");
        Assert.True(openAssetIndex.Unique);
        Assert.Contains("'Open'", openAssetIndex.Definition, StringComparison.Ordinal);
        Assert.Contains("asset_unit_id IS NOT NULL", openAssetIndex.Definition, StringComparison.Ordinal);

        var quantityPrecisions = await ReadQuantityPrecisions(postgres.GetConnectionString());
        Assert.Equal(19, quantityPrecisions.Length);
        Assert.All(quantityPrecisions, precision =>
        {
            Assert.Equal(12, precision.Precision);
            Assert.Equal(3, precision.Scale);
        });

        var moneyPrecisions = await ReadMoneyPrecisions(postgres.GetConnectionString());
        Assert.Equal(
            new[]
            {
                "asset_units.acquisition_cost|14|2",
                "departments.writeoff_escalation_value|14|2",
                "items.avg_unit_cost|14|4",
                "purchase_order_lines.unit_cost|14|4",
                "stock_ledger.avg_cost_after|14|4"
            }.Order(),
            moneyPrecisions.Order());

        var specialColumnTypes = await ReadSpecialColumnTypes(postgres.GetConnectionString());
        Assert.Equal("jsonb", specialColumnTypes["students.notify_prefs"]);
        Assert.Equal("jsonb", specialColumnTypes["notification_outbox.payload"]);
        Assert.Equal("jsonb", specialColumnTypes["idempotency_records.response_body"]);
        Assert.Equal("inet", specialColumnTypes["stock_ledger.client_ip"]);
        Assert.Equal("bytea", specialColumnTypes["stock_ledger.prev_hash"]);
        Assert.Equal("timestamp with time zone", specialColumnTypes["departments.created_at"]);
        Assert.Equal("time without time zone", specialColumnTypes["lab_settings.open_time"]);
        Assert.Equal("ARRAY", specialColumnTypes["lab_settings.working_days"]);
        Assert.Equal("date", specialColumnTypes["items.expiry_date"]);
        Assert.All(EnumColumns, column => Assert.Equal("text", specialColumnTypes[column]));

        var idTypes = await ReadIdTypes(postgres.GetConnectionString());
        Assert.Equal(21, idTypes.Length);
        Assert.All(idTypes, type => Assert.Equal("uuid", type));
        var idDefaults = await ReadIdDefaults(postgres.GetConnectionString());
        Assert.Equal(21, idDefaults.Length);
        Assert.All(idDefaults, value => Assert.Contains("uuidv7()", value, StringComparison.Ordinal));

        var identityColumns = await ReadIdentityColumns(postgres.GetConnectionString());
        Assert.Equal(
            new[] { "admin_audit_log.seq", "issues.ref_no", "stock_ledger.seq" }.Order(),
            identityColumns.Order());
    }

    private static async Task<Dictionary<string, string[]>> ReadTableColumns(string connectionString)
    {
        var rows = await ReadRows(
            connectionString,
            """
            SELECT table_name, column_name
            FROM information_schema.columns
            WHERE table_schema = 'public' AND table_name <> '__EFMigrationsHistory'
            ORDER BY table_name, ordinal_position
            """,
            reader => (Table: reader.GetString(0), Column: reader.GetString(1)));
        return rows
            .GroupBy(row => row.Table, row => row.Column, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
    }

    private static async Task<string[]> ReadCheckConstraints(string connectionString) =>
        await ReadRows(
            connectionString,
            """
            SELECT constraint_row.conname
            FROM pg_constraint AS constraint_row
            JOIN pg_namespace AS schema_row ON schema_row.oid = constraint_row.connamespace
            WHERE schema_row.nspname = 'public' AND constraint_row.contype = 'c'
            ORDER BY constraint_row.conname
            """,
            reader => reader.GetString(0));

    private static async Task<string[]> ReadIndexes(string connectionString, string predicate) =>
        await ReadRows(
            connectionString,
            $"""
            SELECT table_row.relname, pg_get_indexdef(index_row.indexrelid)
            FROM pg_index AS index_row
            JOIN pg_class AS table_row ON table_row.oid = index_row.indrelid
            JOIN pg_class AS index_table ON index_table.oid = index_row.indexrelid
            WHERE table_row.relnamespace = 'public'::regnamespace {predicate}
            ORDER BY table_row.relname, index_table.relname
            """,
            reader =>
            {
                var table = reader.GetString(0);
                var definition = reader.GetString(1);
                var columns = definition.Split(" USING btree ", 2)[1]
                    .Split(')', 2)[0]
                    .TrimStart('(');
                return $"{table}|{columns.Replace(", ", ",", StringComparison.Ordinal)}";
            });

    private static async Task<string[]> ReadIndexNames(string connectionString, string predicate) =>
        await ReadRows(
            connectionString,
            $"""
            SELECT index_table.relname
            FROM pg_index AS index_row
            JOIN pg_class AS table_row ON table_row.oid = index_row.indrelid
            JOIN pg_class AS index_table ON index_table.oid = index_row.indexrelid
            WHERE table_row.relnamespace = 'public'::regnamespace {predicate}
            ORDER BY index_table.relname
            """,
            reader => reader.GetString(0));

    private static async Task<(bool Unique, bool NullsNotDistinct, string Definition)> ReadIndexDefinition(
        string connectionString,
        string indexName)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT index_row.indisunique, index_row.indnullsnotdistinct, pg_get_indexdef(index_row.indexrelid)
            FROM pg_index AS index_row
            JOIN pg_class AS index_table ON index_table.oid = index_row.indexrelid
            WHERE index_table.relname = @index_name
            """,
            connection);
        command.Parameters.AddWithValue("index_name", indexName);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetBoolean(0), reader.GetBoolean(1), reader.GetString(2));
    }

    private static async Task<(int Precision, int Scale)[]> ReadQuantityPrecisions(string connectionString) =>
        await ReadRows(
            connectionString,
            """
            SELECT numeric_precision, numeric_scale
            FROM information_schema.columns
            WHERE table_schema = 'public'
              AND column_name IN (
                  'total_qty', 'available_qty', 'min_threshold', 'max_qty_per_student', 'qty_ordered', 'qty_received',
                  'qty_issued', 'qty_requested', 'qty_returned', 'qty_consumed', 'qty_incident', 'qty',
                  'delta_total', 'delta_available', 'total_after', 'available_after',
                  'counted_qty', 'expected_available')
            """,
            reader => (reader.GetInt32(0), reader.GetInt32(1)));

    private static async Task<string[]> ReadMoneyPrecisions(string connectionString) =>
        await ReadRows(
            connectionString,
            """
            SELECT table_name, column_name, numeric_precision, numeric_scale
            FROM information_schema.columns
            WHERE table_schema = 'public'
              AND column_name IN ('writeoff_escalation_value', 'acquisition_cost', 'avg_unit_cost', 'unit_cost', 'avg_cost_after')
            ORDER BY table_name, column_name
            """,
            reader => $"{reader.GetString(0)}.{reader.GetString(1)}|{reader.GetInt32(2)}|{reader.GetInt32(3)}");

    private static async Task<Dictionary<string, string>> ReadSpecialColumnTypes(string connectionString)
    {
        var rows = await ReadRows(
            connectionString,
            """
            SELECT table_name, column_name, data_type
            FROM information_schema.columns
            WHERE table_schema = 'public'
              AND (table_name, column_name) IN (
                  ('students', 'notify_prefs'),
                  ('notification_outbox', 'payload'),
                  ('idempotency_records', 'response_body'),
                  ('stock_ledger', 'client_ip'),
                  ('stock_ledger', 'prev_hash'),
                  ('departments', 'created_at'),
                  ('lab_settings', 'open_time'),
                  ('lab_settings', 'working_days'),
                  ('items', 'expiry_date'),
                  ('departments', 'status'), ('labs', 'status'),
                  ('staff_department_roles', 'role'), ('staff_lab_roles', 'role'),
                  ('staff_permission_overrides', 'effect'), ('student_holds', 'reason'),
                  ('storage_locations', 'level'), ('items', 'kind'), ('items', 'tracking'),
                  ('asset_units', 'status'), ('purchase_orders', 'status'),
                  ('issues', 'issue_type'), ('issues', 'status'), ('issues', 'identification_method'),
                  ('issue_lines', 'line_status'), ('incidents', 'type'), ('incidents', 'status'),
                  ('stock_ledger', 'action'), ('notification_outbox', 'status'),
                  ('stocktakes', 'status'))
            """,
            reader => (Key: $"{reader.GetString(0)}.{reader.GetString(1)}", Type: reader.GetString(2)));
        return rows.ToDictionary(row => row.Key, row => row.Type, StringComparer.Ordinal);
    }

    private static async Task<string[]> ReadIdTypes(string connectionString) =>
        await ReadRows(
            connectionString,
            """
            SELECT data_type
            FROM information_schema.columns
            WHERE table_schema = 'public'
              AND column_name = 'id'
              AND table_name <> '__EFMigrationsHistory'
            ORDER BY table_name
            """,
            reader => reader.GetString(0));

    private static async Task<string[]> ReadIdDefaults(string connectionString) =>
        await ReadRows(
            connectionString,
            """
            SELECT column_default
            FROM information_schema.columns
            WHERE table_schema = 'public'
              AND column_name = 'id'
              AND table_name <> '__EFMigrationsHistory'
            ORDER BY table_name
            """,
            reader => reader.GetString(0));

    private static async Task<string[]> ReadIdentityColumns(string connectionString) =>
        await ReadRows(
            connectionString,
            """
            SELECT table_name || '.' || column_name
            FROM information_schema.columns
            WHERE table_schema = 'public' AND is_identity = 'YES'
            ORDER BY table_name, column_name
            """,
            reader => reader.GetString(0));

    private static async Task<T[]> ReadRows<T>(
        string connectionString,
        string sql,
        Func<NpgsqlDataReader, T> readRow)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<T>();
        while (await reader.ReadAsync())
        {
            rows.Add(readRow(reader));
        }

        return rows.ToArray();
    }
}
