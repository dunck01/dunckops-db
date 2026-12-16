import { t, locale } from '../lib/i18n';
import { useEffect, useState, useRef } from 'react';
import { useParams, Link, useLocation } from 'react-router-dom';
import { useDatabase } from '../hooks/useDatabases';
import { usePitrStatus } from '../hooks/useBackups';
import { useCreateRestoreJob, useRestoreJob, useRestoreBackupCatalog } from '../hooks/useRestore';
import { usePitrTimeline, useValidateRestore } from '../hooks/useOperational';
import { useDunckOpsGaps } from '../hooks/useDunckOpsGaps';
import { useStorageConfigs } from '../hooks/useStorage';
import { useToast } from '../contexts/ToastContext';
import { Card, CardContent, CardHeader, CardTitle } from '../components/ui/Card';
import { Button } from '../components/ui/Button';
import { Input } from '../components/ui/Input';
import { Select } from '../components/ui/Select';
import { StatusBadge } from '../components/ui/StatusBadge';
import { formatDate, getEngineDefaultDb, getEngineDefaultUser, normalizeHost } from '../lib/utils';
import { getApiErrorMessage } from '../lib/apiError';
import { ArrowLeft, AlertTriangle, CheckCircle, GitBranch, Loader2 } from 'lucide-react';
import { EngineRestorePanel } from '../components/EngineRestorePanel';

const toLocalDatetimeString = (dateStr: string) => {
  if (!dateStr) return '';
  const date = new Date(dateStr);
  const tzOffset = date.getTimezoneOffset() * 60000;
  return new Date(date.getTime() - tzOffset).toISOString().slice(0, 16);
};

