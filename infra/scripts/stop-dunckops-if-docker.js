const { spawnSync } = require("node:child_process");

const result = spawnSync("docker", ["compose", "stop", "api"], {
  cwd: process.cwd(),
  encoding: "utf8",
  shell: process.platform === "win32"
});

if (result.status === 0) {
  if (result.stdout) process.stdout.write(result.stdout);
  if (result.stderr) process.stderr.write(result.stderr);
  process.exit(0);
}

console.warn("Docker unavailable or DunckOps API not running; skipping container stop.");
process.exit(0);
