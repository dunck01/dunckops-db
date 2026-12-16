#!/usr/bin/env node

const { spawnSync } = require("node:child_process");
const { resolve } = require("node:path");

const rootDir = resolve(__dirname, "../..");
const args = process.argv.slice(2);

if (args[0] === "all") {
  require("./build-all.js");
} else {
  const result = spawnSync("pnpm", ["-r", "--if-present", "run", "build", ...args], {
    cwd: rootDir,
    stdio: "inherit",
    shell: process.platform === "win32",
  });
  process.exit(result.status || 0);
}
