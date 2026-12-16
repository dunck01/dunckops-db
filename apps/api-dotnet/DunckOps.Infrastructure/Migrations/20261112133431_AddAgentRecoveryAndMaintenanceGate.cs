using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAgentRecoveryAndMaintenanceGate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_server_agent_workflow_kind",
                table: "server_agent_workflows");

            migrationBuilder.AddColumn<bool>(
                name: "maintenance_gate_required",
                table: "server_agent_workflows",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "server_access_recovery_receipts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    server_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    package_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    guarded_revision = table.Column<long>(type: "bigint", nullable: true),
                    previous_owner_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_server_access_recovery_receipts", x => x.id);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_server_agent_workflow_kind",
                table: "server_agent_workflows",
                sql: "kind IN ('configure','suspend','resume','revoke','rotate_ssh','rotate_agent','update','rollback','uninstall')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "server_access_recovery_receipts");

            migrationBuilder.DropCheckConstraint(
                name: "ck_server_agent_workflow_kind",
                table: "server_agent_workflows");

            migrationBuilder.DropColumn(
                name: "maintenance_gate_required",
                table: "server_agent_workflows");

            migrationBuilder.AddCheckConstraint(
                name: "ck_server_agent_workflow_kind",
                table: "server_agent_workflows",
                sql: "kind IN ('configure','suspend','resume','revoke','rotate_ssh','rotate_agent','update','uninstall')");
        }
    }
}
