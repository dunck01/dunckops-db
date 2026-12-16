import { t, locale } from '../lib/i18n';
import { formatJobType, formatJobLog } from '../lib/jobLabels';
import { useState, useEffect, useRef } from 'react';
import { useLocation, useNavigate, useParams } from 'react-router-dom';
import { 
  ArrowLeft, 
  Check, 
  Copy, 
  Play, 
  Pause,
  CheckCircle2, 
  XCircle, 
  AlertTriangle, 
  Info as InfoIcon,
  Clock, 
  Cpu, 
  Braces, 
  Terminal,
  Layers,
  HelpCircle,
  RotateCcw,
  Ban,
  Trash2
} from 'lucide-react';
import { HubConnectionBuilder } from '@microsoft/signalr';
import { useQueryClient } from '@tanstack/react-query';
import { Card, CardContent, CardHeader, CardTitle } from '../components/ui/Card';
import { Button } from '../components/ui/Button';

import { StatusBadge } from '../components/ui/StatusBadge';
import { useControlJob, useJob, useReprocessJob, type JobControlAction } from '../hooks/useOperational';
import { formatDate, copyToClipboard } from '../lib/utils';
import { useToast } from '../contexts/ToastContext';
import { getApiErrorMessage } from '../lib/apiError';
import { cassandraErrorMessage } from '../lib/cassandraErrors';
import { useConfirmDialog } from '../components/ui/ConfirmDialog';

interface LogEvent {
  id: string;
  logLevel: string;
  message: string;
  metadataJson: string | null;
  createdAt: string;
}

type TabType = 'details' | 'payload' | 'result' | 'error';

const getHubUrl = () => {
  const apiUrl = import.meta.env.VITE_API_URL || '';
  if (apiUrl.startsWith('http')) {
    const url = new URL(apiUrl);
    return `${url.protocol}//${url.host}/hubs/job-logs`;
  }
  return '/hubs/job-logs';
};

