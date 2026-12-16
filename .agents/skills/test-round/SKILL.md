---
name: test-round
description: Run a DunckOps pre-release test round on the lab VM and produce the report, the fix plan and the closing plan from fixed templates. Use when asked to test a set of changes end to end, write a test prompt for another agent, or plan/close the fixes of a round.
---

# Test round workflow

A round has three documents, all under `artifacts/release-test/<round>/` (gitignored). Templates are in `templates/`.

1. **Test** (`templates/test-prompt.md`): run every item, record every finding (even text, visual or translation), then report. Do not fix code during a test round.
2. **Fix plan** (`templates/fix-plan.md`): all findings fixed in ONE batch, ordered by severity, each with file hints and how to retest.
3. **Closing plan** (`templates/closing-plan.md`): retest what stayed unproven end to end, review sensitive changes (security, data removal), builds + `pnpm ci:local`, cleanup, final report section.

## Fixed rules (copy into every prompt you hand to another agent)
- No commit, push or release. No new or changed automated tests. pnpm only. Every user-facing string in pt-BR and en; engine-native terminology.
- Demo databases are read only (list in `.env.lab`, `LAB_DEMO_DATABASES`); only actions the user explicitly authorizes for this round may touch them (e.g. VM reboot, protection rerun).
- Destructive tests only on disposable databases in a disposable project named for the round; delete everything at the end and list what remains on the VM.
- SQL date shifts or row inserts only on your own disposable rows.
- Use the UI (Playwright headless, 1440x900, locale pt-BR) for user steps; API/SQL only to prepare data and check results. Also walk new screens in English.
- No passwords or full tokens in screenshots or reports.
- Stop and ask before anything destructive outside this scope or anything that changes a product guarantee.

## Environment (local dev does not reproduce production)
Local dev runs the API with `dotnet run` and rootless Podman maps every uid to you, so file permissions between
containers (API/worker uid 1001, PostgreSQL uid 70, native runtimes root without capabilities), install/update and
fresh volumes never fail locally. Functional tests and retests therefore run on the lab VM:
1. Start every round from `lab-reset.mjs` (see `vm-lab`): `--local` for the working tree, `--version <previous>` when the
   panel updater is in scope (update with the "Atualizar Agora" button, never by hand).
2. Run the smoke matrix before and after the fix batch; a round closes only with it green or every failure explained:
   `pnpm lab:smoke -- --quick` (~10 min: PostgreSQL + MySQL on Local storage + external database) after each fix;
   the full matrix `pnpm lab:smoke -- --engines postgresql,mongodb,mysql,mariadb,cassandra` (~70 min) before a commit or release.
   It uses the UI defaults (PostgreSQL latest major, storage "Padrão") on purpose: pinned versions hide default-path bugs.
3. Retest each finding AND its neighbours: same resource with the opposite operation (create/delete, backup/restore),
   the other storage type (MinIO / Local), the default values of the form.

## Tools
- VM state, SQL, API, commands: `vm-lab` skill. Deploying fixed images: `deploy-vm` skill. Text gaps: `i18n-check` skill. Where code lives: `engine-map` skill.
- Plan waits around Hangfire crons (`RecurringJobRegistration.cs`, UTC); the lab account cannot trigger them.

## Report format (`templates/report.md`)
Summary table (item, pass/fail, one-line note) -> findings by severity (critical, high, medium, low), each with steps, expected, obtained, evidence (job IDs, times, HTTP codes, screenshots) and probable file -> not tested and why -> final VM state (`lab.mjs state` output summarized: projects, databases, collectors, MemAvailable, disk).

After a fix batch, run a code review of the diff before declaring the round closed: VM tests do not cover authorization paths or failure branches they did not exercise.
