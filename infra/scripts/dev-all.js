#!/usr/bin/env node

const { spawn, spawnSync } = require("node:child_process");
const { existsSync } = require("node:fs");
const { resolve } = require("node:path");
const { loadEnvFile } = require("node:process");
const readline = require("node:readline");

const isWindows = process.platform === "win32";
const rootDir = resolve(__dirname, "../..");
const envPath = resolve(rootDir, ".env");

if (typeof loadEnvFile === "function" && existsSync(envPath)) {
  loadEnvFile(envPath);
}

const pnpmCommand = isWindows ? "pnpm.cmd" : "pnpm";
const dockerAgentPort = process.env.DOCKER_AGENT_PORT || process.env.DOCKER_AGENT_HOST_PORT || "9011";
const apiPort = process.env.API_PORT || "9000";
const webPort = process.env.WEB_PORT || "5173";
const projectPorts = [dockerAgentPort, apiPort, webPort];
const composeFiles = ["docker-compose.yml", "docker-compose.local.yml"];
const dockerAgentKey = process.env.DOCKER_AGENT_KEY || process.env.AGENT_KEY;
if (!dockerAgentKey || dockerAgentKey.length < 32 ||
    dockerAgentKey === "default-local-key" ||
    dockerAgentKey === "replace-with-random-32-byte-secret") {
  throw new Error("Configure a unique 32-character minimum DOCKER_AGENT_KEY in .env before starting local services.");
}

const localRuntimeEnv = {
  DOCKER_AGENT_URL:
    process.env.DOCKER_AGENT_URL || `http://localhost:${dockerAgentPort}`,
  DOCKER_AGENT_KEY: dockerAgentKey,
  LOCAL_ENVIRONMENT_ENABLED: process.env.LOCAL_ENVIRONMENT_ENABLED || "true",
  LOCAL_MINIO_ENDPOINT:
    process.env.LOCAL_MINIO_ENDPOINT ||
    `http://localhost:${process.env.LOCAL_MINIO_API_PORT || "9002"}`,
  LOCAL_MINIO_INTERNAL_ENDPOINT:
    process.env.LOCAL_MINIO_INTERNAL_ENDPOINT || "http://minio:9000",
  LOCAL_MINIO_BUCKET: process.env.LOCAL_MINIO_BUCKET || "pitr-local",
  LOCAL_MINIO_ACCESS_KEY: process.env.LOCAL_MINIO_ACCESS_KEY || "minioadmin",
  LOCAL_MINIO_SECRET_KEY: process.env.LOCAL_MINIO_SECRET_KEY || "minioadmin123",
  LOCAL_POSTGRES_DEMO_HOST: process.env.LOCAL_POSTGRES_DEMO_HOST || "localhost",
  LOCAL_POSTGRES_DEMO_PORT:
    process.env.LOCAL_POSTGRES_DEMO_PORT ||
    process.env.LOCAL_DEMO_DB_PORT ||
    "54330",
  LOCAL_POSTGRES_DEMO_DATABASE:
    process.env.LOCAL_POSTGRES_DEMO_DATABASE || "demo",
  LOCAL_POSTGRES_DEMO_USER: process.env.LOCAL_POSTGRES_DEMO_USER || "postgres",
  LOCAL_POSTGRES_DEMO_PASSWORD:
    process.env.LOCAL_POSTGRES_DEMO_PASSWORD || "postgres",
};

const localControlDbConnectionString =
  `Host=localhost;Port=${process.env.LOCAL_CONTROL_DB_PORT || "54329"};Database=${process.env.LOCAL_CONTROL_DB_NAME || "pitr"};Username=pitr;Password=${process.env.LOCAL_CONTROL_DB_PASSWORD || "pitr-local"}`;

const baseEnv = {
  ...process.env,
  ASPNETCORE_ENVIRONMENT: process.env.ASPNETCORE_ENVIRONMENT || "Development",
  DOTNET_ENVIRONMENT: process.env.DOTNET_ENVIRONMENT || "Development",
  PHYSICAL_SNAPSHOTS_ENABLED: process.env.PHYSICAL_SNAPSHOTS_ENABLED || "false",
  PHYSICAL_SNAPSHOT_TIMEOUT_MINUTES:
    process.env.PHYSICAL_SNAPSHOT_TIMEOUT_MINUTES || "60",
};

