using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AllowDeletingEngineSourceState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_engine_source_state",
                table: "engine_sources");

            migrationBuilder.AddCheckConstraint(
                name: "ck_engine_source_state",
                table: "engine_sources",
                sql: "\"State\" IN ('active','reserved','reconciliation_required','released','deleting')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_engine_source_state",
                table: "engine_sources");

            migrationBuilder.AddCheckConstraint(
                name: "ck_engine_source_state",
                table: "engine_sources",
                sql: "\"State\" IN ('active','reserved','reconciliation_required','released')");
        }
    }
}
