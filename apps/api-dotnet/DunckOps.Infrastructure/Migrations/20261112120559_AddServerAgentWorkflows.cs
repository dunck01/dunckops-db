using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddServerAgentWorkflows : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "suspension_operation_id",
                table: "server_agent_bindings",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "server_agent_workflows",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    server_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    plan_json = table.Column<string>(type: "character varying(16384)", maxLength: 16384, nullable: false),
                    plan_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    step = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    expires_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    holds_slot = table.Column<bool>(type: "boolean", nullable: false),
                    candidate_encrypted_value = table.Column<string>(type: "text", nullable: true),
                    previous_encrypted_value = table.Column<string>(type: "text", nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_server_agent_workflows", x => x.id);
                    table.CheckConstraint("ck_server_agent_workflow_kind", "kind IN ('configure','suspend','resume','revoke','rotate_ssh','rotate_agent','update','uninstall')");
                    table.CheckConstraint("ck_server_agent_workflow_slot", "holds_slot = (state IN ('planned','running','uncertain'))");
                    table.CheckConstraint("ck_server_agent_workflow_state", "state IN ('planned','running','uncertain','completed','paused','cancelled')");
                    table.ForeignKey(
                        name: "FK_server_agent_workflows_servers_company_id_server_id",
                        columns: x => new { x.company_id, x.server_id },
                        principalTable: "servers",
                        principalColumns: new[] { "company_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "server_connection_observations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    server_id = table.Column<Guid>(type: "uuid", nullable: false),
                    snapshot_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    layer = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    valid_until_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_server_connection_observations", x => x.id);
                    table.ForeignKey(
                        name: "FK_server_connection_observations_servers_company_id_server_id",
                        columns: x => new { x.company_id, x.server_id },
                        principalTable: "servers",
                        principalColumns: new[] { "company_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_server_agent_workflows_company_id_server_id",
                table: "server_agent_workflows",
                columns: new[] { "company_id", "server_id" },
                unique: true,
                filter: "holds_slot");

            migrationBuilder.CreateIndex(
                name: "IX_server_connection_observations_company_id_server_id_created~",
                table: "server_connection_observations",
                columns: new[] { "company_id", "server_id", "created_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "server_agent_workflows");

            migrationBuilder.DropTable(
                name: "server_connection_observations");

            migrationBuilder.DropColumn(
                name: "suspension_operation_id",
                table: "server_agent_bindings");
        }
    }
}
