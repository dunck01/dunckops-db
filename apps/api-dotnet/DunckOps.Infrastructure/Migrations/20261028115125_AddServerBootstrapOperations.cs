using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddServerBootstrapOperations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "server_bootstrap_operations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    server_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_key_secret_id = table.Column<Guid>(type: "uuid", nullable: false),
                    host = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    ssh_port = table.Column<int>(type: "integer", nullable: false),
                    expected_fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    attempt_id = table.Column<Guid>(type: "uuid", nullable: true),
                    attempt_started_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    completed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_server_bootstrap_operations", x => x.id);
                    table.CheckConstraint("ck_server_bootstrap_state", "state IN ('Reserved', 'Executing', 'Verifying', 'OutcomeUnknown', 'ReconciliationRequired', 'Completed')");
                    table.ForeignKey(
                        name: "FK_server_bootstrap_operations_secrets_service_key_secret_id",
                        column: x => x.service_key_secret_id,
                        principalTable: "secrets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_server_bootstrap_operations_servers_company_id_server_id",
                        columns: x => new { x.company_id, x.server_id },
                        principalTable: "servers",
                        principalColumns: new[] { "company_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_server_bootstrap_operations_company_id_server_id",
                table: "server_bootstrap_operations",
                columns: new[] { "company_id", "server_id" },
                unique: true,
                filter: "state <> 'Completed'");

            migrationBuilder.CreateIndex(
                name: "IX_server_bootstrap_operations_service_key_secret_id",
                table: "server_bootstrap_operations",
                column: "service_key_secret_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "server_bootstrap_operations");
        }
    }
}
