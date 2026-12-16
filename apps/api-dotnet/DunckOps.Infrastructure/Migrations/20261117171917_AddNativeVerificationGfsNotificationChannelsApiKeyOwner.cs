using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddNativeVerificationGfsNotificationChannelsApiKeyOwner : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "email_enabled",
                table: "notification_settings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "smtp_from",
                table: "notification_settings",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "smtp_host",
                table: "notification_settings",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "smtp_password",
                table: "notification_settings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "smtp_port",
                table: "notification_settings",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "smtp_to",
                table: "notification_settings",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "smtp_use_tls",
                table: "notification_settings",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "smtp_username",
                table: "notification_settings",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "webhook_enabled",
                table: "notification_settings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "webhook_secret",
                table: "notification_settings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "webhook_url",
                table: "notification_settings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "native_gfs_daily",
                table: "database_instances",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "native_gfs_monthly",
                table: "database_instances",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "native_gfs_weekly",
                table: "database_instances",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "native_verification_schedule",
                table: "database_instances",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "gfs_daily",
                table: "backup_policies",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "gfs_monthly",
                table: "backup_policies",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "gfs_weekly",
                table: "backup_policies",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "created_by_user_id",
                table: "api_keys",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_api_keys_prefix",
                table: "api_keys",
                column: "prefix",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_api_keys_prefix",
                table: "api_keys");

            migrationBuilder.DropColumn(
                name: "email_enabled",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "smtp_from",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "smtp_host",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "smtp_password",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "smtp_port",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "smtp_to",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "smtp_use_tls",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "smtp_username",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "webhook_enabled",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "webhook_secret",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "webhook_url",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "native_gfs_daily",
                table: "database_instances");

            migrationBuilder.DropColumn(
                name: "native_gfs_monthly",
                table: "database_instances");

            migrationBuilder.DropColumn(
                name: "native_gfs_weekly",
                table: "database_instances");

            migrationBuilder.DropColumn(
                name: "native_verification_schedule",
                table: "database_instances");

            migrationBuilder.DropColumn(
                name: "gfs_daily",
                table: "backup_policies");

            migrationBuilder.DropColumn(
                name: "gfs_monthly",
                table: "backup_policies");

            migrationBuilder.DropColumn(
                name: "gfs_weekly",
                table: "backup_policies");

            migrationBuilder.DropColumn(
                name: "created_by_user_id",
                table: "api_keys");
        }
    }
}
