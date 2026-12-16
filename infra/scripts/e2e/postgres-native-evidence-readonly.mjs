import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';

// No create/start/restart/delete, migration, backup, restore, WAL switch,
// archive fetch or write to the old ledgers. Only local audit files are written.
const ROOT = '/tmp/opencode/pg-native-evidence-validation';
const REPO = fileURLToPath(new URL('../../..', import.meta.url));
const RUN = 'pg-native-observation-20261110-v1';
const ID = 'bd6fe6b1879afc9dddff292ab422f7ed6f6a12c0f7d7a7e3b19d021ef811f454';
const DLL = 'infra/validation/postgres-native-evidence/bin/Debug/net10.0/DunckOps.PostgresEvidence.Validation.dll';
const RECEIPT = ROOT + '/readonly-receipt.jsonl';
assert.deepEqual(process.argv.slice(2).filter(x => !['--inspect', '--execute'].includes(x)), []);
assert.equal(process.argv.length, 3);
const execute = process.argv[2] === '--execute';
process.umask(0o077);
function privateBytes(file, max = 64 * 1024 * 1024) {
  const s = fs.lstatSync(file);
  assert.ok(s.isFile() && !s.isSymbolicLink() && !(s.mode & 0o077) && s.size <= max);
  return fs.readFileSync(file);
}
const hash = b => crypto.createHash('sha256').update(b).digest('hex');
const root = fs.lstatSync(ROOT);
assert.ok(root.isDirectory() && !root.isSymbolicLink() && !(root.mode & 0o077) && fs.realpathSync(ROOT) === ROOT);
const prep = JSON.parse(privateBytes(ROOT + '/readonly-preparation.json', 1024 * 1024));
assert.equal(prep.runId, RUN);
const env = { ...process.env, LC_ALL: 'C' };
for (const key of Object.keys(env))
  if (/^(E2E_ALLOW_MUTATIONS|DOCKER_HOST|DOCKER_CONTEXT|CONTAINER_HOST|CONTAINER_CONNECTION|DATABASE_URL|PG.*|ConnectionStrings__.*|DOTNET_STARTUP_HOOKS|CORECLR_.*|LD_PRELOAD)$/.test(key)) delete env[key];
const report = { runId: RUN, scope: 'read-only-reconciliation', stageApproved: false, pitrApproved: false,
  persistenceValidated: false, mutationsSubmitted: 0, startedAt: new Date().toISOString(), cases: [] };