const backendProcesses = [
  {
    name: "docker-agent",
    command: "dotnet",
    args: [
      "watch",
      "--non-interactive",
      "--no-hot-reload",
      "--project",
      "apps/docker-agent/DunckOps.DockerAgent.csproj",
      "run",
      "--no-launch-profile",
    ],
    env: {
      PORT: dockerAgentPort,
      DOCKER_AGENT_BIND_ADDRESS:
        process.env.DOCKER_AGENT_BIND_ADDRESS || "127.0.0.1",
      AGENT_KEY: dockerAgentKey,
      DOCKER_ALLOW_ANY_CONTAINER:
        process.env.DOCKER_ALLOW_ANY_CONTAINER || "false",
      BACKUP_RUNTIME_NETWORK:
        process.env.BACKUP_RUNTIME_NETWORK || "dunckops-platform_default",
      BACKUP_RUNTIME_IMAGE:
        process.env.BACKUP_RUNTIME_IMAGE || "dunckops-backup-runtime:latest",
      ENGINE_ARTIFACTS_RUNTIME_IMAGE:
        process.env.ENGINE_ARTIFACTS_RUNTIME_IMAGE || "dunckops-engine-artifacts-runtime:development",
      ENGINE_PROVISIONING_BIND_ADDRESS:
        process.env.ENGINE_PROVISIONING_BIND_ADDRESS || "127.0.0.1",
      ENGINE_PROVISIONING_ALLOW_IMAGE_PULL:
        process.env.ENGINE_PROVISIONING_ALLOW_IMAGE_PULL || "true",
      ENGINE_COPY_RUNTIME_IMAGE_PREFIX:
        process.env.ENGINE_COPY_RUNTIME_IMAGE_PREFIX || "dunckops-engine-copy-runtime",
      ENGINE_COPY_RUNTIME_VERSION: process.env.ENGINE_COPY_RUNTIME_VERSION || "",
      ENGINE_PROVISIONING_NETWORK:
        process.env.ENGINE_PROVISIONING_NETWORK || process.env.BACKUP_RUNTIME_NETWORK || "dunckops-platform_default",
      MYSQL_SNAPSHOT_RUNTIME_IMAGE:
        process.env.MYSQL_SNAPSHOT_RUNTIME_IMAGE || "dunckops-mysql-snapshot-runtime:development",
      MARIADB_SNAPSHOT_RUNTIME_IMAGE:
        process.env.MARIADB_SNAPSHOT_RUNTIME_IMAGE || "dunckops-mariadb-snapshot-runtime:development",
    },
  },
  {
    name: "api",
    command: "dotnet",
    args: [
      "watch",
      "--non-interactive",
      "--no-hot-reload",
      "--project",
      "apps/api-dotnet/DunckOps.Api/DunckOps.Api.csproj",
      "run",
      "--no-launch-profile",
    ],
    env: {
      ASPNETCORE_URLS: `http://localhost:${apiPort}`,
      ...localRuntimeEnv,
      ConnectionStrings__DefaultConnection: localControlDbConnectionString,
      Jwt__Key: process.env.Jwt__Key || process.env.JWT_SECRET || "",
      Jwt__Issuer: process.env.Jwt__Issuer || process.env.JWT_ISSUER || "pitr",
      Jwt__Audience:
        process.env.Jwt__Audience || process.env.JWT_AUDIENCE || "pitr",
    },
  },
  {
    name: "worker",
    command: "dotnet",
    args: [
      "watch",
      "--non-interactive",
      "--no-hot-reload",
      "--project",
      "apps/api-dotnet/DunckOps.Worker/DunckOps.Worker.csproj",
      "run",
      "--no-launch-profile",
    ],
    env: {
      ...localRuntimeEnv,
      PORT: process.env.WORKER_PORT || "5099",
      WORKER_BIND_ADDRESS: process.env.WORKER_BIND_ADDRESS || "127.0.0.1",
      ConnectionStrings__DefaultConnection: localControlDbConnectionString,
    },
  },
];

const apiUrl = `http://localhost:${apiPort}`;
const webUrl = `http://localhost:${webPort}`;
const frontendProcesses = [
  {
    name: "web",
    command: pnpmCommand,
    args: ["--filter", "web", "run", "dev"],
    env: {
      WEB_PORT: webPort,
      VITE_API_URL: process.env.WEB_VITE_API_URL || "/api/v1",
      VITE_SQL_CLIENT_ALLOW_WRITES:
        process.env.VITE_SQL_CLIENT_ALLOW_WRITES || "false",
    },
  },
];

