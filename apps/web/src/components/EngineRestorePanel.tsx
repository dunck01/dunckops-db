import { useState } from 'react';
import { Link } from 'react-router-dom';
import { CheckCircle, Loader2, AlertTriangle } from 'lucide-react';
import type { EnginePitrEvidence } from '@dunckops/contracts';
import { t } from '../lib/i18n';
import { formatDate } from '../lib/utils';
import { getApiErrorMessage } from '../lib/apiError';
import { useRestoreToNewDatabase } from '../hooks/useDatabases';
import { useJob } from '../hooks/useOperational';
import { Card, CardContent, CardHeader, CardTitle } from './ui/Card';
import { Button } from './ui/Button';
import { Input } from './ui/Input';

type RestoreEngine = 'cassandra' | 'mysql' | 'mariadb' | 'mongodb';

// Engine-native copy: each engine keeps its own terminology (keyspace/role, database/user, binlog, oplog).
function engineCopy(engine: RestoreEngine) {
  switch (engine) {
    case 'mysql':
    case 'mariadb':
      return {
        intro: engine === 'mysql'
          ? t('A restauração cria um banco MySQL novo com o database reconstruído no ponto escolhido (snapshot físico + binlog). O banco original não é alterado.')
          : t('A restauração cria um banco MariaDB novo com o database reconstruído no ponto escolhido (snapshot físico + binlog). O banco original não é alterado.'),
        user: t('Usuário do banco restaurado'),
        inclusive: false,
        consent: t('Autorizo criar o banco novo, carregar os dados restaurados e, ao final, iniciar a proteção dele (snapshot físico, verificação e coleta de binlog).'),
        running: t('Restauração em andamento: criação do banco, reconstrução isolada, replay do binlog e carga dos dados.'),
        windowHint: t('A janela de PITR aparece depois da primeira rotação do binlog com escritas (até cerca de 5 minutos).'),
      };
    case 'mongodb':
      return {
        intro: t('A restauração cria um banco MongoDB novo com o database reconstruído no ponto escolhido (mongodump + oplog). O banco original não é alterado.'),
        user: t('Usuário do banco restaurado'),
        inclusive: false,
        consent: t('Autorizo criar o banco novo, carregar os dados restaurados e, ao final, iniciar a proteção dele (snapshot, verificação e coleta de oplog).'),
        running: t('Restauração em andamento: criação do banco, reconstrução isolada, replay do oplog e carga dos dados.'),
        windowHint: t('A janela de PITR aparece depois que as primeiras escritas do oplog forem coletadas.'),
      };
    default:
      return {
        intro: t('A restauração cria um banco Apache Cassandra novo, com o keyspace reconstruído no ponto escolhido. O banco original não é alterado.'),
        user: t('Role do banco restaurado'),
        inclusive: true,
        consent: t('Autorizo criar o banco novo, carregar os dados restaurados (nodetool import) e, ao final, iniciar a proteção dele (snapshot, verificação e coleta de commitlog).'),
        running: t('Restauração em andamento: criação do banco, reconstrução e carga dos dados.'),
        windowHint: t('A janela selada exige pelo menos dois segmentos de commitlog fechados (8 MiB cada); bancos com poucas escritas podem demorar.'),
      };
  }
}

