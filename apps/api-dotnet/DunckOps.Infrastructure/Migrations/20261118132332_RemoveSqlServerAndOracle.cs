using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RemoveSqlServerAndOracle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "engine_schedules");

            // SQL Server and Oracle were removed from the product: drop their native catalog rows (dependents first)
            // and hide their database registrations. Engine values 6/7 stay unused; no other engine is renumbered.
            migrationBuilder.Sql("""
                CREATE TEMP TABLE removed_sources ON COMMIT DROP AS
                    SELECT "CompanyId", "Id" FROM engine_sources WHERE "Engine" IN ('sqlserver', 'oracle');
                CREATE TEMP TABLE removed_executions ON COMMIT DROP AS
                    SELECT "CompanyId", "Id" FROM engine_operation_executions WHERE "Engine" IN ('sqlserver', 'oracle')
                        OR ("CompanyId", "SourceId") IN (SELECT "CompanyId", "Id" FROM removed_sources)
                        OR ("CompanyId", "TargetReservationSourceId") IN (SELECT "CompanyId", "Id" FROM removed_sources);
                UPDATE engine_sources SET "ReservationOwnerExecutionId" = NULL
                    WHERE ("CompanyId", "ReservationOwnerExecutionId") IN (SELECT "CompanyId", "Id" FROM removed_executions);
                UPDATE engine_sources SET "OriginSourceId" = NULL
                    WHERE ("CompanyId", "OriginSourceId") IN (SELECT "CompanyId", "Id" FROM removed_sources);
                DELETE FROM engine_artifact_leases l WHERE ("CompanyId", "ExecutionId") IN (SELECT "CompanyId", "Id" FROM removed_executions)
                    OR ("CompanyId", "SnapshotCatalogId") IN (SELECT "CompanyId", "Id" FROM engine_snapshots WHERE "Engine" IN ('sqlserver', 'oracle'))
                    OR ("CompanyId", "ActorId") IN (SELECT "CompanyId", "ActorId" FROM engine_actors WHERE "Engine" IN ('sqlserver', 'oracle'));
                DELETE FROM engine_snapshot_replicas WHERE ("CompanyId", "SnapshotCatalogId") IN
                    (SELECT "CompanyId", "Id" FROM engine_snapshots WHERE "Engine" IN ('sqlserver', 'oracle'));
                DELETE FROM engine_snapshots WHERE "Engine" IN ('sqlserver', 'oracle');
                DELETE FROM engine_actors WHERE "Engine" IN ('sqlserver', 'oracle');
                DELETE FROM engine_operation_executions WHERE ("CompanyId", "Id") IN (SELECT "CompanyId", "Id" FROM removed_executions);
                DELETE FROM engine_sources WHERE ("CompanyId", "Id") IN (SELECT "CompanyId", "Id" FROM removed_sources);
                UPDATE database_instances SET "IsActive" = false WHERE engine IN (6, 7);
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_engine_source_identity",
                table: "engine_sources");

            migrationBuilder.AddCheckConstraint(
                name: "ck_engine_source_identity",
                table: "engine_sources",
                sql: "\"Engine\" IN ('mysql','mariadb','mongodb','cassandra') AND \"Scope\" = 'instance' AND \"DatabaseName\" = ''");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_engine_source_identity",
                table: "engine_sources");

            migrationBuilder.CreateTable(
                name: "engine_schedules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    IntervalMinutes = table.Column<int>(type: "integer", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    LastExecutionId = table.Column<Guid>(type: "uuid", nullable: true),
                    NextRunAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Operation = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ParametersTemplateJson = table.Column<string>(type: "text", nullable: false),
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    StorageConfigId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_engine_schedules", x => x.Id);
                    table.CheckConstraint("ck_engine_schedule_interval", "\"IntervalMinutes\" > 0");
                    table.ForeignKey(
                        name: "FK_engine_schedules_engine_operation_executions_CompanyId_Last~",
                        columns: x => new { x.CompanyId, x.LastExecutionId },
                        principalTable: "engine_operation_executions",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_engine_schedules_engine_sources_CompanyId_SourceId",
                        columns: x => new { x.CompanyId, x.SourceId },
                        principalTable: "engine_sources",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_engine_schedules_storage_configs_CompanyId_StorageConfigId",
                        columns: x => new { x.CompanyId, x.StorageConfigId },
                        principalTable: "storage_configs",
                        principalColumns: new[] { "company_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_engine_source_identity",
                table: "engine_sources",
                sql: "(\"Engine\" = 'sqlserver' AND \"Scope\" = 'database' AND length(\"DatabaseName\") > 0) OR (\"Engine\" IN ('mysql','mariadb','mongodb','oracle','cassandra') AND \"Scope\" = 'instance' AND \"DatabaseName\" = '')");

            migrationBuilder.CreateIndex(
                name: "IX_engine_schedules_CompanyId_LastExecutionId",
                table: "engine_schedules",
                columns: new[] { "CompanyId", "LastExecutionId" });

            migrationBuilder.CreateIndex(
                name: "IX_engine_schedules_CompanyId_SourceId_Operation",
                table: "engine_schedules",
                columns: new[] { "CompanyId", "SourceId", "Operation" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_engine_schedules_CompanyId_StorageConfigId",
                table: "engine_schedules",
                columns: new[] { "CompanyId", "StorageConfigId" });

            migrationBuilder.CreateIndex(
                name: "IX_engine_schedules_Enabled_NextRunAtUtc",
                table: "engine_schedules",
                columns: new[] { "Enabled", "NextRunAtUtc" });
        }
    }
}