const children = [];
let shuttingDown = false;
const dotnetProcessNames = [
  "DunckOps.Api",
  "DunckOps.Worker",
  "DunckOps.DockerAgent",
];

function prefixStream(stream, name, target) {
  const rl = readline.createInterface({ input: stream });
  rl.on("line", (line) => {
    target.write(`[${name}] ${line}\n`);
  });
}

function startProcess(definition) {
  const spawnCommand =
    isWindows && definition.command === pnpmCommand
      ? "cmd.exe"
      : definition.command;
  const spawnArgs =
    isWindows && definition.command === pnpmCommand
      ? ["/d", "/s", "/c", definition.command, ...definition.args]
      : definition.args;

  const child = spawn(spawnCommand, spawnArgs, {
    cwd: rootDir,
    env: { ...baseEnv, ...(definition.env || {}) },
    shell: false,
    stdio: ["ignore", "pipe", "pipe"],
  });

  children.push({ name: definition.name, child });
  console.log(`[all] Started ${definition.name} (pid ${child.pid}).`);
  prefixStream(child.stdout, definition.name, process.stdout);
  prefixStream(child.stderr, definition.name, process.stderr);

  child.on("exit", (code, signal) => {
    if (shuttingDown) return;

    const reason = signal ? `signal ${signal}` : `code ${code}`;
    console.error(
      `[all] ${definition.name} stopped with ${reason}. Stopping remaining processes...`,
    );
    shutdown(code && code !== 0 ? code : 1);
  });
}

function shutdown(exitCode = 0) {
  if (shuttingDown) return;
  shuttingDown = true;

  for (const { child } of children) {
    if (!child.killed) {
      stopChildProcess(child);
    }
  }

  setTimeout(() => process.exit(exitCode), 500);
}

process.on("SIGINT", () => shutdown(0));
process.on("SIGTERM", () => shutdown(0));

console.log("[all] Starting docker-agent, api and web with dotnet watch.");
console.log("[all] Docker Desktop must already be running on Windows.");

main().catch((error) => {
  console.error(
    `[all] ${error instanceof Error ? error.message : String(error)}`,
  );
  shutdown(1);
});

async function main() {
  const multi = process.env.MULTI_ENGINE_OPERATIONS_ENABLED || "true";
  if (multi !== "true" && multi !== "false") {
    throw new Error("MULTI_ENGINE_OPERATIONS_ENABLED deve ser true ou false.");
  }
  if (!/^(?:[1-9]|[1-9][0-9]|1[01][0-9]|120)$/.test(baseEnv.PHYSICAL_SNAPSHOT_TIMEOUT_MINUTES)) {
    console.error("[all] PHYSICAL_SNAPSHOT_TIMEOUT_MINUTES deve ser inteiro 1..120, igual na API e agent.");
    process.exit(1);
  }
  stopStaleDotnetProcesses();

  await ensureDockerAvailable();
  if (multi === "true" || baseEnv.PHYSICAL_SNAPSHOTS_ENABLED === "true") {
    const build = spawnSync("docker", ["compose", ...composeFiles.flatMap(file => ["-f", file]),
      "--profile", "tools", "build", "engine-artifacts-runtime", "mysql-snapshot-runtime",
      "mariadb-snapshot-runtime", "mysql-operations-runtime", "mariadb-operations-runtime",
      "mongo-operations-runtime", "engine-copy-mysql-8-0", "engine-copy-mysql-8-4",
      "engine-copy-mariadb-10-11", "engine-copy-mariadb-11-4"], { cwd: rootDir, stdio: "inherit" });
    if (build.status !== 0) throw new Error("Falha ao preparar runtime de artefatos.");
  }
  stopComposeAppServices();
  stopProjectPortListeners();

  console.log(
    "[all] Garantindo que a infraestrutura local (Docker) está ativa...",
  );
  const composeArgs = [
    "compose",
    ...composeFiles.flatMap((file) => ["-f", file]),
    "up",
    "-d",
    "dunckops-db",
    "minio",
    "minio-init",
    "postgres-demo",
  ];
  const result = spawnSync("docker", composeArgs, {
    cwd: rootDir,
    stdio: "inherit",
  });

  if (result.status !== 0) {
    console.error(
      "[all] Falha ao subir a infraestrutura do Docker. Certifique-se de que o Docker Desktop está rodando.",
    );
    shutdown(1);
    return;
  }

  console.log(
    "[all] Compilando a solução .NET (API + Worker) de forma síncrona antes do dotnet watch...",
  );
  const buildResult = spawnSync(
    "dotnet",
    ["build", "apps/api-dotnet/DunckOps.slnx"],
    {
      cwd: rootDir,
      stdio: "inherit",
      shell: false,
    },
  );

  if (buildResult.status !== 0) {
    console.error(
      "[all] Falha ao compilar a solução .NET. Cancelando inicialização...",
    );
    shutdown(1);
    return;
  }

  console.log(
    "[all] Compilando o Docker Agent de forma síncrona antes do dotnet watch...",
  );
  const dockerAgentBuildResult = spawnSync(
    "dotnet",
    ["build", "apps/docker-agent/DunckOps.DockerAgent.csproj"],
    {
      cwd: rootDir,
      stdio: "inherit",
      shell: false,
    },
  );

  if (dockerAgentBuildResult.status !== 0) {
    console.error(
      "[all] Falha ao compilar o Docker Agent. Cancelando inicialização...",
    );
    shutdown(1);
    return;
  }

  for (const processDefinition of backendProcesses) {
    startProcess(processDefinition);
  }

  await waitForHttp(`${apiUrl}/live`, "api");
  console.log(`[all] API is listening at ${apiUrl}. Starting web.`);

  for (const processDefinition of frontendProcesses) {
    startProcess(processDefinition);
  }

  console.log(`[all] Web: ${webUrl}`);
  console.log(`[all] API health: ${apiUrl}/health`);
}

