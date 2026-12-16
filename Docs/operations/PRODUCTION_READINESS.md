# Production Readiness

## Release Gate

Run `pnpm release:gate`. A release is blocked by build/test failure, a high or critical dependency vulnerability, a secret finding, a failed local smoke check, or whitespace errors.

## Recovery Evidence

- Every completed full backup must have `manifest_sha256`, `artifact_count`, `size_bytes`, and `integrity_verified_at`.
- Restore drills only consume full backups with a verified manifest.
- PITR is healthy only with at least two current WAL objects with SHA-256 evidence and no physical gap.
- Replicas are accepted only after size and SHA-256 verification and are revalidated periodically.

## Control Plane

Before an update, run `infra/scripts/backup-before-update.sh`. Verify the resulting dump with `infra/scripts/verify-control-plane-backup.sh <directory>`. Keep the encrypted `.env`/key material outside the application host and test recovery quarterly.

## SLOs

| Signal | Objective | Release/incident gate |
| --- | --- | --- |
| Backup success | >= 99.5% over 30 days | page below 99% |
| Manifest verification | 100% of completed full backups | any unverified completed backup |
| WAL checksum coverage | 100% of retained WAL | below 99.9% |
| Replica checksum coverage | >= 99.9% within 30 minutes | stale for 60 minutes |
| Restore drill success | >= 99% over 30 days | latest drill failed or older than 36h |
| RPO | configured target per database | confirmed breach |
| RTO | p95 within configured operational target | two consecutive breaches |

Metrics: `dunckops_backup_integrity_checks_total`, `dunckops_restore_drills_total`, `dunckops_backups_total`, `dunckops_restores_total`, and `dunckops_alerts_fired_total`.

## Load And Chaos Matrix

Validate on the test VPS, never directly in production:

1. Catalog sizes of 10k, 100k, and 1M WAL objects; record scanner p95, memory, storage API calls, and database query count.
2. Backlogs of 100, 1k, and 10k backup/restore jobs; verify bounded batches, no starvation, and idempotent alerts.
3. Interrupt primary storage, replica storage, worker, database, DNS, and credentials separately.
4. Corrupt and delete one WAL and one replica object; status must fail closed and recopy only after validated evidence.
5. Kill a restore drill midway and retry it; temporary resources must be isolated and cleaned up.

Automated entry points:

- `pnpm e2e:recovery -- -ApiUrl <url> -Token <jwt> -DatabaseId <id>` runs a real restore drill and verifies that PITR evidence is updated.
- `pnpm load:api -- -ApiUrl <url> -Token <jwt> -DatabaseId <id> -Requests 1000 -Concurrency 20` enforces a configurable p95 limit.
- `pnpm chaos:local -- -Scenario worker -DurationSeconds 30 -ConfirmChaos LOCAL-ONLY` pauses one local dependency, always resumes it in `finally`, and requires the stack health check to recover.

## Canary And Rollback

1. Deploy to the test VPS and require 24 hours without SLO breach.
2. Deploy to one canary installation for 48 hours, then 10%, 50%, and 100%.
3. Stop progression on any critical alert, checksum regression, drill failure, or migration error.
4. Roll back application images first. Database rollback is only allowed when the generated down migration is proven safe and no new-format data has been written.
5. Re-run the control-plane restore verification and one full PITR drill before closing the rollout.
