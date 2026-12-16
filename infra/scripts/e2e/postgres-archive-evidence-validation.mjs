import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';

// New, explicitly bounded staging operation. Not a rerun of provisioning,
// persistence or restore. Never modify the old fences or their preparations.
const ROOT = '/tmp/opencode/pg-native-evidence-validation';
const HOST = ROOT + '/archive-stage-20261110-v1';
const STAGE = '/validation/backups/.archive-stage-20261110-v1';
const SOURCE = '/validation/backups/wal_005/';
const RUN = 'pg-native-observation-20261110-v1';
const ID = 'bd6fe6b1879afc9dddff292ab422f7ed6f6a12c0f7d7a7e3b19d021ef811f454';
const REPO = fileURLToPath(new URL('../../..', import.meta.url));
const DLL = 'infra/validation/postgres-native-evidence/bin/Debug/net10.0/DunckOps.PostgresEvidence.Validation.dll';
const RECEIPT = ROOT + '/archive-stage-receipt.jsonl';
assert.ok(process.argv.length === 3 && ['--inspect', '--execute'].includes(process.argv[2]));
const execute = process.argv[2] === '--execute';
process.umask(0o077);
const privateBytes = file => {
  const s = fs.lstatSync(file);
  assert.ok(s.isFile() && !s.isSymbolicLink() && !(s.mode & 0o077) && s.size <= 64 * 1024 * 1024);
  return fs.readFileSync(file);
};
const root = fs.lstatSync(ROOT);
assert.ok(root.isDirectory() && !root.isSymbolicLink() && !(root.mode & 0o077) && fs.realpathSync(ROOT) === ROOT);
const prep = JSON.parse(privateBytes(ROOT + '/archive-preparation.json'));
assert.equal(prep.runId, RUN);
const hash = b => crypto.createHash('sha256').update(b).digest('hex');
const env = { ...process.env, LC_ALL: 'C' };
for (const key of Object.keys(env))
  if (/^(E2E_ALLOW_.*|DOCKER_.*|CONTAINER_.*|PG.*|DATABASE_URL|ConnectionStrings__.*|DOTNET_STARTUP_HOOKS|CORECLR_.*|LD_PRELOAD)$/.test(key)) delete env[key];
const report = { runId: RUN, scope: 'isolated-pinned-archive-staging', stageApproved: false, pitrApproved: false,
  productionCatalogBindingProven: false, persistenceValidated: false, databaseMutationsSubmitted: 0,
  backupsSubmitted: 0, restoresSubmitted: 0, walSwitchesSubmitted: 0, stagingPerformed: false,
  startedAt: new Date().toISOString(), cases: [] };
