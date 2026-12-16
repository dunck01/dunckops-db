import { useState } from 'react';
import { formatDate } from '../lib/utils';
import { isAxiosError } from 'axios';
import type { RemotePostgresBackup } from '@dunckops/contracts';
import { useRemotePostgresProtections, useRemotePostgresProtectionAction } from '../hooks/useRemotePostgres';
import { Button } from './ui/Button';
import { createOperationId } from '../lib/createOperationId';
import { getApiErrorMessage } from '../lib/apiError';
import { t } from '../lib/i18n';

function stateLabel(state: string) {
  switch (state) {
    case 'queued': return t('Operação PostgreSQL enfileirada');
    case 'dispatching': return t('Coletor despachado; resultado ainda não confirmado');
    case 'collecting': return t('Recebendo WAL; continuidade para PITR não comprovada');
    case 'stopped': return t('Coletor parado; não há proteção contínua ativa');
    case 'stop_requested': return t('Parada solicitada; confirmar por reconciliação, sem repetir');
    case 'uploading': return t('Cópia externa em publicação; não repetir');
    case 'verified': return t('Objeto externo criptografado e autenticado');
    case 'verification_required': return t('Prova anterior não confirmada; verificação necessária');
    default: return t('Resultado incerto; preservar e reconciliar sem reexecutar');
  }
}

