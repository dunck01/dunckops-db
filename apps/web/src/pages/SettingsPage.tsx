import { t } from '../lib/i18n';
import { useState, useEffect } from "react";
import {
  Card,
  CardContent,
  CardHeader,
  CardTitle,
} from "../components/ui/Card";
import { Button } from "../components/ui/Button";
import { Input } from "../components/ui/Input";
import { useCompany, useUpdateCompany } from "../hooks/useCompany";
import {
  useNotificationSettings,
  useUpdateNotificationSettings,
  useTestNotificationSettings,
} from "../hooks/useNotificationSettings";
import {
  Zap,
  Users,
  Server,
  Info,
  Loader2,
  Send,
  MessageSquare,
  Download,
  RefreshCw,
  Copy,
  Palette,
} from "lucide-react";
import { usePermissions } from "../hooks/usePermissions";
import { MembersSettings } from "../components/MembersSettings";
import { ThemeSettings } from "../components/ThemeSettings";
import { NotificationAuditLogs } from "../components/NotificationAuditLogs";
import { useToast } from "../contexts/ToastContext";
import { useDownloadDiagnostics } from "../hooks/useOperational";
import { cn, copyToClipboard } from "../lib/utils";
import { getApiErrorMessage } from "../lib/apiError";
import { ExtraNotificationChannels, emptyEmail, emptyWebhook } from "../components/ExtraNotificationChannels";
import { ApiTokensCard } from "../components/ApiTokensCard";

type Tab = "operation" | "integrations" | "members" | "appearance";