export function RestoreWizard() {
  const minBranchPasswordLength = 8;
  const { id } = useParams<{ id: string }>();
  const location = useLocation();
  const { data: dbData, isLoading: dbLoading, isError: dbError } = useDatabase(id);
  const { data: pitr, isLoading: pitrLoading, isError: pitrError } = usePitrStatus(id);
  const { data: timeline, isLoading: timelineLoading, isError: timelineError } = usePitrTimeline(id);
  const createRestore = useCreateRestoreJob();
  const validateRestore = useValidateRestore();
  const { error: toastError, info: toastInfo } = useToast();
  const [restoreJobId, setRestoreJobId] = useState<string | null>(null);
  const [validationJobId, setValidationJobId] = useState<string | null>(null);
  const { data: restoreJob } = useRestoreJob(restoreJobId || undefined);
  const { data: validationJob } = useRestoreJob(validationJobId || undefined);
  const displayedJob = validationJobId ? validationJob : restoreJob;
  const queryParams = new URLSearchParams(location.search);
  const [restorePointMode, setRestorePointMode] = useState<'current' | 'latest' | 'backup' | 'time'>(queryParams.has('backup') ? 'backup' : 'latest');
  const [selectedBackupId, setSelectedBackupId] = useState(queryParams.get('backup') || '');
  const backupCatalog = useRestoreBackupCatalog(id, restorePointMode === 'backup');
  const eligibleBackups = (backupCatalog.data ?? []).filter(backup => backup.type === 'full' && backup.status === 'completed' && backup.integrityState === 'valid');
  const selectedBackup = eligibleBackups.find(backup => backup.id === selectedBackupId);
  const [step, setStep] = useState<1 | 2 | 3>(1);
  const initialRestorePoint = queryParams.get('point') || '';

  const [form, setForm] = useState({
    restorePoint: initialRestorePoint,
    targetName: '',
    branchDatabaseName: '',
    branchUsername: '',
    branchPassword: '',
  });
  const [confirmed, setConfirmed] = useState(false);
  const submissionStartedRef = useRef(false);
  const [submissionLocked, setSubmissionLocked] = useState(false);
  const [submissionUncertain, setSubmissionUncertain] = useState(false);
  const restoreStatus = restoreJob?.status?.toLowerCase();
  const isRestoreRunning = restoreStatus === 'pending' || restoreStatus === 'running';
  const isCreatingRestore = createRestore.isPending;
  const isInteractionLocked = submissionLocked || isCreatingRestore || isRestoreRunning;
  const submitLabel = submissionLocked && !isCreatingRestore && !isRestoreRunning
    ? t("Solicitação enviada") : isInteractionLocked ? t("Criando branch...") : t("Criar Branch");
  const branchPasswordError = form.branchPassword.trim().length > 0 && form.branchPassword.trim().length < minBranchPasswordLength
    ? t("Senha deve ter no minimo {{v0}} caracteres.", { v0: minBranchPasswordLength })
    : null;

  useEffect(() => {
    if (restoreStatus === 'failed' || restoreStatus === 'completed' || restoreStatus === 'cancelled') {
      submissionStartedRef.current = false;
      setSubmissionLocked(false);
    }
  }, [restoreStatus]);

  const handleSubmit = (e: React.FormEvent) => {
    e.preventDefault();
    try {
      if (!confirmed) {
        setStep(3);
        toastError(t("Confirmação obrigatória"), t("Marque a confirmação de segurança para continuar."));
        return;
      }

      if (submissionStartedRef.current || isInteractionLocked) {
        toastError(t("Operação em andamento"), t("Existe uma operação de restore ou branch em andamento para esta tela."));
        return;
      }

      if (branchPasswordError) {
        setStep(2);
        toastError(t("Senha inválida"), branchPasswordError);
        return;
      }

      if (isRestorePointBlocked) {
        setStep(1);
        toastError(t("Ponto de restore inválido"), t("O ponto de restore selecionado está em um gap de integridade."));
        return;
      }

      if (restorePointMode === 'time' && !isPitrTimeAvailable) {
        setStep(1);
        toastError(t("PITR indisponível"), t("A janela PITR não possui evidências suficientes para uma restauração segura. Use o último backup ou corrija os itens de saúde PITR."));
        return;
      }

      if (restorePointMode === 'time' && !form.restorePoint) {
        setStep(1);
        toastError(t("Ponto de restauração obrigatório"), t("Selecione uma data e hora válidas para continuar."));
        return;
      }

      if (restorePointMode === 'backup' && !selectedBackup) {
        setStep(1);
        toastError(t('Backup indisponível'), t('Selecione um backup completo com integridade confirmada no catálogo desta origem.'));
        return;
      }

      const restorePoint = restorePointMode === 'current' ? 'current' : restorePointMode === 'latest' ? 'latest' : restorePointMode === 'backup' ? 'backup' : new Date(form.restorePoint).toISOString();
      const branchTargetName = form.targetName.trim()
        || form.branchDatabaseName.trim()
        || `${db?.name || 'database'}-branch`;
      // Lock synchronously: React state alone cannot fence two events in the
      // same turn (pointer/click/submit). An error response may follow dispatch.
      submissionStartedRef.current = true;
      setSubmissionLocked(true);
      setRestoreJobId(null);
      toastInfo(t("Criação da branch iniciada"), t("Aguarde a conclusão antes de tentar novamente."));
      createRestore.mutate(
          {
            databaseId: id!,
            restorePoint,
            targetName: branchTargetName,
          branchDatabaseName: form.branchDatabaseName || undefined,
          branchUsername: form.branchUsername || undefined,
          branchPassword: form.branchPassword || undefined,
          branchSourceMode: restorePointMode === 'current' ? 'current' : 'backup',
          sourceBackupId: restorePointMode === 'backup' ? selectedBackupId : undefined,
          isClone: true,
        },
        {
          onSuccess: (data) => {
            setValidationJobId(null);
            setRestoreJobId(data.restoreJob.id);
          },
          onError: (error) => {
            setSubmissionUncertain(true);
            toastError(t("Falha ao iniciar restauração"), getApiErrorMessage(error));
          },
        }
      );
    } catch (err: any) {
      toastError(t("Erro ao submeter formulário"), err?.message || String(err));
    }
  };



  const runValidation = () => {
    if (!id || restorePointMode === 'backup') return;
    const restorePoint = restorePointMode === 'latest'
      ? undefined
      : form.restorePoint ? new Date(form.restorePoint).toISOString() : undefined;
    const label = restorePointMode === 'latest'
      ? t("o último backup disponível")
      : formatDate(restorePoint || '');

    if (!window.confirm(t("Validar restore para {{v0}}? Um clone temporário será criado e removido após a validação.", { v0: label }))) {
      return;
    }

    validateRestore.mutate(
      { databaseId: id, restorePoint },
      {
        onSuccess: (job) => {
          setValidationJobId(job.id);
          toastInfo(t("Validação iniciada"), t("Acompanhe o status nesta tela."));
        },
        onError: (error) => toastError(t("Falha ao iniciar validação"), getApiErrorMessage(error)),
      }
    );
  };

  const db = dbData?.database;
  const { data: storageConfigs } = useStorageConfigs(db?.projectId);
  const primaryStorage = storageConfigs?.find((storage) => storage.id === db?.storageConfigId);
  const replicaStorage = primaryStorage?.replicationStorageConfigId
    ? storageConfigs?.find((storage) => storage.id === primaryStorage.replicationStorageConfigId)
    : null;
  const pitrWindow = pitr?.earliestRestorableTime && pitr.latestRestorableTime
    ? { startsAt: pitr.earliestRestorableTime, endsAt: pitr.latestRestorableTime }
    : null;
  // The window itself is the recovery proof (PostgreSQL: base LSN/timeline + unbroken verified WAL); an idle-RPO
  // degradation does not make it less recoverable. Confirmed gaps clear the window server-side.
  const isPitrTimeAvailable = pitrWindow !== null && pitr?.status !== 'PitrCompromised';
  const { data: pitrGaps } = useDunckOpsGaps(id);

  const selectedDate = form.restorePoint ? new Date(form.restorePoint) : null;
  const activeGap = selectedDate && pitrGaps
    ? pitrGaps.find(gap => {
        const start = new Date(gap.startAt);
        const end = new Date(gap.endAt);
        return selectedDate >= start && selectedDate <= end;
      })
    : null;

  const isRestorePointBlocked = restorePointMode === 'time' && !!activeGap;
  const referenceDate = selectedDate || (pitrWindow?.endsAt ? new Date(pitrWindow.endsAt) : new Date());
  const year = referenceDate.getFullYear();
  const month = referenceDate.getMonth();
  const day = referenceDate.getDate();
  const dayStart = new Date(year, month, day, 0, 0, 0);
  const dayEnd = new Date(year, month, day, 23, 59, 59);
  const dayDurationMs = dayEnd.getTime() - dayStart.getTime();

  const timelineRef = useRef<HTMLDivElement>(null);
  const [isDragging, setIsDragging] = useState(false);

  const handleTimelineInteraction = (clientX: number) => {
    if (!timelineRef.current) return;
    const rect = timelineRef.current.getBoundingClientRect();
    const x = clientX - rect.left;
    const pct = Math.max(0, Math.min(1, x / rect.width));

    const totalMinutes = Math.round(pct * 24 * 60);
    const newDate = new Date(dayStart.getTime() + totalMinutes * 60 * 1000);

    setForm(prev => ({
      ...prev,
      restorePoint: toLocalDatetimeString(newDate.toISOString())
    }));
  };

  const handleMouseDown = (e: React.MouseEvent) => {
    setIsDragging(true);
    handleTimelineInteraction(e.clientX);
  };

  const handleMouseMove = (e: React.MouseEvent) => {
    if (!isDragging) return;
    handleTimelineInteraction(e.clientX);
  };

  const handleMouseUpOrLeave = () => {
    setIsDragging(false);
  };

  const handleTouchStart = (e: React.TouchEvent) => {
    setIsDragging(true);
    if (e.touches.length > 0) {
      handleTimelineInteraction(e.touches[0].clientX);
    }
  };

  const handleTouchMove = (e: React.TouchEvent) => {
    if (!isDragging) return;
    if (e.touches.length > 0) {
      handleTimelineInteraction(e.touches[0].clientX);
    }
  };

  const dayGaps = (pitrGaps || [])
    .map(gap => {
      const start = new Date(gap.startAt);
      const end = new Date(gap.endAt);

      if (end < dayStart || start > dayEnd) return null;

      const startMs = Math.max(start.getTime(), dayStart.getTime());
      const endMs = Math.min(end.getTime(), dayEnd.getTime());

      const startPct = ((startMs - dayStart.getTime()) / dayDurationMs) * 100;
      const endPct = ((endMs - dayStart.getTime()) / dayDurationMs) * 100;
      const widthPct = endPct - startPct;

      return {
        id: gap.id,
        startPct,
        widthPct,
        reason: gap.reason,
        startAt: start,
        endAt: end,
      };
    })
    .filter((g): g is NonNullable<typeof g> => g !== null);

  const cursorPct = selectedDate && selectedDate >= dayStart && selectedDate <= dayEnd
    ? ((selectedDate.getTime() - dayStart.getTime()) / dayDurationMs) * 100
    : null;

  // Engine-managed restore (new database from a verified snapshot or native log PITR). PostgreSQL keeps the flow below.
  if ((db?.engine === 'cassandra' || db?.engine === 'mysql' || db?.engine === 'mariadb' || db?.engine === 'mongodb') && id) {
    return (
      <div className="mx-auto max-w-3xl space-y-6">
        <div className="flex items-center gap-4">
          <Link to={`/databases/${id}`}><Button variant="ghost" className="px-2"><ArrowLeft className="h-4 w-4" /></Button></Link>
          <h2 className="text-2xl font-bold text-gradient-tech">{t('Restore Wizard')} · {db.name}</h2>
        </div>
        <EngineRestorePanel databaseId={id} engine={db.engine} evidence={pitr?.engineProtection} />
      </div>
    );
  }

  return (
    <div className="mx-auto max-w-5xl space-y-6">
      <div className="flex items-center gap-4">
        <Link to={`/databases/${id}`}>
          <Button variant="ghost" className="px-2">
            <ArrowLeft className="h-4 w-4" />
          </Button>
        </Link>
        <div>
          <p className="text-xs font-semibold uppercase tracking-[0.24em] text-primary-400">{t("PITR seguro")}</p>
          <h2 className="mt-1 text-3xl font-bold text-gradient-tech">{t("Assistente de Restauração")}</h2>
          <p className="mt-1 text-sm text-slate-500">{t("Restaura sempre para clone isolado. Produção nunca é sobrescrita.")}</p>
        </div>
      </div>

      {(dbLoading || pitrLoading || timelineLoading) && (
        <div className="rounded-xl border border-white/10 bg-white/[0.03] px-4 py-8 text-center text-sm text-slate-400">{t("Carregando dados de restauração...")}</div>
      )}

      {(dbError || pitrError || timelineError) && (
        <div className="rounded-xl border border-red-400/30 bg-red-500/10 px-4 py-3 text-sm text-red-200">{t("Não foi possível carregar os dados para restauração.")}</div>
      )}

      {submissionUncertain && (
        <div role="alert" className="rounded-xl border border-amber-400/30 bg-amber-500/10 px-4 py-3 text-sm text-amber-200">
          {t("O resultado da solicitação é incerto. Consulte os jobs e bancos existentes antes de qualquer nova tentativa; não reenvie este formulário.")}
        </div>
      )}

      <div className="rounded-xl border border-primary-500/30 bg-primary-500/10 px-4 py-3 text-sm text-primary-100">
        <div className="flex items-center gap-2 font-medium text-primary-200">
          <GitBranch className="h-4 w-4" />{t("Criação de branch leve")}</div>
        <p className="mt-1 text-xs text-primary-100/80">{t("O restore wizard cria uma nova branch isolada do banco selecionado. O banco original nunca é sobrescrito.")}</p>
      </div>


      {restoreJob && (
        <Card className="border-primary-500/50 bg-primary-500/10">
          <CardHeader>
            <CardTitle>{t("Status do Trabalho de Restauração")}</CardTitle>
          </CardHeader>
          <CardContent>
            <div className="flex items-center gap-3">
              <StatusBadge status={restoreJob.status} />
              <span className="text-sm text-slate-400">{restorePointMode === 'backup' ? `${t('Backup de origem:')} ${selectedBackupId}` : restorePointMode === 'latest' ? t('Último backup') : restorePointMode === 'current' ? t('Banco atual') : `${t('Ponto de restauração:')} ${formatDate(restoreJob.restorePoint)}`}
              </span>
            </div>
            {isRestoreRunning && (
              <div className="mt-4 rounded-xl border border-primary-400/30 bg-slate-950/50 p-4">
                <div className="flex items-start gap-3">
                  <Loader2 className="mt-0.5 h-5 w-5 animate-spin text-primary-300" />
                  <div>
                    <p className="text-sm font-semibold text-slate-100">{t("Branch em criação")}</p>
                    <p className="mt-1 text-sm text-slate-400">{t("O processo pode levar alguns minutos. O formulário ficará bloqueado para evitar tentativas duplicadas.")}</p>
                  </div>
                </div>
              </div>
            )}
            {restoreJob.status === 'completed' && (
              <div className="mt-4 space-y-3">
                <div className="flex items-center gap-2 text-primary-300">
                  <CheckCircle className="h-5 w-5" />
                  <span>{t("Restauração concluída com sucesso.")}</span>
                </div>
                {restoreJob.targetDatabaseId && (
                  <Link to={`/databases/${restoreJob.targetDatabaseId}`}>
                    <Button variant="primary">{t("Ver Nova Instância Branch")}</Button>
                  </Link>
                )}
              </div>
            )}
            {restoreJob.status === 'failed' && (
              <div className="mt-4 flex items-center gap-2 text-red-300">
                <AlertTriangle className="h-5 w-5" />
                <span>{t("Restauração falhou:")} {restoreJob.errorMessage || t("Verifique os logs.")}</span>
              </div>
            )}
          </CardContent>
        </Card>
      )}

      {isCreatingRestore && !restoreJob && (
        <Card className="border-primary-400/40 bg-primary-500/10">
          <CardContent className="py-4">
            <div className="flex items-start gap-3">
              <Loader2 className="mt-0.5 h-5 w-5 animate-spin text-primary-300" />
              <div>
                <p className="text-sm font-semibold text-slate-100">{t("Solicitando criação da branch...")}</p>
                <p className="mt-1 text-sm text-slate-400">{t("Não feche esta etapa até a confirmação do job. Novos cliques estão temporariamente bloqueados.")}</p>
              </div>
            </div>
          </CardContent>
        </Card>
      )}

      {validationJobId && (
        <Card>
          <CardContent className="py-4">
            <p className="text-sm font-medium text-primary-300">{t("Restore de validação criado. Acompanhe o progresso em tempo real abaixo.")}</p>
          </CardContent>
        </Card>
      )}

      <Card>
        <CardHeader>
          <CardTitle>{t("Configurar Branch de Dados")}</CardTitle>
        </CardHeader>
        <CardContent>
          <div className="mb-6 rounded-xl border border-blue-400/30 bg-blue-500/10 p-4 text-sm text-blue-100">
            <p className="font-medium text-blue-200">{t("Banco de Dados de Origem")}</p>
            <p>{db?.name} ({normalizeHost(db?.host)}:{db?.port}/{db?.databaseName})</p>
            {isPitrTimeAvailable && pitrWindow && (
              <p className="mt-2">{t("Janela PITR disponível:")} {formatDate(pitrWindow.startsAt)} — {formatDate(pitrWindow.endsAt)}
              </p>
            )}
            {!isPitrTimeAvailable && pitr?.pitrEnabled && (
              <p className="mt-2 text-amber-200">{t("PITR por ponto no tempo indisponível:")} {pitr.healthReasons[0] || t("faltam evidências de recuperabilidade.")}</p>
            )}
            {timeline?.window && (
              <p className="mt-2 text-xs opacity-80">{t("Timeline:")} {timeline.events?.filter(event => event.type === "backup").length ?? 0} {t("backup(s) full disponíveis.")}</p>
            )}
            {primaryStorage && (
              <div className="mt-3 rounded-lg border border-primary-400/25 bg-slate-950/40 px-3 py-2 text-xs leading-relaxed text-primary-100">
                <span className="font-semibold">{t("Origem do restore:")}</span> {primaryStorage.name} {t("será tentado primeiro.")}{replicaStorage
                  ? t(" Se essa tentativa falhar, {{v0}} será validado e usado automaticamente como réplica.", { v0: replicaStorage.name })
                  : t(" Não há réplica externa configurada para este storage.")}
              </div>
            )}
          </div>

          <div className="flex mb-8 border-b border-white/10">
            <div className={`flex-1 text-center py-2 text-sm font-medium border-b-2 transition-colors ${step >= 1 ? 'border-primary-500 text-primary-400' : 'border-transparent text-slate-500'}`}>{t("1. Modo & Tempo")}</div>
            <div className={`flex-1 text-center py-2 text-sm font-medium border-b-2 transition-colors ${step >= 2 ? 'border-primary-500 text-primary-400' : 'border-transparent text-slate-500'}`}>{t("2. Destino")}</div>
            <div className={`flex-1 text-center py-2 text-sm font-medium border-b-2 transition-colors ${step >= 3 ? 'border-primary-500 text-primary-400' : 'border-transparent text-slate-500'}`}>{t("3. Confirmação")}</div>
          </div>

          <form onSubmit={handleSubmit} noValidate className="space-y-4">
            <fieldset disabled={isInteractionLocked} className={isInteractionLocked ? 'space-y-4 opacity-70' : 'space-y-4'}>

            {step === 1 && (
              <div className="space-y-6 animate-fade-in">
                <div className="grid gap-4 md:grid-cols-2">
                  <div className="space-y-1">
                    <label className="block text-sm font-medium text-slate-300">{t("Base da restauração")}</label>
                    <div className="mb-3 grid grid-cols-2 gap-1 rounded-lg border border-white/10 bg-white/[0.03] p-1 md:grid-cols-4">
                      <button type="button" onClick={() => setRestorePointMode('current')} className={`rounded-md px-3 py-2 text-xs font-medium ${restorePointMode === 'current' ? 'bg-primary-500 text-white' : 'text-slate-400 hover:bg-white/5'}`}>{t("Banco atual")}</button>
                       <button type="button" onClick={() => setRestorePointMode('latest')} className={`rounded-md px-3 py-2 text-xs font-medium ${restorePointMode === 'latest' ? 'bg-primary-500 text-white' : 'text-slate-400 hover:bg-white/5'}`}>{t("Último backup")}</button>
                       <button type="button" onClick={() => setRestorePointMode('backup')} className={`rounded-md px-3 py-2 text-xs font-medium ${restorePointMode === 'backup' ? 'bg-primary-500 text-white' : 'text-slate-400 hover:bg-white/5'}`}>{t('Backup específico')}</button>
                      <button type="button" disabled={!isPitrTimeAvailable} onClick={() => setRestorePointMode('time')} className={`rounded-md px-3 py-2 text-xs font-medium disabled:cursor-not-allowed disabled:opacity-50 ${restorePointMode === 'time' ? 'bg-primary-500 text-white' : 'text-slate-400 hover:bg-white/5'}`}>{t("Ponto no tempo")}</button>
                     </div>
                     {restorePointMode === 'backup' && <div className="space-y-2">
                       <Select label={t('Backup completo verificado')} aria-label={t('Backup completo verificado')} value={selectedBackupId}
                         onChange={event => setSelectedBackupId(event.target.value)} disabled={backupCatalog.isLoading || backupCatalog.isError}
                         options={[{ value: '', label: t('Selecione um backup') }, ...eligibleBackups.map(backup => ({ value: backup.id, label: `${backup.backupName} · ${formatDate(backup.completedAt ?? backup.createdAt)} · ${backup.id}` }))]} />
                       <p className="text-xs text-slate-400">{t('Recupera até o ponto consistente do backup selecionado, sem aplicar transações posteriores. Não é PITR por horário.')}</p>
                       {backupCatalog.isLoading && <p role="status">{t('Carregando backups...')}</p>}
                       {backupCatalog.isError && <p role="alert" className="text-amber-300">{t('Não foi possível carregar o catálogo de backups. Nenhum backup alternativo será selecionado automaticamente.')}</p>}
                     </div>}
                    {restorePointMode === 'time' && <Input
                        label={t("Ponto de Restauração")}
                        type="datetime-local"
                        value={form.restorePoint}
                        onChange={(e) => setForm({ ...form, restorePoint: e.target.value })}
                        required={restorePointMode === 'time'}
                        tooltip={t("Data e hora exatas para restaurar o banco de dados. Deve estar dentro da janela PITR disponível.")}
                      />}
                    {restorePointMode === 'time' && isPitrTimeAvailable && pitrWindow && (
                      <div className="flex gap-2 text-[10px] font-sans mt-1">
                        <button
                          type="button"
                          className="text-primary-400 hover:text-primary-300 underline"
                          onClick={() => setForm({ ...form, restorePoint: toLocalDatetimeString(pitrWindow.startsAt) })}
                        >{t("Início da Janela")}</button>
                        <span className="text-slate-600">|</span>
                        <button
                          type="button"
                          className="text-primary-400 hover:text-primary-300 underline"
                          onClick={() => setForm({ ...form, restorePoint: toLocalDatetimeString(pitrWindow.endsAt) })}
                        >{t("Fim da Janela (Atual)")}</button>
                      </div>
                    )}
                    {restorePointMode === 'time' && form.restorePoint && isPitrTimeAvailable && pitrWindow && (new Date(form.restorePoint) < new Date(pitrWindow.startsAt) || new Date(form.restorePoint) > new Date(pitrWindow.endsAt)) && (
                      <p className="text-[10px] text-red-400 font-sans mt-1 font-semibold flex items-center gap-1">
                        <AlertTriangle className="h-3.5 w-3.5 shrink-0" />{t("Data fora da janela PITR disponível!")}</p>
                    )}
                  </div>
                </div>

                {restorePointMode === 'time' && (
                  <div className="mt-4 rounded-xl border border-white/5 bg-slate-900/60 p-4 space-y-4">
                    <div className="flex items-center justify-between">
                      <h4 className="text-xs font-semibold uppercase tracking-wider text-slate-300">{t("Timeline de Integridade —")} {referenceDate.toLocaleDateString(locale)}
                      </h4>
                      {cursorPct !== null && (
                        <span className="text-[10px] text-primary-400 font-mono">{t("Selecionado:")} {referenceDate.toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit' })}
                        </span>
                      )}
                    </div>

                    <div
                      ref={timelineRef}
                      onMouseDown={handleMouseDown}
                      onMouseMove={handleMouseMove}
                      onMouseUp={handleMouseUpOrLeave}
                      onMouseLeave={handleMouseUpOrLeave}
                      onTouchStart={handleTouchStart}
                      onTouchMove={handleTouchMove}
                      onTouchEnd={handleMouseUpOrLeave}
                      className="relative w-full h-8 rounded-lg bg-emerald-950/20 border border-emerald-500/30 shadow-[0_0_15px_rgba(16,185,129,0.05)] overflow-hidden cursor-crosshair select-none"
                    >
                      <div className="absolute inset-0 bg-gradient-to-r from-emerald-600/10 to-teal-600/10" />

                      {dayGaps.map((gap) => (
                        <div
                          key={gap.id}
                          className="group absolute top-0 bottom-0 bg-gradient-to-r from-red-600/80 to-rose-600/80 border-l border-r border-red-500 shadow-[0_0_10px_rgba(239,68,68,0.4)] cursor-help transition-all hover:from-red-500 hover:to-rose-500"
                          style={{
                            left: `${gap.startPct}%`,
                            width: `${gap.widthPct}%`,
                            minWidth: '4px',
                          }}
                        >
                          <div className="absolute bottom-full left-1/2 -translate-x-1/2 mb-2 hidden group-hover:flex flex-col items-center z-30 w-64 pointer-events-none">
                            <div className="bg-slate-950/95 border border-red-500/40 rounded-lg p-2.5 shadow-2xl text-xs text-slate-200 space-y-1">
                              <p className="font-semibold text-red-400 flex items-center gap-1">
                                <AlertTriangle className="h-3.5 w-3.5" /> {t("Gap Detectado")}</p>
                              <p className="text-[10px] text-slate-400 font-mono">
                                {gap.startAt.toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit' })} - {gap.endAt.toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit' })}
                              </p>
                              <p className="leading-snug">{gap.reason}</p>
                            </div>
                            <div className="w-2.5 h-2.5 bg-slate-950 border-r border-b border-red-500/40 rotate-45 -mt-1.5" />
                          </div>
                        </div>
                      ))}

                      {cursorPct !== null && (
                        <div
                          className={`absolute top-0 bottom-0 w-0.5 shadow-lg z-10 transition-all duration-75 before:content-[''] before:absolute before:-top-1 before:left-1/2 before:-translate-x-1/2 before:w-2 before:h-2 before:rotate-45 ${activeGap ? "bg-red-500 shadow-[0_0_8px_#ef4444] before:bg-red-500 animate-pulse" : "bg-yellow-400 shadow-[0_0_8px_#facc15] before:bg-yellow-400"}`}
                          style={{ left: `${cursorPct}%` }}
                        />
                      )}
                    </div>

                    <div className="relative w-full flex justify-between px-1 text-[10px] text-slate-500 font-mono">
                      <span>00:00</span>
                      <span>04:00</span>
                      <span>08:00</span>
                      <span>12:00</span>
                      <span>16:00</span>
                      <span>20:00</span>
                      <span>23:59</span>
                    </div>

                    <div className="flex gap-4 items-center justify-start text-[10px] text-slate-400 pt-1">
                      <div className="flex items-center gap-1.5">
                        <span className="w-3 h-3 rounded bg-purple-600/30 border border-purple-500/40 inline-block" />
                        <span>{t("Saudável (Backup e Logs OK)")}</span>
                      </div>
                      <div className="flex items-center gap-1.5">
                        <span className="w-3 h-3 rounded bg-red-600/80 border border-red-500 inline-block" />
                        <span>{t("Gap de Integridade (Recuperação Impossível)")}</span>
                      </div>
                    </div>
                  </div>
                )}

                {isRestorePointBlocked && activeGap && (
                  <div className="rounded-xl border border-red-500/30 bg-red-500/10 p-4 mt-4 animate-shake">
                    <div className="flex items-start gap-3 text-red-200">
                      <AlertTriangle className="h-5 w-5 text-red-400 shrink-0 mt-0.5" />
                      <div>
                        <p className="font-semibold text-red-300">{t("Recuperação Impossível neste Período")}</p>
                        <p className="text-xs text-red-100/80 mt-1 font-medium">
                          {activeGap.reason}
                        </p>
                        <p className="text-[10px] text-slate-400 mt-2 font-mono">{t("Intervalo comprometido:")} {new Date(activeGap.startAt).toLocaleString(locale)} {t("até")} {new Date(activeGap.endAt).toLocaleString(locale)}
                        </p>
                      </div>
                    </div>
                  </div>
                )}
              </div>
            )}

            {step === 2 && (
              <div className="space-y-4 animate-fade-in">
                <Input
                  label={t("Nome do Branch")}
                  placeholder={t("opcional, ex: fix-bug-123")}
                  value={form.targetName}
                  onChange={(e) => setForm({ ...form, targetName: e.target.value })}
                />

                <div className="space-y-4 rounded-xl border border-white/5 bg-white/[0.02] p-4">
                  <p className="text-xs text-slate-400">{t("O modo")} <strong className="font-semibold text-slate-300">Branch</strong> {t("cria automaticamente um contêiner Docker isolado com perfil leve. Depois da validação, ele pode ser promovido para principal com perfil de produção.")}</p>
                  <div className="grid gap-4 md:grid-cols-3">
                      <Input
                        label={t("Nome do banco")}
                        placeholder={db?.databaseName || getEngineDefaultDb(db?.engine)}
                        value={form.branchDatabaseName}
                        onChange={(e) => setForm({ ...form, branchDatabaseName: e.target.value })}
                        tooltip={t("Opcional. Se diferente do banco original, o branch cria um novo database copiando o banco restaurado.")}
                      />
                      <Input
                        label={t("Usuário")}
                        placeholder={getEngineDefaultUser(db?.engine)}
                        value={form.branchUsername}
                        onChange={(e) => setForm({ ...form, branchUsername: e.target.value })}
                        tooltip={t("Opcional. Se informado, o usuário será criado ou atualizado no branch.")}
                      />
                      <Input
                        label={t("Senha")}
                        type="password"
                        placeholder="••••••••"
                        value={form.branchPassword}
                        onChange={(e) => setForm({ ...form, branchPassword: e.target.value })}
                        minLength={minBranchPasswordLength}
                        autoComplete="new-password"
                        error={branchPasswordError ?? undefined}
                        tooltip={t("Opcional. Se vazio, será usada a senha padrão do branch local.")}
                      />
                    </div>
                  </div>
              </div>
            )}

            {step === 3 && (
              <div className="space-y-4 animate-fade-in">
                <div className="rounded-xl border border-amber-400/30 bg-amber-500/10 p-4">
                  <div className="flex items-start gap-3">
                    <AlertTriangle className="mt-0.5 h-5 w-5 text-amber-300" />
                    <div>
                      <p className="font-medium text-amber-200">{t("Aviso de Segurança")}</p>
                      <p className="text-sm text-amber-100/80">{t("Esta restauração criará um novo clone isolado. O banco de dados original nunca será sobrescrito.")}</p>
                      <label className="mt-3 flex items-center gap-2 text-sm text-amber-100">
                        <input
                          type="checkbox"
                          checked={confirmed}
                          onChange={(e) => setConfirmed(e.target.checked)}
                          disabled={isInteractionLocked}
                          className="rounded border-amber-300 bg-slate-950"
                        />{t("Entendo e quero prosseguir")}</label>
                    </div>
                  </div>
                </div>


              </div>
            )}
            </fieldset>

            <div className="relative z-10 flex flex-wrap gap-3 pt-4 border-t border-white/10 pointer-events-auto">
              {step > 1 && (
                <Button type="button" variant="ghost" onClick={() => setStep((step - 1) as 1 | 2 | 3)}>{t("Voltar")}</Button>
              )}
              {step < 3 && (
                <Button
                  type="button"
                   disabled={(step === 1 && (isRestorePointBlocked || (restorePointMode === 'backup' && !selectedBackup))) || (step === 2 && !!branchPasswordError)}
                  onClick={() => setStep((step + 1) as 1 | 2 | 3)}
                >{t("Avançar")}</Button>
              )}

              {step === 3 && (restorePointMode === 'latest' || restorePointMode === 'time') && (
                <Button type="button" variant="secondary" isLoading={validateRestore.isPending} disabled={isInteractionLocked || isRestorePointBlocked} onClick={runValidation}>{t("Validar Restore")}</Button>
              )}
              {step === 3 && (
                <Button
                  type="submit"
                  className="relative z-10 pointer-events-auto"
                  isLoading={isInteractionLocked}
                  disabled={isInteractionLocked}
                >
                  {submitLabel}
                </Button>
              )}
            </div>

            {(restoreJobId || validationJobId) && (
              <div className="space-y-2 rounded-lg border border-white/10 p-4">
                <div className="flex items-center justify-between">
                  <span>{validationJobId ? t("Validação de restore") : t("Status do restore")}</span>
                  {displayedJob && <StatusBadge status={displayedJob.status} />}
                </div>
                {displayedJob?.errorMessage && <p className="text-sm text-rose-300">{displayedJob.errorMessage}</p>}
              </div>
            )}
          </form>
        </CardContent>
      </Card>
    </div>
  );
}
