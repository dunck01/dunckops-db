import { t } from '../lib/i18n';
import { formatAlertType } from '../lib/alertMessage';
import { useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { ArrowUpCircle, Bell, ExternalLink, Heart, Loader2, LogOut, Star } from 'lucide-react';
import { useAcknowledgeAlert, useAlerts } from '../hooks/useOperational';
import { useLogout, useMe } from '../hooks/useAuth';
import { isVersionGreater, useSystemVersion, useTriggerUpdate, useUpdateStatus } from '../hooks/useSystemUpdate';
import { usePermissions } from '../hooks/usePermissions';
import { useConfirmDialog } from './ui/ConfirmDialog';
import { useToast } from '../contexts/ToastContext';
import { getApiErrorMessage } from '../lib/apiError';
import { LanguageSelector } from './LanguageSelector';

const repoUrl = 'https://github.com/dunck01/dunckops-db';
const releasesUrl = `${repoUrl}/releases`;
// Static links only: no tracking, nothing loaded from outside, and sponsoring unlocks nothing.
const sponsorUrl = 'https://github.com/sponsors/dunck01';
const issuesUrl = `${repoUrl}/issues`;

function getDisplayVersion(version?: string) {
  if (!version) return '...';

  const trimmed = version.trim();
  if (!trimmed) return '...';

  return trimmed.split('+')[0].split(' ')[0] || trimmed;
}

export function Header() {
  const navigate = useNavigate();
  const logout = useLogout();
  const { data: me } = useMe();
  const { can } = usePermissions();
  const canManageSettings = can('manage_settings');
  const { data: versionData } = useSystemVersion(Boolean(me?.user));
  const { data: updateStatus } = useUpdateStatus(canManageSettings);
  const triggerUpdate = useTriggerUpdate();
  const { confirm, dialog } = useConfirmDialog();
  const { success: toastSuccess, error: toastError, info: toastInfo } = useToast();
  const { data } = useAlerts({ status: 'pending' });
  const acknowledgeAlert = useAcknowledgeAlert();
  const critical = data?.alerts.find((alert) => alert.severity === 'critical');
  const [isVersionPanelOpen, setIsVersionPanelOpen] = useState(false);
  const displayVersion = getDisplayVersion(versionData?.version);
  const supportLinks = versionData?.supportLinks === true;
  const currentVersionLabel = getDisplayVersion(versionData?.version);
  const updateOperation = updateStatus?.operation;
  const targetSurpassed = Boolean(updateOperation?.targetVersion && (updateStatus?.currentVersion || versionData?.version) && !isVersionGreater(updateOperation.targetVersion, updateStatus?.currentVersion || versionData?.version));
  const updateActive = !targetSurpassed && (triggerUpdate.isPending || (!!updateOperation && !['completed', 'failed', 'completion_unknown'].includes(updateOperation.state)));
  const updateFailed = !targetSurpassed && (updateOperation?.state === 'failed' || updateOperation?.state === 'completion_unknown');


  const handleLogout = async () => {
    await logout();
    navigate('/login', { replace: true });
  };

  const handleTriggerUpdate = async () => {
    if (!canManageSettings || updateActive || !updateStatus?.updateAvailable || !updateStatus.operationStatusAvailable) return;

    const confirmed = await confirm({
      title: t("Atualizar plataforma"),
      description: t("A plataforma será reiniciada para aplicar a versão {{v0}}. Deseja continuar?", { v0: updateStatus?.latestVersion || t("mais recente") }),
      confirmLabel: t("Atualizar agora"),
      variant: 'warning',
      confirmText: updateStatus?.latestVersion || versionData?.version || 'update',
    });

    if (!confirmed) return;

    try {
      await triggerUpdate.mutateAsync(updateStatus.latestVersion);
      setIsVersionPanelOpen(false);
      toastInfo(t("Atualização aceita"), t("Backup e pull precedem o reinício. A página só será recarregada quando a nova versão for confirmada."));
    } catch (error: unknown) {
      toastError(t("Erro ao iniciar atualização"), getApiErrorMessage(error));
    }
  };

  return (
    <header className="ops-command-bar relative z-30 flex h-16 items-center justify-end border-b border-primary-500/20 bg-slate-950/95 px-4 sm:px-6 print:hidden">
      <div className="flex items-center gap-2 sm:gap-3">
        <LanguageSelector />
        <div className="relative">
          <button
            type="button"
            onClick={() => setIsVersionPanelOpen((prev) => !prev)}
            className="ops-data inline-flex items-center gap-2 rounded-sm border border-primary-400/40 bg-primary-500/10 px-2.5 py-1 text-[11px] font-medium text-primary-100 transition-colors hover:border-primary-300/70 hover:bg-primary-500/15 hover:text-white focus:outline-none focus:ring-2 focus:ring-primary-500/50"
            title={t("Abrir ações da versão da plataforma")}
            aria-label={t("Abrir ações da versão da plataforma. Tag atual {{v0}}", { v0: displayVersion })}
            aria-expanded={isVersionPanelOpen}
          >
            <span className="hidden text-primary-200/80 sm:inline">Tag</span>
            <span className="font-semibold text-white">{displayVersion}</span>
            {updateActive ? (
              <Loader2 className="h-3.5 w-3.5 animate-spin text-primary-200/80" />
            ) : (
              <ExternalLink className="h-3.5 w-3.5 text-primary-200/80" />
            )}
          </button>

          {isVersionPanelOpen && (
            <div className="absolute right-0 top-[calc(100%+0.75rem)] z-40 w-80 rounded-sm border border-primary-500/25 bg-[#0b1020] p-4 shadow-2xl shadow-black/40">
              <div className="space-y-3">
                <div>
                  <p className="text-[11px] font-semibold uppercase tracking-[0.18em] text-primary-300">{t("Versão da plataforma")}</p>
                    <div className="mt-2 flex items-center justify-between gap-3 rounded-sm border border-white/10 bg-white/[0.03] px-3 py-2">
                    <div>
                      <p className="text-[11px] text-slate-500">{t("Atual")}</p>
                      <p className="text-sm font-semibold text-white">{currentVersionLabel === '...' ? t("Carregando...") : displayVersion}</p>
                    </div>
                    <a
                      href={releasesUrl}
                      target="_blank"
                      rel="noreferrer"
                       className="inline-flex items-center gap-1.5 rounded-sm border border-white/10 px-2.5 py-1.5 text-xs font-medium text-slate-200 transition-colors hover:border-primary-300/40 hover:bg-primary-500/10 hover:text-white"
                    >{t("Releases")}<ExternalLink className="h-3.5 w-3.5" />
                    </a>
                  </div>
                </div>

                {canManageSettings && (
                  <div className="rounded-sm border border-primary-400/20 bg-primary-500/10 p-3">
                    <div className="flex items-start justify-between gap-3">
                      <div>
                        <p className="text-sm font-semibold text-primary-100">
                          {!updateStatus?.operationStatusAvailable ? t('Status de atualização indisponível') : updateActive ? t('Atualização em andamento') : updateFailed ? t('Atualização não concluída') : updateStatus?.updateAvailable ? t("Nova versão disponível") : t("Plataforma atualizada")}
                        </p>
                        <p className="mt-1 text-xs leading-relaxed text-primary-100/75">
                          {updateOperation && !targetSurpassed ? `${updateOperation.state}: ${updateOperation.code}` : updateStatus?.updateAvailable
                            ? t("Última versão: {{v0}}", { v0: updateStatus.latestVersion })
                            : t("Nenhuma atualização pendente no momento.")}
                        </p>
                      </div>
                    </div>

                    {updateStatus?.releaseNotes && (
                      <p className="mt-2 line-clamp-3 text-xs leading-relaxed text-slate-300">
                        {updateStatus.releaseNotes}
                      </p>
                    )}

                    <div className="mt-3 flex items-center gap-2">
                      <button
                        type="button"
                        onClick={handleTriggerUpdate}
                        disabled={!updateStatus?.updateAvailable || !updateStatus.operationStatusAvailable || updateActive || !!sessionStorage.getItem('system-update-operation')}
                        className="inline-flex items-center gap-2 rounded-sm bg-primary-600 px-3 py-2 text-xs font-semibold text-[#081006] shadow-sm transition-colors hover:bg-primary-500 disabled:cursor-not-allowed disabled:opacity-50"
                      >
                        {updateActive ? (
                          <Loader2 className="h-3.5 w-3.5 animate-spin" />
                        ) : (
                          <ArrowUpCircle className="h-3.5 w-3.5" />
                        )}
                        {updateActive ? t("Atualizando...") : t("Atualizar agora")}
                      </button>
                      <button
                        type="button"
                        onClick={() => setIsVersionPanelOpen(false)}
                        className="rounded-sm border border-white/10 px-3 py-2 text-xs font-medium text-slate-300 transition-colors hover:bg-white/5 hover:text-white"
                      >{t("Fechar")}</button>
                    </div>
                  </div>
                )}

                {!canManageSettings && (
                  <p className="rounded-xl border border-white/10 bg-white/[0.03] px-3 py-2 text-xs leading-relaxed text-slate-400">{t("Você pode consultar a tag atual e as releases, mas apenas admin/owner pode iniciar atualizações.")}</p>
                )}

                <div className="rounded-xl border border-white/10 bg-white/[0.03] p-3">
                  <p className="text-xs leading-relaxed text-slate-300">{t("O DunckOps é gratuito e open source (Apache-2.0). Se ele te ajuda, considere apoiar o projeto.")}</p>
                  <div className="mt-2 flex flex-wrap gap-x-4 gap-y-1 text-xs">
                    {supportLinks && (
                      <a href={sponsorUrl} target="_blank" rel="noopener noreferrer" className="inline-flex items-center gap-1 font-semibold text-pink-300 hover:text-pink-200">
                        <Heart className="h-3.5 w-3.5" />{t("Apoiar o projeto")}</a>
                    )}
                    <a href={repoUrl} target="_blank" rel="noopener noreferrer" className="inline-flex items-center gap-1 text-slate-300 hover:text-white">
                      <Star className="h-3.5 w-3.5" />{t("Estrela no GitHub")}</a>
                    <a href={issuesUrl} target="_blank" rel="noopener noreferrer" className="inline-flex items-center gap-1 text-slate-300 hover:text-white">
                      <ExternalLink className="h-3.5 w-3.5" />{t("Reportar um problema")}</a>
                  </div>
                </div>
              </div>
            </div>
          )}
        </div>
        {critical && (
         <button
            type="button"
            disabled={acknowledgeAlert.isPending}
            onClick={() => {
              acknowledgeAlert.mutate(critical.id, {
                onSuccess: () => {
                  toastSuccess(t("Alerta reconhecido"), t("O alerta continua ativo até que a verificação operacional confirme a recuperação."));
                },
                onError: (err) => {
                  toastError(t("Erro ao reconhecer alerta"), getApiErrorMessage(err));
                },
              });
            }}
            className="hidden rounded-lg border border-red-400/30 bg-red-500/10 px-3 py-1.5 text-xs font-medium text-red-200 hover:bg-red-500/20 active:bg-red-500/30 transition-all disabled:opacity-50 md:block cursor-pointer"
            title={t("Clique para reconhecer este alerta; a recuperação será confirmada automaticamente")}
          >
            {acknowledgeAlert.isPending ? t("Reconhecendo...") : t("Crítico: {{v0}}", { v0: formatAlertType(critical.type) })}
          </button>
        )}
        <div className="hidden text-right md:block">
          <p className="text-xs font-medium text-slate-200">{me?.user?.name || t("Sessão")}</p>
          <p className="text-[11px] text-slate-500">{me?.member?.role || me?.authType}</p>
        </div>
        {supportLinks && (
          <a href={sponsorUrl} target="_blank" rel="noopener noreferrer"
            className="hidden rounded-lg p-2 text-slate-400 transition-colors hover:bg-white/10 hover:text-pink-300 sm:inline-flex"
            title={t("Apoiar o projeto (GitHub Sponsors). Opcional: não libera nada.")} aria-label={t("Apoiar o projeto")}>
            <Heart className="h-5 w-5" />
          </a>
        )}
        <Link to="/alerts" className="relative rounded-lg p-2 text-slate-400 transition-colors hover:bg-white/10 hover:text-white" aria-label={t("Alertas")}>
          <Bell className="h-5 w-5" />
          {!!data?.pendingCount && <span className="absolute -right-1 -top-1 rounded-full bg-red-600 px-1.5 py-0.5 text-[10px] font-semibold text-white">{data.pendingCount}</span>}
        </Link>
        <button
          type="button"
          onClick={handleLogout}
          aria-label={t('Sair')}
          className="inline-flex items-center gap-2 rounded-sm border border-white/10 bg-white/[0.04] px-3 py-2 text-sm font-medium text-slate-300 transition-colors hover:border-primary-500/40 hover:bg-white/10 hover:text-white focus:outline-none focus:ring-2 focus:ring-primary-500 focus:ring-offset-2 focus:ring-offset-slate-950"
        >
          <LogOut className="h-4 w-4" /><span className="hidden sm:inline">{t("Sair")}</span></button>
      </div>
      {dialog}
    </header>
  );
}