export function SettingsPage() {
  const [activeTab, setActiveTab] = useState<Tab>("operation");
  const { data: company, isLoading } = useCompany();

  // Custom Hooks para Configurações de Notificação
  const { data: notificationSettings } = useNotificationSettings();
  const updateNotifications = useUpdateNotificationSettings();
  const testNotifications = useTestNotificationSettings();

  const handleTestChannel = (channel: string) => {
    testNotifications.mutate(
      { channel, ...notifForm },
      {
        onSuccess: () => {
          success(
            t("Alerta de teste enviado"),
            t("O alerta de teste para o canal {{v0}} foi disparado com sucesso!", { v0: channel.toUpperCase() }),
          );
        },
        onError: (err) => {
          toastError(
            t("Erro no teste de canal"),
            getApiErrorMessage(
              err,
              t("Falha ao disparar o alerta de teste. Verifique as credenciais digitadas."),
            ),
          );
        },
      },
    );
  };

  const [notifForm, setNotifForm] = useState({
    telegramEnabled: false,
    telegramBotToken: "",
    telegramChatId: "",
    slackEnabled: false,
    slackWebhookUrl: "",
    teamsEnabled: false,
    teamsWebhookUrl: "",
    discordEnabled: false,
    discordWebhookUrl: "",
    email: emptyEmail,
    webhook: emptyWebhook,
    mattermost: emptyWebhook,
  });

  useEffect(() => {
    if (notificationSettings) {
      setNotifForm({
        telegramEnabled: notificationSettings.telegramEnabled || false,
        telegramBotToken: notificationSettings.telegramBotToken || "",
        telegramChatId: notificationSettings.telegramChatId || "",
        slackEnabled: notificationSettings.slackEnabled || false,
        slackWebhookUrl: notificationSettings.slackWebhookUrl || "",
        teamsEnabled: notificationSettings.teamsEnabled || false,
        teamsWebhookUrl: notificationSettings.teamsWebhookUrl || "",
        discordEnabled: notificationSettings.discordEnabled || false,
        discordWebhookUrl: notificationSettings.discordWebhookUrl || "",
        email: notificationSettings.email ?? emptyEmail,
        mattermost: notificationSettings.mattermost ?? emptyWebhook,
        webhook: notificationSettings.webhook ?? emptyWebhook,
      });
    }
  }, [notificationSettings]);

  const handleSaveNotifications = (e: React.FormEvent) => {
    e.preventDefault();
    updateNotifications.mutate(notifForm, {
      onSuccess: () =>
        success(
          t("Integrações de alerta salvas"),
          t("As configurações dos canais de notificação foram atualizadas com sucesso."),
        ),
      onError: (error) =>
        toastError(
          t("Erro ao salvar integrações"),
          getApiErrorMessage(
            error,
            t("Não foi possível atualizar as configurações de alerta."),
          ),
        ),
    });
  };
  const { can } = usePermissions();
  const { success, error: toastError } = useToast();

  const [maxLines, setMaxLines] = useState(1000);
  const downloadDiagnostics = useDownloadDiagnostics();
  const [downloadingLogs, setDownloadingLogs] = useState(false);

  const handleDownloadLogs = async () => {
    try {
      setDownloadingLogs(true);
      await downloadDiagnostics.mutateAsync(maxLines);
      success(t("Sucesso"), t("Logs de diagnóstico exportados com sucesso!"));
    } catch (err: any) {
      toastError(
        t("Erro ao exportar logs"),
        getApiErrorMessage(err) || t("Falha técnica ao baixar arquivo de logs."),
      );
    } finally {
      setDownloadingLogs(false);
    }
  };

  const updateCommand =
    "curl -fsSL https://get.dunckops.com/install.sh | sudo bash";

  const handleCopyUpdateCommand = async () => {
    await copyToClipboard(updateCommand);
    success(
      t("Comando copiado"),
      t("Execute o comando na VPS para atualizar a instância manualmente."),
    );
  };

  const canManageSettings = can("manage_settings");
  const canManageMembers = can("manage_members");
  const tabs: { id: Tab; label: string; icon: React.ReactNode }[] = [
    {
      id: "operation",
      label: t("Operação Local"),
      icon: <Server className="h-4 w-4" />,
    },
    {
      id: "integrations",
      label: t("Integrações"),
      icon: <Zap className="h-4 w-4" />,
    },
    {
      id: "appearance",
      label: t("Aparência"),
      icon: <Palette className="h-4 w-4" />,
    },
    ...(canManageMembers
      ? [
          {
            id: "members" as const,
            label: t("Membros"),
            icon: <Users className="h-4 w-4" />,
          },
        ]
      : []),
  ];

  useEffect(() => {
    if (activeTab === "members" && !canManageMembers) {
      setActiveTab("operation");
    }
  }, [activeTab, canManageMembers]);

  if (isLoading)
    return (
      <div className="flex items-center justify-center py-20 text-slate-500">
        <div className="animate-spin rounded-full h-6 w-6 border-2 border-transparent border-t-primary-500 mr-3" />{t("Carregando configurações...")}</div>
    );

  return (
    <div className="mx-auto max-w-5xl space-y-6">
      <div>
        <h1 className="mt-2 text-3xl font-bold text-primary-400">{t("Configurações")}</h1>
        <p className="text-sm text-slate-500 mt-1">{t("Gerencie a sua instância e integrações de alerta.")}</p>
      </div>

      {/* Tab bar */}
      <div
        className="flex gap-1 rounded-xl border border-white/5 bg-white/[0.02] p-1.5"
        role="tablist"
      >
        {tabs.map((tab) => (
          <button
            key={tab.id}
            id={`settings-tab-${tab.id}`}
            role="tab"
            aria-selected={activeTab === tab.id}
            onClick={() => setActiveTab(tab.id)}
            className={cn(
              "flex-1 flex items-center justify-center gap-2 rounded-lg px-3 py-2.5 text-xs font-semibold transition-all",
              activeTab === tab.id
                ? "bg-primary-600/20 text-primary-300 border border-primary-500/50 shadow-sm"
                : "text-slate-500 hover:text-slate-300 hover:bg-white/5",
            )}
          >
            {tab.icon}
            <span className="hidden sm:inline">{tab.label}</span>
          </button>
        ))}
      </div>

      {/* Tab: Operação Local */}
      {activeTab === "operation" && (
        <Card>
          <CardHeader>
            <div className="flex items-center gap-2">
              <Server className="h-5 w-5 text-sky-400" />
              <CardTitle>{t("Operação Local")}</CardTitle>
            </div>
          </CardHeader>
          <CardContent className="space-y-4">
            <div className="rounded-xl border border-sky-500/20 bg-sky-500/5 p-4 flex items-start gap-3">
              <Info className="h-4 w-4 text-sky-400 flex-shrink-0 mt-0.5" />
              <p className="text-sm text-sky-300">{t("Esta seção exibe informações sobre a instância local da DunckOps Platform e configurações de operação interna.")}</p>
            </div>
            <div className="grid gap-4 md:grid-cols-2">
              <div className="rounded-xl border border-white/5 bg-white/[0.02] p-4">
                <p className="text-xs uppercase tracking-[0.18em] text-slate-500">{t("Versão")}</p>
                <p className="mt-2 text-base font-semibold text-slate-50">
                  DunckOps Platform
                </p>
                <p className="text-xs text-slate-500 mt-1">{t("v0.2.0 — Fase 2: Automação")}</p>
              </div>
              <div className="rounded-xl border border-white/5 bg-white/[0.02] p-4">
                <p className="text-xs uppercase tracking-[0.18em] text-slate-500">{t("Organização")}</p>
                <CompanyNameField name={company?.name} canEdit={canManageSettings} />
                <p className="text-xs text-slate-500 mt-1">
                  ID:{" "}
                  <span className="font-mono">{company?.id?.slice(0, 8)}…</span>
                </p>
              </div>
            </div>

            <div className="rounded-xl border border-amber-500/20 bg-amber-500/5 p-4">
              <div className="flex items-start gap-3">
                <RefreshCw className="mt-0.5 h-4 w-4 flex-shrink-0 text-amber-300" />
                <div className="min-w-0 flex-1 space-y-3">
                  <div>
                    <h4 className="text-sm font-semibold text-amber-100">{t("Atualizações manuais")}</h4>
                    <p className="mt-1 text-xs leading-relaxed text-amber-200/80">{t("A DunckOps não atualiza automaticamente a sua VPS. Quando houver nova versão, execute o comando abaixo no servidor para baixar as imagens novas e reiniciar os serviços.")}</p>
                  </div>
                  <div className="flex flex-col gap-2 rounded-lg border border-white/10 bg-slate-950/80 p-3 sm:flex-row sm:items-center">
                    <code className="min-w-0 flex-1 overflow-x-auto whitespace-nowrap text-xs text-slate-200">
                      {updateCommand}
                    </code>
                    <Button
                      type="button"
                      onClick={handleCopyUpdateCommand}
                      className="w-full gap-2 sm:w-auto"
                    >
                      <Copy className="h-4 w-4" />{t("Copiar")}</Button>
                  </div>
                  <p className="text-xs text-amber-200/70">{t("Recomendação: faça backup antes de atualizar e acompanhe os logs após o processo.")}</p>
                </div>
              </div>
            </div>

            <div className="border-t border-white/5 pt-4 space-y-4">
              <div>
                <h4 className="text-sm font-semibold text-slate-200">{t("Suporte & Diagnóstico")}</h4>
                <p className="text-xs text-slate-400 mt-1">{t("Se você estiver enfrentando problemas técnicos na sua VPS, exporte os logs sanitizados da aplicação para análise da equipe de suporte. Dados sensíveis (como credenciais e chaves) serão removidos automaticamente.")}</p>
              </div>

              <div className="flex flex-col sm:flex-row gap-3 items-center">
                <div className="flex items-center gap-2 bg-zinc-900 border border-white/10 rounded-lg px-3 py-1.5 w-full sm:w-auto">
                  <label className="text-xs font-medium text-slate-400 whitespace-nowrap">{t("Linhas a exportar:")}</label>
                  <select
                    className="bg-transparent border-none text-xs text-white font-sans focus:outline-none cursor-pointer pr-1"
                    value={maxLines}
                    onChange={(e) => setMaxLines(Number(e.target.value))}
                  >
                    <option value={500}>{t("Últimas 500 linhas")}</option>
                    <option value={1000}>{t("Últimas 1.000 linhas")}</option>
                    <option value={5000}>{t("Últimas 5.000 linhas")}</option>
                    <option value={10000}>{t("Últimas 10.000 linhas")}</option>
                  </select>
                </div>

                <Button
                  onClick={handleDownloadLogs}
                  disabled={downloadingLogs}
                  className="w-full sm:w-auto flex items-center justify-center gap-2 bg-sky-500 hover:bg-sky-600 text-white border-none shadow-lg shadow-sky-500/10 active:scale-98 transition-all duration-200"
                >
                  {downloadingLogs ? (
                    <Loader2 className="h-4 w-4 animate-spin" />
                  ) : (
                    <Download className="h-4 w-4" />
                  )}
                  {downloadingLogs
                    ? t("Exportando...")
                    : t("Exportar Logs de Diagnóstico")}
                </Button>
              </div>
            </div>
          </CardContent>
        </Card>
      )}

      {/* Tab: Integrações */}
      {activeTab === "integrations" && (
        <div>
          {/* Card: Notificações de Alerta */}
          <Card className="flex flex-col h-full">
            <CardHeader>
              <div className="flex items-center gap-2">
                <Send className="h-5 w-5 text-primary-400" />
                <CardTitle>{t("Integrações de Alerta")}</CardTitle>
              </div>
            </CardHeader>
            <CardContent className="flex-1">
              <form onSubmit={handleSaveNotifications} className="space-y-6">
                <p className="text-xs text-slate-400 leading-relaxed">{t("Configure os canais ativamente utilizados para receber alertas de integridade, falhas de backup e execuções de auto-healing.")}</p>

                {/* Canal: Telegram */}
                <div
                  className={cn(
                    "p-4 rounded-xl border transition-all",
                    notifForm.telegramEnabled
                      ? "border-primary-500/30 bg-primary-500/[0.02]"
                      : "border-white/5 bg-transparent opacity-60",
                  )}
                >
                  <div className="flex items-center justify-between mb-3">
                    <div className="flex items-center gap-2">
                      <Send className="h-4 w-4 text-sky-400" />
                      <span className="text-xs font-semibold text-slate-200">
                        Telegram Bot
                      </span>
                    </div>
                    <div className="flex items-center gap-3">
                      {notifForm.telegramEnabled && (
                        <button
                          type="button"
                          className="text-[10px] uppercase tracking-wider font-bold text-sky-400 hover:text-sky-300 disabled:opacity-50 transition-colors"
                          disabled={
                            testNotifications.isPending || !canManageSettings
                          }
                          onClick={() => handleTestChannel("telegram")}
                        >
                          {testNotifications.isPending
                            ? t("Enviando...")
                            : t("Enviar Teste")}
                        </button>
                      )}
                      <label className="relative inline-flex items-center cursor-pointer">
                        <input
                          type="checkbox"
                          className="sr-only peer"
                          checked={notifForm.telegramEnabled}
                          onChange={(e) =>
                            setNotifForm({
                              ...notifForm,
                              telegramEnabled: e.target.checked,
                            })
                          }
                          disabled={!canManageSettings}
                        />
                        <div className="w-9 h-5 bg-slate-800 peer-focus:outline-none rounded-full peer peer-checked:after:translate-x-full peer-checked:after:border-white after:content-[''] after:absolute after:top-[2px] after:left-[2px] after:bg-slate-300 after:border-slate-300 after:border after:rounded-full after:h-4 after:w-4 after:transition-all peer-checked:bg-primary-600"></div>
                      </label>
                    </div>
                  </div>
                  {notifForm.telegramEnabled && (
                    <div className="space-y-3 mt-4 pt-3 border-t border-white/5">
                      <Input
                        label={t("Token do Bot Telegram")}
                        type="password"
                        placeholder={
                          notifForm.telegramBotToken
                            ? "********"
                            : t("Digite o token do bot")
                        }
                        value={notifForm.telegramBotToken}
                        onChange={(e) =>
                          setNotifForm({
                            ...notifForm,
                            telegramBotToken: e.target.value,
                          })
                        }
                        disabled={!canManageSettings}
                      />
                      <Input
                        label={t("ID do Chat")}
                        placeholder={t("Ex: -100123456789 ou 987654321")}
                        value={notifForm.telegramChatId}
                        onChange={(e) =>
                          setNotifForm({
                            ...notifForm,
                            telegramChatId: e.target.value,
                          })
                        }
                        disabled={!canManageSettings}
                      />
                    </div>
                  )}
                </div>

                {/* Canal: Slack */}
                <div
                  className={cn(
                    "p-4 rounded-xl border transition-all",
                    notifForm.slackEnabled
                      ? "border-primary-500/30 bg-primary-500/[0.02]"
                      : "border-white/5 bg-transparent opacity-60",
                  )}
                >
                  <div className="flex items-center justify-between mb-3">
                    <div className="flex items-center gap-2">
                      <MessageSquare className="h-4 w-4 text-purple-400" />
                      <span className="text-xs font-semibold text-slate-200">
                        Slack Webhook
                      </span>
                    </div>
                    <div className="flex items-center gap-3">
                      {notifForm.slackEnabled && (
                        <button
                          type="button"
                          className="text-[10px] uppercase tracking-wider font-bold text-purple-400 hover:text-purple-300 disabled:opacity-50 transition-colors"
                          disabled={
                            testNotifications.isPending || !canManageSettings
                          }
                          onClick={() => handleTestChannel("slack")}
                        >
                          {testNotifications.isPending
                            ? t("Enviando...")
                            : t("Enviar Teste")}
                        </button>
                      )}
                      <label className="relative inline-flex items-center cursor-pointer">
                        <input
                          type="checkbox"
                          className="sr-only peer"
                          checked={notifForm.slackEnabled}
                          onChange={(e) =>
                            setNotifForm({
                              ...notifForm,
                              slackEnabled: e.target.checked,
                            })
                          }
                          disabled={!canManageSettings}
                        />
                        <div className="w-9 h-5 bg-slate-800 peer-focus:outline-none rounded-full peer peer-checked:after:translate-x-full peer-checked:after:border-white after:content-[''] after:absolute after:top-[2px] after:left-[2px] after:bg-slate-300 after:border-slate-300 after:border after:rounded-full after:h-4 after:w-4 after:transition-all peer-checked:bg-primary-600"></div>
                      </label>
                    </div>
                  </div>
                  {notifForm.slackEnabled && (
                    <div className="space-y-3 mt-4 pt-3 border-t border-white/5">
                      <Input
                        label={t("URL do Webhook do Slack")}
                        placeholder="https://hooks.slack.com/services/..."
                        value={notifForm.slackWebhookUrl}
                        onChange={(e) =>
                          setNotifForm({
                            ...notifForm,
                            slackWebhookUrl: e.target.value,
                          })
                        }
                        disabled={!canManageSettings}
                      />
                    </div>
                  )}
                </div>

                {/* Canal: Microsoft Teams */}
                <div
                  className={cn(
                    "p-4 rounded-xl border transition-all",
                    notifForm.teamsEnabled
                      ? "border-primary-500/30 bg-primary-500/[0.02]"
                      : "border-white/5 bg-transparent opacity-60",
                  )}
                >
                  <div className="flex items-center justify-between mb-3">
                    <div className="flex items-center gap-2">
                      <MessageSquare className="h-4 w-4 text-blue-400" />
                      <span className="text-xs font-semibold text-slate-200">
                        Microsoft Teams Webhook
                      </span>
                    </div>
                    <div className="flex items-center gap-3">
                      {notifForm.teamsEnabled && (
                        <button
                          type="button"
                          className="text-[10px] uppercase tracking-wider font-bold text-blue-400 hover:text-blue-300 disabled:opacity-50 transition-colors"
                          disabled={
                            testNotifications.isPending || !canManageSettings
                          }
                          onClick={() => handleTestChannel("teams")}
                        >
                          {testNotifications.isPending
                            ? t("Enviando...")
                            : t("Enviar Teste")}
                        </button>
                      )}
                      <label className="relative inline-flex items-center cursor-pointer">
                        <input
                          type="checkbox"
                          className="sr-only peer"
                          checked={notifForm.teamsEnabled}
                          onChange={(e) =>
                            setNotifForm({
                              ...notifForm,
                              teamsEnabled: e.target.checked,
                            })
                          }
                          disabled={!canManageSettings}
                        />
                        <div className="w-9 h-5 bg-slate-800 peer-focus:outline-none rounded-full peer peer-checked:after:translate-x-full peer-checked:after:border-white after:content-[''] after:absolute after:top-[2px] after:left-[2px] after:bg-slate-300 after:border-slate-300 after:border after:rounded-full after:h-4 after:w-4 after:transition-all peer-checked:bg-primary-600"></div>
                      </label>
                    </div>
                  </div>
                  {notifForm.teamsEnabled && (
                    <div className="space-y-3 mt-4 pt-3 border-t border-white/5">
                      <Input
                        label={t("URL do Webhook do Teams")}
                        placeholder="https://outlook.office.com/webhook/..."
                        value={notifForm.teamsWebhookUrl}
                        onChange={(e) =>
                          setNotifForm({
                            ...notifForm,
                            teamsWebhookUrl: e.target.value,
                          })
                        }
                        disabled={!canManageSettings}
                      />
                    </div>
                  )}
                </div>

                {/* Canal: Discord */}
                <div
                  className={cn(
                    "p-4 rounded-xl border transition-all",
                    notifForm.discordEnabled
                      ? "border-primary-500/30 bg-primary-500/[0.02]"
                      : "border-white/5 bg-transparent opacity-60",
                  )}
                >
                  <div className="flex items-center justify-between mb-3">
                    <div className="flex items-center gap-2">
                      <MessageSquare className="h-4 w-4 text-indigo-400" />
                      <span className="text-xs font-semibold text-slate-200">
                        Discord Webhook
                      </span>
                    </div>
                    <div className="flex items-center gap-3">
                      {notifForm.discordEnabled && (
                        <button
                          type="button"
                          className="text-[10px] uppercase tracking-wider font-bold text-indigo-400 hover:text-indigo-300 disabled:opacity-50 transition-colors"
                          disabled={
                            testNotifications.isPending || !canManageSettings
                          }
                          onClick={() => handleTestChannel("discord")}
                        >
                          {testNotifications.isPending
                            ? t("Enviando...")
                            : t("Enviar Teste")}
                        </button>
                      )}
                      <label className="relative inline-flex items-center cursor-pointer">
                        <input
                          type="checkbox"
                          className="sr-only peer"
                          checked={notifForm.discordEnabled}
                          onChange={(e) =>
                            setNotifForm({
                              ...notifForm,
                              discordEnabled: e.target.checked,
                            })
                          }
                          disabled={!canManageSettings}
                        />
                        <div className="w-9 h-5 bg-slate-800 peer-focus:outline-none rounded-full peer peer-checked:after:translate-x-full peer-checked:after:border-white after:content-[''] after:absolute after:top-[2px] after:left-[2px] after:bg-slate-300 after:border-slate-300 after:border after:rounded-full after:h-4 after:w-4 after:transition-all peer-checked:bg-primary-600"></div>
                      </label>
                    </div>
                  </div>
                  {notifForm.discordEnabled && (
                    <div className="space-y-3 mt-4 pt-3 border-t border-white/5">
                      <Input
                        label={t("URL do Webhook do Discord")}
                        placeholder="https://discord.com/api/webhooks/..."
                        value={notifForm.discordWebhookUrl}
                        onChange={(e) =>
                          setNotifForm({
                            ...notifForm,
                            discordWebhookUrl: e.target.value,
                          })
                        }
                        disabled={!canManageSettings}
                      />
                    </div>
                  )}
                </div>

                <ExtraNotificationChannels email={notifForm.email} webhook={notifForm.webhook} mattermost={notifForm.mattermost}
                  onMattermost={mattermost => setNotifForm({ ...notifForm, mattermost })}
                  onEmail={email => setNotifForm({ ...notifForm, email })} onWebhook={webhook => setNotifForm({ ...notifForm, webhook })}
                  onTest={handleTestChannel} testing={testNotifications.isPending} disabled={!canManageSettings} />

                <Button
                  type="submit"
                  isLoading={updateNotifications.isPending}
                  disabled={!canManageSettings}
                >{t("Salvar Configurações de Alerta")}</Button>
              </form>
            </CardContent>
          </Card>

          <NotificationAuditLogs />

          {canManageSettings && <ApiTokensCard />}
        </div>
      )}

      {/* Tab: Aparência */}
      {activeTab === "appearance" && <ThemeSettings />}

      {/* Tab: Membros */}
      {activeTab === "members" && canManageMembers && <MembersSettings />}
    </div>
  );
}