async function ensureDockerAvailable() {
  if (isDockerAvailable()) {
    return;
  }

  if (!isWindows) {
    throw new Error(
      "Docker não está acessível. Inicie o daemon do Docker e tente novamente.",
    );
  }

  startDockerDesktopService();

  console.log(
    "[all] Docker não respondeu. Tentando iniciar o Docker Desktop...",
  );
  const startResult = spawnSync("docker", ["desktop", "start"], {
    cwd: rootDir,
    stdio: "inherit",
  });

  if (startResult.status !== 0) {
    throw new Error(
      "Falha ao iniciar o Docker Desktop automaticamente. Abra o Docker Desktop manualmente e tente novamente.",
    );
  }

  const timeoutMs = Number(process.env.DEV_ALL_DOCKER_TIMEOUT_MS || 120000);
  const startedAt = Date.now();
  let nextLogAt = startedAt;

  while (Date.now() - startedAt < timeoutMs) {
    if (isDockerAvailable()) {
      console.log("[all] Docker disponível.");
      return;
    }

    if (Date.now() >= nextLogAt) {
      console.log("[all] Aguardando Docker Desktop ficar pronto...");
      nextLogAt = Date.now() + 5000;
    }

    await delay(1000);
  }

  throw new Error(
    "Docker Desktop iniciou, mas o daemon não ficou disponível a tempo. Tente reiniciar o Docker Desktop manualmente.",
  );
}

function isDockerAvailable() {
  const result = spawnSync("docker", ["info"], {
    cwd: rootDir,
    stdio: "ignore",
  });

  return result.status === 0;
}

function startDockerDesktopService() {
  const result = spawnSync(
    "powershell.exe",
    [
      "-NoProfile",
      "-ExecutionPolicy",
      "Bypass",
      "-Command",
      "if ((Get-Service -Name com.docker.service -ErrorAction SilentlyContinue).Status -ne 'Running') { Start-Service -Name com.docker.service }",
    ],
    {
      cwd: rootDir,
      stdio: "inherit",
    },
  );

  if (result.status !== 0) {
    console.warn(
      "[all] Não foi possível iniciar o serviço com.docker.service automaticamente. Talvez precise abrir o terminal como Administrador.",
    );
  }
}

function delay(ms) {
  return new Promise((resolveDelay) => setTimeout(resolveDelay, ms));
}

async function waitForHttp(url, label) {
  const timeoutMs = Number(process.env.DEV_ALL_READY_TIMEOUT_MS || 60000);
  const startedAt = Date.now();
  let nextLogAt = startedAt;

  while (Date.now() - startedAt < timeoutMs) {
    try {
      const response = await fetch(url);
      if (response.ok) {
        return;
      }
    } catch {
      // Service is not ready yet.
    }

    if (Date.now() >= nextLogAt) {
      console.log(`[all] Waiting for ${label} at ${url}...`);
      nextLogAt = Date.now() + 5000;
    }

    await new Promise((resolve) => setTimeout(resolve, 1000));
  }

  throw new Error(
    `${label} did not become ready at ${url} within ${timeoutMs}ms`,
  );
}

