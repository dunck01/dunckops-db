const { spawnSync } = require('node:child_process');

const compose = ['compose', '-f', 'docker-compose.yml', '-f', 'docker-compose.local.yml'];

function run(args) {
  const result = spawnSync('docker', args, {
    stdio: 'inherit',
    shell: false,
  });

  if (result.status !== 0) {
    process.exit(result.status ?? 1);
  }
}

run([...compose, 'build', 'backup-runtime']);
const config = spawnSync('docker', [...compose, 'config', '--format', 'json'], {
  encoding: 'utf8', shell: false,
});
if (config.status !== 0) {
  console.error('Falha ao validar Compose local.');
  process.exit(1);
}
const multi = JSON.parse(config.stdout).services['docker-agent'].environment.MULTI_ENGINE_OPERATIONS_ENABLED;
const snapshots = JSON.parse(config.stdout).services['docker-agent'].environment.PHYSICAL_SNAPSHOTS_ENABLED;
if (multi !== 'true' && multi !== 'false') {
  console.error('MULTI_ENGINE_OPERATIONS_ENABLED deve ser true ou false.');
  process.exit(1);
}
if (snapshots !== 'true' && snapshots !== 'false') {
  console.error('PHYSICAL_SNAPSHOTS_ENABLED deve ser true ou false.');
  process.exit(1);
}
if (multi === 'true' || snapshots === 'true') {
  run([...compose, '--profile', 'tools', 'build',
    'engine-artifacts-runtime', 'mysql-snapshot-runtime', 'mariadb-snapshot-runtime',
    'mysql-operations-runtime', 'mariadb-operations-runtime', 'mongo-operations-runtime',
    'engine-copy-mysql-8-0', 'engine-copy-mysql-8-4',
    'engine-copy-mariadb-10-11', 'engine-copy-mariadb-11-4']);
}
run([...compose, 'up', '--build', '-d']);
