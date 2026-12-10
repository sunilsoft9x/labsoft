using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LabSoft.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T22RequestEditors : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "duration_days", table: "issues", type: "integer", nullable: true);
            migrationBuilder.AddColumn<Guid[]>(
                name: "request_editor_ids", table: "issues", type: "uuid[]", nullable: false,
                defaultValueSql: "'{}'::uuid[]");
            migrationBuilder.CreateTable(
                name: "issue_request_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuidv7()"),
                    issue_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lab_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    qty_requested = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_issue_request_lines", x => x.id);
                    table.CheckConstraint("ck_issue_request_lines_qty", "qty_requested > 0");
                    table.ForeignKey("fk_issue_request_lines_issues_issue_id", x => x.issue_id, "issues", "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey("fk_issue_request_lines_items_item_id", x => x.item_id, "items", "id");
                    table.ForeignKey("fk_issue_request_lines_labs_lab_id", x => x.lab_id, "labs", "id");
                });
            migrationBuilder.CreateIndex("ix_issue_request_lines_item_id", "issue_request_lines", "item_id");
            migrationBuilder.CreateIndex("ix_issue_request_lines_lab_id", "issue_request_lines", "lab_id");
            migrationBuilder.CreateIndex("uq_request_item", "issue_request_lines", new[] { "issue_id", "item_id" }, unique: true);
            migrationBuilder.Sql("""
                GRANT SELECT, INSERT, UPDATE, DELETE ON issue_request_lines TO labsoft_app;
                ALTER TABLE issue_request_lines ENABLE ROW LEVEL SECURITY;
                ALTER TABLE issue_request_lines FORCE ROW LEVEL SECURITY;
                CREATE POLICY lab_scope ON issue_request_lines
                    USING (current_setting('app.bypass_rls', true) = 'on'
                        OR lab_id = ANY (string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[]))
                    WITH CHECK (current_setting('app.bypass_rls', true) = 'on'
                        OR lab_id = ANY (string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[]));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "issue_request_lines");
            migrationBuilder.DropColumn(name: "duration_days", table: "issues");
            migrationBuilder.DropColumn(name: "request_editor_ids", table: "issues");
        }
    }
}
