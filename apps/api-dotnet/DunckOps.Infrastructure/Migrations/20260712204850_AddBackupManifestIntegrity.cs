using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddBackupManifestIntegrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "artifact_count",
                table: "backups",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "integrity_error",
                table: "backups",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "integrity_verified_at",
                table: "backups",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "manifest_sha256",
                table: "backups",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "artifact_count",
                table: "backups");

            migrationBuilder.DropColumn(
                name: "integrity_error",
                table: "backups");

            migrationBuilder.DropColumn(
                name: "integrity_verified_at",
                table: "backups");

            migrationBuilder.DropColumn(
                name: "manifest_sha256",
                table: "backups");
        }
    }
}
