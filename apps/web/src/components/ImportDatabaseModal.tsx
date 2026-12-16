import { t } from '../lib/i18n';
import { useState, useEffect } from 'react';
import { useNavigate } from 'react-router-dom';
import { useStorageBuckets, useImportDatabaseFromBucket, useStorageBucketFolders } from '../hooks/useStorage';
import { usePostgresRuntimeVersions } from '../hooks/useDatabases';
import { Button } from './ui/Button';
import { Select } from './ui/Select';
import { Input } from './ui/Input';
import { Card, CardContent } from './ui/Card';
import { useToast } from '../contexts/ToastContext';
import { getApiErrorMessage } from '../lib/apiError';
import { X, ShieldAlert, CheckCircle, DatabaseZap } from 'lucide-react';

interface ImportDatabaseModalProps {
  storageConfigId: string;
  storageConfigName: string;
  projectId: string;
  onClose: () => void;
}

export function ImportDatabaseModal({ storageConfigId, storageConfigName, projectId, onClose }: ImportDatabaseModalProps) {
  const navigate = useNavigate();
  const { success, error: toastError } = useToast();
  const [selectedBucket, setSelectedBucket] = useState('');
  const [backupPrefix, setBackupPrefix] = useState('');
  const [databaseInstanceName, setDatabaseInstanceName] = useState('');
  const [databaseName, setDatabaseName] = useState('');
  const provider = 'docker';
  const [dbUsername, setDbUsername] = useState('postgres');
  const [dbPassword, setDbPassword] = useState('');
  const port = 5432;
  const host = 'localhost';
  const [postgresVersion, setPostgresVersion] = useState('');

  // Carregar os buckets do storage
  const { data: buckets, isLoading: loadingBuckets, error: bucketsError } = useStorageBuckets(storageConfigId, true);

  // Carregar as pastas do bucket selecionado
  const { data: folders, isLoading: loadingFolders } = useStorageBucketFolders(storageConfigId, selectedBucket, !!selectedBucket);

  const importMutation = useImportDatabaseFromBucket();
  const postgresRuntimeVersions = usePostgresRuntimeVersions();

  useEffect(() => {
    setBackupPrefix('');
  }, [selectedBucket]);

  useEffect(() => {
    if (!backupPrefix && folders && folders.length === 1) {
      setBackupPrefix(folders[0]);
    }
  }, [backupPrefix, folders]);

  useEffect(() => {
    const latestVersion = postgresRuntimeVersions.data?.find((version) => version.isLatest);
    if (!postgresVersion && latestVersion) {
      setPostgresVersion(String(latestVersion.major));
    }
  }, [postgresRuntimeVersions.data, postgresVersion]);

  // Preencher nome do banco físico ao digitar o nome de exibição
  useEffect(() => {
    if (databaseInstanceName && !databaseName) {
      // Normaliza para lowercase e substitui espaços por hifens
      const normalized = databaseInstanceName.toLowerCase().replace(/[^a-z0-9_-]/g, '').replace(/\s+/g, '-');
      setDatabaseName(normalized);
    }
  }, [databaseInstanceName]);

  const handleSubmit = (e: React.FormEvent) => {
    e.preventDefault();

    if (!selectedBucket) {
      toastError(t("Erro de validação"), t("Selecione um bucket com backups para realizar a importação."));
      return;
    }

    const bucketInfo = buckets?.find(b => b.name === selectedBucket);
    if (bucketInfo?.hasDatabaseLinked) {
      toastError(t("Erro de validação"), t("O bucket \"{{v0}}\" já está vinculado ao banco \"{{v1}}\" no projeto.", { v0: selectedBucket, v1: bucketInfo.linkedDatabaseName }));
      return;
    }

    if (folders && folders.length > 0 && !backupPrefix) {
      toastError(t("Erro de validação"), t("Selecione a pasta que contém o backup antes de importar."));
      return;
    }

    importMutation.mutate({
      projectId,
      storageConfigId,
      bucketName: selectedBucket,
      serverId: null,
      databaseInstanceName,
      databaseName,
      provider,
      dbUsername,
      dbPassword,
      port,
      host,
      postgresVersion,
      backupPrefix
    }, {
      onSuccess: (data) => {
        success(t("Importação de banco de dados iniciada com sucesso!"), t("O restore físico dos dados está executando em background."));
        onClose();
        if (data?.restoreJobId) {
          navigate(`/jobs/${data.restoreJobId}`);
        }
      },
      onError: (err) => {
        toastError(t("Falha ao iniciar importação"), getApiErrorMessage(err));
      }
    });
  };

  const bucketOptions = buckets?.map(b => ({
    value: b.name,
    label: `${b.name} ${b.hasDatabaseLinked ? t(" (Vinculado: ") + b.linkedDatabaseName + ')' : t(" (Livre)")}`,
    disabled: b.hasDatabaseLinked
  })) || [];



  const selectedBucketInfo = buckets?.find(b => b.name === selectedBucket);

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/80 p-4 backdrop-blur-sm animate-in fade-in duration-200">
      <div className="w-full max-w-2xl rounded-2xl border border-white/10 bg-slate-900 p-6 shadow-2xl space-y-4 max-h-[90vh] overflow-y-auto animate-in zoom-in-95 duration-200">
        
        {/* Cabeçalho */}
        <div className="flex items-center justify-between border-b border-white/5 pb-4">
          <div className="flex items-center gap-3">
            <div className="flex h-10 w-10 items-center justify-center rounded-xl bg-primary-500/10 border border-primary-500/20 text-primary-400">
              <DatabaseZap className="h-5 w-5 animate-pulse" />
            </div>
            <div>
              <h3 className="text-lg font-bold text-slate-100">{t("Importação Inteligente de Banco")}</h3>
              <p className="text-xs text-slate-500">{t("Restaurar backups do storage")} <span className="font-semibold text-slate-300">{storageConfigName}</span></p>
            </div>
          </div>
          <button onClick={onClose} className="rounded-lg p-1 text-slate-500 hover:bg-white/5 hover:text-slate-300">
            <X className="h-5 w-5" />
          </button>
        </div>

        {loadingBuckets ? (
          <div className="flex flex-col items-center justify-center py-12 space-y-3">
            <div className="h-8 w-8 animate-spin rounded-full border-2 border-primary-500 border-t-transparent"></div>
            <p className="text-sm text-slate-400">{t("Lendo buckets e backups no storage...")}</p>
          </div>
        ) : bucketsError ? (
          <Card className="border-red-500/20 bg-red-500/5">
            <CardContent className="p-4 flex items-start gap-3 text-red-200 text-sm">
              <ShieldAlert className="h-5 w-5 text-red-400 shrink-0 mt-0.5" />
              <div>
                <p className="font-semibold">{t("Erro ao conectar com o Storage")}</p>
                <p className="mt-1 text-xs text-red-300/80">{bucketsError instanceof Error ? bucketsError.message : t("Verifique as credenciais e o endpoint do storage.")}</p>
              </div>
            </CardContent>
          </Card>
        ) : (
          <form onSubmit={handleSubmit} className="space-y-4">
            
            {/* Seleção do Bucket */}
            <div className="space-y-2">
              <Select
                label={t("Selecione o Bucket que contém os backups")}
                value={selectedBucket}
                onChange={(e) => setSelectedBucket(e.target.value)}
                options={[
                  { value: '', label: t("Escolha um bucket...") },
                  ...bucketOptions
                ]}
                required
                tooltip={t("Lista de buckets encontrados na conta de storage. Apenas buckets sem banco de dados vinculado neste projeto são permitidos.")}
              />
              
              {selectedBucketInfo?.hasDatabaseLinked && (
                <div className="flex items-center gap-2 rounded-lg bg-red-500/10 border border-red-500/20 px-3 py-2 text-xs text-red-300">
                  <ShieldAlert className="h-4 w-4 shrink-0 text-red-400" />
                  <span>{t("Este bucket já está associado à base")} <strong>{selectedBucketInfo.linkedDatabaseName}</strong> {t("neste projeto. Selecione outro bucket livre para importar.")}</span>
                </div>
              )}

              {selectedBucket && !selectedBucketInfo?.hasDatabaseLinked && (
                <div className="flex items-center gap-2 rounded-lg bg-primary-500/10 border border-primary-500/20 px-3 py-2 text-xs text-primary-300">
                  <CheckCircle className="h-4 w-4 shrink-0 text-primary-400" />
                  <span>{t("Bucket livre e pronto para restauração física de backup.")}</span>
                </div>
              )}
            </div>

            {/* Pasta do Backup (Seletor/Input) */}
            {selectedBucket && (
              <div className="space-y-2">
                {loadingFolders ? (
                  <div className="flex items-center gap-2 text-xs text-slate-400 py-1">
                    <div className="h-3 w-3 animate-spin rounded-full border border-primary-500 border-t-transparent"></div>
                    <span>{t("Buscando pastas no bucket...")}</span>
                  </div>
                ) : folders && folders.length > 0 ? (
                  <Select
                    label={t("Pasta do Backup (Prefixo no Bucket)")}
                    value={backupPrefix}
                    onChange={(e) => setBackupPrefix(e.target.value)}
                    options={[
                      { value: '', label: t("Escolha a pasta do backup...") },
                      ...folders.map(f => ({ value: f, label: f === '/' ? t("/ (Raiz do Bucket)") : f }))
                    ]}
                    required
                    tooltip={t("Selecione a pasta específica dentro do bucket que contém o backup que você deseja importar.")}
                  />
                ) : (
                  <Input
                    label={t("Pasta do Backup (Opcional - Prefixo no Bucket)")}
                    placeholder={t("Ex: backup-banco-a/ ou deixe vazio para a raiz")}
                    value={backupPrefix}
                    onChange={(e) => setBackupPrefix(e.target.value)}
                    tooltip={t("Nenhuma pasta foi encontrada na raiz do bucket. Você pode digitar manualmente o prefixo/caminho se desejar.")}
                  />
                )}
              </div>
            )}



            {/* Informações do Novo Banco */}
            <div className="grid gap-4 sm:grid-cols-2">
              <Input
                label={t("Nome de Exibição da Instância")}
                placeholder={t("Ex: Prod-Importado-R2")}
                value={databaseInstanceName}
                onChange={(e) => setDatabaseInstanceName(e.target.value)}
                required
              />

              <Input
                label={t("Nome Físico do Banco (Postgres)")}
                placeholder={t("Ex: db_prod_import")}
                value={databaseName}
                onChange={(e) => setDatabaseName(e.target.value)}
                required
                tooltip={t("Nome da base de dados que será criada no PostgreSQL.")}
              />
            </div>

            <div className="grid gap-4 sm:grid-cols-2">
              <Input
                label={t("Usuário Administrativo (Postgres)")}
                value={dbUsername}
                onChange={(e) => setDbUsername(e.target.value)}
                required
              />

              <Input
                label={t("Senha do Usuário")}
                type="password"
                placeholder={t("Senha de acesso")}
                value={dbPassword}
                onChange={(e) => setDbPassword(e.target.value)}
                required
                tooltip={t("Senha que será configurada para acesso a este banco de dados.")}
              />
            </div>

            {/* Versão do PostgreSQL */}
            <div className="grid gap-4 sm:grid-cols-2 border-t border-white/5 pt-3">
              <Select
                label={t("Versão do Postgres (Docker)")}
                value={postgresVersion}
                onChange={(e) => setPostgresVersion(e.target.value)}
                disabled={postgresRuntimeVersions.isLoading || !postgresRuntimeVersions.data?.length}
                options={(postgresRuntimeVersions.data ?? []).map((version) => ({
                  value: String(version.major),
                  label: `PostgreSQL ${version.major}${version.isLatest ? t(" (Mais recente)") : ''}${version.isAvailableLocally ? '' : t(" (Baixada no primeiro uso)")}`,
                }))}
                tooltip={t("Versões estáveis consultadas no registry oficial. A imagem é construída localmente somente no primeiro uso.")}
                required
              />
            </div>

            {/* Ações */}
            <div className="flex justify-end gap-2 border-t border-white/5 pt-4">
              <Button
                variant="secondary"
                type="button"
                onClick={onClose}
                disabled={importMutation.isPending}
              >{t("Cancelar")}</Button>
              <Button
                type="submit"
                isLoading={importMutation.isPending}
                disabled={!selectedBucket || selectedBucketInfo?.hasDatabaseLinked}
              >{t("Importar e Criar Banco")}</Button>
            </div>
          </form>
        )}
      </div>
    </div>
  );
}
