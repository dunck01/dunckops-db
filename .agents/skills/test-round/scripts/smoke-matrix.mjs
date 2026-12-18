#!/usr/bin/env node
// Functional smoke matrix on the lab VM, through the API with the same payloads and defaults the UI sends.
// Usage: node smoke-matrix.mjs [--engines postgresql,mongodb,mysql,mariadb[,cassandra]] [--quick] [--keep]
// --quick (~10 min, day-to-day after a fix): PostgreSQL + MySQL on the Local storage only, plus the external database.
// The full matrix stays mandatory before a commit or release.
// For each engine x storage (UI default and "Local disk / NAS"): create -> protection -> data -> engine checks ->
// delete with storage content. PostgreSQL also: time PITR window, restore validation. Plus an external PostgreSQL:
// logical backup -> proof -> restore into a new database on Local storage. One engine at a time (5 GB VM).
// Writes artifacts/release-test/smoke-<UTC>.md and exits 1 when any check fails. Cassandra is opt-in (RAM).
import { randomBytes } from 'node:crypto';
import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { loadEnv, session, vm } from '../../vm-lab/scripts/lab.mjs';

const args = process.argv.slice(2);
const quick = args.includes('--quick');
const engines = (args.includes('--engines') ? args[args.indexOf('--engines') + 1] : quick ? 'postgresql,mysql' : 'postgresql,mongodb,mysql,mariadb').split(',');
const env = loadEnv();
const repoRoot = join(import.meta.dirname, '..', '..', '..', '..');
const stamp = new Date().toISOString().replace(/[-:]/g, '').slice(0, 13);
// Random throwaway credentials for disposable lab databases.
const secret = (n = 12) => 'S' + randomBytes(n).toString('hex');
const pgUrl = (user, password, host, port, db) => `postgresql://${user}:${password}@${host}:${port}/${db}`;
const sleep = ms => new Promise(r => setTimeout(r, ms));
const sql = q => vm(env, 'docker exec -i dunckops-postgres psql -U pitr -d pitr -At -v ON_ERROR_STOP=1 -f -', { input: q }).trim();
const results = [];
const check = (name, ok, detail = '') => { results.push({ name, ok, detail }); console.log(`${ok ? 'PASS' : 'FAIL'} ${name}${detail ? ` - ${detail}` : ''}`); return ok; };
let call;
// Sessions and their CSRF token expire during a long run: log in again and repeat once.
const api = async (m, p, b) => { const r = await call(m, p, b); if (r.status === 401 || r.data?.code === 'security.csrf_invalid') { call = await session(env); return call(m, p, b); } return r; };
const terminal = s => ['completed', 'failed', 'deadletter', 'dead_letter', 'cancelled'].includes(String(s).toLowerCase());

async function waitJob(id, minutes, onPending) {
  const end = Date.now() + minutes * 60000;
  while (Date.now() < end) {
    const r = await api('GET', `/jobs/${id}`);
    const job = r.data?.job ?? {};
    if (terminal(job.status)) return { status: String(job.status).toLowerCase(), error: job.errorMessage ?? '' };
    if (onPending) await onPending(job);
    await sleep(10000);
  }
  return { status: 'timeout', error: `> ${minutes} min` };
}
async function waitFor(fn, minutes, every = 15000) {
  const end = Date.now() + minutes * 60000;
  while (Date.now() < end) { const v = await fn(); if (v) return v; await sleep(every); }
  return null;
}
const dbRow = name => {
  const [id, ctr, storage, port, bind] = sql(`select d.id, coalesce(d.container_id,''), coalesce(s.name,''), coalesce(d.published_port::text,''), coalesce(d.published_bind_address,'')
    from database_instances d left join storage_configs s on s.id = d.storage_config_id where d.name = '${name}'`).split('|');
  return id ? { id, ctr, storage, port, bind } : null;
};

