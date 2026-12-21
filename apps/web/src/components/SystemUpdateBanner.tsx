import { t } from '../lib/i18n';
import { AlertCircle, ArrowUpCircle, Loader2 } from 'lucide-react';
import { FINISHED_OPERATION_STATES, operationTargetReached, useTriggerUpdate, useUpdateStatus } from '../hooks/useSystemUpdate';
import { usePermissions } from '../hooks/usePermissions';
import { useConfirmDialog } from './ui/ConfirmDialog';
import { useToast } from '../contexts/ToastContext';
import { getApiErrorMessage } from '../lib/apiError';

export function SystemUpdateBanner() {
  const { can } = usePermissions();
  const canManageSettings = can('manage_settings');
  const { data, isLoading, isError } = useUpdateStatus(canManageSettings);
  const triggerUpdate = useTriggerUpdate();
  const { confirm, dialog } = useConfirmDialog();
  const { error: toastError, info: toastInfo } = useToast();
  const operation = data?.operation;
  const pendingId = sessionStorage.getItem('system-update-operation');
  const targetSurpassed = operationTargetReached(operation, data?.currentVersion);
  const active = !targetSurpassed && (triggerUpdate.isPending || (!!operation && !FINISHED_OPERATION_STATES.includes(operation.state)));
  const failed = !targetSurpassed && (operation?.state === 'failed' || operation?.state === 'completion_unknown');
  const isRollback = operation?.kind === 'rollback';

  if (!canManageSettings || !data || (!data.updateAvailable && !active && !failed && !pendingId)) {
    return null;
  }

  // Same confirmation as the version menu in the header (typed version), never a native browser dialog.
  const handleUpdate = async () => {
    const confirmed = await confirm({
      title: t("Atualizar plataforma"),
      description: t("A plataforma será reiniciada para aplicar a versão {{v0}}. Deseja continuar?", { v0: data.latestVersion || t("mais recente") }),
      confirmLabel: t("Atualizar agora"),
      variant: 'warning',
      confirmText: data.latestVersion || 'update',
    });
    if (!confirmed) return;
    try {
      await triggerUpdate.mutateAsync(data.latestVersion);
      toastInfo(t("Atualização aceita"), t("Backup e pull precedem o reinício. A página só será recarregada quando a nova versão for confirmada."));
    } catch (error: unknown) {
      toastError(t("Erro ao iniciar atualização"), getApiErrorMessage(error));
    }
  };

  return (
    <div className="bg-primary-500/20 border-b border-primary-500/30 px-4 py-3 sm:px-6 lg:px-8">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div className="flex items-center gap-3 text-primary-100">
          <AlertCircle className="h-5 w-5 text-primary-400" />
          <p className="text-sm font-medium">{isRollback ? (failed ? t('Rollback não concluído:') : t('Voltando para a versão:')) : failed ? t('Atualização não concluída:') : t("Nova versão disponível:")} <span className="font-bold text-white">{active || failed ? operation?.targetVersion ?? data.latestVersion : data.latestVersion}</span>
            <span className="hidden sm:inline"> {t("(Atual:")} {data.currentVersion})</span>
            <span className="block text-xs mt-1" role="status">
              {failed ? t('Atualizacao falhou ou foi interrompida. Verifique o backup e a instalacao antes de tentar novamente.') :
                active || pendingId ? (isError || !data.operationStatusAvailable ? t('Aguardando reconexão. Conclusão ainda não confirmada.') :
                  `${isRollback ? t('Rollback em andamento:') : t('Atualização em andamento:')} ${operation?.state ?? 'queued'}`) : ''}
            </span>
          </p>
        </div>
        <button
          onClick={handleUpdate}
          disabled={active || !!pendingId || isLoading || isError || !data.updateAvailable || !data.operationStatusAvailable}
          className="flex items-center gap-2 rounded-lg bg-primary-600 px-4 py-1.5 text-sm font-semibold text-white shadow-sm hover:bg-primary-500 disabled:opacity-50 transition-colors"
        >
          {active || pendingId ? (
            <Loader2 className="h-4 w-4 animate-spin" />
          ) : (
            <ArrowUpCircle className="h-4 w-4" />
          )}
          {active || pendingId ? (isRollback ? t("Voltando...") : t("Atualizando...")) : t("Atualizar Agora")}
        </button>
      </div>
      {dialog}
    </div>
  );
}
