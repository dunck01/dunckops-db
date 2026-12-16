using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddRemotePostgresRecoveryRetentionStandby : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_remote_postgres_protection_CompanyId_ProvisionId",
                table: "remote_postgres_protection");

            migrationBuilder.DropCheckConstraint(
                name: "ck_remote_pg_protection_state",
                table: "remote_postgres_protection");

            migrationBuilder.AddColumn<string>(
                name: "EndLsn",
                table: "remote_postgres_archives",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StartLsn",
                table: "remote_postgres_archives",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "remote_postgres_recoveries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    ServerId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProvisionId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProtectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    BackupId = table.Column<Guid>(type: "uuid", nullable: false),
                    ArchiveId = table.Column<Guid>(type: "uuid", nullable: false),
                    BindingId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgentInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    BindingRevision = table.Column<long>(type: "bigint", nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    TargetName = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Image = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    Major = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    RecoveryTargetLsn = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    State = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    DispatchedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CompletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CheckedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    TargetContainerId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    TargetPort = table.Column<int>(type: "integer", nullable: true),
                    TargetVolumeName = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    ReplayLsn = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    EncryptedPassword = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: false),
                    ProofJson = table.Column<string>(type: "character varying(8192)", maxLength: 8192, nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_remote_postgres_recoveries", x => x.Id);
                    table.CheckConstraint("ck_remote_pg_recovery_completed", "\"State\" <> 'completed' OR (\"CompletedAtUtc\" IS NOT NULL AND \"TargetContainerId\" IS NOT NULL AND \"TargetPort\" > 0 AND \"TargetVolumeName\" IS NOT NULL AND \"ReplayLsn\" IS NOT NULL)");
                    table.CheckConstraint("ck_remote_pg_recovery_dispatch", "(\"State\" = 'queued' AND \"DispatchedAtUtc\" IS NULL) OR (\"State\" <> 'queued' AND \"DispatchedAtUtc\" IS NOT NULL)");
                    table.CheckConstraint("ck_remote_pg_recovery_state", "\"State\" IN ('queued','dispatching','running','completed','failed','reconciliation_required','verification_required')");
                    table.ForeignKey(
                        name: "FK_remote_postgres_recoveries_remote_postgres_archives_Archive~",
                        column: x => x.ArchiveId,
                        principalTable: "remote_postgres_archives",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_remote_postgres_recoveries_remote_postgres_backups_BackupId",
                        column: x => x.BackupId,
                        principalTable: "remote_postgres_backups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_remote_postgres_recoveries_remote_postgres_protection_Prote~",
                        column: x => x.ProtectionId,
                        principalTable: "remote_postgres_protection",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_remote_postgres_recoveries_remote_postgres_provisions_Provi~",
                        column: x => x.ProvisionId,
                        principalTable: "remote_postgres_provisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "remote_postgres_retention_actions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProvisionId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProtectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    ArchiveId = table.Column<Guid>(type: "uuid", nullable: false),
                    State = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    DispatchedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CheckedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ResultCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_remote_postgres_retention_actions", x => x.Id);
                    table.CheckConstraint("ck_remote_pg_retention_action_state", "\"State\" IN ('queued','dispatching','deleted','deletion_blocked','reconciliation_required')");
                    table.ForeignKey(
                        name: "FK_remote_postgres_retention_actions_remote_postgres_archives_~",
                        column: x => x.ArchiveId,
                        principalTable: "remote_postgres_archives",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "remote_postgres_retention_policies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProvisionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    KeepVerifiedBases = table.Column<int>(type: "integer", nullable: false),
                    RemoveExpiredLocalVolumes = table.Column<bool>(type: "boolean", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_remote_postgres_retention_policies", x => x.Id);
                    table.CheckConstraint("ck_remote_pg_retention_keep", "\"KeepVerifiedBases\" BETWEEN 1 AND 30");
                    table.ForeignKey(
                        name: "FK_remote_postgres_retention_policies_remote_postgres_provisio~",
                        column: x => x.ProvisionId,
                        principalTable: "remote_postgres_provisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "remote_postgres_standbys",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    ServerId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProvisionId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProtectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    BackupId = table.Column<Guid>(type: "uuid", nullable: false),
                    ArchiveId = table.Column<Guid>(type: "uuid", nullable: false),
                    BindingId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgentInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    BindingRevision = table.Column<long>(type: "bigint", nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    TargetName = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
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
                    ReplayLsn = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    StagedWalJson = table.Column<string>(type: "character varying(8192)", maxLength: 8192, nullable: true),
                    EncryptedPassword = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_remote_postgres_standbys", x => x.Id);
                    table.CheckConstraint("ck_remote_pg_standby_dispatch", "(\"State\" = 'queued' AND \"DispatchedAtUtc\" IS NULL) OR (\"State\" <> 'queued' AND \"DispatchedAtUtc\" IS NOT NULL)");
                    table.CheckConstraint("ck_remote_pg_standby_state", "\"State\" IN ('queued','dispatching','running','replaying','promoted','failed','reconciliation_required','verification_required')");
                    table.ForeignKey(
                        name: "FK_remote_postgres_standbys_remote_postgres_archives_ArchiveId",
                        column: x => x.ArchiveId,
                        principalTable: "remote_postgres_archives",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_remote_postgres_standbys_remote_postgres_backups_BackupId",
                        column: x => x.BackupId,
                        principalTable: "remote_postgres_backups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_remote_postgres_standbys_remote_postgres_protection_Protect~",
                        column: x => x.ProtectionId,
                        principalTable: "remote_postgres_protection",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_remote_postgres_standbys_remote_postgres_provisions_Provisi~",
                        column: x => x.ProvisionId,
                        principalTable: "remote_postgres_provisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_protection_CompanyId_ProvisionId",
                table: "remote_postgres_protection",
                columns: new[] { "CompanyId", "ProvisionId" },
                unique: true,
                filter: "\"State\" NOT IN ('stopped','failed')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_remote_pg_protection_state",
                table: "remote_postgres_protection",
                sql: "\"State\" IN ('queued','dispatching','collecting','stop_requested','stopped','failed','reconciliation_required','verification_required')");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_recoveries_ArchiveId",
                table: "remote_postgres_recoveries",
                column: "ArchiveId");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_recoveries_BackupId",
                table: "remote_postgres_recoveries",
                column: "BackupId");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_recoveries_CompanyId_ProvisionId",
                table: "remote_postgres_recoveries",
                columns: new[] { "CompanyId", "ProvisionId" },
                unique: true,
                filter: "\"State\" IN ('queued','dispatching','running','reconciliation_required')");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_recoveries_ProtectionId",
                table: "remote_postgres_recoveries",
                column: "ProtectionId");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_recoveries_ProvisionId",
                table: "remote_postgres_recoveries",
                column: "ProvisionId");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_retention_actions_ArchiveId",
                table: "remote_postgres_retention_actions",
                column: "ArchiveId");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_retention_actions_CompanyId_ArchiveId",
                table: "remote_postgres_retention_actions",
                columns: new[] { "CompanyId", "ArchiveId" },
                unique: true,
                filter: "\"State\" <> 'deleted'");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_retention_policies_CompanyId_ProvisionId",
                table: "remote_postgres_retention_policies",
                columns: new[] { "CompanyId", "ProvisionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_retention_policies_ProvisionId",
                table: "remote_postgres_retention_policies",
                column: "ProvisionId");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_standbys_ArchiveId",
                table: "remote_postgres_standbys",
                column: "ArchiveId");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_standbys_BackupId",
                table: "remote_postgres_standbys",
                column: "BackupId");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_standbys_CompanyId_ProvisionId",
                table: "remote_postgres_standbys",
                columns: new[] { "CompanyId", "ProvisionId" },
                unique: true,
                filter: "\"State\" IN ('queued','dispatching','running','replaying','reconciliation_required')");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_standbys_ProtectionId",
                table: "remote_postgres_standbys",
                column: "ProtectionId");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_standbys_ProvisionId",
                table: "remote_postgres_standbys",
                column: "ProvisionId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "remote_postgres_recoveries");

            migrationBuilder.DropTable(
                name: "remote_postgres_retention_actions");

            migrationBuilder.DropTable(
                name: "remote_postgres_retention_policies");

            migrationBuilder.DropTable(
                name: "remote_postgres_standbys");

            migrationBuilder.DropIndex(
                name: "IX_remote_postgres_protection_CompanyId_ProvisionId",
                table: "remote_postgres_protection");

            migrationBuilder.DropCheckConstraint(
                name: "ck_remote_pg_protection_state",
                table: "remote_postgres_protection");

            migrationBuilder.DropColumn(
                name: "EndLsn",
                table: "remote_postgres_archives");

            migrationBuilder.DropColumn(
                name: "StartLsn",
                table: "remote_postgres_archives");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_protection_CompanyId_ProvisionId",
                table: "remote_postgres_protection",
                columns: new[] { "CompanyId", "ProvisionId" },
                unique: true,
                filter: "\"State\" <> 'stopped'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_remote_pg_protection_state",
                table: "remote_postgres_protection",
                sql: "\"State\" IN ('queued','dispatching','collecting','stop_requested','stopped','reconciliation_required','verification_required')");
        }
    }
}