export function JobDetailPage() {
  const { success, error: toastError } = useToast();
  const { id } = useParams<{ id: string }>();
  const navigate = useNavigate();
  const location = useLocation();
  const qc = useQueryClient();
  const { data, isLoading } = useJob(id);
  const job = data?.job;
  const observedJobStatus = useRef<{ id?: string; status?: string }>({});
  const from = (location.state as { from?: string } | null)?.from;

  // Realtime SignalR overrides
  const [realtimeLogs, setRealtimeLogs] = useState<LogEvent[]>([]);
  const [realtimeStatus, setRealtimeStatus] = useState<string | null>(null);
  const [realtimeCompletedAt, setRealtimeCompletedAt] = useState<string | null>(null);
  const [realtimeDuration, setRealtimeDuration] = useState<number | null>(null);

  // State to track which timeline step is selected
  const [selectedStep, setSelectedStep] = useState<string | number>('overall');
  const [activeTab, setActiveTab] = useState<TabType>('details');

  const reprocessMutation = useReprocessJob();
  const controlMutation = useControlJob();
  const [isReprocessing, setIsReprocessing] = useState(false);
  const { confirm, dialog } = useConfirmDialog();

  useEffect(() => {
    setRealtimeStatus(job?.status ?? null);
  }, [job?.status]);

  useEffect(() => {
    if (!id || !job?.status) return;
    const previous = observedJobStatus.current;
    observedJobStatus.current = { id, status: job.status };
    if (previous.id === id && previous.status !== job.status &&
        ['completed', 'failed', 'cancelled'].includes(job.status)) {
      for (const key of ['projects', 'project', 'databases', 'database', 'dashboard']) {
        qc.invalidateQueries({ queryKey: [key] });
      }
    }
  }, [id, job?.status, qc]);

  useEffect(() => {
    setRealtimeLogs([]);
    setRealtimeCompletedAt(null);
    setRealtimeDuration(null);
  }, [id]);

  // Setup SignalR connection
  useEffect(() => {
    if (!id) return;

    let isMounted = true;
    let lastStatus: string | undefined;
    const hubUrl = getHubUrl();
    const connection = new HubConnectionBuilder()
      .withUrl(hubUrl)
      .withAutomaticReconnect()
      .build();

    connection.start()
      .then(() => {
        if (!isMounted) return;
        connection.invoke('JoinJobGroup', id);

        connection.on('ReceiveLogEvent', (logEvent: LogEvent) => {
          if (!isMounted) return;
          setRealtimeLogs(prev => {
            if (prev.some(l => l.id === logEvent.id)) return prev;
            return [...prev, logEvent];
          });
        });

        connection.on('ReceiveJobStatus', (data: { jobId: string; status: string; completedAt?: string; durationMs?: number }) => {
          if (!isMounted || data.jobId !== id) return;
          setRealtimeStatus(data.status);
          if (data.completedAt) setRealtimeCompletedAt(data.completedAt);
          if (data.durationMs) setRealtimeDuration(data.durationMs);
          if (lastStatus !== data.status && ['completed', 'failed', 'cancelled'].includes(data.status)) {
            qc.invalidateQueries({ queryKey: ['job', id] });
            for (const key of ['projects', 'project', 'databases', 'database', 'dashboard']) {
              qc.invalidateQueries({ queryKey: [key] });
            }
          }
          lastStatus = data.status;
          observedJobStatus.current = { id, status: data.status };
        });
      })
      .catch((err) => {
        if (!isMounted) return;

        const errMsg = String(err);
        if (errMsg.includes('stopped during negotiation') || errMsg.includes('stopped before start completed')) {
          return;
        }

        toastError(t("Tempo real indisponível"), getApiErrorMessage(err, t("Os logs em tempo real não puderam ser conectados.")));
      });

    return () => {
      isMounted = false;
      connection.invoke('LeaveJobGroup', id)
        .catch(() => undefined);
      connection.stop();
    };
  }, [id, toastError, qc]);

  const handleReprocess = async () => {
    if (!id) return;
    const ok = await confirm({
      title: t("Reenviar job?"),
      description: t("O job volta para a fila e executa novamente com os mesmos parâmetros. O resultado atual será substituído pelo da nova execução."),
      confirmLabel: t("Reenviar Job"), variant: "warning",
    });
    if (!ok) return;
    setIsReprocessing(true);
    try {
      await reprocessMutation.mutateAsync(id);
      success(t("Job reenfileirado!"));
      setRealtimeLogs([]);
      setRealtimeStatus('pending');
      setRealtimeCompletedAt(null);
      setRealtimeDuration(null);
      setSelectedStep('overall');
    } catch (err) {
      toastError(t("Erro ao reprocessar job"), getApiErrorMessage(err));
    } finally {
      setIsReprocessing(false);
    }
  };

  const handleControl = async (action: JobControlAction) => {
    if (!id) return;
    if (action === 'cancel' || action === 'delete') {
      const confirmed = await confirm({
        title: action === 'cancel' ? t("Cancelar esta execução?") : t("Excluir esta execução?"),
        description: action === 'cancel'
          ? t("O worker interromperá o job em um ponto seguro e executará o rollback necessário.")
          : t("A execução e toda a sua timeline serão removidas permanentemente."),
        variant: 'danger',
      });
      if (!confirmed) return;
    }

    try {
      const result = await controlMutation.mutateAsync({ jobId: id, action });
      if (action === 'delete') {
        success(t("Execução excluída."));
        navigate('/jobs');
        return;
      }
      if (result.status) setRealtimeStatus(result.status);
      const messages: Record<Exclude<JobControlAction, 'delete'>, string> = {
        pause: t("Pausa solicitada."),
        resume: t("Execução retomada."),
        cancel: t("Cancelamento solicitado."),
      };
      success(messages[action]);
    } catch (err) {
      toastError(t("Não foi possível controlar o job"), getApiErrorMessage(err));
    }
  };

  const handleBack = () => {
    if (from) {
      navigate(from);
      return;
    }
    if (window.history.state?.idx > 0) {
      navigate(-1);
      return;
    }
    const databaseId = job?.databaseInstance?.id || job?.targetDatabase?.id || job?.sourceDatabase?.id;
    navigate(databaseId ? `/databases/${databaseId}` : '/jobs');
  };

  if (isLoading) {
    return (
      <div className="flex h-[50vh] items-center justify-center">
        <div className="text-center">
          <div className="h-8 w-8 animate-spin rounded-full border-4 border-primary-500 border-t-transparent mx-auto"></div>
          <p className="mt-4 text-sm text-slate-400">{t("Carregando detalhes da execução...")}</p>
        </div>
      </div>
    );
  }

  if (!job) {
    return (
      <div className="space-y-4">
        <Button variant="ghost" onClick={handleBack} className="gap-2">
          <ArrowLeft className="h-4 w-4" /> {t("Voltar")}</Button>
        <div className="rounded-2xl border border-white/10 bg-white/[0.03] p-8 text-center">
          <HelpCircle className="mx-auto h-8 w-8 text-slate-500" />
          <p className="mt-3 font-medium text-slate-200">{t("Job não encontrado")}</p>
          <p className="mt-1 text-sm text-slate-500">{t("A execução solicitada não existe ou foi removida.")}</p>
        </div>
      </div>
    );
  }

  // Merge React Query data with realtime state
  const jobStatus = realtimeStatus || job.status;
  const completedAt = realtimeCompletedAt || job.completedAt;
  const durationMs = realtimeDuration !== null ? realtimeDuration : job.durationMs;

  const structuredLogs: LogEvent[] = [
    ...(job.logEvents || []),
    ...realtimeLogs.filter(rl => !(job.logEvents || []).some((jl: LogEvent) => jl.id === rl.id))
  ].sort((a, b) => new Date(a.createdAt).getTime() - new Date(b.createdAt).getTime());

  const hasStructuredLogs = structuredLogs.length > 0;

  // Synthesize steps if we don't have structured logs (for backwards compatibility with legacy backups/restores)
  const legacySteps: Array<{
    id: string;
    logLevel: string;
    message: string;
    createdAt: string;
    metadataJson: string | null;
  }> = [];

  const isDatabaseProvisioning = data.type === 'database_import' || data.type === 'database_provision';
  if (!hasStructuredLogs && !isDatabaseProvisioning) {
    legacySteps.push({
      id: 'step-created',
      logLevel: 'info',
      message: t("Tarefa registrada no dispatcher da fila"),
      createdAt: job.createdAt,
      metadataJson: JSON.stringify({ attempts: job.attempts, mode: job.executionMode })
    });

    if (job.startedAt) {
      legacySteps.push({
        id: 'step-started',
        logLevel: 'info',
        message: t("Execução iniciada pelo worker operacional"),
        createdAt: job.startedAt,
        metadataJson: null
      });
    }

    if (jobStatus === 'completed' && completedAt) {
      legacySteps.push({
        id: 'step-finished',
        logLevel: 'info',
        message: t("Execução concluída com sucesso"),
        createdAt: completedAt,
        metadataJson: job.validationResult ? JSON.stringify({ validation: job.validationResult }) : null
      });
    } else if (jobStatus === 'failed' && completedAt) {
      legacySteps.push({
        id: 'step-failed',
        logLevel: 'error',
        message: job.errorMessage ? t(job.errorMessage) : t("Falha crítica na execução do worker"),
        createdAt: completedAt,
        metadataJson: job.logs ? JSON.stringify({ logs: job.logs }) : null
      });
    } else if (jobStatus === 'running') {
      legacySteps.push({
        id: 'step-running',
        logLevel: 'info',
        message: t("Processando fluxo de script em progresso"),
        createdAt: new Date().toISOString(),
        metadataJson: null
      });
    }
  }

  const activeStepsList = hasStructuredLogs ? structuredLogs : legacySteps;

  // Retrieve current selected view details
  const getSelectedStepContent = () => {
    if (selectedStep === 'overall') {
      return {
        title: t("Visão Geral: {{v0}}", { v0: formatJobType(data.type) }),
        subtitle: t("Contexto completo da execução"),
        level: 'info',
        time: job.createdAt,
        metadata: {
          id: job.id,
          tipo: data.type,
          status: jobStatus,
          fila: job.queueName || 'default',
          tentativas: job.attempts,
          duracaoMs: durationMs,
          modoExecucao: job.executionMode,
          bancoId: job.databaseInstance?.id || job.sourceDatabase?.id,
          iniciado: job.startedAt,
          finalizado: completedAt,
        }
      };
    }

    const step = activeStepsList[selectedStep as number];
    if (!step) return null;

    let meta = null;
    if (step.metadataJson) {
      try {
        meta = JSON.parse(step.metadataJson);
      } catch {
        meta = { raw: step.metadataJson };
      }
    }

    return {
      title: formatJobLog(step.message),
      subtitle: t("Etapa da Execução"),
      level: step.logLevel.toLowerCase(),
      time: step.createdAt,
      metadata: meta
    };
  };

  const selectedContent = getSelectedStepContent();

  const getLevelColor = (level: string) => {
    switch (level) {
      case 'error': return 'text-red-400 border-red-500/20 bg-red-500/10';
      case 'warn':
      case 'warning': return 'text-amber-400 border-amber-500/20 bg-amber-500/10';
      case 'debug': return 'text-purple-400 border-purple-500/20 bg-purple-500/10';
      default: return 'text-primary-400 border-primary-500/20 bg-primary-500/10';
    }
  };

  const getStatusIcon = (status: string, level: string = 'info') => {
    if (status === 'failed' || status === 'deadletter' || level === 'error') {
      return <XCircle className="h-5 w-5 text-red-400 shrink-0" />;
    }
    if (level === 'warn' || level === 'warning') {
      return <AlertTriangle className="h-5 w-5 text-amber-400 shrink-0" />;
    }
    if (status === 'completed' || level === 'success') {
      return <CheckCircle2 className="h-5 w-5 text-emerald-400 shrink-0" />;
    }
    if (status === 'running') {
      return (
        <span className="relative flex h-5 w-5 shrink-0">
          <span className="animate-ping absolute inline-flex h-full w-full rounded-full bg-purple-400 opacity-75"></span>
          <span className="relative inline-flex rounded-full h-5 w-5 bg-purple-500 items-center justify-center">
            <Play className="h-3 w-3 text-slate-950 fill-current" />
          </span>
        </span>
      );
    }
    if (level === 'warn' || level === 'warning') {
      return <AlertTriangle className="h-5 w-5 text-amber-400 shrink-0" />;
    }
    return <InfoIcon className="h-5 w-5 text-slate-400 shrink-0" />;
  };

  return (
    <div className="space-y-6">
      {dialog}
      {/* Header */}
      <div className="flex flex-col gap-4 sm:flex-row sm:items-center sm:justify-between">
        <div className="flex items-center gap-4">
          <Button type="button" variant="ghost" className="px-2 border border-white/10" onClick={handleBack} aria-label={t("Voltar para a tela anterior")}>
            <ArrowLeft className="h-4 w-4" />
          </Button>
          <div>
            <div className="flex items-center gap-3">
              <h2 className="text-2xl font-bold text-slate-50">{t("Detalhe da Execução")}</h2>
              <span className="rounded-md border border-white/10 bg-white/[0.04] px-2 py-0.5 text-xs font-semibold text-slate-300 uppercase tracking-wider">
                {formatJobType(data.type)}
              </span>
            </div>
            <p className="text-xs font-mono text-slate-500 mt-1">{job.id}</p>
          </div>
        </div>
        <div className="flex items-center gap-3">
          <StatusBadge status={jobStatus} />
          {job.queueName && (
            <span className="flex items-center gap-1.5 rounded-full border border-purple-500/30 bg-purple-500/10 px-3 py-1 text-xs font-medium text-purple-200">
              <Layers className="h-3 w-3" /> {t("Fila:")} {job.queueName}
            </span>
          )}
          {job.isControllable && (jobStatus === 'pending' || jobStatus === 'running') && (
            <Button
              type="button"
              variant="secondary"
              size="sm"
              onClick={() => handleControl('pause')}
              disabled={controlMutation.isPending}
              className="gap-1.5"
            >
              <Pause className="h-3.5 w-3.5" /> {t("Pausar")}</Button>
          )}
          {job.isControllable && jobStatus === 'paused' && (
            <Button
              type="button"
              variant="secondary"
              size="sm"
              onClick={() => handleControl('resume')}
              disabled={controlMutation.isPending}
              className="gap-1.5"
            >
              <Play className="h-3.5 w-3.5" /> {t("Retomar")}</Button>
          )}
          {job.isControllable && ['pending', 'running', 'pauserequested', 'paused'].includes(jobStatus) && (
            <Button
              type="button"
              variant="danger"
              size="sm"
              onClick={() => handleControl('cancel')}
              disabled={controlMutation.isPending}
              className="gap-1.5"
            >
              <Ban className="h-3.5 w-3.5" /> {t("Cancelar")}</Button>
          )}
          {job.isControllable && ['completed', 'failed', 'deadletter', 'cancelled'].includes(jobStatus) && (
            <Button
              type="button"
              variant="danger"
              size="sm"
              onClick={() => handleControl('delete')}
              disabled={controlMutation.isPending}
              className="gap-1.5"
            >
              <Trash2 className="h-3.5 w-3.5" /> {t("Excluir")}</Button>
          )}
          {(jobStatus === 'failed' || jobStatus === 'deadletter') && data?.type === 'engine_initial_protection' && (
            <p role="status" className="rounded-lg border border-amber-500/30 bg-amber-500/10 px-3 py-2 text-xs text-amber-200">
              {t('Este job de proteção inicial não pode ser reenviado. A proteção manual de restauração ou de coleta contínua continua disponível na aba do banco, e a origem e os volumes foram preservados. Não repita a captura sem inspecionar.')}
            </p>
          )}
          {(jobStatus === 'failed' || jobStatus === 'deadletter') && data?.type === 'engine_database_restore' && (
            <p role="status" className="rounded-lg border border-amber-500/30 bg-amber-500/10 px-3 py-2 text-xs text-amber-200">
              {t('Esta restauração não pode ser reenviada: o banco de destino criado foi preservado como evidência da falha. Exclua-o se não for mais necessário e inicie uma nova restauração pelo assistente do banco de origem.')}
            </p>
          )}
          {(jobStatus === 'failed' || jobStatus === 'deadletter') && data?.type !== 'engine_initial_protection' && data?.type !== 'engine_database_restore' && (
            <Button
              type="button"
              variant="secondary"
              size="sm"
              onClick={handleReprocess}
              disabled={isReprocessing}
              className="gap-1.5 border border-amber-500/30 bg-amber-500/10 text-amber-200 hover:bg-amber-500/20"
            >
              <RotateCcw className="h-3.5 w-3.5" />
              {isReprocessing ? t("Reenviando...") : t("Reenviar Job")}
            </Button>
          )}
        </div>
      </div>

      {/* Split-View Layout */}
      <div className="grid grid-cols-1 lg:grid-cols-[380px_1fr] gap-6 items-start">
        
        {/* Timeline Panel */}
        <div className="space-y-4">
          <div className="rounded-2xl border border-white/10 bg-slate-950/80 p-4">
            <h3 className="text-sm font-semibold uppercase tracking-[0.15em] text-slate-400 mb-4 px-1">{t("Timeline de Passos")}</h3>
            {isDatabaseProvisioning && !hasStructuredLogs && (
              <p className="mb-4 px-1 text-sm text-amber-300">
                {t("Este job não possui histórico persistido das etapas. O resultado registrado não reconstrói a cronologia nem comprova a origem da cópia.")}
              </p>
            )}

            <div className="relative pl-2 space-y-3 before:absolute before:left-[21px] before:top-2 before:bottom-2 before:w-[2px] before:bg-white/10">
              
              {/* Overall Row Button */}
              <button
                type="button"
                onClick={() => setSelectedStep('overall')}
                className={`relative flex w-full items-start gap-4 rounded-xl p-3 text-left transition ${
                  selectedStep === 'overall'
                    ? 'border border-primary-500/30 bg-primary-500/10 text-slate-50 shadow-[0_0_15px_rgba(44,0,250,0.15)]'
                    : 'border border-transparent hover:bg-white/[0.03] text-slate-300'
                }`}
              >
                <div className="relative z-10 flex h-6 w-6 items-center justify-center rounded-full border border-white/10 bg-slate-950">
                  <Cpu className={`h-3.5 w-3.5 ${selectedStep === 'overall' ? 'text-primary-400' : 'text-slate-400'}`} />
                </div>
                <div className="flex-1 min-w-0">
                  <p className="text-sm font-semibold">{t("Visão Geral da Execução")}</p>
                  <p className="mt-0.5 text-xs text-slate-500">{t("Metadados e tempos consolidados")}</p>
                </div>
              </button>

              {/* Log Event Steps */}
              {activeStepsList.map((step, idx) => {
                const isSelected = selectedStep === idx;
                const isFailureEvent = step.logLevel.toLowerCase() === 'error' || /status:\s*(FAILED|DEADLETTER)\b/i.test(step.message);
                const effectiveLevel = isFailureEvent ? 'error' : step.logLevel.toLowerCase();
                const effectiveStepStatus = isFailureEvent ? 'failed' : (jobStatus === 'running' && idx === activeStepsList.length - 1 ? 'running' : 'completed');
                const timeStr = new Date(step.createdAt).toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit', second: '2-digit' });
                return (
                  <button
                    key={step.id || idx}
                    type="button"
                    onClick={() => {
                      setSelectedStep(idx);
                      setActiveTab('details');
                    }}
                    className={`relative flex w-full items-start gap-4 rounded-xl p-3 text-left transition ${
                      isSelected
                        ? 'border border-purple-500/30 bg-purple-500/10 text-slate-50 shadow-[0_0_15px_rgba(139,92,246,0.15)]'
                        : 'border border-transparent hover:bg-white/[0.03] text-slate-300'
                    }`}
                  >
                    <div className="relative z-10 flex h-6 w-6 items-center justify-center rounded-full border border-white/10 bg-slate-950">
                      {getStatusIcon(effectiveStepStatus, effectiveLevel)}
                    </div>
                    <div className="flex-1 min-w-0">
                      <div className="flex items-center justify-between gap-2">
                        <span className={`text-xs font-bold uppercase tracking-wider ${
                          effectiveLevel === 'error' ? 'text-red-400' : effectiveLevel === 'warn' || effectiveLevel === 'warning' ? 'text-amber-400' : 'text-purple-400'
                        }`}>
                          {isFailureEvent ? 'ERROR' : step.logLevel}
                        </span>
                        <span className="font-mono text-[10px] text-slate-500">{timeStr}</span>
                      </div>
                      <p className="mt-1 text-sm font-medium line-clamp-2 leading-relaxed text-slate-200">
                        {formatJobLog(step.message)}
                      </p>
                    </div>
                  </button>
                );
              })}
            </div>
          </div>
        </div>

        {/* Detailed Context Panel */}
        <div className="space-y-4">
          <Card className="border-white/10 bg-slate-950/80">
            <CardHeader className="border-b border-white/10 pb-0">
              <div className="flex flex-col gap-4 md:flex-row md:items-center md:justify-between pb-4">
                <div>
                  <CardTitle className="text-lg font-bold text-slate-100">
                    {selectedContent?.title}
                  </CardTitle>
                  <p className="text-xs text-slate-400 mt-1">{selectedContent?.subtitle}</p>
                </div>
                {selectedContent?.time && (
                  <span className="flex items-center gap-1.5 rounded-md border border-white/10 bg-white/[0.03] px-3 py-1 text-xs text-slate-400 font-mono">
                    <Clock className="h-3.5 w-3.5 text-slate-500" />
                    {formatDate(selectedContent.time)}
                  </span>
                )}
              </div>

              {/* Tabs Navigation */}
              <div className="flex items-center gap-1 border-b border-transparent mt-2">
                <TabButton active={activeTab === 'details'} onClick={() => setActiveTab('details')} label={t("Detalhes")} icon={Cpu} />
                {selectedStep === 'overall' && job.payloadJson && (
                  <TabButton active={activeTab === 'payload'} onClick={() => setActiveTab('payload')} label={t("Payload Entrada")} icon={Braces} />
                )}
                {selectedStep === 'overall' && job.resultJson && (
                  <TabButton active={activeTab === 'result'} onClick={() => setActiveTab('result')} label={t("Resultado")} icon={Check} />
                )}
                {(job.errorMessage || job.logs) && selectedStep === 'overall' && (
                  <TabButton active={activeTab === 'error'} onClick={() => setActiveTab('error')} label={t("Logs & Stack")} icon={Terminal} tone="danger" />
                )}
              </div>
            </CardHeader>
            <CardContent className="pt-6">
              
              {/* Tab 1: Details / metadata */}
              {activeTab === 'details' && selectedContent && (
                <div className="space-y-6">
                  {selectedStep === 'overall' ? (
                    /* Consolidated Job Metadata */
                    <div className="space-y-6">
                    {(jobStatus === 'failed' || jobStatus === 'deadletter') && (() => {
                      let resultCode: string | null = null;
                      if (job.resultJson) {
                        try {
                          const parsed = JSON.parse(job.resultJson);
                          if (typeof parsed?.code === 'string' && parsed.code) resultCode = parsed.code;
                        } catch { resultCode = null; }
                      }
                      const rawReason = resultCode || job.errorMessage;
                      if (!rawReason) return null;
                      const friendlyReason = cassandraErrorMessage(rawReason) || t(rawReason);
                      return (
                        <div role="alert" className="rounded-xl border border-red-500/30 bg-red-500/10 p-4">
                          <h4 className="text-sm font-semibold text-red-200 flex items-center gap-2">
                            <XCircle className="h-4 w-4 text-red-400 shrink-0" />{t("Motivo da falha")}</h4>
                          <p className="mt-2 text-sm text-red-100 leading-relaxed">{friendlyReason}</p>
                        </div>
                      );
                    })()}
                    <div className="grid gap-6 sm:grid-cols-2">
                      <InfoField label={t("ID da Execução")} value={job.id} copyable />
                      <InfoField label={t("Modo de Execução")} value={job.executionMode === 'ssh' ? t("Servidor Externo via SSH") : job.executionMode === 'managed_runtime' ? t("Runtime Gerenciado DunckOps") : t("Agente Docker")} />
                      <InfoField label={t("Fila Operacional")} value={job.queueName || 'default'} />
                      <InfoField label={t("Status Operacional")} value={jobStatus.toUpperCase()} />
                      <InfoField label={t("Total de Tentativas")} value={t("{{v0}} executada(s)", { v0: job.attempts })} />
                      <InfoField label={t("Duração Total")} value={job.durationMs ? `${job.durationMs} ms` : '-'} />
                       <InfoField label={t("Banco de Dados Relacionado")} value={job.databaseInstance?.name || job.targetDatabase?.name || job.sourceDatabase?.name || '-'} />
                      <InfoField label={t("Data de Criação")} value={formatDate(job.createdAt)} />
                      <InfoField label={t("Iniciado em")} value={formatDate(job.startedAt)} />
                      <InfoField label={t("Finalizado em")} value={formatDate(job.completedAt)} />
                    </div>
                    </div>
                  ) : (
                    /* Individual Event metadata or logs */
                    <div className="space-y-4">
                      <div className={`rounded-xl border p-4 ${getLevelColor(selectedContent.level)}`}>
                        <div className="flex items-center gap-3">
                          {getStatusIcon('completed', selectedContent.level)}
                          <p className="font-semibold capitalize text-sm">{t("Evento de nível:")} {selectedContent.level}</p>
                        </div>
                        <p className="mt-2 text-sm leading-relaxed">{selectedContent.title}</p>
                      </div>

                      {selectedContent.metadata && (
                        <div>
                          <p className="text-xs font-semibold uppercase tracking-wider text-slate-500 mb-2">{t("Metadados do Evento")}</p>
                          <JSONViewer data={selectedContent.metadata} />
                        </div>
                      )}
                    </div>
                  )}

                  {/* If it's backup/restore and database is cloned, show target details */}
                  {selectedStep === 'overall' && job.status === 'completed' && job.targetDatabase && (
                    <div className="rounded-xl border border-primary-500/20 bg-primary-500/5 p-4 mt-4 space-y-3">
                      <p className="text-sm font-semibold text-primary-200">{t("Ambiente de Banco Restaurado/Clonado")}</p>
                      <div className="grid gap-3 text-xs sm:grid-cols-2">
                        <InfoField label={t("Nome do Banco")} value={job.targetDatabase.name} />
                        <InfoField label={t("Endereço (Host)")} value={job.targetDatabase.host && job.targetDatabase.port ? `${job.targetDatabase.host}:${job.targetDatabase.port}` : '-'} />
                        <InfoField label={t("Base de dados")} value={job.targetDatabase.databaseName || '-'} />
                      </div>
                      {job.targetDatabase.connectionString && (
                        <div className="mt-2 pt-2 border-t border-white/5">
                          <CopyField label={t("String de Conexão temporária")} value={job.targetDatabase.connectionString} />
                        </div>
                      )}
                    </div>
                  )}
                </div>
              )}

              {/* Tab 2: Input Payload JSON */}
              {activeTab === 'payload' && selectedStep === 'overall' && job.payloadJson && (
                <div className="space-y-3">
                  <div className="flex justify-between items-center">
                    <p className="text-xs text-slate-400">{t("JSON de entrada enviado para disparar a orquestração do Job")}</p>
                    <CopyButton value={job.payloadJson} />
                  </div>
                  <JSONViewer data={job.payloadJson} />
                </div>
              )}

              {/* Tab 3: Output Result JSON */}
              {activeTab === 'result' && selectedStep === 'overall' && job.resultJson && (
                <div className="space-y-3">
                  <div className="flex justify-between items-center">
                    <p className="text-xs text-slate-400">{t("JSON retornado pelo script operacional após a execução com sucesso")}</p>
                    <CopyButton value={job.resultJson} />
                  </div>
                  <JSONViewer data={job.resultJson} />
                </div>
              )}

              {/* Tab 4: Raw Logs & Error message */}
              {activeTab === 'error' && selectedStep === 'overall' && (
                <div className="space-y-4">
                  {job.errorMessage && (
                    <div className="rounded-xl border border-red-500/20 bg-red-500/10 p-4">
                      <h4 className="text-sm font-semibold text-red-200 flex items-center gap-2">
                        <XCircle className="h-4 w-4 text-red-400 shrink-0" />{t("Mensagem de Erro Crítico")}</h4>
                      <p className="mt-1 text-xs text-red-100 font-mono whitespace-pre-wrap break-all mt-2 p-2 bg-black/40 rounded-lg">
                        {cassandraErrorMessage(job.errorMessage) || t(job.errorMessage)}
                      </p>
                    </div>
                  )}

                  {job.logs && (
                    <div>
                      <div className="flex justify-between items-center mb-2">
                        <p className="text-xs font-semibold uppercase tracking-wider text-slate-400">{t("Logs do Terminal do Worker")}</p>
                        <CopyButton value={job.logs} />
                      </div>
                      <pre className="overflow-auto rounded-xl border border-white/10 bg-slate-950 p-4 text-xs font-mono text-slate-300 leading-relaxed max-h-[400px]">
                        {job.logs}
                      </pre>
                    </div>
                  )}
                </div>
              )}

            </CardContent>
          </Card>
        </div>

      </div>
    </div>
  );
}

