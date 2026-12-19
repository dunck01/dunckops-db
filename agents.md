# AGENTS.md

## 🚨 GLOBAL AGENT RULES
- **ABSOLUTELY NO UNAUTHORIZED COMMITS**: Never execute `git commit` or `git push` unless the user explicitly types a command asking you to commit. "Fix this" or "Apply changes" does not mean commit. Do not assume permission. Wait for explicit approval.

## Language and Style
- **IMPORTANT**: All interactions with the user must be in Brazilian Portuguese (pt-br).
- Keep answers short, direct, and practical. No chitchat or lengthy preambles.

## Product Pillars: Automatic, Verifiable Protection
### Current Engine Surface
- Supported engines: PostgreSQL, MySQL, MariaDB, MongoDB and Apache Cassandra. SQL Server and Oracle were removed (code, schema and catalog); do not reintroduce dormant paths or opt-in flags. A future integration starts from scratch.
- Apache Cassandra 5.0 (single node) is a public engine like MySQL/MariaDB/MongoDB: gated only by `MULTI_ENGINE_OPERATIONS_ENABLED` (agent). Protection: keyspace snapshot (nodetool), restore verification on an isolated node, commitlog collection and PITR (`infra/docker/cassandra-operations/runtime.py`, `apps/docker-agent/CassandraOperations.cs`). Limits: no counters/materialized views/triggers/UDF/UDA; PITR coverage needs two closed commitlog segments.
- Restore is always into a NEW managed database (`EngineDatabaseRestoreJobs`, op `restore-into`): Cassandra, MySQL, MariaDB and MongoDB restore the latest verified snapshot or a UTC instant inside the native window (`EnginePitrReader` + agent `collection-status`), load it, prove equality (dataset fingerprints) and only then start protection. MySQL/MariaDB/MongoDB windows use an exclusive cut. Binlog/oplog chains that fail on DDL, restarts, purged logs or transactions are renewed automatically (`ReconcileCassandraCollections`); an agent busy (409) defers protection instead of dead-lettering.
- PostgreSQL time-based PITR is admitted only with native proof (`PostgresPitrCoverage`: base LSN/timeline from WAL-G metadata + unbroken checksum-verified segments from the base start); the agent replays to the archive end when no commit follows the target (`recovery ended before configured recovery target`).
- Remote (SSH) dedicated agents run PostgreSQL and, from 2026-11, empty MySQL/MariaDB/MongoDB/Cassandra databases created on that server (`DatabaseProvider.RemoteAgent`, `RemoteEngineProvisioner`): the agent turns native engines on by itself (`RemoteAgentDefaults`, runtime images of its own release by tag, network `dunckops-engines`). Backup, PITR, verification, restore (on the same server) and deletion go through the agent tunnel; direct control-plane connections (SQL client, metrics, connection tests) are refused (`database.remote_direct_connection_unavailable`). No copy/import into remote databases yet.
- External / cloud-managed databases (RDS, Cloud SQL, Atlas: registered as `External` without server, flag `database_instances.logical_backup_only`; managed databases inside a DunckOps PostgreSQL are `External` too and are protected by that server database: no own scheduled/manual physical backup or WAL settings, `ManagedClusterDatabase`) get scheduled logical dumps (`LogicalBackupService`, agent `LogicalBackups.cs`, `Docs/logical-backups.md`) for PostgreSQL, MySQL, MariaDB and MongoDB: encrypted to any storage destination, weekly proof restore, restore into a new managed database. No PITR is claimed for them.
- Public engines are always enabled: `MULTI_ENGINE_OPERATIONS_ENABLED` and `PHYSICAL_SNAPSHOTS_ENABLED` default to `true` and installers/updater force them on. When an engine cannot be offered (e.g. offline without images), the UI must say exactly what is missing (`missingImages` from the agent capabilities).
- Default storage: new installations (from 0.1.188) run no bundled MinIO; each project gets "Disco local" (`StorageProvider.Local`, volume mounted at `/backups`, NAS via `DUNCKOPS_BACKUP_NFS`) from `StorageFallbackHelper.GetDefaultStorage`. Installations whose `.env` has `LOCAL_MINIO_*` keep their MinIO through the compose profile `minio` (`install-ports.sh`: `configure_bundled_minio_profile`, run by install/update). Never remove it from an install that has it.
- Remote agents over SSH: `publish-local.ps1` signs `releases/vX.Y.Z/agent-release-envelope.json` (GHCR anonymous digest of `dunckops-docker-agent`, 90-day validity) with the private key from `AGENT_RELEASE_SIGNING_KEY_B64` in the gitignored `.env` or `~/.config/dunckops/agent-release-signing-key.pem` / `AGENT_RELEASE_SIGNING_KEY_FILE`; never in Git. The public key `infra/offline/agent-release-public.pem` is the built-in trust anchor in `AgentReleaseApproval.cs`; rotate both together with `infra/scripts/rotate-agent-release-key.sh <key-id>` (publish-local reads the key id from the C# file). Forks publish with `REGISTRY_OWNER=<owner>` (the agent image bakes it in; see `Docs/deploy/self-hosted.md`). `install.sh`/`update.sh` place the envelope in `./agent-release/` (mounted read-only into API/Worker); absent or expired envelope falls back to manual approval (preloaded image only).

- **Purpose**: DunckOps is a backup and point-in-time recovery management product. The repository name reflects its PostgreSQL origins; it does not mean that PostgreSQL's mechanisms or recovery guarantees apply to every engine.
- **Protection by default**: When the product creates, clones, imports, or adopts an existing containerized database, the intended end-to-end workflow must automatically provision and configure the supported backup and recovery protection for the resulting managed database. Do not inherit disabled protection from the source as the default for the destination. A logical copy alone is not completion of the protected-database workflow.
- **Engine-specific implementation**: Determine the engine, version, topology, privileges, licensing, storage, native backup and log requirements, and actual supported capabilities before choosing the workflow. Use the engine's own mechanisms; PITR, continuous logs, or specific recovery features must not be promised when unavailable or not verified. An unsupported or unvalidated scenario must remain visibly blocked or limited, never reported as protected.
- **PostgreSQL baseline**: For a managed PostgreSQL destination, automatically configure the applicable backup policy, WAL archiving, validated storage and required runtime; perform any authorized restart when required; establish a verified base backup and verify actual WAL archival and continuity as required by the claimed recovery capability. A configuration flag or a successful copy alone is not evidence of working backup or PITR.
- **Respect existing databases and consent**: Adoption of an existing container or changes to an existing source can require configuration changes, restarts, privileges, storage, additional I/O, downtime, or external costs. Show the impact and obtain the required explicit consent before those effects. Never silently restart or alter a source or an unrelated resource, and respect stricter task-specific safeguards. If the user has not authorized an effect, leave that step pending and explain the blocker instead of bypassing it.
- **Truthful lifecycle and failure**: Separate copy/import success from protection readiness. Report success for the full workflow only after its required protection is verified. If protection fails or its outcome is uncertain, preserve the destination and evidence, clearly show the incomplete protection and safe next action, and do not claim PITR readiness. Do not automatically delete a successfully copied destination, erase data, release an uncertain reservation, or repeat an uncertain remote mutation. Reconcile first.
- **Usability and security**: Authorized users must have a clear way to find and copy the engine-appropriate connection information for a managed database. Treat credentials as secrets: use explicit authorized reveal/copy, do not expose them in ordinary list/detail payloads, logs, screenshots, or errors, and distinguish a template from usable credentials. Do not sacrifice confidentiality to restore a convenience feature.
- **Mandatory review**: Before changing database onboarding, creation, cloning, import, container adoption, backups, recovery, connection details, or their UI, inspect the affected engine's complete workflow against these pillars, including partial failure and recovery. State verified results and limitations accurately; do not silently change product guarantees or weaken protection to make a workflow appear successful. These pillars describe required product behavior, not proof that every existing path implements it today.

## Product Localization
- The product supports Brazilian Portuguese (`pt-BR`) and English (`en`). Every new or changed user-facing error, validation, warning, status message, and UI string must support both languages.
- Use the existing frontend translation system and backend message catalogs. Add or update both translations in the same change; never assume arbitrary dynamic text is translated automatically.
- Keep machine-readable error codes stable and language-independent. Resolve public messages using the request language and forward `Accept-Language` across API calls.
- Unknown errors must use a safe localized fallback. Never expose raw exceptions, database/provider diagnostics, tokens, credentials, or key material as user-facing messages.
- Agent protocol codes and technical logs may remain language-independent; translate messages at the API/UI boundary. Verify affected flows in both languages. User communication remains exclusively in pt-BR.

## Multi-Engine Isolation & Terminology
- **Engine Isolation**: Every supported database engine (PostgreSQL, MySQL, MariaDB, MongoDB, Apache Cassandra) must be treated as a first-class citizen with its own native concepts, workflows, and terminology.
- **Zero Cross-Engine Concept Leaks**: Never leak engine-specific concepts, terms, or tooling across engines. Never reference PostgreSQL, WAL, or WAL-G when discussing, configuring, or displaying UI/API messages for MySQL, MariaDB, MongoDB or Cassandra.
- **Native Ecosystems**: Each engine must strictly use its native vocabulary:
  - MySQL / MariaDB: Binlog, GTID, Percona XtraBackup, Mariabackup.
  - MongoDB: Oplog, Replica Sets, mongodump.
  - PostgreSQL: WAL, basebackup, WAL-G.
  - Apache Cassandra: keyspace, CQL, SSTables, nodetool snapshot, commitlog archiving, replication factor, datacenter/rack.
- User-facing UI, documentation, warnings, error messages, and agent communication must strictly contextualize actions using only the terminology and native architecture of the active engine.
- **Engine-Native Connection Strings**: Every engine must use strictly its official driver connection string format. Never convert, transform, or prefix connection strings across engines (e.g. never prepend `postgresql://` or assume `Host=` for Cassandra):
  - **PostgreSQL**: `Host=<host>;Port=<port>;Database=<db>;Username=<user>;Password=<password>;` ou URI `postgresql://<user>:<password>@<host>:<port>/<db>`.
  - **MySQL / MariaDB**: `Server=<host>;Port=<port>;Database=<db>;User Id=<user>;Password=<password>;` ou URI `mysql://<user>:<password>@<host>:<port>/<db>`.
  - **MongoDB**: `mongodb://<user>:<password>@<host>:<port>/<db>?replicaSet=rs0&authSource=admin` (Strictly URI format).
  - **Apache Cassandra**: `Contact Points=<host>;Port=<port>;Username=<role>;Password=<password>;Default Keyspace=<keyspace>;` (DataStax C# driver format; never a URI or another engine's keys).
- **Mandatory Pattern Verification**: When designing, modifying, or refactoring any feature (connection testing, schema inspection, backup/restore, connection strings, clone/branching, UI labels, or diagnostics), always check and enforce the native pattern of the target engine before generating or modifying code.

## Architecture & Monorepo Boundaries
- This is a `pnpm` workspace containing a Node/React frontend (`apps/web`) and .NET C# backends (`apps/api-dotnet` and `apps/docker-agent`).
- **Do not introduce npm/yarn lockfiles**. Always use `pnpm install` or `pnpm` scripts.
- **Control Plane Backend (DDD + CQRS)**: Split across `Domain`, `Application`, `Infrastructure`, `Api`, and `Worker` in `apps/api-dotnet`.
  - HTTP Routes: Defined in `DunckOps.Api/Endpoints/*` as `IEndpoint`. Do not embed business logic here; dispatch MediatR Commands/Queries.
  - Background Tasks: Hangfire is configured to run inside `DunckOps.Worker`.
- **VPS Agent (`docker-agent`)**: A standalone C# Minimal API (`apps/docker-agent`) deployed directly on the target VPS. It manages local Docker containers, pinned-release updates, metrics collection, and triggers WAL-G backup executions.
- **Frontend**: React/Vite in `apps/web`. API calls must be encapsulated in `apps/web/src/hooks/*` using the client at `src/lib/api.ts`.
- **Contracts**: Shared DTOs / types are kept in `packages/contracts`. Do not use relative imports across app boundaries.

## Code Map (keep updated when moving/adding top-level areas)
Backend `apps/api-dotnet/` (request flow: Endpoint -> MediatR Command/Query -> Interface -> Infrastructure service):
- `DunckOps.Api/Endpoints/<Area>Endpoints.cs`: HTTP routes (`IEndpoint`). Error localization: `Api/Helpers/ErrorLocalization.cs`.
- `DunckOps.Application/{Commands,Queries}/<Area>/`: handlers + validators. Areas: Backups, Restores, BackupPolicies, EngineJobs, EngineOperations, EngineSources, EngineCatalog, PhysicalSnapshots, ControlPlane, Companies, Identity, Auth, Alerts, Notifications, Metrics, SqlClient, Support, Admin.
- `DunckOps.Application/Interfaces/`: ports implemented in Infrastructure. `Application/Jobs/`: Hangfire jobs (scheduler, retention, integrity, PITR gap, restore drill, metrics). Localized text: `Application/Common/Helpers/LocalizedText.cs`.
- `DunckOps.Domain/{Entities,Enums}/`: entities and enums.
- `DunckOps.Infrastructure/Adapters/<Engine>Adapter.cs`: per-engine connection/diagnostics (`EngineAdapterRegistry`, `EnginePreflight`).
- `DunckOps.Infrastructure/Services/`: orchestration. Key: `ControlPlaneOrchestrator`, `EngineJobExecutor`/`EngineJobAdmission`, `EngineInitialProtectionJobs`, `RemotePostgres*` (PG backup/WAL/restore/recovery), `ServerAgent*`/`AgentPreparation*` (remote server agent lifecycle), `StorageService`.
- `DunckOps.Infrastructure/Runners/`: `DockerAgentRunner`, `SshRunner`, `EngineOperationRunner`, `PhysicalSnapshotRunner`. `Data/`: `ApplicationDbContext`, `Configurations/`, `Migrations/`.
- `DunckOps.Worker/Services/`: recurring job registration, `RemotePostgres*Pump`, agent connection monitor, host metrics.
- Tests: `DunckOps.{Api,Application,Infrastructure}.Tests/`.
Agent `apps/docker-agent/` (runs on the VPS): `Program.cs` routes; `EngineProvisioning.<Engine|Flow>.cs` partials; `<Engine>Operations.cs`; `PhysicalSnapshots.cs`; `SystemUpdates.cs` + `update-runner.sh`.
Frontend `apps/web/src/`: `pages/` (routes), `components/` (feature panels; `ui/` primitives), `hooks/` (all API calls via `lib/api.ts`), `lib/i18n.ts` + `lib/messages.ts` (pt-BR/en), `lib/engineAvailability.ts` (public engine gate).
Site `apps/site/`: public static site (landing, getting started, legal), pt-BR/en catalogs in `src/lib/*Translations.ts`; claims must match the support matrix. Shared: `packages/contracts/src/` (DTO types). Runtime images: `infra/docker/<runtime>/` + root `Dockerfile.*`. Install/update/release scripts: `infra/scripts/`. Docs: `Docs/` (engine operations, runbooks, architecture).

## Agent Skills (`.agents/skills/`)
Shared by Codex, Antigravity, Grok, Claude Code (`.claude/skills` links here) and any Agent Skills tool. Tools without skill support: open the `SKILL.md` listed below before the matching task.
- `vm-lab`: operate the lab VM (state, control DB SQL, API with session+CSRF, safety rules, known traps). Lab values in gitignored `.env.lab`.
- `deploy-vm`: build local images and deploy them to the lab VM for retesting.
- `engine-map`: where native-engine/PostgreSQL protection, PITR, verification, errors, tokens and recurring jobs live.
- `test-round`: test round workflow and templates (test prompt, report, fix plan, closing plan).
- `i18n-check`: find text missing pt-BR/en (`--changed` before a commit).
- `release-check`: pre-commit/pre-release checklist and publish flow.

## Open Source Scope
- DunckOps is open source under Apache-2.0 and fully self-hosted. There is no license, plan, entitlement, quota or commercial service: every feature is available to every installation.
- Never add license checks, plan gates, phone-home calls, telemetry, billing or upsell UI. A limit must come from a real technical constraint, configuration or capacity, never from a commercial tier.
- Donations (GitHub Sponsors) appear in the panel only as static links: the heart icon in the header and the open source note in the version panel (`Header.tsx`), hidden with `DUNCKOPS_HIDE_SUPPORT_LINKS=true`. Never a tab, banner, pop-up, reminder, counter or click tracking, and sponsoring never unlocks anything.
- The first owner is created at `/setup` by the first visitor (optional `DUNCKOPS_SETUP_TOKEN` closes that window); all users are local accounts.
- Public distribution: images on GHCR and installer/update assets at `get.dunckops.com` (published by the release), whose landing is `apps/site` (published separately with `pnpm site:publish`), offline bundle attached to the GitHub Release. Contributions follow `CONTRIBUTING.md`; never commit secrets, lab addresses or personal data.

## Key Developer Commands
Prefer these executable `pnpm` scripts over guessing standard CLI commands:
- **Dev Servers**: `pnpm dev:web`, `pnpm dev:api`, `pnpm dev:control`
- **Local Infrastructure**: `pnpm local:up`, `pnpm local:down`, `pnpm local:reset`, `pnpm local:logs`
- **EF Core Migrations**: ALWAYS use the NPM script wrappers. Never hand-create migration files or use raw `dotnet ef` unless the wrappers fail.
  - Add Migration: `pnpm db:migration <Name>`
  - Apply to DB: `pnpm db:update`
  - Revert DB: `pnpm db:rollback`
  - Remove Migration: `pnpm db:remove`
- **Releases**: automatic from `main` via GitHub Actions (see CI/CD below); `pnpm release:next` is the local fallback (same pipeline: bump, build, push images, publish).
- **Validation**: `pnpm contracts:check`, `pnpm secrets:check`, `pnpm ci:local`
- **CI/CD (GitHub Actions, `.github/workflows/`)**: `ci.yml` validates every PR (same steps as `pnpm ci:local`, via `validate-local.ps1`). `release.yml` runs on every push to `main`: CI, then, if a `feat`/`fix`/`perf` commit landed since the last tag, publishes the next patch automatically (`release-next.ps1 -SkipLocalCi`) and republishes the landing when `apps/site` changed; "Run workflow" allows minor/major or a forced release. Secrets live in the `release` environment (main only): `AGENT_RELEASE_SIGNING_KEY_B64`, `DIST_DEPLOY_KEY` (write deploy key of `dunck01.github.io`), optional `GHCR_TOKEN`. So commit types matter: `docs`/`chore`/`refactor`/`test` never release. `codeql.yml` and `.github/dependabot.yml` cover security. `pnpm release:next` stays as the local fallback.
- **Cross-platform scripts (Windows + Linux)**: pnpm scripts call `.ps1` via `node infra/scripts/run-ps.js <script>` (picks `pwsh`, falls back to `powershell.exe` on Windows). Never call `powershell.exe`/`cmd.exe` directly; use `/` in paths and `Join-Path`; guard Windows-only code with `$env:OS -eq 'Windows_NT'`.

## Engineering Quirks & Rules
- Read queries should use EF `.AsNoTracking()` unless entity mutation is explicitly required.
- Use `DateTime.UtcNow` for operational timestamps, never local time.
- Modifying `docker-agent` versioning or updates requires understanding `AppVersionResolver` and `GetUpdateStatusQuery` (which parses `get.dunckops.com/version.json`).
- **Automated Tests**: Do not create or modify automated tests unless explicitly requested. Prefer verifying fixes via build/lint (`dotnet build`) or smoke testing.
- **Functional verification happens on the lab VM, not on local dev**: local dev (`dotnet run`, rootless Podman) hides uid/permission, install/update and fresh-volume bugs. Reinstall with `pnpm lab:reset` (`-- --local` for the working tree) and run `pnpm lab:smoke` (`test-round` skill) before declaring a backup/restore/storage/install change done.
- **Token economy**: Use the Code Map plus LSP (go-to-definition/references) and targeted Grep/Glob; avoid broad scans. EF `*.Designer.cs`/`*ModelSnapshot.cs`, lockfiles and images are excluded from search via `.ignore`; open them only when the task requires it.
- **Commits**: Never commit code without explicit user approval or if explicitly requested in a previous step.
