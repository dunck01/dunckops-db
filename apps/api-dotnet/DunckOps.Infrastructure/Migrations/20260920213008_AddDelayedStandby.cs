using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDelayedStandby : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "apply_delay_seconds",
                table: "database_instances",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "replay_paused",
                table: "database_instances",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "replay_paused_at",
                table: "database_instances",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "apply_delay_seconds",
                table: "database_instances");

            migrationBuilder.DropColumn(
                name: "replay_paused",
                table: "database_instances");

            migrationBuilder.DropColumn(
                name: "replay_paused_at",
                table: "database_instances");
        }
    }
}
