import { spawnSync } from 'node:child_process';

const supportedMajors = process.argv.slice(2).filter(Boolean);
if (supportedMajors.length === 0) {
  console.error('Informe a major PostgreSQL a preparar, por exemplo: pnpm local:build-postgres 18');
  process.exit(1);
}

const majors = supportedMajors;

for (const major of majors) {
  const result = spawnSync('docker', [
    'build',
    '-t', `dunckops-postgres:${major}-alpine`,
    '--build-arg', `POSTGRES_MAJOR=${major}`,
    '-f', 'infra/docker/postgres/Dockerfile',
    'infra/docker/postgres',
  ], {
    stdio: 'inherit',
    shell: process.platform === 'win32',
  });

  if (result.status !== 0) {
    process.exit(result.status ?? 1);
  }
}
