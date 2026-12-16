import { formatJobType } from '../lib/jobLabels';
import { t } from '../lib/i18n';
import { useState, useMemo } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { Activity, ArrowRight, Clock, RotateCcw, AlertTriangle } from 'lucide-react';
import { Card, CardContent, CardHeader, CardTitle } from '../components/ui/Card';
import { Select } from '../components/ui/Select';
import { Button } from '../components/ui/Button';
import { StatusBadge } from '../components/ui/StatusBadge';
import { useJobs, useReprocessJobsBulk } from '../hooks/useOperational';
import { formatDate } from '../lib/utils';
import { useToast } from '../contexts/ToastContext';
import { getApiErrorMessage } from '../lib/apiError';
import { useConfirmDialog } from '../components/ui/ConfirmDialog';

const typeOptions = [
  { value: 'all', label: t("Todos os tipos") },
  { value: 'backup', label: 'Backups' },
  { value: 'restore', label: t("Restores") },
  { value: 'validation_restore', label: t("Validações de restore") },
  { value: 'httpwebhook', label: 'Webhooks' },
  { value: 'customscript', label: t("Scripts Personalizados") },
];

const statusOptions = [
  { value: 'all', label: t("Todos os status") },
  { value: 'pending', label: t("Pendentes") },
  { value: 'running', label: t("Em execução") },
  { value: 'pauserequested', label: t("Pausando") },
  { value: 'paused', label: t("Pausados") },
  { value: 'cancellationrequested', label: t("Cancelando") },
  { value: 'cancelled', label: t("Cancelados") },
  { value: 'completed', label: t("Concluídos") },
  { value: 'failed', label: t("Falhos") },
  { value: 'deadletter', label: t("Fila DLQ (Mortos)") },
];

const optionValues = (options: Array<{ value: string }>) => new Set(options.map((option) => option.value));
const typeValues = optionValues(typeOptions);
const statusValues = optionValues(statusOptions);

