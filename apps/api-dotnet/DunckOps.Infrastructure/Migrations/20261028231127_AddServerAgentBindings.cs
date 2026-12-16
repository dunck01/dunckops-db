using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddServerAgentBindings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "server_agent_credentials",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    encrypted_value = table.Column<string>(type: "text", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_server_agent_credentials", x => x.id);
                    table.UniqueConstraint("AK_server_agent_credentials_company_id_id", x => new { x.company_id, x.id });
                    table.ForeignKey(
                        name: "FK_server_agent_credentials_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "server_agent_bindings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    server_id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent_instance_id = table.Column<Guid>(type: "uuid", nullable: false),
                    credential_id = table.Column<Guid>(type: "uuid", nullable: false),
                    state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_server_agent_bindings", x => x.id);
                    table.CheckConstraint("ck_server_agent_binding_ids", "agent_instance_id <> '00000000-0000-0000-0000-000000000000' AND revision >= 0");
                    table.CheckConstraint("ck_server_agent_binding_state", "state IN ('pending', 'active', 'reconciliation_required', 'revoked')");
                    table.ForeignKey(
                        name: "FK_server_agent_bindings_server_agent_credentials_company_id_c~",
                        columns: x => new { x.company_id, x.credential_id },
                        principalTable: "server_agent_credentials",
                        principalColumns: new[] { "company_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_server_agent_bindings_servers_company_id_server_id",
                        columns: x => new { x.company_id, x.server_id },
                        principalTable: "servers",
                        principalColumns: new[] { "company_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_server_agent_bindings_agent_instance_id",
                table: "server_agent_bindings",
                column: "agent_instance_id",
                unique: true,
                filter: "state <> 'revoked'");

            migrationBuilder.CreateIndex(
                name: "IX_server_agent_bindings_company_id_credential_id",
                table: "server_agent_bindings",
                columns: new[] { "company_id", "credential_id" });

            migrationBuilder.CreateIndex(
                name: "IX_server_agent_bindings_company_id_server_id",
                table: "server_agent_bindings",
                columns: new[] { "company_id", "server_id" },
                unique: true,
                filter: "state <> 'revoked'");

            migrationBuilder.CreateIndex(
                name: "IX_server_agent_bindings_credential_id",
                table: "server_agent_bindings",
                column: "credential_id",
                unique: true,
                filter: "state <> 'revoked'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "server_agent_bindings");

            migrationBuilder.DropTable(
                name: "server_agent_credentials");
        }
    }
}
