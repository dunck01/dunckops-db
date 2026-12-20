# Core provisioning

## Support matrix

| Engine | Empty target | Logical copy |
| --- | --- | --- |
| MySQL 8.0 / 8.4 | Native authenticated bootstrap | One database, InnoDB base tables only |
| MariaDB 10.11 / 11.4 | Native authenticated bootstrap | One database, InnoDB base tables only |
| MongoDB 6.0 / 7.0 / 8.0 | Authenticated native ping; empty logical database has no collections | Unsupported |

PostgreSQL preflight/import paths are unchanged. This is not a claim of support
for every source version, schema module, physical backup profile, or recovery path.
The MySQL physical-snapshot 8.4.11 profile is independent of this logical-copy matrix.

## MySQL and MariaDB copy

The source is authenticated with MySqlConnector before any target image pull,
target volume, or target container. Preflight reads native version/family,
selected database, database/table/column character sets and collations, schema
objects and grants. Native CLI source authentication and client-version checks
also run before the target. The target image is selected from the actual source
major.minor, not the caller's requested version: 8.0 never becomes 8.4 implicitly.
Patch releases may differ within that family; source/target native versions are returned.

Supported scope is a single database with at most 4096 InnoDB base tables.
Views, triggers, routines, events, sequences, non-InnoDB tables, cross-database
foreign keys, explicit tablespaces, external data/index directories and system
versioning are rejected before the target. Native table-option validation is
conservative; reserved words in a definition/comment can also cause rejection.
Source grants must expose unsupported schema modules: ALL PRIVILEGES on the
database/global scope, or explicit SELECT, SHOW VIEW, TRIGGER, EVENT and EXECUTE.
Role-only grants are not expanded; a filtered metadata view is not accepted.

Database/table/column collation support is deliberately bounded:

- utf8mb4: bin, general_ci, unicode_ci, unicode_520_ci.
- utf8mb3 / utf8: bin, general_ci, unicode_ci, unicode_520_ci with matching prefix.
- latin1: bin, swedish_ci, general_ci; ascii: bin, general_ci; binary: binary.
- MySQL utf8mb4 additionally: 0900_ai_ci, 0900_as_ci, 0900_as_cs, 0900_bin.
- MariaDB utf8mb4 additionally: uca1400_ai_ci, uca1400_as_ci, uca1400_as_cs.

Unsupported old families and unsupported encodings/collations fail before target
resources. Native identifiers allow letters, digits, underscore, dollar sign
(source table/database only) and internal hyphens. Identifiers are quoted;
CLI parameters are argument arrays, never interpolated shell commands.

The source connection holds a read-only transaction and shared metadata locks on
exported tables. These prevent concurrent DDL on those tables without blocking
normal InnoDB DML. Export uses --single-transaction, --quick and --skip-lock-tables.
New/unsupported schema objects are checked again after export; a changed source
schema or an unexpected target table set rejects success and cleans the target.
No source DDL, data updates, log flush, account creation or global settings are performed.

Source/target CLI credentials arrive through Docker attach stdin, then live in
0700 tmpfs / 0600 defaults-files. No source password goes in shell, process argv,
container environment or Docker logs. Dump stdout streams through a bounded
buffer into the native import stdin; no persistent plaintext dump/owned data
volume is used. Native diagnostics stay in tmpfs and only allowlisted failure
codes are returned. Both process exits, actual database authentication, version,
collation compatibility and imported table set must be verified before success.

## Native runtime images

Build each installed client from the matching native database family:

```powershell
docker build -f Dockerfile.engine-copy-runtime --build-arg ENGINE_IMAGE=mysql:8.0 -t dunckops-engine-copy-runtime:mysql-8.0 .
docker build -f Dockerfile.engine-copy-runtime --build-arg ENGINE_IMAGE=mysql:8.4 -t dunckops-engine-copy-runtime:mysql-8.4 .
docker build -f Dockerfile.engine-copy-runtime --build-arg ENGINE_IMAGE=mariadb:10.11 -t dunckops-engine-copy-runtime:mariadb-10.11 .
docker build -f Dockerfile.engine-copy-runtime --build-arg ENGINE_IMAGE=mariadb:11.4 -t dunckops-engine-copy-runtime:mariadb-11.4 .
```

