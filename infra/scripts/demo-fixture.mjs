const apiUrl = (process.env.DEMO_API_URL || "http://localhost:9000/api/v1").replace(/\/$/, "");
const email = process.env.DEMO_EMAIL || process.env.SEED_ADMIN_EMAIL || "admin@dunckops.com";
const password = process.env.DEMO_PASSWORD || process.env.SEED_ADMIN_PASSWORD;

if (!password) {
  console.error("Defina DEMO_PASSWORD (ou SEED_ADMIN_PASSWORD) para autenticar a fixture local.");
  process.exit(2);
}

const cookies = new Map();

function storeCookies(response) {
  for (const value of response.headers.getSetCookie?.() || []) {
    const [pair] = value.split(";", 1);
    const separator = pair.indexOf("=");
    if (separator > 0) cookies.set(pair.slice(0, separator), pair.slice(separator + 1));
  }
}

function cookieHeader() {
  return [...cookies].map(([name, value]) => `${name}=${value}`).join("; ");
}

async function seedTargetDatabase() {
  const sql = await readFile(new URL("./demo-sample-data.sql", import.meta.url));
  await new Promise((resolve, reject) => {
    const process = spawn("docker", ["exec", "-i", "dunckops-postgres-demo", "psql", "-U", "postgres", "-d", "demo", "-v", "ON_ERROR_STOP=1"], { stdio: ["pipe", "ignore", "pipe"] });
    let stderr = "";
    process.stderr.on("data", (chunk) => { stderr += chunk; });
    process.on("error", reject);
    process.on("close", (code) => code === 0 ? resolve() : reject(new Error(`Não foi possível carregar dados relacionais: ${stderr}`)));
    process.stdin.end(sql);
  });
}

async function request(path, options = {}) {
  const headers = new Headers(options.headers);
  if (cookies.size) headers.set("Cookie", cookieHeader());
  if (options.body) headers.set("Content-Type", "application/json");

  const response = await fetch(`${apiUrl}${path}`, { ...options, headers });
  storeCookies(response);
  if (!response.ok) {
    const body = await response.text();
    throw new Error(`${options.method || "GET"} ${path} retornou ${response.status}: ${body}`);
  }
  return response.status === 204 ? null : response.json();
}

try {
  await request("/auth/login", {
    method: "POST",
    body: JSON.stringify({ email, password }),
  });
  await seedTargetDatabase();
  const csrf = await request("/auth/csrf-token");
  const result = await request("/local-environment/demo-fixture", {
    method: "POST",
    headers: { "X-CSRF-TOKEN": csrf.csrfToken },
    body: "{}",
  });

  console.log(JSON.stringify({
    projectId: result.fixture.projectId,
    databaseInstanceId: result.fixture.databaseInstanceId,
    created: result.fixture.created,
    metricSnapshots: result.fixture.metricSnapshots,
    walArtifacts: result.fixture.walArtifacts,
  }, null, 2));
} catch (error) {
  console.error(error instanceof Error ? error.message : error);
  process.exit(1);
}
import { readFile } from "node:fs/promises";
import { spawn } from "node:child_process";