export function RemotePostgresProtectionPanel({ serverId, provisionId, backups }: {
  serverId: string; provisionId: string; backups: RemotePostgresBackup[];
}) {
  const [open, setOpen] = useState(false);
  const [storageId, setStorageId] = useState('');
  const [backupId, setBackupId] = useState('');
  const [acknowledged, setAcknowledged] = useState(false);
  const [copyAcknowledged, setCopyAcknowledged] = useState(false);
  const [stopAcknowledged, setStopAcknowledged] = useState(false);
  const key = `dunckops.remote-pg-protection.${serverId}.${provisionId}`;
  const [intent, setIntent] = useState(() => {
    try { return { id: localStorage.getItem(key) ?? createOperationId(), pending: !!localStorage.getItem(key), available: true }; }
    catch { return { id: createOperationId(), pending: false, available: false }; }
  });
  const [copyIntent, setCopyIntent] = useState(() => {
    try { return localStorage.getItem(key + '.copy') ?? ''; } catch { return ''; }
  });
  const [stopIntent, setStopIntent] = useState(() => {
    try { return localStorage.getItem(key + '.stop') ?? ''; } catch { return ''; }
  });
  const query = useRemotePostgresProtections(serverId, provisionId, open);
  const action = useRemotePostgresProtectionAction(serverId, provisionId);
  const row = query.data?.items[0];
  const uncertain = intent.pending && !query.data?.items.some(x => x.id === intent.id);
  const copyUncertain = copyIntent && !query.data?.items.some(x => x.archives.some(a => a.backupId === copyIntent));
  const allowed = query.data?.enabled && query.data.workerAvailable &&
    !query.isError && !query.isFetching && !action.isPending && intent.available;
  const eligible = backups.filter(x => x.state === 'completed' && row?.dispatchedAtUtc &&
    x.sizeBytes !== null && x.sizeBytes <= 480 * 1024 * 1024 && x.fileCount !== null && x.fileCount <= 16384 &&
    new Date(x.createdAt).getTime() >= new Date(row.dispatchedAtUtc).getTime() && !row.archives.some(a => a.backupId === x.id));

  return <section className="space-y-3 border-t border-slate-700 pt-3">
    <Button type="button" variant="secondary" onClick={() => setOpen(!open)}>{t('Coleta WAL e cópias externas')}</Button>
    {open && <>
      <p className="text-sm text-amber-200">{t('Coleta PostgreSQL com pg_receivewal, sem slot permanente e sem reiniciar a origem. A coleta não prova cobertura. PITR só é admitido na recuperação quando o LSN está na faixa verificada.')}</p>
      <p className="text-xs text-slate-400">{t('Limites atuais: seis horas, parada por monitor acima de 256 MiB de WAL local sem criptografia ou abaixo de 1 GiB livre. O monitor não substitui quota de disco. Sem reinício, limpeza ou repetição automática.')}</p>
      <p className="text-xs text-slate-400">{t('Segmentos WAL entre 1 e 64 MiB; cópia física externa deste lote exige PostgreSQL 17 e manifesto com identidade do cluster.')}</p>
      <p className="text-xs text-slate-400">{t('Objetos externos: HTTPS e AES-256-GCM; cópia individual limitada a 512 MiB. Chave protegida no controle; não é uma estratégia de recuperação de desastre. Autenticar objeto não comprova recuperação PostgreSQL ou continuidade WAL.')}</p>
      {query.isError && <p role="alert">{getApiErrorMessage(query.error)}</p>}
      {action.isError && <p role="alert">{getApiErrorMessage(action.error)}</p>}
      {query.data && !query.data.enabled && <p role="alert">{t('Coleta e cópia externa desabilitadas neste ambiente.')}</p>}
      {!intent.available && <p role="alert">{t('Armazenamento do navegador indisponível; novas mutações bloqueadas.')}</p>}
      {uncertain && <p role="alert">{t('Intenção de coleta não confirmada; não repetir.')} {intent.id}</p>}
      {(!row || row.state === 'stopped') && <div className="space-y-2">
        <label>{t('Storage S3 do projeto com HTTPS:')}
          <select aria-label={t('Storage S3 do projeto com HTTPS:')} value={storageId} onChange={e => setStorageId(e.target.value)} className="block bg-slate-800">
            <option value="">{t('Selecione storage externo')}</option>
            {query.data?.storages.map(x => <option key={x.id} value={x.id}>{x.name}</option>)}
          </select>
        </label>
        <label className="flex gap-2"><input type="checkbox" checked={acknowledged} onChange={e => setAcknowledged(e.target.checked)} />
          {t('Autorizo conexão de replicação PostgreSQL, volume local limitado e publicação criptografada no storage escolhido. Reconheço custos de I/O, possíveis lacunas e limites atuais.')}</label>
        <Button type="button" disabled={!allowed || !storageId || !acknowledged || uncertain} onClick={() => {
          const id = query.data?.items.some(x => x.id === intent.id) ? createOperationId() : intent.id;
          try { localStorage.setItem(key, id); } catch { setIntent({ ...intent, available: false }); return; }
          setIntent({ ...intent, id, pending: true });
          action.mutate({ protectionId: id, action: 'queue', storageConfigId: storageId }, {
            onSuccess: () => { setAcknowledged(false); },
            onError: error => {
              const code = isAxiosError(error) ? error.response?.data?.code : '';
              if (['remote_postgres.protection_conflict', 'remote_postgres.protection_storage_invalid', 'remote_postgres.protection_worker_unavailable'].includes(code)) {
                try { localStorage.removeItem(key); setIntent({ ...intent, id, pending: false }); } catch { /* Keep fence. */ }
              }
            },
          });
        }}>{t('Enfileirar coletor WAL')}</Button>
      </div>}
      <Button type="button" variant="secondary" disabled={query.isFetching || action.isPending} onClick={() => query.refetch()}>{t('Atualizar coleta e objetos externos')}</Button>
      {row && <article className="space-y-2 break-all text-xs">
        <p>{stateLabel(row.state)}</p><p>{t('Operação:')} {row.id}</p>
        <p>{t('Container:')} {row.runtimeContainerId}</p><p>{t('Volume de coleta na VPS:')} {row.volumeName}</p>
        <p>{t('Identificador do cluster:')} {row.systemIdentifier} · {t('Linha do tempo:')} {row.timeline} · {t('Bytes por segmento WAL:')} {row.walSegmentBytes}</p>
        <p>{t('Última observação:')} {formatDate(row.checkedAtUtc)}</p>
        <Button type="button" variant="secondary" disabled={action.isPending} onClick={() => action.mutate({ protectionId: row.id, action: 'reconcile' })}>{t('Reconciliar coleta e um objeto sem reexecutar')}</Button>
        {row.state === 'collecting' && <div>
          <label className="flex gap-2"><input type="checkbox" checked={stopAcknowledged} onChange={e => setStopAcknowledged(e.target.checked)} />
            {t('Autorizo parar somente este coletor WAL. A coleta será interrompida; volumes e objetos serão preservados.')}</label>
          <Button type="button" variant="secondary" disabled={!stopAcknowledged || action.isPending || stopIntent === row.id || !intent.available} onClick={() => {
            try { localStorage.setItem(key + '.stop', row.id); } catch { setIntent({ ...intent, available: false }); return; }
            setStopIntent(row.id);
            setStopAcknowledged(false);
            action.mutate({ protectionId: row.id, action: 'stop' });
          }}>{t('Solicitar parada do coletor sem remover dados')}</Button>
        </div>}
        <p>{t('Após iniciar a coleta, crie um novo backup físico e selecione-o para cópia externa. Backups anteriores não estabelecem base de continuidade.')}</p>
        {copyUncertain && <p role="alert">{t('Intenção de cópia não confirmada; não repetir.')} {copyIntent}</p>}
        <label>{t('Backup de origem:')}
          <select aria-label={t('Backup de origem:')} className="block bg-slate-800" value={backupId} onChange={e => setBackupId(e.target.value)}>
            <option value="">{t('Selecione backup após início da coleta')}</option>
            {eligible.map(x => <option key={x.id} value={x.id}>{x.id}</option>)}
          </select>
        </label>
        <label className="flex gap-2"><input type="checkbox" checked={copyAcknowledged} onChange={e => setCopyAcknowledged(e.target.checked)} />
          {t('Autorizo cópia externa criptografada deste backup, sem sobrescrever objetos existentes.')}</label>
        <Button type="button" disabled={!allowed || row.state !== 'collecting' || !copyAcknowledged || !eligible.some(x => x.id === backupId) || !!copyUncertain}
          onClick={() => {
            try { localStorage.setItem(key + '.copy', backupId); } catch { setIntent({ ...intent, available: false }); return; }
            setCopyIntent(backupId);
            action.mutate({ protectionId: row.id, action: 'archive-backup', backupId }, {
              onSuccess: () => {
                setCopyAcknowledged(false);
                try { localStorage.removeItem(key + '.copy'); setCopyIntent(''); } catch { /* Preserve uncertain fence. */ }
              },
              onError: error => {
                const code = isAxiosError(error) ? error.response?.data?.code : '';
                if (['remote_postgres.protection_conflict', 'remote_postgres.protection_worker_unavailable', 'remote_postgres.protection_manifest_version_unsupported',
                  'remote_postgres.protection_backup_size_unsupported'].includes(code)) {
                  try { localStorage.removeItem(key + '.copy'); setCopyIntent(''); } catch { /* Preserve fence. */ }
                }
              },
            });
          }}>{t('Enfileirar cópia externa deste backup')}</Button>
        {row.archives.map(x => <div key={x.id} className="rounded border border-slate-700 p-2">
          <p>{x.kind === 'wal' ? 'WAL' : t('Cópia física externa')} · {x.nativeName} · {stateLabel(x.state)}</p>
          <p>{x.objectKey}</p>
          {x.kind === 'base_backup' && <p>{t('SHA-256 do manifesto de origem:')} {x.bindingSha256}</p>}
          <p>{t('SHA-256 do arquivo TAR:')} {x.plainSha256}</p><p>{t('SHA-256 criptografado:')} {x.cipherSha256}</p>
          <p>{t('Bytes:')} {x.plainBytes} / {x.cipherBytes} · {formatDate(x.verifiedAtUtc)}</p>
        </div>)}
      </article>}
    </>}
  </section>;
}
