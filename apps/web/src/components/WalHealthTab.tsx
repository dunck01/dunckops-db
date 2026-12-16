import { t, locale } from '../lib/i18n';
import { useDatabaseMetrics } from "../hooks/useOperational";
import { usePitrStatus, useReplicationHealth } from "../hooks/useBackups";
import { Card, CardContent, CardHeader, CardTitle } from "./ui/Card";
import {
  ResponsiveContainer,
  AreaChart,
  Area,
  BarChart,
  Bar,
  XAxis,
  YAxis,
  CartesianGrid,
  Tooltip,
  Legend
} from "recharts";
import {
  ShieldCheck,
  AlertTriangle,
  Clock,
  HardDrive,
  RefreshCw
} from "lucide-react";
import { getEngineLogTerm } from "../lib/utils";

interface WalHealthTabProps {
  databaseId: string;
  engine?: string | number | null;
}

export function WalHealthTab({ databaseId, engine }: WalHealthTabProps) {
  const logTerm = getEngineLogTerm(engine);
  const { data, isLoading, isError, refetch, isRefetching } = useDatabaseMetrics(databaseId);
  const {
    data: pitr,
    isLoading: isPitrLoading,
    isError: isPitrError,
    isRefetching: isPitrRefetching,
    refetch: refetchPitr,
  } = usePitrStatus(databaseId);
  const {
    data: replication,
    isRefetching: isReplicationRefetching,
    refetch: refetchReplication,
  } = useReplicationHealth(databaseId);

  const refreshHealth = () => {
    void Promise.all([refetch(), refetchPitr(), refetchReplication()]);
  };

  if (isLoading || isPitrLoading) {
    return (
      <div className="flex flex-col items-center justify-center py-20 space-y-4">
        <RefreshCw className="h-8 w-8 animate-spin text-primary-400" />
        <p className="text-sm text-slate-400">{t("Carregando análise de saúde do {{v0}}...", { v0: logTerm })}</p>
      </div>
    );
  }

  if (isError || isPitrError || !data || !pitr) {
    return (
      <div className="flex flex-col items-center justify-center py-20 text-center space-y-4">
        <AlertTriangle className="h-12 w-12 text-red-500" />
        <h3 className="text-lg font-semibold text-slate-200">{t("Falha ao carregar dados do {{v0}}", { v0: logTerm })}</h3>
        <p className="text-sm text-slate-400 max-w-md">{t("Ocorreu um erro ao carregar as métricas ou o status PITR do banco de dados.")}</p>
        <button onClick={refreshHealth} className="px-4 py-2 bg-primary-600 hover:bg-primary-500 text-white rounded-lg text-sm font-semibold transition-colors">{t("Tentar Novamente")}</button>
      </div>
    );
  }

  const latest = data.latestSnapshot;
  const history = [...data.history].reverse();

  const healthPresentation = {
    Healthy: {
      status: "healthy" as const,
      text: t("Recuperabilidade Saudável"),
      description: t("A cadeia de {{v0}}, o RPO e a validação de restore possuem evidências recentes.", { v0: logTerm }),
      color: "text-emerald-400 border-emerald-500/20 bg-emerald-500/5",
    },
    Degraded: {
      status: "warning" as const,
      text: t("Recuperabilidade Degradada"),
      description: pitr.healthReasons.join(" ") || pitr.message,
      color: "text-amber-400 border-amber-500/20 bg-amber-500/5",
    },
    Unknown: {
      status: "warning" as const,
      text: t("Saúde Não Confirmada"),
      description: pitr.healthReasons.join(" ") || t("Não há telemetria suficiente para confirmar a recuperabilidade."),
      color: "text-slate-300 border-slate-500/30 bg-slate-500/5",
    },
    Compromised: {
      status: "critical" as const,
      text: t("PITR Comprometido"),
      description: pitr.healthReasons.join(" ") || pitr.message,
      color: "text-rose-400 border-rose-500/20 bg-rose-500/5",
    },
    Disabled: {
      status: "warning" as const,
      text: t("PITR Desabilitado"),
      description: t("A política PITR está desabilitada para este banco."),
      color: "text-slate-300 border-slate-500/30 bg-slate-500/5",
    },
  }[pitr.healthState];

  const { status, text: statusText, description: statusDesc, color: statusColor } = healthPresentation;

  const chartData = history.map(point => ({
    time: new Date(point.collectedAt).toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit' }),
    'Arquivos (WALs)': point.archivedWalCount,
    'Tamanho (MB)': Math.round((point.archivedWalBytes / (1024 * 1024)) * 100) / 100,
    'Falhas': point.failedWalCount,
  }));

  const timeAgoString = (dateStr: string | null | undefined) => {
    if (!dateStr) return t("Nenhum arquivamento registrado");
    const diffMs = new Date().getTime() - new Date(dateStr).getTime();
    const diffMins = Math.floor(diffMs / 60000);
    if (diffMins < 1) return t("Agora mesmo");
    if (diffMins < 60) return t("Há {{v0}} minutos", { v0: diffMins });
    const diffHours = Math.floor(diffMins / 60);
    if (diffHours < 24) return t("Há {{v0}} horas", { v0: diffHours });
    return new Date(dateStr).toLocaleString(locale);
  };

  const formatDuration = (seconds: number | null) => {
    if (seconds === null) return "Inconclusivo";
    if (seconds < 60) return `${seconds}s`;
    if (seconds < 3600) return `${Math.floor(seconds / 60)}min`;
    return `${Math.floor(seconds / 3600)}h ${Math.floor((seconds % 3600) / 60)}min`;
  };

  return (
    <div className="space-y-6 mt-6">
      <div className={`flex flex-col md:flex-row items-start md:items-center justify-between p-6 rounded-2xl border ${statusColor} gap-4`}>
        <div className="flex items-center gap-4">
          <div className="p-3 bg-white/5 rounded-xl border border-white/10">
            {status === "healthy" ? (
              <ShieldCheck className="h-8 w-8 text-emerald-400" />
            ) : (
              <AlertTriangle className={`h-8 w-8 ${status === "critical" ? "text-rose-400" : "text-amber-400"}`} />
            )}
          </div>
          <div>
            <h3 className="text-lg font-bold">{statusText}</h3>
            <p className="text-xs text-slate-300 mt-1 max-w-2xl">{statusDesc}</p>
          </div>
        </div>
        <button
          onClick={refreshHealth}
          disabled={isRefetching || isPitrRefetching || isReplicationRefetching}
          className="flex items-center gap-1.5 px-4 py-2 bg-white/5 hover:bg-white/10 border border-white/10 rounded-xl text-xs font-semibold transition-all disabled:opacity-50"
        >
          <RefreshCw className={`h-3.5 w-3.5 ${isRefetching || isPitrRefetching || isReplicationRefetching ? 'animate-spin' : ''}`} />{t("Atualizar Saúde")}</button>
      </div>

      {replication && (
        <Card className={replication.state === 'critical'
          ? 'border-rose-500/30 bg-rose-500/5'
          : replication.state === 'healthy'
            ? 'border-emerald-500/30 bg-emerald-500/5'
            : 'border-amber-400/30 bg-amber-500/5'}>
          <CardHeader>
            <CardTitle className="flex items-center justify-between gap-3 text-sm">
              <span>{t("Proteção por réplica externa")}</span>
              <span className={replication.state === 'healthy' ? 'text-emerald-300' : replication.state === 'critical' ? 'text-rose-300' : 'text-amber-200'}>
                {replication.state === 'healthy' ? t("Protegida") : replication.state === 'critical' ? t("Ação necessária") : replication.state === 'not_configured' ? t("Não configurada") : t("Aguardando cópia")}
              </span>
            </CardTitle>
          </CardHeader>
          <CardContent>
            {!replication.configured ? (
              <p className="text-sm leading-relaxed text-amber-100/80">{t("Este banco não possui uma réplica externa. Os restores usam apenas o storage primário configurado.")}</p>
            ) : (
              <div className="space-y-3">
                <p className="text-sm text-slate-300">{replication.primaryStorageName} {t("é usado primeiro no restore. Se ele falhar, o DunckOps usa")} {replication.replicaStorageName || t("o storage secundário")} {t("após validar os artefatos.")}</p>
                <div className="grid gap-3 sm:grid-cols-3">
                  <div><p className="text-xs text-slate-400">{t("Última cópia confirmada")}</p><p className="mt-1 text-sm font-semibold text-slate-100">{timeAgoString(replication.lastReplicaVerifiedAt)}</p></div>
                  <div><p className="text-xs text-slate-400">{t("Atraso da proteção externa")}</p><p className="mt-1 text-sm font-semibold text-slate-100">{formatDuration(replication.lagSeconds)}</p></div>
                  <div><p className="text-xs text-slate-400">{t("Artefatos")}</p><p className="mt-1 text-sm font-semibold text-slate-100">{replication.pendingArtifactCount} {t("pendente(s) ·")} {replication.failedArtifactCount} {t("falha(s)")}</p></div>
                </div>
                {replication.latestError && <p className="rounded-lg border border-rose-400/25 bg-rose-500/10 px-3 py-2 text-xs text-rose-100">{t("Último erro:")} {replication.latestError}</p>}
              </div>
            )}
          </CardContent>
        </Card>
      )}

      <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-4 gap-6">
        <Card>
          <CardContent className="pt-6">
            <div className="flex items-center justify-between">
              <span className="text-xs font-semibold text-slate-400 uppercase tracking-wider">{t("Último Arquivamento")}</span>
              <Clock className="h-4 w-4 text-slate-400" />
            </div>
            <div className="mt-3">
              <p className="text-sm font-bold text-slate-100">{timeAgoString(latest?.lastArchivedAt)}</p>
              <p className="text-[10px] text-slate-500 mt-1">{t("Data:")} {latest?.lastArchivedAt ? new Date(latest.lastArchivedAt).toLocaleString(locale) : 'N/A'}</p>
            </div>
          </CardContent>
        </Card>

        <Card>
          <CardContent className="pt-6">
            <div className="flex items-center justify-between">
              <span className="text-xs font-semibold text-slate-400 uppercase tracking-wider">{t("RPO Observado / Alvo")}</span>
              <Clock className="h-4 w-4 text-slate-400" />
            </div>
            <div className="mt-3">
              <p className="text-2xl font-bold text-slate-100">{formatDuration(pitr.rpoObservedSeconds)} / {formatDuration(pitr.rpoTargetSeconds)}</p>
              <p className="text-[10px] text-slate-500 mt-1">
                {pitr.rpoCompliant === true ? t("Dentro do objetivo") : pitr.rpoCompliant === false ? t("Fora do objetivo com falha ativa") : t("Sem evidência suficiente para concluir")}
              </p>
            </div>
          </CardContent>
        </Card>

        <Card>
          <CardContent className="pt-6">
            <div className="flex items-center justify-between">
              <span className="text-xs font-semibold text-slate-400 uppercase tracking-wider">{t("Último Restore Drill")}</span>
              <ShieldCheck className="h-4 w-4 text-slate-400" />
            </div>
            <div className="mt-3">
              <p className="text-sm font-bold text-slate-100">{timeAgoString(pitr.lastValidatedAt)}</p>
              <p className="text-[10px] text-slate-500 mt-1">Status: {pitr.lastValidationStatus ?? t("Não executado")} · RTO: {formatDuration(pitr.lastValidationRtoSeconds)}</p>
            </div>
          </CardContent>
        </Card>

        <Card>
          <CardContent className="pt-6">
            <div className="flex items-center justify-between">
              <span className="text-xs font-semibold text-slate-400 uppercase tracking-wider">{t("Evidências Recentes")}</span>
              <HardDrive className={`h-4 w-4 ${pitr.failedWalDelta > 0 || pitr.gapCount > 0 ? "text-rose-400" : "text-slate-400"}`} />
            </div>
            <div className="mt-3">
              <p className={`text-2xl font-bold ${pitr.gapCount > 0 ? "text-rose-400" : "text-slate-100"}`}>{pitr.confirmedWalCount} {t("confirmados")}</p>
              <p className="text-[10px] text-slate-500 mt-1">Checksum: {timeAgoString(pitr.lastChecksumVerifiedAt)} {t("· Réplica:")} {timeAgoString(pitr.lastReplicaVerifiedAt)}</p>
            </div>
          </CardContent>
        </Card>
      </div>

      <div className="grid grid-cols-1 lg:grid-cols-2 gap-6">
        <Card>
          <CardHeader>
            <CardTitle className="text-sm font-semibold text-slate-200">{t("Crescimento de Armazenamento de {{v0}}", { v0: logTerm })}</CardTitle>
          </CardHeader>
          <CardContent className="h-72 pt-4">
            <ResponsiveContainer width="100%" height="100%">
              <AreaChart data={chartData}>
                <defs>
                  <linearGradient id="walBytesColor" x1="0" y1="0" x2="0" y2="1">
                    <stop offset="5%" stopColor="#38bdf8" stopOpacity={0.2}/>
                    <stop offset="95%" stopColor="#38bdf8" stopOpacity={0}/>
                  </linearGradient>
                </defs>
                <CartesianGrid stroke="rgba(148,163,184,0.1)" vertical={false} />
                <XAxis dataKey="time" stroke="#94a3b8" tick={{ fontSize: 10 }} />
                <YAxis stroke="#94a3b8" tick={{ fontSize: 10 }} label={{ value: t("Tamanho (MB)"), angle: -90, position: 'insideLeft', fontSize: 10, fill: '#38bdf8' }} />
                <Tooltip contentStyle={{ background: '#090d16', border: '1px solid rgba(255,255,255,0.1)', borderRadius: 12, color: '#e2e8f0', fontSize: 11 }} />
                <Legend />
                <Area type="monotone" dataKey="Tamanho (MB)" stroke="#38bdf8" strokeWidth={2} fillOpacity={1} fill="url(#walBytesColor)" name={t("Volume de Logs (MB)")} />
              </AreaChart>
            </ResponsiveContainer>
          </CardContent>
        </Card>

        <Card>
          <CardHeader>
            <CardTitle className="text-sm font-semibold text-slate-200">{t("Segmentos & Histórico de Erros")}</CardTitle>
          </CardHeader>
          <CardContent className="h-72 pt-4">
            <ResponsiveContainer width="100%" height="100%">
              <BarChart data={chartData}>
                <CartesianGrid stroke="rgba(148,163,184,0.1)" vertical={false} />
                <XAxis dataKey="time" stroke="#94a3b8" tick={{ fontSize: 10 }} />
                <YAxis yAxisId="left" stroke="#94a3b8" tick={{ fontSize: 10 }} label={{ value: t("Segmentos Arquivados"), angle: -90, position: 'insideLeft', fontSize: 10, fill: '#818cf8' }} />
                <YAxis yAxisId="right" orientation="right" stroke="#94a3b8" tick={{ fontSize: 10 }} label={{ value: t("Falhas"), angle: 90, position: 'insideRight', fontSize: 10, fill: '#f43f5e' }} />
                <Tooltip contentStyle={{ background: '#090d16', border: '1px solid rgba(255,255,255,0.1)', borderRadius: 12, color: '#e2e8f0', fontSize: 11 }} />
                <Legend />
                <Bar yAxisId="left" dataKey="Arquivos (WALs)" fill="#818cf8" radius={[4, 4, 0, 0]} name={t("{{v0}} com Sucesso", { v0: logTerm })} />
                <Bar yAxisId="right" dataKey="Falhas" fill="#f43f5e" radius={[4, 4, 0, 0]} name={t("Falhas Detectadas")} />
              </BarChart>
            </ResponsiveContainer>
          </CardContent>
        </Card>
      </div>
    </div>
  );
}
