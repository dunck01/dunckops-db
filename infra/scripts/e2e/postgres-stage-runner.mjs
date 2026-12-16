import fs from 'node:fs';
import path from 'node:path';
import assert from 'node:assert/strict';
import { chromium } from '@playwright/test';
import { createMutationSession } from './postgres-mutation-session.mjs';

const BASE = new URL(process.env.DUNCKOPS_BASE_URL || 'http://localhost:9000').origin;
const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const args = process.argv.slice(2);
if (args.some(arg => arg !== '--inspect' && arg !== '--execute-recovery' && arg !== '--config' && !arg.startsWith('/')))
  throw new Error('Unsupported runner argument.');
if (args.includes('--inspect') && args.includes('--execute-recovery')) throw new Error('Choose one mode.');
const configPath = args.includes('--config') ? args[args.indexOf('--config') + 1] : '/tmp/opencode/postgres-stage-runner.private.json';
function privateJson(file) {
  const stat = fs.lstatSync(file);
  if (!stat.isFile() || stat.isSymbolicLink() || (stat.mode & 0o077)) throw new Error('Private JSON must be a regular file with mode 0600.');
  return JSON.parse(fs.readFileSync(file, 'utf8'));
}
const config = privateJson(configPath);
const manifest = privateJson(config.manifestFile);
const owner = privateJson(config.ownerCredentialsFile);
const restricted = privateJson(config.restrictedCredentialsFile);
assert.equal(manifest.state, 'seeded_full_restore_ready_pitr_blocked');
assert.ok(UUID.test(manifest.databaseId) && UUID.test(manifest.preBackupId));
assert.match(manifest.databaseName, /^e2e_fixture_[a-z0-9_]+$/);
assert.match(config.runId, /^[a-zA-Z0-9_-]{8,80}$/);
for (const name of [config.fullRestoreName, config.currentCopyName]) assert.match(name, /^e2e_fixture_[a-z0-9_]+$/);
assert.notEqual(config.fullRestoreName, config.currentCopyName);
const execute = args.includes('--execute-recovery');
if (execute && process.env.E2E_ALLOW_MUTATIONS !== config.runId) throw new Error('Explicit mutation authorization is missing.');

const report = { runId: config.runId, mode: execute ? 'controlled-recovery' : 'read-only-inspection',
  startedAt: new Date().toISOString(), stageApproved: false, cases: [], resources: [], consoleErrorCount: 0 };
