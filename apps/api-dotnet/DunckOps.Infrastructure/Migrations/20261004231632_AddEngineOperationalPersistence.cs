using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddEngineOperationalPersistence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_storage_configs_company_id",
                table: "storage_configs");

            migrationBuilder.DropIndex(
                name: "IX_servers_company_id",
                table: "servers");

            migrationBuilder.DropIndex(
                name: "IX_projects_company_id",
                table: "projects");

            migrationBuilder.DropIndex(
                name: "IX_job_executions_company_id",
                table: "job_executions");

            migrationBuilder.AddColumn<string>(
                name: "container_id",
                table: "database_instances",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_storage_configs_company_id_id",
                table: "storage_configs",
                columns: new[] { "company_id", "id" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_storage_configs_company_id_project_id_id",
                table: "storage_configs",
                columns: new[] { "company_id", "project_id", "id" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_servers_company_id_id",
                table: "servers",
                columns: new[] { "company_id", "id" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_projects_company_id_id",
                table: "projects",
                columns: new[] { "company_id", "id" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_job_executions_company_id_id",
                table: "job_executions",
                columns: new[] { "company_id", "id" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_database_instances_company_id_id",
                table: "database_instances",
                columns: new[] { "company_id", "id" });

            migrationBuilder.CreateTable(
                name: "engine_hosts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgentId = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    ServerId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_engine_hosts", x => x.Id);
                    table.UniqueConstraint("AK_engine_hosts_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_engine_hosts_companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_engine_hosts_servers_CompanyId_ServerId",
                        columns: x => new { x.CompanyId, x.ServerId },
                        principalTable: "servers",
                        principalColumns: new[] { "company_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "engine_sources",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    HostId = table.Column<Guid>(type: "uuid", nullable: false),
                    DatabaseInstanceId = table.Column<Guid>(type: "uuid", nullable: true),
                    Engine = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ContainerId = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    DatabaseName = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Scope = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    StorageConfigId = table.Column<Guid>(type: "uuid", nullable: true),
                    CredentialSecretId = table.Column<Guid>(type: "uuid", nullable: true),
                    State = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    IsRestoreTarget = table.Column<bool>(type: "boolean", nullable: false),
                    OriginSourceId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_engine_sources", x => x.Id);
                    table.UniqueConstraint("AK_engine_sources_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.UniqueConstraint("AK_engine_sources_CompanyId_ProjectId_Id", x => new { x.CompanyId, x.ProjectId, x.Id });
                    table.CheckConstraint("ck_engine_source_container", "\"State\" <> 'active' OR \"ContainerId\" ~ '^[a-f0-9]{64}$'");
                    table.CheckConstraint("ck_engine_source_identity", "(\"Engine\" = 'sqlserver' AND \"Scope\" = 'database' AND length(\"DatabaseName\") > 0) OR (\"Engine\" IN ('mysql','mariadb','mongodb') AND \"Scope\" = 'instance' AND \"DatabaseName\" = '')");
                    table.CheckConstraint("ck_engine_source_origin", "NOT \"IsRestoreTarget\" OR \"OriginSourceId\" IS NOT NULL");
                    table.CheckConstraint("ck_engine_source_scope", "\"Scope\" IN ('instance','database')");
                    table.CheckConstraint("ck_engine_source_state", "\"State\" IN ('active','reserved','reconciliation_required')");
                    table.ForeignKey(
                        name: "FK_engine_sources_database_instances_CompanyId_DatabaseInstanc~",
                        columns: x => new { x.CompanyId, x.DatabaseInstanceId },
                        principalTable: "database_instances",
                        principalColumns: new[] { "company_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_engine_sources_engine_hosts_CompanyId_HostId",
                        columns: x => new { x.CompanyId, x.HostId },
                        principalTable: "engine_hosts",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_engine_sources_engine_sources_CompanyId_OriginSourceId",
                        columns: x => new { x.CompanyId, x.OriginSourceId },
                        principalTable: "engine_sources",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_engine_sources_projects_CompanyId_ProjectId",
                        columns: x => new { x.CompanyId, x.ProjectId },
                        principalTable: "projects",
                        principalColumns: new[] { "company_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_engine_sources_secrets_CredentialSecretId",
                        column: x => x.CredentialSecretId,
                        principalTable: "secrets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_engine_sources_storage_configs_CompanyId_ProjectId_StorageC~",
                        columns: x => new { x.CompanyId, x.ProjectId, x.StorageConfigId },
                        principalTable: "storage_configs",
                        principalColumns: new[] { "company_id", "project_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "engine_actors",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: false),
                    Engine = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Kind = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SnapshotId = table.Column<Guid>(type: "uuid", nullable: true),
                    ContainerId = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    State = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    LastSeenAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_engine_actors", x => x.Id);
                    table.UniqueConstraint("AK_engine_actors_CompanyId_ActorId", x => new { x.CompanyId, x.ActorId });
                    table.ForeignKey(
                        name: "FK_engine_actors_engine_sources_CompanyId_SourceId",
                        columns: x => new { x.CompanyId, x.SourceId },
                        principalTable: "engine_sources",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "engine_operation_executions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    JobExecutionId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    OperationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Engine = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Operation = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    State = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    EncryptedParameters = table.Column<string>(type: "text", nullable: true),
                    CredentialsExpireAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ClaimId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClaimExpiresAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    PublishRemote = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    NativeDispatchedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    NativeCompletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ResultJson = table.Column<string>(type: "text", nullable: true),
                    ErrorCode = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    StorageConfigId = table.Column<Guid>(type: "uuid", nullable: true),
                    SnapshotId = table.Column<Guid>(type: "uuid", nullable: true),
                    HangfireId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    CancellationRequested = table.Column<bool>(type: "boolean", nullable: false),
                    TargetReservationSourceId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_engine_operation_executions", x => x.Id);
                    table.UniqueConstraint("AK_engine_operation_executions_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_engine_operation_executions_engine_sources_CompanyId_Projec~",
                        columns: x => new { x.CompanyId, x.ProjectId, x.SourceId },
                        principalTable: "engine_sources",
                        principalColumns: new[] { "CompanyId", "ProjectId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_engine_operation_executions_engine_sources_CompanyId_Target~",
                        columns: x => new { x.CompanyId, x.TargetReservationSourceId },
                        principalTable: "engine_sources",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_engine_operation_executions_job_executions_CompanyId_JobExe~",
                        columns: x => new { x.CompanyId, x.JobExecutionId },
                        principalTable: "job_executions",
                        principalColumns: new[] { "company_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_engine_operation_executions_storage_configs_CompanyId_Proje~",
                        columns: x => new { x.CompanyId, x.ProjectId, x.StorageConfigId },
                        principalTable: "storage_configs",
                        principalColumns: new[] { "company_id", "project_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "engine_snapshots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    SnapshotId = table.Column<Guid>(type: "uuid", nullable: false),
                    Engine = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Format = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ManifestSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ManifestJson = table.Column<string>(type: "text", nullable: false),
                    NativeRelativePath = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    State = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    NativeCreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RetentionUntilUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RestoreValidated = table.Column<bool>(type: "boolean", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_engine_snapshots", x => x.Id);
                    table.UniqueConstraint("AK_engine_snapshots_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("ck_engine_snapshot_size", "\"SizeBytes\" >= 0");
                    table.ForeignKey(
                        name: "FK_engine_snapshots_engine_sources_CompanyId_ProjectId_SourceId",
                        columns: x => new { x.CompanyId, x.ProjectId, x.SourceId },
                        principalTable: "engine_sources",
                        principalColumns: new[] { "CompanyId", "ProjectId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "engine_schedules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Operation = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    IntervalMinutes = table.Column<int>(type: "integer", nullable: false),
                    NextRunAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    StorageConfigId = table.Column<Guid>(type: "uuid", nullable: true),
                    LastExecutionId = table.Column<Guid>(type: "uuid", nullable: true),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    ParametersTemplateJson = table.Column<string>(type: "text", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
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

            migrationBuilder.CreateTable(
                name: "engine_artifact_leases",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    SnapshotCatalogId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExecutionId = table.Column<Guid>(type: "uuid", nullable: true),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: true),
                    Kind = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ReleasedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_engine_artifact_leases", x => x.Id);
                    table.ForeignKey(
                        name: "FK_engine_artifact_leases_engine_actors_CompanyId_ActorId",
                        columns: x => new { x.CompanyId, x.ActorId },
                        principalTable: "engine_actors",
                        principalColumns: new[] { "CompanyId", "ActorId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_engine_artifact_leases_engine_operation_executions_CompanyI~",
                        columns: x => new { x.CompanyId, x.ExecutionId },
                        principalTable: "engine_operation_executions",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_engine_artifact_leases_engine_snapshots_CompanyId_SnapshotC~",
                        columns: x => new { x.CompanyId, x.SnapshotCatalogId },
                        principalTable: "engine_snapshots",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "engine_snapshot_replicas",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    SnapshotCatalogId = table.Column<Guid>(type: "uuid", nullable: false),
                    StorageConfigId = table.Column<Guid>(type: "uuid", nullable: false),
                    ObjectKey = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    ObjectVersionId = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    State = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    EncryptedDataKey = table.Column<string>(type: "text", nullable: true),
                    CiphertextSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    PlaintextSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    PlaintextBytes = table.Column<long>(type: "bigint", nullable: false),
                    CiphertextBytes = table.Column<long>(type: "bigint", nullable: false),
                    PublishedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Encrypted = table.Column<bool>(type: "boolean", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_engine_snapshot_replicas", x => x.Id);
                    table.CheckConstraint("ck_engine_replica_bytes", "\"PlaintextBytes\" >= 0 AND \"CiphertextBytes\" >= 0");
                    table.ForeignKey(
                        name: "FK_engine_snapshot_replicas_engine_snapshots_CompanyId_Snapsho~",
                        columns: x => new { x.CompanyId, x.SnapshotCatalogId },
                        principalTable: "engine_snapshots",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_engine_snapshot_replicas_storage_configs_CompanyId_StorageC~",
                        columns: x => new { x.CompanyId, x.StorageConfigId },
                        principalTable: "storage_configs",
                        principalColumns: new[] { "company_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_engine_actors_CompanyId_SourceId",
                table: "engine_actors",
                columns: new[] { "CompanyId", "SourceId" });

            migrationBuilder.CreateIndex(
                name: "IX_engine_artifact_leases_CompanyId_ActorId",
                table: "engine_artifact_leases",
                columns: new[] { "CompanyId", "ActorId" });

            migrationBuilder.CreateIndex(
                name: "IX_engine_artifact_leases_CompanyId_ExecutionId",
                table: "engine_artifact_leases",
                columns: new[] { "CompanyId", "ExecutionId" });

            migrationBuilder.CreateIndex(
                name: "IX_engine_artifact_leases_CompanyId_SnapshotCatalogId_ActorId_~",
                table: "engine_artifact_leases",
                columns: new[] { "CompanyId", "SnapshotCatalogId", "ActorId", "Kind" },
                unique: true,
                filter: "\"ReleasedAtUtc\" IS NULL AND \"ActorId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_engine_artifact_leases_CompanyId_SnapshotCatalogId_Executio~",
                table: "engine_artifact_leases",
                columns: new[] { "CompanyId", "SnapshotCatalogId", "ExecutionId", "Kind" },
                unique: true,
                filter: "\"ReleasedAtUtc\" IS NULL AND \"ExecutionId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_engine_artifact_leases_CompanyId_SnapshotCatalogId_Released~",
                table: "engine_artifact_leases",
                columns: new[] { "CompanyId", "SnapshotCatalogId", "ReleasedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_engine_hosts_CompanyId_AgentId",
                table: "engine_hosts",
                columns: new[] { "CompanyId", "AgentId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_engine_hosts_CompanyId_ServerId",
                table: "engine_hosts",
                columns: new[] { "CompanyId", "ServerId" });

            migrationBuilder.CreateIndex(
                name: "IX_engine_operation_executions_CompanyId_JobExecutionId",
                table: "engine_operation_executions",
                columns: new[] { "CompanyId", "JobExecutionId" });

            migrationBuilder.CreateIndex(
                name: "IX_engine_operation_executions_CompanyId_OperationId",
                table: "engine_operation_executions",
                columns: new[] { "CompanyId", "OperationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_engine_operation_executions_CompanyId_ProjectId_SourceId",
                table: "engine_operation_executions",
                columns: new[] { "CompanyId", "ProjectId", "SourceId" });

            migrationBuilder.CreateIndex(
                name: "IX_engine_operation_executions_CompanyId_ProjectId_StorageConf~",
                table: "engine_operation_executions",
                columns: new[] { "CompanyId", "ProjectId", "StorageConfigId" });

            migrationBuilder.CreateIndex(
                name: "IX_engine_operation_executions_CompanyId_TargetReservationSour~",
                table: "engine_operation_executions",
                columns: new[] { "CompanyId", "TargetReservationSourceId" });

            migrationBuilder.CreateIndex(
                name: "IX_engine_operation_executions_JobExecutionId",
                table: "engine_operation_executions",
                column: "JobExecutionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_engine_operation_executions_State_ClaimExpiresAtUtc",
                table: "engine_operation_executions",
                columns: new[] { "State", "ClaimExpiresAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_engine_operation_executions_State_CreatedAt",
                table: "engine_operation_executions",
                columns: new[] { "State", "CreatedAt" });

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

            migrationBuilder.CreateIndex(
                name: "IX_engine_snapshot_replicas_CompanyId_SnapshotCatalogId_Storag~",
                table: "engine_snapshot_replicas",
                columns: new[] { "CompanyId", "SnapshotCatalogId", "StorageConfigId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_engine_snapshot_replicas_CompanyId_StorageConfigId",
                table: "engine_snapshot_replicas",
                columns: new[] { "CompanyId", "StorageConfigId" });

            migrationBuilder.CreateIndex(
                name: "IX_engine_snapshot_replicas_StorageConfigId_ObjectKey",
                table: "engine_snapshot_replicas",
                columns: new[] { "StorageConfigId", "ObjectKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_engine_snapshots_CompanyId_Engine_SnapshotId",
                table: "engine_snapshots",
                columns: new[] { "CompanyId", "Engine", "SnapshotId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_engine_snapshots_CompanyId_ProjectId_SourceId",
                table: "engine_snapshots",
                columns: new[] { "CompanyId", "ProjectId", "SourceId" });

            migrationBuilder.CreateIndex(
                name: "IX_engine_sources_CompanyId_DatabaseInstanceId",
                table: "engine_sources",
                columns: new[] { "CompanyId", "DatabaseInstanceId" });

            migrationBuilder.CreateIndex(
                name: "IX_engine_sources_CompanyId_HostId_Engine_ContainerId_Database~",
                table: "engine_sources",
                columns: new[] { "CompanyId", "HostId", "Engine", "ContainerId", "DatabaseName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_engine_sources_CompanyId_OriginSourceId",
                table: "engine_sources",
                columns: new[] { "CompanyId", "OriginSourceId" });

            migrationBuilder.CreateIndex(
                name: "IX_engine_sources_CompanyId_ProjectId_StorageConfigId",
                table: "engine_sources",
                columns: new[] { "CompanyId", "ProjectId", "StorageConfigId" });

            migrationBuilder.CreateIndex(
                name: "IX_engine_sources_CredentialSecretId",
                table: "engine_sources",
                column: "CredentialSecretId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "engine_artifact_leases");

            migrationBuilder.DropTable(
                name: "engine_schedules");

            migrationBuilder.DropTable(
                name: "engine_snapshot_replicas");

            migrationBuilder.DropTable(
                name: "engine_actors");

            migrationBuilder.DropTable(
                name: "engine_operation_executions");

            migrationBuilder.DropTable(
                name: "engine_snapshots");

            migrationBuilder.DropTable(
                name: "engine_sources");

            migrationBuilder.DropTable(
                name: "engine_hosts");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_storage_configs_company_id_id",
                table: "storage_configs");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_storage_configs_company_id_project_id_id",
                table: "storage_configs");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_servers_company_id_id",
                table: "servers");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_projects_company_id_id",
                table: "projects");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_job_executions_company_id_id",
                table: "job_executions");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_database_instances_company_id_id",
                table: "database_instances");

            migrationBuilder.DropColumn(
                name: "container_id",
                table: "database_instances");

            migrationBuilder.CreateIndex(
                name: "IX_storage_configs_company_id",
                table: "storage_configs",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "IX_servers_company_id",
                table: "servers",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "IX_projects_company_id",
                table: "projects",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "IX_job_executions_company_id",
                table: "job_executions",
                column: "company_id");
        }
    }
}
