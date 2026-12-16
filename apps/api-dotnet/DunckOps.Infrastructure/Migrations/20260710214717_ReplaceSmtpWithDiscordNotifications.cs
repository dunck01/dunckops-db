using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ReplaceSmtpWithDiscordNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "email_from",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "email_smtp_host",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "email_smtp_password",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "email_smtp_port",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "email_smtp_user",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "email_to",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "email_enabled",
                table: "notification_settings");

            migrationBuilder.AddColumn<bool>(
                name: "discord_enabled",
                table: "notification_settings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "discord_webhook_url",
                table: "notification_settings",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "discord_webhook_url",
                table: "notification_settings");

            migrationBuilder.DropColumn(
                name: "discord_enabled",
                table: "notification_settings");

            migrationBuilder.AddColumn<bool>(
                name: "email_enabled",
                table: "notification_settings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "email_to",
                table: "notification_settings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "email_from",
                table: "notification_settings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "email_smtp_host",
                table: "notification_settings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "email_smtp_password",
                table: "notification_settings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "email_smtp_port",
                table: "notification_settings",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "email_smtp_user",
                table: "notification_settings",
                type: "text",
                nullable: true);
        }
    }
}