let receipt, operation = 'preflight';
const note = x => { fs.writeSync(receipt, JSON.stringify({ at: new Date().toISOString(), ...x }) + '\n'); fs.fsyncSync(receipt); };
const item = (name, status = 'PASSOU', detail = {}) => { report.cases.push({ name, status, ...detail }); console.log(`${name}: ${status}`); };
const writePrivate = (file, bytes) => fs.writeFileSync(file, bytes, { flag: 'wx', mode: 0o600 });
async function command(program, args, { limit = 1024 * 1024, timeout = 90_000 } = {}) {
  return new Promise((resolve, reject) => {
    const p = spawn(program, args, { cwd: REPO, env, stdio: ['ignore', 'pipe', 'pipe'], detached: true });
    let bytes = 0, failed = false; const chunks = [];
    const kill = () => { try { process.kill(-p.pid, 'SIGTERM'); } catch {} };
    const timer = setTimeout(() => { failed = true; kill(); reject(new Error('command-timeout-preserve-staging')); }, timeout);
    p.stdout.on('data', b => { bytes += b.length; if (bytes > limit) { failed = true; kill(); reject(new Error('command-output-limit')); } else chunks.push(b); });
    p.stderr.on('data', () => {}); // No native record/log/credential output.
    p.on('error', () => { clearTimeout(timer); reject(new Error('command-unavailable')); });
    p.on('close', code => { clearTimeout(timer); if (!failed) resolve({ code, stdout: Buffer.concat(chunks) }); });
  });
}
async function engine(args, options) {
  const r = await command('/usr/bin/podman', ['--remote=false', ...args], options);
  assert.equal(r.code, 0, 'Native command did not complete; preserve staging.'); return r.stdout;
}
const exec = (args, options) => engine(['exec', '--user', 'postgres', ID, ...args], options);
async function stageOperation(name, action) {
  operation = name; note({ operation, state: 'dispatching_staging_only' });
  const r = await action(); note({ operation, state: 'terminal_observed' }); return r;
}
function originalInputs() {
  for (const [file, expected] of Object.entries(prep.inputs)) {
    assert.ok(file.startsWith(ROOT + '/') || file.startsWith('/tmp/opencode/postgres-stage-mutation-ledger/') || file.startsWith(path.join(REPO, 'artifacts/validation/')));
    assert.equal(hash(privateBytes(file)), expected, 'Historical evidence changed.');
  }
}
async function sources() {
  for (const pin of prep.archives) {
    const file = SOURCE + pin.name + '.lz4';
    const actual = (await exec(['sh', '-eu', '-c',
      'test -f "$1" && test ! -L "$1" && test "$(readlink -f "$1")" = "$1" && sha256sum "$1"', 'archive-source', file])).toString().trim().split(/\s+/)[0];
    assert.equal(actual, pin.sha256, 'Pinned source archive changed.');
    assert.equal(Number((await exec(['stat', '-c', '%s', file])).toString().trim()), pin.sizeBytes);
  }
}
async function snapshot(ids) {
  return ids.length ? (await engine(['container', 'inspect', '--format', '{{.Id}} {{.State.StartedAt}} {{.RestartCount}}', ...ids])).toString() : '';
}
try {
  assert.ok(!process.env.E2E_ALLOW_MUTATIONS, 'Old mutation authorization is not accepted.');
  assert.ok(!fs.existsSync(RECEIPT) && !fs.existsSync(HOST), 'This staging operation is already reserved; do not repeat or rename.');
  assert.ok(prep.archives.length > 0 && prep.archives.length <= 16);
  assert.ok(prep.archives.reduce((n, x) => n + x.sizeBytes, 0) <= 64 * 1024 * 1024);
  assert.equal(new Set(prep.archives.map(x => x.name)).size, prep.archives.length);
  for (const pin of prep.archives) {
    assert.match(pin.name, /^[0-9A-F]{24}$/); assert.match(pin.sha256, /^[0-9a-f]{64}$/);
    assert.ok(Number.isInteger(pin.sizeBytes) && pin.sizeBytes > 0 && pin.sizeBytes <= 32 * 1024 * 1024);
  }
  for (const [file, expected] of Object.entries(prep.files)) {
    assert.ok(!path.isAbsolute(file) && !file.includes('..'));
    assert.equal(hash(fs.readFileSync(path.join(REPO, file))), expected, 'Prepared archive checker changed.');
  }
  originalInputs();
  const readReceipt = privateBytes(ROOT + '/readonly-receipt.jsonl').toString().trim().split('\n').map(x => JSON.parse(x));
  assert.equal(readReceipt.at(-1).state, 'read_only_completed_with_explicit_blocks');
  const owned = JSON.parse((await engine(['container', 'inspect', '--format', '{{json .}}', ID])).toString());
  assert.equal(owned.Id, ID); assert.equal(owned.Config.Labels['io.dunckops.native-evidence-validation'], RUN);
  assert.equal('sha256:' + owned.Image.replace(/^sha256:/, ''), prep.imageId);
  assert.ok(owned.State.Running && owned.Mounts.some(x => x.Name === 'pg-native-evidence-20261110-v1-data' && x.Destination === '/validation'));
  await exec(['sh', '-eu', '-c', 'test ! -e "$1" && test ! -L "$1"', 'archive-target', STAGE]);
  const hostSpace = fs.statfsSync(ROOT); assert.ok(hostSpace.bavail * hostSpace.bsize >= 1024 * 1024 * 1024);
  const space = (await exec(['stat', '-f', '-c', '%a %S', '/validation/backups'])).toString().trim().split(/\s+/).map(Number);
  assert.ok(space.length === 2 && space[0] * space[1] >= 1024 * 1024 * 1024);
  await sources();
  const baseline = JSON.parse(privateBytes(ROOT + '/runtime-baseline.private.json'));
  assert.equal(await snapshot(baseline.ids), baseline.baseline);
  const targetSnapshot = await snapshot([ID]);
  item('pinned-archive-inputs-and-exclusive-staging-preflight');
  if (execute) {
    assert.equal(process.env.E2E_ALLOW_ARCHIVE_STAGING, RUN, 'Explicit archive staging authorization required.');
    receipt = fs.openSync(RECEIPT, 'wx', 0o600);
    note({ scope: report.scope, state: 'opened_staging_only', databaseMutationsSubmitted: 0 });
    const fd = fs.openSync(ROOT, 'r'); fs.fsyncSync(fd); fs.closeSync(fd);
    await stageOperation('create-exclusive-staging-directories', async () => {
      fs.mkdirSync(HOST, { mode: 0o700 }); report.stagingPerformed = true;
      fs.mkdirSync(HOST + '/encoded', { mode: 0o700 }); fs.mkdirSync(HOST + '/raw', { mode: 0o700 });
      await exec(['sh', '-eu', '-c', 'umask 077; mkdir "$1"; mkdir "$1/input" "$1/input/wal_005" "$1/decoded" "$1/cache" "$1/home"', 'archive-stage', STAGE]);
    });
    for (const pin of prep.archives) {
      const src = SOURCE + pin.name + '.lz4', dst = STAGE + '/input/wal_005/' + pin.name + '.lz4';
      await stageOperation('copy-pinned-archive-' + pin.name, () => exec(['sh', '-eu', '-c',
        'umask 077; ulimit -f 65536; test ! -e "$2" && test ! -L "$2"; cp "$1" "$2"; chmod 400 "$2"', 'archive-copy', src, dst]));
      assert.equal((await exec(['sha256sum', dst])).toString().trim().split(/\s+/)[0], pin.sha256);
      assert.equal(Number((await exec(['stat', '-c', '%s', dst])).toString().trim()), pin.sizeBytes);
      const encoded = await exec(['cat', dst], { limit: 32 * 1024 * 1024 });
      assert.equal(encoded.length, pin.sizeBytes); assert.equal(hash(encoded), pin.sha256);
      writePrivate(HOST + '/encoded/' + pin.name + '.lz4', encoded);
    }
    const decoderConfig = JSON.stringify({ WALG_FILE_PREFIX: STAGE + '/input', WALG_DOWNLOAD_CONCURRENCY: 1,
      WALG_PREFETCH_DIR: STAGE + '/cache', WALG_LOG_LEVEL: 'ERROR' });
    await stageOperation('pin-decoder-to-copied-local-input-only', () => exec(['sh', '-eu', '-c',
      'umask 077; set -C; printf "%s" "$2" > "$1/decoder.json"; chmod 400 "$1/decoder.json"; chmod 500 "$1/input" "$1/input/wal_005"', 'archive-config', STAGE, decoderConfig]));
    const index = [];
    for (const pin of prep.archives) {
      await stageOperation('decode-copied-archive-' + pin.name, () => exec(['sh', '-eu', '-c',
        'umask 077; ulimit -f 65536; ulimit -t 30; test ! -e "$1/decoded/$2" && test ! -L "$1/decoded/$2"; cd "$1"; exec env -i PATH=/usr/local/bin:/usr/bin:/bin HOME="$1/home" LC_ALL=C timeout -s KILL 60 /usr/local/bin/wal-g --config "$1/decoder.json" wal-fetch "$2" "$1/decoded/$2"', 'archive-decode', STAGE, pin.name]));
      assert.equal(Number((await exec(['stat', '-c', '%s', STAGE + '/decoded/' + pin.name])).toString().trim()), 16 * 1024 * 1024);
      const raw = await exec(['cat', STAGE + '/decoded/' + pin.name], { limit: 16 * 1024 * 1024 });
      assert.equal(raw.length, 16 * 1024 * 1024); writePrivate(HOST + '/raw/' + pin.name, raw);
      index.push({ name: pin.name, encodedFile: HOST + '/encoded/' + pin.name + '.lz4', rawFile: HOST + '/raw/' + pin.name });
    }
    writePrivate(HOST + '/index.private.json', JSON.stringify({ runId: RUN, files: index }));
    const component = await command('dotnet', [DLL, '--archive-check', HOST + '/index.private.json']);
    const lines = component.stdout.toString().split('\n').filter(x => x.startsWith('SANITIZED_ARCHIVE_REPORT_JSON='));
    assert.equal(lines.length, 1);
    const result = JSON.parse(lines[0].slice('SANITIZED_ARCHIVE_REPORT_JSON='.length));
    assert.equal(result.runId, RUN); assert.equal(result.pitrApproved, false); assert.equal(result.productionCatalogBindingProven, false);
    assert.ok(result.cases.length >= prep.archives.length);
    for (const c of result.cases) {
      assert.match(c.name, /^[a-z0-9_.-]+$/); assert.ok(['PASSOU', 'FALHOU'].includes(c.status));
      if (c.errorType) assert.match(c.errorType, /^[A-Za-z0-9]+$/);
      item(c.name, c.status, c.errorType ? { errorType: c.errorType } : {});
    }
    assert.equal(component.code, 0, 'Archive byte/header binding failed; preserve staging.');
    const plan = result.nativeRange;
    assert.ok(plan && /^[0-9A-F]{1,8}\/[0-9A-F]{1,8}$/.test(plan.startLsn) && /^[0-9A-F]{1,8}\/[0-9A-F]{1,8}$/.test(plan.finishLsn));
    assert.deepEqual(plan.files, prep.archives.map(x => x.name));
    assert.equal(plan.timeline, prep.timeline);
    assert.equal(plan.startLsn, prep.startLsn); assert.equal(plan.finishLsn, prep.finishLsn);
    const rawFiles = plan.files.map(x => STAGE + '/decoded/' + x);
    const rawBefore = (await exec(['sha256sum', ...rawFiles])).toString();
    const encodedFiles = prep.archives.map(x => STAGE + '/input/wal_005/' + x.name + '.lz4');
    const encodedBefore = (await exec(['sha256sum', ...encodedFiles])).toString();
    const crc = await command('/usr/bin/podman', ['--remote=false', 'exec', '--user', 'postgres', '--env', 'LC_ALL=C', ID,
      'timeout', '-s', 'KILL', '60', 'pg_waldump', '--quiet', `--path=${STAGE}/decoded`, `--timeline=${plan.timeline}`, `--start=${plan.startLsn}`, `--end=${plan.finishLsn}`]);
    assert.equal((await exec(['sha256sum', ...rawFiles])).toString(), rawBefore);
    assert.equal((await exec(['sha256sum', ...encodedFiles])).toString(), encodedBefore);
    for (const pin of prep.archives) {
      assert.equal((await exec(['sha256sum', STAGE + '/input/wal_005/' + pin.name + '.lz4'])).toString().trim().split(/\s+/)[0], pin.sha256);
      assert.equal(hash(privateBytes(HOST + '/raw/' + pin.name)), rawBefore.split('\n').find(x => x.endsWith('/' + pin.name)).split(/\s+/)[0]);
    }
    item('pinned-archive-declared-range-record-crc', crc.code === 0 ? 'PASSOU' : 'FALHOU', { temporalRecoveryProven: false, productionCatalogBindingProven: false });
    await sources(); originalInputs();
    assert.equal(await snapshot(baseline.ids), baseline.baseline); assert.equal(await snapshot([ID]), targetSnapshot);
    item('source-archives-original-evidence-and-runtimes-preserved');
    item('production-catalog-and-base-payload-binding', 'BLOQUEADO');
    item('persistence-end-to-end', 'BLOQUEADO'); item('temporal-recovery-101', 'BLOQUEADO');
    note({ state: report.cases.some(x => x.status === 'FALHOU') ? 'staging_validation_failed' : 'staging_completed_with_explicit_blocks', cleanupPerformed: false });
  } else console.log('PREPARADO: nenhum arquivo copiado/decodificado; nenhum backup, restore, WAL switch ou teste executado.');
} catch (error) {
  item('archive-stage-runner', 'FALHOU', { operation, errorType: error.name }); process.exitCode = 1;
  if (receipt !== undefined) note({ state: 'reconciliation_required_staging_only', operation, errorType: error.name });
} finally {
  if (receipt !== undefined) {
    fs.closeSync(receipt); report.finishedAt = new Date().toISOString();
    const dir = path.join(REPO, 'artifacts/validation'); fs.mkdirSync(dir, { recursive: true, mode: 0o700 });
    const file = path.join(dir, 'postgres-archive-evidence-20261110-v1.json');
    writePrivate(file, JSON.stringify(report, null, 2));
    writePrivate(file.replace(/\.json$/, '.md'), `# PostgreSQL — arquivos WAL fixados e staging isolado\n\nPITR/stage não aprovados. Sem novos backups/restores/WAL switches ou escrita no banco. Houve apenas staging em áreas exclusivas.\n\n| Caso | Resultado |\n|---|---|\n${report.cases.map(x => `| ${x.name} | ${x.status} |`).join('\n')}\n\nPreservar staging e todos os recibos/cercas. Não repetir nem limpar.\n`);
    console.log('Relatorio sanitizado:', file);
    if (report.cases.some(x => x.status === 'FALHOU')) process.exitCode = 1;
  }
}
