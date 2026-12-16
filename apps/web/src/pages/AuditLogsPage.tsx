import { t } from '../lib/i18n';
import { useMemo, useState } from 'react';
import { useParams, Link } from 'react-router-dom';
import { useAuditLogs, useVerifyAuditLogs, type AuditLog, type VerifyAuditLogsResult } from '../hooks/useAuditLogs';
import { Card, CardContent, CardHeader, CardTitle } from '../components/ui/Card';
import { Button } from '../components/ui/Button';
import { Input } from '../components/ui/Input';
import { Select } from '../components/ui/Select';
import { formatDate } from '../lib/utils';
import {
  AlertTriangle,
  ArrowLeft,
  CheckCircle2,
  ChevronDown,
  Database,
  Download,
  FilterX,
  Search,
  ShieldCheck,
  User,
} from 'lucide-react';
import { cn } from '../lib/utils';
import { useToast } from '../contexts/ToastContext';
import { getApiErrorMessage } from '../lib/apiError';

const ACTION_META: Record<string, { label: string; description: string; color: string }> = {
  CREATE_DATABASE: { label: t("Banco criado"), description: t("Um banco foi cadastrado no projeto."), color: 'bg-primary-500/15 text-primary-400 border-primary-500/50' },
  DELETE_DATABASE: { label: t("Banco excluído"), description: t("Um banco foi removido do projeto."), color: 'bg-red-500/15 text-red-400 border-red-500/30' },
  CREATE_BACKUP: { label: t("Backup criado"), description: t("Um backup foi iniciado ou registrado."), color: 'bg-sky-500/15 text-sky-400 border-sky-500/30' },
  DELETE_BACKUP: { label: t("Backup excluído"), description: t("Um backup foi removido."), color: 'bg-red-500/15 text-red-400 border-red-500/30' },
  START_RESTORE: { label: t("Restore iniciado"), description: t("Um fluxo de restore foi iniciado."), color: 'bg-amber-500/15 text-amber-400 border-amber-500/30' },
  COMPLETE_RESTORE: { label: t("Restore concluído"), description: t("Um fluxo de restore terminou com sucesso."), color: 'bg-emerald-500/15 text-emerald-400 border-emerald-500/30' },
  FAIL_RESTORE: { label: t("Restore falhou"), description: t("Um fluxo de restore falhou."), color: 'bg-red-500/15 text-red-400 border-red-500/30' },
  LOGIN: { label: t("Login"), description: t("Um usuário entrou no sistema."), color: 'bg-slate-500/15 text-slate-400 border-slate-500/30' },
  LOGOUT: { label: t("Logout"), description: t("Um usuário saiu do sistema."), color: 'bg-slate-500/15 text-slate-400 border-slate-500/30' },
  REVOKE_SESSIONS: { label: t("Sessões revogadas"), description: t("Sessões de acesso foram invalidadas."), color: 'bg-orange-500/15 text-orange-400 border-orange-500/30' },
  UPDATE_SETTINGS: { label: t("Configurações alteradas"), description: t("Configurações operacionais foram atualizadas."), color: 'bg-accent-pink/15 text-accent-pink border-accent-pink/30' },
  SQL_QUERY: { label: t("SQL executado"), description: t("Uma consulta SQL foi executada pelo cliente."), color: 'bg-cyan-500/15 text-cyan-400 border-cyan-500/30' },
};

const ACTION_OPTIONS = [
  { value: '', label: t("Todas as ações") },
  ...Object.entries(ACTION_META).map(([value, { label }]) => ({ value, label })),
];

type Filters = {
  search: string;
  action: string;
  from: string;
  to: string;
};

function ActionBadge({ action }: { action: string }) {
  const meta = ACTION_META[action];
  return (
    <span className={cn(
      'inline-flex items-center rounded-full border px-2 py-0.5 text-xs font-medium',
      meta?.color ?? 'bg-white/5 text-slate-400 border-white/10'
    )}>
      {meta?.label ?? action}
    </span>
  );
}

function toApiDate(value: string) {
  return value ? new Date(value).toISOString() : '';
}

