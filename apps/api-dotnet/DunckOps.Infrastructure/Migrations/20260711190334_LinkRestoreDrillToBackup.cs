using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class LinkRestoreDrillToBackup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "source_backup_id",
                table: "restore_jobs",
                type: "uuid",
                nullable: true);

            // Existing full backups were marked as verified immediately after creation.
            // Queue their latest instance per database for a real restore drill.
            migrationBuilder.Sql("""
                UPDATE backups
                SET "IsVerified" = FALSE, "VerifiedAt" = NULL
                WHERE type = 0 AND status = 2;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "source_backup_id",
                table: "restore_jobs");
        }
    }
}
