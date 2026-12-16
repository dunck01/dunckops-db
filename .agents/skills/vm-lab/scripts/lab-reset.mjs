#!/usr/bin/env node
// Reinstall the lab VM through the real customer path, then optionally put the working tree on top.
// Usage:
//   node lab-reset.mjs                      fresh install of the latest published release (get.dunckops.com/install.sh)
//   node lab-reset.mjs --version 0.1.183    fresh install of an older release (use before testing the panel updater)
//   node lab-reset.mjs --local              fresh install of the latest release, then the working tree:
//                                           compose files + api/worker/web/docker-agent + native runtimes (deploy.mjs)
//   --force                                 wipe even when projects still exist in the panel
// Keeps only /opt/dunckops/.env and the control database volume (owner account, lab user), so no manual
// setup is needed. Everything else is removed: managed databases and their volumes, backups and MinIO volumes,
// compose files and scripts. Volumes are therefore new, like on a customer VM.
import { execFileSync } from 'node:child_process';
import { copyFileSync, rmSync } from 'node:fs';
import { homedir } from 'node:os';
import { join } from 'node:path';
import { loadEnv, psql, vm } from './lab.mjs';

const args = process.argv.slice(2);
const flag = name => args.includes(name);
const version = flag('--version') ? args[args.indexOf('--version') + 1] : undefined;
if (flag('--version') && !/^\d+\.\d+\.\d+$/.test(version ?? '')) throw new Error('--version needs X.Y.Z');
const env = loadEnv();
const dir = env.LAB_COMPOSE_DIR;
const repoRoot = join(import.meta.dirname, '..', '..', '..', '..');
const compose = 'docker compose -f docker-compose.prod.yml -f docker-compose.docker-ops.prod.yml';
const step = msg => console.log(`\n== ${msg}`);

step('pre-check');
// A half-finished previous reset leaves the control DB stopped: nothing to protect then.
let projects = 0;
try { projects = Number(/\d+/.exec(psql(env, 'select count(*) from projects').split('\n')[2])?.[0] ?? 0); }
catch { console.log('control database not running: skipping the project check'); }
if (projects > 0 && !flag('--force')) {
  console.error(`${projects} project(s) still exist in the panel. Delete them first (or pass --force).`);
  process.exit(1);
}

step('wipe (keeps .env and dunckops-db-data)');
console.log(vm(env, `set -e
cd ${dir}
ids=$(docker ps -aq --filter label=pitr.managed=true); [ -n "$ids" ] && docker rm -f $ids >/dev/null
docker rm -f dunckops-release-updater >/dev/null 2>&1 || true
${compose} down --remove-orphans 2>&1 | tail -2
for v in $(docker volume ls -q); do
  case "$v" in dunckops-db-data) ;; dunckops-*|db-pitr-*) docker volume rm "$v" >/dev/null ;; esac
done
for v in $(docker volume ls -q --filter label=pitr.managed=true; docker volume ls -q -f dangling=true -f label=com.docker.volume.anonymous); do
  docker volume rm "$v" >/dev/null 2>&1 || true
done
find ${dir} -mindepth 1 -maxdepth 1 ! -name .env -exec rm -rf {} +
echo "volumes left: $(docker volume ls -q | tr '\\n' ' ')"`));

step(`install.sh from get.dunckops.com${version ? ` (version ${version})` : ' (latest)'}`);
// Same command a customer runs; .env answers every question, so it never prompts.
console.log(vm(env, `cd /home/ubuntu && curl -fsSL https://get.dunckops.com/install.sh -o dunckops-install.sh &&
  ${version ? `DUNCKOPS_VERSION=${version} ` : ''}bash dunckops-install.sh </dev/null 2>&1 | tail -n 25; rc=\${PIPESTATUS[0]}; rm -f dunckops-install.sh; exit $rc`));

if (flag('--local')) {
  step('working tree compose files');
  for (const f of ['docker-compose.prod.yml', 'docker-compose.docker-ops.prod.yml']) {
    const tmp = join(homedir(), `lab-${f}`); // multipass (snap) cannot read /tmp
    copyFileSync(join(repoRoot, f), tmp);
    try { execFileSync('multipass', ['transfer', tmp, `${env.LAB_VM}:/home/ubuntu/${f}`], { stdio: 'inherit' }); }
    finally { rmSync(tmp, { force: true }); }
  }
  console.log(vm(env, `install -m 600 /home/ubuntu/docker-compose.prod.yml /home/ubuntu/docker-compose.docker-ops.prod.yml ${dir}/ &&
    rm -f /home/ubuntu/docker-compose.prod.yml /home/ubuntu/docker-compose.docker-ops.prod.yml && echo copied`));
  step('working tree images (deploy.mjs)');
  execFileSync(process.execPath, [join(repoRoot, '.agents/skills/deploy-vm/scripts/deploy.mjs'),
    'api', 'worker', 'web', 'docker-agent', 'mysql-operations-runtime', 'mariadb-operations-runtime',
    'mongo-operations-runtime', 'cassandra-operations-runtime', 'engine-artifacts-runtime'], { stdio: 'inherit' });
}

step('result');
console.log(vm(env, `cd ${dir}
docker ps --filter name=dunckops- --format '{{.Names}}\\t{{.Status}}\\t{{.Image}}'
V=$(docker volume inspect -f '{{.Mountpoint}}' dunckops-local-backups); echo "/backups $(stat -c '%u:%g %a' "$V")"
grep -h '^DUNCKOPS_VERSION=' .env
docker inspect -f '{{index .Config.Labels "com.docker.compose.project.config_files"}}' dunckops-api`));
