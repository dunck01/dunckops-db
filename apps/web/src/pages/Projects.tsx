import { t } from '../lib/i18n';
import { useState } from 'react';
import { useProjects, useCreateProject, useDeleteProject } from '../hooks/useProjects';
import { Card, CardContent, CardHeader, CardTitle } from '../components/ui/Card';
import { Button } from '../components/ui/Button';
import { Input } from '../components/ui/Input';
import { Select } from '../components/ui/Select';
import { StatusBadge } from '../components/ui/StatusBadge';
import { Pagination } from '../components/ui/Pagination';
import { useNavigate } from 'react-router-dom';
import { Plus, Database, HardDrive, ArrowRight, FolderKanban, Trash2 } from 'lucide-react';
import { useToast } from '../contexts/ToastContext';
import { getApiErrorMessage } from '../lib/apiError';
import { useConfirmDialog } from '../components/ui/ConfirmDialog';

export function Projects() {
  const [page, setPage] = useState(1);
  const navigate = useNavigate();
  const [pageSize, setPageSize] = useState(10);
  const [search, setSearch] = useState('');
  const { data: projectsData, isLoading } = useProjects(page, pageSize, search);
  const createProject = useCreateProject();
  const deleteProject = useDeleteProject();
  const { success, error: toastError } = useToast();
  const { confirm, dialog } = useConfirmDialog();
  const [showForm, setShowForm] = useState(false);
  const [form, setForm] = useState({ name: '', slug: '', description: '', environment: 'development' });

  const handleSubmit = (e: React.FormEvent) => {
    e.preventDefault();
    createProject.mutate(form, {
      onSuccess: () => {
        success(t("Projeto criado com sucesso!"));
        setShowForm(false);
        setForm({ name: '', slug: '', description: '', environment: 'development' });
      },
      onError: (err: unknown) => {
        toastError(t("Erro ao criar projeto"), getApiErrorMessage(err));
      },
    });
  };

  return (
    <div className="mx-auto max-w-7xl space-y-6">
      <div className="flex flex-col gap-4 sm:flex-row sm:items-end sm:justify-between">
        <div>
          <h2 className="mt-2 text-3xl font-bold text-gradient-tech md:text-4xl">{t("Projetos")}</h2>
          <p className="mt-2 max-w-2xl text-sm text-slate-400">{t("Agrupe bancos, storage S3/R2, políticas e restores por ambiente operacional.")}</p>
        </div>
        <div className="flex flex-wrap items-center gap-3">
          <Input
            placeholder={t("Buscar projetos...")}
            value={search}
            onChange={(e) => { setSearch(e.target.value); setPage(1); }}
            className="w-64"
          />
          <Button onClick={() => setShowForm(!showForm)}>
            <Plus className="mr-2 h-4 w-4" />{t("Novo Projeto")}</Button>
        </div>
      </div>

      {showForm && (
        <Card>
          <CardHeader>
            <CardTitle>{t("Criar Projeto")}</CardTitle>
          </CardHeader>
          <CardContent>
            <form onSubmit={handleSubmit} className="space-y-4">
              <p className="text-xs text-slate-500">{t("Campos com")} <span className="font-semibold text-red-400">*</span> {t("sao obrigatorios.")}</p>
              <div className="grid gap-4 md:grid-cols-2">
                <Input
                  label={t("Nome")}
                  placeholder={t("Ex: Meu Projeto")}
                  value={form.name}
                  onChange={(e) => {
                    const newName = e.target.value;
                    const generatedSlug = newName.toLowerCase().normalize("NFD").replace(/[\u0300-\u036f]/g, "").replace(/[^a-z0-9]+/g, '-').replace(/(^-|-$)/g, '');
                    const currentGeneratedSlug = form.name.toLowerCase().normalize("NFD").replace(/[\u0300-\u036f]/g, "").replace(/[^a-z0-9]+/g, '-').replace(/(^-|-$)/g, '');

                    setForm({
                      ...form,
                      name: newName,
                      slug: form.slug === '' || form.slug === currentGeneratedSlug ? generatedSlug : form.slug
                    });
                  }}
                  required
                />
                <Input
                  label={t("Identificador (slug)")}
                  placeholder="meu-projeto"
                  value={form.slug}
                  onChange={(e) => setForm({ ...form, slug: e.target.value.toLowerCase().normalize("NFD").replace(/[\u0300-\u036f]/g, "").replace(/[^a-z0-9-]+/g, '') })}
                  required
                  pattern="[a-z0-9\-]+"
                  tooltip={t("Identificador único usado nas URLs. Use apenas letras minúsculas, números e hífens.")}
                />
              </div>
              <Input
                label={t("Descrição")}
                placeholder={t("Breve descrição do projeto")}
                value={form.description}
                onChange={(e) => setForm({ ...form, description: e.target.value })}
              />
                <Select
                  label={t("Ambiente")}
                  value={form.environment}
                  onChange={(e) => setForm({ ...form, environment: e.target.value })}
                  required
                  options={[
                  { value: 'development', label: t("Desenvolvimento") },
                  { value: 'staging', label: t("Homologação") },
                  { value: 'production', label: t("Produção") },
                ]}
                tooltip={t("Define o ambiente de execução do projeto. Use 'Produção' apenas para ambientes críticos.")}
              />
              <div className="flex gap-2">
                <Button type="submit" isLoading={createProject.isPending}>{t("Criar")}</Button>
                <Button variant="secondary" type="button" onClick={() => setShowForm(false)}>{t("Cancelar")}</Button>
              </div>
            </form>
          </CardContent>
        </Card>
      )}

      {isLoading ? (
        <div className="grid gap-4 md:grid-cols-2 lg:grid-cols-3">{Array.from({ length: 3 }).map((_, index) => <div key={index} className="h-44 animate-pulse rounded-2xl border border-white/10 bg-white/[0.04]" />)}</div>
      ) : !projectsData?.items?.length ? (
        <Card>
          <CardContent className="py-14 text-center">
            <FolderKanban className="mx-auto h-10 w-10 text-primary-400" />
            <p className="mt-4 font-semibold text-slate-100">{t("Nenhum projeto ainda")}</p>
            <p className="mt-2 text-sm text-slate-500">{t("Crie o primeiro projeto para configurar storage, cadastrar banco e iniciar PITR.")}</p>
          </CardContent>
        </Card>
      ) : (
        <div className="space-y-4">
          <div className="grid gap-4 md:grid-cols-2 lg:grid-cols-3">
            {projectsData.items.map((project) => (
              <div key={project.id} className="block">
                <Card
                  className="group h-full cursor-pointer"
                  onClick={() => navigate(`/projects/${project.id}`)}
                  role="link"
                  tabIndex={0}
                  onKeyDown={(event) => {
                    if (event.key === 'Enter' || event.key === ' ') {
                      event.preventDefault();
                      navigate(`/projects/${project.id}`);
                    }
                  }}
                >
                  <CardContent className="py-5">
                    <div className="flex items-start justify-between">
                      <div className="min-w-0">
                        <div className="mb-4 flex h-10 w-10 items-center justify-center rounded-xl border border-primary-500/40 bg-primary-500/10">
                          <Database className="h-5 w-5 text-primary-400" />
                        </div>
                        <h3 className="truncate text-lg font-semibold text-slate-50 group-hover:text-primary-100">{project.name}</h3>
                        <p className="mt-1 font-mono text-xs text-slate-500">{project.slug}</p>
                      </div>
                      <StatusBadge status={project.status} />
                    </div>
                    {project.description && (
                      <p className="mt-3 line-clamp-2 text-sm text-slate-400">{project.description}</p>
                    )}
                    <div className="mt-5 flex items-center gap-4 text-sm text-slate-400">
                      <span className="flex items-center gap-1">
                        <Database className="h-4 w-4" />
                        {project._count?.databases || 0} {t("bancos de dados")}</span>
                      <span className="flex items-center gap-1">
                        <HardDrive className="h-4 w-4" />
                        {project._count?.storageConfigs || 0} {t("armazenamentos")}</span>
                    </div>
                    <div className="mt-5 flex items-center justify-between border-t border-white/10 pt-4 text-xs text-slate-500">
                      <span className="capitalize">{project.environment}</span>
                      <span className="inline-flex items-center gap-3">
                        <button
                          type="button"
                          disabled={(project._count?.databases || 0) > 0 || deleteProject.isPending}
                          onClick={async (event) => {
                            event.preventDefault();
                            event.stopPropagation();

                            const ok = await confirm({
                              title: t("Excluir projeto \"{{v0}}\"?", { v0: project.name }),
                              description: t("Só é possível excluir projetos sem bancos cadastrados. Storages do projeto também serão removidos."),
                              confirmText: project.name,
                              confirmLabel: t("Excluir projeto"),
                              variant: 'danger',
                            });

                            if (ok) {
                              deleteProject.mutate(project.id, {
                                onSuccess: () => { success(t("Projeto excluído!")); },
                                onError: (err: unknown) => { toastError(t("Erro ao excluir projeto"), getApiErrorMessage(err)); },
                              });
                            }
                          }}
                          className="rounded-md p-1 text-red-300 opacity-0 transition hover:bg-red-500/10 hover:text-red-200 disabled:cursor-not-allowed disabled:text-slate-600 group-hover:opacity-100 focus-visible:opacity-100 [@media(hover:none)]:opacity-100"
                          aria-label={t("Excluir projeto")}
                          title={(project._count?.databases || 0) > 0 ? t("Remova os bancos antes de excluir o projeto") : t("Excluir projeto")}
                        >
                          <Trash2 className="h-3.5 w-3.5" />
                        </button>
                        <span className="inline-flex items-center gap-1 text-primary-300 opacity-0 transition group-hover:opacity-100">{t("Abrir")} <ArrowRight className="h-3.5 w-3.5" /></span>
                      </span>
                    </div>
                  </CardContent>
                </Card>
              </div>
            ))}
          </div>

          <Pagination
            page={page}
            pageSize={pageSize}
            totalCount={projectsData.totalCount}
            onPageChange={setPage}
            onPageSizeChange={setPageSize}
          />
        </div>
      )}
      {dialog}
    </div>
  );
}