const seed = {
  postgresql: (c, n, u, p) => `docker exec -e PGPASSWORD='${p}' ${c} psql -h 127.0.0.1 -U ${u} -d ${n} -Atc "create table if not exists t(id int primary key); insert into t select generate_series(1,100) on conflict do nothing; select pg_switch_wal();"`,
  mysql: (c, n, u, p) => `docker exec -e MYSQL_PWD='${p}' ${c} mysql -u${u} ${n} -e "create table if not exists t(id int primary key); insert ignore into t with recursive s(n) as (select 1 union all select n+1 from s where n<100) select n from s"`,
  mongodb: (c, n, u, p) => `docker exec ${c} mongosh --quiet "mongodb://${u}:${p}@127.0.0.1:27017/${n}?authSource=admin&directConnection=true" --eval "db.t.insertMany(Array.from({length:100},(_,i)=>({_id:i+1})))"`,
  cassandra: (c, n, u, p) => `docker exec ${c} cqlsh -u ${u} -p '${p}' -e "create table if not exists ${n}.t(id int primary key); insert into ${n}.t(id) values (1);"`,
};
seed.mariadb = (c, n, u, p) => seed.mysql(c, n, u, p).replace(' mysql ', ' mariadb ');

async function create(body) {
  for (let i = 0; i < 40; i++) {
    const r = await api('POST', `/projects/${body.projectId}/databases`, body);
    if (r.status === 409 && r.data?.code === 'company_quota.busy') { await sleep(15000); continue; }
    return r;
  }
}

async function deleteWithContent(label, name, prefix) {
  const row = dbRow(name);
  if (!row) return;
  // Right after a restart the chain renewal runs; the API answers 409 "wait" (database.native_operation_running): wait like a user.
  let r;
  for (let i = 0; i < 48; i++) {
    r = await api('DELETE', `/databases/${row.id}?removeFromDocker=true&deleteBranches=true&deleteStorageContent=true`);
    if (r.data?.code !== 'database.native_operation_running') break;
    await sleep(15000);
  }
  check(`${label}: excluir com conteúdo do storage`, r.status === 200, `HTTP ${r.status} ${r.data?.code ?? ''}`);
  if (r.status !== 200) await api('DELETE', `/databases/${row.id}?removeFromDocker=true&deleteBranches=true&deleteStorageContent=false`);
  const left = vm(env, `docker ps -aq --filter name='^${name}$' | wc -l; d=$(docker volume inspect -f '{{.Mountpoint}}' dunckops-local-backups)/${prefix}/${name}; [ -e "$d" ] && echo dir || echo nodir`).split('\n');
  check(`${label}: sem container depois da exclusão`, left[0].trim() === '0');
  if (prefix) check(`${label}: pasta Local removida`, left[1].trim() === 'nodir', `/backups/${prefix}/${name}`);
}

