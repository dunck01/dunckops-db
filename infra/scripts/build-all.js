#!/usr/bin/env node

const { spawnSync } = require("node:child_process");
const { resolve } = require("node:path");

const rootDir = resolve(__dirname, "../..");

function run(command, args, options = {}) {
  console.log(`\n[build] Running: ${command} ${args.join(" ")}\n`);
  const result = spawnSync(command, args, {
    cwd: options.cwd || rootDir,
    stdio: "inherit",
    shell: process.platform === "win32",
  });

  if (result.status !== 0) {
    console.error(`\n[build] Failed: ${command} ${args.join(" ")}`);
    process.exit(result.status || 1);
  }
}

console.log("[build] Building .NET solution (API + Worker)...");
run("dotnet", ["build", "apps/api-dotnet/DunckOps.slnx"]);

console.log("\n[build] Building npm workspaces (web + packages)...");
run("pnpm", ["-r", "--if-present", "run", "build"]);

console.log("\n[build] All builds completed successfully!");
