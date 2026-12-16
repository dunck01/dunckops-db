import { t } from '../lib/i18n';
import { NavLink } from "react-router-dom";
import {
  Activity,
  Bell,
  Database,
  FolderOpen,
  HardDrive,
  History,
  ListChecks,
  Settings,
  ShieldCheck,
  PanelLeftClose,
  PanelLeftOpen,
  Server,
  Table2,
  Headphones,
} from "lucide-react";
import { cn } from "../lib/utils";
import { useProjects } from "../hooks/useProjects";
import { useMemo } from "react";
import { useDatabases } from "../hooks/useDatabases";
import { useLocation } from "react-router-dom";
import { experimentalServerOnboardingEnabled } from '../lib/features';
interface SidebarProps {
  collapsed: boolean;
  onToggle: () => void;
}

export function Sidebar({ collapsed, onToggle }: SidebarProps) {
  const { data: projects } = useProjects();
  const location = useLocation();
  const activeProjectId = location.pathname.match(/^\/projects\/([^/]+)/)?.[1];
  const activeProject = projects?.items?.find(
    (project) => project.id === activeProjectId,
  );
  const { data: activeProjectDatabases } = useDatabases(activeProjectId, 1, 100);
  const tableDatabases = useMemo(() => {
    return (activeProjectDatabases?.items || []).filter((db) => {
      const caps = db.capabilities;
      return caps?.supportsSchemaBrowser || caps?.supportsSqlClient;
    });
  }, [activeProjectDatabases]);

  return (
    <aside
      className={cn(
        "ops-sidebar relative z-20 hidden h-screen shrink-0 flex-col border-r border-primary-500/25 bg-slate-950/95 shadow-2xl shadow-black/30 transition-[width] duration-200 md:flex print:hidden",
        collapsed ? "w-18" : "w-64",
      )}
    >
      <div
        className={cn(
            "flex h-16 items-center border-b border-primary-500/20 group/logo",
          collapsed ? "justify-center px-2" : "px-5",
        )}
      >
        <div className="flex h-9 w-9 items-center justify-center rounded-sm border border-primary-400/60 bg-primary-500/10 shadow-lg shadow-black/30 transition-[border-color,background-color,box-shadow] duration-300 group-hover/logo:border-primary-300 group-hover/logo:bg-primary-500/20">
          <svg
            viewBox="0 0 100 100"
            fill="none"
            xmlns="http://www.w3.org/2000/svg"
            className="h-5 w-5 transition-transform duration-700 ease-out group-hover/logo:rotate-[360deg]"
          >
            <defs>
              <linearGradient
                id="sidebar-logo-grad"
                x1="15%"
                y1="15%"
                x2="85%"
                y2="85%"
              >
                <stop offset="0%" stopColor="var(--app-primary-300)" />
                <stop offset="50%" stopColor="var(--app-primary-400)" />
                <stop offset="100%" stopColor="var(--app-primary-600)" />
              </linearGradient>
            </defs>
            <path
              d="M 50 15 A 35 35 0 1 1 23.5 28.5 M 23.5 16.5 L 23.5 28.5 L 35.5 28.5"
              stroke="url(#sidebar-logo-grad)"
              strokeWidth="7.5"
              strokeLinecap="round"
              strokeLinejoin="round"
            />
            <path
              d="M 33 41 C 33 36.5, 67 36.5, 67 41 C 67 45.5, 33 45.5, 33 41 Z"
              fill="url(#sidebar-logo-grad)"
            />
            <path
              d="M 33 51 C 33 46.5, 67 46.5, 67 51 C 67 55.5, 33 55.5, 33 51 Z"
              fill="url(#sidebar-logo-grad)"
              opacity="0.85"
            />
            <path
              d="M 33 41 L 33 51 C 33 55.5, 67 55.5, 67 51 L 67 41"
              stroke="url(#sidebar-logo-grad)"
              strokeWidth="2.5"
              strokeLinejoin="round"
              opacity="0.85"
            />
            <path
              d="M 33 61 C 33 56.5, 67 56.5, 67 61 C 67 65.5, 33 65.5, 33 61 Z"
              fill="url(#sidebar-logo-grad)"
              opacity="0.7"
            />
            <path
              d="M 33 51 L 33 61 C 33 65.5, 67 65.5, 67 61 L 67 51"
              stroke="url(#sidebar-logo-grad)"
              strokeWidth="2.5"
              strokeLinejoin="round"
              opacity="0.7"
            />
            <circle cx="50" cy="41" r="2" fill="#ffffff" />
            <line
              x1="50"
              y1="41"
              x2="50"
              y2="34"
              stroke="#ffffff"
              strokeWidth="2.5"
              strokeLinecap="round"
            />
            <line
              x1="50"
              y1="41"
              x2="56"
              y2="41"
              stroke="#ffffff"
              strokeWidth="2.5"
              strokeLinecap="round"
            />
          </svg>
        </div>
        {!collapsed && (
          <div className="ml-3 min-w-0 transition-opacity duration-300">
            <span className="block truncate text-sm font-bold tracking-tight text-slate-50">
              DunckOps Platform
            </span>
          </div>
        )}
        <button
          type="button"
          onClick={onToggle}
          className={cn(
               "rounded-sm p-1.5 text-gray-500 transition-colors hover:bg-gray-100 hover:text-gray-900",
            "text-slate-400 hover:bg-white/10 hover:text-white",
            collapsed
              ? "absolute -right-3 top-5 border border-white/10 bg-slate-900 shadow-sm"
              : "ml-auto",
          )}
          aria-label={
            collapsed ? t("Expandir menu lateral") : t("Recolher menu lateral")
          }
          title={collapsed ? t("Expandir menu lateral") : t("Recolher menu lateral")}
        >
          {collapsed ? (
            <PanelLeftOpen className="h-4 w-4" />
          ) : (
            <PanelLeftClose className="h-4 w-4" />
          )}
        </button>
      </div>
      <nav className="flex-1 space-y-6 overflow-y-auto p-4">
        {/* Módulo: Bancos & PITR */}
        <div>
          {!collapsed && (
            <div className="mb-2 px-3 text-[10px] font-bold uppercase tracking-[0.2em] text-primary-400">{t("Bancos & PITR")}</div>
          )}
          <div className="space-y-1">
            <NavLink
              to="/dashboard"
              className={({ isActive }) =>
                cn(
                  "flex items-center rounded-sm px-3 py-2 text-sm font-medium transition-colors",
                  collapsed && "justify-center px-2",
                  isActive
                    ? "ops-nav-active bg-primary-500/15 text-primary-200 ring-1 ring-primary-500/25"
                    : "text-slate-400 hover:bg-white/10 hover:text-slate-100",
                )
              }
              title={collapsed ? "Dashboard" : undefined}
            >
              <Activity className={cn("h-5 w-5", !collapsed && "mr-3")} />
              {!collapsed && "Dashboard"}
            </NavLink>
            <NavLink
              to="/projects"
              className={({ isActive }) =>
                cn(
                  "flex items-center rounded-sm px-3 py-2 text-sm font-medium transition-colors",
                  collapsed && "justify-center px-2",
                  isActive
                    ? "ops-nav-active bg-primary-500/15 text-primary-200 ring-1 ring-primary-500/25"
                    : "text-slate-400 hover:bg-white/10 hover:text-slate-100",
                )
              }
              title={collapsed ? t("Projetos") : undefined}
            >
              <FolderOpen className={cn("h-5 w-5", !collapsed && "mr-3")} />
              {!collapsed && t("Projetos")}
            </NavLink>
            {experimentalServerOnboardingEnabled && (
              <NavLink
                to="/servers"
                aria-label={t("Servidores")}
                className={({ isActive }) =>
                  cn(
                    "flex items-center rounded-sm px-3 py-2 text-sm font-medium transition-colors",
                    collapsed && "justify-center px-2",
                    isActive
                      ? "ops-nav-active bg-primary-500/15 text-primary-200 ring-1 ring-primary-500/25"
                      : "text-slate-400 hover:bg-white/10 hover:text-slate-100",
                  )
                }
                title={collapsed ? t("Servidores") : undefined}
              >
                <Server className={cn("h-5 w-5", !collapsed && "mr-3")} />
                {!collapsed && t("Servidores")}
              </NavLink>
            )}

          </div>
        </div>

        {/* Módulo: Jobs & Orquestração */}
        <div>
          {!collapsed && (
            <div className="mb-2 px-3 text-[10px] font-bold uppercase tracking-[0.2em] text-primary-400">{t("Jobs & Orquestração")}</div>
          )}
          <div className="space-y-1">
            <NavLink
              to="/jobs"
              className={({ isActive }) =>
                cn(
                  "flex items-center rounded-sm px-3 py-2 text-sm font-medium transition-colors",
                  collapsed && "justify-center px-2",
                  isActive
                    ? "ops-nav-active bg-primary-500/15 text-primary-200 ring-1 ring-primary-500/25"
                    : "text-slate-400 hover:bg-white/10 hover:text-slate-100",
                )
              }
              title={collapsed ? "Jobs" : undefined}
            >
              <ListChecks className={cn("h-5 w-5", !collapsed && "mr-3")} />
              {!collapsed && t("Execuções")}
            </NavLink>
            <NavLink
              to="/alerts"
              className={({ isActive }) =>
                cn(
                  "flex items-center rounded-sm px-3 py-2 text-sm font-medium transition-colors",
                  collapsed && "justify-center px-2",
                  isActive
                    ? "ops-nav-active bg-primary-500/15 text-primary-200 ring-1 ring-primary-500/25"
                    : "text-slate-400 hover:bg-white/10 hover:text-slate-100",
                )
              }
              title={collapsed ? t("Alertas") : undefined}
            >
              <Bell className={cn("h-5 w-5", !collapsed && "mr-3")} />
              {!collapsed && t("Alertas")}
            </NavLink>
          </div>
        </div>

        {/* Módulo: Sistema */}
        <div>
          {!collapsed && (
            <div className="mb-2 px-3 text-[10px] font-bold uppercase tracking-[0.2em] text-primary-400">{t("Configurações")}</div>
          )}
          <div className="space-y-1">
            <NavLink
              to="/settings"
              className={({ isActive }) =>
                cn(
                  "flex items-center rounded-sm px-3 py-2 text-sm font-medium transition-colors",
                  collapsed && "justify-center px-2",
                  isActive
                    ? "bg-white/10 text-white"
                    : "text-slate-400 hover:bg-white/10 hover:text-slate-100",
                )
              }
              title={collapsed ? t("Configurações") : undefined}
            >
              <Settings className={cn("h-5 w-5", !collapsed && "mr-3")} />
              {!collapsed && t("Configurações")}
            </NavLink>
            <NavLink
              to="/support"
              className={({ isActive }) =>
                cn(
                  "flex items-center rounded-sm px-3 py-2 text-sm font-medium transition-colors",
                  collapsed && "justify-center px-2",
                  isActive
                    ? "bg-white/10 text-white"
                    : "text-slate-400 hover:bg-white/10 hover:text-slate-100",
                )
              }
              title={collapsed ? t("Suporte e comunidade") : undefined}
            >
              <Headphones className={cn("h-5 w-5", !collapsed && "mr-3")} />
              {!collapsed && t("Suporte e comunidade")}
            </NavLink>
          </div>
        </div>

        {!collapsed && (
          <div>
            <div className="mb-2 px-3 text-[11px] font-semibold uppercase tracking-[0.18em] text-slate-500">{t("Projetos")}</div>
            <div className="space-y-1">
              {(projects?.items || []).slice(0, 8).map((project) => (
                <NavLink
                  key={project.id}
                  to={`/projects/${project.id}`}
                  className={({ isActive }) =>
                    cn(
                      "flex items-center gap-2 rounded-sm px-3 py-2 text-sm font-medium transition-colors",
                      isActive
                        ? "bg-white/10 text-white"
                        : "text-slate-400 hover:bg-white/10 hover:text-slate-100",
                    )
                  }
                >
                  <span
                    className={cn(
                      "h-2 w-2 rounded-full",
                      project.status === "healthy" &&
                        "bg-primary-400 shadow-[0_0_12px_rgba(44,0,250,0.6)]",
                      project.status === "warning" &&
                        "bg-amber-400 shadow-[0_0_12px_rgba(251,191,36,0.55)]",
                      project.status === "critical" &&
                        "bg-red-400 shadow-[0_0_12px_rgba(248,113,113,0.55)]",
                      !["healthy", "warning", "critical"].includes(
                        project.status,
                      ) && "bg-slate-500",
                    )}
                  />
                  <span className="min-w-0 flex-1 truncate">
                    {project.name}
                  </span>
                  <span className="font-mono text-xs text-slate-500">
                    {project._count?.databases || 0}
                  </span>
                </NavLink>
              ))}
            </div>
          </div>
        )}

        {activeProject && !collapsed && (
          <div className="rounded-sm border border-primary-500/20 bg-primary-500/[0.04] p-3">
            <div className="mb-3 text-xs font-semibold text-slate-300">{t("Projeto ativo")}</div>
            <div className="mb-3 truncate text-sm font-semibold text-white">
              {activeProject.name}
            </div>
            <div className="space-y-1">
              <ProjectLink
                to={`/projects/${activeProject.id}/databases`}
                icon={Database}
                label={`${t("Bancos")} (${activeProjectDatabases?.totalCount || activeProjectDatabases?.items?.length || 0})`}
              />
              {tableDatabases.length === 1 && (
                <ProjectLink
                  to={`/databases/${tableDatabases[0].id}/tables`}
                  icon={Table2}
                  label={tableDatabases[0].engine === "mongodb" || tableDatabases[0].engine === "1" ? t("Coleções") : t("Tabelas")}
                />
              )}
              {tableDatabases.length > 1 && (
                <div className="rounded-sm border border-white/5 bg-black/10 px-2 py-1.5">
                  <div className="mb-1 flex items-center justify-between text-xs font-medium text-slate-400">
                    <span className="flex items-center gap-2">
                      <Table2 className="h-3.5 w-3.5" />
                      {tableDatabases.some(d => d.engine === "mongodb" || d.engine === "1") ? t("Tabelas / Coleções") : t("Tabelas")}
                    </span>
                    <span className="font-mono text-[10px] text-slate-500">
                      {tableDatabases.length}
                    </span>
                  </div>
                  <div className="max-h-80 space-y-1 overflow-y-auto pl-5 pr-1">
                    {tableDatabases.map((database) => (
                      <ProjectLink
                        key={database.id}
                        to={`/databases/${database.id}/tables`}
                        icon={Database}
                        label={database.name}
                      />
                    ))}
                  </div>
                </div>
              )}
              <ProjectLink
                to={`/projects/${activeProject.id}/storage`}
                icon={HardDrive}
                label={t("Storage")}
              />
              <ProjectLink
                to={`/projects/${activeProject.id}/audit-logs`}
                icon={History}
                label={t("Auditoria")}
              />
            </div>
          </div>
        )}
      </nav>
      {!collapsed && (
        <div className="border-t border-white/10 p-4">
          <div className="flex items-center rounded-sm border border-primary-500/40 bg-primary-500/10 px-3 py-2 text-xs text-primary-100">
            <ShieldCheck className="mr-2 h-4 w-4" />{t("Segredos criptografados em repouso")}</div>
        </div>
      )}
    </aside>
  );
}

function ProjectLink({
  to,
  icon: Icon,
  label,
}: {
  to: string;
  icon: typeof Database;
  label: string;
}) {
  return (
    <NavLink
      to={to}
      className={({ isActive }) =>
        cn(
          "flex items-center gap-2 rounded-sm px-2 py-1.5 text-xs font-medium transition-colors",
          isActive
            ? "bg-primary-500/15 text-primary-200"
            : "text-slate-400 hover:bg-white/10 hover:text-slate-100",
        )
      }
    >
      <Icon className="h-3.5 w-3.5" />
      {label}
    </NavLink>
  );
}
