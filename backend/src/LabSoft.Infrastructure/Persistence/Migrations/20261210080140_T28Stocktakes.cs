using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LabSoft.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T28Stocktakes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "stocktakes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuidv7()"),
                    lab_id = table.Column<Guid>(type: "uuid", nullable: false),
                    location_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false, defaultValue: "Draft"),
                    counted_by = table.Column<Guid>(type: "uuid", nullable: false),
                    counted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    applied_by = table.Column<Guid>(type: "uuid", nullable: true),
                    applied_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: true),
                    notes = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stocktakes", x => x.id);
                    table.CheckConstraint("ck_stocktakes_status", "status IN ('Draft','Applied','Cancelled')");
                    table.ForeignKey(
                        name: "fk_stocktakes_labs_lab_id",
                        column: x => x.lab_id,
                        principalTable: "labs",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_stocktakes_staff_users_applied_by",
                        column: x => x.applied_by,
                        principalTable: "staff_users",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_stocktakes_staff_users_counted_by",
                        column: x => x.counted_by,
                        principalTable: "staff_users",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_stocktakes_storage_locations_location_id",
                        column: x => x.location_id,
                        principalTable: "storage_locations",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "stocktake_lines",
                columns: table => new
                {
                    stocktake_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    counted_qty = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: false),
                    expected_available = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: false),
                    snapshot_sequence = table.Column<long>(type: "bigint", nullable: false),
                    counted_asset_unit_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false, defaultValueSql: "'{}'::uuid[]"),
                    expected_asset_unit_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false, defaultValueSql: "'{}'::uuid[]")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stocktake_lines", x => new { x.stocktake_id, x.item_id });
                    table.CheckConstraint("ck_stocktake_lines_counted_qty", "counted_qty >= 0");
                    table.ForeignKey(
                        name: "fk_stocktake_lines_items_item_id",
                        column: x => x.item_id,
                        principalTable: "items",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_stocktake_lines_stocktakes_stocktake_id",
                        column: x => x.stocktake_id,
                        principalTable: "stocktakes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_stocktake_lines_item_id",
                table: "stocktake_lines",
                column: "item_id");

            migrationBuilder.CreateIndex(
                name: "ix_stocktakes_applied_by",
                table: "stocktakes",
                column: "applied_by");

            migrationBuilder.CreateIndex(
                name: "ix_stocktakes_counted_by",
                table: "stocktakes",
                column: "counted_by");

            migrationBuilder.CreateIndex(
                name: "ix_stocktakes_lab_id",
                table: "stocktakes",
                column: "lab_id");

            migrationBuilder.CreateIndex(
                name: "ix_stocktakes_location_id",
                table: "stocktakes",
                column: "location_id");

            migrationBuilder.Sql("""
                GRANT SELECT, INSERT, UPDATE, DELETE ON stocktakes, stocktake_lines TO labsoft_app;

                ALTER TABLE stocktakes ENABLE ROW LEVEL SECURITY;
                ALTER TABLE stocktakes FORCE ROW LEVEL SECURITY;
                CREATE POLICY lab_scope ON stocktakes
                    USING (current_setting('app.bypass_rls', true) = 'on'
                        OR lab_id = ANY (string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[]))
                    WITH CHECK (current_setting('app.bypass_rls', true) = 'on'
                        OR lab_id = ANY (string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[]));

                ALTER TABLE stocktake_lines ENABLE ROW LEVEL SECURITY;
                ALTER TABLE stocktake_lines FORCE ROW LEVEL SECURITY;
                CREATE POLICY lab_scope ON stocktake_lines
                    USING (current_setting('app.bypass_rls', true) = 'on'
                        OR EXISTS (
                            SELECT 1 FROM stocktakes s
                            WHERE s.id = stocktake_lines.stocktake_id
                              AND s.lab_id = ANY (string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[])
                        ))
                    WITH CHECK (current_setting('app.bypass_rls', true) = 'on'
                        OR EXISTS (
                            SELECT 1 FROM stocktakes s
                            WHERE s.id = stocktake_lines.stocktake_id
                              AND s.lab_id = ANY (string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[])
                        ));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP POLICY lab_scope ON stocktake_lines;
                DROP POLICY lab_scope ON stocktakes;
                """);
            migrationBuilder.DropTable(
                name: "stocktake_lines");

            migrationBuilder.DropTable(
                name: "stocktakes");
        }
    }
}
