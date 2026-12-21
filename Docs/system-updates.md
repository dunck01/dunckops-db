# Platform Updates

The dashboard requests an explicit `X.Y.Z` target. The API requires company
admin/owner authorization, audits the request, and rate-limits submission. The
Agent independently confirms the target against the official HTTPS version
manifest without redirects. Downgrades, `latest`, arbitrary URLs, image names,
and host paths are not accepted by the update endpoint.

## Execution

- Dashboard updates support the standard `/opt/dunckops` installation with the
  production and Docker operations Compose files. All four platform containers
  must belong to the same expected Compose project and installation root.
- A separate, retained helper uses the currently running Agent's immutable local
  image ID. That image includes Docker CLI, Compose, Bash, and curl. No Watchtower
  or independently published updater image is involved.
- The helper binds the Docker socket and installation root only for this job.
  The long-lived Agent does not mount the installation `.env`.
- Update scripts and Compose assets come from the official public distribution
  at `https://get.dunckops.com/releases/vX.Y.Z/`, not private GitHub source or
  mutable latest assets. Repository-relative paths are preserved, including
  `infra/scripts/`. Installations need no GitHub credentials.
- A private pre-update backup captures the control-plane PostgreSQL dump (SHA-256
  verified), `.env`, the Compose files, the signed agent approval and the
  installed release (`VERSION`). The local backup volume is not copied: an update
  never changes it. Only the newest backup of each of the last two installed
  releases is kept. Existing secrets remain unchanged; only the release pin is
  replaced atomically.
- After a verified update, DunckOps images of older releases are removed; the new
  and the previous release stay, so a rollback needs no download. Images used by
  any container are kept.
- All required images are pulled before restart. Platform image version labels
  are checked before and after restart. PostgreSQL, MinIO, and customer database
  containers are not stopped or recreated by the platform restart.
- API and Agent restart first. Worker and web restart after API readiness.
- The dashboard polls across API/Agent restarts. Acceptance is not completion;
  reload requires completed status and the API reporting the approved version.

## Status And Recovery

The `dunckops-release-updater` container is not auto-removed. Its private
`/update-status.json` survives API, Agent, and Docker daemon restarts. The Agent
reads only this bounded JSON file through Docker archive APIs and returns
allowlisted public fields: operation ID, target version, state, and code.
Updater output remains in private `/private/update.log`, not the status response
or Docker logs. Access requires existing Docker host administrative privileges.

States: `queued`, `backup`, `pulling`, `restarting`, `completed`, `failed`, and
`completion_unknown`. An interrupted helper is never reported as completed.
Before the first update, the Agent returns HTTP 204 (no operation); the API
reports `operation: null` and `operationStatusAvailable: true`.
The fixed container name and installation lock prevent concurrent execution.
Do not prune the retained helper while investigating an update.

Failure before restart restores the original `.env` and Compose configuration.
Failure after restart retains the target configuration and backup for operator
inspection. Database migrations and dumps are not automatically rolled back.
After an abrupt interruption, inspect the helper, running service versions,
backup evidence, and `.platform-update-lock` before permitting another update.

Nonstandard paths or Compose overlays require an operator-driven CLI update;
the dashboard fails closed rather than guessing host mounts.

## Bootstrap From Older Releases

Published v0.1.117 and earlier still contain the Watchtower implementation.
Their dashboard cannot install this code by updating the old pinned image.
After a release containing this fix is explicitly published, perform one
operator-approved CLI update using that release's updated `update.sh` and
`backup-before-update.sh`, with `--version X.Y.Z`. Subsequent dashboard updates
use the new helper. Running an older installed `update.sh` does not provide
these guarantees.
The bootstrap scripts must be downloaded from the published version's public
`infra/scripts/` directory. Verify HTTP 200 before executing the CLI update;
private GitHub raw URLs return 404 without authentication. The blocked v0.1.118
bootstrap must be replaced by a newly published corrective release, not retagged.
The publisher passes `APP_VERSION` to API, worker, web, and Agent builds so the
new release's four image labels match its version. Existing published images
with `unknown` labels are not retagged or exempted from validation.

## Publishing Runtime Assets

`infra/scripts/publish-local.ps1` publishes three production Compose files and
five helpers (`update.sh`, `rollback.sh`, `backup-before-update.sh`,
`install-ports.sh`) under `releases/vX.Y.Z/` in the public
distribution repository. Only this explicit allowlist is copied: no `.env`,
credentials, or private keys. Unused legacy PostgreSQL build assets are excluded.
A nonempty version directory is rejected before builds and again before copying;
publish a new version instead of overwriting existing assets. The version folder
and `version.json` are staged in the same distribution commit. Existing root
installer and `scripts/` publication remains compatible.

This change does not publish a release, alter a VM, or authorize deployment.

## Rollback

`./scripts/rollback.sh` returns to the release installed before the last update
(or `./scripts/rollback.sh X.Y.Z`, an older release that still has a pre-update
backup). It compares the control database's EF migration history with the
backup's:

- Same schema: only api, worker, web and docker-agent change release; nothing
  recorded after the update is lost.
- The newer release migrated the control database: the old release cannot run on
  it. The script stops and explains; with `--restore-control-db` it saves the
  current control database to `backups/pre-rollback-*`, restores the pre-update
  dump and starts the old release. Panel records made after the update are lost;
  customer databases and storage files are not touched. A failed restore puts the
  saved database and the newer release back.

Customer databases, MinIO and the control-database container are never stopped.
Remote (SSH) agents keep their release. `--yes` skips the confirmation prompt.

The panel offers the same rollback to the owner (version menu in the header,
"Return to release X") when the previous release's images are on the server. The
Agent starts the updater container in rollback mode, which runs the
installation's own `scripts/rollback.sh --yes`. Exit code 2 becomes state
`blocked` (`rollback_needs_control_db_restore`): the panel explains the loss and a
second, typed confirmation runs it with `--restore-control-db`. Exit code 3
becomes `aborted` (`rollback_not_changed`: stopped before changing anything).
