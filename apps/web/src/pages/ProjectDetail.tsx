import { t } from '../lib/i18n';
import { useParams, Link } from 'react-router-dom';
import { useProject } from '../hooks/useProjects';
import { useDatabases } from '../hooks/useDatabases';
import { useStorageConfigs } from '../hooks/useStorage';
import { Card, CardContent, CardHeader, CardTitle } from '../components/ui/Card';
import { StatusBadge } from '../components/ui/StatusBadge';
import { Button } from '../components/ui/Button';
import { Database, HardDrive, ArrowLeft, Activity, ArrowRight } from 'lucide-react';
import type { LucideIcon } from 'lucide-react';
import { normalizeHost } from '../lib/utils';
import { RemotePostgresCatalog } from '../components/RemotePostgresCatalog';
import { useRemotePostgresCatalog } from '../hooks/useRemotePostgres';

export function ProjectDetail() {
  const { id } = useParams<{ id: string }>();
  const { data: project, isLoading: projectLoading, isError: projectError } = useProject(id);
  const { data: databases } = useDatabases(id);
  const { data: storages } = useStorageConfigs(id);
  const remoteCatalog = useRemotePostgresCatalog(id);

  return (
    <div className="mx-auto max-w-7xl space-y-6">
      <div className="flex flex-col gap-4 lg:flex-row lg:items-center lg:justify-between">
        <div className="flex items-center gap-4">
        <Link to="/">
          <Button variant="ghost" className="px-2">
            <ArrowLeft className="h-4 w-4" />
          </Button>
        </Link>
        <div>
          <h2 className="mt-1 text-3xl font-bold text-gradient-tech">{project?.name}</h2>
          <p className="mt-1 font-mono text-sm text-slate-500">{project?.slug}</p>
        </div>
        <StatusBadge status={project?.status || 'unknown'} />
        </div>
        <div className="flex flex-wrap gap-3">
          <Link to={`/projects/${id}/storage`}><Button variant="secondary"><HardDrive className="mr-2 h-4 w-4" />{t("Storage")}</Button></Link>
          <Link to={`/projects/${id}/databases`}><Button><Database className="mr-2 h-4 w-4" />{t("Bancos")}</Button></Link>
        </div>
      </div>

      {projectLoading && (
        <div className="rounded-xl border border-white/10 bg-white/[0.03] px-4 py-8 text-center text-sm text-slate-400">{t("Carregando projeto...")}</div>
      )}
      {projectError && (
        <div className="rounded-xl border border-red-400/30 bg-red-500/10 px-4 py-3 text-sm text-red-200">{t("Não foi possível carregar os dados do projeto.")}</div>
      )}

      {!projectLoading && !projectError && (<>
      <div className="grid gap-4 md:grid-cols-3">
        <Stat icon={Database} label={t("Bancos de dados")} value={(databases?.totalCount ?? 0) + (remoteCatalog.data?.length ?? 0)} />
        <Stat icon={HardDrive} label={t("Storages S3/R2")} value={storages?.length || 0} />
        <Stat icon={Activity} label={t("Ambiente")} value={project?.environment || '-'} />
      </div>

      <div className="grid gap-4 lg:grid-cols-2">
        <Card>
          <CardHeader><CardTitle>{t("Bancos do projeto")}</CardTitle></CardHeader>
          <CardContent>
            {!databases?.items?.length ? (!remoteCatalog.data?.length && <p className="text-sm text-slate-500">{t("Nenhum banco cadastrado neste projeto.")}</p>) : <div className="space-y-2">{databases.items.map((database) => <Link key={database.id} to={`/databases/${database.id}`} className="group flex items-center justify-between rounded-xl border border-white/10 bg-white/[0.03] px-4 py-3 transition hover:border-primary-500/50 hover:bg-primary-500/10"><div><p className="font-medium text-slate-100">{database.name}</p><p className="mt-1 text-xs text-slate-500">{normalizeHost(database.host)}:{database.port}/{database.databaseName}</p></div><div className="flex items-center gap-3"><StatusBadge status={database.status} /><ArrowRight className="h-4 w-4 text-slate-600 group-hover:text-primary-300" /></div></Link>)}</div>}
            {remoteCatalog.isError && <p role="alert">{t('Não foi possível carregar o catálogo dedicado. Não use o cadastro legado como alternativa.')}</p>}
            <RemotePostgresCatalog entries={remoteCatalog.data ?? []} />
          </CardContent>
        </Card>
        <Card>
          <CardHeader><CardTitle>{t("Storage configurado")}</CardTitle></CardHeader>
          <CardContent>
            {!storages?.length ? <p className="text-sm text-slate-500">{t("Configure R2/S3 para habilitar backups e PITR.")}</p> : <div className="space-y-2">{storages.map((storage) => <Link key={storage.id} to={`/projects/${id}/storage`} className="flex items-center justify-between rounded-xl border border-white/10 bg-white/[0.03] px-4 py-3 transition hover:border-primary-500/50"><div><p className="font-medium text-slate-100">{storage.name}</p><p className="mt-1 text-xs text-slate-500">{storage.provider} · {storage.bucket}</p></div><StatusBadge status={storage.status} /></Link>)}</div>}
          </CardContent>
        </Card>
      </div>
      </>)}
    </div>
  );
}

function Stat({ icon: Icon, label, value }: { icon: LucideIcon; label: string; value: string | number }) {
  return <Card><CardContent className="py-5"><div className="flex items-center justify-between"><div><p className="text-sm text-slate-400">{label}</p><p className="mt-2 text-2xl font-bold text-slate-50">{value}</p></div><div className="rounded-xl border border-primary-500/40 bg-primary-500/10 p-3"><Icon className="h-5 w-5 text-primary-400" /></div></div></CardContent></Card>;
}
