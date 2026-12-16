using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddRemotePostgresPhysicalRestores : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "remote_postgres_restores",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    ServerId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceProvisionId = table.Column<Guid>(type: "uuid", nullable: false),
                    BackupId = table.Column<Guid>(type: "uuid", nullable: false),
                    BindingId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgentInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    BindingRevision = table.Column<long>(type: "bigint", nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    TargetName = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Image = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    Major = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    State = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    DispatchedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CompletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CheckedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    TargetContainerId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    TargetPort = table.Column<int>(type: "integer", nullable: true),
                    TargetVolumeName = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    VerifiedManifestSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    RestoredBytes = table.Column<long>(type: "bigint", nullable: true),
                    RestoredFileCount = table.Column<int>(type: "integer", nullable: true),
                    EncryptedPassword = table.Column<string>(type: "text", nullable: false),
                    ComparisonProof = table.Column<string>(type: "text", nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_remote_postgres_restores", x => x.Id);
                    table.CheckConstraint("ck_remote_pg_restore_dispatch", "(\"State\" = 'queued' AND \"DispatchedAtUtc\" IS NULL) OR (\"State\" <> 'queued' AND \"DispatchedAtUtc\" IS NOT NULL)");
                    table.CheckConstraint("ck_remote_pg_restore_proof", "\"State\" <> 'completed' OR (\"VerifiedManifestSha256\" IS NOT NULL AND \"RestoredBytes\" IS NOT NULL AND \"RestoredBytes\" > 0 AND \"RestoredFileCount\" IS NOT NULL AND \"RestoredFileCount\" > 0 AND \"CompletedAtUtc\" IS NOT NULL AND \"TargetVolumeName\" IS NOT NULL AND \"TargetContainerId\" IS NOT NULL AND \"TargetPort\" IS NOT NULL AND \"ComparisonProof\" IS NOT NULL)");
                    table.CheckConstraint("ck_remote_pg_restore_state", "\"State\" IN ('queued','dispatching','running','completed','failed','reconciliation_required','verification_required')");
                    table.ForeignKey(
                        name: "FK_remote_postgres_restores_remote_postgres_backups_BackupId",
                        column: x => x.BackupId,
                        principalTable: "remote_postgres_backups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_remote_postgres_restores_remote_postgres_provisions_SourceP~",
                        column: x => x.SourceProvisionId,
                        principalTable: "remote_postgres_provisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_remote_postgres_restores_server_agent_bindings_CompanyId_Se~",
                        columns: x => new { x.CompanyId, x.ServerId, x.BindingId },
                        principalTable: "server_agent_bindings",
                        principalColumns: new[] { "company_id", "server_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_restores_BackupId",
                table: "remote_postgres_restores",
                column: "BackupId");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_restores_CompanyId_ServerId_BindingId",
                table: "remote_postgres_restores",
                columns: new[] { "CompanyId", "ServerId", "BindingId" });

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_restores_CompanyId_SourceProvisionId",
                table: "remote_postgres_restores",
                columns: new[] { "CompanyId", "SourceProvisionId" },
                unique: true,
                filter: "\"State\" IN ('queued','dispatching','running','reconciliation_required')");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_restores_SourceProvisionId",
                table: "remote_postgres_restores",
                column: "SourceProvisionId");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_restores_State_CreatedAt",
                table: "remote_postgres_restores",
                columns: new[] { "State", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "remote_postgres_restores");
        }
    }
}
