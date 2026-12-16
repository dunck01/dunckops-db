using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddVerifiedAgentTransport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "transport_revision",
                table: "server_agent_bindings",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "verified_transport_host",
                table: "server_agent_bindings",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "verified_transport_port",
                table: "server_agent_bindings",
                type: "integer",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_server_agent_transport",
                table: "server_agent_bindings",
                sql: "(verified_transport_host IS NULL AND verified_transport_port IS NULL AND transport_revision = 0) OR (verified_transport_host IS NOT NULL AND verified_transport_port IS NOT NULL AND verified_transport_port BETWEEN 1 AND 65535 AND transport_revision > 0)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_server_agent_transport",
                table: "server_agent_bindings");

            migrationBuilder.DropColumn(
                name: "transport_revision",
                table: "server_agent_bindings");

            migrationBuilder.DropColumn(
                name: "verified_transport_host",
                table: "server_agent_bindings");

            migrationBuilder.DropColumn(
                name: "verified_transport_port",
                table: "server_agent_bindings");
        }
    }
}
