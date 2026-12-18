#!/usr/bin/env bash
# Publishes apps/site (prerendered) as the get.dunckops.com landing, in the distribution repository
# (dunck01.github.io, GitHub Pages). Runs in the Release workflow when apps/site changes, or locally. Only the site's own
# paths are replaced; install.sh, version.json, releases/, scripts/, compose files and CNAME are
# owned by the release (publish-local.ps1) and never touched here.
# Prerender needs Chromium; when the host lacks its libraries (e.g. WSL), it runs inside the
# official Playwright image.
set -euo pipefail

root="$(cd "$(dirname "$0")/../.." && pwd)"
site="$root/apps/site"
dist_repo="${DISTRIBUTION_REPO_PATH:-$(dirname "$root")/dunck01.github.io}"
site_paths=(index.html 404.html en pt-br assets screenshots favicon.svg logo.svg og-image.svg og-en.svg og-pt-br.svg og-en.png og-pt-br.png robots.txt sitemap.xml)

if [ -n "$(git -C "$root" status --porcelain -- apps/site)" ]; then
    echo "ERRO: apps/site tem alteracoes nao commitadas; publique apenas codigo versionado." >&2
    exit 1
fi
if [ ! -f "$dist_repo/install.sh" ] || [ "$(cat "$dist_repo/CNAME" 2> /dev/null)" != "get.dunckops.com" ]; then
    echo "ERRO: repositorio de distribuicao nao encontrado em $dist_repo (defina DISTRIBUTION_REPO_PATH)." >&2
    exit 1
fi
if [ -n "$(git -C "$dist_repo" status --porcelain)" ]; then
    echo "ERRO: $dist_repo possui alteracoes pendentes." >&2
    exit 1
fi
git -C "$dist_repo" pull -q --ff-only

cd "$site"
rm -rf dist
if node -e "require('playwright').chromium.launch().then(b => b.close())" > /dev/null 2>&1; then
    pnpm run build:static
else
    playwright_version="$(node -p "require('$site/node_modules/playwright/package.json').version")"
    docker run --rm -u "$(id -u):$(id -g)" -e HOME=/tmp -v "$root:/repo" -w /repo/apps/site \
        "mcr.microsoft.com/playwright:v$playwright_version-noble" sh -c 'npx tsc -b && npx vite build && node scripts/prerender.mjs'
fi
# Unknown paths fall back to the SPA shell, which renders the localized 404 page.
cp dist/index.html dist/404.html

for entry in dist/* dist/.[!.]*; do
    [ -e "$entry" ] || continue
    name="$(basename "$entry")"
    allowed=false
    for path in "${site_paths[@]}"; do [ "$name" = "$path" ] && allowed=true; done
    if [ "$allowed" != true ]; then
        echo "ERRO: dist/$name nao esta na lista de caminhos do site; atualize site_paths em $0." >&2
        exit 1
    fi
done

for path in "${site_paths[@]}"; do
    rm -rf "${dist_repo:?}/$path"
    if [ -e "dist/$path" ]; then cp -a "dist/$path" "$dist_repo/$path"; fi
done

source_commit="$(git -C "$root" rev-parse --short HEAD)"
git -C "$dist_repo" add -A -- "${site_paths[@]}"
if git -C "$dist_repo" diff --cached --quiet; then
    echo "Site sem alteracoes."
    exit 0
fi
git -C "$dist_repo" -c user.name="$(git -C "$root" config user.name)" -c user.email="$(git -C "$root" config user.email)" \
    commit -q -m "site: publica apps/site de dunckops-db@$source_commit"
git -C "$dist_repo" push -q origin HEAD
echo "Site publicado em get.dunckops.com (dunckops-db@$source_commit)."
