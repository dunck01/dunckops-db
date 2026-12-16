using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddFullBackupArtifactEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "integrity_checked_at",
                table: "backups",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "backup_artifacts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    backup_id = table.Column<Guid>(type: "uuid", nullable: false),
                    storage_config_id = table.Column<Guid>(type: "uuid", nullable: false),
                    object_key = table.Column<string>(type: "character varying(1500)", maxLength: 1500, nullable: false),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    checksum_verified_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    replica_storage_config_id = table.Column<Guid>(type: "uuid", nullable: true),
                    replica_verified_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    replication_error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_backup_artifacts", x => x.id);
                    table.ForeignKey(
                        name: "FK_backup_artifacts_backups_backup_id",
                        column: x => x.backup_id,
                        principalTable: "backups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_backup_artifacts_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_backup_artifacts_storage_configs_replica_storage_config_id",
                        column: x => x.replica_storage_config_id,
                        principalTable: "storage_configs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_backup_artifacts_storage_configs_storage_config_id",
                        column: x => x.storage_config_id,
                        principalTable: "storage_configs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_backup_artifacts_backup_id_object_key",
                table: "backup_artifacts",
                columns: new[] { "backup_id", "object_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_backup_artifacts_company_id_backup_id",
                table: "backup_artifacts",
                columns: new[] { "company_id", "backup_id" });

            migrationBuilder.CreateIndex(
                name: "IX_backup_artifacts_replica_storage_config_id",
                table: "backup_artifacts",
                column: "replica_storage_config_id");

            migrationBuilder.CreateIndex(
                name: "IX_backup_artifacts_storage_config_id_object_key",
                table: "backup_artifacts",
                columns: new[] { "storage_config_id", "object_key" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "backup_artifacts");

            migrationBuilder.DropColumn(
                name: "integrity_checked_at",
                table: "backups");
        }
    }
}
