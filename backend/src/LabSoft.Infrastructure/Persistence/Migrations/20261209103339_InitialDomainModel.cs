using System;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace LabSoft.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialDomainModel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "admin_audit_log",
                columns: table => new
                {
                    seq = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    actor_id = table.Column<Guid>(type: "uuid", nullable: true),
                    action = table.Column<string>(type: "text", nullable: false),
                    entity = table.Column<string>(type: "text", nullable: false),
                    entity_id = table.Column<Guid>(type: "uuid", nullable: true),
                    before = table.Column<JsonDocument>(type: "jsonb", nullable: true),
                    after = table.Column<JsonDocument>(type: "jsonb", nullable: true),
                    client_ip = table.Column<IPAddress>(type: "inet", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_admin_audit_log", x => x.seq);
                });

            migrationBuilder.CreateTable(
                name: "departments",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuidv7()"),
                    code = table.Column<string>(type: "text", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    hod_email = table.Column<string>(type: "text", nullable: true),
                    writeoff_escalation_value = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: true),
                    status = table.Column<string>(type: "text", nullable: false, defaultValue: "Active"),
                    archived_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    archived_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_departments", x => x.id);
                    table.CheckConstraint("ck_departments_hod_email", "hod_email LIKE '%@chitkara.edu.in'");
                    table.CheckConstraint("ck_departments_status", "status IN ('Active','Archived')");
                });

            migrationBuilder.CreateTable(
                name: "idempotency_records",
                columns: table => new
                {
                    key = table.Column<string>(type: "text", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    response_status = table.Column<int>(type: "integer", nullable: false),
                    response_body = table.Column<JsonDocument>(type: "jsonb", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_idempotency_records", x => x.key);
                });

            migrationBuilder.CreateTable(
                name: "notification_outbox",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuidv7()"),
                    dedupe_key = table.Column<string>(type: "text", nullable: false),
                    template = table.Column<string>(type: "text", nullable: false),
                    to_addr = table.Column<string>(type: "text", nullable: false),
                    cc_addrs = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'"),
                    payload = table.Column<JsonDocument>(type: "jsonb", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false, defaultValue: "Pending"),
                    attempts = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    next_attempt_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    sent_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    last_error = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_notification_outbox", x => x.id);
                    table.CheckConstraint("ck_notification_outbox_status", "status IN ('Pending','Sent','Failed')");
                });

            migrationBuilder.CreateTable(
                name: "staff_users",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuidv7()"),
                    email = table.Column<string>(type: "text", nullable: false),
                    google_sub = table.Column<string>(type: "text", nullable: true),
                    full_name = table.Column<string>(type: "text", nullable: false),
                    is_super_admin = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_staff_users", x => x.id);
                    table.CheckConstraint("ck_staff_users_email", "email LIKE '%@chitkara.edu.in'");
                });

            migrationBuilder.CreateTable(
                name: "students",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuidv7()"),
                    roll_no = table.Column<string>(type: "text", nullable: false),
                    email = table.Column<string>(type: "text", nullable: false),
                    google_sub = table.Column<string>(type: "text", nullable: true),
                    full_name = table.Column<string>(type: "text", nullable: false),
                    program = table.Column<string>(type: "text", nullable: false),
                    batch = table.Column<string>(type: "text", nullable: false),
                    semester = table.Column<int>(type: "integer", nullable: true),
                    phone = table.Column<string>(type: "text", nullable: true),
                    notify_prefs = table.Column<JsonDocument>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    registry_synced_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_students", x => x.id);
                    table.CheckConstraint("ck_students_email", "email LIKE '%@chitkara.edu.in'");
                    table.CheckConstraint("ck_students_phone", "phone ~ '^\\+[1-9][0-9]{7,14}$'");
                    table.CheckConstraint("ck_students_roll_no", "roll_no ~ '^[0-9]{10}$'");
                    table.CheckConstraint("ck_students_semester", "semester BETWEEN 1 AND 12");
                });

            migrationBuilder.CreateTable(
                name: "units",
                columns: table => new
                {
                    code = table.Column<string>(type: "text", nullable: false),
                    label = table.Column<string>(type: "text", nullable: false),
                    allows_fraction = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_units", x => x.code);
                });

            migrationBuilder.CreateTable(
                name: "courses",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuidv7()"),
                    course_code = table.Column<string>(type: "text", nullable: false),
                    course_name = table.Column<string>(type: "text", nullable: false),
                    vertical = table.Column<string>(type: "text", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_courses", x => x.id);
                    table.ForeignKey(
                        name: "fk_courses_departments_department_id",
                        column: x => x.department_id,
                        principalTable: "departments",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "labs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuidv7()"),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "text", nullable: false),
                    short_code = table.Column<string>(type: "text", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    description = table.Column<string>(type: "text", nullable: true),
                    location = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false, defaultValue: "Active"),
                    archived_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    archived_by = table.Column<Guid>(type: "uuid", nullable: true),
                    merged_into_lab_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_labs", x => x.id);
                    table.CheckConstraint("ck_labs_status", "status IN ('Active','Archived')");
                    table.ForeignKey(
                        name: "fk_labs_departments_department_id",
                        column: x => x.department_id,
                        principalTable: "departments",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_labs_labs_merged_into_lab_id",
                        column: x => x.merged_into_lab_id,
                        principalTable: "labs",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "refresh_tokens",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuidv7()"),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    family_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    used_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    revoked_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    device_label = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_refresh_tokens", x => x.id);
                    table.ForeignKey(
                        name: "fk_refresh_tokens_staff_users_user_id",
                        column: x => x.user_id,
                        principalTable: "staff_users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "staff_department_roles",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_staff_department_roles", x => new { x.user_id, x.department_id });
                    table.CheckConstraint("ck_staff_department_roles_role", "role IN ('DepartmentHead')");
                    table.ForeignKey(
                        name: "fk_staff_department_roles_departments_department_id",
                        column: x => x.department_id,
                        principalTable: "departments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_staff_department_roles_staff_users_user_id",
                        column: x => x.user_id,
                        principalTable: "staff_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "issues",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuidv7()"),
                    ref_no = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    lab_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    student_id = table.Column<Guid>(type: "uuid", nullable: false),
                    course_id = table.Column<Guid>(type: "uuid", nullable: true),
                    issue_type = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    identification_method = table.Column<string>(type: "text", nullable: true),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: true),
                    approved_by = table.Column<Guid>(type: "uuid", nullable: true),
                    issued_by = table.Column<Guid>(type: "uuid", nullable: true),
                    requested_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    approved_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    issued_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    due_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    closed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    purpose = table.Column<string>(type: "text", nullable: true),
                    project_guide_email = table.Column<string>(type: "text", nullable: true),
                    decision_notes = table.Column<string>(type: "text", nullable: true),
                    idempotency_key = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_issues", x => x.id);
                    table.CheckConstraint("ck_issues_approver", "approved_by IS NULL OR approved_by <> requested_by");
                    table.CheckConstraint("ck_issues_days_status", "issue_type = 'Days' OR status NOT IN ('Requested','Approved','Rejected')");
                    table.CheckConstraint("ck_issues_identification_method", "identification_method IN ('IdCardScan','RollNoTyped')");
                    table.CheckConstraint("ck_issues_issue_type", "issue_type IN ('Hourly','Days')");
                    table.CheckConstraint("ck_issues_issued_due", "status NOT IN ('Issued','PartiallyReturned','Closed') OR (issued_at IS NOT NULL AND due_at > issued_at)");
                    table.CheckConstraint("ck_issues_status", "status IN ('Requested','Approved','Rejected','Cancelled','Issued','PartiallyReturned','Closed')");
                    table.ForeignKey(
                        name: "fk_issues_courses_course_id",
                        column: x => x.course_id,
                        principalTable: "courses",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_issues_departments_department_id",
                        column: x => x.department_id,
                        principalTable: "departments",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_issues_labs_lab_id",
                        column: x => x.lab_id,
                        principalTable: "labs",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_issues_staff_users_approved_by",
                        column: x => x.approved_by,
                        principalTable: "staff_users",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_issues_staff_users_issued_by",
                        column: x => x.issued_by,
                        principalTable: "staff_users",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_issues_staff_users_requested_by",
                        column: x => x.requested_by,
                        principalTable: "staff_users",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_issues_students_student_id",
                        column: x => x.student_id,
                        principalTable: "students",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "lab_course_mappings",
                columns: table => new
                {
                    lab_id = table.Column<Guid>(type: "uuid", nullable: false),
                    course_id = table.Column<Guid>(type: "uuid", nullable: false),
                    is_primary = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_lab_course_mappings", x => new { x.lab_id, x.course_id });
                    table.ForeignKey(
                        name: "fk_lab_course_mappings_courses_course_id",
                        column: x => x.course_id,
                        principalTable: "courses",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_lab_course_mappings_labs_lab_id",
                        column: x => x.lab_id,
                        principalTable: "labs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "lab_settings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuidv7()"),
                    lab_id = table.Column<Guid>(type: "uuid", nullable: true),
                    hourly_default_min = table.Column<int>(type: "integer", nullable: false, defaultValue: 120),
                    hourly_max_extension_min = table.Column<int>(type: "integer", nullable: false, defaultValue: 60),
                    days_default = table.Column<int>(type: "integer", nullable: false, defaultValue: 7),
                    days_max = table.Column<int>(type: "integer", nullable: false, defaultValue: 60),
                    open_time = table.Column<TimeOnly>(type: "time without time zone", nullable: false, defaultValue: new TimeOnly(9, 0, 0)),
                    close_time = table.Column<TimeOnly>(type: "time without time zone", nullable: false, defaultValue: new TimeOnly(17, 0, 0)),
                    working_days = table.Column<int[]>(type: "integer[]", nullable: false, defaultValue: new[] { 1, 2, 3, 4, 5, 6 }),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_lab_settings", x => x.id);
                    table.CheckConstraint("ck_lab_settings_days_default", "days_default BETWEEN 1 AND 180");
                    table.CheckConstraint("ck_lab_settings_days_max", "days_max BETWEEN 1 AND 180");
                    table.CheckConstraint("ck_lab_settings_days_order", "days_default <= days_max");
                    table.CheckConstraint("ck_lab_settings_hourly_default_min", "hourly_default_min BETWEEN 15 AND 720");
                    table.CheckConstraint("ck_lab_settings_hourly_max_extension_min", "hourly_max_extension_min BETWEEN 0 AND 480");
                    table.CheckConstraint("ck_lab_settings_time_order", "open_time < close_time");
                    table.ForeignKey(
                        name: "fk_lab_settings_labs_lab_id",
                        column: x => x.lab_id,
                        principalTable: "labs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "purchase_orders",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuidv7()"),
                    lab_id = table.Column<Guid>(type: "uuid", nullable: false),
                    po_number = table.Column<string>(type: "text", nullable: false),
                    vendor_name = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: false),
                    approved_by = table.Column<Guid>(type: "uuid", nullable: true),
                    approved_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    invoice_number = table.Column<string>(type: "text", nullable: true),
                    invoice_date = table.Column<DateOnly>(type: "date", nullable: true),
                    notes = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_purchase_orders", x => x.id);
                    table.CheckConstraint("ck_purchase_orders_approver", "approved_by IS NULL OR approved_by <> requested_by");
                    table.CheckConstraint("ck_purchase_orders_status", "status IN ('Draft','Requested','Approved','PartiallyReceived','Received','Cancelled')");
                    table.ForeignKey(
                        name: "fk_purchase_orders_labs_lab_id",
                        column: x => x.lab_id,
                        principalTable: "labs",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_purchase_orders_staff_users_approved_by",
                        column: x => x.approved_by,
                        principalTable: "staff_users",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_purchase_orders_staff_users_requested_by",
                        column: x => x.requested_by,
                        principalTable: "staff_users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "staff_lab_roles",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lab_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_staff_lab_roles", x => new { x.user_id, x.lab_id });
                    table.CheckConstraint("ck_staff_lab_roles_role", "role IN ('LabIncharge','LabInstructor','LabAttendant')");
                    table.ForeignKey(
                        name: "fk_staff_lab_roles_labs_lab_id",
                        column: x => x.lab_id,
                        principalTable: "labs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_staff_lab_roles_staff_users_user_id",
                        column: x => x.user_id,
                        principalTable: "staff_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "storage_locations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuidv7()"),
                    lab_id = table.Column<Guid>(type: "uuid", nullable: false),
                    level = table.Column<string>(type: "text", nullable: false),
                    parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    code = table.Column<string>(type: "text", nullable: false),
                    description = table.Column<string>(type: "text", nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_storage_locations", x => x.id);
                    table.CheckConstraint("ck_storage_locations_level", "level IN ('Almirah','Shelf','Box')");
                    table.CheckConstraint("ck_storage_locations_parent", "(level = 'Almirah') = (parent_id IS NULL)");
                    table.ForeignKey(
                        name: "fk_storage_locations_labs_lab_id",
                        column: x => x.lab_id,
                        principalTable: "labs",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_storage_locations_storage_locations_parent_id",
                        column: x => x.parent_id,
                        principalTable: "storage_locations",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "student_holds",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuidv7()"),
                    student_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lab_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: false),
                    source_issue_id = table.Column<Guid>(type: "uuid", nullable: true),
                    notes = table.Column<string>(type: "text", nullable: true),
                    placed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    placed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    cleared_by = table.Column<Guid>(type: "uuid", nullable: true),
                    cleared_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_student_holds", x => x.id);
                    table.CheckConstraint("ck_student_holds_reason", "reason IN ('Overdue','Damage','Manual')");
                    table.ForeignKey(
                        name: "fk_student_holds_labs_lab_id",
                        column: x => x.lab_id,
                        principalTable: "labs",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_student_holds_students_student_id",
                        column: x => x.student_id,
                        principalTable: "students",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "staff_permission_overrides",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lab_id = table.Column<Guid>(type: "uuid", nullable: false),
                    permission = table.Column<string>(type: "text", nullable: false),
                    effect = table.Column<string>(type: "text", nullable: false),
                    set_by = table.Column<Guid>(type: "uuid", nullable: false),
                    set_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_staff_permission_overrides", x => new { x.user_id, x.lab_id, x.permission });
                    table.CheckConstraint("ck_staff_permission_overrides_effect", "effect IN ('grant','deny')");
                    table.ForeignKey(
                        name: "fk_staff_permission_overrides_staff_lab_roles_user_id_lab_id",
                        columns: x => new { x.user_id, x.lab_id },
                        principalTable: "staff_lab_roles",
                        principalColumns: new[] { "user_id", "lab_id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_staff_permission_overrides_staff_users_set_by",
                        column: x => x.set_by,
                        principalTable: "staff_users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "items",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuidv7()"),
                    lab_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sku = table.Column<string>(type: "text", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    description = table.Column<string>(type: "text", nullable: true),
                    category = table.Column<string>(type: "text", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    tracking = table.Column<string>(type: "text", nullable: false),
                    unit_code = table.Column<string>(type: "text", nullable: false),
                    location_id = table.Column<Guid>(type: "uuid", nullable: true),
                    total_qty = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: false, defaultValue: 0m),
                    available_qty = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: false, defaultValue: 0m),
                    min_threshold = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: false, defaultValue: 0m),
                    avg_unit_cost = table.Column<decimal>(type: "numeric(14,4)", precision: 14, scale: 4, nullable: false, defaultValue: 0m),
                    batch_no = table.Column<string>(type: "text", nullable: true),
                    expiry_date = table.Column<DateOnly>(type: "date", nullable: true),
                    below_threshold_since = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_items", x => x.id);
                    table.CheckConstraint("ck_items_avg_unit_cost", "avg_unit_cost >= 0");
                    table.CheckConstraint("ck_items_kind", "kind IN ('Consumable','Returnable')");
                    table.CheckConstraint("ck_items_min_threshold", "min_threshold >= 0");
                    table.CheckConstraint("ck_items_tracking", "tracking IN ('Bulk','Serialised')");
                    table.CheckConstraint("ck_qty", "available_qty >= 0 AND available_qty <= total_qty");
                    table.CheckConstraint("ck_serialised", "tracking = 'Bulk' OR (kind = 'Returnable' AND unit_code = 'pcs')");
                    table.ForeignKey(
                        name: "fk_items_labs_lab_id",
                        column: x => x.lab_id,
                        principalTable: "labs",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_items_storage_locations_location_id",
                        column: x => x.location_id,
                        principalTable: "storage_locations",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_items_units_unit_code",
                        column: x => x.unit_code,
                        principalTable: "units",
                        principalColumn: "code");
                });

            migrationBuilder.CreateTable(
                name: "asset_units",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuidv7()"),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lab_id = table.Column<Guid>(type: "uuid", nullable: false),
                    asset_tag = table.Column<string>(type: "text", nullable: false),
                    serial_no = table.Column<string>(type: "text", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false, defaultValue: "Available"),
                    acquired_on = table.Column<DateOnly>(type: "date", nullable: true),
                    acquisition_cost = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: true),
                    notes = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_asset_units", x => x.id);
                    table.CheckConstraint("ck_asset_units_status", "status IN ('Available','Issued','UnderRepair','WrittenOff')");
                    table.ForeignKey(
                        name: "fk_asset_units_items_item_id",
                        column: x => x.item_id,
                        principalTable: "items",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_asset_units_labs_lab_id",
                        column: x => x.lab_id,
                        principalTable: "labs",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "purchase_order_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuidv7()"),
                    po_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    qty_ordered = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: false),
                    qty_received = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: false, defaultValue: 0m),
                    unit_cost = table.Column<decimal>(type: "numeric(14,4)", precision: 14, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_purchase_order_lines", x => x.id);
                    table.CheckConstraint("ck_purchase_order_lines_qty_ordered", "qty_ordered > 0");
                    table.CheckConstraint("ck_purchase_order_lines_qty_received", "qty_received >= 0 AND qty_received <= qty_ordered");
                    table.CheckConstraint("ck_purchase_order_lines_unit_cost", "unit_cost >= 0");
                    table.ForeignKey(
                        name: "fk_purchase_order_lines_items_item_id",
                        column: x => x.item_id,
                        principalTable: "items",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_purchase_order_lines_purchase_orders_po_id",
                        column: x => x.po_id,
                        principalTable: "purchase_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "stock_ledger",
                columns: table => new
                {
                    seq = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    lab_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    asset_unit_id = table.Column<Guid>(type: "uuid", nullable: true),
                    action = table.Column<string>(type: "text", nullable: false),
                    delta_total = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: false),
                    delta_available = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: false),
                    total_after = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: false),
                    available_after = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: false),
                    ref_type = table.Column<string>(type: "text", nullable: false),
                    ref_id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_id = table.Column<Guid>(type: "uuid", nullable: true),
                    client_ip = table.Column<IPAddress>(type: "inet", nullable: true),
                    notes = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    prev_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    row_hash = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_ledger", x => x.seq);
                    table.CheckConstraint("ck_stock_ledger_action", "action IN ('GoodsReceipt','Issue','Return','Consume','IncidentReported','WriteOff','IncidentRecovered','StocktakeAdjustment','OpeningBalance','TransferOut','TransferIn')");
                    table.ForeignKey(
                        name: "fk_stock_ledger_items_item_id",
                        column: x => x.item_id,
                        principalTable: "items",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "issue_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuidv7()"),
                    issue_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lab_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    asset_unit_id = table.Column<Guid>(type: "uuid", nullable: true),
                    qty_issued = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: false),
                    qty_returned = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: false, defaultValue: 0m),
                    qty_consumed = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: false, defaultValue: 0m),
                    qty_incident = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: false, defaultValue: 0m),
                    line_status = table.Column<string>(type: "text", nullable: false, defaultValue: "Open")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_issue_lines", x => x.id);
                    table.CheckConstraint("ck_issue_lines_asset_qty", "asset_unit_id IS NULL OR qty_issued = 1");
                    table.CheckConstraint("ck_issue_lines_closed_qty", "line_status = 'Open' OR qty_returned + qty_consumed + qty_incident = qty_issued");
                    table.CheckConstraint("ck_issue_lines_line_status", "line_status IN ('Open','Closed')");
                    table.CheckConstraint("ck_issue_lines_qty_consumed", "qty_consumed >= 0");
                    table.CheckConstraint("ck_issue_lines_qty_incident", "qty_incident >= 0");
                    table.CheckConstraint("ck_issue_lines_qty_issued", "qty_issued > 0");
                    table.CheckConstraint("ck_issue_lines_qty_returned", "qty_returned >= 0");
                    table.CheckConstraint("ck_issue_lines_qty_total", "qty_returned + qty_consumed + qty_incident <= qty_issued");
                    table.ForeignKey(
                        name: "fk_issue_lines_asset_units_asset_unit_id",
                        column: x => x.asset_unit_id,
                        principalTable: "asset_units",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_issue_lines_issues_issue_id",
                        column: x => x.issue_id,
                        principalTable: "issues",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_issue_lines_items_item_id",
                        column: x => x.item_id,
                        principalTable: "items",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "lab_transfers",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuidv7()"),
                    from_lab_id = table.Column<Guid>(type: "uuid", nullable: false),
                    to_lab_id = table.Column<Guid>(type: "uuid", nullable: false),
                    from_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    to_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    asset_unit_id = table.Column<Guid>(type: "uuid", nullable: true),
                    qty = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    performed_by = table.Column<Guid>(type: "uuid", nullable: false),
                    performed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_lab_transfers", x => x.id);
                    table.CheckConstraint("ck_lab_transfers_labs", "from_lab_id <> to_lab_id");
                    table.CheckConstraint("ck_lab_transfers_qty", "qty > 0");
                    table.ForeignKey(
                        name: "fk_lab_transfers_asset_units_asset_unit_id",
                        column: x => x.asset_unit_id,
                        principalTable: "asset_units",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_lab_transfers_items_from_item_id",
                        column: x => x.from_item_id,
                        principalTable: "items",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_lab_transfers_items_to_item_id",
                        column: x => x.to_item_id,
                        principalTable: "items",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_lab_transfers_labs_from_lab_id",
                        column: x => x.from_lab_id,
                        principalTable: "labs",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_lab_transfers_labs_to_lab_id",
                        column: x => x.to_lab_id,
                        principalTable: "labs",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_lab_transfers_staff_users_performed_by",
                        column: x => x.performed_by,
                        principalTable: "staff_users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "incidents",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuidv7()"),
                    lab_id = table.Column<Guid>(type: "uuid", nullable: false),
                    issue_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "text", nullable: false),
                    qty = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: false),
                    notes = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false, defaultValue: "Reported"),
                    reported_by = table.Column<Guid>(type: "uuid", nullable: false),
                    reported_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    decision_notes = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_incidents", x => x.id);
                    table.CheckConstraint("ck_incidents_decider", "decided_by IS NULL OR decided_by <> reported_by");
                    table.CheckConstraint("ck_incidents_qty", "qty > 0");
                    table.CheckConstraint("ck_incidents_status", "status IN ('Reported','WrittenOff','Recovered','Rejected')");
                    table.CheckConstraint("ck_incidents_type", "type IN ('Damaged','Lost')");
                    table.ForeignKey(
                        name: "fk_incidents_issue_lines_issue_line_id",
                        column: x => x.issue_line_id,
                        principalTable: "issue_lines",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_incidents_labs_lab_id",
                        column: x => x.lab_id,
                        principalTable: "labs",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_incidents_staff_users_decided_by",
                        column: x => x.decided_by,
                        principalTable: "staff_users",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_incidents_staff_users_reported_by",
                        column: x => x.reported_by,
                        principalTable: "staff_users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateIndex(
                name: "ix_asset_units_asset_tag",
                table: "asset_units",
                column: "asset_tag",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_asset_units_item_id",
                table: "asset_units",
                column: "item_id");

            migrationBuilder.CreateIndex(
                name: "ix_asset_units_lab_id",
                table: "asset_units",
                column: "lab_id");

            migrationBuilder.CreateIndex(
                name: "ix_courses_course_code",
                table: "courses",
                column: "course_code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_courses_department_id",
                table: "courses",
                column: "department_id");

            migrationBuilder.CreateIndex(
                name: "ix_departments_code",
                table: "departments",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_incidents_decided_by",
                table: "incidents",
                column: "decided_by");

            migrationBuilder.CreateIndex(
                name: "ix_incidents_issue_line_id",
                table: "incidents",
                column: "issue_line_id");

            migrationBuilder.CreateIndex(
                name: "ix_incidents_lab_id",
                table: "incidents",
                column: "lab_id");

            migrationBuilder.CreateIndex(
                name: "ix_incidents_reported_by",
                table: "incidents",
                column: "reported_by");

            migrationBuilder.CreateIndex(
                name: "ix_issue_lines_issue_id",
                table: "issue_lines",
                column: "issue_id");

            migrationBuilder.CreateIndex(
                name: "ix_issue_lines_item_id",
                table: "issue_lines",
                column: "item_id");

            migrationBuilder.CreateIndex(
                name: "ux_asset_open_line",
                table: "issue_lines",
                column: "asset_unit_id",
                unique: true,
                filter: "line_status = 'Open' AND asset_unit_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_issues_approved_by",
                table: "issues",
                column: "approved_by");

            migrationBuilder.CreateIndex(
                name: "ix_issues_course_id",
                table: "issues",
                column: "course_id");

            migrationBuilder.CreateIndex(
                name: "ix_issues_department_id",
                table: "issues",
                column: "department_id");

            migrationBuilder.CreateIndex(
                name: "ix_issues_idempotency_key",
                table: "issues",
                column: "idempotency_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_issues_issued_by",
                table: "issues",
                column: "issued_by");

            migrationBuilder.CreateIndex(
                name: "ix_issues_open",
                table: "issues",
                columns: new[] { "lab_id", "due_at" },
                filter: "status IN ('Issued','PartiallyReturned')");

            migrationBuilder.CreateIndex(
                name: "ix_issues_ref_no",
                table: "issues",
                column: "ref_no",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_issues_requested_by",
                table: "issues",
                column: "requested_by");

            migrationBuilder.CreateIndex(
                name: "ix_issues_student",
                table: "issues",
                columns: new[] { "student_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_items_location_id",
                table: "items",
                column: "location_id");

            migrationBuilder.CreateIndex(
                name: "ix_items_unit_code",
                table: "items",
                column: "unit_code");

            migrationBuilder.CreateIndex(
                name: "uq_item_sku",
                table: "items",
                columns: new[] { "lab_id", "sku" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_lab_course_mappings_course_id",
                table: "lab_course_mappings",
                column: "course_id");

            migrationBuilder.CreateIndex(
                name: "uq_lab_settings",
                table: "lab_settings",
                column: "lab_id",
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_lab_transfers_asset_unit_id",
                table: "lab_transfers",
                column: "asset_unit_id");

            migrationBuilder.CreateIndex(
                name: "ix_lab_transfers_from_item_id",
                table: "lab_transfers",
                column: "from_item_id");

            migrationBuilder.CreateIndex(
                name: "ix_lab_transfers_from_lab_id",
                table: "lab_transfers",
                column: "from_lab_id");

            migrationBuilder.CreateIndex(
                name: "ix_lab_transfers_performed_by",
                table: "lab_transfers",
                column: "performed_by");

            migrationBuilder.CreateIndex(
                name: "ix_lab_transfers_to_item_id",
                table: "lab_transfers",
                column: "to_item_id");

            migrationBuilder.CreateIndex(
                name: "ix_lab_transfers_to_lab_id",
                table: "lab_transfers",
                column: "to_lab_id");

            migrationBuilder.CreateIndex(
                name: "ix_labs_code",
                table: "labs",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_labs_department_id",
                table: "labs",
                column: "department_id");

            migrationBuilder.CreateIndex(
                name: "ix_labs_merged_into_lab_id",
                table: "labs",
                column: "merged_into_lab_id");

            migrationBuilder.CreateIndex(
                name: "ix_labs_short_code",
                table: "labs",
                column: "short_code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_notification_outbox_dedupe_key",
                table: "notification_outbox",
                column: "dedupe_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_outbox_due",
                table: "notification_outbox",
                column: "next_attempt_at",
                filter: "status = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_order_lines_item_id",
                table: "purchase_order_lines",
                column: "item_id");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_order_lines_po_id",
                table: "purchase_order_lines",
                column: "po_id");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_orders_approved_by",
                table: "purchase_orders",
                column: "approved_by");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_orders_lab_id",
                table: "purchase_orders",
                column: "lab_id");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_orders_po_number",
                table: "purchase_orders",
                column: "po_number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_purchase_orders_requested_by",
                table: "purchase_orders",
                column: "requested_by");

            migrationBuilder.CreateIndex(
                name: "ix_refresh_tokens_token_hash",
                table: "refresh_tokens",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_refresh_tokens_user_id",
                table: "refresh_tokens",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_staff_department_roles_department_id",
                table: "staff_department_roles",
                column: "department_id");

            migrationBuilder.CreateIndex(
                name: "ix_staff_lab_roles_lab_id",
                table: "staff_lab_roles",
                column: "lab_id");

            migrationBuilder.CreateIndex(
                name: "ix_staff_permission_overrides_set_by",
                table: "staff_permission_overrides",
                column: "set_by");

            migrationBuilder.CreateIndex(
                name: "ix_staff_users_email",
                table: "staff_users",
                column: "email",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_staff_users_google_sub",
                table: "staff_users",
                column: "google_sub",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_ledger_item",
                table: "stock_ledger",
                columns: new[] { "item_id", "seq" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_storage_locations_code",
                table: "storage_locations",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_storage_locations_lab_id",
                table: "storage_locations",
                column: "lab_id");

            migrationBuilder.CreateIndex(
                name: "ix_storage_locations_parent_id",
                table: "storage_locations",
                column: "parent_id");

            migrationBuilder.CreateIndex(
                name: "ix_holds_active",
                table: "student_holds",
                column: "student_id",
                filter: "cleared_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_student_holds_lab_id",
                table: "student_holds",
                column: "lab_id");

            migrationBuilder.CreateIndex(
                name: "ix_students_email",
                table: "students",
                column: "email",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_students_google_sub",
                table: "students",
                column: "google_sub",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_students_roll_no",
                table: "students",
                column: "roll_no",
                unique: true);

            migrationBuilder.Sql(
                """
                DO $roles$
                BEGIN
                    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'labsoft_owner') THEN
                        CREATE ROLE labsoft_owner LOGIN;
                    END IF;
                    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'labsoft_app') THEN
                        -- Runtime credentials are provisioned by operations, never embedded in migrations.
                        CREATE ROLE labsoft_app LOGIN;
                    END IF;
                END
                $roles$;

                CREATE OR REPLACE FUNCTION forbid_mutation() RETURNS trigger LANGUAGE plpgsql AS
                $$ BEGIN RAISE EXCEPTION '% is append-only', TG_TABLE_NAME; END $$;
                CREATE TRIGGER trg_ledger_ro
                    BEFORE UPDATE OR DELETE ON stock_ledger
                    FOR EACH ROW EXECUTE FUNCTION forbid_mutation();
                CREATE TRIGGER trg_admin_audit_ro
                    BEFORE UPDATE OR DELETE ON admin_audit_log
                    FOR EACH ROW EXECUTE FUNCTION forbid_mutation();

                GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO labsoft_app;
                REVOKE UPDATE, DELETE ON stock_ledger, admin_audit_log FROM labsoft_app;
                GRANT USAGE ON SCHEMA public TO labsoft_app;
                GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO labsoft_app;
                ALTER DEFAULT PRIVILEGES FOR ROLE labsoft_owner IN SCHEMA public
                    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO labsoft_app;
                ALTER DEFAULT PRIVILEGES FOR ROLE labsoft_owner IN SCHEMA public
                    GRANT USAGE, SELECT ON SEQUENCES TO labsoft_app;

                ALTER TABLE items ENABLE ROW LEVEL SECURITY;
                ALTER TABLE items FORCE ROW LEVEL SECURITY;
                CREATE POLICY lab_scope ON items
                    USING (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR lab_id = ANY (
                            string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[]
                        )
                    )
                    WITH CHECK (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR lab_id = ANY (
                            string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[]
                        )
                    );

                ALTER TABLE asset_units ENABLE ROW LEVEL SECURITY;
                ALTER TABLE asset_units FORCE ROW LEVEL SECURITY;
                CREATE POLICY lab_scope ON asset_units
                    USING (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR lab_id = ANY (
                            string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[]
                        )
                    )
                    WITH CHECK (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR lab_id = ANY (
                            string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[]
                        )
                    );

                ALTER TABLE storage_locations ENABLE ROW LEVEL SECURITY;
                ALTER TABLE storage_locations FORCE ROW LEVEL SECURITY;
                CREATE POLICY lab_scope ON storage_locations
                    USING (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR lab_id = ANY (
                            string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[]
                        )
                    )
                    WITH CHECK (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR lab_id = ANY (
                            string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[]
                        )
                    );

                ALTER TABLE issues ENABLE ROW LEVEL SECURITY;
                ALTER TABLE issues FORCE ROW LEVEL SECURITY;
                CREATE POLICY lab_scope ON issues
                    USING (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR lab_id = ANY (
                            string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[]
                        )
                    )
                    WITH CHECK (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR lab_id = ANY (
                            string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[]
                        )
                    );

                ALTER TABLE issue_lines ENABLE ROW LEVEL SECURITY;
                ALTER TABLE issue_lines FORCE ROW LEVEL SECURITY;
                CREATE POLICY lab_scope ON issue_lines
                    USING (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR lab_id = ANY (
                            string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[]
                        )
                    )
                    WITH CHECK (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR lab_id = ANY (
                            string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[]
                        )
                    );

                ALTER TABLE incidents ENABLE ROW LEVEL SECURITY;
                ALTER TABLE incidents FORCE ROW LEVEL SECURITY;
                CREATE POLICY lab_scope ON incidents
                    USING (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR lab_id = ANY (
                            string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[]
                        )
                    )
                    WITH CHECK (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR lab_id = ANY (
                            string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[]
                        )
                    );

                ALTER TABLE purchase_orders ENABLE ROW LEVEL SECURITY;
                ALTER TABLE purchase_orders FORCE ROW LEVEL SECURITY;
                CREATE POLICY lab_scope ON purchase_orders
                    USING (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR lab_id = ANY (
                            string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[]
                        )
                    )
                    WITH CHECK (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR lab_id = ANY (
                            string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[]
                        )
                    );

                ALTER TABLE stock_ledger ENABLE ROW LEVEL SECURITY;
                ALTER TABLE stock_ledger FORCE ROW LEVEL SECURITY;
                CREATE POLICY lab_scope ON stock_ledger
                    USING (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR lab_id = ANY (
                            string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[]
                        )
                    )
                    WITH CHECK (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR lab_id = ANY (
                            string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[]
                        )
                    );

                ALTER TABLE student_holds ENABLE ROW LEVEL SECURITY;
                ALTER TABLE student_holds FORCE ROW LEVEL SECURITY;
                CREATE POLICY lab_scope ON student_holds
                    USING (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR lab_id = ANY (
                            string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[]
                        )
                    )
                    WITH CHECK (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR lab_id = ANY (
                            string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[]
                        )
                    );
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DROP POLICY lab_scope ON items;
                ALTER TABLE items NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE items DISABLE ROW LEVEL SECURITY;
                DROP POLICY lab_scope ON asset_units;
                ALTER TABLE asset_units NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE asset_units DISABLE ROW LEVEL SECURITY;
                DROP POLICY lab_scope ON storage_locations;
                ALTER TABLE storage_locations NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE storage_locations DISABLE ROW LEVEL SECURITY;
                DROP POLICY lab_scope ON issues;
                ALTER TABLE issues NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE issues DISABLE ROW LEVEL SECURITY;
                DROP POLICY lab_scope ON issue_lines;
                ALTER TABLE issue_lines NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE issue_lines DISABLE ROW LEVEL SECURITY;
                DROP POLICY lab_scope ON incidents;
                ALTER TABLE incidents NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE incidents DISABLE ROW LEVEL SECURITY;
                DROP POLICY lab_scope ON purchase_orders;
                ALTER TABLE purchase_orders NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE purchase_orders DISABLE ROW LEVEL SECURITY;
                DROP POLICY lab_scope ON stock_ledger;
                ALTER TABLE stock_ledger NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE stock_ledger DISABLE ROW LEVEL SECURITY;
                DROP POLICY lab_scope ON student_holds;
                ALTER TABLE student_holds NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE student_holds DISABLE ROW LEVEL SECURITY;

                REVOKE SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public FROM labsoft_app;
                REVOKE USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public FROM labsoft_app;
                REVOKE USAGE ON SCHEMA public FROM labsoft_app;
                ALTER DEFAULT PRIVILEGES FOR ROLE labsoft_owner IN SCHEMA public
                    REVOKE SELECT, INSERT, UPDATE, DELETE ON TABLES FROM labsoft_app;
                ALTER DEFAULT PRIVILEGES FOR ROLE labsoft_owner IN SCHEMA public
                    REVOKE USAGE, SELECT ON SEQUENCES FROM labsoft_app;

                DROP TRIGGER trg_ledger_ro ON stock_ledger;
                DROP TRIGGER trg_admin_audit_ro ON admin_audit_log;
                DROP FUNCTION forbid_mutation();
                """);

            migrationBuilder.DropTable(
                name: "admin_audit_log");

            migrationBuilder.DropTable(
                name: "idempotency_records");

            migrationBuilder.DropTable(
                name: "incidents");

            migrationBuilder.DropTable(
                name: "lab_course_mappings");

            migrationBuilder.DropTable(
                name: "lab_settings");

            migrationBuilder.DropTable(
                name: "lab_transfers");

            migrationBuilder.DropTable(
                name: "notification_outbox");

            migrationBuilder.DropTable(
                name: "purchase_order_lines");

            migrationBuilder.DropTable(
                name: "refresh_tokens");

            migrationBuilder.DropTable(
                name: "staff_department_roles");

            migrationBuilder.DropTable(
                name: "staff_permission_overrides");

            migrationBuilder.DropTable(
                name: "stock_ledger");

            migrationBuilder.DropTable(
                name: "student_holds");

            migrationBuilder.DropTable(
                name: "issue_lines");

            migrationBuilder.DropTable(
                name: "purchase_orders");

            migrationBuilder.DropTable(
                name: "staff_lab_roles");

            migrationBuilder.DropTable(
                name: "asset_units");

            migrationBuilder.DropTable(
                name: "issues");

            migrationBuilder.DropTable(
                name: "items");

            migrationBuilder.DropTable(
                name: "courses");

            migrationBuilder.DropTable(
                name: "staff_users");

            migrationBuilder.DropTable(
                name: "students");

            migrationBuilder.DropTable(
                name: "storage_locations");

            migrationBuilder.DropTable(
                name: "units");

            migrationBuilder.DropTable(
                name: "labs");

            migrationBuilder.DropTable(
                name: "departments");
        }
    }
}