`ENGINE_COPY_RUNTIME_IMAGE_PREFIX` defaults to `dunckops-engine-copy-runtime`.
`ENGINE_COPY_RUNTIME_VERSION` optionally selects exact release-suffixed tags:
<prefix>:<engine>-<major.minor>-<version>. Empty means development unsuffixed
tags. Capability inventory and native execution use the same resolver; configured
versions never fall back to an installed unsuffixed/legacy image.
Runtime images must already be installed on the Docker daemon. Missing runtime
fails before the target; this change does not modify deployment/release scripts.
The read-only capability endpoint inventories installed tags. Actual tools are
checked by preflight, so a mislabeled/incompatible image cannot produce success.

## Connection and port configuration

- `ENGINE_PROVISIONING_BIND_ADDRESS`: default 127.0.0.1 for every engine, PostgreSQL included; explicit operator IP required for remote publication. Applies to new databases; containers created before keep their published address. An application in another Docker network can join the database network instead of using a public port.
- `ENGINE_PROVISIONING_API_SHARED_NETWORK`: bundled Compose default true is explicit deployment configuration: API/Worker share the local Agent's Docker daemon and `dunckops-platform_default` with targets. It is not autodetection or connectivity proof. Keep the loopback bind for bundled deployment; set the flag false for remote or separate-Agent deployments and configure a reachable published bind/external host. Verify connectivity when overriding networks.
- `ENGINE_PROVISIONING_NETWORK`: optional operator Docker bridge name/ID. Fallback is BACKUP_RUNTIME_NETWORK, then the containerized agent's own single attached network. A host-process agent alone defaults to bridge. Multiple networks/custom hostname without an explicit trusted selection require operator configuration. Network existence and bridge driver are checked before target resources; callers cannot supply a network.
- `DOCKER_AGENT_EXTERNAL_HOST`: must match the operator's accessible published address; setting it alone does not expose a loopback-bound port.
- `ENGINE_COPY_SOURCE_LOOPBACK_HOST`: optional agent-side address override for source localhost. In a Linux agent container, default maps to host.docker.internal; host processes keep local loopback for native preflight. Native CLI helpers map loopback to host.docker.internal and add host-gateway.
- URI source accepts mysql:// / mariadb:// and sslmode. Key/value source uses MySqlConnectionStringBuilder. Custom certificate files and non-TCP transports are rejected before target resources until secure certificate mounting exists.
- Explicit TLS modes are not silently disabled. MySQL native clients honor None/Preferred/Required/VerifyCA/VerifyFull. MariaDB Required alone is rejected because CLI enforcement is not equivalent; use verified TLS. MariaDB VerifyCA uses the stricter native certificate/name verification. Loopback aliasing can fail verified hostname checks; supply a matching reachable DNS name.

Ports are ephemeral, not a fixed database-port range. The agent reserves a TCP
port, releases it for Docker's final binding arbitration, and retries up to five
times on a recognized bind collision. It never reloads/reuses a same-name target.
Docker transport uses the existing configured client/endpoint, including Linux socket transport.
Target containers, CLI preflight and copy helpers join the same selected bridge;
readiness uses the target IP on that bridge. Docker Compose's custom default
network therefore does not depend on cross-bridge traffic. Source container DNS
names must resolve on the same operator-selected network for both native clients.

## Protected first boot

Targets no longer persist privileged password values in Docker Config.Env.
MySQL/MariaDB use ROOT_PASSWORD_FILE and MongoDB uses ROOT_PASSWORD_FILE for its
official initializer. Only the fixed tmpfs path is stored in Env; requested SQL
users are created through native parameters, not USER_PASSWORD environment variables.
The fixed entrypoint receives base64-framed password bytes through Docker attach
stdin and writes a 0600 file under private 0700 tmpfs. Mongo hands ownership to
the official mongodb account before its entrypoint drops privileges.

