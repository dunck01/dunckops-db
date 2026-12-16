using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPostgresNativeEvidenceObservations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "postgres_backup_evidence",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    DatabaseInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    BackupId = table.Column<Guid>(type: "uuid", nullable: false),
                    StorageConfigId = table.Column<Guid>(type: "uuid", nullable: false),
                    CollectorVersion = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    State = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ReasonCode = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: true),
                    SourceManifestSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    MetadataObjectKey = table.Column<string>(type: "character varying(1500)", maxLength: 1500, nullable: true),
                    MetadataObjectVersion = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    MetadataSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    SentinelObjectKey = table.Column<string>(type: "character varying(1500)", maxLength: 1500, nullable: true),
                    SentinelObjectVersion = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    SentinelSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    SystemIdentifier = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    PgVersion = table.Column<int>(type: "integer", nullable: true),
                    Timeline = table.Column<long>(type: "bigint", nullable: true),
                    StartLsn = table.Column<string>(type: "character varying(17)", maxLength: 17, nullable: true),
                    FinishLsn = table.Column<string>(type: "character varying(17)", maxLength: 17, nullable: true),
                    ObservedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_postgres_backup_evidence", x => x.Id);
                    table.ForeignKey(
                        name: "FK_postgres_backup_evidence_backups_BackupId",
                        column: x => x.BackupId,
                        principalTable: "backups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_postgres_backup_evidence_companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_postgres_backup_evidence_database_instances_DatabaseInstanc~",
                        column: x => x.DatabaseInstanceId,
                        principalTable: "database_instances",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_postgres_backup_evidence_storage_configs_StorageConfigId",
                        column: x => x.StorageConfigId,
                        principalTable: "storage_configs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "postgres_wal_evidence",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    DatabaseInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    StorageConfigId = table.Column<Guid>(type: "uuid", nullable: false),
                    WalArchiveArtifactId = table.Column<Guid>(type: "uuid", nullable: false),
                    CollectorVersion = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    State = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ReasonCode = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: true),
                    SourceSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ObjectVersion = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    SystemIdentifier = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    PgMajor = table.Column<int>(type: "integer", nullable: true),
                    Timeline = table.Column<long>(type: "bigint", nullable: true),
                    SegmentBytes = table.Column<long>(type: "bigint", nullable: true),
                    PageAddressLsn = table.Column<string>(type: "character varying(17)", maxLength: 17, nullable: true),
                    ObservedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_postgres_wal_evidence", x => x.Id);
                    table.ForeignKey(
                        name: "FK_postgres_wal_evidence_companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_postgres_wal_evidence_database_instances_DatabaseInstanceId",
                        column: x => x.DatabaseInstanceId,
                        principalTable: "database_instances",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_postgres_wal_evidence_storage_configs_StorageConfigId",
                        column: x => x.StorageConfigId,
                        principalTable: "storage_configs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_postgres_wal_evidence_wal_archive_artifacts_WalArchiveArtif~",
                        column: x => x.WalArchiveArtifactId,
                        principalTable: "wal_archive_artifacts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_postgres_backup_evidence_BackupId",
                table: "postgres_backup_evidence",
                column: "BackupId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_postgres_backup_evidence_CompanyId_DatabaseInstanceId_Stora~",
                table: "postgres_backup_evidence",
                columns: new[] { "CompanyId", "DatabaseInstanceId", "StorageConfigId" });

            migrationBuilder.CreateIndex(
                name: "IX_postgres_backup_evidence_DatabaseInstanceId",
                table: "postgres_backup_evidence",
                column: "DatabaseInstanceId");

            migrationBuilder.CreateIndex(
                name: "IX_postgres_backup_evidence_StorageConfigId",
                table: "postgres_backup_evidence",
                column: "StorageConfigId");

            migrationBuilder.CreateIndex(
                name: "IX_postgres_wal_evidence_CompanyId_DatabaseInstanceId_StorageC~",
                table: "postgres_wal_evidence",
                columns: new[] { "CompanyId", "DatabaseInstanceId", "StorageConfigId" });

            migrationBuilder.CreateIndex(
                name: "IX_postgres_wal_evidence_DatabaseInstanceId",
                table: "postgres_wal_evidence",
                column: "DatabaseInstanceId");

            migrationBuilder.CreateIndex(
                name: "IX_postgres_wal_evidence_StorageConfigId",
                table: "postgres_wal_evidence",
                column: "StorageConfigId");

            migrationBuilder.CreateIndex(
                name: "IX_postgres_wal_evidence_WalArchiveArtifactId",
                table: "postgres_wal_evidence",
                column: "WalArchiveArtifactId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "postgres_backup_evidence");

            migrationBuilder.DropTable(
                name: "postgres_wal_evidence");
        }
    }
}
