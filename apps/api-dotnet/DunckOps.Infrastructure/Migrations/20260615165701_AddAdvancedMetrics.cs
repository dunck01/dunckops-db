using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAdvancedMetrics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "CacheHitRatio",
                table: "metric_snapshots",
                type: "double precision",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<int>(
                name: "Deadlocks",
                table: "metric_snapshots",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "IdleInTxCount",
                table: "metric_snapshots",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "LongRunningTxCount",
                table: "metric_snapshots",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "TempFilesBytes",
                table: "metric_snapshots",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CacheHitRatio",
                table: "metric_snapshots");

            migrationBuilder.DropColumn(
                name: "Deadlocks",
                table: "metric_snapshots");

            migrationBuilder.DropColumn(
                name: "IdleInTxCount",
                table: "metric_snapshots");

            migrationBuilder.DropColumn(
                name: "LongRunningTxCount",
                table: "metric_snapshots");

            migrationBuilder.DropColumn(
                name: "TempFilesBytes",
                table: "metric_snapshots");
        }
    }
}
