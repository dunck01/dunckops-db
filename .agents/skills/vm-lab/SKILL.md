---
name: vm-lab
description: Operate the DunckOps lab VM (Multipass) safely - check its state, run SQL on the control database, call the API with session+CSRF, run commands inside the VM. Use for any test, diagnosis or measurement on the lab VM.
---

# DunckOps lab VM

## Setup
Lab values live in `.env.lab` at the repo root (gitignored by `.env.*`; lab-only credentials). Required keys:
`LAB_VM`, `LAB_IP`, `LAB_PANEL` (e.g. `http://<ip>:9000`), `LAB_USER`, `LAB_PASSWORD`, `LAB_COMPOSE_DIR`, `LAB_DEMO_DATABASES` (comma list).
If the file is missing, ask the user for the values; never invent or commit them.

## Commands (Node, works on Linux and Windows)
```bash
node .agents/skills/vm-lab/scripts/lab.mjs state                    # services, image, memory, disk, docker df, demo DBs + last collector, jobs 24h
node .agents/skills/vm-lab/scripts/lab.mjs psql "select ..."        # control DB (pitr), read-mostly
node .agents/skills/vm-lab/scripts/lab.mjs api GET /projects        # fresh login + CSRF per call; prints HTTP status and body
node .agents/skills/vm-lab/scripts/lab.mjs api POST /path '{"k":1}'
node .agents/skills/vm-lab/scripts/lab.mjs exec "docker logs --since 5m dunckops-worker | tail -50"
```
API tokens (`Authorization: Bearer dko_...`) skip CSRF but are refused (403 `api_key.session_required`) on account, member, company and admin routes.

## Hard rules
- Demo databases in `LAB_DEMO_DATABASES` are untouchable: read only. No delete, restore, data change, protection rerun or stop unless the user authorizes it in the current task.
- Destructive tests only on disposable databases inside a disposable project (e.g. `Teste <tema>`); delete everything you created at the end (DB with container removal, volumes, tokens, members, temp files).
- Changing dates (`created_at`, `"CreatedAt"`) or inserting rows by SQL is allowed only on rows of your own disposable databases.
- Never raise the VM RAM or stop the Cassandra demo database without asking. Cassandra verification needs >= 1.5 GiB free: run one heavy native operation at a time.
- Kill processes inside the VM by PID. Never `pkill -f` inside `multipass exec` (it can match and kill the exec itself).
- Compose only with the two files install.sh writes: `docker compose -f docker-compose.prod.yml -f docker-compose.docker-ops.prod.yml` (in `LAB_COMPOSE_DIR`). Any extra `-f` changes the compose labels and the panel updater refuses the install (`unsupported_installation_metadata`).

## Reinstall like a customer (`lab-reset.mjs`)
```bash
node .agents/skills/vm-lab/scripts/lab-reset.mjs                    # wipe + official install.sh, latest published release
node .agents/skills/vm-lab/scripts/lab-reset.mjs --local            # same, then working-tree compose files + images on top
node .agents/skills/vm-lab/scripts/lab-reset.mjs --version 0.1.183  # older release, to test the panel updater afterwards
```
Keeps only `/opt/dunckops/.env` and the `dunckops-db-data` volume (owner, lab user: no manual setup). Removes managed databases, their volumes, the backups and MinIO volumes, compose files and scripts, so every volume is new like on a customer VM. Refuses while projects exist (`--force` overrides). `--local` limit: the release's `backups-init` creates the volume first and the working-tree one runs on top; init logic that only matters on the very first run still needs a published release.
- Do not put passwords or full tokens in reports or screenshots.

## Known traps (not product bugs)
- `multipass transfer` (snap) cannot read `/tmp`: stage files in `$HOME`. `multipass exec ... < file` truncates large input; transfer, then `docker cp`.
- Control DB: tables snake_case; engine tables use quoted PascalCase columns (`engine_snapshots."CreatedAt"`, `engine_actors."State"`). `database_instances.engine`: 0 postgresql, 1 mongodb, 2 mysql, 3 mariadb, 5 cassandra.
- The `app` user inside managed PostgreSQL is a bootstrap superuser: `REVOKE` does not make a table unreadable.
- MySQL recursive CTE > 1000 rows needs `SET SESSION cte_max_recursion_depth`; MariaDB `max_recursive_iterations`.
- DDL after native collection started ends the chain; renewal is automatic within minutes. Cassandra announces a PITR window only after 2 closed commitlog segments (~16 MB of writes).
- Hangfire recurring jobs are listed in `apps/api-dotnet/DunckOps.Infrastructure/RecurringJobRegistration.cs` (UTC). The lab account cannot trigger them from the dashboard: plan waits.
- Memory per container: `node .../lab.mjs exec "/home/ubuntu/ram.sh dunckops-api dunckops-worker dunckops-web dunckops-docker-agent dunckops-postgres dunckops-minio"`.

To ship code changes to the VM, use the `deploy-vm` skill.
