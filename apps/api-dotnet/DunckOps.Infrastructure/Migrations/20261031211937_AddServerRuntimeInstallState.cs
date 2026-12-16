using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddServerRuntimeInstallState : Migration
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
                sql: "state IN ('reserved', 'dispatching', 'runtime_installing', 'ledger_ready', 'credential_dispatching', 'credential_staged', 'agent_launching', 'agent_launched', 'verified', 'reconciliation_required')");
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
                sql: "state IN ('reserved', 'dispatching', 'ledger_ready', 'credential_dispatching', 'credential_staged', 'agent_launching', 'agent_launched', 'verified', 'reconciliation_required')");
        }
    }
}