function TabButton({ 
  active, 
  onClick, 
  label, 
  icon: Icon,
  tone = 'default' 
}: { 
  active: boolean; 
  onClick: () => void; 
  label: string; 
  icon: typeof Cpu;
  tone?: 'default' | 'danger'
}) {
  return (
    <button
      type="button"
      onClick={onClick}
      className={`flex items-center gap-2 border-b-2 px-4 py-2.5 text-xs font-semibold transition ${
        active
          ? tone === 'danger'
            ? 'border-red-500 text-red-400 bg-red-500/5'
            : 'border-purple-500 text-purple-400 bg-purple-500/5'
          : 'border-transparent text-slate-400 hover:text-slate-200'
      }`}
    >
      <Icon className="h-3.5 w-3.5" />
      {label}
    </button>
  );
}

function InfoField({ label, value, copyable = false }: { label: string; value: unknown; copyable?: boolean }) {
  const displayVal = value !== null && value !== undefined ? String(value) : '-';
  const [copied, setCopied] = useState(false);

  const copy = async () => {
    await copyToClipboard(displayVal);
    setCopied(true);
    setTimeout(() => setCopied(false), 2000);
  };

  return (
    <div>
      <p className="text-xs text-slate-500 uppercase tracking-wider">{label}</p>
      <div className="mt-1 flex items-center gap-2">
        <span className="font-semibold text-slate-200 text-sm break-all">{displayVal}</span>
        {copyable && displayVal !== '-' && (
          <button type="button" onClick={copy} className="rounded p-1 text-slate-500 hover:bg-white/5 hover:text-cyan-300" aria-label={t("Copiar {{v0}}", { v0: label })}>
            {copied ? <Check className="h-3.5 w-3.5 text-cyan-300" /> : <Copy className="h-3.5 w-3.5" />}
          </button>
        )}
      </div>
    </div>
  );
}

