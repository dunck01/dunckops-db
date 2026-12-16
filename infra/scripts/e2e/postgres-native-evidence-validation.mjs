import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';
import { spawn } from 'node:child_process';
import assert from 'node:assert/strict';
import { fileURLToPath } from 'node:url';

// Component validation, NOT portal E2E. Never reaches the HML/API or a user source.
const ROOT = '/tmp/opencode/pg-native-evidence-validation';
const RUN = 'pg-native-observation-20261110-v1';
const NAME = 'pg-native-evidence-20261110-v1';
const DB = 'e2e_native_evidence_20261110_v1';
const VOLUME = NAME + '-data';
const NETWORK = NAME + '-internal';
const LABEL = 'io.dunckops.native-evidence-validation';
const REPO = path.resolve(fileURLToPath(new URL('../../..', import.meta.url)));
const DLL = 'infra/validation/postgres-native-evidence/bin/Debug/net10.0/DunckOps.PostgresEvidence.Validation.dll';
const MIGRATION = '20261110142112_AddPostgresNativeEvidenceObservations';
const mode = process.argv.slice(2);
assert.ok(mode.length === 1 && ['--inspect', '--execute'].includes(mode[0]), 'Choose --inspect or --execute.');
const execute = mode[0] === '--execute';
process.umask(0o077);
const rootStat = fs.lstatSync(ROOT);
assert.ok(rootStat.isDirectory() && !rootStat.isSymbolicLink() && !(rootStat.mode & 0o077) && fs.realpathSync(ROOT) === ROOT);
function privateFile(file) {
  assert.ok(path.resolve(file).startsWith(ROOT + '/'));
  const stat = fs.lstatSync(file);
  assert.ok(stat.isFile() && !stat.isSymbolicLink() && !(stat.mode & 0o077), 'Private file protection required.');
  return fs.readFileSync(file);
}
const prep = JSON.parse(privateFile(ROOT + '/preparation.json'));
assert.equal(prep.runId, RUN);
assert.match(prep.imageId, /^sha256:[0-9a-f]{64}$/);
assert.equal(prep.pgMajor, 15);
const childEnv = { ...process.env };
for (const key of ['DOCKER_HOST', 'DOCKER_CONTEXT', 'CONTAINER_HOST', 'CONTAINER_CONNECTION', 'DATABASE_URL', 'PGHOST', 'PGPORT', 'PGUSER', 'PGDATABASE', 'PGPASSWORD', 'PGSERVICE', 'PGSERVICEFILE', 'PGPASSFILE']) delete childEnv[key];
const digest = bytes => crypto.createHash('sha256').update(bytes).digest('hex');
const report = { runId: RUN, scope: 'readers-and-isolated-postgresql-persistence', stageApproved: false, pitrApproved: false,
  startedAt: new Date().toISOString(), cases: [], resources: [], mutationUncertain: false };
