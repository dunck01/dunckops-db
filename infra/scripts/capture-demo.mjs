import { mkdir } from "node:fs/promises";
import { resolve } from "node:path";
import { chromium } from "@playwright/test";

const webUrl = (process.env.DEMO_WEB_URL || "http://localhost:5173").replace(/\/$/, "");
const email = process.env.DEMO_EMAIL || process.env.SEED_ADMIN_EMAIL || "admin@dunckops.com";
const password = process.env.DEMO_PASSWORD || process.env.SEED_ADMIN_PASSWORD;
const outputDir = resolve("artifacts/demo");

if (!password) {
  console.error("Defina DEMO_PASSWORD (ou SEED_ADMIN_PASSWORD) antes de capturar as telas.");
  process.exit(2);
}

await mkdir(outputDir, { recursive: true });
const browser = await chromium.launch({ headless: true });
const context = await browser.newContext({ viewport: { width: 1440, height: 1100 }, deviceScaleFactor: 1 });
const page = await context.newPage();

try {
  await page.goto(`${webUrl}/login`, { waitUntil: "networkidle" });
  await page.locator('input[type="email"]').fill(email);
  await page.locator('input[type="password"]').fill(password);
  await page.getByRole("button", { name: "Entrar", exact: true }).click();
  await page.waitForURL(/\/dashboard$/, { timeout: 20_000 });

  const ids = await page.evaluate(async () => {
    const [projectsResponse, databasesResponse] = await Promise.all([
      fetch("/api/v1/projects/?pageSize=100"),
      fetch("/api/v1/databases?pageSize=100"),
    ]);
    const projects = await projectsResponse.json();
    const databases = await databasesResponse.json();
    const project = projects.items.find((item) => item.slug === "plataforma-core");
    const database = databases.items.find((item) => item.name === "operacoes-producao");
    if (!project || !database) throw new Error("Fixture demo não encontrada. Execute pnpm demo:fixture primeiro.");
    return { projectId: project.id, databaseId: database.id };
  });

  const captures = [
    ["01-dashboard", "/dashboard"],
    ["02-projetos", "/projects"],
    ["03-projeto", `/projects/${ids.projectId}`],
    ["04-storage", `/projects/${ids.projectId}/storage`],
    ["05-bancos", `/projects/${ids.projectId}/databases`],
    ["06-backups-pitr", `/databases/${ids.databaseId}`],
    ["07-jobs", "/jobs"],
    ["08-alertas", "/alerts"],
    ["09-auditoria", `/projects/${ids.projectId}/audit-logs`],
    ["10-restore", `/databases/${ids.databaseId}/restore`],
    ["11-observabilidade", `/databases/${ids.databaseId}`],
    ["12-saude-wal", `/databases/${ids.databaseId}`],
    ["13-explorador-tabelas", `/databases/${ids.databaseId}/tables`],
  ];

  for (const [name, route] of captures) {
    await page.goto(`${webUrl}${route}`, { waitUntil: "networkidle" });
    if (name === "06-backups-pitr") {
      await page.getByRole("button", { name: "Backups & PITR" }).click();
      await page.waitForTimeout(500);
    }
    if (name === "12-saude-wal") {
      await page.getByRole("button", { name: "Saúde do WAL" }).click();
      await page.waitForTimeout(500);
    }
    if (name === "13-explorador-tabelas") {
      await page.getByText("customers", { exact: true }).click();
      await page.waitForTimeout(500);
    }
    await page.screenshot({ path: resolve(outputDir, `${name}.png`), fullPage: true });
  }

  console.log(`Capturas salvas em ${outputDir}`);
} finally {
  await browser.close();
}
