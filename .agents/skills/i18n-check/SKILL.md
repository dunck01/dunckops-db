---
name: i18n-check
description: Find DunckOps user-facing text missing pt-BR or en - web t() keys absent from messages.ts and backend exceptions thrown with fixed Portuguese text. Use after UI/API text changes and before a commit.
---

# Localization check

Every user-facing string must exist in pt-BR and en (see `Docs/internationalization.md`).

```bash
node .agents/skills/i18n-check/scripts/i18n-check.mjs --changed      # files changed/untracked in git (pre-commit)
node .agents/skills/i18n-check/scripts/i18n-check.mjs --limit 0      # whole repo, all findings
```
Exit code 1 when something is found.

## Reading the output
- `web ... t() key missing in messages.ts`: real gap. In English the UI shows the Portuguese source. Add `'<pt source>': '<English>'` to `messages` in `apps/web/src/lib/messages.ts` (keys are the exact source text, including `{{v0}}` placeholders).
- `api ... Exception with fixed text`: candidate. Fix with `LocalizedText.Select("pt", "en")` and a stable code, unless `DunckOps.Api/Helpers/ErrorLocalization.cs` already replaces that code's message at the boundary (check there first). Many findings are legacy: fix the ones in code you touched; list the rest instead of mass-editing.
- Not covered (review by hand): `t(variable)`, template literals, text stored in the DB (e.g. notification history), JSX text without `t()`, and raw engine/agent codes reaching the screen (look for `engine_operation.*`, `cassandra_*` in UI states, mapped in `FriendlyErrorParser.cs` / `apps/web/src/lib/cassandraErrors.ts`).

Use each engine's native terms in both languages (binlog, oplog, commitlog, WAL...) and never expose raw exceptions or provider text.
