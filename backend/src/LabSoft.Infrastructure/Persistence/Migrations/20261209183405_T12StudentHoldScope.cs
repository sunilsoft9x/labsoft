using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LabSoft.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T12StudentHoldScope : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DROP POLICY lab_scope ON student_holds;
                CREATE POLICY lab_scope ON student_holds
                    USING (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR student_id::text = NULLIF(current_setting('app.student_id', true), '')
                        OR (
                            lab_id IS NULL
                            AND cardinality(string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')) > 0
                        )
                        OR lab_id = ANY (
                            string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')::uuid[]
                        )
                    )
                    WITH CHECK (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR (
                            lab_id IS NULL
                            AND cardinality(string_to_array(NULLIF(current_setting('app.lab_ids', true), ''), ',')) > 0
                        )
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
                DROP POLICY lab_scope ON student_holds;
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
    }
}
