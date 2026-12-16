using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDatabaseBranchProfiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "branch_role",
                table: "database_instances",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "compute_profile",
                table: "database_instances",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "is_default_branch",
                table: "database_instances",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "is_protected_branch",
                table: "database_instances",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "lineage_root_id",
                table: "database_instances",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "promoted_at",
                table: "database_instances",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "promoted_from_id",
                table: "database_instances",
                type: "uuid",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE database_instances
                SET
                    is_default_branch = NOT is_clone,
                    is_protected_branch = NOT is_clone,
                    branch_role = CASE WHEN is_clone THEN 1 ELSE 0 END,
                    compute_profile = CASE WHEN is_clone THEN 0 ELSE 2 END,
                    lineage_root_id = CASE WHEN is_clone THEN cloned_from_id ELSE NULL END
                """);

            migrationBuilder.CreateIndex(
                name: "IX_database_instances_company_id_lineage_root_id_is_default_br~",
                table: "database_instances",
                columns: new[] { "company_id", "lineage_root_id", "is_default_branch" });

            migrationBuilder.CreateIndex(
                name: "IX_database_instances_lineage_root_id",
                table: "database_instances",
                column: "lineage_root_id");

            migrationBuilder.CreateIndex(
                name: "IX_database_instances_promoted_from_id",
                table: "database_instances",
                column: "promoted_from_id");

            migrationBuilder.AddForeignKey(
                name: "FK_database_instances_database_instances_lineage_root_id",
                table: "database_instances",
                column: "lineage_root_id",
                principalTable: "database_instances",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_database_instances_database_instances_promoted_from_id",
                table: "database_instances",
                column: "promoted_from_id",
                principalTable: "database_instances",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_database_instances_database_instances_lineage_root_id",
                table: "database_instances");

            migrationBuilder.DropForeignKey(
                name: "FK_database_instances_database_instances_promoted_from_id",
                table: "database_instances");

            migrationBuilder.DropIndex(
                name: "IX_database_instances_company_id_lineage_root_id_is_default_br~",
                table: "database_instances");

            migrationBuilder.DropIndex(
                name: "IX_database_instances_lineage_root_id",
                table: "database_instances");

            migrationBuilder.DropIndex(
                name: "IX_database_instances_promoted_from_id",
                table: "database_instances");

            migrationBuilder.DropColumn(
                name: "branch_role",
                table: "database_instances");

            migrationBuilder.DropColumn(
                name: "compute_profile",
                table: "database_instances");

            migrationBuilder.DropColumn(
                name: "is_default_branch",
                table: "database_instances");

            migrationBuilder.DropColumn(
                name: "is_protected_branch",
                table: "database_instances");

            migrationBuilder.DropColumn(
                name: "lineage_root_id",
                table: "database_instances");

            migrationBuilder.DropColumn(
                name: "promoted_at",
                table: "database_instances");

            migrationBuilder.DropColumn(
                name: "promoted_from_id",
                table: "database_instances");
        }
    }
}
