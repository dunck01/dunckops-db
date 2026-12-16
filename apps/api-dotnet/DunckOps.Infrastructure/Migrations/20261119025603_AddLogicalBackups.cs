using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddLogicalBackups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "logical_backups",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    database_instance_id = table.Column<Guid>(type: "uuid", nullable: false),
                    storage_config_id = table.Column<Guid>(type: "uuid", nullable: false),
                    engine = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    trigger = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    object_key = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    encrypted_data_key = table.Column<string>(type: "text", nullable: true),
                    plain_bytes = table.Column<long>(type: "bigint", nullable: true),
                    cipher_bytes = table.Column<long>(type: "bigint", nullable: true),
                    plain_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    cipher_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    object_version_id = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    source_manifest_json = table.Column<string>(type: "text", nullable: true),
                    server_version = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    started_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    completed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    error_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    verification_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    verified_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    verification_json = table.Column<string>(type: "text", nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_logical_backups", x => x.id);
                    table.ForeignKey(
                        name: "FK_logical_backups_database_instances_database_instance_id",
                        column: x => x.database_instance_id,
                        principalTable: "database_instances",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_logical_backups_company_id_database_instance_id_created_at",
                table: "logical_backups",
                columns: new[] { "company_id", "database_instance_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "IX_logical_backups_database_instance_id",
                table: "logical_backups",
                column: "database_instance_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "logical_backups");
        }
    }
}