// Engine-managed restore: a NEW managed database restored from the latest verified snapshot or from a UTC
// instant inside the collected window. The source database is never modified.
export function EngineRestorePanel({ databaseId, engine, evidence }: { databaseId: string; engine: string; evidence: EnginePitrEvidence | null | undefined }) {
  const copy = engineCopy(engine as RestoreEngine);
  const restore = useRestoreToNewDatabase();
  const [mode, setMode] = useState<'snapshot' | 'time'>('snapshot');
  const [instant, setInstant] = useState('');
  const [name, setName] = useState('');
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [consent, setConsent] = useState(false);
  const [jobId, setJobId] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const { data: jobData } = useJob(jobId ?? undefined);

  const windowStart = evidence?.collectionSnapshotCompletedAtUtc ?? null;
  const windowEnd = evidence?.coverageEndUtc ?? null;
  const hasSnapshot = !!evidence?.snapshotId;
  const hasCurrentWindow = !!(windowStart && windowEnd && evidence?.collectionId);
  // Earlier binlog chains (ended by a DDL, for example) stay restorable up to the statement that ended them.
  const windows = [
    ...(hasCurrentWindow ? [{ startUtc: windowStart!, endUtc: windowEnd! }] : []),
    ...(evidence?.previousWindows ?? []),
  ];
  const hasWindow = windows.length > 0;
  // datetime-local is interpreted in the browser timezone; the API takes UTC with whole seconds.
  const targetUtc = mode === 'time' && instant ? new Date(instant).toISOString().replace(/\.\d{3}Z$/, 'Z') : null;
  const outside = mode === 'time' && (!targetUtc ||
    !windows.some(w => new Date(targetUtc) > new Date(w.startUtc) && new Date(targetUtc) <= new Date(w.endUtc)));
  const valid = name.trim().length > 0 && username.trim().length > 0 && password.length >= 12 && consent &&
    (mode === 'snapshot' ? hasSnapshot : !outside);

  const job = jobData?.job;
  const status = String(job?.status ?? '').toLowerCase();
  const result = ((): { destinationDatabaseId?: string; phase?: string } | null => {
    try { return job?.resultJson ? JSON.parse(job.resultJson) : null; } catch { return null; }
  })();

  const submit = async () => {
    setError(null);
    try {
      const data = await restore.mutateAsync({ databaseId, name: name.trim(), username: username.trim(), password,
        targetTimeUtc: targetUtc, protectionConsent: consent });
      setJobId(data.jobId);
      setPassword('');
    } catch (err) {
      setError(getApiErrorMessage(err));
    }
  };

  return (
    <Card>
      <CardHeader>
        <CardTitle>{t('Restaurar em um banco novo')}</CardTitle>
      </CardHeader>
      <CardContent className="space-y-4 text-sm">
        <p className="text-slate-400">{copy.intro}</p>
        {!hasSnapshot && <p className="text-amber-300">{t('Ainda não há snapshot verificado para restaurar.')}</p>}
        {hasSnapshot && (
          <div className="space-y-2">
            <label className="flex items-center gap-2">
              <input type="radio" name="restore-mode" checked={mode === 'snapshot'} onChange={() => setMode('snapshot')} />
              <span>{t('Último snapshot verificado')} · {evidence?.snapshotCompletedAtUtc ? formatDate(evidence.snapshotCompletedAtUtc) : '-'}</span>
            </label>
            <label className="flex items-center gap-2">
              <input type="radio" name="restore-mode" checked={mode === 'time'} disabled={!hasWindow} onChange={() => setMode('time')} />
              <span>{t('Ponto no tempo (PITR)')}{hasCurrentWindow
                ? ` · ${copy.inclusive
                  ? t('após {{v0}} e até {{v1}} (inclusive)', { v0: formatDate(windowStart!), v1: formatDate(windowEnd!) })
                  : t('após {{v0}} e até {{v1}}; corte exclusivo', { v0: formatDate(windowStart!), v1: formatDate(windowEnd!) })}`
                : !hasWindow ? ` · ${copy.inclusive ? t('janela selada ainda não disponível') : t('janela de PITR ainda não disponível')}` : ''}</span>
            </label>
            {(evidence?.previousWindows ?? []).map(w => (
              <p key={w.collectionId} className="pl-6 text-xs text-slate-400">
                {t('Cadeia anterior: após {{v0}} e até {{v1}}; corte exclusivo', { v0: formatDate(w.startUtc), v1: formatDate(w.endUtc) })}
              </p>
            ))}
            {!hasWindow && copy.windowHint && <p className="pl-6 text-xs text-slate-400">{copy.windowHint}</p>}
            {mode === 'time' && (
              <Input type="datetime-local" step={1} required label={t('Instante')} value={instant} onChange={e => setInstant(e.target.value)}
                error={instant && outside ? (copy.inclusive ? t('O instante pedido está fora da janela selada de PITR.') : t('O instante pedido está fora da janela de PITR.')) : undefined} />
            )}
          </div>
        )}
        <Input label={t('Nome do banco restaurado')} value={name} onChange={e => setName(e.target.value)} required />
        <div className="grid gap-4 sm:grid-cols-2">
          <Input label={copy.user} value={username} onChange={e => setUsername(e.target.value)} required />
          <Input label={t('Senha do banco restaurado')} type="password" value={password} onChange={e => setPassword(e.target.value)}
            required autoComplete="new-password" />
        </div>
        <label className="flex items-start gap-2 text-slate-300">
          <input type="checkbox" checked={consent} onChange={e => setConsent(e.target.checked)} className="mt-1" />
          <span>{copy.consent}</span>
        </label>
        {error && <p className="flex items-center gap-2 text-red-300"><AlertTriangle className="h-4 w-4" />{error}</p>}
        {!jobId && (
          <Button onClick={submit} disabled={!valid || restore.isPending} isLoading={restore.isPending}>{t('Restaurar em um banco novo')}</Button>
        )}
        {jobId && (
          <div className="rounded-lg border border-slate-700 p-3">
            {['pending', 'running', ''].includes(status) && (
              <p className="flex items-center gap-2"><Loader2 className="h-4 w-4 animate-spin" />{copy.running}</p>
            )}
            {status === 'completed' && result?.destinationDatabaseId && (
              <p className="flex items-center gap-2 text-emerald-300"><CheckCircle className="h-4 w-4" />{t('Banco restaurado e verificado.')}{' '}
                <Link className="underline" to={`/databases/${result.destinationDatabaseId}`}>{t('Abrir banco restaurado')}</Link></p>
            )}
            {['failed', 'deadletter'].includes(status) && (
              <p className="flex items-center gap-2 text-red-300"><AlertTriangle className="h-4 w-4" />{t(job?.errorMessage ?? 'restore.load_failed')}</p>
            )}
            <Link className="text-xs underline text-slate-400" to={`/jobs/${jobId}`}>{t('Ver execução')}</Link>
          </div>
        )}
      </CardContent>
    </Card>
  );
}