const artifactDir = path.resolve('artifacts/playwright');
fs.mkdirSync(artifactDir, { recursive: true, mode: 0o700 });
const stamp = new Date().toISOString().replace(/[:.]/g, '-');
const reportBase = path.join(artifactDir, `postgres-stage-${config.runId}-${stamp}`);
let browser;
let session;
let mutationUncertain = false;
const row = (name, status, detail = {}) => { report.cases.push({ ...detail, name, status, observedAt: new Date().toISOString() }); console.log(`${name}: ${status}`); };
async function test(name, fn) {
  try { const details = await fn(); row(name, 'PASSOU', details); return true; }
  catch (error) { row(name, 'FALHOU', { errorType: error.name }); return false; }
}
function matches(response, apiPath, method = 'GET') {
  const url = new URL(response.url());
  return url.origin === BASE && url.pathname === apiPath && response.request().method() === method;
}
function assertNoCommonSecrets(value) {
  if (!value || typeof value !== 'object') return;
  for (const [key, child] of Object.entries(value)) {
    if (/^(connectionString|password|secretAccessKey|accessKeySecret|secretKeySecret)$/i.test(key) && typeof child === 'string')
      assert.ok(!child || /^[•*]+$/.test(child), 'Common response contains an unmasked credential field.');
    if (child && typeof child === 'object') assertNoCommonSecrets(child);
  }
}
async function navigate(page, uiPath, apiPath) {
  const [response] = await Promise.all([
    page.waitForResponse(r => matches(r, apiPath), { timeout: 30_000 }),
    page.goto(BASE + uiPath, { waitUntil: 'domcontentloaded' }),
  ]);
  const body = response.ok() ? await response.json() : null;
  if (body) assertNoCommonSecrets(body);
  return { status: response.status(), body };
}
async function login(context, credentials) {
  const page = await context.newPage();
  page.on('pageerror', () => report.consoleErrorCount++);
  await page.goto(`${BASE}/pt-br/login?mode=local`);
  await page.locator('input[type="email"]').fill(credentials.email);
  await page.locator('input[type="password"]').fill(credentials.password);
  await Promise.all([page.waitForURL(/\/dashboard(?:[/?#]|$)/, { timeout: 30_000 }), page.getByRole('button', { name: 'Entrar nesta VPS', exact: true }).click()]);
  return page;
}
const verificationSql = fs.readFileSync(new URL('./postgres-fixture-verify.sql', import.meta.url), 'utf8')
  .split('\n').filter(line => !line.startsWith('\\')).join('\n').trim();
async function verifyContents(page, id, expected, expectedDatabaseName) {
  await page.goto(`${BASE}/pt-br/databases/${id}/tables`);
  const editor = page.locator('.cm-content');
  if (!await editor.isVisible()) await page.getByRole('button', { name: 'SQL', exact: true }).click();
  await editor.waitFor({ state: 'visible' });
  await editor.click();
  await page.keyboard.press('Control+A');
  await page.keyboard.press('Backspace');
  // Key events are required: CodeMirror does not expose its view, and DOM insertion does not update React state.
  await editor.pressSequentially(verificationSql, { delay: 1 });
  const run = page.getByRole('button', { name: 'Executar', exact: true });
  await run.waitFor({ state: 'visible' });
  if (await run.isDisabled()) throw new Error('query-not-applied');
  const [response] = await Promise.all([
    page.waitForResponse(r => matches(r, `/api/v1/databases/${id}/query`, 'POST') &&
      r.request().postDataJSON()?.readOnly === true && r.request().postDataJSON()?.query === verificationSql, { timeout: 30_000 }),
    run.click(),
  ]);
  assert.equal(response.status(), 200);
  const data = await response.json();
  assert.equal(data.rows.length, 1);
  const result = data.rows[0];
  assert.equal(result.database_name, expectedDatabaseName);
  assert.ok([false, 'f', 'false'].includes(result.in_recovery));
  assert.equal(Number(result.row_count), expected.rowCount);
  assert.equal(result.content_md5, expected.contentMd5);
  for (const [field, name] of [['before_target_marker', 'beforeTargetMarker'], ['after_target_markers', 'afterTargetMarkers'], ['after_target_update', 'afterTargetUpdate']])
    assert.equal(Number(result[field]), expected[name]);
  return { databaseId: id, rowCount: Number(result.row_count), checksumMatched: true, inRecovery: false };
}
async function waitForUiJob(page, jobId) {
  return new Promise((resolve, reject) => {
    const cleanup = () => { clearTimeout(timer); page.off('response', observe); };
    const fail = () => { cleanup(); session.blockForReconciliation(); reject(new Error('Job outcome requires reconciliation.')); };
    const timer = setTimeout(fail, 15 * 60_000);
    async function observe(response) {
      if (!matches(response, `/api/v1/jobs/${jobId}`) && !matches(response, `/api/v1/restore-jobs/${jobId}`)) return;
      try {
        if (!response.ok()) return fail();
        const data = await response.json(); assertNoCommonSecrets(data);
        const job = data.job ?? data.restoreJob;
        if (job?.id !== jobId || !['completed', 'failed', 'deadletter', 'cancelled'].includes(String(job.status).toLowerCase())) return;
        cleanup();
        if (!await session.observeCompletion(response)) return reject(new Error('Job did not complete successfully.'));
        resolve(job);
      } catch { fail(); }
    }
    page.on('response', observe);
    page.goto(`${BASE}/pt-br/jobs/${jobId}`, { waitUntil: 'domcontentloaded' }).catch(fail);
  });
}
async function recover(page, mode, name, expected) {
  await page.goto(`${BASE}/pt-br/databases/${manifest.databaseId}/restore`);
  await page.getByRole('button', { name: mode === 'backup' ? 'Backup específico' : 'Banco atual', exact: true }).click();
  if (mode === 'backup') {
    const selector = page.getByRole('combobox', { name: 'Backup completo verificado' });
    await selector.selectOption(manifest.preBackupId);
    assert.equal(await selector.inputValue(), manifest.preBackupId);
  }
  await page.getByRole('button', { name: 'Avançar', exact: true }).click();
  await page.getByLabel('Nome do Branch', { exact: false }).fill(name);
  await page.getByLabel('Nome do banco', { exact: false }).fill(name);
  await page.getByRole('button', { name: 'Avançar', exact: true }).click();
  await page.getByRole('checkbox', { name: 'Entendo e quero prosseguir' }).check();
  const receipt = await session.submit({ page, locator: page.getByRole('button', { name: 'Criar Branch', exact: true }),
    operation: mode === 'backup' ? 'restore-pre-backup' : 'copy-current-post', kind: 'restore', expectedPath: `/api/v1/databases/${manifest.databaseId}/restore-jobs` });
  report.resources.push({ operation: mode, jobId: receipt.jobId, name });
  const job = await waitForUiJob(page, receipt.jobId);
  const targetId = job.targetDatabase?.id;
  assert.ok(UUID.test(targetId) && targetId !== manifest.databaseId);
  report.resources.at(-1).databaseId = targetId;
  const evidence = JSON.parse(job.resultJson ?? 'null');
  assert.equal(evidence?.sourceMode, mode === 'backup' ? 'backup' : 'current');
  if (mode === 'backup') assert.equal(evidence.sourceBackupId, manifest.preBackupId);
  const proof = await verifyContents(page, targetId, expected, name);
  await page.reload({ waitUntil: 'domcontentloaded' });
  return { ...proof, jobId: job.id, sourceBackupId: evidence.sourceBackupId ?? null };
}

try {
  browser = await chromium.launch({ headless: true });
  const context = await browser.newContext();
  const page = await login(context, owner);
  let ready = await test('fixture-current-contents', () => verifyContents(page, manifest.databaseId, manifest.expectations.currentSourceAfterPost, manifest.databaseName));
  let newerScheduledFulls = 0;
  ready = await test('verified-pre-backup-preserved', async () => {
    const data = await navigate(page, `/pt-br/databases/${manifest.databaseId}`, `/api/v1/databases/${manifest.databaseId}/backups`);
    assert.equal(data.status, 200);
    const backups = data.body.items.filter(item => item.type === 'full' && item.status === 'completed');
    const pre = backups.find(item => item.id === manifest.preBackupId);
    assert.equal(pre?.integrityState, 'valid');
    const newer = backups.filter(item => Date.parse(item.completedAt ?? item.createdAt) > Date.parse(pre.completedAt ?? pre.createdAt) && item.integrityState === 'valid');
    newerScheduledFulls = newer.filter(backup => /^ScheduledFull_/i.test(backup.backupName)).length;
    return { preBackupId: pre.id, integrityState: 'valid', newerVerifiedFullCount: newer.length };
  }) && ready;
  ready = await test('specific-pre-backup-selectable-without-dispatch', async () => {
    await page.goto(`${BASE}/pt-br/databases/${manifest.databaseId}/restore`);
    await page.getByRole('button', { name: 'Backup específico', exact: true }).click();
    const selector = page.getByRole('combobox', { name: 'Backup completo verificado' });
    await selector.selectOption(manifest.preBackupId);
    assert.equal(await selector.inputValue(), manifest.preBackupId);
    return { selectedBackupId: manifest.preBackupId, dispatched: false };
  }) && ready;
  for (const lang of ['pt-br', 'en']) {
    ready = await test(`pitr-honest-block-${lang}`, async () => {
      const result = await navigate(page, `/${lang}/databases/${manifest.databaseId}`, `/api/v1/databases/${manifest.databaseId}/pitr`);
      assert.equal(result.status, 200); assert.equal(result.body.status, 'PitrCoverageUnverified');
      assert.equal(result.body.earliestRestorableTime, null); assert.equal(result.body.latestRestorableTime, null);
      await page.goto(`${BASE}/${lang}/databases/${manifest.databaseId}/restore`);
      await page.getByRole('button', { name: lang === 'en' ? 'Point in time' : 'Ponto no tempo', exact: true }).waitFor();
      assert.ok(await page.getByRole('button', { name: lang === 'en' ? 'Point in time' : 'Ponto no tempo', exact: true }).isDisabled());
      return { pitrExecuted: false, recoveryWindow: null };
    }) && ready;
  }
  const limitedContext = await browser.newContext();
  const limitedPage = await login(limitedContext, restricted);
  ready = await test('rbac-allowed-metadata', async () => {
    const data = await navigate(limitedPage, `/pt-br/databases/${restricted.allowedDatabaseId}`, `/api/v1/databases/${restricted.allowedDatabaseId}`);
    assert.equal(data.status, 200); assert.equal(data.body.database.id, restricted.allowedDatabaseId);
    assert.equal(await limitedPage.getByRole('button', { name: /Copiar URL|Copy URL/ }).count(), 0);
    return { allowedDatabaseId: restricted.allowedDatabaseId, credentialButtonAbsent: true };
  }) && ready;
  ready = await test('rbac-unassigned-fixture-denied', async () => {
    const data = await navigate(limitedPage, `/pt-br/databases/${manifest.databaseId}`, `/api/v1/databases/${manifest.databaseId}`);
    assert.ok([403, 404].includes(data.status)); return { httpStatus: data.status };
  }) && ready;
  await limitedContext.close();
  row('pitr-data-recovery', 'BLOQUEADO', { reason: 'Native base/timeline/LSN coverage is not implemented in the general workflow; no bypass authorized.' });
  row('active-failure-injection', 'BLOQUEADO', { reason: 'No shared infrastructure fault injection authorized.' });
  row('natural-scheduler-execution', newerScheduledFulls > 0 ? 'PASSOU' : 'NÃO VERIFICADO', newerScheduledFulls > 0
    ? { newerVerifiedFullCount: newerScheduledFulls, clockChanged: false }
    : { reason: 'No natural execution was observed and the clock was not changed.' });
  if (execute && ready) {
    session = createMutationSession({ directory: '/tmp/opencode/postgres-stage-mutation-ledger', runId: config.runId, limits: { create: 0, backup: 0, restore: 2 } });
    try {
      const proof = await recover(page, 'backup', config.fullRestoreName, manifest.expectations.fullRestoreOfPreBackup);
      row('full-data-recovery-pre-100', 'PASSOU', proof);
      const current = await recover(page, 'current', config.currentCopyName, manifest.expectations.currentSourceAfterPost);
      row('current-copy-post-120', 'PASSOU', current);
    } catch (error) {
      mutationUncertain = true; session.blockForReconciliation();
      row('controlled-recovery', 'FALHOU', { errorType: error.name, furtherMutationsBlocked: true });
    }
  } else row('controlled-recovery', execute ? 'BLOQUEADO' : 'NÃO VERIFICADO', { reason: execute ? 'A prerequisite failed; no recovery submitted.' : 'Read-only inspection mode. No recovery submitted.' });
} catch (error) {
  if (session) { mutationUncertain = true; session.blockForReconciliation(); }
  row('runner', 'FALHOU', { errorType: error.name });
} finally {
  if (session) session.close();
  if (browser) await browser.close();
  report.finishedAt = new Date().toISOString();
  report.mutationUncertain = mutationUncertain;
  report.readyForControlledRecovery = !report.cases.some(item => item.status === 'FALHOU');
  fs.writeFileSync(`${reportBase}.json`, JSON.stringify(report, null, 2), { flag: 'wx', mode: 0o600 });
  fs.writeFileSync(`${reportBase}.md`, `# PostgreSQL local — ${report.mode}\n\nStage aprovado: **não**.\n\n| Caso | Resultado |\n|---|---|\n${report.cases.map(item => `| ${item.name} | ${item.status} |`).join('\n')}\n\nRecursos criados: ${report.resources.length}. Não limpar nem repetir mutações. Os detalhes sanitizados estão no JSON correspondente.\n`, { flag: 'wx', mode: 0o600 });
  console.log(`Sanitized report: ${reportBase}.md`);
}
if (report.cases.some(item => item.status === 'FALHOU')) process.exitCode = 1;