let journal;
let operation = 'preflight';
const record = value => { fs.writeSync(journal, JSON.stringify({ runId: RUN, at: new Date().toISOString(), ...value }) + '\n'); fs.fsyncSync(journal); };
function writePrivate(file, value) { fs.writeFileSync(file, value, { flag: 'wx', mode: 0o600 }); }
async function command(program, args, { env = childEnv, timeout = 30_000, limit = 4 * 1024 * 1024 } = {}) {
  return new Promise((resolve, reject) => {
    const child = spawn(program, args, { cwd: REPO, env, stdio: ['ignore', 'pipe', 'pipe'], detached: true });
    const chunks = []; let size = 0; let failed = false;
    const stop = () => { try { process.kill(-child.pid, 'SIGTERM'); } catch {} };
    const timer = setTimeout(() => { failed = true; stop(); reject(new Error('command-timeout-reconcile')); }, timeout);
    child.stdout.on('data', b => { size += b.length; if (size > limit) { failed = true; stop(); reject(new Error('command-output-limit')); } else chunks.push(b); });
    // Never store raw stderr or print command arguments/environment.
    child.stderr.on('data', () => {});
    child.on('error', () => { clearTimeout(timer); reject(new Error('command-unavailable')); });
    child.on('close', code => { clearTimeout(timer); if (failed) return; if (code !== 0) reject(new Error('command-nonzero')); else resolve(Buffer.concat(chunks)); });
  });
}
const engine = args => command('/usr/bin/podman', ['--remote=false', ...args]);
const engineLong = (args, options = {}) => command('/usr/bin/podman', ['--remote=false', ...args], options);
async function mutation(name, action) {
  operation = name;
  record({ operation, state: 'dispatching' });
  const receipt = await action();
  record({ operation, state: 'terminal_observed' });
  return receipt;
}
const observation = (name, detail = {}) => { report.cases.push({ name, status: 'PASSOU', ...detail }); console.log(`${name}: PASSOU`); };
async function snapshots(ids) {
  if (!ids.length) return '';
  return (await engine(['container', 'inspect', '--format', '{{.Id}} {{.State.StartedAt}} {{.RestartCount}}', ...ids])).toString();
}
let baselineIds = [], baseline;
try {
  assert.equal(process.platform, 'linux');
  for (const [file, hash] of Object.entries(prep.files)) {
    assert.ok(!path.isAbsolute(file) && !file.includes('..'));
    assert.equal(digest(fs.readFileSync(path.join(REPO, file))), hash, 'Prepared build/source changed; coordinator must reconcile.');
  }
  const image = JSON.parse((await engine(['image', 'inspect', '--format', '{{json .}}', prep.imageId])).toString());
  assert.equal('sha256:' + image.Id.replace(/^sha256:/, ''), prep.imageId); assert.equal(image.Architecture, 'amd64');
  assert.ok(!fs.existsSync(ROOT + '/active.lock'), 'This isolated run is already fenced; do not repeat.');
  for (const [kind, format, name] of [['container', '{{.Names}}', NAME], ['volume', '{{.Name}}', VOLUME], ['network', '{{.Name}}', NETWORK]]) {
    const args = [kind, 'ls', ...(kind === 'container' ? ['--all'] : []), '--filter', `name=${name}`, '--format', format];
    assert.equal((await engine(args)).toString().trim(), '', 'Reserved resource name exists; do not reuse or rename.');
  }
  assert.ok(fs.existsSync(path.join(REPO, DLL)));
  observation('prepared-code-image-and-names', { pgMajor: 15, imagePinned: true });
  if (!execute) {
    console.log('PREPARADO: nenhum container/banco iniciado; PITR e stage continuam bloqueados.');
  } else {
    assert.equal(process.env.E2E_ALLOW_MUTATIONS, RUN, 'Explicit isolated mutation authorization required.');
    const fence = fs.openSync(ROOT + '/active.lock', 'wx', 0o600);
    fs.writeSync(fence, JSON.stringify({ runId: RUN, scope: report.scope })); fs.fsyncSync(fence); fs.closeSync(fence);
    journal = fs.openSync(ROOT + '/ledger.jsonl', 'ax', 0o600);
    const directory = fs.openSync(ROOT, 'r'); fs.fsyncSync(directory); fs.closeSync(directory);
    record({ state: 'opened' });
    baselineIds = (await engine(['container', 'ls', '--all', '--quiet', '--no-trunc'])).toString().trim().split(/\s+/).filter(Boolean);
    baseline = await snapshots(baselineIds);
    writePrivate(ROOT + '/runtime-baseline.private.json', JSON.stringify({ ids: baselineIds, baseline }));
    await mutation('create-isolated-volume', () => engine(['volume', 'create', '--label', `${LABEL}=${RUN}`, VOLUME]));
    assert.equal((await engine(['volume', 'inspect', '--format', `{{.Name}} {{index .Labels "${LABEL}"}}`, VOLUME])).toString().trim(), `${VOLUME} ${RUN}`);
    report.resources.push({ kind: 'volume', name: VOLUME });
    await mutation('create-internal-network', () => engine(['network', 'create', '--internal', '--label', `${LABEL}=${RUN}`, NETWORK]));
    assert.equal((await engine(['network', 'inspect', '--format', `{{.Name}} {{.Internal}} {{index .Labels "${LABEL}"}}`, NETWORK])).toString().trim(), `${NETWORK} true ${RUN}`);
    report.resources.push({ kind: 'network', name: NETWORK });
    const id = (await mutation('create-isolated-container', () => engine([
      'run', '--detach', '--name', NAME, '--pull=never', '--restart=no', '--image-volume=ignore', '--label', `${LABEL}=${RUN}`,
      '--network', NETWORK, '--publish', '127.0.0.1::5432', '--memory', '768m', '--cpus', '2', '--pids-limit', '256',
      '--volume', `${VOLUME}:/validation`, '--volume', `${ROOT}/password.private:/run/secrets/validation-password:ro,Z`,
      '--env', 'PGDATA=/validation/data', '--env', `POSTGRES_DB=${DB}`, '--env', 'POSTGRES_USER=postgres',
      '--env', 'POSTGRES_PASSWORD=', '--env', 'POSTGRES_PASSWORD_FILE=/run/secrets/validation-password',
      '--env', 'POSTGRES_HOST_AUTH_METHOD=scram-sha-256', '--env', 'PGUSER=postgres', '--env', `PGDATABASE=${DB}`,
      '--env', 'PGHOST=/var/run/postgresql', '--env', 'WALG_FILE_PREFIX=/validation/backups', '--env', 'WALG_S3_PREFIX=',
      '--env', 'AWS_ACCESS_KEY_ID=', '--env', 'AWS_SECRET_ACCESS_KEY=', '--env', 'WALG_DELTA_MAX_STEPS=0', '--env', 'WALG_UPLOAD_CONCURRENCY=1',
      '--entrypoint', '/bin/sh', prep.imageId, '-c',
      'mkdir -p /validation/backups && chown postgres:postgres /validation/backups && exec /usr/local/bin/docker-entrypoint.sh "$@"',
      'validation-entrypoint', 'postgres', '-c', 'wal_level=replica', '-c', 'archive_mode=on',
      '-c', 'archive_command=/usr/local/bin/wal-g wal-push %p', '-c', 'shared_preload_libraries=',
      '-c', 'shared_buffers=32MB', '-c', 'max_connections=20', '-c', 'listen_addresses=*'
    ]))).toString().trim();
    assert.match(id, /^[0-9a-f]{64}$/);
    const owned = JSON.parse((await engine(['container', 'inspect', '--format', '{{json .}}', id])).toString());
    assert.equal(owned.Config.Labels[LABEL], RUN); assert.equal('sha256:' + owned.Image.replace(/^sha256:/, ''), prep.imageId);
    assert.ok(owned.Mounts.some(x => x.Name === VOLUME && x.Destination === '/validation'));
    const bindings = owned.NetworkSettings.Ports['5432/tcp']; assert.equal(bindings.length, 1);
    assert.equal(bindings[0].HostIp, '127.0.0.1');
    const port = Number(bindings[0].HostPort); assert.ok(Number.isInteger(port) && port > 1024 && port !== 5432);
    report.resources.push({ kind: 'container', containerId: id, name: NAME, volume: VOLUME, network: NETWORK, loopbackOnly: true });
    record({ state: 'resources_observed', containerId: id });
    const sql = query => engine(['exec', '--user', 'postgres', id, 'psql', '-U', 'postgres', '-d', DB, '-XAt', '-v', 'ON_ERROR_STOP=1', '-c', query]);
    const readyUntil = Date.now() + 90_000; let ready = false;
    while (Date.now() < readyUntil) {
      try { await engine(['exec', '--user', 'postgres', id, 'pg_isready', '-U', 'postgres', '-d', DB]); ready = true; break; }
      catch { await new Promise(resolve => setTimeout(resolve, 500)); }
    }
    assert.ok(ready, 'Isolated database readiness not observed.');
    await mutation('seed-isolated-marker-and-synthetic-data', () => sql(
      `CREATE TABLE native_evidence_validation_marker(run_id text PRIMARY KEY); INSERT INTO native_evidence_validation_marker VALUES ('${RUN}'); ` +
      'CREATE TABLE native_evidence_fixture(id integer PRIMARY KEY, payload text NOT NULL); INSERT INTO native_evidence_fixture SELECT n, md5(n::text) FROM generate_series(1,100) n;'));
    const identity = JSON.parse((await sql("SELECT json_build_object('systemIdentifier',(pg_control_system()).system_identifier::text,'pgMajor',current_setting('server_version_num')::integer / 10000,'timeline',(pg_control_checkpoint()).timeline_id,'segmentBytes',pg_size_bytes(current_setting('wal_segment_size')));" )).toString());
    assert.equal(identity.pgMajor, 15); assert.equal(identity.segmentBytes, 16 * 1024 * 1024);
    assert.match(identity.systemIdentifier, /^[0-9]{1,20}$/);
    const password = privateFile(ROOT + '/password.private').toString().trim(); assert.match(password, /^[0-9a-f]{64}$/);
    const connectionString = `Host=127.0.0.1;Port=${port};Database=${DB};Username=postgres;Password=${password};Timeout=5;Command Timeout=60;Pooling=false`;
    const env = { ...childEnv, DUNCKOPS_EF_NO_ENV: '1', ConnectionStrings__DefaultConnection: connectionString, E2E_ALLOW_MUTATIONS: RUN };
    await mutation('apply-migrations-only-to-isolated-database', () => command('pnpm', ['db:update', MIGRATION], { env, timeout: 240_000, limit: 8 * 1024 * 1024 }));
    observation('isolated-migrations-applied');
    await mutation('single-native-walg-backup-isolated-only', () => engineLong(['exec', '--user', 'postgres', id,
      '/usr/local/bin/wal-g', 'backup-push', '/validation/data'], { timeout: 180_000, limit: 8 * 1024 * 1024 }));
    const bases = (await engine(['exec', '--user', 'postgres', id, 'find', '/validation/backups/basebackups_005', '-mindepth', '1', '-maxdepth', '1', '-type', 'd', '-name', 'base_*'])).toString().trim().split('\n').filter(Boolean);
    assert.equal(bases.length, 1); const backupName = path.basename(bases[0]);
    assert.match(backupName, /^base_[0-9A-F]{24}(?:_[0-9A-F]{1,16})?$/);
    const metadata = await engineLong(['exec', '--user', 'postgres', id, 'cat', `${bases[0]}/metadata.json`], { limit: 256 * 1024 });
    const sentinel = await engineLong(['exec', '--user', 'postgres', id, 'cat', `/validation/backups/basebackups_005/${backupName}_backup_stop_sentinel.json`], { limit: 256 * 1024 });
    writePrivate(ROOT + '/native-metadata.private.json', metadata); writePrivate(ROOT + '/native-sentinel.private.json', sentinel);
    const walName = (await mutation('single-wal-switch-isolated-only', () => sql('SELECT pg_walfile_name(pg_switch_wal());'))).toString().trim();
    assert.match(walName, /^[0-9A-F]{24}$/);
    const wal = await engineLong(['exec', '--user', 'postgres', id, 'cat', `/validation/data/pg_wal/${walName}`], { limit: 64 * 1024 * 1024 });
    assert.equal(wal.length, identity.segmentBytes); writePrivate(ROOT + '/native-wal.private', wal);
    writePrivate(ROOT + '/component-config.private.json', JSON.stringify({ runId: RUN, connectionString, port, ...identity, walName, backupName,
      metadataFile: ROOT + '/native-metadata.private.json', sentinelFile: ROOT + '/native-sentinel.private.json',
      walFile: ROOT + '/native-wal.private', reportFile: ROOT + '/component-report.json' }));
    await mutation('execute-prepared-component-validation-once', () => command('dotnet', [DLL, ROOT + '/component-config.private.json'], { env, timeout: 180_000, limit: 1024 * 1024 }));
    const component = JSON.parse(privateFile(ROOT + '/component-report.json'));
    assert.equal(component.runId, RUN); assert.equal(component.stageApproved, false); assert.equal(component.pitrApproved, false);
    assert.ok(component.cases.length >= 30 && component.cases.every(x => x.status === 'PASSOU'));
    for (const item of component.cases) { assert.match(item.name, /^[a-z0-9_.-]+$/); observation(item.name); }
    assert.equal(await snapshots(baselineIds), baseline, 'An existing local runtime changed; reconcile.');
    observation('existing-local-runtimes-preserved');
    record({ state: 'closed_terminal_observed', resourceCounts: { container: 1, volume: 1, network: 1 }, cleanupPerformed: false });
  }
} catch (error) {
  report.cases.push({ name: 'runner', status: 'FALHOU', errorType: error.name, operation });
  if (journal !== undefined) {
    report.mutationUncertain = true;
    record({ state: 'reconciliation_required', errorType: error.name });
    // Include sanitized component failures when its durable receipt exists.
    if (fs.existsSync(ROOT + '/component-report.json')) {
      const component = JSON.parse(privateFile(ROOT + '/component-report.json'));
      for (const x of component.cases ?? []) if (/^[a-z0-9_.-]+$/.test(x.name) && ['PASSOU', 'FALHOU'].includes(x.status))
        report.cases.push({ name: x.name, status: x.status, ...(x.errorType ? { errorType: x.errorType } : {}) });
    }
  }
  console.log('FALHOU/BLOQUEADO: preserve recursos e diario; nao repita nem troque nomes.');
  process.exitCode = 1;
} finally {
  if (journal !== undefined) {
    fs.closeSync(journal); report.finishedAt = new Date().toISOString();
    const artifacts = path.join(REPO, 'artifacts/validation'); fs.mkdirSync(artifacts, { recursive: true, mode: 0o700 });
    const file = path.join(artifacts, 'postgres-native-evidence-pg-native-observation-20261110-v1.json');
    writePrivate(file, JSON.stringify(report, null, 2));
    writePrivate(file.replace(/\.json$/, '.md'), `# PostgreSQL — leitores e persistência isolados\n\nPITR aprovado: **não**. Stage aprovado: **não**.\n\n| Caso | Resultado |\n|---|---|\n${report.cases.map(x => `| ${x.name} | ${x.status} |`).join('\n')}\n\nRecursos com recibo: ${report.resources.filter(x => x.kind === 'container').length} container, ${report.resources.filter(x => x.kind === 'volume').length} volume, ${report.resources.filter(x => x.kind === 'network').length} rede. Em falha, reconciliar também intenções sem recibo. Preservar todos os recursos, artefatos privados e diário. Não repetir a execução.\n`);
    console.log('Relatorio sanitizado:', file);
  }
}