let receipt;
const note = x => { fs.writeSync(receipt, JSON.stringify({ at: new Date().toISOString(), ...x }) + '\n'); fs.fsyncSync(receipt); };
function item(name, status = 'PASSOU', detail = {}) {
  report.cases.push({ name, status, ...detail }); console.log(`${name}: ${status}`);
}
async function command(program, args, limit = 1024 * 1024) {
  return new Promise((resolve, reject) => {
    const p = spawn(program, args, { cwd: REPO, env, stdio: ['ignore', 'pipe', 'pipe'], detached: true });
    let bytes = 0, failed = false; const output = [];
    const kill = () => { try { process.kill(-p.pid, 'SIGTERM'); } catch {} };
    const timer = setTimeout(() => { failed = true; kill(); reject(new Error('read-timeout')); }, 60_000);
    p.stdout.on('data', b => { bytes += b.length; if (bytes > limit) { failed = true; kill(); reject(new Error('read-output-limit')); } else output.push(b); });
    p.stderr.on('data', () => {}); // Never disclose native diagnostics or record payloads.
    p.on('error', () => { clearTimeout(timer); reject(new Error('read-command-unavailable')); });
    p.on('close', code => { clearTimeout(timer); if (!failed) resolve({ code, stdout: Buffer.concat(output).toString('utf8') }); });
  });
}
async function engine(args) {
  const r = await command('/usr/bin/podman', ['--remote=false', ...args]);
  assert.equal(r.code, 0, 'Read-only command did not complete.'); return r.stdout;
}
function verifyEvidence() {
  for (const [file, expected] of Object.entries(prep.inputs)) {
    assert.ok(file.startsWith(ROOT + '/') || file.startsWith('/tmp/opencode/postgres-stage-mutation-ledger/'));
    assert.equal(hash(privateBytes(file)), expected, 'Original evidence changed.');
  }
}
async function snapshots(ids) {
  if (!ids.length) return '';
  return engine(['container', 'inspect', '--format', '{{.Id}} {{.State.StartedAt}} {{.RestartCount}}', ...ids]);
}
try {
  assert.ok(!process.env.E2E_ALLOW_MUTATIONS, 'Do not authorize mutations for this command.');
  assert.ok(!fs.existsSync(RECEIPT), 'Read-only receipt already exists; preserve it and report.');
  for (const [file, expected] of Object.entries(prep.files)) {
    assert.ok(!path.isAbsolute(file) && !file.includes('..'));
    assert.equal(hash(fs.readFileSync(path.join(REPO, file))), expected, 'Read-only build changed.');
  }
  verifyEvidence();
  const cfg = JSON.parse(privateBytes(ROOT + '/component-config.private.json'));
  assert.equal(cfg.runId, RUN);
  assert.equal(cfg.metadataFile, ROOT + '/native-metadata.private.json');
  assert.equal(cfg.sentinelFile, ROOT + '/native-sentinel.private.json');
  assert.equal(cfg.walFile, ROOT + '/native-wal.private');
  const original = JSON.parse(privateBytes(ROOT + '/component-report.json'));
  assert.equal(original.mutationUncertain, false);
  assert.deepEqual(original.cases.filter(x => x.status !== 'PASSOU').map(x => x.name), ['native-walg-metadata']);
  const events = privateBytes(ROOT + '/ledger.jsonl').toString().trim().split('\n').map(x => JSON.parse(x));
  assert.equal(events.at(-1).state, 'reconciliation_required');
  assert.equal(events.find(x => x.state === 'resources_observed').containerId, ID);
  const owned = JSON.parse(await engine(['container', 'inspect', '--format', '{{json .}}', ID]));
  assert.equal(owned.Id, ID); assert.equal(owned.Config.Labels['io.dunckops.native-evidence-validation'], RUN);
  assert.equal('sha256:' + owned.Image.replace(/^sha256:/, ''), prep.imageId);
  assert.ok(owned.State.Running);
  assert.ok(owned.Mounts.some(x => x.Name === 'pg-native-evidence-20261110-v1-data' && x.Destination === '/validation'));
  const baseline = JSON.parse(privateBytes(ROOT + '/runtime-baseline.private.json'));
  assert.equal(await snapshots(baseline.ids), baseline.baseline);
  const targetSnapshot = await snapshots([ID]);
  item('readonly-code-evidence-container-and-fences');
  if (execute) {
    receipt = fs.openSync(RECEIPT, 'wx', 0o600);
    note({ state: 'read_only_started', runId: RUN });
    const dir = fs.openSync(ROOT, 'r'); fs.fsyncSync(dir); fs.closeSync(dir);
    const component = await command('dotnet', [DLL, '--read-only', ROOT + '/component-config.private.json']);
    const lines = component.stdout.split('\n').filter(x => x.startsWith('SANITIZED_REPORT_JSON='));
    assert.equal(lines.length, 1);
    const result = JSON.parse(lines[0].slice('SANITIZED_REPORT_JSON='.length));
    assert.equal(result.runId, RUN); assert.equal(result.pitrApproved, false); assert.equal(result.stageApproved, false);
    assert.equal(result.persistenceValidated, false);
    assert.ok(result.cases.length >= 50);
    for (const c of result.cases) {
      assert.match(c.name, /^[a-z0-9_.-]+$/); assert.ok(['PASSOU', 'FALHOU', 'BLOQUEADO'].includes(c.status));
      const detail = {};
      if (c.errorType) { assert.match(c.errorType, /^[A-Za-z0-9]+$/); detail.errorType = c.errorType; }
      if (c.reasonCode) { assert.match(c.reasonCode, /^[a-z0-9_]+$/); detail.reasonCode = c.reasonCode; }
      item(c.name, c.status, detail);
    }
    assert.equal(component.code, 0, 'Component validation failed; no database writes were submitted.');
    // Read-only query, fixed database and fixed SQL, no connection URL or password.
    const counts = JSON.parse(await engine(['exec', '--user', 'postgres', '--env', 'PGHOST=/var/run/postgresql', '--env', 'PGPORT=5432', '--env', 'PGOPTIONS=-c default_transaction_read_only=on', ID,
      'psql', '-U', 'postgres', '-d', 'e2e_native_evidence_20261110_v1', '-XAtw', '-v', 'ON_ERROR_STOP=1', '-c',
      "SELECT json_build_object('readOnly',current_setting('transaction_read_only'),'systemIdentifier',(pg_control_system()).system_identifier::text,'runId',(SELECT run_id FROM native_evidence_validation_marker),'companies',(SELECT count(*) FROM companies),'databases',(SELECT count(*) FROM database_instances),'baseObservations',(SELECT count(*) FROM postgres_backup_evidence),'walObservations',(SELECT count(*) FROM postgres_wal_evidence),'migrationApplied',EXISTS(SELECT 1 FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\"='20261110142112_AddPostgresNativeEvidenceObservations'));" ]));
    assert.equal(counts.readOnly, 'on');
    assert.equal(counts.systemIdentifier, cfg.systemIdentifier); assert.equal(counts.runId, RUN); assert.equal(counts.migrationApplied, true);
    assert.ok([counts.companies, counts.databases, counts.baseObservations, counts.walObservations].every(x => x === 0));
    item('isolated-migration-present-persistence-not-reached', 'PASSOU', { persistenceValidated: false });
    const plan = result.nativeRange;
    assert.ok(plan && /^[0-9A-F]{1,8}\/[0-9A-F]{1,8}$/.test(plan.startLsn) && /^[0-9A-F]{1,8}\/[0-9A-F]{1,8}$/.test(plan.finishLsn));
    assert.equal(plan.timeline, cfg.timeline); assert.ok(plan.files.length > 0 && plan.files.length <= 16);
    const lsn = text => { const [a, b] = text.split('/'); return (BigInt('0x' + a) << 32n) | BigInt('0x' + b); };
    const start = lsn(plan.startLsn), finish = lsn(plan.finishLsn), size = BigInt(cfg.segmentBytes);
    assert.ok(start > 0n && finish > start);
    const expected = [];
    for (let index = start / size; index <= (finish - 1n) / size; index++) {
      assert.ok(expected.length < 16);
      expected.push(BigInt(cfg.timeline).toString(16).padStart(8, '0') + (index / (0x100000000n / size)).toString(16).padStart(8, '0') + (index % (0x100000000n / size)).toString(16).padStart(8, '0'));
    }
    assert.deepEqual(plan.files, expected.map(x => x.toUpperCase()));
    const files = plan.files.map(x => '/validation/data/pg_wal/' + x);
    const before = await command('/usr/bin/podman', ['--remote=false', 'exec', '--user', 'postgres', ID, 'sha256sum', ...files]);
    if (before.code !== 0) {
      item('native-record-crc-declared-base-range', 'BLOQUEADO', { reasonCode: 'raw_wal_files_unavailable_no_fetch_authorized' });
    } else {
      assert.equal(before.stdout.trim().split('\n').length, files.length);
      const native = await command('/usr/bin/podman', ['--remote=false', 'exec', '--user', 'postgres', '--env', 'LC_ALL=C', ID,
        'pg_waldump', '--quiet', '--path=/validation/data/pg_wal', `--timeline=${plan.timeline}`, `--start=${plan.startLsn}`, `--end=${plan.finishLsn}`]);
      const after = await engine(['exec', '--user', 'postgres', ID, 'sha256sum', ...files]);
      assert.equal(after, before.stdout, 'Native WAL bytes changed during read-only validation.');
      item('native-record-crc-declared-base-range', native.code === 0 ? 'PASSOU' : 'FALHOU',
        { ...(native.code === 0 ? { validatedFiles: files.length } : { reasonCode: 'native_waldump_nonzero' }), temporalRecoveryProven: false, archiveObjectBindingProven: false });
    }
    verifyEvidence();
    assert.equal(await snapshots(baseline.ids), baseline.baseline); assert.equal(await snapshots([ID]), targetSnapshot);
    item('original-inputs-ledgers-fences-and-runtimes-preserved');
    note({ state: report.cases.some(x => x.status === 'FALHOU') ? 'read_only_failed' : 'read_only_completed_with_explicit_blocks', mutationsSubmitted: 0 });
  } else {
    console.log('PREPARADO: somente leitura; nenhum teste ou comando de escrita em banco/container executado.');
  }
} catch (error) {
  item('readonly-runner', 'FALHOU', { errorType: error.name }); process.exitCode = 1;
  if (receipt !== undefined) note({ state: 'read_only_failed', errorType: error.name, mutationsSubmitted: 0 });
} finally {
  if (receipt !== undefined) {
    fs.closeSync(receipt); report.finishedAt = new Date().toISOString();
    const dir = path.join(REPO, 'artifacts/validation'); fs.mkdirSync(dir, { recursive: true, mode: 0o700 });
    const file = path.join(dir, 'postgres-native-evidence-readonly-20261110-v1.json');
    fs.writeFileSync(file, JSON.stringify(report, null, 2), { flag: 'wx', mode: 0o600 });
    fs.writeFileSync(file.replace(/\.json$/, '.md'), `# PostgreSQL — reconciliação somente leitura\n\nPITR e stage: **não aprovados**. Mutações submetidas: **0**.\n\n| Caso | Resultado |\n|---|---|\n${report.cases.map(x => `| ${x.name} | ${x.status} |`).join('\n')}\n\nNão repetir a bateria anterior, remover cercas ou limpar recursos.\n`, { flag: 'wx', mode: 0o600 });
    console.log('Relatorio sanitizado:', file);
    if (report.cases.some(x => x.status === 'FALHOU')) process.exitCode = 1;
  }
}
