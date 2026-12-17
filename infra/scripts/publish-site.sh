#!/usr/bin/env bash
# Publishes apps/site (prerendered) to the gh-pages branch served by GitHub Pages at dunckops.com.
# No GitHub Actions: the build runs locally. Prerender needs Chromium; when the host lacks its
# libraries (e.g. WSL), it runs inside the official Playwright image.
set -euo pipefail

root="$(cd "$(dirname "$0")/../.." && pwd)"
site="$root/apps/site"
domain="${SITE_DOMAIN:-dunckops.com}"
playwright_version="$(node -p "require('$site/node_modules/playwright/package.json').version")"

if [ -n "$(git -C "$root" status --porcelain -- apps/site)" ]; then
    echo "ERRO: apps/site tem alteracoes nao commitadas; publique apenas codigo versionado." >&2
    exit 1
fi

cd "$site"
rm -rf dist
if node -e "require('playwright').chromium.launch().then(b => b.close())" > /dev/null 2>&1; then
    pnpm run build:static
else
    docker run --rm -u "$(id -u):$(id -g)" -e HOME=/tmp -v "$root:/repo" -w /repo/apps/site \
        "mcr.microsoft.com/playwright:v$playwright_version-noble" sh -c 'npx tsc -b && npx vite build && node scripts/prerender.mjs'
fi

# Unknown paths fall back to the SPA shell, which renders the localized 404 page.
cp dist/index.html dist/404.html
printf '%s\n' "$domain" > dist/CNAME
touch dist/.nojekyll

source_commit="$(git -C "$root" rev-parse --short HEAD)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
cp -a dist/. "$work/"
cd "$work"
git init -q -b gh-pages
git config user.name "$(git -C "$root" config user.name)"
git config user.email "$(git -C "$root" config user.email)"
git add -A
git commit -q -m "site: publica apps/site de $source_commit"
git push -q --force "$(git -C "$root" remote get-url origin)" gh-pages
echo "Site publicado no branch gh-pages ($source_commit) para $domain."
