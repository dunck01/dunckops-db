const { spawn } = require("node:child_process");
const { existsSync, readFileSync } = require("node:fs");
const { resolve } = require("node:path");
const { loadEnvFile } = require("node:process");

const rootDir = resolve(__dirname, "../..");
const envPath = resolve(rootDir, ".env");

const isolated = Boolean(process.env.ConnectionStrings__DefaultConnection?.trim()) ||
  /^(1|true)$/i.test(process.env.DUNCKOPS_EF_NO_ENV || "");
if (!isolated && typeof loadEnvFile === "function" && existsSync(envPath)) {
  loadEnvFile(envPath);
}

const efOptions = [
  "--project",
  "apps/api-dotnet/DunckOps.Infrastructure/DunckOps.Infrastructure.csproj",
  "--startup-project",
  "apps/api-dotnet/DunckOps.Api/DunckOps.Api.csproj",
  "--context",
  "ApplicationDbContext"
];

const connectionString = resolveConnectionString();
process.env.ConnectionStrings__DefaultConnection = connectionString;

const [command, ...args] = process.argv.slice(2);

const commands = {
  add: buildAdd,
  remove: buildRemove,
  update: buildUpdate,
  rollback: buildUpdate,
  list: buildList,
  script: buildScript
};

if (!command || command === "help" || command === "--help" || command === "-h") {
  printHelp();
  process.exit(command ? 0 : 1);
}

const buildCommand = commands[command];

if (!buildCommand) {
  console.error(`Unknown EF command: ${command}`);
  printHelp();
  process.exit(1);
}

const dotnetArgs = buildCommand(args);

run("dotnet", dotnetArgs);

function buildAdd(args) {
  const [name, ...options] = args;

  if (!name) {
    fail("Migration name required. Example: pnpm db:migration AddUsersTable");
  }

  return [
    "ef",
    "migrations",
    "add",
    name,
    ...efOptions,
    "--output-dir",
    "Migrations",
    ...options.filter((arg) => arg !== "--")
  ];
}

function buildRemove(args) {
  return ["ef", "migrations", "remove", ...efOptions, ...args];
}

function buildUpdate(args) {
  const targetMigration = args[0];
  const rest = targetMigration ? args.slice(1) : args;

  return [
    "ef",
    "database",
    "update",
    ...(targetMigration ? [targetMigration] : []),
    ...efOptions,
    ...connectionOption(),
    ...rest
  ];
}

function buildList(args) {
  return ["ef", "migrations", "list", ...efOptions, ...connectionOption(), ...args];
}

function buildScript(args) {
  // `migrations script` uses the design-time model and does not support --connection.
  return ["ef", "migrations", "script", ...efOptions, ...args.filter((arg) => arg !== "--")];
}

function run(command, args) {
  console.log(`> ${command} ${redactArgs(args).join(" ")}`);
  const env = {
    ...process.env,
    ASPNETCORE_ENVIRONMENT: process.env.ASPNETCORE_ENVIRONMENT || "Development"
  };

  const restore = spawn("dotnet", ["tool", "restore"], {
    cwd: rootDir,
    env,
    stdio: "inherit",
    shell: false
  });
  restore.on("error", () => process.exit(1));
  restore.on("exit", (code) => {
    if (code !== 0) process.exit(code ?? 1);
    const child = spawn(command, ["tool", "run", "dotnet-ef", "--", ...args.slice(1)], {
      cwd: rootDir, env, stdio: "inherit", shell: false
    });
    child.on("error", () => process.exit(1));
    child.on("exit", (exitCode) => process.exit(exitCode ?? 1));
  });
}

function connectionOption() {
  return connectionString ? ["--connection", connectionString] : [];
}

function resolveConnectionString() {
  const fromEnv =
    process.env.ConnectionStrings__DefaultConnection;

  if (fromEnv && fromEnv.trim()) {
    return fromEnv.trim();
  }
  if (isolated) {
    fail("Isolated EF tooling requires ConnectionStrings__DefaultConnection.");
  }

  const developmentSettingsPath = resolve(rootDir, "apps/api-dotnet/DunckOps.Api/appsettings.Development.json");
  if (existsSync(developmentSettingsPath)) {
    try {
      const settings = JSON.parse(readFileSync(developmentSettingsPath, "utf8"));
      const fromDevelopmentSettings = settings?.ConnectionStrings?.DefaultConnection;
      if (fromDevelopmentSettings && fromDevelopmentSettings.trim()) {
        return fromDevelopmentSettings.trim();
      }
    } catch {
      // Fall through to DATABASE_URL.
    }
  }

  if (process.env.DATABASE_URL && process.env.DATABASE_URL.trim() && process.env.ASPNETCORE_ENVIRONMENT === "Production") {
    return convertPostgresUrlToConnectionString(process.env.DATABASE_URL.trim());
  }

  return `Host=localhost;Port=${process.env.LOCAL_CONTROL_DB_PORT || "54329"};Database=pitr;Username=pitr;Password=pitr-local`;
}

function redactArgs(args) {
  return args.map((arg, index) => args[index - 1] === "--connection" ? "<redacted>" : arg);
}

function convertPostgresUrlToConnectionString(value) {
  if (!value.startsWith("postgres://") && !value.startsWith("postgresql://")) {
    return value;
  }

  const url = new URL(value);
  const sslMode = url.searchParams.get("sslmode");
  const parts = [
    `Host=${url.hostname}`,
    `Port=${url.port || "5432"}`,
    `Database=${decodeURIComponent(url.pathname.replace(/^\//, ""))}`,
    `Username=${decodeURIComponent(url.username)}`,
    `Password=${decodeURIComponent(url.password)}`
  ];

  if (sslMode) {
    parts.push(`Ssl Mode=${sslMode}`);
  }

  return `${parts.join(";")};`;
}

function fail(message) {
  console.error(message);
  printHelp();
  process.exit(1);
}

function printHelp() {
  console.log(`
Usage:
  pnpm db:migration <Name>        Create migration
  pnpm db:remove                  Remove last migration
  pnpm db:update [Migration|0]    Update database to latest, specific migration, or 0
  pnpm db:rollback <Migration|0>  Alias for db:update with target migration
  pnpm db:migrations              List migrations
  pnpm db:script -- <args...>     Generate SQL script with dotnet ef options

Examples:
  pnpm db:migration AddTenantLimits
  pnpm db:update
  pnpm db:update 20260522154707_Initial
  pnpm db:update 0
  pnpm db:remove -- --force
`);
}
