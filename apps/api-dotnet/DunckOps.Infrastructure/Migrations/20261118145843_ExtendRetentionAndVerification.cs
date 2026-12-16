using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ExtendRetentionAndVerification : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "mattermost_enabled",
                table: "notification_settings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "mattermost_url",
                table: "notification_settings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "native_gfs_hourly",
                table: "database_instances",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "native_gfs_yearly",
                table: "database_instances",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "native_max_backup_mib",
                table: "database_instances",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "native_schedule_changed_at_utc",
                table: "database_instances",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "native_verification_cron",
                table: "database_instances",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "gfs_hourly",
                table: "backup_policies",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "gfs_yearly",
                table: "backup_policies",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "max_backup_mib",
                table: "backup_policies",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "message_en",
                table: "alerts",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "mattermost_enabled",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "mattermost_url",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "native_gfs_hourly",
                table: "database_instances");

            migrationBuilder.DropColumn(
                name: "native_gfs_yearly",
                table: "database_instances");

            migrationBuilder.DropColumn(
                name: "native_max_backup_mib",
                table: "database_instances");

            migrationBuilder.DropColumn(
                name: "native_schedule_changed_at_utc",
                table: "database_instances");

            migrationBuilder.DropColumn(
                name: "native_verification_cron",
                table: "database_instances");

            migrationBuilder.DropColumn(
                name: "gfs_hourly",
                table: "backup_policies");

            migrationBuilder.DropColumn(
                name: "gfs_yearly",
                table: "backup_policies");

            migrationBuilder.DropColumn(
                name: "max_backup_mib",
                table: "backup_policies");

            migrationBuilder.DropColumn(
                name: "message_en",
                table: "alerts");
        }
    }
}
