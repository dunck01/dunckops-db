import { t, locale } from '../lib/i18n';
import { formatAlertMessage, formatAlertType } from '../lib/alertMessage';
import { Link } from 'react-router-dom';
import { useState, useMemo } from 'react';
import { AlertTriangle, Database, ShieldCheck, Activity, HardDrive, ArrowRight, Cpu, MemoryStick, Timer, XCircle } from 'lucide-react';
import type { LucideIcon } from 'lucide-react';
import { Card, CardContent, CardHeader, CardTitle } from '../components/ui/Card';
import { StatusBadge } from '../components/ui/StatusBadge';
import { useDashboard, useHostMetrics } from '../hooks/useOperational';
import type { DashboardJobMetric, HostMetricSnapshot } from '../hooks/useOperational';
import { formatBytes, formatDate, formatNumber, getEngineLogTerm } from '../lib/utils';
import { Bar, BarChart, CartesianGrid, ResponsiveContainer, Tooltip, XAxis, YAxis, Line, LineChart, Legend } from 'recharts';
import { useMonitoringHub } from '../hooks/useMonitoringHub';
import { OperationalOnboarding } from '../components/OperationalOnboarding';

export function Dashboard() {
  const { data, isLoading, isError } = useDashboard();
  const { data: hostData, isError: hostError } = useHostMetrics();
  const [realTimeHost, setRealTimeHost] = useState<HostMetricSnapshot | null>(null);

  useMonitoringHub({
    onHostMetricSnapshot: (rawSnapshot) => {
      // Normalize PascalCase from SignalR if needed
      const snapshot = {
        id: rawSnapshot.id || rawSnapshot.Id,
        cpuUsage: rawSnapshot.cpuUsage ?? rawSnapshot.CpuUsage,
        memoryTotal: rawSnapshot.memoryTotal ?? rawSnapshot.MemoryTotal,
        memoryUsed: rawSnapshot.memoryUsed ?? rawSnapshot.MemoryUsed,
        memoryFree: rawSnapshot.memoryFree ?? rawSnapshot.MemoryFree,
        diskTotal: rawSnapshot.diskTotal ?? rawSnapshot.DiskTotal,
        diskUsed: rawSnapshot.diskUsed ?? rawSnapshot.DiskUsed,
        diskFree: rawSnapshot.diskFree ?? rawSnapshot.DiskFree,
        collectedAt: rawSnapshot.collectedAt || rawSnapshot.CollectedAt,
      };
      
      setRealTimeHost(snapshot);
    }
  });

  const summary = data?.summary;
  const latestHost = realTimeHost;
  const riskData = [
    { name: t("Saudáveis"), value: Math.max((summary?.databaseCount || 0) - (summary?.criticalDatabaseCount || 0) - (summary?.warningDatabaseCount || 0), 0), fill: 'var(--app-primary-500)' },
    { name: t("Atenção"), value: summary?.warningDatabaseCount || 0, fill: '#fbbf24' },
    { name: t("Críticos"), value: summary?.criticalDatabaseCount || 0, fill: '#f87171' },
  ];
  const jobMetrics = data?.jobMetrics || [];
  const failureBreakdown = data?.failureBreakdown || [];
  const jobDurationData = jobMetrics.map((item) => ({
    ...item,
    name: item.type === 'validation' ? t("Validação") : item.type === 'restore' ? t('Restore') : 'Backup',
  }));
  const totalFailures = failureBreakdown.reduce((sum, item) => sum + Number(item.count || 0), 0);

  const chartHistoryData = useMemo(() => {
    const history = hostData?.history;
    if (!history) return [];
    const arr = [...history].reverse();
    return arr.map((h: HostMetricSnapshot) => ({
      ...h,
      cpu: h.cpuUsage,
      memory: (Number(h.memoryUsed) / Number(h.memoryTotal)) * 100,
      disk: (Number(h.diskUsed) / Number(h.diskTotal)) * 100,
      time: new Date(h.collectedAt).toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit', second: '2-digit' })
    }));
  }, [hostData?.history]);

  return (
    <div className="mx-auto max-w-7xl space-y-6">
      <div className="ops-hero flex flex-col gap-5 lg:flex-row lg:items-end lg:justify-between">
        <div>
          <p className="ops-eyebrow">{t("Node 01 / Visão de risco")}</p>
          <h2 className="mt-2 text-3xl font-bold tracking-tight text-primary-100 md:text-4xl">{t("Estado da recuperação")}</h2>
          <p className="mt-2 max-w-2xl text-sm text-slate-400">{t("Risco, PITR, backups e alertas pendentes. Telemetria da operação self-hosted em tempo real.")}</p>
        </div>
        <div className="flex flex-wrap items-center gap-3">
          <span className="ops-signal inline-flex items-center gap-2 rounded-sm px-3 py-1.5 text-xs font-medium"><span className="h-1.5 w-1.5 rounded-full bg-primary-300 shadow-[0_0_10px_rgba(129,140,248,0.9)]" />{t("Telemetria ativa")}</span>
          <Link to="/projects" className="inline-flex items-center gap-2 rounded-sm border border-primary-400/60 bg-primary-500/15 px-4 py-2 text-sm font-semibold text-primary-100 transition hover:bg-primary-500/25">{t("Gerenciar projetos")}<ArrowRight className="h-4 w-4" />
          </Link>
        </div>
      </div>

      {(isError || hostError) && (
        <div className="rounded-xl border border-red-400/30 bg-red-500/10 px-4 py-3 text-sm text-red-200">{t("Não foi possível carregar os dados do dashboard. Tente novamente em instantes.")}</div>
      )}

      <OperationalOnboarding />

      <div className="grid gap-4 md:grid-cols-4">
        <Metric icon={Database} label={t("Bancos protegidos")} value={summary?.databaseCount ?? '-'} hint={t("Instâncias monitoradas")} />
        <Metric icon={AlertTriangle} label={t("Críticos")} value={summary?.criticalDatabaseCount ?? '-'} tone="text-red-300" hint={t("Backup/PITR com risco alto")} />
        <Metric icon={Activity} label={t("Atenção")} value={summary?.warningDatabaseCount ?? '-'} tone="text-amber-300" hint={t("Falhas recentes ou métricas ausentes")} />
        <Metric icon={ShieldCheck} label={t("Alertas pendentes")} value={summary?.pendingAlertCount ?? '-'} tone="text-primary-300" hint={t("Eventos aguardando ação")} />
      </div>

      <div className="grid gap-6 lg:grid-cols-3">
        <Card className="lg:col-span-2">
          <CardHeader>
            <div className="flex items-center justify-between gap-4">
              <div>
                <CardTitle>{t("Bancos por Risco")}</CardTitle>
                <p className="mt-1 text-sm text-slate-400">{t("Ordenado por prioridade operacional e dados recentes.")}</p>
              </div>
              <HardDrive className="h-5 w-5 text-primary-500" />
            </div>
          </CardHeader>
          <CardContent>
            {isLoading ? <SkeletonList /> : !data?.databases?.length ? <EmptyState title={t("Nenhum banco cadastrado")} text={t("Crie um projeto, configure storage e conecte seu primeiro banco de dados.")} /> : (
              <div className="space-y-2">
                {data.databases.map((db) => {
                  const rpoMinutes = db.rpoStats?.rpoMinutes ?? null;
                  const logTerm = getEngineLogTerm(db.engine);
                  return (
                      <div key={db.id} className="group flex flex-col gap-3 rounded-sm border border-white/10 bg-black/10 px-4 py-3 transition hover:border-primary-500/60 hover:bg-primary-500/10 animate-fade-in">
                      <div className="flex items-center justify-between gap-4">
                        <Link to={`/databases/${db.id}`} className="min-w-0 flex-1">
                          <p className="truncate font-medium text-slate-100 group-hover:text-primary-100">{db.name}</p>
                           <p className="ops-data mt-1 text-xs text-slate-500">{db.project?.name} {t("· tamanho")} {formatBytes(db.latestMetric?.databaseSizeBytes)}</p>
                          <div className="mt-1 flex flex-wrap items-center gap-x-2 gap-y-1 text-xs text-slate-400">
                            <span>Backup: {formatDate(db.latestBackup?.createdAt ?? null)} {db.latestBackup?.durationMs ? `(${Math.round(db.latestBackup.durationMs / 1000)}s)` : ''}</span>
                            {rpoMinutes !== null && rpoMinutes >= 0 && (
                              <span className={db.rpoStats?.targetSeconds && rpoMinutes * 60 > db.rpoStats.targetSeconds * 12 ? 'text-red-400 font-semibold' : db.rpoStats?.targetSeconds && rpoMinutes * 60 > db.rpoStats.targetSeconds + 300 ? 'text-amber-400' : 'text-primary-400'}>
                                · RPO: {rpoMinutes < 60 ? `${rpoMinutes} min` : `${Math.floor(rpoMinutes / 60)}h`}
                              </span>
                            )}
                            {db.rpoStats?.lastWalTime && <span>· {logTerm}: {formatDate(db.rpoStats.lastWalTime)}</span>}
                            {db.pitrHealth && (
                              <span className={db.pitrHealth.state === 'Compromised' ? 'text-red-400 font-semibold' : db.pitrHealth.state === 'Unknown' || db.pitrHealth.state === 'Degraded' ? 'text-amber-400' : db.pitrHealth.state === 'Disabled' ? 'text-slate-500' : 'text-primary-400'}>
                                · PITR: {db.pitrHealth.state === 'Compromised' ? t("comprometido") : db.pitrHealth.state === 'Unknown' ? t("aguardando evidência") : db.pitrHealth.state === 'Degraded' ? t("requer atenção") : db.pitrHealth.state === 'Disabled' ? t("desabilitado") : t("{{v0}} {{v1}} confirmados", { v0: db.pitrHealth.confirmedWalCount ?? 0, v1: logTerm })}
                              </span>
                            )}
                          </div>
                        </Link>
                        <div className="flex shrink-0 items-center gap-3">
                          <StatusBadge status={db.risk} />
                        </div>
                      </div>
                       <div className="flex justify-end gap-2 border-t border-white/5 pt-2 opacity-0 transition-opacity group-hover:opacity-100">
                         <Link to={`/databases/${db.id}/restore`} className="rounded-sm bg-white/5 px-2 py-1 text-xs font-medium text-slate-300 transition hover:bg-primary-500/20 hover:text-primary-200">{t("Restore")}</Link>
                         <Link to={`/databases/${db.id}`} className="rounded-sm bg-white/5 px-2 py-1 text-xs font-medium text-slate-300 transition hover:bg-primary-500/20 hover:text-primary-200">{t("Detalhes")}</Link>
                      </div>
                    </div>
                  );
                })}
              </div>
            )}
          </CardContent>
        </Card>

        <Card>
          <CardHeader><CardTitle>{t("Distribuição de risco")}</CardTitle></CardHeader>
          <CardContent>
            <div className="h-56">
              <ResponsiveContainer width="100%" height="100%">
                <BarChart data={riskData} margin={{ left: -28, right: 8, top: 8 }}>
                  <CartesianGrid stroke="rgba(148,163,184,0.14)" vertical={false} />
                  <XAxis dataKey="name" stroke="#94a3b8" fontSize={12} />
                  <YAxis allowDecimals={false} stroke="#94a3b8" fontSize={12} />
                  <Tooltip cursor={{ fill: 'rgba(148,163,184,0.08)' }} contentStyle={{ background: '#0b1018', border: '1px solid rgba(148,163,184,0.22)', borderRadius: 12, color: '#e2e8f0' }} />
                  <Bar dataKey="value" radius={[8, 8, 0, 0]} />
                </BarChart>
              </ResponsiveContainer>
            </div>
          </CardContent>
        </Card>
      </div>

      <div className="grid gap-4 md:grid-cols-3">
        <Metric 
          icon={Cpu} 
          label="CPU" 
          value={latestHost ? `${formatNumber(latestHost.cpuUsage, 1)}%` : '-'}
          hint={t("Uso do processador do host")}
          tone={latestHost && latestHost.cpuUsage > 80 ? 'text-red-300' : latestHost && latestHost.cpuUsage > 60 ? 'text-amber-300' : 'text-primary-300'}
        />
        <Metric 
          icon={MemoryStick} 
          label="RAM" 
          value={latestHost ? `${formatNumber((Number(latestHost.memoryUsed) / Number(latestHost.memoryTotal)) * 100, 1)}%` : '-'}
          hint={`${latestHost ? formatBytes(latestHost.memoryUsed) : '-'} / ${latestHost ? formatBytes(latestHost.memoryTotal) : '-'}`}
          tone={latestHost && (Number(latestHost.memoryUsed) / Number(latestHost.memoryTotal)) > 0.8 ? 'text-red-300' : latestHost && (Number(latestHost.memoryUsed) / Number(latestHost.memoryTotal)) > 0.6 ? 'text-amber-300' : 'text-primary-300'}
        />
        <Metric 
          icon={HardDrive} 
          label={t("Disco")}
          value={latestHost ? `${formatNumber((Number(latestHost.diskUsed) / Number(latestHost.diskTotal)) * 100, 1)}%` : '-'}
          hint={`${latestHost ? formatBytes(latestHost.diskUsed) : '-'} / ${latestHost ? formatBytes(latestHost.diskTotal) : '-'}`}
          tone={latestHost && (Number(latestHost.diskUsed) / Number(latestHost.diskTotal)) > 0.85 ? 'text-red-300' : latestHost && (Number(latestHost.diskUsed) / Number(latestHost.diskTotal)) > 0.7 ? 'text-amber-300' : 'text-primary-300'}
        />
      </div>
      {hostData?.history && hostData.history.length > 0 && (
        <Card>
          <CardHeader>
            <div className="flex items-center justify-between gap-4">
              <div>
                <CardTitle>{t("Histórico de Recursos do Host")}</CardTitle>
                <p className="mt-1 text-sm text-slate-400">{t("CPU, RAM e disco nos últimos minutos.")}</p>
              </div>
              <Activity className="h-5 w-5 text-primary-500" />
            </div>
          </CardHeader>
          <CardContent>
            <div className="h-64">
              <ResponsiveContainer width="100%" height="100%">
                <LineChart data={chartHistoryData}>
                  <CartesianGrid stroke="rgba(148,163,184,0.14)" />
                  <XAxis dataKey="time" stroke="#94a3b8" fontSize={12} />
                  <YAxis stroke="#94a3b8" fontSize={12} unit="%" domain={[0, 100]} />
                  <Tooltip contentStyle={{ background: '#0b1018', border: '1px solid rgba(148,163,184,0.22)', borderRadius: 12, color: '#e2e8f0' }} />
                  <Legend />
                  <Line type="monotone" dataKey="cpu" name="CPU" stroke="var(--app-primary-500)" strokeWidth={2} dot={false} />
                   <Line type="monotone" dataKey="memory" name="RAM" stroke="#37dcbc" strokeWidth={2} dot={false} />
                   <Line type="monotone" dataKey="disk" name={t("Disco")} stroke="#fbbf24" strokeWidth={2} dot={false} />
                </LineChart>
              </ResponsiveContainer>
            </div>
          </CardContent>
        </Card>
      )}

      <div className="grid gap-6 lg:grid-cols-3">
        <Card className="lg:col-span-2">
          <CardHeader>
            <div className="flex items-center justify-between gap-4">
              <div>
                <CardTitle>{t("Duração de Jobs Operacionais")}</CardTitle>
                <p className="mt-1 text-sm text-slate-400">{t("Backups, restores e validações concluídos nas últimas 24h.")}</p>
              </div>
              <Timer className="h-5 w-5 text-primary-500" />
            </div>
          </CardHeader>
          <CardContent>
            {!jobDurationData.length ? <EmptyState title={t("Sem jobs recentes")} text={t("As durações aparecerão após backups, restores ou validações executarem.")} /> : (
              <div className="space-y-4">
                <div className="h-64">
                  <ResponsiveContainer width="100%" height="100%">
                    <BarChart data={jobDurationData} margin={{ left: -18, right: 8, top: 8 }}>
                      <CartesianGrid stroke="rgba(148,163,184,0.14)" vertical={false} />
                      <XAxis dataKey="name" stroke="#94a3b8" fontSize={12} />
                      <YAxis stroke="#94a3b8" fontSize={12} unit="s" />
                      <Tooltip cursor={{ fill: 'rgba(148,163,184,0.08)' }} contentStyle={{ background: '#0b1018', border: '1px solid rgba(148,163,184,0.22)', borderRadius: 12, color: '#e2e8f0' }} />
                      <Legend />
                      <Bar dataKey="averageDurationSeconds" name={t("Duração média")} fill="#34d399" radius={[6, 6, 0, 0]} />
                      <Bar dataKey="lastDurationSeconds" name={t("Última duração")} fill="#60a5fa" radius={[6, 6, 0, 0]} />
                    </BarChart>
                  </ResponsiveContainer>
                </div>
                <div className="grid gap-3 md:grid-cols-3">
                  {jobDurationData.map((item: DashboardJobMetric & { name: string }) => (
                     <div key={item.type} className="rounded-sm border border-white/10 bg-black/10 p-4">
                      <p className="text-sm font-semibold text-slate-100">{item.name}</p>
                      <p className="mt-2 text-xs text-slate-400">{t("Concluídos:")} <span className="text-primary-300">{item.completedCount}</span></p>
                      <p className="mt-1 text-xs text-slate-400">{t("Falhas:")} <span className="text-red-300">{item.failedCount}</span></p>
                      <p className="mt-1 text-xs text-slate-400">{t("Ativos:")} <span className="text-primary-300">{item.runningCount}</span></p>
                    </div>
                  ))}
                </div>
              </div>
            )}
          </CardContent>
        </Card>

        <Card>
          <CardHeader>
            <div className="flex items-center justify-between gap-4">
              <div>
                <CardTitle>{t("Falhas por Tipo")}</CardTitle>
                <p className="mt-1 text-sm text-slate-400">{t("Categorias normalizadas dos jobs com erro.")}</p>
              </div>
              <XCircle className="h-5 w-5 text-red-400" />
            </div>
          </CardHeader>
          <CardContent>
            {!failureBreakdown.length ? <EmptyState title={t("Sem falhas recentes")} text={t("Nenhum job falhou nas últimas 24h.")} /> : (
              <div className="space-y-4">
                 <div className="rounded-sm border border-red-400/20 bg-red-500/10 p-4">
                  <p className="text-xs uppercase tracking-[0.2em] text-red-200/70">{t("Total de falhas")}</p>
                  <p className="mt-2 text-3xl font-bold text-red-200">{totalFailures}</p>
                </div>
                <div className="space-y-2">
                  {failureBreakdown.map((item) => (
                     <div key={item.type} className="flex items-center justify-between gap-3 rounded-sm border border-white/10 bg-black/10 px-3 py-2">
                      <span className="text-sm text-slate-200">{item.type}</span>
                      <span className="rounded-full bg-red-500/15 px-2 py-0.5 text-xs font-semibold text-red-200">{item.count}</span>
                    </div>
                  ))}
                </div>
              </div>
            )}
          </CardContent>
        </Card>
      </div>

      {/* Novos Gráficos: Storage, Conexões, Backups */}
      <div className="grid gap-6 lg:grid-cols-3">
        <Card>
          <CardHeader>
            <CardTitle>{t("Storage Size (GB)")}</CardTitle>
          </CardHeader>
          <CardContent>
            <div className="h-56">
              <ResponsiveContainer width="100%" height="100%">
                <LineChart data={data?.storageHistory || []} margin={{ left: -28, right: 8, top: 8 }}>
                  <CartesianGrid stroke="rgba(148,163,184,0.14)" />
                  <XAxis dataKey="time" stroke="#94a3b8" fontSize={12} />
                  <YAxis stroke="#94a3b8" fontSize={12} />
                  <Tooltip contentStyle={{ background: '#0b1018', border: '1px solid rgba(148,163,184,0.22)', borderRadius: 12, color: '#e2e8f0' }} />
                   <Line type="monotone" dataKey="value" name="Storage (GB)" stroke="#37dcbc" strokeWidth={2} dot />
                </LineChart>
              </ResponsiveContainer>
            </div>
          </CardContent>
        </Card>

        <Card>
          <CardHeader>
            <CardTitle>{t("Conexões Ativas")}</CardTitle>
          </CardHeader>
          <CardContent>
            <div className="h-56">
              <ResponsiveContainer width="100%" height="100%">
                <LineChart data={data?.connectionHistory || []} margin={{ left: -28, right: 8, top: 8 }}>
                  <CartesianGrid stroke="rgba(148,163,184,0.14)" />
                  <XAxis dataKey="time" stroke="#94a3b8" fontSize={12} />
                  <YAxis stroke="#94a3b8" fontSize={12} />
                  <Tooltip contentStyle={{ background: '#0b1018', border: '1px solid rgba(148,163,184,0.22)', borderRadius: 12, color: '#e2e8f0' }} />
                   <Line type="monotone" dataKey="value" name={t("Conexões")} stroke="#b8ff29" strokeWidth={2} dot />
                </LineChart>
              </ResponsiveContainer>
            </div>
          </CardContent>
        </Card>

        <Card>
          <CardHeader>
            <CardTitle>{t("Backups Concluídos")}</CardTitle>
          </CardHeader>
          <CardContent>
            <div className="h-56">
              <ResponsiveContainer width="100%" height="100%">
                <BarChart data={data?.backupHistory || []} margin={{ left: -28, right: 8, top: 8 }}>
                  <CartesianGrid stroke="rgba(148,163,184,0.14)" vertical={false} />
                  <XAxis dataKey="time" stroke="#94a3b8" fontSize={12} />
                  <YAxis allowDecimals={false} stroke="#94a3b8" fontSize={12} />
                  <Tooltip cursor={{ fill: 'rgba(148,163,184,0.08)' }} contentStyle={{ background: '#0b1018', border: '1px solid rgba(148,163,184,0.22)', borderRadius: 12, color: '#e2e8f0' }} />
                  <Bar dataKey="value" name="Backups" fill="#34d399" radius={[4, 4, 0, 0]} />
                </BarChart>
              </ResponsiveContainer>
            </div>
          </CardContent>
        </Card>
      </div>

      <Card>
        <CardHeader><CardTitle>{t("Alertas Críticos")}</CardTitle></CardHeader>
          <CardContent>
            {!data?.criticalAlerts?.length ? <EmptyState title={t("Nenhum alerta crítico pendente")} text={t("Não há alertas críticos pendentes nos recursos acessíveis.")} /> : (
              <div className="grid gap-3 md:grid-cols-2 xl:grid-cols-3">
                {data.criticalAlerts.map((alert) => (
                   <div key={alert.id} className="rounded-sm border border-red-400/30 bg-red-500/10 p-4">
                    <p className="text-sm font-semibold text-red-200">{formatAlertType(alert.type)}</p>
                    <p className="mt-1 text-xs text-red-100/80">{formatAlertMessage(alert.type, alert.message)}</p>
                    <p className="mt-3 text-[11px] text-red-200/60">{formatDate(alert.createdAt)}</p>
                  </div>
                ))}
              </div>
            )}
          </CardContent>
        </Card>
    </div>
  );
}

