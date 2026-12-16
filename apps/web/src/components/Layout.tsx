import { t } from '../lib/i18n';
import { Sidebar } from './Sidebar';
import { Header } from './Header';
import { Navigate, NavLink, Outlet } from 'react-router-dom';
import { useMe } from '../hooks/useAuth';
import { useJobCompletionRefresh } from '../hooks/useOperational';
import { useEngineSurface } from '../hooks/useEngineSurface';
import { useState } from 'react';
import { Activity, Bell, FolderOpen, ListChecks, Server, Settings } from 'lucide-react';
import { cn } from '../lib/utils';
import { SystemUpdateBanner } from './SystemUpdateBanner';
import { experimentalServerOnboardingEnabled } from '../lib/features';

export function Layout() {
  const { data, isError, isLoading } = useMe();
  const [sidebarCollapsed, setSidebarCollapsed] = useState(false);
  useJobCompletionRefresh(!isLoading && !isError && data?.user ? data.company?.id : undefined);
  // Failure keeps every dormant engine hidden (fail closed).
  const engineSurface = useEngineSurface(!isLoading && !isError && !!data?.user);

  if (isLoading || (data?.user && engineSurface.isLoading)) {
    return <div className="flex min-h-screen items-center justify-center bg-background text-slate-400">{t("Carregando sessão...")}</div>;
  }

  if (isError || !data?.user) {
    return <Navigate to="/login" replace />;
  }

  return (
    <div className="ops-shell flex h-screen overflow-hidden bg-background text-slate-100">
      <Sidebar collapsed={sidebarCollapsed} onToggle={() => setSidebarCollapsed((prev) => !prev)} />
      <div className="flex min-w-0 flex-1 flex-col">
        <SystemUpdateBanner />
        <Header />
        <main className="ops-main flex-1 overflow-y-auto px-4 py-6 pb-24 sm:px-6 md:pb-6 lg:px-8">
          <Outlet />
        </main>
        <MobileNav />
      </div>
    </div>
  );
}

function MobileNav() {
  const items = [
    { to: '/dashboard', label: 'Dashboard', icon: Activity },
    { to: '/projects', label: t("Projetos"), icon: FolderOpen },
    ...(experimentalServerOnboardingEnabled ? [{ to: '/servers', label: t("Servidores"), icon: Server }] : []),
    { to: '/jobs', label: 'Jobs', icon: ListChecks },
    { to: '/alerts', label: t("Alertas"), icon: Bell },
    { to: '/settings', label: t("Ajustes"), icon: Settings },
  ];

  return (
    <nav className={cn('fixed inset-x-3 bottom-3 z-30 grid rounded-sm border border-primary-500/25 bg-[#0b1020]/95 p-2 shadow-2xl shadow-black/40 md:hidden print:hidden', items.length === 6 ? 'grid-cols-6' : 'grid-cols-5')}>
      {items.map((item) => (
        <NavLink key={item.to} to={item.to} className={({ isActive }) => cn('flex min-w-0 flex-col items-center gap-1 rounded-sm px-0.5 py-2 text-[10px] font-medium tracking-tight transition', isActive ? 'bg-primary-500/15 text-primary-100' : 'text-slate-500 hover:text-slate-200')}>
          <item.icon className="h-4 w-4" />
          <span className="max-w-full truncate">{item.label}</span>
        </NavLink>
      ))}
    </nav>
  );
}
