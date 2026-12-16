using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddServerAgentPreparationAttempts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "AK_server_agent_bindings_company_id_server_id_id",
                table: "server_agent_bindings",
                columns: new[] { "company_id", "server_id", "id" });

            migrationBuilder.CreateTable(
                name: "server_agent_preparation_attempts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    server_id = table.Column<Guid>(type: "uuid", nullable: false),
                    binding_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ssh_key_secret_id = table.Column<Guid>(type: "uuid", nullable: false),
                    host = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    ssh_port = table.Column<int>(type: "integer", nullable: false),
                    ssh_user = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    expected_fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    dispatch_started_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_server_agent_preparation_attempts", x => x.id);
                    table.CheckConstraint("ck_server_agent_preparation_dispatch", "(state = 'reserved' AND dispatch_started_at_utc IS NULL) OR (state <> 'reserved' AND dispatch_started_at_utc IS NOT NULL)");
                    table.CheckConstraint("ck_server_agent_preparation_revision", "revision >= 0 AND ssh_port BETWEEN 1 AND 65535");
                    table.CheckConstraint("ck_server_agent_preparation_state", "state IN ('reserved', 'dispatching', 'reconciliation_required')");
                    table.ForeignKey(
                        name: "FK_server_agent_preparation_attempts_secrets_ssh_key_secret_id",
                        column: x => x.ssh_key_secret_id,
                        principalTable: "secrets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_server_agent_preparation_attempts_server_agent_bindings_com~",
                        columns: x => new { x.company_id, x.server_id, x.binding_id },
                        principalTable: "server_agent_bindings",
                        principalColumns: new[] { "company_id", "server_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_server_agent_preparation_attempts_users_requested_by_user_id",
                        column: x => x.requested_by_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_server_agent_preparation_attempts_binding_id",
                table: "server_agent_preparation_attempts",
                column: "binding_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_server_agent_preparation_attempts_company_id_server_id_bind~",
                table: "server_agent_preparation_attempts",
                columns: new[] { "company_id", "server_id", "binding_id" });

            migrationBuilder.CreateIndex(
                name: "IX_server_agent_preparation_attempts_requested_by_user_id",
                table: "server_agent_preparation_attempts",
                column: "requested_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_server_agent_preparation_attempts_ssh_key_secret_id",
                table: "server_agent_preparation_attempts",
                column: "ssh_key_secret_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "server_agent_preparation_attempts");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_server_agent_bindings_company_id_server_id_id",
                table: "server_agent_bindings");
        }
    }
}
