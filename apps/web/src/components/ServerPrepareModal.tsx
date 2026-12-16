import { t } from '../lib/i18n';
import { useState } from 'react';
import { usePrepareServer, useVerifyArchive } from '../hooks/useServers';
import type { ServerPreparationResult } from '../hooks/useServers';
import { useCompanyStorageConfigs } from '../hooks/useStorage';
import { Button } from './ui/Button';
import { Select } from './ui/Select';
import { Card, CardContent, CardHeader, CardTitle } from './ui/Card';
import { Copy, Check, Wrench, ChevronRight, AlertTriangle, Terminal, Server } from 'lucide-react';
import { cn, copyToClipboard } from '../lib/utils';

interface ServerPrepareModalProps {
  serverId: string;
  serverName: string;
  onClose: () => void;
}

type Step = 'storage' | 'progress' | 'snippet' | 'verify';

interface PreparationResult {
  success: boolean;
  walgInstallation?: { success: boolean; logs?: string; arch?: string; error?: string };
  readiness?: ServerPreparationResult['readiness'];
  snippet?: { sql: string; shell: string; envVars: Record<string, string> };
}

export function ServerPrepareModal({ serverId, serverName, onClose }: ServerPrepareModalProps) {
  const [step, setStep] = useState<Step>('storage');
  const [selectedStorageId, setSelectedStorageId] = useState('');
  const [result, setResult] = useState<PreparationResult | null>(null);
  const [copiedField, setCopiedField] = useState<string | null>(null);
  
  const { data: storageConfigs } = useCompanyStorageConfigs();
  const prepareServer = usePrepareServer();
  const verifyArchive = useVerifyArchive();

  const storageOptions = storageConfigs?.map(config => ({
    value: config.id,
    label: `${config.name} (${config.provider} - ${config.bucket})`
  })) || [];

  const handleStartPreparation = () => {
    if (!selectedStorageId) return;
    
    setStep('progress');
    prepareServer.mutate(
      { serverId, storageConfigId: selectedStorageId },
      {
        onSuccess: (data) => {
          setResult(data);
          setStep('snippet');
        },
        onError: () => {
          setResult({
            success: false,
            walgInstallation: { success: false },
            readiness: { ready: false }
          });
          setStep('snippet');
        }
      }
    );
  };

  const handleCopy = async (text: string, field: string) => {
    await copyToClipboard(text);
    setCopiedField(field);
    setTimeout(() => setCopiedField(null), 2000);
  };

  const handleVerify = () => {
    setStep('verify');
    verifyArchive.mutate(serverId, {
      onSuccess: () => {
        // Will show result in verify step
      }
    });
  };

  const getStepIndicator = () => {
    const steps = [
      { key: 'storage' as Step, label: t("Storage"), icon: Server },
      { key: 'progress' as Step, label: t("Instalação"), icon: Wrench },
      { key: 'snippet' as Step, label: t("Configuração"), icon: Terminal },
      { key: 'verify' as Step, label: t("Verificação"), icon: Check },
    ];

    return (
      <div className="flex items-center gap-2 mb-6">
        {steps.map((s, i) => (
          <div key={s.key} className="flex items-center gap-2">
            <div className={cn(
              "flex items-center gap-1.5 rounded-full px-3 py-1 text-xs font-medium",
              step === s.key && "bg-primary-500/20 text-primary-300",
              step !== s.key && i < steps.findIndex(x => x.key === step) && "text-slate-400",
              step !== s.key && i >= steps.findIndex(x => x.key === step) && "text-slate-600"
            )}>
              <s.icon className="h-3 w-3" />
              {s.label}
            </div>
            {i < steps.length - 1 && <ChevronRight className="h-3 w-3 text-slate-600" />}
          </div>
        ))}
      </div>
    );
  };

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/70">
      <div className="mx-4 max-h-[90vh] w-full max-w-2xl overflow-y-auto rounded-2xl border border-white/10 bg-slate-950 p-6 shadow-2xl">
        <div className="mb-4 flex items-center justify-between">
          <div>
            <h3 className="text-lg font-bold text-slate-100">{t("Preparar Servidor")}</h3>
            <p className="text-sm text-slate-500">{serverName}</p>
          </div>
          <Button variant="secondary" size="sm" onClick={onClose}>{t("Fechar")}</Button>
        </div>

        {getStepIndicator()}

        {step === 'storage' && (
          <div className="space-y-4">
            <Card>
              <CardHeader>
                <CardTitle className="text-sm">{t("Selecione o Storage")}</CardTitle>
              </CardHeader>
              <CardContent className="space-y-4">
                <Select
                  label={t("Storage Configuration")}
                  required
                  options={[
                    { value: '', label: t("Selecione um storage...") },
                    ...storageOptions
                  ]}
                  value={selectedStorageId}
                  onChange={(e) => setSelectedStorageId(e.target.value)}
                />
                
                <p className="text-xs text-slate-500">{t("Este storage será usado para armazenar os backups e artefatos de recuperação contínua.")}</p>

                <div className="flex gap-2">
                  <Button 
                    onClick={handleStartPreparation}
                    disabled={!selectedStorageId}
                    isLoading={prepareServer.isPending}
                  >
                    <Wrench className="mr-2 h-4 w-4" />{t("Iniciar Preparação")}</Button>
                </div>
              </CardContent>
            </Card>
          </div>
        )}

        {step === 'progress' && (
          <div className="space-y-4">
            <Card>
              <CardContent className="py-8">
                <div className="flex flex-col items-center gap-4">
                  <div className="h-8 w-8 animate-spin rounded-full border-2 border-primary-500 border-t-transparent"></div>
                  <p className="text-sm text-slate-300">{t("Preparando servidor remoto...")}</p>
                  <p className="text-xs text-slate-500">{t("Isso pode levar alguns minutos")}</p>
                </div>
              </CardContent>
            </Card>
          </div>
        )}

        {step === 'snippet' && result && (
          <div className="space-y-4">
            {/* WAL-G Installation Result */}
            <Card className={cn(
              result.walgInstallation?.success ? "border-primary-500/50" : "border-red-500/30"
            )}>
              <CardHeader>
                <CardTitle className="flex items-center gap-2 text-sm">
                  {result.walgInstallation?.success ? (
                    <><Check className="h-4 w-4 text-primary-400" /> {t("WAL-G Instalado")}</>
                  ) : (
                    <><AlertTriangle className="h-4 w-4 text-red-400" /> {t("Falha na Instalação")}</>
                  )}
                </CardTitle>
              </CardHeader>
              <CardContent>
                {result.walgInstallation?.success ? (
                  <div className="space-y-2">
                    <p className="text-xs text-slate-400">{t("Arquitetura detectada:")} {result.walgInstallation.arch || 'amd64'}</p>
                    <div className="max-h-32 overflow-auto rounded-lg bg-slate-950 p-3">
                      <pre className="text-xs text-slate-500">{result.walgInstallation.logs}</pre>
                    </div>
                  </div>
                ) : (
                  <p className="text-sm text-red-300">{result.walgInstallation?.error || t("Falha ao instalar WAL-G")}</p>
                )}
              </CardContent>
            </Card>

            {/* System Readiness */}
            {result.readiness?.checks && (
              <Card>
                <CardHeader>
                  <CardTitle className="text-sm">{t("Check-up do Sistema")}</CardTitle>
                </CardHeader>
                <CardContent className="space-y-2">
                  <div className="grid grid-cols-2 gap-2 text-xs">
                    <div className={cn(
                      "rounded-lg border p-2",
                      result.readiness.checks.postgres?.available ? "border-primary-500/50 bg-primary-500/10" : "border-red-500/30 bg-red-500/10"
                    )}>
                      PostgreSQL: {result.readiness.checks.postgres?.available ? t("Disponível") : t("Indisponível")}
                    </div>
                    <div className={cn(
                      "rounded-lg border p-2",
                      result.readiness.checks.dataDirectory?.found ? "border-primary-500/50 bg-primary-500/10" : "border-red-500/30 bg-red-500/10"
                    )}>{t("Data Directory:")} {result.readiness.checks.dataDirectory?.found ? t("Encontrado") : t("Não encontrado")}
                    </div>
                    <div className={cn(
                      "rounded-lg border p-2",
                      result.readiness.checks.permissions?.readable ? "border-primary-500/50 bg-primary-500/10" : "border-red-500/30 bg-red-500/10"
                    )}>{t("Permissões:")} {result.readiness.checks.permissions?.readable ? 'OK' : t("Sem acesso")}
                    </div>
                    <div className={cn(
                      "rounded-lg border p-2",
                      result.readiness.checks.archiveCommand?.configured ? "border-amber-500/30 bg-amber-500/10" : "border-slate-700 bg-slate-800"
                    )}>
                      Archive: {result.readiness.checks.archiveCommand?.configured ? t("Configurado") : t("Não configurado")}
                    </div>
                  </div>
                  
                  {result.readiness.checks.dataDirectory?.path && (
                    <p className="text-xs text-slate-500">
                      PGDATA: {result.readiness.checks.dataDirectory.path}
                    </p>
                  )}
                </CardContent>
              </Card>
            )}

            {/* SQL Snippet */}
            {result.snippet?.sql && (
              <Card>
                <CardHeader>
                  <CardTitle className="flex items-center justify-between text-sm">
                    <span>{t("Comandos SQL (ALTER SYSTEM)")}</span>
                    <Button
                      variant="secondary"
                      size="sm"
                      className="h-7 px-2 text-xs"
                      onClick={() => handleCopy(result.snippet!.sql, 'sql')}
                    >
                      {copiedField === 'sql' ? <Check className="h-3 w-3" /> : <Copy className="h-3 w-3" />}
                    </Button>
                  </CardTitle>
                </CardHeader>
                <CardContent>
                  <div className="relative">
                    <pre className="max-h-48 overflow-auto rounded-lg bg-slate-950 p-3 text-xs text-slate-300">{result.snippet.sql}</pre>
                  </div>
                </CardContent>
              </Card>
            )}

            {/* Shell Snippet with Env Vars */}
            {result.snippet?.shell && (
              <Card>
                <CardHeader>
                  <CardTitle className="flex items-center justify-between text-sm">
                    <span>{t("Variáveis de Ambiente")}</span>
                    <Button
                      variant="secondary"
                      size="sm"
                      className="h-7 px-2 text-xs"
                      onClick={() => handleCopy(result.snippet!.shell, 'shell')}
                    >
                      {copiedField === 'shell' ? <Check className="h-3 w-3" /> : <Copy className="h-3 w-3" />}
                    </Button>
                  </CardTitle>
                </CardHeader>
                <CardContent>
                  <div className="rounded-lg bg-amber-500/10 border border-amber-500/30 p-3 mb-3">
                    <p className="text-xs text-amber-300 flex items-center gap-1">
                      <AlertTriangle className="h-3 w-3" />{t("Credenciais sensíveis — não compartilhe este snippet")}</p>
                  </div>
                  <div className="relative">
                    <pre className="max-h-48 overflow-auto rounded-lg bg-slate-950 p-3 text-xs text-slate-300">{result.snippet.shell}</pre>
                  </div>
                </CardContent>
              </Card>
            )}

            <div className="flex gap-2">
              <Button onClick={handleVerify} isLoading={verifyArchive.isPending}>
                <Check className="mr-2 h-4 w-4" />{t("Verificar Configuração")}</Button>
              <Button variant="secondary" onClick={() => setStep('storage')}>{t("Voltar")}</Button>
            </div>
          </div>
        )}

        {step === 'verify' && (
          <div className="space-y-4">
            <Card>
              <CardContent className="py-8">
                {verifyArchive.isPending ? (
                  <div className="flex flex-col items-center gap-4">
                    <div className="h-8 w-8 animate-spin rounded-full border-2 border-primary-500 border-t-transparent"></div>
                    <p className="text-sm text-slate-300">{t("Verificando archive_command...")}</p>
                    <p className="text-xs text-slate-500">{t("Forçando WAL switch e verificando storage")}</p>
                  </div>
                ) : verifyArchive.isSuccess ? (
                  <div className="text-center">
                    {verifyArchive.data?.success ? (
                      <>
                        <div className="mx-auto mb-4 flex h-12 w-12 items-center justify-center rounded-full bg-primary-500/20">
                          <Check className="h-6 w-6 text-primary-400" />
                        </div>
                        <p className="text-lg font-semibold text-primary-300">{t("Configuração Verificada!")}</p>
                        <p className="mt-2 text-sm text-slate-400">{verifyArchive.data.message}</p>
                      </>
                    ) : (
                      <>
                        <div className="mx-auto mb-4 flex h-12 w-12 items-center justify-center rounded-full bg-red-500/20">
                          <AlertTriangle className="h-6 w-6 text-red-400" />
                        </div>
                        <p className="text-lg font-semibold text-red-300">{t("Verificação Falhou")}</p>
                        <p className="mt-2 text-sm text-slate-400">{verifyArchive.data?.message || t("Não foi possível verificar o archive_command")}</p>
                      </>
                    )}
                  </div>
                ) : (
                  <div className="text-center">
                    <div className="mx-auto mb-4 flex h-12 w-12 items-center justify-center rounded-full bg-red-500/20">
                      <AlertTriangle className="h-6 w-6 text-red-400" />
                    </div>
                    <p className="text-lg font-semibold text-red-300">{t("Erro na Verificação")}</p>
                    <p className="mt-2 text-sm text-slate-400">{verifyArchive.error instanceof Error ? verifyArchive.error.message : t("Erro desconhecido")}</p>
                  </div>
                )}
              </CardContent>
            </Card>

            <div className="flex gap-2">
              <Button onClick={handleVerify} disabled={verifyArchive.isPending}>{t("Tentar Novamente")}</Button>
              <Button variant="secondary" onClick={() => setStep('snippet')}>{t("Voltar")}</Button>
            </div>
          </div>
        )}
      </div>
    </div>
  );
}
