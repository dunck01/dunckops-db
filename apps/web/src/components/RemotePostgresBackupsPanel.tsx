import { useState } from 'react';
import { formatDate } from '../lib/utils';
import { isAxiosError } from 'axios';
import type { RemotePostgresBackup } from '@dunckops/contracts';
import { useRemotePostgresBackupAction, useRemotePostgresBackups } from '../hooks/useRemotePostgres';
import { Button } from './ui/Button';
import { createOperationId } from '../lib/createOperationId';
import { getApiErrorMessage } from '../lib/apiError';
import { t } from '../lib/i18n';
import { RemotePostgresRestoresPanel } from './RemotePostgresRestoresPanel';
import { RemotePostgresProtectionPanel } from './RemotePostgresProtectionPanel';
import { RemotePostgresRecoveryPanel } from './RemotePostgresRecoveryPanel';

function stateLabel(state: RemotePostgresBackup['state']) {
  switch (state) {
    case 'queued': return t('Backup enfileirado; sem despacho confirmado');
    case 'dispatching': return t('Backup despachado; resultado ainda não confirmado');
    case 'running': return t('Backup físico em execução');
    case 'completed': return t('Backup físico verificado na execução');
    case 'failed': return t('Execução de backup terminou sem sucesso; recursos preservados');
    case 'verification_required': return t('Backup anteriormente concluído não pôde ser confirmado; não usar para recuperação');
    default: return t('Resultado de backup incerto; somente reconciliar');
  }
}