async function engineCase(engine, storage, ctx) {
  const name = `smk${engine.slice(0, 3)}${storage.key}`;
  const label = `${engine}/${storage.label}`;
  const user = 'smk', password = secret();
  const body = { projectId: ctx.project, name, engine, connectionString: '', storageConfigId: storage.id, provider: 'docker',
    isProvision: true, dbUsername: user, dbPassword: password };
  if (engine === 'postgresql') body.postgresVersion = String(ctx.pgLatest);
  else body.nativeProtectionIoAccepted = true;
  const r = await create(body);
  if (!check(`${label}: criar`, r.status >= 200 && r.status < 300, `HTTP ${r.status} ${r.data?.code ?? r.data?.detail ?? ''}`)) return;
  const created = r.data?.databaseInstance ?? r.data ?? {};
  const jobId = created.jobId ?? created.restoreJobId; // CreateDatabaseResult: { jobId } | { restoreJobId } | DatabaseInstance
  let seeded = false;
  const doSeed = async () => {
    const row = dbRow(name);
    if (seeded || !row?.ctr) return;
    try { vm(env, seed[engine](row.ctr, name, user, password)); seeded = true; } catch { /* container still starting */ }
  };
  // Cassandra waits for a schema before protecting; seeding during the wait mirrors a real user.
  const job = !jobId ? { status: 'completed', error: '' } : await waitJob(jobId, engine === 'cassandra' ? 25 : 12, engine === 'cassandra' ? doSeed : undefined);
  let row = dbRow(name);
  let protectedOk = job.status === 'completed', detail = `${job.status} ${job.error}`.trim();
  if (protectedOk && engine !== 'postgresql') {
    // Creation finishes before native protection: wait for snapshot + verification + log collection, as the UI does.
    const phase = await waitFor(async () => {
      if (engine === 'cassandra') await doSeed(); // Cassandra protects only after the keyspace has a table
      const r = sql(`select status||'|'||coalesce(result_json,'') from job_executions where type='engine_initial_protection'
        and (payload_json like '%${row.id}%') order by created_at desc limit 1`);
      return /^(Completed\|.*protection_collection_started|Failed|DeadLetter)/.test(r) ? r : null;
    }, engine === 'cassandra' ? 25 : 10, 10000);
    protectedOk = !!phase?.startsWith('Completed');
    detail = (phase ?? 'timeout').split('|')[0];
  }
  check(`${label}: proteção inicial`, protectedOk, detail);
  row = dbRow(name);
  check(`${label}: storage usado = escolhido`, row?.storage === storage.expect, `usado "${row?.storage}", esperado "${storage.expect}"`);
  await doSeed();
  check(`${label}: dados de teste gravados`, seeded);

  if (engine === 'postgresql') {
    const ev = await waitFor(() => sql(`select "State"||':'||coalesce("ReasonCode",'') from postgres_backup_evidence where "DatabaseInstanceId"='${row.id}' limit 1`), 3, 10000);
    check(`${label}: evidência WAL-G da base`, ev?.startsWith('metadata_observed'), ev ?? 'nenhuma');
    const window = await waitFor(async () => { vm(env, seed.postgresql(row.ctr, name, user, password)); const p = await api('GET', `/databases/${row.id}/pitr`); return p.data?.earliestRestorableTime ? p.data : null; }, 8, 30000);
    check(`${label}: janela de PITR por horário`, !!window, window ? `${window.earliestRestorableTime} → ${window.latestRestorableTime}` : 'não apareceu em 8 min');
    const v = await api('POST', `/databases/${row.id}/validate-restore`, {});
    const vid = v.data?.restoreJob?.id;
    const vj = vid ? await waitJob(vid, 8) : { status: `HTTP ${v.status}` };
    check(`${label}: validação de restore`, vj.status === 'completed', `${vj.status} ${vj.error}`.trim());
  } else {
    const port = vm(env, `docker port ${row.ctr} | head -1 | sed 's/.*://'`).trim();
    check(`${label}: porta publicada = docker port`, !!row.port && row.port === port, `registro ${row.bind}:${row.port}, docker ${port}`);
    const reveal = await api('POST', `/databases/${row.id}/connection-string`);
    const cs = String(reveal.data?.connectionString ?? '');
    check(`${label}: connection string com a porta publicada`, cs.includes(`:${port}`) || cs.includes(`Port=${port}`), cs.replace(password, '***').replace(/:[^:@/]+@/, ':***@').slice(0, 120));
    vm(env, `docker restart ${row.ctr} >/dev/null`);
    const after = vm(env, `docker port ${row.ctr} | head -1 | sed 's/.*://'`).trim();
    check(`${label}: porta estável após restart`, after === port, `${port} → ${after}`);
  }
  await deleteWithContent(label, name, storage.key === 'l' ? ctx.prefix : '');
}

