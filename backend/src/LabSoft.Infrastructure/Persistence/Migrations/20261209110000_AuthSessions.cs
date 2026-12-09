using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace LabSoft.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261209110000_AuthSessions")]
public sealed class AuthSessions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE auth_sessions (
                session_key text PRIMARY KEY,
                ticket bytea NOT NULL,
                expires_at timestamptz NOT NULL
            );
            GRANT SELECT, INSERT, UPDATE, DELETE ON auth_sessions TO labsoft_app;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE auth_sessions;");
}
