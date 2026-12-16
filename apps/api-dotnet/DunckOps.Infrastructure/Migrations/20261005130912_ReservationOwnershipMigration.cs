using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ReservationOwnershipMigration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ReservationOwnerExecutionId",
                table: "engine_sources",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_engine_sources_CompanyId_ReservationOwnerExecutionId",
                table: "engine_sources",
                columns: new[] { "CompanyId", "ReservationOwnerExecutionId" });

            migrationBuilder.AddForeignKey(
                name: "FK_engine_sources_engine_operation_executions_CompanyId_Reserv~",
                table: "engine_sources",
                columns: new[] { "CompanyId", "ReservationOwnerExecutionId" },
                principalTable: "engine_operation_executions",
                principalColumns: new[] { "CompanyId", "Id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_engine_sources_engine_operation_executions_CompanyId_Reserv~",
                table: "engine_sources");

            migrationBuilder.DropIndex(
                name: "IX_engine_sources_CompanyId_ReservationOwnerExecutionId",
                table: "engine_sources");

            migrationBuilder.DropColumn(
                name: "ReservationOwnerExecutionId",
                table: "engine_sources");
        }
    }
}
