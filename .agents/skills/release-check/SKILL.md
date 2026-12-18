---
name: release-check
description: Pre-commit and pre-release checklist for DunckOps self-hosted - builds, local CI, i18n, git status against the test round report, VM retest evidence, and the publish flow to dunck01.github.io. Use when the user asks to prepare a commit or a release.
---

# Before commit / release

Never `git commit`, `git push` or release without an explicit request in the current message. This checklist only prepares and reports.

## 1. Validate
```bash
dotnet build apps/api-dotnet/DunckOps.slnx                 # 0 errors, no new warnings
dotnet build apps/docker-agent/DunckOps.DockerAgent.csproj  # when the agent changed
pnpm --filter web build
node .agents/skills/i18n-check/scripts/i18n-check.mjs --changed
pnpm ci:local                                               # lint, tests, local image builds; never edit a failing test to pass
```

## 2. Reconcile the change set
- `git status --short` and `git diff --stat`: every changed file must be explained by the round report (`artifacts/release-test/**`, not versioned) or by the user's request. Flag anything unexplained instead of including it.
- Confirm no secrets: `pnpm secrets:check`; no `.env*` except examples; no lab IP/credentials outside `.env.lab`.
- `artifacts/` stays out of commits.
- Large diffs mixing several rounds: propose a split by theme (e.g. security, native engines, notifications, UI) for the user to approve.

## 3. Evidence
- Fixes that touch runtime behavior must have been retested on the lab VM with local images (`deploy-vm` skill) and recorded in the round report: what passed, job IDs/HTTP codes, and what stayed unproven.
- Write release notes for behavior changes users notice (permissions, defaults, required re-entry of secrets, new storage/RAM costs).

## 4. Release (only on explicit request)
- Releases are automatic: pushing a `feat`/`fix`/`perf` commit to `main` makes `.github/workflows/release.yml` run CI and publish the next patch (GHCR images, `install.sh`, `update.sh`, compose files, `version.json` and the signed agent envelope into `dunck01.github.io`, tag, GitHub Release with the offline bundle). So a push to `main` of such a commit IS a release: say so before pushing. `docs`/`chore`/`refactor`/`test` commits never release. Minor/major or a forced release: Actions → Release → Run workflow.
- Follow the run with `gh run list --workflow release.yml` / `gh run watch`; check `https://get.dunckops.com/version.json` afterwards.
- Local fallback: `pnpm release:next` (runs `ci:local` first).
- Never edit past `releases/vX.Y.Z/` folders there; change sources in this repo and publish.
- Agent release envelope signing key comes from the gitignored `.env` or `~/.config/dunckops/`; never commit it.
