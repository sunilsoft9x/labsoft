using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LabSoft.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T30ReportExports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "report_export_jobs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuidv7()"),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    report_type = table.Column<string>(type: "text", nullable: false),
                    format = table.Column<string>(type: "text", nullable: false),
                    filters_json = table.Column<string>(type: "jsonb", nullable: false),
                    lab_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    cost_lab_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    completed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    file_contents = table.Column<byte[]>(type: "bytea", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_report_export_jobs", x => x.id);
                    table.CheckConstraint("ck_report_export_jobs_status", "status IN ('Pending','Completed','Failed')");
                    table.ForeignKey(
                        name: "fk_report_export_jobs_staff_users_owner_id",
                        column: x => x.owner_id,
                        principalTable: "staff_users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateIndex(
                name: "ix_report_export_jobs_owner_id",
                table: "report_export_jobs",
                column: "owner_id");

            migrationBuilder.Sql("""
                GRANT SELECT, INSERT, UPDATE, DELETE ON report_export_jobs TO labsoft_app;
                ALTER TABLE report_export_jobs ENABLE ROW LEVEL SECURITY;
                ALTER TABLE report_export_jobs FORCE ROW LEVEL SECURITY;
                CREATE POLICY export_owner ON report_export_jobs
                    USING (current_setting('app.bypass_rls', true) = 'on'
                        OR owner_id = NULLIF(current_setting('app.user_id', true), '')::uuid)
                    WITH CHECK (current_setting('app.bypass_rls', true) = 'on'
                        OR owner_id = NULLIF(current_setting('app.user_id', true), '')::uuid);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "report_export_jobs");
        }
    }
}
