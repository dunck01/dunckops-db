import { useEffect, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ShieldCheck } from 'lucide-react';
import { api } from '../lib/api';
import { t } from '../lib/i18n';
import { formatDate } from '../lib/utils';
import { getApiErrorMessage } from '../lib/apiError';
import { Card, CardContent, CardHeader, CardTitle } from './ui/Card';
import { Button } from './ui/Button';
import { Input } from './ui/Input';
import { Select } from './ui/Select';
import { StatusBadge } from './ui/StatusBadge';

type Schedule = 'daily' | 'weekly' | 'manual' | 'cron';
interface VerificationRun { jobId: string; status: string; phase?: string | null; error?: string | null; createdAt: string; finishedAt?: string | null }
interface VerificationView { schedule: Schedule; cron?: string | null; nextAtUtc?: string | null; lastVerifiedAtUtc?: string | null; runs: VerificationRun[]; gfsDaily?: number | null; gfsWeekly?: number | null; gfsMonthly?: number | null; gfsHourly?: number | null; gfsYearly?: number | null; maxBackupMiB?: number | null }

// Recurring restore proof for native engines: a new snapshot is restored in isolation and checked by fingerprint.
export function NativeVerificationPanel({ databaseId, canManage }: { databaseId: string; canManage: boolean }) {
  const qc = useQueryClient();
  const key = ['native-verification', databaseId];
  const { data } = useQuery({
    queryKey: key,
    queryFn: async () => (await api.get<VerificationView>(`/databases/${databaseId}/native-verification`)).data,
    refetchInterval: (query) => query.state.data?.runs.some(r => r.status === 'pending' || r.status === 'running') ? 5000 : 60000,
  });
  const [schedule, setSchedule] = useState<Schedule>('daily');
  const [cron, setCron] = useState('');
  const [gfs, setGfs] = useState(false);
  const [daily, setDaily] = useState(7);
  const [weekly, setWeekly] = useState(4);
  const [maxBackupMiB, setMaxBackupMiB] = useState('');
  const [hourly, setHourly] = useState(0);
  const [yearly, setYearly] = useState(0);
  const [monthly, setMonthly] = useState(0);
  const [error, setError] = useState('');
  // Sync only when the saved settings change: polling during a run returns new objects and must not wipe unsaved edits.
  const saved = data ? [data.schedule, data.gfsDaily ?? null, data.gfsWeekly ?? null, data.gfsMonthly ?? null, data.gfsHourly ?? null, data.gfsYearly ?? null, data.cron ?? null, data.maxBackupMiB ?? null] as const : null;
  const savedKey = saved ? JSON.stringify(saved) : '';
  useEffect(() => {
    if (!saved) return;
    const [savedSchedule, savedDaily, savedWeekly, savedMonthly, savedHourly, savedYearly, savedCron, savedLimit] = saved;
    setSchedule(savedSchedule);
    setMaxBackupMiB(savedLimit?.toString() ?? '');
    setCron(savedCron ?? '');
    setHourly(savedHourly ?? 0);
    setYearly(savedYearly ?? 0);
    setGfs(savedDaily != null);
    if (savedDaily != null) { setDaily(savedDaily); setWeekly(savedWeekly ?? 0); setMonthly(savedMonthly ?? 0); }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [savedKey]);

  const save = useMutation({
    mutationFn: async () => api.put(`/databases/${databaseId}/native-verification/schedule`,
      { schedule, maxBackupMiB: maxBackupMiB ? Number(maxBackupMiB) : null, cron: schedule === 'cron' ? cron : null, gfsDaily: gfs ? daily : null, gfsWeekly: gfs ? weekly : null, gfsMonthly: gfs ? monthly : null, gfsHourly: gfs ? hourly : null, gfsYearly: gfs ? yearly : null }),
    onSuccess: () => { setError(''); qc.invalidateQueries({ queryKey: key }); },
    onError: (e) => setError(getApiErrorMessage(e)),
  });
  const runNow = useMutation({
    mutationFn: async () => api.post(`/databases/${databaseId}/native-verification`),
    onSuccess: () => { setError(''); qc.invalidateQueries({ queryKey: key }); },
    onError: (e) => setError(getApiErrorMessage(e)),
  });
  const running = data?.runs.some(r => r.status === 'pending' || r.status === 'running') ?? false;

  return (
    <Card>
      <CardHeader><CardTitle>{t('Verificação recorrente de restore')}</CardTitle></CardHeader>
      <CardContent className="space-y-4">
        <p className="text-sm text-slate-400">{t('Um snapshot novo é restaurado em ambiente isolado. Consulte a prova no alerta da verificação. A coleta de log continua rodando.')}</p>
        <p>{data?.lastVerifiedAtUtc ? t('Último snapshot verificado: {{v0}}', { v0: formatDate(data.lastVerifiedAtUtc) }) : t('Nenhum snapshot verificado ainda.')}</p>
        {data?.nextAtUtc && <p>{t('Próxima execução (horário local): {{v0}}', { v0: formatDate(data.nextAtUtc) })}</p>}
        {canManage && (
          <div className="grid gap-3 md:grid-cols-2">
            <Select label={t('Frequência')} value={schedule} onChange={e => setSchedule(e.target.value as Schedule)} showOptionalLabel={false}
              options={[{ value: 'daily', label: t('Diária') }, { value: 'weekly', label: t('Semanal') }, { value: 'manual', label: t('Só manual') }, { value: 'cron', label: t('Cron') }]} />
            {schedule === 'cron' && <Input label={t('Expressão cron (UTC)')} value={cron} maxLength={120} placeholder="0 3 * * *" onChange={e => setCron(e.target.value)} required />}
            <label className="flex items-center gap-2 self-end pb-2 text-sm text-slate-200">
              <input type="checkbox" checked={gfs} onChange={e => setGfs(e.target.checked)} />
              {t('Retenção GFS dos snapshots verificados')}
            </label>
            <div>
              <Input type="number" min={1} label={t('Limite por backup (MiB)')} value={maxBackupMiB} onChange={e => setMaxBackupMiB(e.target.value)} />
              <p className="mt-1 text-xs text-slate-400">{t('Vazio não limita. Acima deste tamanho, a expiração fica suspensa e o alerta indica o backup e como retomar.')}</p>
            </div>
            {gfs && <>
              <Input type="number" min={1} max={90} label={t('Diários')} value={daily} onChange={e => setDaily(Number(e.target.value))} showOptionalLabel={false} />
              <Input type="number" min={0} max={52} label={t('Semanais')} value={weekly} onChange={e => setWeekly(Number(e.target.value))} showOptionalLabel={false} />
              <Input type="number" min={0} max={36} label={t('Mensais')} value={monthly} onChange={e => setMonthly(Number(e.target.value))} showOptionalLabel={false} />
              <Input type="number" min={0} max={168} label={t('Horários')} value={hourly} onChange={e => setHourly(Number(e.target.value))} showOptionalLabel={false} />
              <Input type="number" min={0} max={10} label={t('Anuais')} value={yearly} onChange={e => setYearly(Number(e.target.value))} showOptionalLabel={false} />
              <p className="self-end pb-2 text-xs text-slate-400">{t('O prazo do plano se aplica enquanto a retenção estiver ativa. A base da cadeia em uso é preservada.')}</p>
            </>}
          </div>
        )}
        {error && <p className="text-sm text-rose-300">{error}</p>}
        {canManage && (
          <div className="flex flex-wrap gap-2">
            <Button variant="secondary" onClick={() => save.mutate()} isLoading={save.isPending}>{t('Salvar')}</Button>
            <Button onClick={() => runNow.mutate()} isLoading={runNow.isPending} disabled={running}>
              <ShieldCheck className="mr-2 h-4 w-4" />{t('Verificar agora')}</Button>
          </div>
        )}
        <div className="space-y-2">
          <p className="text-sm font-medium text-slate-200">{t('Últimas verificações')}</p>
          {!data?.runs.length && <p className="text-sm text-slate-500">{t('Nenhuma verificação recorrente ainda.')}</p>}
          {data?.runs.map(run => (
            <div key={run.jobId} className="flex flex-wrap items-center gap-2 rounded-lg border border-white/10 p-2 text-sm">
              <StatusBadge status={run.status} />
              <span>{formatDate(run.createdAt)}</span>
              {run.status === 'completed' && <span className="text-emerald-300">{t('Restore verificado')}</span>}
              {run.error && <span className="text-rose-300">{run.error}</span>}
            </div>
          ))}
        </div>
      </CardContent>
    </Card>
  );
}
