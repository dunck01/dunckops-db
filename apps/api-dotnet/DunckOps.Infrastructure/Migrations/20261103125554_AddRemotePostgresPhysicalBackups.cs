using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddRemotePostgresPhysicalBackups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "remote_postgres_backup_worker_heartbeat",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    SeenAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_remote_postgres_backup_worker_heartbeat", x => x.Id);
                    table.CheckConstraint("ck_remote_pg_backup_worker_id", "\"Id\" = 1");
                });

            migrationBuilder.CreateTable(
                name: "remote_postgres_backups",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProvisionId = table.Column<Guid>(type: "uuid", nullable: false),
                    ServerId = table.Column<Guid>(type: "uuid", nullable: false),
                    BindingId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgentInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    BindingRevision = table.Column<long>(type: "bigint", nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceContainerId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SourcePort = table.Column<int>(type: "integer", nullable: false),
                    Image = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    Major = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    State = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    DispatchedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CompletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CheckedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RuntimeContainerId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    VolumeName = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    ManifestSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: true),
                    FileCount = table.Column<int>(type: "integer", nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_remote_postgres_backups", x => x.Id);
                    table.CheckConstraint("ck_remote_pg_backup_dispatch", "(\"State\" = 'queued' AND \"DispatchedAtUtc\" IS NULL) OR (\"State\" <> 'queued' AND \"DispatchedAtUtc\" IS NOT NULL)");
                    table.CheckConstraint("ck_remote_pg_backup_proof", "\"State\" <> 'completed' OR (\"ManifestSha256\" IS NOT NULL AND \"SizeBytes\" IS NOT NULL AND \"SizeBytes\" > 0 AND \"FileCount\" IS NOT NULL AND \"FileCount\" > 0 AND \"CompletedAtUtc\" IS NOT NULL AND \"VolumeName\" IS NOT NULL AND \"RuntimeContainerId\" IS NOT NULL)");
                    table.CheckConstraint("ck_remote_pg_backup_state", "\"State\" IN ('queued','dispatching','running','completed','failed','reconciliation_required','verification_required')");
                    table.ForeignKey(
                        name: "FK_remote_postgres_backups_remote_postgres_provisions_Provisio~",
                        column: x => x.ProvisionId,
                        principalTable: "remote_postgres_provisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_remote_postgres_backups_server_agent_bindings_CompanyId_Ser~",
                        columns: x => new { x.CompanyId, x.ServerId, x.BindingId },
                        principalTable: "server_agent_bindings",
                        principalColumns: new[] { "company_id", "server_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_backups_CompanyId_ProvisionId",
                table: "remote_postgres_backups",
                columns: new[] { "CompanyId", "ProvisionId" },
                unique: true,
                filter: "\"State\" IN ('queued','dispatching','running','reconciliation_required')");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_backups_CompanyId_ServerId_BindingId",
                table: "remote_postgres_backups",
                columns: new[] { "CompanyId", "ServerId", "BindingId" });

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_backups_ProvisionId",
                table: "remote_postgres_backups",
                column: "ProvisionId");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_backups_State_CreatedAt",
                table: "remote_postgres_backups",
                columns: new[] { "State", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "remote_postgres_backup_worker_heartbeat");

            migrationBuilder.DropTable(
                name: "remote_postgres_backups");
        }
    }
}
