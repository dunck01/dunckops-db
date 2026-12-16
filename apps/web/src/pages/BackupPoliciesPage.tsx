import { t, locale } from '../lib/i18n';
import { useState } from 'react';

import { Card, CardContent, CardHeader, CardTitle } from '../components/ui/Card';
import { Button } from '../components/ui/Button';
import { Input } from '../components/ui/Input';
import { Select } from '../components/ui/Select';
import { useBackupPolicies, useSaveBackupPolicy } from '../hooks/useOperational';
import { useAllDatabases } from '../hooks/useDatabases';
import { useProjects } from '../hooks/useProjects';
import { FormAlert } from '../components/ui/FormAlert';
import { EmptyState } from '../components/ui/EmptyState';
import { useToast } from '../contexts/ToastContext';
import { getApiErrorMessage } from '../lib/apiError';
import { CalendarClock } from 'lucide-react';


type PolicyScope = 'global' | 'project' | 'database';

const schedulePresets = [
  { value: 'manual', label: 'Manual' },
  { value: '0 2 * * *', label: t("Diariamente as 02:00") },
  { value: '0 */6 * * *', label: t("A cada 6 horas") },
  { value: '0 3 * * 0', label: t("Semanalmente aos domingos") },
];

const scheduleOptions = [
  ...schedulePresets,
  { value: 'custom', label: t("Cron personalizado") },
];

const isValidSchedule = (schedule: string) => {
  if (schedule === 'manual') return true;
  return schedule.trim().split(/\s+/).length === 5;
};

const parseCronField = (field: string, min: number, max: number) => {
  if (field === '*') return null;
  if (field.startsWith('*/')) {
    const step = Number(field.slice(2));
    if (!Number.isInteger(step) || step < 1) return undefined;
    return Array.from({ length: max - min + 1 }, (_, index) => min + index).filter((value) => value % step === 0);
  }

  const values = field.split(',').map(Number);
  if (values.some((value) => !Number.isInteger(value) || value < min || value > max)) return undefined;
  return values;
};

const matchesField = (value: number, allowed: number[] | null | undefined) => allowed === null || allowed?.includes(value);

const getNextRuns = (schedule: string, count = 3) => {
  if (schedule === 'manual' || !isValidSchedule(schedule)) return [];

  const [minuteField, hourField, dayField, monthField, weekDayField] = schedule.trim().split(/\s+/);
  const minutes = parseCronField(minuteField, 0, 59);
  const hours = parseCronField(hourField, 0, 23);
  const days = parseCronField(dayField, 1, 31);
  const months = parseCronField(monthField, 1, 12);
  const weekDays = parseCronField(weekDayField, 0, 6);

  if ([minutes, hours, days, months, weekDays].some((field) => field === undefined)) return [];

  const runs: Date[] = [];
  const cursor = new Date();
  cursor.setSeconds(0, 0);
  cursor.setMinutes(cursor.getMinutes() + 1);
  const deadline = new Date(cursor);
  deadline.setFullYear(deadline.getFullYear() + 1);

  while (runs.length < count && cursor <= deadline) {
    if (
      matchesField(cursor.getMinutes(), minutes) &&
      matchesField(cursor.getHours(), hours) &&
      matchesField(cursor.getDate(), days) &&
      matchesField(cursor.getMonth() + 1, months) &&
      matchesField(cursor.getDay(), weekDays)
    ) {
      runs.push(new Date(cursor));
    }

    cursor.setMinutes(cursor.getMinutes() + 1);
  }

  return runs;
};

const formatNextRuns = (schedule: string) => {
  if (schedule === 'manual') return t("Execução manual, sem agendamento automático.");

  const runs = getNextRuns(schedule);
  if (!runs.length) return t("Cron aceito, mas a prévia automática não cobre esta expressão.");

  return runs.map((date) => date.toLocaleString(locale, { dateStyle: 'short', timeStyle: 'short' })).join(' · ');
};