Successful authenticated readiness/import removes the owned bootstrap secret
before success. Initialized data-directory markers let restart bypass secret
stdin and unset initializer-only FILE variables; tmpfs files are not retained
for restart. A stopped/exited target now aborts readiness promptly. Failure
cleanup removes only operation/company-owned targets and volumes, including tmpfs.

Every target volume has a fresh GUID name and company/operation labels. Existing
legacy same-name volumes are never selected. Initialization/import failure and
control-plane persistence failure request bounded cleanup; both container and
volume ownership are verified before deletion. Readiness is bounded to five
minutes, overall provisioning/copy to thirty minutes, cleanup to thirty seconds.
Failure responses include cleanupCompleted; cleanup/transport failure can still
require operator reconciliation. Never blindly retry an already dispatched create.

## Capability and result DTOs

Authenticated agent GET /api/engine-instances/capabilities publishes versions,
emptyProvisioning, logicalCopy, installed copyVersions, copyScope, schemaModules,
reason, operatorTlsPolicyRequired and productionReady. The existing control-plane
GET /api/v1/databases/provisioning-capabilities forwards this matrix read-only
when MULTI_ENGINE_OPERATIONS_ENABLED=true; frontend displays technical reasons separately.

Agent create request adds optional sourceConnectionString. Result contains
actual targetVersion, copyCompleted, sourceVersion, copyProof, volumeName and
operationId, never a password. copyProof includes native format/tool versions,
stream SHA-256, transferredBytes, encoding, collation and tableCount.
The public creation DatabaseInstanceDto adds optional TargetVersion and CopyProof
and fills existing CopyCompleted/SourceVersion; Version remains the native target
version. These fields describe this completed creation response, not persisted
copy history. ContainerId is set through the existing model method.
Direct control-plane creation returns 201 only after the verified agent result
and successful persistence. Unsupported/error responses must not trigger copy-success UI.

## Verified synthetic cases

Native single-database copies passed for MySQL 8.0.46 / 8.4.11 and MariaDB
10.11.19 / 11.4.13. Three seeded row hashes matched source and destination in
each family, including binary/null/punctuation data and hyphenated names.
Final verification also copied two tables with a foreign key into a differently
named database in every family. Six row hashes matched, including default
MySQL utf8mb4_0900_ai_ci, MariaDB 10.11 utf8mb4_general_ci and MariaDB 11.4
utf8mb4_uca1400_ai_ci (native collation aliases are handled explicitly).
Source hashes were unchanged after copy. Source-derived target major.minor
overrode a deliberately different requested version. Passwords with semicolons,
quotes/backslashes authenticated exactly; a larger 656881-byte export also
matched its 327680-byte blob hash across the bounded streaming pipe.

Native MySQL 5.7.44 and MariaDB 10.6.28 sources were rejected before target
resources. Wrong credentials, wrong family, MyISAM, views and unsupported utf16
collation likewise failed before a target volume. Cross-company cleanup was denied.
Mongo scoped copy was rejected without target creation.
An existing legacy deterministic volume labeled for a different synthetic company
remained untouched/unattached; the new target used a fresh owned GUID volume.
Same-name creation returned 409 without reloading/reusing the existing fixture.
All synthetic source/target containers and owned volumes were removed.
Docker-container agent verification also passed on isolated custom bridges:
MySQL 8.0/8.4 and MariaDB 10.11/11.4 empty creation plus copy used same-network
DNS and target IPs, with equal hashes and unchanged sources. Implicit own-agent
network and BACKUP_RUNTIME_NETWORK fallback were exercised; explicit
ENGINE_PROVISIONING_NETWORK overrode an intentionally missing fallback for Mongo.
Config.Env checks found only password-file paths; secrets were absent after
readiness. MySQL 8.4/MariaDB 11.4 restart authenticated without secret files.
Mongo 8.0.12 creation and restart authenticated the actual requested credentials
using stdin only.
