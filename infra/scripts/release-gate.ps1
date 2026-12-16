$ErrorActionPreference = "Stop"

pnpm install --frozen-lockfile
pnpm secrets:check
pnpm audit --audit-level=high
dotnet list "apps/api-dotnet/DunckOps.slnx" package --vulnerable --include-transitive
pnpm contracts:check
dotnet test "apps/api-dotnet/DunckOps.slnx" --no-build
pnpm local:check
git diff --check

Write-Output "Release gate passed."
