const { spawn } = require('node:child_process');

const mode = process.argv[2] || 'all';

const targets = {
  all: [
    { label: 'api', args: ['run', 'dev:api'], env: { API_PROFILE: 'full' } },
    { label: 'web', args: ['--filter', 'web', 'run', 'dev'] }
  ],
  control: [
    { label: 'api', args: ['run', 'dev:api'], env: { API_PROFILE: 'dunckops' } },
    { label: 'web', args: ['--filter', 'web', 'run', 'dev'] }
  ]
};

const selectedTargets = targets[mode];

if (!selectedTargets) {
  console.error(`Unknown dev mode: ${mode}`);
  process.exit(1);
}

const children = selectedTargets.map((target) => {
  const child = spawn('pnpm', target.args, {
    env: { ...process.env, ...target.env },
    shell: true,
    stdio: 'inherit'
  });

  child.on('exit', (code) => {
    if (code && code !== 0) {
      console.error(`${target.label} exited with code ${code}`);
      shutdown(code);
    }
  });

  return child;
});

function shutdown(code = 0) {
  for (const child of children) {
    if (!child.killed) {
      child.kill();
    }
  }

  process.exit(code);
}

process.on('SIGINT', () => shutdown(0));
process.on('SIGTERM', () => shutdown(0));
