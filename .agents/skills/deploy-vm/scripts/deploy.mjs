#!/usr/bin/env node
// Build local images and deploy them to the lab VM (Linux and Windows). Reads .env.lab like the vm-lab skill.
// Usage: node deploy.mjs api worker web docker-agent [--skip-build]
// The VM keeps the version from its own .env (DUNCKOPS_VERSION); images are retagged to it, so no compose change is needed.
import { execFileSync } from 'node:child_process';
import { existsSync, rmSync } from 'node:fs';
import { homedir } from 'node:os';
import { join } from 'node:path';
import { loadEnv, vm } from '../../vm-lab/scripts/lab.mjs';

const images = {
  api: { dockerfile: 'Dockerfile.dotnet-api', context: '.' },
  worker: { dockerfile: 'Dockerfile.dotnet-worker', context: '.' },
  web: { dockerfile: 'Dockerfile.web', context: '.' },
  'docker-agent': { dockerfile: 'apps/docker-agent/Dockerfile', context: 'apps/docker-agent' },
  // Runtime images: loaded only; the agent starts them per operation (no compose service).
  ...Object.fromEntries(['mysql', 'mariadb', 'mongo', 'cassandra'].map(e => [`${e}-operations-runtime`,
    { dockerfile: `Dockerfile.${e}-operations-runtime`, context: '.', runtime: true }])),
  'engine-artifacts-runtime': { dockerfile: 'Dockerfile.engine-artifacts-runtime', context: '.', runtime: true },
};
const args = process.argv.slice(2);
const skipBuild = args.includes('--skip-build');
const services = args.filter(a => !a.startsWith('--'));
if (!services.length || services.some(s => !images[s])) {
  console.error(`usage: node deploy.mjs <${Object.keys(images).join('|')}>... [--skip-build]`);
  process.exit(2);
}

const env = loadEnv();
const run = (cmd, argv, opts = {}) => execFileSync(cmd, argv, { stdio: 'inherit', ...opts });
const engine = (() => { try { execFileSync('podman', ['--version'], { stdio: 'ignore' }); return 'podman'; } catch { return 'docker'; } })();
const repoRoot = join(import.meta.dirname, '..', '..', '..', '..');
const vmEnv = vm(env, `grep -E '^(DUNCKOPS_VERSION|REGISTRY_OWNER)=' ${env.LAB_COMPOSE_DIR}/.env`);
const version = /DUNCKOPS_VERSION=(\S+)/.exec(vmEnv)?.[1];
const owner = /REGISTRY_OWNER=(\S+)/.exec(vmEnv)?.[1] ?? 'dunck01';
if (!version) throw new Error('DUNCKOPS_VERSION not found in the VM .env');
const tag = s => `ghcr.io/${owner}/dunckops-${s}:${version}`;

for (const s of services) {
  if (!skipBuild) run(engine, ['build', '--build-arg', `APP_VERSION=${version}`, '--file', images[s].dockerfile, '--tag', tag(s), images[s].context], { cwd: repoRoot });
  // One image per archive: a multi-image `podman save` loaded every tag as the same image on the VM.
  // Stage in $HOME: the multipass snap cannot read /tmp.
  const tar = join(homedir(), `dunckops-deploy-${s}.tar`);
  try {
    run(engine, ['save', ...(engine === 'podman' ? ['--format', 'docker-archive'] : []), '-o', tar, tag(s)], { stdio: ['ignore', 'ignore', 'inherit'] });
    run('multipass', ['transfer', tar, `${env.LAB_VM}:/home/ubuntu/dunckops-deploy-${s}.tar`]);
  } finally { if (existsSync(tar)) rmSync(tar); }
  console.log(vm(env, `docker load -q -i /home/ubuntu/dunckops-deploy-${s}.tar && rm -f /home/ubuntu/dunckops-deploy-${s}.tar`));
}

const started = services.filter(s => !images[s].runtime);
if (!started.length) process.exit(0);
// Only the two files install.sh writes: an extra -f changes the compose labels and the panel updater refuses the install.
const compose = `docker compose -f docker-compose.prod.yml -f docker-compose.docker-ops.prod.yml`;
const containers = started.map(s => `dunckops-${s}`).join(' ');
console.log(vm(env, `cd ${env.LAB_COMPOSE_DIR} && ${compose} up -d ${started.join(' ')} 2>&1 | tail -n ${started.length + 2}
sleep 25
echo '== containers'; docker ps -a --filter name=dunckops- --format '{{.Names}}\\t{{.Status}}' | grep -E '^(${containers.replace(/ /g, '|')})\\b'
echo '== image ids (must all differ)'; for c in ${containers}; do echo "$c $(docker inspect -f '{{.Image}}' $c | cut -c8-19)"; done
echo '== dangling images removed'; docker image prune -f | tail -1
df -h / | tail -1`));