function CompanyNameField({ name, canEdit }: { name?: string; canEdit: boolean }) {
  const update = useUpdateCompany();
  const { success, error: toastError } = useToast();
  const [draft, setDraft] = useState<string | null>(null);

  if (draft === null) {
    return (
      <div className="mt-2 flex items-center gap-2">
        <p className="min-w-0 truncate text-base font-semibold text-slate-50">{name || "—"}</p>
        {canEdit && name && (
          <Button type="button" variant="ghost" size="sm" onClick={() => setDraft(name)}>{t("Renomear")}</Button>
        )}
      </div>
    );
  }

  const save = () => {
    const value = draft.trim();
    if (!value || value === name) { setDraft(null); return; }
    update.mutate({ name: value }, {
      onSuccess: () => { setDraft(null); success(t("Organização renomeada.")); },
      onError: (error) => toastError(getApiErrorMessage(error, t("Não foi possível renomear a organização."))),
    });
  };

  return (
    <form className="mt-2 flex items-center gap-2" onSubmit={(event) => { event.preventDefault(); save(); }}>
      <Input aria-label={t("Nome da organização")} value={draft} maxLength={160} onChange={(event) => setDraft(event.target.value)} autoFocus />
      <Button type="submit" size="sm" isLoading={update.isPending}>{t("Salvar")}</Button>
      <Button type="button" variant="ghost" size="sm" onClick={() => setDraft(null)}>{t("Cancelar")}</Button>
    </form>
  );
}
