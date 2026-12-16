---
name: deploy-vm
description: Build DunckOps images (api, worker, web, docker-agent) from the working tree and deploy them to the lab VM for retesting before any commit or release. Use after code fixes that must be validated on the VM.
---

# Deploy local images to the lab VM

Fixes are retested on the lab VM with locally built images before commit/release. Requires `.env.lab` (see the `vm-lab` skill).

## Run
```bash
dotnet build apps/api-dotnet/DunckOps.slnx            # 0 errors first; also `pnpm --filter web build` when web changed
node .agents/skills/deploy-vm/scripts/deploy.mjs api worker          # only the services you changed
node .agents/skills/deploy-vm/scripts/deploy.mjs web --skip-build    # reuse an image already built
```
Which services to ship:
- `apps/api-dotnet/**` (Application, Infrastructure, Domain) -> `api` and `worker` (both run that code).
- `DunckOps.Api/**` only -> `api`; `DunckOps.Worker/**` only -> `worker`.
- `apps/web/**` -> `web`. `apps/docker-agent/**` -> `docker-agent`.
- Runtime images (`infra/docker/*`, `Dockerfile.*-runtime`): `mysql-operations-runtime`, `mariadb-operations-runtime`, `mongo-operations-runtime`, `cassandra-operations-runtime`, `engine-artifacts-runtime` are built and loaded only (no restart); the agent uses them on the next operation. Other runtimes: by hand the same way.

The script retags images to the VM's `DUNCKOPS_VERSION`, saves ONE image per archive, transfers via `$HOME`, loads, runs `compose up -d` for those services only, prints status and image IDs, and prunes dangling images.

## Check after deploy
- Every listed container `Up` (api `healthy`), and the printed image IDs all different. Same ID on two services = wrong image loaded: redeploy at once (a crash-looping web or a worker running API code).
- `node .agents/skills/vm-lab/scripts/lab.mjs state`: demo native databases still `collecting`/`running`, no new `Failed` jobs.

## Cautions
- Restarting `worker` interrupts running jobs (protection, verification, restore). Deploy when none of your test jobs are mid-flight, or expect the reconciler to resume them.
- Never `docker image prune -a` or `docker volume prune` on the VM: demo databases live there. The script only removes dangling images.
- No commit, push or release as part of a deploy.