function Metric({ icon: Icon, label, value, hint, tone = 'text-slate-50' }: { icon: LucideIcon; label: string; value: string | number; hint: string; tone?: string }) {
  return (
    <Card>
      <CardContent className="py-5">
        <div className="flex items-start justify-between gap-3">
          <div>
            <p className="ops-data text-[11px] uppercase tracking-[0.16em] text-slate-400">{label}</p>
            <p className={`ops-data mt-2 text-3xl font-bold ${tone}`}>{value}</p>
            <p className="mt-2 text-xs text-slate-500">{hint}</p>
          </div>
          <div className="rounded-sm border border-primary-500/40 bg-primary-500/10 p-2">
            <Icon className="h-5 w-5 text-primary-400" />
          </div>
        </div>
      </CardContent>
    </Card>
  );
}

function EmptyState({ title, text }: { title: string; text: string }) {
  return <div className="rounded-sm border border-dashed border-primary-500/25 bg-black/10 p-8 text-center"><p className="font-semibold text-slate-200">{title}</p><p className="mt-2 text-sm text-slate-500">{text}</p></div>;
}

function SkeletonList() {
  return <div className="space-y-2">{Array.from({ length: 4 }).map((_, index) => <div key={index} className="h-20 animate-pulse rounded-sm border border-primary-500/20 bg-primary-500/[0.04]" />)}</div>;
}