function setDateRange(range: '24h' | '7d' | '30d') {
  const now = new Date();
  const from = new Date(now);
  const days = range === '24h' ? 1 : range === '7d' ? 7 : 30;
  from.setDate(now.getDate() - days);

  return {
    from: from.toISOString().slice(0, 16),
    to: now.toISOString().slice(0, 16),
  };
}

function parseMetadata(metadata: AuditLog['metadata']) {
  if (!metadata) return null;
  if (typeof metadata === 'string') {
    try {
      return JSON.parse(metadata) as Record<string, unknown>;
    } catch {
      return { detalhe: metadata };
    }
  }

  return metadata;
}

function getActor(log: AuditLog) {
  if (log.userName || log.userEmail) {
    return [log.userName, log.userEmail].filter(Boolean).join(' · ');
  }

  if (log.userId) return t("Usuário autenticado");
  return 'Sistema';
}

function getTarget(log: AuditLog) {
  return log.entityLabel || log.databaseName || log.projectName || humanizeEntity(log.entityType);
}

function humanizeEntity(entityType: string) {
  const labels: Record<string, string> = {
    DatabaseInstance: t("Banco de dados"),
    Database: t("Banco de dados"),
    Backup: 'Backup',
    RestoreJob: 'Restore',
    Project: t("Projeto"),
    User: t("Usuário"),
    Settings: t("Configurações"),
  };

  return labels[entityType] ?? entityType;
}

function getEventSummary(log: AuditLog) {
  const meta = ACTION_META[log.action];
  const target = getTarget(log);

  if (target) return t("{{v0}} em {{v1}}", { v0: meta?.label ?? log.action, v1: target });
  return meta?.label ?? log.action;
}

