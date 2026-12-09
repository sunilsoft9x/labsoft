using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LabSoft.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T10PermissionsFallback : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "absent_until",
                table: "staff_lab_roles",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_fallback",
                table: "issues",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "absent_until",
                table: "staff_lab_roles");

            migrationBuilder.DropColumn(
                name: "is_fallback",
                table: "issues");
        }
    }
}
