import { useRef, useState } from 'react';
import { Input } from './ui/Input';
import { Select } from './ui/Select';
import { Button } from './ui/Button';
import { useProjects } from '../hooks/useProjects';
import { useRemotePostgres, useRemotePostgresAction, useRemotePostgresProvisioningEnabled, type RemotePostgresProvision } from '../hooks/useRemotePostgres';
import { t } from '../lib/i18n';
import { getApiErrorMessage } from '../lib/apiError';
import { useToast } from '../contexts/ToastContext';
import { createOperationId } from '../lib/createOperationId';

function stateText(state: RemotePostgresProvision['state']) {
  switch (state) {
    case 'reserved': return t('Reservado; nenhum despacho realizado');
    case 'dispatching': return t('Despachado; resultado ainda não confirmado');
    case 'ready': return t('PostgreSQL verificado');
    default: return t('Reconciliação necessária; não repita a criação');
  }
}

export function RemotePostgresPanel({ serverId }: { serverId: string }) {
  const projects = useProjects(1, 50);
  const operations = useRemotePostgres(serverId);
  const action = useRemotePostgresAction(serverId);
  const provisioning = useRemotePostgresProvisioningEnabled(serverId);
  const operationId = useRef(createOperationId());
  const [projectId, setProjectId] = useState('');
  const [name, setName] = useState('');
  const [reservationUncertain, setReservationUncertain] = useState(false);
  const { success, warning, error } = useToast();
  const run = (id: string, kind: 'execute' | 'reconcile') => action.mutate({ operationId: id, action: kind }, {
    onSuccess: (result) => {
      if (result.state === 'ready') success(t('PostgreSQL verificado'), t('Autenticação e versão confirmadas no servidor remoto.'));
      else warning(t('Resultado PostgreSQL não confirmado'), t('Preserve os recursos. Use somente a reconciliação em leitura; não repita a criação.'));
    },
    onError: () => warning(t('Resultado PostgreSQL não confirmado'), t('Preserve os recursos. Use somente a reconciliação em leitura; não repita a criação.')),
  });
  // Disabled by default: keep the panel only where it is enabled or already holds operations to reconcile.
  if (!provisioning.data?.enabled && !(operations.data ?? []).length) return null;
  return <section className="space-y-3 border-t border-slate-700 pt-4">
    <h3 className="font-medium">{t('PostgreSQL remoto')}</h3>
    <p className="text-sm text-amber-200">{t('Cria PostgreSQL vazio neste servidor, com volume persistente e porta somente em loopback. Após verificação, vincule ao catálogo dedicado do projeto para inspeção e backup físico local. PITR, restore e espelho ainda indisponíveis. A senha não é exibida.')}</p>
    <form className="space-y-3" onSubmit={(e) => {
      e.preventDefault();
      setReservationUncertain(true);
      action.mutate({ operationId: operationId.current, action: 'reserve', projectId, name }, {
        onSuccess: () => {
          setReservationUncertain(false);
          operationId.current = createOperationId();
          setName('');
          success(t('Reserva PostgreSQL persistida'), t('Confira o servidor e execute a criação uma única vez.'));
        },
        onError: (err) => error(t('Reserva PostgreSQL não confirmada'), getApiErrorMessage(err)),
      });
    }}>
      <Select aria-label={t('Projeto')} label={t('Projeto')} required value={projectId} onChange={(e) => setProjectId(e.target.value)}
        options={[{ value: '', label: t('Selecione um projeto') }, ...(projects.data?.items ?? []).map(p => ({ value: p.id, label: p.name }))]} />
      <Input id="remote-postgres-name" label={t('Nome do banco')} value={name} onChange={(e) => setName(e.target.value)} required pattern="[a-z][a-z0-9_]{0,62}" maxLength={63} />
      <Button type="submit" disabled={action.isPending || reservationUncertain}>{t('Reservar PostgreSQL remoto')}</Button>
      {reservationUncertain && <p role="status" className="text-sm text-amber-200">{t('Reserva não confirmada. Atualize o estado antes de qualquer nova ação.')}</p>}
    </form>
    <Button type="button" variant="secondary" disabled={action.isPending || operations.isFetching} onClick={() => { void operations.refetch(); }}>{t('Atualizar estado PostgreSQL')}</Button>
    {operations.isError && <p role="alert">{getApiErrorMessage(operations.error)}</p>}
    {(operations.data ?? []).map(op => <div key={op.id} className="space-y-2 rounded border border-slate-700 p-3">
      <p>{op.name} · PostgreSQL {op.major} · {stateText(op.state)}</p>
      <p className="text-xs text-slate-400">{t('Operação:')} {op.id}</p>
      {op.containerId && <p className="text-xs text-slate-400">{t('Container:')} {op.containerId.slice(0, 12)} · 127.0.0.1:{op.port}</p>}
      {op.state === 'reserved'
        ? <Button type="button" disabled={action.isPending} onClick={() => run(op.id, 'execute')}>{t('Criar PostgreSQL neste servidor')}</Button>
         : <Button type="button" variant="secondary" disabled={action.isPending} onClick={() => run(op.id, 'reconcile')}>{t('Reconciliar e verificar PostgreSQL em leitura')}</Button>}
      {op.cataloguedAtUtc
        ? <p className="text-sm text-emerald-300">{t('Vinculado ao catálogo dedicado do projeto')}</p>
        : op.state === 'ready' && <Button type="button" variant="secondary" disabled={action.isPending} onClick={() => action.mutate({ operationId: op.id, action: 'catalog' }, {
          onSuccess: () => success(t('Catálogo atualizado'), t('Recurso existente vinculado, sem criar container ou consumir outra cota.')),
          onError: err => error(t('Vínculo ao catálogo não confirmado'), getApiErrorMessage(err)),
        })}>{t('Vincular ao catálogo do projeto')}</Button>}
    </div>)}
  </section>;
}