async function externalCase(ctx) {
  const label = 'externo/logico-Local';
  const pw = randomBytes(12).toString('hex');
  vm(env, `docker rm -fv smkext-pg >/dev/null 2>&1; docker run -d --name smkext-pg -e POSTGRES_USER=ext -e POSTGRES_PASSWORD=${pw} -e POSTGRES_DB=extdb -p 25433:5432 docker.io/library/postgres:17-alpine >/dev/null &&
    for i in $(seq 1 30); do docker exec smkext-pg pg_isready -U ext -d extdb >/dev/null 2>&1 && break; sleep 2; done; sleep 3;
    docker exec smkext-pg psql -U ext -d extdb -Atc 'create table items(id int primary key); insert into items select generate_series(1,20)'`);
  try {
    const r = await create({ projectId: ctx.project, name: 'smkext', engine: 'postgresql', provider: 'external', isProvision: false,
      connectionString: pgUrl('ext', pw, env.LAB_IP, 25433, 'extdb'), storageConfigId: ctx.local.id, dbUsername: '', dbPassword: '' });
    if (!check(`${label}: cadastrar externo`, r.status >= 200 && r.status < 300, `HTTP ${r.status} ${JSON.stringify(r.data?.errors ?? r.data?.detail ?? '').slice(0, 200)}`)) return;
    const ext = dbRow('smkext');
    const b = await api('POST', `/databases/${ext.id}/logical-backups`);
    check(`${label}: iniciar backup lógico`, b.status < 300, `HTTP ${b.status}`);
    const done = await waitFor(async () => { const l = await api('GET', `/databases/${ext.id}/logical-backups`); const x = (l.data?.backups ?? l.data?.items ?? [])[0]; return x && ['completed', 'failed'].includes(x.status) ? x : null; }, 6, 10000);
    if (!check(`${label}: backup lógico`, done?.status === 'completed', done?.status ?? 'timeout')) return;
    await api('POST', `/databases/${ext.id}/logical-backups/${done.id}/verify`);
    const ver = await waitFor(async () => { const l = await api('GET', `/databases/${ext.id}/logical-backups`); const x = (l.data?.backups ?? l.data?.items ?? []).find(y => y.id === done.id); return x && x.verificationStatus !== 'not_verified' ? x : null; }, 6, 10000);
    check(`${label}: prova do backup`, ver?.verificationStatus === 'verified', ver?.verificationStatus ?? 'timeout');
    const rr = await api('POST', `/databases/${ext.id}/logical-backups/${done.id}/restore`, { name: 'smkextrest', username: 'smk', password: secret(10) });
    const rj = rr.data?.jobId ? await waitJob(rr.data.jobId, 10) : { status: `HTTP ${rr.status}` };
    check(`${label}: restaurar em banco novo (Local)`, rj.status === 'completed', `${rj.status} ${rj.error}`.trim());
    await deleteWithContent(`${label} restaurado`, 'smkextrest', ctx.prefix);
    const d = await api('DELETE', `/databases/${ext.id}?removeFromDocker=false&deleteBranches=false&deleteStorageContent=true`);
    check(`${label}: excluir externo`, d.status === 200, `HTTP ${d.status}`);
  } finally { vm(env, 'docker rm -fv smkext-pg >/dev/null 2>&1 || true'); }
}

