import { t } from './lib/i18n';
import { lazy, Suspense } from "react";
import { Routes, Route, Navigate, Link, useLocation } from "react-router-dom";
import { Layout } from "./components/Layout";
import { LanguageSelector } from './components/LanguageSelector';
import { setValidationMessage } from './lib/validation';
import { experimentalServerOnboardingEnabled } from './lib/features';
import { DatabaseEngineGate, JobEngineGate } from './components/EngineAvailabilityGate';

const Projects = lazy(() =>
  import("./pages/Projects").then((module) => ({ default: module.Projects })),
);
const ServersPage = lazy(() =>
  import("./pages/ServersPage").then((module) => ({ default: module.ServersPage })),
);
const ProjectDetail = lazy(() =>
  import("./pages/ProjectDetail").then((module) => ({
    default: module.ProjectDetail,
  })),
);
const StorageConfigPage = lazy(() =>
  import("./pages/StorageConfigPage").then((module) => ({
    default: module.StorageConfigPage,
  })),
);
const BackupPoliciesPage = lazy(() =>
  import("./pages/BackupPoliciesPage").then((module) => ({
    default: module.BackupPoliciesPage,
  })),
);
const Databases = lazy(() =>
  import("./pages/Databases").then((module) => ({ default: module.Databases })),
);

const DatabaseDetail = lazy(() =>
  import("./pages/DatabaseDetail").then((module) => ({
    default: module.DatabaseDetail,
  })),
);
const DatabaseTablesPage = lazy(() =>
  import("./pages/DatabaseTablesPage").then((module) => ({
    default: module.DatabaseTablesPage,
  })),
);
const RestoreWizard = lazy(() =>
  import("./pages/RestoreWizard").then((module) => ({
    default: module.RestoreWizard,
  })),
);
const AuditLogsPage = lazy(() =>
  import("./pages/AuditLogsPage").then((module) => ({
    default: module.AuditLogsPage,
  })),
);
const SettingsPage = lazy(() =>
  import("./pages/SettingsPage").then((module) => ({
    default: module.SettingsPage,
  })),
);
const SupportPage = lazy(() =>
  import("./pages/SupportPage").then((module) => ({ default: module.SupportPage })),
);
const Dashboard = lazy(() =>
  import("./pages/Dashboard").then((module) => ({ default: module.Dashboard })),
);
const EngineOperations = lazy(() =>
  import("./pages/EngineOperations").then((module) => ({ default: module.EngineOperations })),
);
const AlertsPage = lazy(() =>
  import("./pages/AlertsPage").then((module) => ({
    default: module.AlertsPage,
  })),
);

const JobsPage = lazy(() =>
  import("./pages/JobsPage").then((module) => ({ default: module.JobsPage })),
);
const JobDetailPage = lazy(() =>
  import("./pages/JobDetailPage").then((module) => ({
    default: module.JobDetailPage,
  })),
);
const Login = lazy(() =>
  import("./pages/Login").then((module) => ({ default: module.Login })),
);
const ResetPassword = lazy(() =>
  import("./pages/ResetPassword").then((module) => ({ default: module.ResetPassword })),
);
const Setup = lazy(() =>
  import("./pages/Setup").then((module) => ({ default: module.Setup })),
);

function NotFoundPage() {
  return (
    <div className="flex min-h-screen items-center justify-center bg-slate-950">
      <div className="fixed right-4 top-4"><LanguageSelector /></div>
      <div className="max-w-md space-y-6 rounded-2xl border border-white/10 bg-white/[0.04] px-8 py-10 text-center shadow-2xl shadow-black/30">
        <h1 className="text-2xl font-semibold text-slate-200">{t("Página não encontrada")}</h1>
        <p className="text-sm text-slate-400">{t("A página que você tentou acessar não existe.")}</p>
        <Link
          to="/dashboard"
          className="inline-block rounded-lg bg-indigo-600 px-5 py-2 text-sm font-medium text-white transition hover:bg-indigo-500"
        >{t("Voltar ao Dashboard")}</Link>
      </div>
    </div>
  );
}

import { ThemeLoader } from './components/ThemeLoader';

function App() {
  return (
    <div className="contents"
      onInvalidCapture={(event) => {
        const field = event.target;
        if (field instanceof HTMLInputElement || field instanceof HTMLSelectElement || field instanceof HTMLTextAreaElement) setValidationMessage(field);
      }}
      onInputCapture={(event) => {
        const field = event.target;
        if (field instanceof HTMLInputElement || field instanceof HTMLSelectElement || field instanceof HTMLTextAreaElement) field.setCustomValidity('');
      }}
    >
      <ThemeLoader />
      <Suspense fallback={<RouteFallback />}>
      <Routes>
        <Route path="/setup" element={<Setup />} />
        <Route path="/login" element={<Login />} />
        <Route path="/reset-password" element={<ResetPassword />} />
        <Route element={<Layout />}>
          <Route path="/" element={<DashboardRedirect />} />
          <Route path="/dashboard" element={<Dashboard />} />
          <Route path="/engine-operations" element={<EngineOperations />} />
          <Route path="/projects" element={<Projects />} />
          {experimentalServerOnboardingEnabled && <Route path="/servers" element={<ServersPage />} />}
          <Route path="/projects/:id" element={<ProjectDetail />} />
          <Route path="/projects/:id/storage" element={<StorageConfigPage />} />
          <Route path="/backup-policies" element={<BackupPoliciesPage />} />
          <Route path="/projects/:id/databases" element={<Databases />} />
          <Route path="/databases/:id" element={<DatabaseEngineGate><DatabaseDetail /></DatabaseEngineGate>} />
          <Route
            path="/databases/:id/tables"
            element={<DatabaseEngineGate><DatabaseTablesPage /></DatabaseEngineGate>}
          />
          <Route path="/databases/:id/restore" element={<DatabaseEngineGate><RestoreWizard /></DatabaseEngineGate>} />
          <Route path="/projects/:id/audit-logs" element={<AuditLogsPage />} />
          <Route path="/alerts" element={<AlertsPage />} />

          <Route path="/jobs" element={<JobsPage />} />
          <Route path="/jobs/:id" element={<JobEngineGate><JobDetailPage /></JobEngineGate>} />
          <Route path="/support" element={<SupportPage />} />
          <Route path="/settings" element={<SettingsPage />} />
        </Route>
        <Route path="*" element={<NotFoundPage />} />
      </Routes>
    </Suspense>
    </div>
  );
}

function RouteFallback() {
  return (
    <div className="flex min-h-screen items-center justify-center bg-background text-slate-400">
      <div className="rounded-2xl border border-white/10 bg-white/[0.04] px-5 py-4 text-sm shadow-2xl shadow-black/30">{t("Carregando interface...")}</div>
    </div>
  );
}

function DashboardRedirect() {
  const { search, hash } = useLocation();
  return <Navigate to={{ pathname: '/dashboard', search, hash }} replace />;
}

export default App;
