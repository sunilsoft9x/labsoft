using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LabSoft.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T35BackupStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "backup_destination_status",
                columns: table => new
                {
                    destination = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    last_attempt_ok = table.Column<bool>(type: "boolean", nullable: false),
                    last_attempt_size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    last_attempt_error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    last_attempt_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    last_success_file_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    last_success_size_bytes = table.Column<long>(type: "bigint", nullable: true),
                    last_success_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_backup_destination_status", x => x.destination);
                    table.CheckConstraint("ck_backup_destination_status_attempt_size", "last_attempt_size_bytes >= 0");
                    table.CheckConstraint("ck_backup_destination_status_destination", "destination ~ '^[a-z0-9][a-z0-9_-]{0,62}$'");
                    table.CheckConstraint("ck_backup_destination_status_error", "last_attempt_ok OR last_attempt_error IS NOT NULL");
                    table.CheckConstraint("ck_backup_destination_status_success_fields", "(last_success_at IS NULL) = (last_success_file_name IS NULL AND last_success_size_bytes IS NULL)");
                    table.CheckConstraint("ck_backup_destination_status_success_size", "last_success_size_bytes IS NULL OR last_success_size_bytes >= 0");
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "backup_destination_status");
        }
    }
}