function stopChildProcess(child) {
  if (!isWindows) {
    child.kill("SIGTERM");
    return;
  }

  spawnSync("taskkill", ["/pid", String(child.pid), "/t", "/f"], {
    stdio: "ignore",
    shell: false,
  });
}

function stopStaleDotnetProcesses() {
  if (!isWindows) return;

  const escapedRoot = rootDir.replace(/'/g, "''");
  const names = dotnetProcessNames.map((name) => `'${name}.exe'`).join(",");
  const projectMarkers = [
    "apps/docker-agent/DunckOps.DockerAgent.csproj",
    "apps/api-dotnet/DunckOps.Api/DunckOps.Api.csproj",
    "apps/api-dotnet/DunckOps.Worker/DunckOps.Worker.csproj",
  ];
  const markerChecks = projectMarkers
    .flatMap((marker) => [
      `$cmd -like '*${marker.replace(/\//g, "\\").replace(/'/g, "''")}*'`,
      `$cmd -like '*${marker.replace(/\\/g, "/").replace(/'/g, "''")}*'`,
    ])
    .join(" -or ");

  const script = `
$root = '${escapedRoot}'.Replace('/', '\\')
$targets = @(${names})
Get-CimInstance Win32_Process | Where-Object {
  $name = $_.Name
  $path = $_.ExecutablePath
  $cmd = $_.CommandLine
  $normPath = if ($path) { $path.Replace('/', '\\') } else { $null }
  (($targets -contains $name) -and $normPath -and $normPath.StartsWith($root, [System.StringComparison]::OrdinalIgnoreCase)) -or
  ($name -eq 'dotnet.exe' -and $cmd -and (${markerChecks}))
} | ForEach-Object {
  Write-Host "[all] Stopping stale process $($_.Name) (pid $($_.ProcessId)) before build."
  Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue
}
`;

  spawnSync(
    "powershell.exe",
    ["-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", script],
    {
      cwd: rootDir,
      stdio: "inherit",
      shell: false,
    },
  );
}

function stopComposeAppServices() {
  const result = spawnSync(
    "docker",
    [
      "compose",
      ...composeFiles.flatMap((file) => ["-f", file]),
      "stop",
      "api",
      "worker",
      "web",
      "docker-agent",
    ],
    {
      cwd: rootDir,
      stdio: "inherit",
      shell: false,
    },
  );

  if (result.status !== 0) {
    console.warn(
      "[all] Não foi possível parar todos os serviços app do Docker Compose. Continuando com limpeza de portas...",
    );
  }
}

function stopProjectPortListeners() {
  if (!isWindows) return;

  const ports = projectPorts
    .map((port) => Number(port))
    .filter((port) => Number.isInteger(port) && port > 0);

  if (ports.length === 0) return;

  const script = `
$ports = @(${ports.join(",")})
$protectedNames = @('com.docker.backend','com.docker.build','com.docker.service','Docker Desktop','docker','docker-agent','docker-desktop','wsl','wslhost','wslservice','vmmem','vmmemWSL')
$blocked = @()
foreach ($port in $ports) {
  Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue | ForEach-Object {
    $pidToStop = $_.OwningProcess
    if (-not $pidToStop) { return }
    $process = Get-Process -Id $pidToStop -ErrorAction SilentlyContinue
    if (-not $process) { return }
    if ($protectedNames -contains $process.ProcessName) {
      Write-Host "[all] Protected process $($process.ProcessName) (pid $pidToStop) is still using port $port."
      $script:blocked += $port
      return
    }

    Write-Host "[all] Stopping process $($process.ProcessName) (pid $pidToStop) on port $port."
    Stop-Process -Id $pidToStop -Force -ErrorAction SilentlyContinue
  }
}
if ($blocked.Count -gt 0) {
  $uniqueBlocked = $blocked | Sort-Object -Unique
  Write-Host "[all] Portas ainda ocupadas por Docker/WSL: $($uniqueBlocked -join ', '). Pare containers que publicam essas portas e tente novamente."
  exit 1
}
exit 0
`;

  const result = spawnSync(
    "powershell.exe",
    ["-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", script],
    {
      cwd: rootDir,
      stdio: "inherit",
      shell: false,
    },
  );

  if (result.status !== 0) {
    throw new Error("Portas de desenvolvimento ainda estão ocupadas.");
  }
}

