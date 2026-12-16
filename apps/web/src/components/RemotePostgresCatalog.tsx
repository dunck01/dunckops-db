import type { RemotePostgresCatalogEntry } from '@dunckops/contracts';
import { useRemotePostgresAction, useRemotePostgresSeed } from '../hooks/useRemotePostgres';
import { Button } from './ui/Button';
import { t } from '../lib/i18n';
import { getApiErrorMessage } from '../lib/apiError';
import { RemotePostgresBackupsPanel } from './RemotePostgresBackupsPanel';

export function RemotePostgresCatalog({ entries }: { entries: RemotePostgresCatalogEntry[] }) {
  if (!entries.length) return null;
  return <section className="space-y-3" aria-label={t('Catálogo PostgreSQL dedicado')}>
    <h3 className="text-lg font-semibold">{t('Catálogo PostgreSQL dedicado')}</h3>
    <p className="text-sm text-slate-400">{t('Recursos remotos existentes, sem conexão pelo agente global. Acesso restrito a administradores. Backup físico local e restauração em destino isolado disponíveis quando o executor estiver ativo. PITR, espelho e DR ainda indisponíveis.')}</p>
    {entries.map(entry => <RemotePostgresCatalogItem key={entry.id} entry={entry} />)}
  </section>;
}

function RemotePostgresCatalogItem({ entry }: { entry: RemotePostgresCatalogEntry }) {
  const action = useRemotePostgresAction(entry.serverId);
  const seedAction = useRemotePostgresSeed(entry.serverId, entry.id);
  const details = !action.isPending && action.data?.state === 'ready' ? action.data.inspection : null;
  return <article className="space-y-2 rounded-xl border border-slate-700 p-4">
    <p className="font-medium">{entry.name} · PostgreSQL {entry.major}</p>
    <p className="text-sm">{t('Último estado conhecido:')} {entry.state === 'ready' ? t('PostgreSQL verificado') : t('Reconciliação necessária; não repita a criação')}</p>
    <dl className="break-all text-xs text-slate-400">
      <dt>{t('Servidor:')}</dt><dd>{entry.serverId}</dd>
      <dt>{t('Vínculo dedicado:')}</dt><dd>{entry.bindingId} · {t('Revisão:')} {entry.bindingRevision}</dd>
      <dt>{t('Identidade do agente:')}</dt><dd>{entry.agentInstanceId}</dd>
      <dt>{t('Operação:')}</dt><dd>{entry.id}</dd>
      <dt>{t('Container:')}</dt><dd>{entry.containerId}</dd>
      <dt>{t('Endereço interno na VPS alvo:')}</dt><dd>127.0.0.1:{entry.port}</dd>
    </dl>
    <p className="text-xs text-slate-400">{t('Este endereço não é uma conexão local do painel. Inspeção usa somente o agente dedicado e SQL fixo em leitura.')}</p>
    <div className="flex flex-wrap gap-2 pt-1">
      <Button type="button" variant="secondary" disabled={action.isPending || seedAction.isPending} onClick={() => action.mutate({ operationId: entry.id, action: 'inspect' })}>
        {t('Verificar conexão e schemas remotos')}
      </Button>
      <Button type="button" variant="secondary" disabled={action.isPending || seedAction.isPending} onClick={() => seedAction.mutate()}>
        {t('Semear dados fictícios determinísticos')}
      </Button>
    </div>
    {action.isPending && <p role="status">{t('Verificando pelo agente dedicado...')}</p>}
    {action.isError && <p role="alert">{getApiErrorMessage(action.error)}</p>}
    {seedAction.isPending && <p role="status">{t('Semeando dados fictícios na instância de origem...')}</p>}
    {seedAction.data && <p role="status" className="text-xs text-emerald-300">{t('Dados fictícios semeados com sucesso: 100 registros (checksum MD5:')} {seedAction.data.checksumMd5})</p>}
    {seedAction.isError && <p role="alert">{getApiErrorMessage(seedAction.error)}</p>}
    {!action.isPending && action.data && !details && <p role="alert">{t('Inspeção não confirmada. Preserve os recursos e reconcilie pelo servidor; não há fallback global.')}</p>}
    {details && <div className="space-y-2 text-sm" role="status">
      <p>{t('Conexão dedicada verificada')} · {details.database} · {details.user} · PostgreSQL {details.version}</p>
      <ul>{details.schemas.map(schema => <li key={schema.name}>{schema.name} · {t('Tabelas:')} {schema.tableCount}</li>)}</ul>
      {details.truncated && <p>{t('Exibindo somente os primeiros 100 schemas.')}</p>}
      <p className="text-xs text-slate-400">{t('Verificação pontual; não comprova backup, integridade dos dados ou disponibilidade contínua.')}</p>
    </div>}
    <RemotePostgresBackupsPanel serverId={entry.serverId} provisionId={entry.id} />
  </article>;
}