function CopyField({ label, value }: { label: string; value: string }) {
  const [copied, setCopied] = useState(false);
  const copy = async () => {
    await copyToClipboard(value);
    setCopied(true);
    setTimeout(() => setCopied(false), 2000);
  };

  return (
    <div>
      <p className="text-xs text-slate-400">{label}</p>
      <div className="mt-1.5 flex items-center gap-2 rounded-lg border border-white/10 bg-slate-950/70 px-3 py-1.5">
        <code className="min-w-0 flex-1 break-all text-xs font-mono text-cyan-300">{value}</code>
        <button type="button" onClick={copy} className="rounded-md p-1.5 text-slate-400 hover:bg-white/5 hover:text-cyan-300" aria-label={t("Copiar")}>
          {copied ? <Check className="h-4 w-4 text-cyan-300" /> : <Copy className="h-4 w-4" />}
        </button>
      </div>
    </div>
  );
}

function CopyButton({ value }: { value: string }) {
  const [copied, setCopied] = useState(false);
  const copy = async () => {
    await copyToClipboard(value);
    setCopied(true);
    setTimeout(() => setCopied(false), 2000);
  };

  return (
    <Button type="button" variant="ghost" size="sm" onClick={copy} className="gap-1.5 text-slate-400 hover:text-cyan-300 py-1 px-2 border border-white/5 bg-white/[0.02]">
      {copied ? <Check className="h-3 w-3 text-cyan-300" /> : <Copy className="h-3 w-3" />}
      {copied ? t("Copiado!") : t("Copiar JSON")}
    </Button>
  );
}

function JSONViewer({ data }: { data: unknown }) {
  let parsed = data;
  if (typeof data === 'string') {
    try {
      parsed = JSON.parse(data);
    } catch {
      parsed = data;
    }
  }

  const jsonString = typeof parsed === 'object' ? JSON.stringify(parsed, null, 2) : String(parsed);

  return (
    <pre className="overflow-auto rounded-xl border border-white/10 bg-slate-950 p-4 text-xs font-mono text-cyan-300 leading-relaxed max-h-[400px]">
      {jsonString}
    </pre>
  );
}
