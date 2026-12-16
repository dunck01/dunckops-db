using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAgentLedgerReadyState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_server_agent_preparation_state",
                table: "server_agent_preparation_attempts");

            migrationBuilder.AddCheckConstraint(
                name: "ck_server_agent_preparation_state",
                table: "server_agent_preparation_attempts",
                sql: "state IN ('reserved', 'dispatching', 'ledger_ready', 'reconciliation_required')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_server_agent_preparation_state",
                table: "server_agent_preparation_attempts");

            migrationBuilder.AddCheckConstraint(
                name: "ck_server_agent_preparation_state",
                table: "server_agent_preparation_attempts",
                sql: "state IN ('reserved', 'dispatching', 'reconciliation_required')");
        }
    }
}
