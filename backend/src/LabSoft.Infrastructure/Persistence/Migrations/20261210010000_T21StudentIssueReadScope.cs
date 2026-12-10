using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LabSoft.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T21StudentIssueReadScope : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                CREATE POLICY student_read_own ON issues
                    FOR SELECT
                    USING (
                        student_id::text = NULLIF(current_setting('app.student_id', true), '')
                    );

                CREATE POLICY student_read_own ON issue_lines
                    FOR SELECT
                    USING (
                        EXISTS (
                            SELECT 1
                            FROM issues i
                            WHERE i.id = issue_lines.issue_id
                              AND i.student_id::text = NULLIF(current_setting('app.student_id', true), '')
                        )
                    );

                CREATE POLICY student_read_own ON items
                    FOR SELECT
                    USING (
                        EXISTS (
                            SELECT 1
                            FROM issue_lines il
                            JOIN issues i ON i.id = il.issue_id
                            WHERE il.item_id = items.id
                              AND i.student_id::text = NULLIF(current_setting('app.student_id', true), '')
                        )
                    );

                CREATE POLICY student_read_own ON asset_units
                    FOR SELECT
                    USING (
                        EXISTS (
                            SELECT 1
                            FROM issue_lines il
                            JOIN issues i ON i.id = il.issue_id
                            WHERE il.asset_unit_id = asset_units.id
                              AND i.student_id::text = NULLIF(current_setting('app.student_id', true), '')
                        )
                    );
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DROP POLICY student_read_own ON asset_units;
                DROP POLICY student_read_own ON items;
                DROP POLICY student_read_own ON issue_lines;
                DROP POLICY student_read_own ON issues;
                """);
        }
    }
}
