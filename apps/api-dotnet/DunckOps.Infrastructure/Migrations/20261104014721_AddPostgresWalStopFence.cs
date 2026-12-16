using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPostgresWalStopFence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_remote_postgres_protection_CompanyId_ProvisionId",
                table: "remote_postgres_protection");

            migrationBuilder.DropCheckConstraint(
                name: "ck_remote_pg_protection_state",
                table: "remote_postgres_protection");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_protection_CompanyId_ProvisionId",
                table: "remote_postgres_protection",
                columns: new[] { "CompanyId", "ProvisionId" },
                unique: true,
                filter: "\"State\" <> 'stopped'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_remote_pg_protection_state",
                table: "remote_postgres_protection",
                sql: "\"State\" IN ('queued','dispatching','collecting','stop_requested','stopped','reconciliation_required','verification_required')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_remote_postgres_protection_CompanyId_ProvisionId",
                table: "remote_postgres_protection");

            migrationBuilder.DropCheckConstraint(
                name: "ck_remote_pg_protection_state",
                table: "remote_postgres_protection");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_protection_CompanyId_ProvisionId",
                table: "remote_postgres_protection",
                columns: new[] { "CompanyId", "ProvisionId" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_remote_pg_protection_state",
                table: "remote_postgres_protection",
                sql: "\"State\" IN ('queued','dispatching','collecting','stopped','reconciliation_required','verification_required')");
        }
    }
}
