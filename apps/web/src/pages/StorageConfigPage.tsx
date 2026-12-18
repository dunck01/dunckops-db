import { t, locale } from '../lib/i18n';
import { sshProbeMessage } from '../lib/sshProbe';
import { useState } from 'react';
import { useParams, Link } from 'react-router-dom';
import { useStorageConfigs, useCreateStorageConfig, useUpdateStorageConfig, useTestStorageConfig, useDeleteStorageConfig } from '../hooks/useStorage';
import { Card, CardContent, CardHeader, CardTitle } from '../components/ui/Card';
import { Button } from '../components/ui/Button';
import { Input } from '../components/ui/Input';
import { Select } from '../components/ui/Select';
import { StatusBadge } from '../components/ui/StatusBadge';
import { ArrowLeft, Plus, TestTube, Trash2, Pencil, Database } from 'lucide-react';
import { useConfirmDialog } from '../components/ui/ConfirmDialog';
import { useToast } from '../contexts/ToastContext';
import { getApiErrorMessage } from '../lib/apiError';
import { useProbeServerHostKey } from '../hooks/useServers';
import { ImportDatabaseModal } from '../components/ImportDatabaseModal';
import { StorageReplicationGuide } from '../components/StorageReplicationGuide';

export function StorageConfigPage() {
  const { id } = useParams<{ id: string }>();
  const { data: configs, isLoading, isError } = useStorageConfigs(id);
  const createConfig = useCreateStorageConfig();
  const updateConfig = useUpdateStorageConfig();
  const testConfig = useTestStorageConfig();
  const deleteConfig = useDeleteStorageConfig();
  const { confirm, dialog } = useConfirmDialog();
  const { success, error: toastError } = useToast();
  const [showForm, setShowForm] = useState(false);
  const [editingId, setEditingId] = useState<string | null>(null);
  const [importStorage, setImportStorage] = useState<{ id: string; name: string } | null>(null);
  const [form, setForm] = useState({
    name: '',
    provider: 'r2',
    endpoint: '',
    bucket: '',
    region: '',
    prefix: '',
    accessKeyId: '',
    secretAccessKey: '',
    replicationStorageConfigId: '',
    hostKeyFingerprint: '',
  });
  const probeHostKey = useProbeServerHostKey();
  const isS3 = !['azure', 'sftp', 'local'].includes(form.provider);

  const readHostKey = () => {
    const match = form.endpoint.trim().replace(/^sftp:\/\//i, '').match(/^\[?([^\]]+?)\]?(?::(\d+))?\/?$/);
    if (!match) { toastError(t("Informe o host SFTP"), t("Use host ou host:porta.")); return; }
    probeHostKey.mutate({ host: match[1], sshPort: Number(match[2] ?? 22) }, {
      onSuccess: (result) => result.fingerprint
        ? setForm(current => ({ ...current, hostKeyFingerprint: result.fingerprint! }))
        : toastError(t("Não foi possível ler a chave do host"), sshProbeMessage(result.code)),
      onError: (err) => toastError(t("Não foi possível ler a chave do host"), getApiErrorMessage(err)),
    });
  };

  const handleSubmit = (e: React.FormEvent) => {
    e.preventDefault();
    const payload = {
      ...form,
      replicationStorageConfigId: form.replicationStorageConfigId || undefined,
    };
    if (editingId) {
      updateConfig.mutate({ projectId: id!, storageConfigId: editingId, ...payload }, {
        onSuccess: () => {
          success(t("Storage atualizado!"));
          setShowForm(false);
          setEditingId(null);
          setForm({ name: '', provider: 'r2', endpoint: '', bucket: '', region: '', prefix: '', accessKeyId: '', secretAccessKey: '', replicationStorageConfigId: '', hostKeyFingerprint: '' });
        },
        onError: (err: unknown) => {
          toastError(t("Erro ao atualizar storage"), getApiErrorMessage(err));
        },
      });
    } else {
      createConfig.mutate({ projectId: id!, ...payload }, {
        onSuccess: () => {
          success(t("Storage criado!"));
          setShowForm(false);
          setForm({ name: '', provider: 'r2', endpoint: '', bucket: '', region: '', prefix: '', accessKeyId: '', secretAccessKey: '', replicationStorageConfigId: '', hostKeyFingerprint: '' });
        },
        onError: (err: unknown) => {
          toastError(t("Erro ao criar storage"), getApiErrorMessage(err));
        },
      });
    }
  };

  const handleEdit = (config: any) => {
    setEditingId(config.id);
    setForm({
      name: config.name,
      provider: config.provider,
      endpoint: config.endpoint,
      bucket: config.bucket,
      region: config.region || '',
      prefix: config.prefix || '',
      accessKeyId: '',
      secretAccessKey: '',
      replicationStorageConfigId: config.replicationStorageConfigId || '',
      hostKeyFingerprint: config.hostKeyFingerprint || '',
    });
    setShowForm(true);
  };

  const handleCancel = () => {
    setShowForm(false);
    setEditingId(null);
    setForm({ name: '', provider: 'r2', endpoint: '', bucket: '', region: '', prefix: '', accessKeyId: '', secretAccessKey: '', replicationStorageConfigId: '', hostKeyFingerprint: '' });
  };

  const startStorageSetup = (provider: 'local' | 'r2') => {
    setEditingId(null);
    setForm({
      name: provider === 'local' ? t("Disco local (primário)") : t("Cloudflare R2 (réplica)"),
      provider,
      endpoint: '',
      bucket: '',
      region: '',
      prefix: '',
      accessKeyId: '',
      secretAccessKey: '',
      replicationStorageConfigId: '',
      hostKeyFingerprint: '',
    });
    setShowForm(true);
  };

  const activateReplication = async (primaryId: string, secondaryId: string) => {
    const primary = configs?.find((config) => config.id === primaryId);
    const secondary = configs?.find((config) => config.id === secondaryId);
    if (!primary || !secondary || primary.id === secondary.id) {
      toastError(t("Selecione dois storages diferentes"), t("Defina um destino primário e outro secundário para a réplica."));
      return;
    }

    try {
      const primaryTest = await testConfig.mutateAsync(primary.id);
      const secondaryTest = await testConfig.mutateAsync(secondary.id);
      if (primaryTest.result.status !== 'healthy' || secondaryTest.result.status !== 'healthy') {
        toastError(t("Não foi possível ativar a réplica"), t("Os dois storages precisam estar acessíveis antes de configurar a replicação."));
        return;
      }

      await updateConfig.mutateAsync({
        projectId: id!,
        storageConfigId: primary.id,
        name: primary.name,
        provider: primary.provider,
        endpoint: primary.endpoint,
        bucket: primary.bucket,
        region: primary.region || undefined,
        prefix: primary.prefix || undefined,
        accessKeyId: '',
        secretAccessKey: '',
        replicationStorageConfigId: secondary.id,
        hostKeyFingerprint: primary.hostKeyFingerprint || undefined,
      });
      success(t("Réplica ativada"), t("Novos backups e logs de transação serão gravados em {{v0}} e copiados em background para {{v1}}.", { v0: primary.name, v1: secondary.name }));
    } catch (error) {
      toastError(t("Erro ao ativar réplica"), getApiErrorMessage(error, t("Verifique as credenciais e a conectividade dos dois storages.")));
    }
  };

  return (
    <div className="mx-auto max-w-7xl space-y-6">
      {dialog}
      <div className="flex flex-col gap-4 sm:flex-row sm:items-end sm:justify-between">
        <div className="flex items-center gap-4">
        <Link to={`/projects/${id}`}>
          <Button variant="ghost" className="px-2">
            <ArrowLeft className="h-4 w-4" />
          </Button>
        </Link>
        <div>
          <p className="text-xs font-semibold uppercase tracking-[0.24em] text-primary-400">{t("Destinos de backup")}</p>
          <h2 className="mt-1 text-3xl font-bold text-gradient-tech">{t("Configuração de Armazenamento")}</h2>
          <p className="mt-1 text-sm text-slate-500">{t("Credenciais são criptografadas e mascaradas. Valide leitura, escrita e listagem antes do PITR.")}</p>
        </div>
        </div>
        <Button onClick={() => setShowForm(!showForm)}>
          <Plus className="mr-2 h-4 w-4" />{t("Adicionar Armazenamento")}</Button>
      </div>

      <StorageReplicationGuide
        configs={configs || []}
        isActivating={testConfig.isPending || updateConfig.isPending}
        onAddPrimary={() => startStorageSetup('local')}
        onAddSecondary={() => startStorageSetup('r2')}
        onActivate={activateReplication}
      />

      {showForm && (
        <Card>
          <CardHeader>
            <CardTitle>{editingId ? t("Editar Armazenamento") : t("Adicionar Armazenamento")}</CardTitle>
          </CardHeader>
          <CardContent>
            <form onSubmit={handleSubmit} className="space-y-4">
              <p className="text-xs text-slate-500">{t("Campos com")} <span className="font-semibold text-red-400">*</span> {t("sao obrigatorios.")}</p>
              <div className="grid gap-4 md:grid-cols-2">
                <Input
                  label={t("Nome")}
                  placeholder={t("Ex: Backup S3")}
                  value={form.name}
                  onChange={(e) => setForm({ ...form, name: e.target.value })}
                  required
                />
                <Select
                  label={t("Provedor")}
                  value={form.provider}
                  onChange={(e) => setForm({ ...form, provider: e.target.value })}
                  options={[
                    { value: 'r2', label: 'Cloudflare R2' },
                    { value: 's3', label: 'AWS S3' },
                    { value: 'minio', label: 'MinIO' },
                    { value: 'custom_s3', label: t("S3 Personalizado") },
                    { value: 'azure', label: 'Azure Blob Storage' },
                    { value: 'sftp', label: 'SFTP' },
                    { value: 'local', label: t("Disco local / NAS") },
                  ]}
                />
              </div>
              {form.provider === 'local' && (
                <div className="rounded-xl border border-primary-500/20 bg-primary-500/5 px-3 py-2 text-xs leading-relaxed text-primary-100">{t("Grava no volume de backups deste servidor (/backups). Para usar um NAS, monte o compartilhamento NFS nesse volume pela opção de instalação DUNCKOPS_BACKUP_NFS; todos os serviços passam a gravar no NAS.")}</div>
              )}
              {form.provider !== 'local' && (
                <Input
                  label={form.provider === 'sftp' ? t("Servidor SFTP") : "Endpoint"}
                  placeholder={
                    form.provider === 'minio' ? 'http://minio:9000'
                      : form.provider === 'r2' ? 'https://<account-id>.r2.cloudflarestorage.com'
                      : form.provider === 'azure' ? t("(opcional) https://<conta>.blob.core.windows.net")
                      : form.provider === 'sftp' ? 'backup.example.com:22'
                      : 'https://s3.example.com'
                  }
                  value={form.endpoint}
                  onChange={(e) => setForm({ ...form, endpoint: e.target.value, hostKeyFingerprint: form.provider === 'sftp' ? '' : form.hostKeyFingerprint })}
                  required={form.provider !== 'azure'}
                  tooltip={
                    form.provider === 'minio'
                      ? t("Para o MinIO do ambiente self-hosted, use o endpoint interno acessível pela API, normalmente http://minio:9000.")
                      : form.provider === 'azure' ? t("Deixe vazio para a nuvem pública do Azure. Preencha só para nuvens soberanas.")
                      : form.provider === 'sftp' ? t("Host ou host:porta do servidor SFTP. A chave do host é fixada no cadastro.")
                      : t("URL do serviço S3 compatível. Ex: https://<account-id>.r2.cloudflarestorage.com")
                  }
                />
              )}
              {form.provider === 'minio' && (
                <div className="rounded-xl border border-primary-500/20 bg-primary-500/5 px-3 py-2 text-xs leading-relaxed text-primary-100">{t("O MinIO primário deve estar na mesma VPS ou rede do banco. Crie o bucket antes de testar a configuração.")}</div>
              )}
              {form.provider === 'r2' && (
                <div className="rounded-xl border border-sky-400/20 bg-sky-500/5 px-3 py-2 text-xs leading-relaxed text-sky-100">{t("O Cloudflare R2 é recomendado como réplica externa. Ele não é usado no restore normal enquanto o primário estiver disponível.")}</div>
              )}
              {form.provider === 'sftp' && (
                <div className="grid gap-2 md:grid-cols-[1fr_auto] md:items-end">
                  <Input
                    label={t("Chave do host (SHA256)")}
                    placeholder="SHA256:..."
                    value={form.hostKeyFingerprint}
                    onChange={(e) => setForm({ ...form, hostKeyFingerprint: e.target.value.trim() })}
                    required
                    tooltip={t("Compare com a chave mostrada pelo próprio servidor (ssh-keygen -lf). Conexões com outra chave são recusadas.")}
                  />
                  <Button type="button" variant="secondary" isLoading={probeHostKey.isPending} onClick={readHostKey}>{t("Ler chave do host")}</Button>
                </div>
              )}
              {form.provider !== 'local' && (
                <div className="grid gap-4 md:grid-cols-2">
                  <Input
                    label={form.provider === 'azure' ? t("Container") : form.provider === 'sftp' ? t("Diretório base") : "Bucket"}
                    placeholder={form.provider === 'sftp' ? '/backups/dunckops' : form.provider === 'azure' ? 'backups' : 'meu-bucket'}
                    value={form.bucket}
                    onChange={(e) => setForm({ ...form, bucket: e.target.value })}
                    required
                  />
                  {isS3 && <Input label={t("Região")} placeholder="us-east-1" value={form.region} onChange={(e) => setForm({ ...form, region: e.target.value })} />}
                </div>
              )}
              <Input
                label={t("Prefixo")}
                placeholder="backups/"
                value={form.prefix}
                onChange={(e) => setForm({ ...form, prefix: e.target.value })}
                tooltip={t("Caminho opcional adicionado antes do nome do arquivo no bucket. Útil para organizar backups em pastas.")}
              />
              {(() => {
                const otherStorages = configs?.filter(c => c.id !== editingId) || [];
                if (otherStorages.length === 0) return null;
                return (
                  <Select
                    label={t("Replicação Geográfica (Storage Secundário)")}
                    value={form.replicationStorageConfigId}
                    onChange={(e) => setForm({ ...form, replicationStorageConfigId: e.target.value })}
                    options={[
                      { value: '', label: t("Nenhum (Sem replicação)") },
                      ...otherStorages.map(s => ({ value: s.id, label: s.name })),
                    ]}
                    tooltip={t("Selecione um storage secundário no mesmo projeto para replicar backups e logs de transação automaticamente em background.")}
                  />
                );
              })()}
              {form.provider !== 'local' && (
                <div className="grid gap-4 md:grid-cols-2">
                  <Input
                    label={form.provider === 'azure' ? t("Nome da conta") : form.provider === 'sftp' ? t("Usuário SFTP") : t("ID da Chave de Acesso")}
                    placeholder={form.provider === 'azure' ? 'minhaconta' : form.provider === 'sftp' ? 'backup' : 'AKIA...'}
                    value={form.accessKeyId}
                    onChange={(e) => setForm({ ...form, accessKeyId: e.target.value })}
                    required={!editingId}
                  />
                  {form.provider === 'sftp' ? (
                    <label className="block space-y-1 text-sm text-slate-300">
                      <span>{t("Senha ou chave privada")}</span>
                      <textarea
                        className="min-h-[42px] w-full rounded-xl border border-white/10 bg-slate-950/60 px-3 py-2 font-mono text-xs text-slate-100"
                        placeholder={editingId ? t("******** (deixe em branco para manter)") : t("Senha, ou a chave privada OpenSSH completa")}
                        value={form.secretAccessKey}
                        onChange={(e) => setForm({ ...form, secretAccessKey: e.target.value })}
                        required={!editingId}
                        autoComplete="off"
                        spellCheck={false}
                      />
                      <span className="block text-xs text-slate-500">{t("Bancos PostgreSQL neste destino exigem senha: o WAL-G não recebe chave privada.")}</span>
                    </label>
                  ) : (
                    <Input
                      label={form.provider === 'azure' ? t("Chave da conta") : t("Chave Secreta de Acesso")}
                      type="password"
                      placeholder={editingId ? t("******** (deixe em branco para manter)") : '********'}
                      value={form.secretAccessKey}
                      onChange={(e) => setForm({ ...form, secretAccessKey: e.target.value })}
                      required={!editingId}
                      tooltip={t("A chave secreta é criptografada antes de ser armazenada no banco de dados.")}
                    />
                  )}
                </div>
              )}
              <div className="flex gap-2">
                <Button type="submit" isLoading={createConfig.isPending || updateConfig.isPending}>{t("Salvar")}</Button>
                <Button variant="secondary" type="button" onClick={handleCancel}>{t("Cancelar")}</Button>
              </div>
            </form>
          </CardContent>
        </Card>
      )}

      {isError && (
        <div className="rounded-xl border border-red-400/30 bg-red-500/10 px-4 py-3 text-sm text-red-200">{t("Erro ao carregar configurações de armazenamento.")}</div>
      )}

      {isLoading ? (
        <div className="space-y-3">{Array.from({ length: 3 }).map((_, index) => <div key={index} className="h-24 animate-pulse rounded-2xl border border-white/10 bg-white/[0.04]" />)}</div>
      ) : !configs?.length ? (
        <Card>
          <CardContent className="py-12 text-center">
            <p className="font-semibold text-slate-100">{t("Nenhum armazenamento configurado")}</p>
            <p className="mt-2 text-sm text-slate-500">{t("Adicione Cloudflare R2, AWS S3, MinIO, endpoint compatível, Azure Blob, SFTP ou disco local/NAS.")}</p>
          </CardContent>
        </Card>
      ) : (
        <div className="space-y-3">
          {configs.map((config) => (
            <Card key={config.id}>
              <CardContent className="py-4">
                <div className="flex items-center justify-between">
                  <div>
                    <div className="flex items-center gap-2">
                      <h3 className="font-semibold text-slate-100">{config.name}</h3>
                      {(() => {
                        const replicationDest = config.replicationStorageConfigId
                          ? configs.find(c => c.id === config.replicationStorageConfigId)
                          : null;
                        if (!replicationDest) return null;
                        return (
                          <span className="inline-flex items-center gap-1 rounded bg-purple-500/10 px-2 py-0.5 text-[10px] font-medium text-purple-300 border border-purple-500/20">
                            <span className="h-1.5 w-1.5 rounded-full bg-purple-400 animate-pulse" />{t("Replicando para:")} {replicationDest.name}
                          </span>
                        );
                      })()}
                    </div>
                    <p className="text-sm text-slate-500">{config.provider} — {config.bucket}</p>
                    <p className="text-xs text-slate-600">{config.endpoint}</p>
                  </div>
                  <div className="flex items-center gap-3">
                    <StatusBadge status={config.status} />
                    <Button
                      variant="ghost"
                      onClick={() => handleEdit(config)}
                      className="px-2 py-1 text-xs"
                    >
                      <Pencil className="mr-1 h-4 w-4" />{t("Editar")}</Button>
                    <Button
                      variant="ghost"
                      isLoading={testConfig.isPending}
                      onClick={() => testConfig.mutate(config.id, {
                        onSuccess: () => { success(t("Teste de storage concluído!")); },
                        onError: (err: unknown) => { toastError(t("Erro no teste"), getApiErrorMessage(err)); },
                      })}
                      className="px-2 py-1 text-xs"
                    >
                      <TestTube className="mr-1 h-4 w-4" />{t("Testar")}</Button>
                    <Button
                      variant="ghost"
                      onClick={() => setImportStorage({ id: config.id, name: config.name })}
                      className="px-2 py-1 text-xs text-primary-300 hover:text-primary-200"
                    >
                      <Database className="mr-1 h-4 w-4" />{t("Importar Banco")}</Button>
                    <Button
                      variant="ghost"
                      isLoading={deleteConfig.isPending}
                      onClick={async () => {
                        const ok = await confirm({
                          title: t("Excluir armazenamento \"{{v0}}\"?", { v0: config.name }),
                          description: t("Backups existentes podem ficar inacessíveis se ainda dependerem deste destino."),
                          confirmText: config.name,
                          confirmLabel: t("Excluir armazenamento"),
                          variant: 'danger',
                        });
                        if (ok) {
                          deleteConfig.mutate({ storageConfigId: config.id }, {
                            onSuccess: () => { success(t("Storage excluído!")); },
                            onError: (err: unknown) => { toastError(t("Erro ao excluir"), getApiErrorMessage(err)); },
                          });
                        }
                      }}
                      className="px-2 py-1 text-xs text-red-300 hover:bg-red-500/10 hover:text-red-200"
                      aria-label={`${t("Excluir armazenamento")} ${config.name}`}
                      title={t("Excluir armazenamento")}
                    >
                      <Trash2 className="h-4 w-4" />
                    </Button>
                  </div>
                </div>
                {config.lastTestedAt && (
                  <p className="mt-2 text-xs text-slate-500">{t("Último teste:")} {new Date(config.lastTestedAt).toLocaleString(locale)}
                  </p>
                )}
              </CardContent>
            </Card>
          ))}
        </div>
      )}

      {importStorage && (
        <ImportDatabaseModal
          storageConfigId={importStorage.id}
          storageConfigName={importStorage.name}
          projectId={id!}
          onClose={() => setImportStorage(null)}
        />
      )}
    </div>
  );
}
