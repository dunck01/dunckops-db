import { t } from '../lib/i18n';
import { formatAlertMessage } from '../lib/alertMessage';
import { useState } from "react";
import { useNotificationLogs } from "../hooks/useNotificationSettings";
import { Card, CardContent, CardHeader, CardTitle } from "./ui/Card";
import { Pagination } from "./ui/Pagination";
import { Select } from "./ui/Select";
import { StatusBadge } from "./ui/StatusBadge";
import { formatDate } from "../lib/utils";
import { 
  Send, 
  RefreshCw, 
  AlertTriangle,
  Mail,
  MessageSquare
} from "lucide-react";

export function NotificationAuditLogs() {
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [channel, setChannel] = useState("");
  const [status, setStatus] = useState("");

  const { data, isLoading, isError, refetch, isRefetching } = useNotificationLogs(
    page,
    pageSize,
    channel,
    status
  );

  const getChannelIcon = (ch: string) => {
    switch (ch.toLowerCase()) {
      case "telegram":
        return <Send className="h-4 w-4 text-sky-400" />;
      case "slack":
        return <MessageSquare className="h-4 w-4 text-purple-400" />;
      case "teams":
        return <MessageSquare className="h-4 w-4 text-blue-400" />;
      case "email":
        return <Mail className="h-4 w-4 text-emerald-400" />;
      default:
        return <Send className="h-4 w-4 text-slate-400" />;
    }
  };

  return (
    <Card className="mt-6">
      <CardHeader className="flex flex-row items-center justify-between border-b border-white/5 pb-4">
        <div className="flex items-center gap-2">
          <Send className="h-5 w-5 text-primary-400" />
          <CardTitle>{t("Histórico de Disparos de Notificação")}</CardTitle>
        </div>
        <button 
          onClick={() => refetch()}
          disabled={isRefetching}
          className="flex items-center gap-1.5 px-3 py-1.5 bg-white/5 hover:bg-white/10 border border-white/10 rounded-lg text-xs font-semibold transition-all disabled:opacity-50"
        >
          <RefreshCw className={`h-3.5 w-3.5 ${isRefetching ? 'animate-spin' : ''}`} />{t("Atualizar Logs")}</button>
      </CardHeader>
      
      <div className="grid gap-4 py-4 px-6 md:grid-cols-2 bg-white/[0.01] border-b border-white/5">
        <Select 
          label={t("Canal")}
          value={channel} 
          onChange={(e) => {
            setChannel(e.target.value);
            setPage(1);
          }} 
          options={[
            { value: '', label: t("Todos") },
            { value: 'telegram', label: 'Telegram' }, 
            { value: 'slack', label: 'Slack' }, 
            { value: 'teams', label: 'Microsoft Teams' }, 
            { value: 'email', label: 'E-mail' }
          ]} 
        />
        <Select 
          label="Status" 
          value={status} 
          onChange={(e) => {
            setStatus(e.target.value);
            setPage(1);
          }} 
          options={[
            { value: '', label: t("Todos") },
            { value: 'success', label: t("Sucesso") },
            { value: 'failed', label: t("Falha") }
          ]} 
        />
      </div>

      <CardContent className="p-0">
        {isError ? (
          <div className="flex flex-col items-center justify-center py-12 text-red-400">
            <AlertTriangle className="h-10 w-10 mb-2" />
            <p className="text-sm">{t("Erro ao carregar histórico de notificações.")}</p>
          </div>
        ) : isLoading ? (
          <div className="flex justify-center py-12 text-slate-400">
            <div className="animate-spin rounded-full h-6 w-6 border-2 border-transparent border-t-primary-500 mr-2" />{t("Carregando auditoria...")}</div>
        ) : !data?.items.length ? (
          <div className="text-center py-12 text-slate-500 text-sm">{t("Nenhum disparo de notificação registrado no período ou filtros selecionados.")}</div>
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full text-left text-xs border-collapse">
              <thead>
                <tr className="border-b border-white/5 bg-white/[0.01] text-slate-400 font-semibold">
                  <th className="p-3 pl-6">Status</th>
                  <th className="p-3">{t("Canal")}</th>
                  <th className="p-3">{t("Destinatário")}</th>
                  <th className="p-3">{t("Alerta Vinculado")}</th>
                  <th className="p-3">{t("Erro")}</th>
                  <th className="p-3 pr-6 text-right">{t("Data de Envio")}</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-white/5 text-slate-300">
                {data.items.map((log) => {
                  const alertMessage = log.alertMessage && formatAlertMessage(log.alertType ?? "", log.alertMessage);
                  return (
                  <tr key={log.id} className="hover:bg-white/[0.01] transition-colors">
                    <td className="p-3 pl-6">
                      <StatusBadge status={log.status === "success" ? "success" : "critical"} />
                    </td>
                    <td className="p-3">
                      <div className="flex items-center gap-2">
                        {getChannelIcon(log.channel)}
                        <span className="capitalize">{log.channel}</span>
                      </div>
                    </td>
                    <td className="p-3 font-mono text-slate-400 truncate max-w-[150px]" title={log.recipient}>
                      {log.recipient}
                    </td>
                    <td className="p-3 max-w-[200px] truncate" title={alertMessage}>
                      {alertMessage || <span className="text-slate-500 italic font-sans">{t("Disparo de Teste")}</span>}
                    </td>
                    <td className="p-3 max-w-[200px] truncate font-mono text-rose-400" title={log.errorMessage || ''}>
                      {log.errorMessage || <span className="text-slate-500">—</span>}
                    </td>
                    <td className="p-3 pr-6 text-right text-slate-400">
                      {formatDate(log.sentAt)}
                    </td>
                  </tr>
                ); })}
              </tbody>
            </table>
          </div>
        )}
      </CardContent>
      
      {data && data.totalCount > 0 && (
        <Pagination 
          page={page}
          pageSize={pageSize}
          totalCount={data.totalCount}
          onPageChange={setPage}
          onPageSizeChange={setPageSize}
        />
      )}
    </Card>
  );
}
