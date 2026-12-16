using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddRemotePostgresDedicatedCatalog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "CataloguedAtUtc",
                table: "remote_postgres_provisions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CataloguedByUserId",
                table: "remote_postgres_provisions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_remote_postgres_provisions_CompanyId_ProjectId_CataloguedAt~",
                table: "remote_postgres_provisions",
                columns: new[] { "CompanyId", "ProjectId", "CataloguedAtUtc" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_remote_pg_catalog",
                table: "remote_postgres_provisions",
                sql: "(\"CataloguedAtUtc\" IS NULL AND \"CataloguedByUserId\" IS NULL) OR (\"CataloguedAtUtc\" IS NOT NULL AND \"CataloguedByUserId\" IS NOT NULL AND \"ContainerId\" IS NOT NULL AND \"Port\" IS NOT NULL AND \"Port\" BETWEEN 1 AND 65535 AND \"DispatchedAtUtc\" IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_remote_postgres_provisions_CompanyId_ProjectId_CataloguedAt~",
                table: "remote_postgres_provisions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_remote_pg_catalog",
                table: "remote_postgres_provisions");

            migrationBuilder.DropColumn(
                name: "CataloguedAtUtc",
                table: "remote_postgres_provisions");

            migrationBuilder.DropColumn(
                name: "CataloguedByUserId",
                table: "remote_postgres_provisions");
        }
    }
}
