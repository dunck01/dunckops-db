import type { ReactNode } from 'react';
import { Link, useParams } from 'react-router-dom';
import { useDatabase } from '../hooks/useDatabases';
import { useJob } from '../hooks/useOperational';
import { isEngineAvailable } from '../lib/engineAvailability';
import { t } from '../lib/i18n';

function Unavailable() {
  return <div role="alert" className="space-y-4 p-6 text-amber-300">
    <p>{t('Esta engine está temporariamente indisponível na interface. Os dados existentes foram preservados.')}</p>
    <Link to="/dashboard" className="underline">{t('Voltar ao Dashboard')}</Link>
  </div>;
}

export function DatabaseEngineGate({ children }: { children: ReactNode }) {
  const { id } = useParams();
  const { data, isLoading } = useDatabase(id);
  if (isLoading) return <p className="p-6">{t('Carregando interface...')}</p>;
  return data?.database && isEngineAvailable(data.database.engine) ? <>{children}</> : <Unavailable />;
}

export function JobEngineGate({ children }: { children: ReactNode }) {
  const { id } = useParams();
  const { data, isLoading } = useJob(id);
  const databaseId = data?.job.databaseInstance?.id ?? data?.job.sourceDatabase?.id ?? data?.job.targetDatabase?.id;
  const database = useDatabase(databaseId);
  if (isLoading || (databaseId && database.isLoading)) return <p className="p-6">{t('Carregando interface...')}</p>;
  if (databaseId && !isEngineAvailable(database.data?.database.engine)) return <Unavailable />;
  return <>{children}</>;
}
