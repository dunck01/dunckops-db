using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RequireExecutionBindingRevision : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_engine_execution_agent_binding",
                table: "engine_operation_executions");

            migrationBuilder.AddCheckConstraint(
                name: "ck_engine_execution_agent_binding",
                table: "engine_operation_executions",
                sql: "(\"ServerId\" IS NULL AND \"ServerAgentBindingId\" IS NULL AND \"AgentInstanceId\" IS NULL AND \"BindingRevision\" IS NULL) OR (\"ServerId\" IS NOT NULL AND \"ServerAgentBindingId\" IS NOT NULL AND \"AgentInstanceId\" IS NOT NULL AND \"BindingRevision\" IS NOT NULL AND \"BindingRevision\" >= 1)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_engine_execution_agent_binding",
                table: "engine_operation_executions");

            migrationBuilder.AddCheckConstraint(
                name: "ck_engine_execution_agent_binding",
                table: "engine_operation_executions",
                sql: "(\"ServerId\" IS NULL AND \"ServerAgentBindingId\" IS NULL AND \"AgentInstanceId\" IS NULL AND \"BindingRevision\" IS NULL) OR (\"ServerId\" IS NOT NULL AND \"ServerAgentBindingId\" IS NOT NULL AND \"AgentInstanceId\" IS NOT NULL AND \"BindingRevision\" >= 1)");
        }
    }
}
