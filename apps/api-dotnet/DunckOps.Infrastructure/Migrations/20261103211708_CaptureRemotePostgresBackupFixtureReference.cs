using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CaptureRemotePostgresBackupFixtureReference : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "FixtureCapturedAtUtc",
                table: "remote_postgres_backups",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FixtureChecksumMd5",
                table: "remote_postgres_backups",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FixtureRowCount",
                table: "remote_postgres_backups",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FixtureCapturedAtUtc",
                table: "remote_postgres_backups");

            migrationBuilder.DropColumn(
                name: "FixtureChecksumMd5",
                table: "remote_postgres_backups");

            migrationBuilder.DropColumn(
                name: "FixtureRowCount",
                table: "remote_postgres_backups");
        }
    }
}