export function BackupPoliciesPage() {

  const { data: policies, isLoading: policiesLoading, isError: policiesError } = useBackupPolicies();
  const { data: projects, isLoading: projectsLoading, isError: projectsError } = useProjects();
  const { data: databases, isLoading: databasesLoading, isError: databasesError } = useAllDatabases();
  const save = useSaveBackupPolicy();
  const { success, error: toastError } = useToast();
  const [scope, setScope] = useState<PolicyScope>('global');
  const [error, setError] = useState<string | null>(null);
  const [form, setForm] = useState({
    schedule: 'manual',
    retentionMode: 'count' as 'count' | 'days' | 'hours',
    retentionValue: 7,
    pitrEnabled: true,
    walIntervalSeconds: 300,
    autoHealOnValidationFailure: true,
    projectId: '',
    databaseInstanceId: '',
  });

  const selectedProjectId = scope === 'project' || scope === 'database' ? form.projectId : '';
  const availableDatabases = (databases?.items || []).filter((database) => !selectedProjectId || database.projectId === selectedProjectId);
  const projectOptions = [
    { value: '', label: t("Selecione um projeto") },
    ...(projects?.items || []).map((project) => ({ value: project.id, label: project.name })),
  ];
  const databaseOptions = [
    { value: '', label: t("Selecione um banco") },
    ...availableDatabases.map((database) => ({ value: database.id, label: `${database.name} (${database.engine})` })),
  ];

  const getProjectName = (projectId: string | null) => projects?.items?.find((project) => project.id === projectId)?.name || projectId;
  const getDatabaseName = (databaseId: string | null) => databases?.items?.find((database) => database.id === databaseId)?.name || databaseId;
  const selectedScheduleOption = schedulePresets.some((option) => option.value === form.schedule) ? form.schedule : 'custom';

  const submit = (e: React.FormEvent) => {
    e.preventDefault();
    setError(null);
    const retentionValue = Number(form.retentionValue);
    const walIntervalSeconds = Number(form.walIntervalSeconds);

    if (!isValidSchedule(form.schedule)) {
      setError(t("Use \"manual\" ou uma expressão cron com 5 campos."));
      return;
    }

    if (scope === 'project' && !form.projectId) {
      setError(t("Selecione o projeto que receberá esta política."));
      return;
    }

    if (scope === 'database' && !form.databaseInstanceId) {
      setError(t("Selecione o banco que receberá esta política."));
      return;
    }

    if (!Number.isFinite(retentionValue) || retentionValue < 1) {
      setError(t("O valor de retenção precisa ser maior que zero."));
      return;
    }

    if (!Number.isFinite(walIntervalSeconds) || walIntervalSeconds < 30 || walIntervalSeconds > 86400) {
      setError(t("O intervalo de arquivamento de logs precisa estar entre 30 e 86400 segundos."));
      return;
    }

    save.mutate(
      {
        ...form,
        projectId: scope === 'project' || scope === 'database' ? form.projectId || null : null,
        databaseInstanceId: scope === 'database' ? form.databaseInstanceId || null : null,
        retentionValue,
        walIntervalSeconds,
      },
      {
        onSuccess: () => {
          success(t("Política salva"), t("A agenda de retenção foi atualizada."));
        },
        onError: (error) => toastError(t("Erro ao salvar política"), getApiErrorMessage(error, t("Verifique os dados e tente novamente."))),
      }
    );
  };

  const updateScope = (nextScope: PolicyScope) => {
    setScope(nextScope);
    setForm((current) => ({
      ...current,
      projectId: nextScope === 'global' ? '' : current.projectId,
      databaseInstanceId: nextScope === 'database' ? current.databaseInstanceId : '',
    }));
  };

  return (
    <div className="space-y-6">
      <div>
        <h2 className="text-2xl font-bold text-slate-50">{t("Políticas de Retenção")}</h2>
        <p className="text-sm text-slate-300">{t("Defina regras de retenção globais, por projeto ou por banco sem depender de IDs manuais.")}</p>
      </div>

      {(policiesLoading || projectsLoading || databasesLoading) && (
        <div className="rounded-xl border border-white/10 bg-white/[0.03] px-4 py-8 text-center text-sm text-slate-400">{t("Carregando políticas e escopos...")}</div>
      )}

      {(policiesError || projectsError || databasesError) && (
        <div className="rounded-xl border border-red-400/30 bg-red-500/10 px-4 py-3 text-sm text-red-200">{t("Erro ao carregar políticas de backup.")}</div>
      )}

      <Card>
        <CardHeader>
          <CardTitle>{t("Nova política")}</CardTitle>
          <p className="text-sm text-slate-400">{t("Políticas mais específicas substituem o padrão global para o banco selecionado.")}</p>
        </CardHeader>
        <CardContent>
          <form onSubmit={submit} className="grid gap-4 md:grid-cols-2">
            <Select label={t("Escopo")} value={scope} onChange={(e) => updateScope(e.target.value as PolicyScope)} options={[{ value: 'global', label: t("Global: todos os bancos") }, { value: 'project', label: t("Projeto específico") }, { value: 'database', label: t("Banco específico") }]} />
            <Select label={t("Agenda")} value={selectedScheduleOption} onChange={(e) => setForm({ ...form, schedule: e.target.value === 'custom' ? '' : e.target.value })} options={scheduleOptions} />
            {selectedScheduleOption === 'custom' && <Input label={t("Cron personalizado")} value={form.schedule} onChange={(e) => setForm({ ...form, schedule: e.target.value })} required tooltip={t("Use cron com 5 campos, por exemplo: 0 2 * * *.")} />}
            {(scope === 'project' || scope === 'database') && <Select label={t("Projeto")} value={form.projectId} onChange={(e) => setForm({ ...form, projectId: e.target.value, databaseInstanceId: '' })} options={projectOptions} required />}
            {scope === 'database' && <Select label={t("Banco")} value={form.databaseInstanceId} onChange={(e) => setForm({ ...form, databaseInstanceId: e.target.value })} options={databaseOptions} required />}
            <Select label={t("Modo de Retenção")} value={form.retentionMode} onChange={(e) => setForm({ ...form, retentionMode: e.target.value as 'count' | 'days' | 'hours' })} options={[{ value: 'count', label: t("Manter N backups full") }, { value: 'days', label: t("Manter N dias") }, { value: 'hours', label: t("Manter N horas") }]} />
            <div>
              <Input label={t("Valor")} type="number" min={1} value={form.retentionValue} onChange={(e) => setForm({ ...form, retentionValue: Number(e.target.value) })} required />
            </div>
            <Input label={t("Intervalo de arquivamento de logs (segundos)")} type="number" min={30} max={86400} value={form.walIntervalSeconds} onChange={(e) => setForm({ ...form, walIntervalSeconds: Number(e.target.value) })} required />
            <div className="flex flex-col gap-2 md:col-span-2">
              <label className="flex items-center gap-2 text-sm text-slate-200">
                <input type="checkbox" checked={form.pitrEnabled} onChange={(e) => setForm({ ...form, pitrEnabled: e.target.checked })} /> {t("PITR habilitado")}</label>
              {form.pitrEnabled && (
                <label className="flex items-center gap-2 text-sm text-slate-200 ml-4 animate-in fade-in slide-in-from-left-2 duration-200">
                  <input type="checkbox" checked={form.autoHealOnValidationFailure} onChange={(e) => setForm({ ...form, autoHealOnValidationFailure: e.target.checked })} /> {t("Auto-Healing: Disparar novo backup se a validação de restore falhar")}</label>
              )}
            </div>
            <div className="rounded-xl border border-white/10 bg-white/[0.03] p-3 text-xs text-slate-400 md:col-span-2">{t("Esta regra será aplicada a:")} <span className="font-medium text-slate-200">{scope === 'global' ? t("todos os bancos") : scope === 'project' ? getProjectName(form.projectId) || t("projeto selecionado") : getDatabaseName(form.databaseInstanceId) || t("banco selecionado")}</span>.
              <div className="mt-2 flex items-start gap-2 text-slate-300">
                <CalendarClock className="mt-0.5 h-3.5 w-3.5 text-primary-300" />
                <span>{t("Próximas execuções:")} {formatNextRuns(form.schedule)}</span>
              </div>
            </div>
            {error && <FormAlert variant="error" className="md:col-span-2">{error}</FormAlert>}
            {save.isError && <FormAlert variant="error" title={t("Não foi possível salvar")} className="md:col-span-2">{getApiErrorMessage(save.error, t("Verifique os dados e tente novamente."))}</FormAlert>}
            {save.isSuccess && <FormAlert variant="success" className="md:col-span-2">{t("Política salva com sucesso.")}</FormAlert>}
            <div className="md:col-span-2 md:text-right"><Button type="submit" isLoading={save.isPending}>{t("Salvar política")}</Button></div>
          </form>
        </CardContent>
      </Card>

      <Card>
        <CardHeader><CardTitle>{t("Políticas Ativas")}</CardTitle></CardHeader>
        <CardContent>
          {!policies?.length ? <EmptyState icon={CalendarClock} title={t("Nenhuma política cadastrada")} description={t("Crie uma política global, por projeto ou por banco para automatizar retenção e PITR.")} /> : (
            <div className="space-y-2">
              {policies.map((policy) => (
                <div key={policy.id} className="rounded-lg border border-white/10 bg-white/[0.03] px-4 py-3">
                  <p className="font-medium text-slate-100">{formatScope(policy.projectId, policy.databaseInstanceId, getProjectName, getDatabaseName)}</p>
                  <p className="mt-1 text-sm text-slate-300">{policy.schedule} · {policy.retentionMode === 'count' ? t("{{v0}} backups full", { v0: policy.retentionValue }) : policy.retentionMode === 'hours' ? t("{{v0}} horas", { v0: policy.retentionValue }) : t("{{v0}} dias", { v0: policy.retentionValue })}</p>
                  <p className="text-xs text-slate-400">
                    PITR {policy.pitrEnabled ? t("ativo") : t("inativo")} {t("· Log a cada")} {policy.walIntervalSeconds}s
                    {policy.pitrEnabled && t(" · Auto-Healing: {{v0}}", { v0: policy.autoHealOnValidationFailure ? t("ativo") : t("inativo") })}
                  </p>
                  <p className="mt-2 text-xs text-primary-200">{t("Próximas execuções:")} {formatNextRuns(policy.schedule)}</p>
                </div>
              ))}
            </div>
          )}
        </CardContent>
      </Card>
    </div>
  );
}

function formatScope(projectId: string | null, databaseId: string | null, getProjectName: (id: string | null) => string | null, getDatabaseName: (id: string | null) => string | null) {
  if (databaseId) return t("Banco: {{v0}}", { v0: getDatabaseName(databaseId) });
  if (projectId) return t("Projeto: {{v0}}", { v0: getProjectName(projectId) });
  return t("Global: todos os bancos");
}
