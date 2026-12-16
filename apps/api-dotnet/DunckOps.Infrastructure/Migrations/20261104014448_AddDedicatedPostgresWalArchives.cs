using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDedicatedPostgresWalArchives : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "remote_postgres_protection",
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
                    StorageConfigId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceContainerId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SourcePort = table.Column<int>(type: "integer", nullable: false),
                    Image = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    Major = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    State = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    DispatchedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CheckedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RuntimeContainerId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    VolumeName = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    SystemIdentifier = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    Timeline = table.Column<int>(type: "integer", nullable: true),
                    WalSegmentBytes = table.Column<long>(type: "bigint", nullable: true),
                    StorageSnapshotJson = table.Column<string>(type: "text", nullable: false),
                    EncryptedDataKey = table.Column<string>(type: "text", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_remote_postgres_protection", x => x.Id);
                    table.CheckConstraint("ck_remote_pg_protection_dispatch", "(\"State\" = 'queued' AND \"DispatchedAtUtc\" IS NULL) OR (\"State\" <> 'queued' AND \"DispatchedAtUtc\" IS NOT NULL)");
                    table.CheckConstraint("ck_remote_pg_protection_state", "\"State\" IN ('queued','dispatching','collecting','stopped','reconciliation_required','verification_required')");
                    table.ForeignKey(
                        name: "FK_remote_postgres_protection_remote_postgres_provisions_Provi~",
                        column: x => x.ProvisionId,
                        principalTable: "remote_postgres_provisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_remote_postgres_protection_storage_configs_StorageConfigId",
                        column: x => x.StorageConfigId,
                        principalTable: "storage_configs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "remote_postgres_archives",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProtectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    BackupId = table.Column<Guid>(type: "uuid", nullable: true),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    NativeName = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    BindingSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    State = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    ObjectKey = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    PlainSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CipherSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    PlainBytes = table.Column<long>(type: "bigint", nullable: true),
                    CipherBytes = table.Column<long>(type: "bigint", nullable: true),
                    CheckedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    VerifiedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UploadLeaseUntilUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_remote_postgres_archives", x => x.Id);
                    table.CheckConstraint("ck_remote_pg_archive_kind", "\"Kind\" IN ('wal','base_backup')");
                    table.CheckConstraint("ck_remote_pg_archive_state", "\"State\" IN ('queued','uploading','verified','reconciliation_required','verification_required')");
                    table.CheckConstraint("ck_remote_pg_archive_verified", "\"State\" <> 'verified' OR (\"PlainSha256\" IS NOT NULL AND \"CipherSha256\" IS NOT NULL AND \"PlainBytes\" > 0 AND \"CipherBytes\" > 0 AND \"VerifiedAtUtc\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_remote_postgres_archives_remote_postgres_backups_BackupId",
                        column: x => x.BackupId,
                        principalTable: "remote_postgres_backups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_remote_postgres_archives_remote_postgres_protection_Protect~",
                        column: x => x.ProtectionId,
                        principalTable: "remote_postgres_protection",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_archives_BackupId",
                table: "remote_postgres_archives",
                column: "BackupId");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_archives_ProtectionId_Kind_NativeName",
                table: "remote_postgres_archives",
                columns: new[] { "ProtectionId", "Kind", "NativeName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_protection_CompanyId_ProvisionId",
                table: "remote_postgres_protection",
                columns: new[] { "CompanyId", "ProvisionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_protection_ProvisionId",
                table: "remote_postgres_protection",
                column: "ProvisionId");

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_protection_StorageConfigId",
                table: "remote_postgres_protection",
                column: "StorageConfigId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "remote_postgres_archives");

            migrationBuilder.DropTable(
                name: "remote_postgres_protection");
        }
    }
}
