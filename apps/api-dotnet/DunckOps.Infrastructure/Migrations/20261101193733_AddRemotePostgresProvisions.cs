using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddRemotePostgresProvisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "remote_postgres_provisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    ServerId = table.Column<Guid>(type: "uuid", nullable: false),
                    BindingId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgentInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    BindingRevision = table.Column<long>(type: "bigint", nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Image = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    Major = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    EncryptedPassword = table.Column<string>(type: "text", nullable: false),
                    State = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    DispatchedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ContainerId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Port = table.Column<int>(type: "integer", nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_remote_postgres_provisions", x => x.Id);
                    table.CheckConstraint("ck_remote_pg_dispatch", "(\"State\" = 'reserved' AND \"DispatchedAtUtc\" IS NULL) OR (\"State\" <> 'reserved' AND \"DispatchedAtUtc\" IS NOT NULL)");
                    table.CheckConstraint("ck_remote_pg_ready", "\"State\" <> 'ready' OR (\"ContainerId\" IS NOT NULL AND \"Port\" BETWEEN 1 AND 65535)");
                    table.CheckConstraint("ck_remote_pg_state", "\"State\" IN ('reserved','dispatching','ready','reconciliation_required')");
                    table.ForeignKey(
                        name: "FK_remote_postgres_provisions_projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_remote_postgres_provisions_server_agent_bindings_CompanyId_~",
                        columns: x => new { x.CompanyId, x.ServerId, x.BindingId },
                        principalTable: "server_agent_bindings",
                        principalColumns: new[] { "company_id", "server_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_remote_postgres_provisions_users_RequestedByUserId",
                        column: x => x.RequestedByUserId,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_provisions_CompanyId_ServerId_BindingId",
                table: "remote_postgres_provisions",
                columns: new[] { "CompanyId", "ServerId", "BindingId" });

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_provisions_CompanyId_ServerId_Name",
                table: "remote_postgres_provisions",
                columns: new[] { "CompanyId", "ServerId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_provisions_ProjectId",
                table: "remote_postgres_provisions",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_provisions_RequestedByUserId",
                table: "remote_postgres_provisions",
                column: "RequestedByUserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "remote_postgres_provisions");
        }
    }
}
