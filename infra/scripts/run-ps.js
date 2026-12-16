#!/usr/bin/env node
// Cross-platform PowerShell launcher: prefers PowerShell 7 (pwsh) on any OS,
// falls back to Windows PowerShell (powershell.exe) on Windows.
// Usage: node infra/scripts/run-ps.js <script.ps1> [args...]
const { spawnSync } = require('node:child_process');

const [script, ...rawArgs] = process.argv.slice(2);
// pnpm forwards a literal '--' separator; PowerShell would treat it as a parameter.
const args = rawArgs.filter((a) => a !== '--');
if (!script) {
  console.error('Uso: node infra/scripts/run-ps.js <script.ps1> [args...]');
  process.exit(2);
}

const isWindows = process.platform === 'win32';
const candidates = isWindows ? ['pwsh', 'powershell.exe'] : ['pwsh'];

const shell = candidates.find(
  (cmd) => !spawnSync(cmd, ['-NoProfile', '-Command', 'exit 0'], { stdio: 'ignore' }).error,
);

if (!shell) {
  console.error(
    'PowerShell 7 (pwsh) nao encontrado. Instale com: dotnet tool install --global PowerShell\n' +
      '(Fedora: ou "sudo dnf install powershell" com o repositorio da Microsoft).',
  );
  process.exit(127);
}

const psArgs = ['-NoProfile'];
if (isWindows) psArgs.push('-ExecutionPolicy', 'Bypass');
psArgs.push('-File', script, ...args);

const result = spawnSync(shell, psArgs, { stdio: 'inherit' });
if (result.error) {
  console.error(result.error.message);
  process.exit(1);
}
process.exit(result.status ?? 1);