export function RemotePostgresBackupsPanel({ serverId, provisionId }: { serverId: string; provisionId: string }) {
  const [open, setOpen] = useState(false);
  const [acknowledged, setAcknowledged] = useState(false);
  const storageKey = `dunckops.remote-postgres-backup-intent.${serverId}.${provisionId}`;
  const [intent, setIntent] = useState(() => {
    try {
      const saved = localStorage.getItem(storageKey);
      return { id: saved || createOperationId(), pending: !!saved, storageAvailable: true };
    } catch { return { id: createOperationId(), pending: false, storageAvailable: false }; }
  });
  const backups = useRemotePostgresBackups(serverId, provisionId, open);
  const action = useRemotePostgresBackupAction(serverId, provisionId);
  const items = backups.data?.items ?? [];
  const uncertain = intent.pending && !items.some(x => x.id === intent.id);
  const occupied = items.some(x => ['queued', 'dispatching', 'running', 'reconciliation_required'].includes(x.state));
  return <section className="space-y-3 border-t border-slate-700 pt-3">
    <Button type="button" variant="secondary" onClick={() => setOpen(!open)}>{t('Backups físicos locais')}</Button>
    {open && <>
      <p className="text-sm text-amber-200">{t('Backup físico do cluster PostgreSQL inteiro, com WAL necessário ao backup e verificação por pg_verifybackup. Volume local na mesma VPS, sem criptografia: não é cópia externa, WAL contínuo, PITR ou proteção contra perda da VPS. Restauração em destino isolado exige referência histórica dos dados fictícios.')}</p>
      <p className="text-xs text-slate-400">{t('Checkpoint gradual, limite de 64 MiB/s para dados (não limita WAL) e duração máxima de 45 minutos. Pode consumir CPU, disco e conexões de replicação. Recursos parciais são preservados; não há retry ou limpeza automática.')}</p>
      {backups.data && <p role="status">{backups.data.workerAvailable ? t('Executor dedicado de backup disponível') : t('Executor dedicado de backup indisponível; novas solicitações bloqueadas')}</p>}
      {backups.data && !backups.data.enabled && <p role="alert">{t('Backup físico remoto desabilitado neste ambiente.')}</p>}
      {backups.isError && <p role="alert">{getApiErrorMessage(backups.error)}</p>}
      {!intent.storageAvailable && <p role="alert">{t('Armazenamento do navegador indisponível. Não é possível registrar uma solicitação segura de backup.')}</p>}
      {uncertain && <p role="alert">{t('Solicitação de backup não confirmada. Atualize e confira o mesmo ID antes de qualquer nova solicitação.')} {intent.id}</p>}
      <label className="flex gap-2 text-sm"><input type="checkbox" checked={acknowledged} onChange={e => setAcknowledged(e.target.checked)} />
        {t('Autorizo o backup físico do cluster e reconheço custo de I/O, armazenamento local sem criptografia e ausência de PITR/DR.')}
      </label>
      <Button type="button" disabled={!acknowledged || !backups.data?.enabled || !backups.data.workerAvailable || backups.isError || backups.isFetching ||
        action.isPending || occupied || uncertain || !intent.storageAvailable} onClick={() => {
        const id = items.some(x => x.id === intent.id) ? createOperationId() : intent.id;
        try { localStorage.setItem(storageKey, id); }
        catch { setIntent({ id, pending: false, storageAvailable: false }); return; }
        setIntent({ id, pending: true, storageAvailable: true });
        action.mutate({ backupId: id, localStorageAcknowledged: true }, {
          onSuccess: () => {
            try { if (localStorage.getItem(storageKey) === id) localStorage.removeItem(storageKey); } catch { /* Keep known committed intent if storage is temporarily unavailable. */ }
            setIntent({ id: createOperationId(), pending: false, storageAvailable: true });
            setAcknowledged(false);
          },
          onError: err => {
            const code = isAxiosError(err) ? err.response?.data?.code : undefined;
            if (['remote_postgres.backup_worker_unavailable', 'remote_postgres.backup_conflict'].includes(code)) {
              // These admission errors occur before a new intent is committed. Network/unknown errors stay fenced.
              try { if (localStorage.getItem(storageKey) === id) localStorage.removeItem(storageKey); } catch { /* Never dispatch from error handling. */ }
              setIntent({ id, pending: false, storageAvailable: true });
            }
          },
        });
      }}>{t('Enfileirar backup físico local')}</Button>
      <Button type="button" variant="secondary" disabled={action.isPending || backups.isFetching} onClick={async () => {
        const result = await backups.refetch();
        if (result.data?.items.some(x => x.id === intent.id)) {
          try { if (localStorage.getItem(storageKey) === intent.id) localStorage.removeItem(storageKey); } catch { /* No dispatch from reconciliation. */ }
          setIntent({ id: createOperationId(), pending: false, storageAvailable: true });
        }
      }}>{t('Atualizar backups remotos')}</Button>
      {action.isError && <p role="alert">{getApiErrorMessage(action.error)}</p>}
      {items.map(backup => <article key={backup.id} className="space-y-1 rounded border border-slate-700 p-3 text-xs break-all">
        <p className="text-sm">{stateLabel(backup.state)}</p>
        <p>{t('Operação:')} {backup.id}</p>
        {backup.runtimeContainerId && <p>{t('Container de backup:')} {backup.runtimeContainerId}</p>}
        {backup.volumeName && <p>{t('Volume de backup na VPS:')} {backup.volumeName}</p>}
        {backup.manifestSha256 && <><p>SHA-256 (backup_manifest): {backup.manifestSha256}</p><p>{t('Bytes:')} {backup.sizeBytes} · {t('Arquivos:')} {backup.fileCount}</p></>}
        {backup.fixtureCapturedAtUtc && backup.fixtureRowCount !== null && backup.fixtureChecksumMd5 && <>
          <p>{t('Referência histórica dos dados fictícios:')} {backup.fixtureRowCount} · MD5: {backup.fixtureChecksumMd5}</p>
          <p>{t('Capturada antes do despacho:')} {formatDate(backup.fixtureCapturedAtUtc)}</p>
        </>}
        {backup.state !== 'queued' && <Button type="button" variant="secondary" disabled={action.isPending} onClick={() => action.mutate({ backupId: backup.id, reconcile: true })}>{t('Reconciliar backup sem reexecutar')}</Button>}
      </article>)}
      <RemotePostgresRestoresPanel serverId={serverId} provisionId={provisionId} completedBackups={items.filter(x => x.state === 'completed')} />
      <RemotePostgresProtectionPanel serverId={serverId} provisionId={provisionId} backups={items} />
      <RemotePostgresRecoveryPanel serverId={serverId} provisionId={provisionId} />
    </>}
  </section>;
}
