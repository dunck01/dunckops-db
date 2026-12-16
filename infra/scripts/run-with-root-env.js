const { loadEnvFile } = require("node:process");
const { resolve } = require("node:path");
const { spawn } = require("node:child_process");

if (typeof loadEnvFile === "function") {
  loadEnvFile(resolve(__dirname, "../../.env"));
}

const args = process.argv.slice(2);

if (args.length === 0) {
  console.error("Usage: node infra/scripts/run-with-root-env.js <command> [args...]");
  process.exit(1);
}

const command = args[0];
const commandArgs = args.slice(1);

if (!process.env.ASPNETCORE_URLS && process.env.API_PORT) {
  process.env.ASPNETCORE_URLS = `http://localhost:${process.env.API_PORT}`;
}

const child = spawn(command, commandArgs, {
  cwd: process.cwd(),
  env: process.env,
  stdio: "inherit"
});

child.on("exit", (code) => {
  process.exit(code ?? 1);
});