export function AuditLogsPage() {
  const { id } = useParams<{ id: string }>();
  const [filters, setFilters] = useState<Filters>({ search: '', action: '', from: '', to: '' });
  const [expandedLogId, setExpandedLogId] = useState<string | null>(null);
  const [verificationResult, setVerificationResult] = useState<VerifyAuditLogsResult | null>(null);
  const { success, error: toastError } = useToast();

  const queryFilters = useMemo(() => {
    return Object.fromEntries(
      Object.entries({
        search: filters.search.trim(),
        action: filters.action,
        from: toApiDate(filters.from),
        to: toApiDate(filters.to),
      }).filter(([, value]) => value)
    );
  }, [filters]);

  const { data, isLoading } = useAuditLogs(id, queryFilters);
  const logs = data?.items ?? [];
  const totalCount = data?.totalCount ?? 0;
  const verifyMutation = useVerifyAuditLogs(id);
  const activeFilterCount = Object.values(filters).filter(Boolean).length;

  const handleVerifyLogs = async () => {
    try {
      const result = await verifyMutation.mutateAsync();
      setVerificationResult(result);
      success(t("Verificação concluída!"));
    } catch (err) {
      toastError(t("Erro ao verificar logs"), getApiErrorMessage(err));
    }
  };

  const exportToCSV = () => {
    if (!logs.length) return;

    const headers = ['Quando', t("Ação"), 'Resumo', t("Responsável"), t("Alvo"), t("Projeto"), 'IP', t("Metadados")];
    const rows = logs.map((log) => {
      const metadata = parseMetadata(log.metadata);
      return [
        log.createdAt,
        ACTION_META[log.action]?.label ?? log.action,
        getEventSummary(log),
        getActor(log),
        getTarget(log),
        log.projectName ?? '',
        log.ipAddress ?? '',
        metadata ? JSON.stringify(metadata).replace(/"/g, '""') : '',
      ];
    });

    const csv = [headers.join(','), ...rows.map((row) => row.map((cell) => `"${cell}"`).join(','))].join('\n');
    const url = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8;' }));
    const a = Object.assign(document.createElement('a'), {
      href: url,
      download: `auditoria-${new Date().toISOString()}.csv`,
      style: 'display:none',
    });
    document.body.appendChild(a);
    a.click();
    document.body.removeChild(a);
    URL.revokeObjectURL(url);
  };

  const applyRange = (range: '24h' | '7d' | '30d') => {
    setFilters((current) => ({ ...current, ...setDateRange(range) }));
  };

  const clearFilters = () => {
    setFilters({ search: '', action: '', from: '', to: '' });
  };

  return (
    <div className="space-y-6">
      <div className="flex flex-col gap-4 lg:flex-row lg:items-center lg:justify-between">
        <div className="flex items-center gap-4">
          <Link to={`/projects/${id}`}>
            <Button variant="ghost" className="px-2"><ArrowLeft className="h-4 w-4" /></Button>
          </Link>
          <div>
            <h2 className="text-2xl font-bold text-slate-50">{t("Trilha de auditoria")}</h2>
            <p className="text-sm text-slate-500">{t("Entenda quem fez o quê, em qual banco/projeto e quando. Sem precisar procurar IDs internos.")}</p>
          </div>
        </div>
        <div className="flex flex-wrap items-center gap-3">
          <Button
            variant="secondary"
            onClick={handleVerifyLogs}
            disabled={isLoading || verifyMutation.isPending}
            className="gap-2 border border-primary-500/30 text-primary-400 hover:bg-primary-500/10"
          >
            <ShieldCheck className={cn('h-4 w-4', verifyMutation.isPending && 'animate-pulse')} />
            {verifyMutation.isPending ? t("Verificando...") : t("Validar cadeia")}
          </Button>
          <Button variant="secondary" onClick={exportToCSV} disabled={!logs.length || isLoading} className="gap-2">
            <Download className="h-4 w-4" />{t("Exportar")}</Button>
        </div>
      </div>

      <div className="grid gap-3 md:grid-cols-3">
        <Card className="border-white/5 bg-white/2">
          <CardContent className="p-4">
            <p className="text-xs uppercase tracking-widest text-slate-500">{t("Eventos encontrados")}</p>
            <p className="mt-2 text-2xl font-bold text-slate-50">{totalCount}</p>
          </CardContent>
        </Card>
        <Card className="border-white/5 bg-white/2">
          <CardContent className="p-4">
            <p className="text-xs uppercase tracking-widest text-slate-500">{t("Escopo")}</p>
            <p className="mt-2 text-sm font-semibold text-slate-200">{t("Projeto atual")}</p>
            <p className="text-xs text-slate-500">{t("Eventos e ações vinculados a este projeto.")}</p>
          </CardContent>
        </Card>
        <Card className="border-white/5 bg-white/2">
          <CardContent className="p-4">
            <p className="text-xs uppercase tracking-widest text-slate-500">{t("Integridade")}</p>
            <p className={cn('mt-2 text-sm font-semibold', verificationResult?.success === false ? 'text-red-400' : 'text-emerald-400')}>
              {verificationResult ? (verificationResult.success ? t("Cadeia válida") : t("Atenção necessária")) : t("Pronta para validação")}
            </p>
            <p className="text-xs text-slate-500">{t("Validação criptográfica dos eventos assinados.")}</p>
          </CardContent>
        </Card>
      </div>

      {verifyMutation.isPending && (
        <div className="flex items-start gap-3 rounded-xl border border-primary-500/20 bg-primary-500/5 p-4 animate-pulse">
          <div className="mt-0.5 h-5 w-5 animate-spin rounded-full border-2 border-transparent border-t-primary-400" />
          <div>
            <h4 className="text-sm font-semibold text-primary-400">{t("Verificando cadeia de custódia...")}</h4>
            <p className="mt-1 text-xs text-slate-400">{t("Recalculando hashes SHA-256 e conferindo a sequência dos eventos assinados.")}</p>
          </div>
        </div>
      )}

      {!verifyMutation.isPending && verificationResult && (
        <div className={cn(
          'flex items-start gap-3 rounded-xl border p-4 transition-all duration-300 animate-in fade-in slide-in-from-top-4',
          verificationResult.success
            ? 'border-emerald-500/30 bg-emerald-500/5 text-emerald-400'
            : 'border-red-500/30 bg-red-500/5 text-red-400'
        )}>
          {verificationResult.success ? <CheckCircle2 className="mt-0.5 h-5 w-5 shrink-0" /> : <AlertTriangle className="mt-0.5 h-5 w-5 shrink-0" />}
          <div className="min-w-0 flex-1">
            <h4 className="text-sm font-semibold">
              {verificationResult.success ? t("Auditoria íntegra") : t("Possível violação na auditoria")}
            </h4>
            <p className="mt-1 text-xs text-slate-300">{verificationResult.message}</p>
            {verificationResult.reason && (
              <div className="mt-2 overflow-x-auto rounded-lg border border-white/5 bg-black/40 p-2 font-mono text-xs text-slate-400">
                {verificationResult.reason}
              </div>
            )}
          </div>
          <Button variant="ghost" size="sm" onClick={() => setVerificationResult(null)} className="-mr-2 -mt-1 text-slate-400 hover:text-slate-200">{t("Fechar")}</Button>
        </div>
      )}

      <Card>
        <CardHeader>
          <div className="flex flex-col gap-1 sm:flex-row sm:items-center sm:justify-between">
            <CardTitle>{t("Encontrar eventos")}</CardTitle>
            {activeFilterCount > 0 && <span className="text-xs text-slate-500">{activeFilterCount} {t("filtro(s) ativo(s)")}</span>}
          </div>
        </CardHeader>
        <CardContent className="space-y-4">
          <div className="grid gap-4 lg:grid-cols-[1fr_220px]">
            <div className="relative">
              <Search className="pointer-events-none absolute left-3 top-9 h-4 w-4 text-slate-500" />
              <Input
                label={t("Buscar por nome, e-mail, banco, host, IP, ação ou detalhe")}
                placeholder={t("Ex.: maria@empresa.com, postgres-prod, restore, 10.0.0.5")}
                value={filters.search}
                onChange={(e) => setFilters({ ...filters, search: e.target.value })}
                className="pl-9"
                showOptionalLabel={false}
              />
            </div>
            <Select
              label={t("Tipo de evento")}
              value={filters.action}
              onChange={(e) => setFilters({ ...filters, action: e.target.value })}
              options={ACTION_OPTIONS}
              showOptionalLabel={false}
            />
          </div>

          <div className="grid gap-4 md:grid-cols-[1fr_1fr_auto]">
            <Input label={t("De")} type="datetime-local" value={filters.from} onChange={(e) => setFilters({ ...filters, from: e.target.value })} />
            <Input label={t("Até")} type="datetime-local" value={filters.to} onChange={(e) => setFilters({ ...filters, to: e.target.value })} />
            <div className="flex items-end gap-2">
              <Button type="button" variant="secondary" size="sm" onClick={() => applyRange('24h')}>24h</Button>
              <Button type="button" variant="secondary" size="sm" onClick={() => applyRange('7d')}>7d</Button>
              <Button type="button" variant="secondary" size="sm" onClick={() => applyRange('30d')}>30d</Button>
              <Button type="button" variant="ghost" size="sm" onClick={clearFilters} disabled={activeFilterCount === 0} className="gap-1">
                <FilterX className="h-3.5 w-3.5" />{t("Limpar")}</Button>
            </div>
          </div>
        </CardContent>
      </Card>

      <Card>
        <CardHeader>
          <div className="flex items-center justify-between">
            <CardTitle>{t("Linha do tempo")}</CardTitle>
            {totalCount > 0 && <span className="font-mono text-xs text-slate-500">{totalCount} {t("eventos")}</span>}
          </div>
        </CardHeader>
        <CardContent>
          {isLoading ? (
            <div className="flex items-center justify-center gap-3 py-8 text-slate-500">
              <div className="h-5 w-5 animate-spin rounded-full border-2 border-transparent border-t-primary-500" />{t("Carregando auditoria...")}</div>
          ) : !logs.length ? (
            <div className="space-y-2 py-12 text-center">
              <p className="text-sm text-slate-400">{t("Nenhum evento encontrado.")}</p>
              <p className="text-xs text-slate-600">{t("Busque por nome, banco, e-mail, ação ou ajuste o período.")}</p>
            </div>
          ) : (
            <div className="space-y-3">
              {logs.map((log) => {
                const metadata = parseMetadata(log.metadata);
                const isExpanded = expandedLogId === log.id;

                return (
                  <div key={log.id} className="relative pl-5">
                    <div className="absolute left-0 top-4 h-full w-px bg-white/10" />
                    <div className="absolute -left-0.75 top-4 h-2 w-2 rounded-full bg-primary-400 shadow-[0_0_12px_rgba(44,0,250,0.8)]" />
                    <button
                      type="button"
                      className="w-full rounded-xl border border-white/5 bg-white/2 px-4 py-3 text-left transition-colors hover:bg-white/4"
                      onClick={() => setExpandedLogId(isExpanded ? null : log.id)}
                    >
                      <div className="flex flex-col gap-3 lg:flex-row lg:items-center lg:justify-between">
                        <div className="min-w-0 flex-1 space-y-2">
                          <div className="flex flex-wrap items-center gap-2">
                            <ActionBadge action={log.action} />
                            <span className="text-xs text-slate-500">{formatDate(log.createdAt)}</span>
                          </div>
                          <div>
                            <p className="truncate text-sm font-medium text-slate-200">{getEventSummary(log)}</p>
                            <p className="mt-1 text-xs text-slate-500">{ACTION_META[log.action]?.description ?? humanizeEntity(log.entityType)}</p>
                          </div>
                        </div>
                        <div className="grid gap-2 text-xs text-slate-400 sm:grid-cols-2 lg:w-105">
                          <div className="flex min-w-0 items-center gap-2 rounded-lg bg-black/20 px-3 py-2">
                            <User className="h-3.5 w-3.5 shrink-0 text-slate-500" />
                            <span className="truncate">{getActor(log)}</span>
                          </div>
                          <div className="flex min-w-0 items-center gap-2 rounded-lg bg-black/20 px-3 py-2">
                            <Database className="h-3.5 w-3.5 shrink-0 text-slate-500" />
                            <span className="truncate">{getTarget(log)}</span>
                          </div>
                        </div>
                        <ChevronDown className={cn('h-4 w-4 shrink-0 text-slate-500 transition-transform', isExpanded && 'rotate-180')} />
                      </div>
                    </button>

                    {isExpanded && (
                      <div className="mx-2 rounded-b-xl border border-t-0 border-white/5 bg-slate-950/80 p-4">
                        <div className="grid gap-3 text-xs md:grid-cols-2 lg:grid-cols-4">
                          <Detail label={t("Responsável")} value={getActor(log)} />
                          <Detail label={t("Alvo")} value={getTarget(log)} />
                          <Detail label={t("Projeto")} value={log.projectName ?? t("Projeto atual")} />
                          <Detail label="IP" value={log.ipAddress ?? t("Não informado")} />
                        </div>

                        <div className="mt-4 grid gap-4 lg:grid-cols-2">
                          <div>
                            <h4 className="mb-2 text-xs font-semibold uppercase tracking-widest text-slate-400">{t("Metadados")}</h4>
                            <pre className="custom-scrollbar max-h-72 overflow-auto rounded-lg border border-white/5 bg-black/30 p-3 font-mono text-xs text-slate-300">
                              {metadata ? JSON.stringify(metadata, null, 2) : t("Sem metadados adicionais.")}
                            </pre>
                          </div>
                          <div>
                            <h4 className="mb-2 text-xs font-semibold uppercase tracking-widest text-slate-400">{t("Referências técnicas")}</h4>
                            <div className="space-y-2 rounded-lg border border-white/5 bg-black/30 p-3 font-mono text-xs text-slate-500">
                              <p>{t("Evento:")} {log.id}</p>
                              <p>{t("Entidade:")} {humanizeEntity(log.entityType)}</p>
                              {log.entityId && <p>{t("Referência:")} {log.entityId}</p>}
                              {log.userId && <p>{t("Usuário:")} {log.userId}</p>}
                              {log.projectId && <p>{t("Projeto:")} {log.projectId}</p>}
                            </div>
                          </div>
                        </div>
                      </div>
                    )}
                  </div>
                );
              })}
            </div>
          )}
        </CardContent>
      </Card>
    </div>
  );
}

function Detail({ label, value }: { label: string; value: string }) {
  return (
    <div className="rounded-lg border border-white/5 bg-white/2 p-3">
      <p className="text-[10px] uppercase tracking-widest text-slate-500">{label}</p>
      <p className="mt-1 truncate text-slate-300">{value}</p>
    </div>
  );
}
