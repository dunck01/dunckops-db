const { spawnSync } = require('node:child_process');
const { existsSync } = require('node:fs');
const { resolve } = require('node:path');
const { loadEnvFile } = require('node:process');

const envPath = resolve(__dirname, '../..', '.env');
if (typeof loadEnvFile === 'function' && existsSync(envPath)) {
  loadEnvFile(envPath);
}

const composeFiles = ['-f', 'docker-compose.yml', '-f', 'docker-compose.local.yml'];
const agentPort = process.env.DOCKER_AGENT_PORT ?? process.env.DOCKER_AGENT_HOST_PORT ?? '9011';
const apiPort = process.env.API_PORT ?? '9000';
const minioPort = process.env.LOCAL_MINIO_API_PORT ?? '9002';
const agentKey = process.env.DOCKER_AGENT_KEY ?? 'default-local-key';

function run(command, args) {
  const result = spawnSync(command, args, { stdio: 'inherit', shell: false });
  return result.status === 0;
}

async function checkHttp(name, url, init = {}) {
  try {
    const response = await fetch(url, init);
    if (!response.ok) {
      console.error(`${name}: falhou HTTP ${response.status}`);
      return false;
    }
    console.log(`${name}: ok`);
    return true;
  } catch (error) {
    console.error(`${name}: falhou (${error.message})`);
    return false;
  }
}

async function checkBackupRuntime() {
  try {
    const response = await fetch(`http://localhost:${agentPort}/api/backup-runtime/status`, {
      headers: { 'X-Agent-Key': agentKey },
    });
    if (!response.ok) {
      console.error(`Backup runtime: falhou HTTP ${response.status}`);
      return false;
    }

    const payload = await response.json();
    if (payload.available !== true) {
      console.error(`Backup runtime: imagem ausente (${payload.image})`);
      console.error('Rode `pnpm local:build-runtime` ou `pnpm local:up`.');
      return false;
    }

    console.log('Backup runtime: ok');
    return true;
  } catch (error) {
    console.error(`Backup runtime: falhou (${error.message})`);
    return false;
  }
}

async function main() {
  let ok = true;

  console.log('Docker:');
  ok = run('docker', ['version']) && ok;

  console.log('\nCompose config:');
  ok = run('docker', ['compose', ...composeFiles, 'config', '--quiet']) && ok;

  console.log('\nServicos:');
  ok = await checkHttp('Docker Agent', `http://localhost:${agentPort}/health`, {
    headers: { 'X-Agent-Key': agentKey },
  }) && ok;
  ok = await checkBackupRuntime() && ok;
  ok = await checkHttp('MinIO', `http://localhost:${minioPort}/minio/health/ready`) && ok;
  ok = await checkHttp('API', `http://localhost:${apiPort}/health`) && ok;

  if (!ok) {
    console.error('\nAmbiente local incompleto. Rode `pnpm local:up` para dependências Docker, `pnpm all` para API/Worker/agente/Web e confira `pnpm local:logs`.');
    process.exitCode = 1;
    return;
  }

  console.log('\nAmbiente local pronto.');
}

main().catch((error) => {
  console.error(error);
  process.exitCode = 1;
});
