using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class BackupEncryptionAndPolicyScheduler : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "encryption_secret_id",
                table: "backups",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "last_enqueued_at",
                table: "backup_policies",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "last_retention_at",
                table: "backup_policies",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.Sql(@"
UPDATE backups AS b
SET encryption_secret_id = d.backup_encryption_secret_id
FROM database_instances AS d
WHERE b.database_instance_id = d.id
  AND b.encryption_secret_id IS NULL
  AND d.backup_encryption_secret_id IS NOT NULL;
");

            migrationBuilder.CreateIndex(
                name: "IX_backups_encryption_secret_id",
                table: "backups",
                column: "encryption_secret_id");

            migrationBuilder.AddForeignKey(
                name: "FK_backups_secrets_encryption_secret_id",
                table: "backups",
                column: "encryption_secret_id",
                principalTable: "secrets",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_backups_secrets_encryption_secret_id",
                table: "backups");

            migrationBuilder.DropIndex(
                name: "IX_backups_encryption_secret_id",
                table: "backups");

            migrationBuilder.DropColumn(
                name: "encryption_secret_id",
                table: "backups");

            migrationBuilder.DropColumn(
                name: "last_enqueued_at",
                table: "backup_policies");

            migrationBuilder.DropColumn(
                name: "last_retention_at",
                table: "backup_policies");
        }
    }
}
