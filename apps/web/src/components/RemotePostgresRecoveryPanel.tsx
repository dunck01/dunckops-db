import { useState } from 'react';
import { isAxiosError, type AxiosRequestConfig } from 'axios';
import { useRemotePostgresRecovery } from '../hooks/useRemotePostgres';
import { Button } from './ui/Button';
import { createOperationId } from '../lib/createOperationId';
import { getApiErrorMessage } from '../lib/apiError';
import { api } from '../lib/api';
import { t } from '../lib/i18n';

export function RemotePostgresRecoveryPanel({ serverId, provisionId }: { serverId: string; provisionId: string }) {
  const [open, setOpen] = useState(false);
  const [target, setTarget] = useState('');
  const [lsn, setLsn] = useState('');
  const [archiveId, setArchiveId] = useState('');
  const [ack, setAck] = useState(false);
  const [pitrAck, setPitrAck] = useState(false);
  const [standbyAck, setStandbyAck] = useState(false);
  const [promoteAck, setPromoteAck] = useState(false);
  const [fenceAck, setFenceAck] = useState(false);
  const [retentionAck, setRetentionAck] = useState(false);
  const query = useRemotePostgresRecovery(serverId, provisionId, open);
  const data = query.data;
  const key = `dunckops.remote-pg-recovery.${serverId}.${provisionId}`;
  const post = async (path: string, body: object) => {
    await api.post(`/servers/${serverId}/remote-postgres/${provisionId}/${path}`, body, { _skipAuthRefresh: true } as AxiosRequestConfig & { _skipAuthRefresh: boolean });
    await query.refetch();
  };
  return <section className="space-y-3 border-t border-slate-700 pt-3">
    <Button type="button" variant="secondary" onClick={() => setOpen(!open)}>{t('Recuperação externa, PITR e espelho PostgreSQL')}</Button>
    {open && <>
      <p className="text-sm text-amber-200">{t('Restore externo e PITR usam somente objetos verificados. PITR por LSN é admitido apenas com cobertura contínua. Espelho é alimentado por WAL arquivado, sem slot e sem alterar a origem. Promoção não prova que a origem morreu.')}</p>
      <p className="text-xs text-slate-400">{t('Retenção automática só apaga objeto externo elegível, uma vez. Se o storage recusar DELETE, a ação fica bloqueada e não é repetida. Volumes locais não são apagados.')}</p>
      {query.isError && <p role="alert">{getApiErrorMessage(query.error)}</p>}
      {data && <article className="space-y-2 text-xs break-all">
        <p>{t('Cobertura:')} {data.coverage.status} · {t('Lacunas:')} {data.coverage.gapCount}</p>
        {data.bases.some(x => !x.startLsn) && <p role="alert">{t('Faixa WAL do manifesto ainda não foi lida. Atualize a coleta e aguarde antes de recuperar.')}</p>}
        <p>{t('LSN inicial:')} {data.coverage.startLsn ?? '—'} · {t('LSN coberto:')} {data.coverage.coveredUntilLsn ?? '—'}</p>
        <label>{t('Cópia física verificada:')}
          <select className="block bg-slate-800" value={archiveId} onChange={e => setArchiveId(e.target.value)} aria-label={t('Cópia física verificada:')}>
            <option value="">{t('Selecione a base verificada')}</option>
            {data.bases.filter(x => x.startLsn).map(x => <option key={x.id} value={x.id}>{x.backupId} · {x.startLsn}–{x.endLsn}</option>)}
          </select>
        </label>
        <input className="block bg-slate-800" aria-label={t('Nome do banco destino')} placeholder={t('Nome do banco destino')} value={target} onChange={e => setTarget(e.target.value)} />
        <input className="block bg-slate-800" aria-label={t('LSN alvo opcional')} placeholder={t('LSN alvo opcional')} value={lsn} onChange={e => setLsn(e.target.value)} />
        <label className="flex gap-2"><input type="checkbox" checked={ack} onChange={e => setAck(e.target.checked)} />{t('Autorizo cluster isolado a partir do objeto externo, sem tocar a origem.')}</label>
        <label className="flex gap-2"><input type="checkbox" checked={pitrAck} onChange={e => setPitrAck(e.target.checked)} />{t('Autorizo parar a recuperação no LSN informado, somente se a cobertura o contiver.')}</label>
        <Button type="button" disabled={!ack || !target || !archiveId || !data.workerAvailable} onClick={() => {
          const id = localStorage.getItem(key) ?? createOperationId();
          localStorage.setItem(key, id);
          void post(`recovery/${id}`, { archiveId, targetName: target, recoveryTargetLsn: lsn || null, isolatedRecoveryAcknowledged: true, pointInTimeAcknowledged: !lsn || pitrAck })
            .catch(error => { if (!isAxiosError(error)) return; });
        }}>{t('Enfileirar recuperação isolada')}</Button>
        <label className="flex gap-2"><input type="checkbox" checked={standbyAck} onChange={e => setStandbyAck(e.target.checked)} />{t('Autorizo espelho por WAL arquivado, sem slot e sem streaming contínuo.')}</label>
        <Button type="button" variant="secondary" disabled={!standbyAck || !target || !archiveId} onClick={() => {
          const id = createOperationId();
          void post(`standby/${id}`, { archiveId, targetName: target, archiveStandbyAcknowledged: true });
        }}>{t('Enfileirar espelho')}</Button>
        {data.standbys.filter(x => x.state === 'replaying').map(x => <div key={x.id}>
          <label className="flex gap-2"><input type="checkbox" checked={promoteAck} onChange={e => setPromoteAck(e.target.checked)} />{t('Autorizo promover somente este espelho. A origem não será parada.')}</label>
          <Button type="button" variant="secondary" disabled={!promoteAck} onClick={() => void post(`standby/${x.id}/promote`, { promotionAcknowledged: true })}>{t('Promover espelho')}</Button>
        </div>)}
        <label className="flex gap-2"><input type="checkbox" checked={retentionAck} onChange={e => setRetentionAck(e.target.checked)} />{t('Autorizo retenção de objetos externos verificados, preservando as duas bases mais novas. Sem DELETE, a ação fica bloqueada.')}</label>
        <Button type="button" variant="secondary" disabled={!retentionAck} onClick={() => void post('retention', { enabled: true, keepVerifiedBases: 2, removeExpiredLocalVolumes: false, retentionAcknowledged: true })}>{t('Ativar retenção externa')}</Button>
        <label className="flex gap-2"><input type="checkbox" checked={fenceAck} onChange={e => setFenceAck(e.target.checked)} />{t('Autorizo cercar coletor incerto sem evidência de execução. Isso não redespacha e não apaga volumes.')}</label>
        <Button type="button" variant="secondary" disabled={!fenceAck || !data.fenceProtectionId} onClick={() => {
          if (data.fenceProtectionId) void api.post(`/servers/${serverId}/remote-postgres/${provisionId}/protection/${data.fenceProtectionId}/fence-unstarted`, { permanentDispatchFenceAcknowledged: true }, { _skipAuthRefresh: true } as AxiosRequestConfig & { _skipAuthRefresh: boolean });
        }}>{t('Cercar coletor não iniciado')}</Button>
        {data.recoveries.map(x => <p key={x.id}>{x.state} · {x.targetName} · {x.replayLsn ?? '—'}</p>)}
        {data.retention.actions.map(x => <p key={x.id}>{x.state} · {x.resultCode ?? '—'}</p>)}
      </article>}
    </>}
  </section>;
}
