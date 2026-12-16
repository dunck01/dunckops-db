---
name: engine-map
description: Map of where DunckOps engine, protection, PITR, snapshot, restore-verification, error-message, token/authorization and recurring-job code lives. Use before searching the codebase for native engine (MySQL, MariaDB, MongoDB, Cassandra) or PostgreSQL protection flows.
---

# Engine and protection code map

Complements the Code Map in `agents.md`. Paths relative to `apps/api-dotnet/` unless noted. Open the file, then use LSP references.

## Native engines (MySQL, MariaDB, MongoDB, Cassandra)
| Flow | Where |
|---|---|
| Initial protection, chain renewal after DDL/restart/stop, admission retry (`Defer`, backoff) | `DunckOps.Infrastructure/Services/EngineInitialProtectionJobs.cs` (`ReconcileCassandraCollections` covers all chain engines) |
| Recurring restore verification (schedule daily/weekly/manual, `ScheduleVerificationsAsync`, messages per code) | `DunckOps.Infrastructure/Services/EngineInitialProtectionJobs.Verification.cs`; API: `DunckOps.Application/Commands/ControlPlane/NativeVerificationCommands.cs`; UI: `apps/web/src/components/NativeVerificationPanel.tsx` |
| Job dispatch, transient admission codes (`IsTransientAdmission`, `SafeFailureCode`) | `DunckOps.Infrastructure/Services/EngineJobExecutor.cs`, `EngineJobAdmission.cs` |
| Execution ledger, leases, reconciliation (`completion_unknown`, `ReconcileAbsentPhysicalSnapshotsAsync`) | `DunckOps.Infrastructure/Services/EngineJobPersistence.cs` |
| Snapshot catalog, GFS expiry, source deletion checks (`EnsureSourceDeletableAsync`, `PrepareSourceDeletionAsync`) | `DunckOps.Infrastructure/Services/EngineCatalogService.cs`; GFS math `DunckOps.Application/Common/GfsRetention.cs` |
| Agent operations (`stop-log-collection`, `collection-status`, actor reconcile) | `DunckOps.Application/Commands/EngineOperations/EngineOperationCommands.cs` |
| PITR window read (agent `collection-status`) | `DunckOps.Infrastructure/Services/EnginePitrReader.cs` (dashboard caches it 60 s in `Queries/ControlPlane/GetDashboardQuery.cs`) |
| Restore into a new database (`restore-into`) | `DunckOps.Infrastructure/Services/EngineDatabaseRestoreJobs.cs` |
| Database deletion (stops collectors after the pre-check) | `DunckOps.Application/Commands/ControlPlane/DeleteDatabaseCommand.cs` |
| Runners to the agent | `DunckOps.Infrastructure/Runners/EngineOperationRunner.cs`, `PhysicalSnapshotRunner.cs`, `DockerAgentRunner.cs` |
| Agent side | `apps/docker-agent/Program.cs` (routes, branch volume cleanup), `PhysicalSnapshots.cs` (absence proof), `<Engine>Operations.cs`, `CassandraOperations.cs` |
| Runtimes inside containers | `infra/docker/mysql-operations/logs.py` (binlog cut, exclusive UTC), `infra/docker/cassandra-operations/runtime.py`, `infra/docker/mongo-operations/` |

## PostgreSQL
Backups, WAL-G retention and GFS permanent marks (`ApplyBackupRetentionAsync`), restore drills, clone cleanup: `DunckOps.Infrastructure/Services/BackgroundJobService.cs`. PITR proof: `DunckOps.Application/Common/PostgresPitrCoverage.cs`. Metrics/RPO: `DunckOps.Application/Jobs/DatabaseMetricsCollectorJob.cs` + `DunckOps.Infrastructure/Services/DatabaseMetricReader.cs`.

## Errors and localization
- Agent/engine codes -> friendly text: `DunckOps.Application/Common/Helpers/FriendlyErrorParser.cs`, `CassandraOperationErrors.cs`; web side `apps/web/src/lib/apiError.ts`, `cassandraErrors.ts`.
- API boundary: `DunckOps.Api/Helpers/ErrorLocalization.cs`, `Middlewares/GlobalExceptionHandler.cs`. Backend text: `LocalizedText.Select(pt, en)`. Web catalogue: `apps/web/src/lib/messages.ts`. Check with the `i18n-check` skill.

## Auth, tokens, notifications
- Role checks + API token role cap: `DunckOps.Infrastructure/Services/AuthorizationService.cs` (`Effective`, `RoleForPermission`). Token scheme: `DunckOps.Api/Services/ApiKeyAuthentication.cs`; routes `DunckOps.Api/Endpoints/ApiKeyEndpoints.cs`.
- Routes closed to API tokens: `.DenyApiKeys()` in `DunckOps.Api/Endpoints/EndpointExtensions.cs` (members, company, admin, invite, revoke-all). Handlers there check `member.Role` directly, so new account routes need it too.
- Notifications (SMTP, webhook HMAC, test send): `DunckOps.Infrastructure/Services/AlertNotificationService.cs`; secret masking `DunckOps.Application/Commands/Notifications/NotificationChannelSettings.cs`.

## Recurring jobs
All Hangfire crons (UTC): `DunckOps.Infrastructure/RecurringJobRegistration.cs`. Registered by `DunckOps.Worker/Services/RecurringJobRegistrationService.cs`.

## Docs
`Docs/engine-operations.md`, `Docs/physical-snapshots.md`, `Docs/mysql-operations.md`, `Docs/mongo-operations.md`, `Docs/internationalization.md`, `Docs/runbooks/`.

Keep this file current when moving these flows.
