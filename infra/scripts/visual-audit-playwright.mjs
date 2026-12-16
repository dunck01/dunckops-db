import { chromium } from '@playwright/test';
import { join } from 'path';
import { writeFileSync } from 'fs';

const BASE_URL = new URL(process.env.DUNCKOPS_BASE_URL || 'http://localhost:9000').origin;
const EMAIL = process.env.AUDIT_EMAIL;
const PASSWORD = process.env.AUDIT_PASSWORD;
const ARTIFACTS_DIR = process.env.AUDIT_ARTIFACTS_DIR || join(process.cwd(), 'artifacts', 'visual-audit');

const findings = [];
const consoleLogs = [];
const networkErrors = [];

async function audit() {
  console.log(`Iniciando Auditoria Visual Completa em ${BASE_URL}...`);
  
  const browser = await chromium.launch({
    headless: true,
    args: ['--no-sandbox', '--disable-setuid-sandbox']
  });

  const context = await browser.newContext({
    viewport: { width: 1440, height: 900 },
    locale: 'pt-BR'
  });

  const page = await context.newPage();

  page.on('console', msg => {
    if (msg.type() === 'error') {
      consoleLogs.push({ text: msg.text(), location: msg.location() });
    }
  });

  page.on('pageerror', err => {
    consoleLogs.push({ text: err.message });
  });

  page.on('response', response => {
    if (response.status() >= 400 && !response.url().includes('favicon')) {
      networkErrors.push({ url: response.url(), status: response.status() });
    }
  });

  try {
    // 1. LOGIN
    console.log('1. Realizando Login Local...');
    await page.goto(`${BASE_URL}/login?mode=local`, { waitUntil: 'networkidle' });
    const localTab = page.locator('button:has-text("Acesso local à VPS")');
    if (await localTab.isVisible()) {
      await localTab.click();
      await page.waitForTimeout(300);
    }
    await page.fill('input[type="email"]', EMAIL);
    await page.fill('input[type="password"]', PASSWORD);
    await page.click('button[type="submit"]');
    await page.waitForURL(url => !url.pathname.includes('/login'), { timeout: 15000 });
    console.log('✓ Login realizado com sucesso!');

    // 2. DASHBOARD
    console.log('2. Capturando Dashboard...');
    await page.waitForTimeout(1000);
    await page.screenshot({ path: join(ARTIFACTS_DIR, '02_dashboard.png'), fullPage: true });

    // 3. PROJETOS
    console.log('3. Capturando Detalhes do Projeto...');
    await page.goto(`${BASE_URL}/projects`, { waitUntil: 'networkidle' });
    await page.waitForTimeout(1000);
    await page.screenshot({ path: join(ARTIFACTS_DIR, '03_projects_list.png'), fullPage: true });

    // Pega o ID do primeiro projeto
    const projectId = await page.evaluate(async () => {
      const res = await fetch('/api/v1/projects');
      const data = await res.json();
      return data.items?.[0]?.id;
    });

    if (projectId) {
      await page.goto(`${BASE_URL}/projects/${projectId}`, { waitUntil: 'networkidle' });
      await page.waitForTimeout(1000);
      await page.screenshot({ path: join(ARTIFACTS_DIR, '04_project_detail.png'), fullPage: true });

      await page.goto(`${BASE_URL}/projects/${projectId}/databases`, { waitUntil: 'networkidle' });
      await page.waitForTimeout(1000);
      await page.screenshot({ path: join(ARTIFACTS_DIR, '05_databases_list.png'), fullPage: true });
    }

    // 4. BANCOS
    console.log('4. Capturando cada Engine e verificando tabs...');
    const dbs = await page.evaluate(async () => {
      const res = await fetch('/api/v1/databases');
      const data = await res.json();
      return data.items || [];
    });

    console.log(`Encontrados ${dbs.length} bancos cadastrados.`);

    for (const db of dbs) {
      const safeEngine = db.engine.toLowerCase();
      console.log(`   Inspecionando [${db.engine.toUpperCase()}] ${db.name}...`);
      await page.goto(`${BASE_URL}/databases/${db.id}`, { waitUntil: 'networkidle' });
      await page.waitForTimeout(1000);
      await page.screenshot({ path: join(ARTIFACTS_DIR, `06_detail_${safeEngine}.png`), fullPage: true });

      // Inspeciona avisos e capabilities na tela
      const capabilityNotice = await page.evaluate(() => {
        const alert = document.querySelector('.text-amber-300, .border-amber-400\\/30, .bg-amber-500\\/10');
        return alert ? alert.innerText : null;
      });

      if (capabilityNotice) {
        findings.push({
          engine: db.engine,
          name: db.name,
          notice: capabilityNotice
        });
      }

    }

    // 5. AUDITORIA DA SIDEBAR
    console.log('5. Auditando links da Sidebar...');
    const sidebarData = await page.evaluate(() => {
      const sidebar = document.querySelector('.ops-sidebar');
      if (!sidebar) return null;
      const projectBadge = sidebar.querySelector('.font-mono')?.innerText || null;
      const links = Array.from(sidebar.querySelectorAll('a')).map(a => ({
        href: a.getAttribute('href'),
        text: a.innerText.replace(/\s+/g, ' ').trim()
      }));
      return { projectBadge, links };
    });

    findings.push({ type: 'sidebar', data: sidebarData });

  } catch (err) {
    console.error('Erro na auditoria:', err);
    await page.screenshot({ path: join(ARTIFACTS_DIR, 'error_state.png'), fullPage: true });
    findings.push({ type: 'fatal_error', error: err.message });
  } finally {
    await browser.close();
  }

  const report = {
    timestamp: new Date().toISOString(),
    findings,
    consoleLogs,
    networkErrors
  };

  writeFileSync(join(ARTIFACTS_DIR, 'audit_report.json'), JSON.stringify(report, null, 2));
  console.log('✓ Auditoria concluída com sucesso!');
}

audit().catch(console.error);
