import { t } from '../lib/i18n';
import { useState } from 'react';
import { Card, CardContent, CardHeader, CardTitle } from '../components/ui/Card';
import { Button } from '../components/ui/Button';
import { Select } from '../components/ui/Select';
import { StatusBadge } from '../components/ui/StatusBadge';
import { useAcknowledgeAlert, useAlerts } from '../hooks/useOperational';
import { formatDate } from '../lib/utils';
import { useToast } from '../contexts/ToastContext';
import { getApiErrorMessage } from '../lib/apiError';
import { formatAlertMessage, formatAlertType } from '../lib/alertMessage';

export function AlertsPage() {
  const [filters, setFilters] = useState({ severity: '', type: '', status: 'pending' });
  const queryFilters = Object.fromEntries(Object.entries(filters).filter(([, value]) => value));
  const { data, isLoading, isError } = useAlerts(queryFilters);
  const acknowledge = useAcknowledgeAlert();
  const { success, error: toastError } = useToast();

  return (
    <div className="space-y-6">
      <div>
        <h2 className="text-2xl font-bold text-primary-400">{t("Alertas")}</h2>
        <p className="text-sm text-slate-300">{t("Gestão de alertas operacionais pendentes e reconhecidos.")}</p>
      </div>

      <Card>
        <CardContent className="grid gap-4 py-5 md:grid-cols-3">
          <Select label={t("Severidade")} value={filters.severity} onChange={(e) => setFilters({ ...filters, severity: e.target.value })} options={[{ value: '', label: t("Todas") }, { value: 'info', label: t("Info") }, { value: 'warning', label: t("Warning") }, { value: 'critical', label: t("Critical") }]} />
          <Select label={t("Tipo")} value={filters.type} onChange={(e) => setFilters({ ...filters, type: e.target.value })} options={[{ value: '', label: t("Todos") }, { value: 'backup_failed', label: t("Backup falhou") }, { value: 'backup_integrity_failed', label: t("Integridade do backup") }, { value: 'restore_validation_failed', label: t("Restore drill falhou") }, { value: 'storage_unhealthy', label: t("Storage inacessível") }, { value: 'replication_unhealthy', label: t("Réplica externa com falha") }, { value: 'pitr_compromised', label: t("PITR comprometido") }, { value: 'wal_archiver_stalled', label: t("Archiver com falha") }, { value: 'job_delayed', label: t("Job atrasado") }, { value: 'repeated_backup_failures', label: t("Falhas recorrentes de backup") }, { value: 'repeated_restore_failures', label: t("Falhas recorrentes de restore") }, { value: 'database_unavailable', label: t("Banco fora do ar") }]} />
          <Select label="Status" value={filters.status} onChange={(e) => setFilters({ ...filters, status: e.target.value })} options={[{ value: 'pending', label: t("Pendentes") }, { value: 'acknowledged', label: t("Reconhecidos") }, { value: 'resolved', label: t("Resolvidos") }, { value: '', label: t("Todos") }]} />
        </CardContent>
      </Card>

      <Card>
        <CardHeader><CardTitle>{t("Alertas (")}{data?.alerts.length ?? 0})</CardTitle></CardHeader>
        <CardContent>
          {isError ? <p className="text-red-300">{t("Erro ao carregar alertas. Tente novamente.")}</p> : isLoading ? <p className="text-slate-300">{t("Carregando...")}</p> : !data?.alerts.length ? <p className="text-slate-300">{t("Nenhum alerta encontrado.")}</p> : (
            <div className="space-y-2">
              {data.alerts.map((alert) => (
                <div key={alert.id} className="flex items-start justify-between rounded-lg border border-white/10 bg-white/[0.03] px-4 py-3">
                  <div>
                    <div className="flex items-center gap-2"><StatusBadge status={alert.severity} /><p className="font-medium text-slate-100">{formatAlertType(alert.type)}</p></div>
                    <p className="mt-1 text-sm text-slate-300">{formatAlertMessage(alert.type, alert.message)}</p>
                    <p className="mt-1 text-xs text-slate-400">{alert.resourceType} · {alert.resourceId.slice(0, 8)} · {formatDate(alert.createdAt)}</p>
                  </div>
                  {!alert.acknowledgedAt && <Button variant="secondary" isLoading={acknowledge.isPending} onClick={() => acknowledge.mutate(alert.id, {
                    onSuccess: () => { success(t("Alerta reconhecido!")); },
                    onError: (err: unknown) => { toastError(t("Erro ao reconhecer alerta"), getApiErrorMessage(err)); },
                  })}>{t("Reconhecer")}</Button>}
                </div>
              ))}
            </div>
          )}
        </CardContent>
      </Card>
    </div>
  );
}