export function JobsPage() {
  const [searchParams, setSearchParams] = useSearchParams();
  const rawType = searchParams.get('type') || 'all';
  const rawStatus = searchParams.get('status') || 'all';
  const type = typeValues.has(rawType) ? rawType : 'all';
  const status = statusValues.has(rawStatus) ? rawStatus : 'all';
  const filters = {
    ...(type !== 'all' ? { type } : {}),
    ...(status !== 'all' ? { status } : {}),
  };
  const { data, isError, isLoading } = useJobs(filters);
  const jobs = data?.jobs || [];

  const [selectedJobIds, setSelectedJobIds] = useState<string[]>([]);
  const reprocessBulkMutation = useReprocessJobsBulk();
  const [isBulkMutating, setIsBulkMutating] = useState(false);
  const { success, error: toastError } = useToast();
  const { confirm, dialog } = useConfirmDialog();

  const updateFilter = (key: 'type' | 'status', value: string) => {
    const next = new URLSearchParams(searchParams);
    if (value === 'all') next.delete(key);
    else next.set(key, value);
    setSearchParams(next, { replace: true });
    setSelectedJobIds([]); // Reset selection when filtering
  };

  const activeJobs = jobs.filter((item) =>
    ['pending', 'running', 'pauserequested', 'cancellationrequested'].includes(item.job.status)).length;
  const failedJobs = jobs.filter((item) => item.job.status === 'failed' || item.job.status === 'deadletter').length;

  const reprocessableJobs = jobs.filter((item) => item.job.status === 'failed' || item.job.status === 'deadletter');
  const deadLetterJobs = jobs.filter((item) => item.job.status === 'deadletter');
  const hasDeadLetter = deadLetterJobs.length > 0;

  const visibleReprocessableIds = useMemo(
    () => new Set(reprocessableJobs.map((item) => item.job.id)),
    [reprocessableJobs]
  );

  const actionableSelectedIds = useMemo(
    () => selectedJobIds.filter((id) => visibleReprocessableIds.has(id)),
    [selectedJobIds, visibleReprocessableIds]
  );

  const handleSelectAll = (event: React.ChangeEvent<HTMLInputElement>) => {
    if (event.target.checked) {
      setSelectedJobIds(reprocessableJobs.map((item) => item.job.id));
    } else {
      setSelectedJobIds([]);
    }
  };

  const handleSelectJob = (id: string) => {
    setSelectedJobIds((prev) =>
      prev.includes(id) ? prev.filter((x) => x !== id) : [...prev, id]
    );
  };

  const handleReprocessSelected = async () => {
    if (actionableSelectedIds.length === 0) return;
    const ok = await confirm({
      title: t("Reprocessar jobs selecionados?"),
      description: t("Serão reprocessados {{v0}} jobs falhos ou em DLQ.", { v0: actionableSelectedIds.length }),
      variant: 'warning',
    });
    if (!ok) return;
    setIsBulkMutating(true);
    try {
      await reprocessBulkMutation.mutateAsync(actionableSelectedIds);
      success(t("Jobs reenfileirados!"), t("{{v0}} jobs enviados para reprocessamento.", { v0: actionableSelectedIds.length }));
      setSelectedJobIds([]);
    } catch (err) {
      toastError(t("Erro ao reprocessar jobs"), getApiErrorMessage(err));
    } finally {
      setIsBulkMutating(false);
    }
  };

  const handleReprocessAllDeadLetter = async () => {
    if (deadLetterJobs.length === 0) return;
    const ok = await confirm({
      title: t("Reprocessar toda a DLQ?"),
      description: t("Serão reprocessados {{v0}} jobs da fila DLQ.", { v0: deadLetterJobs.length }),
      variant: 'warning',
    });
    if (!ok) return;
    setIsBulkMutating(true);
    try {
      const ids = deadLetterJobs.map((item) => item.job.id);
      await reprocessBulkMutation.mutateAsync(ids);
      success(t("DLQ reenfileirada!"), t("{{v0}} jobs enviados para reprocessamento.", { v0: ids.length }));
      setSelectedJobIds([]);
    } catch (err) {
      toastError(t("Erro ao reprocessar DLQ"), getApiErrorMessage(err));
    } finally {
      setIsBulkMutating(false);
    }
  };

  return (
    <div className="space-y-6">
      {dialog}
      {/* Top Banner Header */}
      <div className="flex flex-col gap-4 lg:flex-row lg:items-end lg:justify-between">
        <div>
          <h1 className="mt-2 text-3xl font-bold text-primary-400">Jobs</h1>
          <p className="mt-2 max-w-2xl text-sm text-slate-300">{t("Acompanhe backups, restores e validações em uma fila única, com status e contexto operacional.")}</p>
        </div>
        <div className="grid gap-3 sm:grid-cols-2">
          <SummaryCard label={t("Ativos")} value={activeJobs} icon={Activity} />
          <SummaryCard label={t("Falhos / Mortos")} value={failedJobs} icon={Clock} tone="danger" />
        </div>
      </div>

      {/* DeadLetter Warning Action Center Banner */}
      {hasDeadLetter && (
        <div className="rounded-2xl border border-red-500/30 bg-red-500/10 p-4 md:p-5 flex flex-col md:flex-row md:items-center md:justify-between gap-4 shadow-xl shadow-red-950/20">
          <div className="flex items-start gap-3">
            <AlertTriangle className="h-5 w-5 text-red-400 shrink-0 mt-0.5" />
            <div>
              <p className="font-semibold text-red-200 text-sm">{t("Atenção: Execuções retidas na Fila de Erros Críticos (DLQ)")}</p>
              <p className="text-xs text-red-300/80 mt-1 leading-relaxed">{t("Detectamos")} {deadLetterJobs.length} {t("execuções no estado de falha permanente (`DeadLetter`). Você pode reenfileirar todas elas para retentativa imediata.")}</p>
            </div>
          </div>
          <Button
            type="button"
            variant="danger"
            size="sm"
            onClick={handleReprocessAllDeadLetter}
            disabled={isBulkMutating}
            className="gap-1.5 self-start md:self-auto border border-red-500/50 hover:bg-red-500/20 whitespace-nowrap"
          >
            <RotateCcw className="h-3.5 w-3.5" />{t("Reprocessar Todas (")}{deadLetterJobs.length})
          </Button>
        </div>
      )}

      {/* operational queue card */}
      <Card>
        <CardHeader>
          <div className="flex flex-col gap-4 lg:flex-row lg:items-center lg:justify-between">
            <div className="flex items-center gap-4">
              <CardTitle>{t("Fila operacional")}</CardTitle>
              {selectedJobIds.length > 0 && (
                <div className="flex items-center gap-2 rounded-lg border border-amber-500/20 bg-amber-500/10 px-3 py-1 text-xs text-amber-200">
                  <span>{actionableSelectedIds.length} {t("selecionados")}</span>
                  <Button
                    type="button"
                    variant="secondary"
                    size="sm"
                    onClick={handleReprocessSelected}
                    disabled={isBulkMutating || actionableSelectedIds.length === 0}
                    className="gap-1 px-2 py-0.5 text-[11px] font-semibold border border-amber-500/30 bg-amber-500/20 hover:bg-amber-500/30"
                  >
                    <RotateCcw className="h-3 w-3" />{t("Reprocessar Lote")}</Button>
                  <button type="button" onClick={() => setSelectedJobIds([])} className="text-slate-400 hover:text-slate-200 ml-1">{t("Limpar seleção")}</button>
                </div>
              )}
            </div>
            <div className="grid gap-3 sm:grid-cols-2">
              <Select options={typeOptions} value={type} onChange={(event) => updateFilter('type', event.target.value)} />
              <Select options={statusOptions} value={status} onChange={(event) => updateFilter('status', event.target.value)} />
            </div>
          </div>
        </CardHeader>
        <CardContent>
          {isLoading ? (
            <p className="text-sm text-slate-400">{t("Carregando jobs...")}</p>
          ) : isError ? (
            <div className="rounded-2xl border border-red-500/20 bg-red-500/10 p-6">
              <p className="font-medium text-red-100">{t("Não foi possível carregar os jobs")}</p>
              <p className="mt-1 text-sm text-red-200/80">{t("Verifique sua sessão, permissões ou tente ajustar os filtros da fila.")}</p>
            </div>
          ) : jobs.length === 0 ? (
            <div className="rounded-2xl border border-dashed border-white/10 bg-white/[0.03] p-8 text-center">
              <RotateCcw className="mx-auto h-8 w-8 text-slate-500" />
              <p className="mt-3 font-medium text-slate-200">{t("Nenhum job encontrado")}</p>
              <p className="mt-1 text-sm text-slate-500">{t("Ajuste os filtros ou execute um backup/restore para popular esta fila.")}</p>
            </div>
          ) : (
            <div className="overflow-hidden rounded-2xl border border-white/10">
              <div className="grid grid-cols-[0.2fr_1.2fr_1fr_0.8fr_0.9fr_0.3fr] gap-4 border-b border-white/10 bg-white/[0.03] px-4 py-3 text-xs font-semibold uppercase tracking-[0.16em] text-slate-500 items-center">
                <div>
                  <input
                    type="checkbox"
                    checked={reprocessableJobs.length > 0 && reprocessableJobs.every((item) => selectedJobIds.includes(item.job.id))}
                    onChange={handleSelectAll}
                    className="rounded border-white/20 bg-slate-950 text-purple-500 focus:ring-purple-500/50 h-4 w-4 shrink-0 cursor-pointer"
                  />
                </div>
                <span>Job</span>
                <span>{t("Banco")}</span>
                <span>Status</span>
                <span>{t("Criado")}</span>
                <span />
              </div>
              {jobs.map((item) => {
                const database = item.job.databaseInstance || item.job.targetDatabase || item.job.sourceDatabase;
                const isSelected = selectedJobIds.includes(item.job.id);
                const isReprocessable = item.job.status === 'failed' || item.job.status === 'deadletter';

                return (
                  <div key={`${item.type}-${item.job.id}`} className="grid grid-cols-[0.2fr_1.2fr_1fr_0.8fr_0.9fr_0.3fr] gap-4 border-b border-white/5 px-4 py-3 text-sm transition hover:bg-white/[0.02] last:border-b-0 items-center">
                    <div>
                      {isReprocessable ? (
                        <input
                          type="checkbox"
                          checked={isSelected}
                          onChange={() => handleSelectJob(item.job.id)}
                          className="rounded border-white/20 bg-slate-950 text-purple-500 focus:ring-purple-500/50 h-4 w-4 shrink-0 cursor-pointer"
                        />
                      ) : (
                        <div className="h-4 w-4 shrink-0" />
                      )}
                    </div>
                    <Link to={`/jobs/${item.job.id}`} state={{ from: '/jobs' }} className="grid grid-cols-[1.2fr_1fr_0.8fr_0.9fr_0.3fr] col-span-5 gap-4 items-center min-w-0">
                      <div className="min-w-0">
                        <div className="flex flex-wrap items-center gap-2">
                          <p className="font-medium text-slate-100">{formatJobType(item.type)}</p>
                          <span className={`rounded-full border px-2 py-0.5 text-[10px] font-semibold uppercase tracking-[0.16em] ${item.job.executionMode === 'ssh' ? 'border-primary-500/50 bg-primary-500/10 text-primary-300' : 'border-purple-500/50 bg-purple-500/10 text-purple-200'}`}>
                            {formatExecutionMode(item.job.executionMode)}
                          </span>
                        </div>
                        <p className="mt-1 truncate font-mono text-xs text-slate-500">{item.job.backupName || item.job.id}</p>
                      </div>
                      <div className="min-w-0">
                        <p className="truncate text-slate-200">{database?.name || '-'}</p>
                        {item.job.targetDatabase?.name && <p className="mt-1 truncate text-xs text-slate-500">{t("Destino: {{v0}}", { v0: item.job.targetDatabase.name })}</p>}
                      </div>
                      <StatusBadge status={item.job.status} />
                      <span className="text-slate-400">{formatDate(item.job.createdAt)}</span>
                      <ArrowRight className="h-4 w-4 justify-self-end text-slate-500" />
                    </Link>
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


function formatExecutionMode(mode: string) {
  if (mode === 'ssh') return 'SSH';
  if (mode === 'managed_runtime') return 'Runtime';
  return t("Local");
}

function SummaryCard({ label, value, icon: Icon, tone = 'default' }: { label: string; value: number; icon: typeof Activity; tone?: 'default' | 'danger' }) {
  return (
    <div className="min-w-36 rounded-2xl border border-white/10 bg-white/[0.04] px-4 py-3">
      <div className="flex items-center gap-2 text-xs uppercase tracking-[0.16em] text-slate-500">
        <Icon className={tone === 'danger' ? 'h-4 w-4 text-red-400' : 'h-4 w-4 text-primary-400'} />
        {label}
      </div>
      <p className="mt-2 text-2xl font-semibold text-slate-50">{value}</p>
    </div>
  );
}
