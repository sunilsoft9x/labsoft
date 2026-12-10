using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LabSoft.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261210150000_T30aFastTextSearch")]
public partial class T30aFastTextSearch : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE EXTENSION IF NOT EXISTS pg_trgm;
            CREATE INDEX ix_students_full_name_trgm
                ON students USING gin (full_name gin_trgm_ops);
            CREATE INDEX ix_items_name_trgm
                ON items USING gin (name gin_trgm_ops);
            CREATE INDEX ix_items_sku_trgm
                ON items USING gin (sku gin_trgm_ops);
            CREATE INDEX ix_students_roll_no_pattern
                ON students (roll_no text_pattern_ops);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP INDEX IF EXISTS ix_students_full_name_trgm;
            DROP INDEX IF EXISTS ix_items_name_trgm;
            DROP INDEX IF EXISTS ix_items_sku_trgm;
            DROP INDEX IF EXISTS ix_students_roll_no_pattern;
            """);
    }
}