call = await session(env);
const ctx = { prefix: `smk${stamp.slice(-4)}` };
const p = await api('POST', '/projects', { name: `Smoke ${stamp}`, slug: `smoke-${stamp.toLowerCase()}` });
ctx.project = p.data?.id ?? p.data?.project?.id;
if (!ctx.project) throw new Error(`project: HTTP ${p.status} ${JSON.stringify(p.data).slice(0, 200)}`);
try {
  const s = await api('POST', `/projects/${ctx.project}/storage`, { projectId: ctx.project, name: 'smk-local', provider: 'local', endpoint: '', bucket: 'local', region: '', prefix: ctx.prefix, accessKeyId: '', secretAccessKey: '' });
  ctx.local = { id: s.data?.id ?? s.data?.storageConfig?.id };
  const t = ctx.local.id ? await api('POST', `/storage/${ctx.local.id}/test`) : { status: s.status };
  check('storage Local: criar e testar', t.status < 300, `HTTP ${s.status}/${t.status}`);
  const versions = await api('GET', '/databases/postgres-runtime-versions');
  ctx.pgLatest = (versions.data ?? []).find?.(v => v.isLatest)?.major ?? 17;
  console.log(`PostgreSQL padrão da tela: ${ctx.pgLatest}`);
  // The UI default sends no storage id and labels it "MinIO Local Automático (Padrão)".
  // Project default: the bundled MinIO on installations that still have it, the local disk otherwise.
  const bundledMinio = sql("select count(*) from storage_configs where project_id = '" + ctx.project + "' and name = 'MinIO local'") !== '0';
  const storages = [{ key: 'm', label: 'padrão', id: undefined, expect: bundledMinio ? 'MinIO local' : 'Disco local' }, { key: 'l', label: 'Local', id: ctx.local.id, expect: 'smk-local' }];
  // Local/NAS is where uid/permission bugs live: --quick keeps only it.
  for (const engine of engines) for (const st of quick ? storages.filter(x => x.key === 'l') : storages) {
    try { await engineCase(engine, st, ctx); } catch (e) { check(`${engine}/${st.label}: execução`, false, e.message.slice(0, 200)); }
  }
  if (engines.includes('postgresql')) { try { await externalCase(ctx); } catch (e) { check('externo: execução', false, e.message.slice(0, 200)); } }
} finally {
  if (!args.includes('--keep')) {
    for (const id of sql(`select id from database_instances where project_id='${ctx.project}'`).split('\n').filter(Boolean))
      await api('DELETE', `/databases/${id}?removeFromDocker=true&deleteBranches=true&deleteStorageContent=false`);
    if (ctx.local?.id) check('storage Local: excluir sem bancos', (await api('DELETE', `/storage/${ctx.local.id}`)).status === 200);
    check('projeto: excluir', (await api('DELETE', `/projects/${ctx.project}`)).status === 200);
    const leftovers = vm(env, `docker ps -aq --filter label=pitr.managed=true | wc -l; docker volume ls -q -f dangling=true -f label=com.docker.volume.anonymous | wc -l;
      d=$(docker volume inspect -f '{{.Mountpoint}}' dunckops-local-backups)/${ctx.prefix}; [ -e "$d" ] && find "$d" -type f | wc -l || echo 0`).split('\n').map(x => x.trim());
    check('sobras: containers gerenciados', leftovers[0] === '0', leftovers[0]);
    check('sobras: volumes anônimos soltos', leftovers[1] === '0', leftovers[1]);
    check('sobras: arquivos no prefixo Local', leftovers[2] === '0', `${leftovers[2]} arquivo(s)`);
    vm(env, `d=$(docker volume inspect -f '{{.Mountpoint}}' dunckops-local-backups)/${ctx.prefix}; rm -rf "$d"; docker volume ls -q -f dangling=true -f label=com.docker.volume.anonymous | xargs -r docker volume rm >/dev/null`);
  }
}

const failed = results.filter(r => !r.ok);
const version = vm(env, `grep -h '^DUNCKOPS_VERSION=' ${env.LAB_COMPOSE_DIR}/.env`).trim();
const md = [`# Smoke matrix ${stamp} (${version})${quick ? ' — quick' : ''}`, '', `Motores: ${engines.join(', ')}. Falhas: ${failed.length}/${results.length}.`, '',
  '| Resultado | Verificação | Detalhe |', '|---|---|---|', ...results.map(r => `| ${r.ok ? 'PASS' : '**FAIL**'} | ${r.name} | ${r.detail.replace(/\|/g, '/')} |`)].join('\n');
mkdirSync(join(repoRoot, 'artifacts/release-test'), { recursive: true });
const file = join(repoRoot, `artifacts/release-test/smoke-${stamp}.md`);
writeFileSync(file, md + '\n');
console.log(`\n${failed.length ? 'FALHOU' : 'OK'}: ${results.length - failed.length}/${results.length} — ${file}`);
process.exit(failed.length ? 1 : 0);
