# Operational UI Languages

The self-hosted web app supports English and Brazilian Portuguese.

## Language Selection

- Routes use `/en` or `/pt-br`, followed by the existing operational route.
- An explicit route language wins over saved preferences and browser languages.
- `localStorage['dunckops.language']` accepts only `en` or `pt-BR`.
- Without an explicit or saved language, the browser's first language preference
  selects `pt-BR` for `pt`/`pt-*`; other languages select `en`, consistently across
  all three sites.
- Legacy routes gain the selected prefix without losing their path, query or hash.
- Changing language preserves path, query and hash and reloads the document.
  Reloading initializes module-level display labels and clears localized query
  results; unsaved form edits are not preserved.
- API routes, SignalR hubs, public assets and install commands remain unprefixed.
- Nginx's existing SPA fallback serves localized deep links.

## Frontend

`apps/web/src/lib/i18n.ts` initializes i18next and the React integration.
`messages.ts` contains static translations with explicit interpolation. UI
components call `t()` directly; no DOM rewriting or runtime translation service
is used. Existing Portuguese copy remains the source key. Originally English
display labels have Portuguese overrides.

The catalogue covers all 19 page source files and shared operational components,
including authentication/MFA, online/offline licensing, onboarding, databases,
branches, delayed mirrors, backup/PITR, restore, SQL, jobs, alerts, storage,
auditing, members, settings and support. Date/number formatting follows the
selected language. React validation events localize native constraint validation
for inputs, selects and textareas throughout the app.
The operational API client sends `Accept-Language`.

Translate display labels only. Never translate DTO values, permission IDs, enum
values, SQL, connection strings, commands, tokens or chart data keys.

## Backend

ASP.NET request localization uses `Accept-Language` only, with English as the
default and Portuguese fallback support. Existing codes and HTTP status codes
are retained. API error titles and known authentication and recovery
error codes are localized by `ErrorLocalization`.
Mirror actions, branch promotion, compute profile changes, storage checks and
audit verification also localize their user-facing result messages.
Generic status-code pages localize their titles and known details while retaining
existing codes. Known FriendlyErrorParser summaries (including timeout and
database unavailable) are translated by exact text; external diagnostics remain
unchanged.

The alerts page recognizes 15 explicit Portuguese producer/demo templates by
alert type and full message. Captured names, counts, statuses and diagnostic
suffixes are interpolated unchanged. Custom/unknown messages are displayed as
received. Alert storage, API messages, recovery prefixes and history are not
modified. Backup integrity labels also interpolate counts and raw diagnostics.

All 178 existing explicit FluentValidation messages have bilingual literals.
`LocalizedText.Select()` evaluates request culture when validation runs, rather
than caching a language when validators are constructed. Validation rules,
field keys, allowed values, limits and business behavior are unchanged.

## Boundaries And Remaining Gaps

- Unknown provider/database errors and exceptions without a specific mapped code
  retain original details. Their language is not guaranteed.
- Persisted audit metadata, worker/script logs, SQL errors, support conversations
  and user-provided names/content are intentionally not rewritten.
- Browser-native file picker chrome uses browser/OS language; application labels
  and validation messages use the selected UI language.
- No implemented email sender/template was found; invitation handling only
  records invitations. No email behavior was added.
- Real operational jobs and authenticated backend flows require an integration
  environment. Build and browser smoke checks do not validate actual restores.
- No automated test files were created or changed.
