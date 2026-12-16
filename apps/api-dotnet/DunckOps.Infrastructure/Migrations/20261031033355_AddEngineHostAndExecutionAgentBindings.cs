using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddEngineHostAndExecutionAgentBindings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_engine_hosts_CompanyId_ServerId",
                table: "engine_hosts");

            migrationBuilder.AddColumn<Guid>(
                name: "AgentInstanceId",
                table: "engine_operation_executions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "BindingRevision",
                table: "engine_operation_executions",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ServerAgentBindingId",
                table: "engine_operation_executions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ServerId",
                table: "engine_operation_executions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ServerAgentBindingId",
                table: "engine_hosts",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_engine_operation_executions_CompanyId_ServerId_ServerAgentB~",
                table: "engine_operation_executions",
                columns: new[] { "CompanyId", "ServerId", "ServerAgentBindingId" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_engine_execution_agent_binding",
                table: "engine_operation_executions",
                sql: "(\"ServerId\" IS NULL AND \"ServerAgentBindingId\" IS NULL AND \"AgentInstanceId\" IS NULL AND \"BindingRevision\" IS NULL) OR (\"ServerId\" IS NOT NULL AND \"ServerAgentBindingId\" IS NOT NULL AND \"AgentInstanceId\" IS NOT NULL AND \"BindingRevision\" >= 1)");

            migrationBuilder.CreateIndex(
                name: "IX_engine_hosts_CompanyId_ServerAgentBindingId",
                table: "engine_hosts",
                columns: new[] { "CompanyId", "ServerAgentBindingId" },
                unique: true,
                filter: "\"ServerAgentBindingId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_engine_hosts_CompanyId_ServerId_ServerAgentBindingId",
                table: "engine_hosts",
                columns: new[] { "CompanyId", "ServerId", "ServerAgentBindingId" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_engine_host_agent_binding",
                table: "engine_hosts",
                sql: "\"ServerAgentBindingId\" IS NULL OR \"ServerId\" IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_engine_hosts_server_agent_bindings_CompanyId_ServerId_Serve~",
                table: "engine_hosts",
                columns: new[] { "CompanyId", "ServerId", "ServerAgentBindingId" },
                principalTable: "server_agent_bindings",
                principalColumns: new[] { "company_id", "server_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_engine_operation_executions_server_agent_bindings_CompanyId~",
                table: "engine_operation_executions",
                columns: new[] { "CompanyId", "ServerId", "ServerAgentBindingId" },
                principalTable: "server_agent_bindings",
                principalColumns: new[] { "company_id", "server_id", "id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_engine_hosts_server_agent_bindings_CompanyId_ServerId_Serve~",
                table: "engine_hosts");

            migrationBuilder.DropForeignKey(
                name: "FK_engine_operation_executions_server_agent_bindings_CompanyId~",
                table: "engine_operation_executions");

            migrationBuilder.DropIndex(
                name: "IX_engine_operation_executions_CompanyId_ServerId_ServerAgentB~",
                table: "engine_operation_executions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_engine_execution_agent_binding",
                table: "engine_operation_executions");

            migrationBuilder.DropIndex(
                name: "IX_engine_hosts_CompanyId_ServerAgentBindingId",
                table: "engine_hosts");

            migrationBuilder.DropIndex(
                name: "IX_engine_hosts_CompanyId_ServerId_ServerAgentBindingId",
                table: "engine_hosts");

            migrationBuilder.DropCheckConstraint(
                name: "ck_engine_host_agent_binding",
                table: "engine_hosts");

            migrationBuilder.DropColumn(
                name: "AgentInstanceId",
                table: "engine_operation_executions");

            migrationBuilder.DropColumn(
                name: "BindingRevision",
                table: "engine_operation_executions");

            migrationBuilder.DropColumn(
                name: "ServerAgentBindingId",
                table: "engine_operation_executions");

            migrationBuilder.DropColumn(
                name: "ServerId",
                table: "engine_operation_executions");

            migrationBuilder.DropColumn(
                name: "ServerAgentBindingId",
                table: "engine_hosts");

            migrationBuilder.CreateIndex(
                name: "IX_engine_hosts_CompanyId_ServerId",
                table: "engine_hosts",
                columns: new[] { "CompanyId", "ServerId" });
        }
    }
}
