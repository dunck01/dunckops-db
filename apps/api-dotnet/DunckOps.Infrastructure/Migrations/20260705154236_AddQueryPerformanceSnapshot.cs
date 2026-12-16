using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddQueryPerformanceSnapshot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "QueryPerformanceSnapshots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    DatabaseInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    QueryHash = table.Column<string>(type: "text", nullable: false),
                    QueryText = table.Column<string>(type: "text", nullable: false),
                    Calls = table.Column<long>(type: "bigint", nullable: false),
                    TotalTimeMs = table.Column<double>(type: "double precision", nullable: false),
                    MeanTimeMs = table.Column<double>(type: "double precision", nullable: false),
                    MaxTimeMs = table.Column<double>(type: "double precision", nullable: false),
                    MinTimeMs = table.Column<double>(type: "double precision", nullable: false),
                    Rows = table.Column<long>(type: "bigint", nullable: false),
                    SharedBlksHit = table.Column<long>(type: "bigint", nullable: false),
                    SharedBlksRead = table.Column<long>(type: "bigint", nullable: false),
                    StddevTimeMs = table.Column<double>(type: "double precision", nullable: false),
                    CollectedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QueryPerformanceSnapshots", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QueryPerformanceSnapshots_companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_QueryPerformanceSnapshots_database_instances_DatabaseInstan~",
                        column: x => x.DatabaseInstanceId,
                        principalTable: "database_instances",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_QueryPerformanceSnapshots_CompanyId",
                table: "QueryPerformanceSnapshots",
                column: "CompanyId");

            migrationBuilder.CreateIndex(
                name: "IX_QueryPerformanceSnapshots_DatabaseInstanceId",
                table: "QueryPerformanceSnapshots",
                column: "DatabaseInstanceId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "QueryPerformanceSnapshots");
        }
    }
}
