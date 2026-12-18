#!/usr/bin/env node
// Lab VM helper for agents (Linux and Windows). Reads ../../../../.env.lab (gitignored).
// Usage:
//   node lab.mjs state                 VM health: services, demo databases, native collectors, memory, disk
//   node lab.mjs psql "<sql>"          run SQL on the control database (pitr)
//   node lab.mjs exec "<shell>"        run a root shell command inside the VM
//   node lab.mjs api <METHOD> <path> [json]   call the API with a fresh session (cookie + CSRF)
import { execFileSync } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..', '..', '..', '..');
export function loadEnv() {
  let text;
  try { text = readFileSync(join(root, '.env.lab'), 'utf8'); }
  catch { throw new Error(`Missing ${join(root, '.env.lab')}. Create it from the variables listed in .agents/skills/vm-lab/SKILL.md.`); }
  const env = Object.fromEntries(text.split(/\r?\n/).filter(l => /^[A-Z_]+=/.test(l)).map(l => [l.slice(0, l.indexOf('=')), l.slice(l.indexOf('=') + 1)]));
  for (const k of ['LAB_VM', 'LAB_PANEL', 'LAB_USER', 'LAB_PASSWORD', 'LAB_COMPOSE_DIR']) if (!env[k]) throw new Error(`.env.lab: ${k} is required`);
  return env;
}

// One argv to multipass, one bash -c inside the VM: no host shell quoting differences between Linux and Windows.
// Input travels base64-encoded inside the command: multipass.exe on Windows never forwards stdin EOF,
// so `input` through a pipe hangs there. Large inputs: transfer a file instead.
export function vm(env, script, { input } = {}) {
  if (input !== undefined) {
    const encoded = Buffer.from(input, 'utf8').toString('base64');
    if (encoded.length > 24000) throw new Error('vm input too large for one command; use multipass transfer.');
    script = `printf %s '${encoded}' | base64 -d | { ${script}\n}`;
  }
  return execFileSync('multipass', ['exec', env.LAB_VM, '--', 'sudo', 'bash', '-c', script],
    { encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'], maxBuffer: 64 * 1024 * 1024 });
}

export const psql = (env, sql) => vm(env, `docker exec -i dunckops-postgres psql -U pitr -d pitr -v ON_ERROR_STOP=1 -P pager=off -f -`, { input: sql });

// Logged-in session for scripts: call(method, path, body?) -> { status, data }. Sessions expire: create one per phase.
export async function session(env, lang = process.env.LAB_LANG ?? 'pt-BR') {
  const base = env.LAB_PANEL.replace(/\/$/, '') + '/api/v1';
  let cookie = '';
  const keep = r => { const set = r.headers.getSetCookie?.() ?? []; if (set.length) cookie = [cookie, ...set.map(c => c.split(';')[0])].filter(Boolean).join('; '); };
  const csrf = async () => { const r = await fetch(base + '/auth/csrf-token', { headers: { cookie } }); keep(r); return (await r.json()).csrfToken; };
  let token = await csrf();
  const login = await fetch(base + '/auth/login', { method: 'POST', headers: { cookie, 'content-type': 'application/json', 'x-csrf-token': token },
    body: JSON.stringify({ email: env.LAB_USER, password: env.LAB_PASSWORD }) });
  keep(login);
  if (!login.ok) throw new Error(`login failed: HTTP ${login.status}`);
  token = await csrf();
  return async (method, path, body) => {
    const r = await fetch(base + path, { method, headers: { cookie, 'x-csrf-token': token, 'accept-language': lang,
      ...(body !== undefined ? { 'content-type': 'application/json' } : {}) }, body: body !== undefined ? JSON.stringify(body) : undefined });
    const text = await r.text();
    let data = text; try { data = JSON.parse(text); } catch { /* plain text */ }
    return { status: r.status, data };
  };
}

async function api(env, method, path, body) {
  const base = env.LAB_PANEL.replace(/\/$/, '') + '/api/v1';
  let cookie = '';
  const keep = r => { const set = r.headers.getSetCookie?.() ?? []; if (set.length) cookie = [cookie, ...set.map(c => c.split(';')[0])].filter(Boolean).join('; '); };
  const csrf = async () => { const r = await fetch(base + '/auth/csrf-token', { headers: { cookie } }); keep(r); return (await r.json()).csrfToken; };
  let token = await csrf();
  const login = await fetch(base + '/auth/login', { method: 'POST', headers: { cookie, 'content-type': 'application/json', 'x-csrf-token': token },
    body: JSON.stringify({ email: env.LAB_USER, password: env.LAB_PASSWORD }) });
  keep(login);
  if (!login.ok) throw new Error(`login failed: HTTP ${login.status}`);
  token = await csrf(); // the antiforgery token is bound to the authenticated session
  const r = await fetch(base + path, { method, headers: { cookie, 'x-csrf-token': token, 'accept-language': process.env.LAB_LANG ?? 'pt-BR', ...(body ? { 'content-type': 'application/json' } : {}) }, body });
  const text = await r.text();
  console.log(`HTTP ${r.status}`);
  console.log(text);
}

function state(env) {
  const demo = (env.LAB_DEMO_DATABASES || '').split(',').filter(Boolean);
  const inList = demo.map(d => `'${d.replace(/'/g, "''")}'`).join(',') || "''";
  console.log(vm(env, `
echo '== services'; docker ps --format '{{.Names}}\\t{{.Status}}\\t{{.Image}}' | grep -E '^dunckops-' | sort
echo; echo '== memory / disk'; grep -E 'MemTotal|MemAvailable' /proc/meminfo; df -h / | tail -1
echo; echo '== docker disk'; docker system df
echo; echo '== dangling images'; docker images -f dangling=true -q | wc -l`));
  console.log('== demo databases and native collectors');
  console.log(psql(env, `
select d.name, case d.engine when 0 then 'postgresql' when 1 then 'mongodb' when 2 then 'mysql' when 3 then 'mariadb' when 5 then 'cassandra' else d.engine::text end as engine,
  d.status, (select a."State" from engine_actors a join engine_sources s on s."Id" = a."SourceId"
     where s."DatabaseInstanceId" = d.id and a."Kind" = 'collector' order by a."CreatedAt" desc limit 1) as last_collector,
  (select a."ActorId" from engine_actors a join engine_sources s on s."Id" = a."SourceId"
     where s."DatabaseInstanceId" = d.id and a."Kind" = 'collector' order by a."CreatedAt" desc limit 1) as collection_id
from database_instances d where d."IsActive" order by d.name in (${inList}) desc, d.name;
select status, count(*) from job_executions where created_at > now() - interval '24 hours' group by status order by status;`));
}

// CLI only when run directly; deploy-vm imports loadEnv/vm.
if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const [cmd, ...args] = process.argv.slice(2);
  const env = loadEnv();
  if (cmd === 'state') state(env);
  else if (cmd === 'psql') console.log(psql(env, args.join(' ')));
  else if (cmd === 'exec') console.log(vm(env, args.join(' ')));
  else if (cmd === 'api') await api(env, (args[0] || 'GET').toUpperCase(), args[1], args[2]);
  else { console.error('usage: node lab.mjs state | psql "<sql>" | exec "<shell>" | api <METHOD> <path> [json]'); process.exit(2); }
}
