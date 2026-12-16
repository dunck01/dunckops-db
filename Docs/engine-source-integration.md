# Engine Source Integration

All eight Engine entities are SELFHOST-OPERATIONAL. No production database access.

## Persistence Contracts

Entities: EngineHost, EngineSource, EngineOperationExecution, EngineSnapshot,
EngineSnapshotReplica, EngineArtifactLease, EngineActor, EngineSchedule.
DbSets use plural entity names in IEngineDbContext and ApplicationDbContext.
IEngineDbContext extends stable IApplicationDbContext; engine features require the
typed contract, never empty DbSets or throwing interface defaults. Legacy PG quota
counters accept IApplicationDbContext and include engine units only when the same
context implements IEngineDbContext. Production ApplicationDbContext always does.
Configurations are individual IEntityTypeConfiguration classes in
Infrastructure/Data/Configurations/EngineConfigurations.cs.

EngineSnapshot.Id is catalog ID; EngineSnapshot.SnapshotId is native snapshot ID.
EngineActor.Id is persistence ID; EngineActor.ActorId is native actor ID.
EngineArtifactLease.ActorId references native EngineActor.ActorId within company.
EngineActor.SnapshotId and EngineOperationExecution.SnapshotId are native IDs;
SnapshotCatalogId on replicas/leases is catalog ID.
EngineActor.SourceId remains original registered source, not retained target source.
EncryptedParameters and EncryptedDataKey have JsonIgnore.
Never return entity objects or decrypted credentials from public endpoints.

Shared worker fields are now available in the actual model contracts:
EngineOperationExecution.ClaimId (Guid?), ClaimExpiresAtUtc (DateTime?, UTC),
PublishRemote (bool, database default false), and EngineSnapshotReplica.ObjectVersionId
(string?, maximum 1024 characters). Null claim fields mean no active claim; do not
infer a lease from CredentialsExpireAtUtc. No migration has been generated.

Job/artifact agents must use IEngineDbContext for any Engine DbSet access, including
their new admission/persistence/artifact services and engine branches of ControlJob,
ReprocessJob and ReprocessJobsBulk. Their implementation remains owned by those agents.

## Required Composition

Main agent must call services.AddEngineSourceRegistration() in API and Worker
composition after AddInfrastructure. It registers IEngineDbContext as the same scoped
ApplicationDbContext instance used by IApplicationDbContext, ICompanyQuotaLock,
IEngineSourceRegistry, and typed IEngineRegistrationAgent (redirects disabled).
Application DI already registers CompanyQuotaBehavior immediately after validation.
Endpoints are discovered through existing IEndpoint mechanism.

Docker-agent main must register EngineRegistration and map authenticated GETs:

```csharp
builder.Services.AddSingleton<EngineRegistration>();
app.MapGet("/api/engine-registration/host",
    (EngineRegistration registration, HttpRequest request, CancellationToken ct) =>
        registration.GetHostAsync(request, ct));
app.MapGet("/api/engine-registration/inspect",
    (EngineRegistration registration, HttpRequest request, Guid companyId,
        string containerId, string engine, string scope, string? databaseName,
        CancellationToken ct) =>
        registration.InspectAsync(request, companyId, containerId, engine, scope, databaseName, ct));
```

These endpoints perform read-only Docker info/container/volume inspection and
independently verify X-Agent-Key against AGENT_KEY. Do not add public exemptions
to existing authentication middleware.

Optional operator setting ENGINE_OPERATIONS_SERVER_ID binds host to existing active
Server owned by company. Never accept ServerId or AgentId from frontend. Main
agent must document this setting in environment examples alongside its other edits.

## Registry Port

```csharp
Task<EngineSource> RequireAsync(Guid companyId, string engine,
    JsonElement parameters, string operation, CancellationToken ct);
Task<EngineSource> ReserveAsync(Guid companyId, Guid sourceId,
    string targetContainerId, string databaseName, CancellationToken ct);
Task FinalizeAsync(Guid companyId, Guid reservationSourceId,
    string containerId, CancellationToken ct);
Task ReconcileAsync(Guid companyId, Guid reservationSourceId, CancellationToken ct);
```

Require resolves explicit sourceId, sourceContainer+engine+SQL database, native or
catalog snapshotId, collectionId/restoreId, or registered restore target for promotion.
References must agree. Unknown native snapshots require explicit secure catalog
import by job service, never implicit registration. Unknown legacy STOP alone may
return sentinel EngineSource.Id == Guid.Empty; caller must only invoke native STOP
with existing native company ownership validation. Never persist or create jobs
against this sentinel. Unknown status/resume/create references are denied.

Reserve serializes company quota through PostgreSQL transaction advisory lock.
Use pending:<operation-guid> for not-yet-created MySQL targets; SQL target identity
is inspected full container ID plus actual target database (pitr_<restoreId:N> for
current native flows). Instance engine databaseName must be empty.
Commit reservation BEFORE native dispatch. Do not wrap native dispatch in outer
quota transaction: exception rollback would erase slot for retained native target.
Finalize validates full 64-lowercase-hex ID and tenant labels through agent before
activating reservation. Reconcile marks unknown completion reconciliation_required;
it NEVER frees quota. Verified removal/release workflow remains job-service work.
An already active registered target in the same project/host may be reused without
a second charge; Finalize then only accepts that exact existing container identity.
Require verifies current peer Docker daemon ID against stored EngineHost.AgentId even
when resolving snapshot/actor-only references. Reserve also verifies peer before
opening its quota transaction. Unknown legacy STOP keeps native-ownership-only handling.
Literal 64-lowercase-hex container IDs must be returned unchanged by agent inspection;
names/short IDs may only resolve to a full ID at registration/inspection, not replace
an already bound literal ID. Active EngineSource rows enforce full IDs in the database;
pending target placeholders are permitted only while reserved/reconciliation_required.

There are no license or plan limits: registration and recovery depend only on
the source, the catalog and the agent. No cloud request is made.

## Units

Database usage = non-temporary PG registrations + active/reserved/reconciliation
EngineSources + nonterminal PG provision/import jobs without registered target.
MySQL/MariaDB/MongoDB/Cassandra full instance = one.
Server usage = Server rows + distinct EngineHost rows without ServerId binding.

Public routes: GET/POST /api/v1/engine-sources; PATCH /{sourceId} accepts only
storageConfigId and credentials; DELETE deactivates source, never deletes native
containers. All require active admin. DTO returns only safe identity/configuration
and hasCredentials boolean. Credentials is optional {username,password}, encrypted
as local Secret and never returned/logged/audited.
SourceHostInfo metadata contains registered HostId, Name and optional ServerId, with
a tenant-safe join and no Docker/cloud call during listing. Daemon identity stays
internal. Live host/inspection reads are authenticated, time-bounded and limited to
8192 response bytes; failures cannot substitute fabricated host/container identities.
