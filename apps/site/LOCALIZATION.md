# Localization

- Languages: `en` and `pt-BR`; route prefixes: `/en` and `/pt-br`.
- An explicit URL wins over `localStorage['dunckops.language']`, then the browser's first language preference. `pt` and `pt-*` select Portuguese; otherwise English.
- URLs without a prefix gain one with `history.replaceState`, preserving path, query and hash. Switching language reloads the same page in the selected language.
- `src/lib/i18n.ts` owns language resolution and navigation.
- Catalogs use normalized Portuguese source keys with English display copy: `src/lib/translations.ts`, `src/lib/landingTranslations.ts` and `src/lib/siteTranslations.ts` (copy added for the open source site). A small Portuguese catalog localizes English headings.
- `scripts/localized-copy.ts` is a Vite pre-transform using the TypeScript AST. It wraps known display literals, JSX links, location redirects and locale-sensitive date calls. New display copy needs a catalog entry; `node scripts/copy-inventory.mjs` lists literals for manual review.
- `pnpm --filter site build` generates client assets, localized HTML snapshots for every page, localized PNG social cards and the sitemap. Home, getting-started and legal pages are indexable; legal aliases share canonical URLs.
- Prerendering uses Playwright Chromium and installs the browser if missing. Linux build hosts need Chromium system libraries (`pnpm --filter site exec playwright install --with-deps chromium`).
- Hosting must serve `dist/en/**/index.html` and `dist/pt-br/**/index.html` before the SPA fallback. Deploy the complete `dist`, including social cards and sitemap.
- Installer scripts and the `/offline/` bundle distribution stay at `get.dunckops.com` with their original unprefixed paths.
- Product screenshots contain Portuguese pixels. Captions, alt text and controls are localized.
