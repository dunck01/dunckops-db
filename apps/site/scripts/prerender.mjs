import { chromium } from 'playwright';
import { execFileSync } from 'node:child_process';
import { createRequire } from 'node:module';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { createServer as createHttpServer } from 'node:http';

const portal = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const dist = resolve(portal, 'dist');
const template = await readFile(resolve(dist, 'index.html'), 'utf8');
// Serve every page from the same fresh build, never from a previous snapshot.
const server = createHttpServer(async (request, response) => {
  try {
    const path = decodeURIComponent(new URL(request.url, 'http://localhost').pathname);
    if (!path.startsWith('/assets/') && !path.startsWith('/screenshots/') && !/\.(?:svg|txt|xml)$/.test(path)) {
      response.setHeader('Content-Type', 'text/html; charset=utf-8');
      response.end(template);
      return;
    }
    const file = resolve(dist, '.' + path);
    if (!file.startsWith(dist + '/assets') && !file.startsWith(dist + '\\assets') && !file.startsWith(dist + '/screenshots') && !file.startsWith(dist + '\\screenshots') && dirname(file) !== dist) throw new Error('Invalid path');
    response.setHeader('Content-Type', path.endsWith('.js') ? 'text/javascript' : path.endsWith('.css') ? 'text/css' : path.endsWith('.svg') ? 'image/svg+xml' : 'application/octet-stream');
    response.end(await readFile(file));
  } catch { response.statusCode = 404; response.end(); }
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const base = `http://127.0.0.1:${server.address().port}`;
let browser;
const pages = ['/', '/primeiros-passos', '/terms', '/privacy', '/termos', '/privacidade'];
try {
  try {
    browser = await chromium.launch({ headless: true });
  } catch (error) {
    if (!error.message.includes("Executable doesn't exist")) throw error;
    const require = createRequire(import.meta.url);
    execFileSync(process.execPath, [resolve(dirname(require.resolve('playwright/package.json')), 'cli.js'), 'install', 'chromium'], { stdio: 'inherit' });
    browser = await chromium.launch({ headless: true });
  }
  for (const language of ['en', 'pt-br']) {
    const page = await browser.newPage({ viewport: { width: 1200, height: 630 } });
    await page.goto(`${base}/og-${language}.svg`);
    await page.screenshot({ path: resolve(dist, `og-${language}.png`) });
    await page.close();
  }
  for (const prefix of ['en', 'pt-br']) {
    for (const path of pages) {
      const context = await browser.newContext({ locale: prefix === 'en' ? 'en-US' : 'pt-BR' });
      const page = await context.newPage();
      await page.addInitScript(() => { window.__DUNCKOPS_PRERENDER__ = true; });
      const errors = [];
      page.on('pageerror', error => errors.push(error.message));
      await page.goto(`${base}/${prefix}${path}`, { waitUntil: 'networkidle' });
      await page.waitForSelector('h1');
      await page.waitForFunction(() => document.documentElement.dataset.seoReady === 'true');
      if (errors.length) throw new Error(`${prefix}${path}: ${errors.join('; ')}`);
      await page.evaluate(() => {
        document.querySelectorAll('link[rel="preload"][as="fetch"]').forEach(element => element.remove());
      });
      const directory = resolve(dist, prefix, path.slice(1));
      await mkdir(directory, { recursive: true });
      await writeFile(resolve(directory, 'index.html'), await page.content());
      console.log(`Prerendered /${prefix}${path}`);
      await context.close();
    }
  }
  const canonicalPages = ['/', '/primeiros-passos', '/terms', '/privacy'];
  const url = (prefix, path) => `https://get.dunckops.com/${prefix}${prefix === 'pt-br' && path === '/terms' ? '/termos/' : prefix === 'pt-br' && path === '/privacy' ? '/privacidade/' : path === '/' ? '/' : path + '/'}`;
  const entries = canonicalPages.flatMap(path => ['en', 'pt-br'].map(prefix => `<url><loc>${url(prefix, path)}</loc><xhtml:link rel="alternate" hreflang="en" href="${url('en', path)}"/><xhtml:link rel="alternate" hreflang="pt-BR" href="${url('pt-br', path)}"/><xhtml:link rel="alternate" hreflang="x-default" href="${url('en', path)}"/></url>`));
  await writeFile(resolve(dist, 'sitemap.xml'), `<?xml version="1.0" encoding="UTF-8"?><urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9" xmlns:xhtml="http://www.w3.org/1999/xhtml">${entries.join('')}</urlset>`);
} finally {
  await browser?.close();
  await new Promise(resolve => server.close(resolve));
}
