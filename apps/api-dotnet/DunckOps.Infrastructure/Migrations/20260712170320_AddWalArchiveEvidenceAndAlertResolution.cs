using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddWalArchiveEvidenceAndAlertResolution : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "resolution_reason",
                table: "alerts",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "resolved_at",
                table: "alerts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "wal_archive_artifacts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    database_instance_id = table.Column<Guid>(type: "uuid", nullable: false),
                    storage_config_id = table.Column<Guid>(type: "uuid", nullable: false),
                    object_key = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    object_version = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    etag = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    timeline = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    segment = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    object_last_modified_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    checksum_verified_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    last_observed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    replica_storage_config_id = table.Column<Guid>(type: "uuid", nullable: true),
                    replica_verified_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    replication_error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_wal_archive_artifacts", x => x.id);
                    table.ForeignKey(
                        name: "FK_wal_archive_artifacts_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_wal_archive_artifacts_database_instances_database_instance_~",
                        column: x => x.database_instance_id,
                        principalTable: "database_instances",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_wal_archive_artifacts_storage_configs_storage_config_id",
                        column: x => x.storage_config_id,
                        principalTable: "storage_configs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_wal_archive_artifacts_company_id",
                table: "wal_archive_artifacts",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "IX_wal_archive_artifacts_database_instance_id_last_observed_at",
                table: "wal_archive_artifacts",
                columns: new[] { "database_instance_id", "last_observed_at" });

            migrationBuilder.CreateIndex(
                name: "IX_wal_archive_artifacts_storage_config_id_object_key",
                table: "wal_archive_artifacts",
                columns: new[] { "storage_config_id", "object_key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "wal_archive_artifacts");

            migrationBuilder.DropColumn(
                name: "resolution_reason",
                table: "alerts");

            migrationBuilder.DropColumn(
                name: "resolved_at",
                table: "alerts");
        }
    }
}
