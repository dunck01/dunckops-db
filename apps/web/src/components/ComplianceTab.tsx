import { t } from '../lib/i18n';
import { useDatabaseComplianceReport } from "../hooks/useDatabaseComplianceReport";
import { ShieldCheck, AlertTriangle, CheckCircle2, Clock, FileJson, Sparkles, TrendingUp, XCircle, RefreshCw, Printer } from "lucide-react";
import { Card, CardContent, CardHeader, CardTitle } from "./ui/Card";
import { Button } from "./ui/Button";
import { formatDate, formatNumber, getEngineLogTerm } from "../lib/utils";

interface ComplianceTabProps {
  databaseId: string;
  engine?: string | number | null;
}

// API sends "verified;tables=N;rows=M"; older drills carry only "verified" or free text.
function drillEvidence(result: string | null) {
  if (!result) return t("Integridade lógica verificada.");
  if (!result.startsWith("verified")) return result;
  const tables = /tables=(\d+)/.exec(result)?.[1];
  const rows = /rows=(\d+)/.exec(result)?.[1];
  if (tables && rows) return t("Clone restaurado e lido: {{v0}} tabelas, {{v1}} linhas.", { v0: formatNumber(Number(tables)), v1: formatNumber(Number(rows)) });
  if (tables) return t("Clone restaurado: {{v0}} tabelas. Linhas não contadas.", { v0: formatNumber(Number(tables)) });
  return t("Clone restaurado e respondeu a consultas.");
}

export function ComplianceTab({ databaseId, engine }: ComplianceTabProps) {
  const { data: report, isLoading, isError, refetch } = useDatabaseComplianceReport(databaseId);
  const logTerm = getEngineLogTerm(engine);

  if (isLoading) {
    return (
      <div className="flex flex-col items-center justify-center py-20 space-y-4">
        <RefreshCw className="h-8 w-8 animate-spin text-primary-400" />
        <p className="text-sm text-slate-400">{t("Gerando relatório de conformidade de DR...")}</p>
      </div>
    );
  }

  if (isError || !report) {
    return (
      <div className="rounded-xl border border-red-500/20 bg-red-500/5 p-8 text-center space-y-4">
        <AlertTriangle className="mx-auto h-12 w-12 text-red-400" />
        <h3 className="text-lg font-bold text-slate-200">{t("Falha ao obter relatório")}</h3>
        <p className="text-sm text-slate-400 max-w-md mx-auto">{t("Não foi possível carregar as métricas de conformidade e RPO/RTO deste banco de dados. Tente novamente mais tarde.")}</p>
        <Button variant="ghost" onClick={() => refetch()} className="mx-auto flex items-center gap-2">
          <RefreshCw className="h-4 w-4" /> {t("Tentar Novamente")}</Button>
      </div>
    );
  }

  const getScoreColor = (score: number) => {
    if (score >= 90) return "text-emerald-400 border-emerald-500/30 bg-emerald-500/5";
    if (score >= 70) return "text-yellow-400 border-yellow-500/30 bg-yellow-500/5";
    return "text-red-400 border-red-500/30 bg-red-500/5";
  };

  const formatRto = (seconds: number) => {
    if (seconds === 0) return "N/A";
    if (seconds < 60) return `${Math.round(seconds)}s`;
    const mins = Math.floor(seconds / 60);
    const secs = Math.round(seconds % 60);
    return secs > 0 ? `${mins}m ${secs}s` : `${mins}m`;
  };

  const formatRpo = (minutes: number) => {
    if (minutes === -1) return report.metricStale ? t("Telemetria indisponível") : t("Sem {{v0}} confirmado", { v0: logTerm });
    if (minutes < 60) return `${minutes}m`;
    const hours = Math.floor(minutes / 60);
    const mins = minutes % 60;
    return mins > 0 ? `${hours}h ${mins}m` : `${hours}h`;
  };

  const getScoreStatus = (score: number) => {
    if (score >= 90) return t("Conformidade Excelente");
    if (score >= 70) return t("Atenção Requerida");
    return t("DR Comprometido");
  };

  const exportToJson = () => {
    const dataStr = "data:text/json;charset=utf-8," + encodeURIComponent(JSON.stringify(report, null, 2));
    const downloadAnchor = document.createElement('a');
    downloadAnchor.setAttribute("href", dataStr);
    downloadAnchor.setAttribute("download", `compliance_report_${report.databaseName.toLowerCase()}_${new Date().toISOString().slice(0,10)}.json`);
    document.body.appendChild(downloadAnchor);
    downloadAnchor.click();
    downloadAnchor.remove();
  };

  const handlePrint = () => {
    window.print();
  };

  return (
    <div className="space-y-6 animate-fade-in print:p-8 print:bg-white print:text-black">
      {/* Cabeçalho da conformidade */}
      <div className="flex flex-col sm:flex-row sm:items-center sm:justify-between gap-4 print:hidden">
        <div>
          <h3 className="text-xl font-bold text-slate-200">{t("Auditoria de TI & Resiliência")}</h3>
          <p className="text-sm text-slate-400">{t("Verificação de objetivos RPO/RTO e logs de simulações periódicas (Drills).")}</p>
        </div>
        <div className="flex gap-2">
          <Button variant="ghost" onClick={handlePrint} className="flex items-center gap-2 border border-white/10 hover:bg-white/5">
            <Printer className="h-4 w-4" /> {t("Imprimir Relatório")}</Button>
          <Button variant="secondary" onClick={exportToJson} className="flex items-center gap-2">
            <FileJson className="h-4 w-4" /> {t("Exportar Dados (JSON)")}</Button>
        </div>
      </div>

      {/* Grid Principal: Score e Métricas Rápidas */}
      <div className="grid gap-6 md:grid-cols-3">
        {/* Score de Resiliência */}
        <Card className={`md:col-span-1 border transition-all ${getScoreColor(report.resilienceScore)}`}>
          <CardHeader className="pb-2">
            <CardTitle className="text-sm font-semibold tracking-wider uppercase text-slate-400 flex items-center justify-between">{t("Score Geral de DR")}<Sparkles className="h-4 w-4 text-purple-400" />
            </CardTitle>
          </CardHeader>
          <CardContent className="flex flex-col items-center justify-center py-6 text-center">
            <div className="relative flex items-center justify-center">
              {/* Círculo de Progresso */}
              <svg className="w-32 h-32 transform -rotate-90">
                <circle
                  cx="64"
                  cy="64"
                  r="54"
                  stroke="currentColor"
                  strokeWidth="8"
                  fill="transparent"
                  className="opacity-10 text-slate-400"
                />
                <circle
                  cx="64"
                  cy="64"
                  r="54"
                  stroke="currentColor"
                  strokeWidth="8"
                  fill="transparent"
                  strokeDasharray={339.292}
                  strokeDashoffset={339.292 - (339.292 * report.resilienceScore) / 100}
                  className="transition-all duration-1000 ease-out"
                />
              </svg>
              <span className="absolute text-4xl font-extrabold text-white">{report.resilienceScore}</span>
            </div>
            <h4 className="mt-4 font-bold text-lg text-slate-200">{getScoreStatus(report.resilienceScore)}</h4>
            <p className="text-xs text-slate-400 mt-1">{t("Calculado com base na estabilidade dos logs {{v0}}, RPO e tempo médio de recuperação (RTO).", { v0: logTerm })}</p>
            <p className={`mt-3 text-xs ${report.hasIntegrityGaps ? 'text-red-400' : report.confirmedWalCount === 0 || report.metricStale ? 'text-amber-400' : 'text-primary-400'}`}>
              {report.hasIntegrityGaps
                ? t("Gaps físicos detectados na cadeia de {{v0}}.", { v0: logTerm })
                : report.confirmedWalCount === 0
                  ? t("Aguardando confirmação de checksum dos artefatos de {{v0}}.", { v0: logTerm })
                  : report.metricStale
                    ? t("Telemetria de {{v0}} desatualizada; RPO inconclusivo.", { v0: logTerm })
                    : t("{{v0}} {{v1}} com checksum confirmado.", { v0: report.confirmedWalCount, v1: logTerm })}
            </p>
          </CardContent>
        </Card>

        {/* Cards de Métricas Principais */}
        <div className="md:col-span-2 grid gap-6 grid-cols-1 sm:grid-cols-2">
          {/* Card RPO */}
          <Card className="bg-slate-900/40 border-white/5 flex flex-col justify-between">
            <CardHeader className="pb-2">
              <CardTitle className="text-sm font-semibold text-slate-400 flex items-center gap-2">
                <Clock className="h-4 w-4 text-primary-400" /> {t("RPO Efetivo (Atual)")}</CardTitle>
            </CardHeader>
            <CardContent>
              <div className="text-3xl font-extrabold text-slate-100">{formatRpo(report.rpoMinutes)}</div>
              <p className="text-xs text-slate-400 mt-2 leading-relaxed">{t("Janela de tempo máxima de transações expostas caso o banco original falhe agora.")}</p>
              {report.rpoMinutes !== -1 && report.rpoTargetMinutes && (
                <div className={`mt-3 inline-flex items-center gap-1 text-[10px] font-semibold px-2 py-0.5 rounded-full ${report.rpoMinutes <= report.rpoTargetMinutes ? 'bg-emerald-500/10 text-emerald-400' : 'bg-yellow-500/10 text-yellow-400'}`}>
                  <TrendingUp className="h-3 w-3" /> {report.rpoMinutes <= report.rpoTargetMinutes ? t("Dentro da meta") : t("Meta: {{v0}}", { v0: formatRpo(report.rpoTargetMinutes) })}
                </div>
              )}
            </CardContent>
          </Card>

          {/* Card RTO */}
          <Card className="bg-slate-900/40 border-white/5 flex flex-col justify-between">
            <CardHeader className="pb-2">
              <CardTitle className="text-sm font-semibold text-slate-400 flex items-center gap-2">
                <ShieldCheck className="h-4 w-4 text-primary-400" /> {t("RTO Médio de Validação")}</CardTitle>
            </CardHeader>
            <CardContent>
              <div className="text-3xl font-extrabold text-slate-100">{formatRto(report.averageRtoSeconds)}</div>
              <p className="text-xs text-slate-400 mt-2 leading-relaxed">{t("Tempo médio necessário para restaurar a integridade lógica em instâncias isoladas de validação.")}</p>
              <div className="mt-3 text-[10px] text-slate-500 font-mono">{t("Último Drill:")} {formatRto(report.latestRtoSeconds)}
              </div>
            </CardContent>
          </Card>

          {/* Card Taxa de Sucesso dos Drills */}
          <Card className="bg-slate-900/40 border-white/5 flex flex-col justify-between">
            <CardHeader className="pb-2">
              <CardTitle className="text-sm font-semibold text-slate-400 flex items-center gap-2">
                <CheckCircle2 className="h-4 w-4 text-primary-400" /> {t("Sucesso dos Restore Drills")}</CardTitle>
            </CardHeader>
            <CardContent>
              <div className="text-3xl font-extrabold text-slate-100">{formatNumber(report.successRate, 1)}%</div>
              <p className="text-xs text-slate-400 mt-2 leading-relaxed">{t("Proporção de validações de restore bem-sucedidas em relação ao total de simulações.")}</p>
              <div className="mt-3 text-[10px] text-slate-500 font-mono">{t("Execuções:")} {report.successfulDrills}/{report.totalDrills}
              </div>
            </CardContent>
          </Card>

          {/* Card Auditoria */}
          <Card className="bg-slate-900/40 border-white/5 flex flex-col justify-between">
            <CardHeader className="pb-2">
              <CardTitle className="text-sm font-semibold text-slate-400 flex items-center gap-2">
                <AlertTriangle className="h-4 w-4 text-primary-400" /> {t("Drills com Falha")}</CardTitle>
            </CardHeader>
            <CardContent>
              <div className="text-3xl font-extrabold text-slate-100">{report.failedDrills}</div>
              <p className="text-xs text-slate-400 mt-2 leading-relaxed">{t("Erros ou incompatibilidades de integridade de dados detectadas durante as simulações.")}</p>
              {report.totalDrills === 0 ? (
                <div className="mt-3 inline-flex items-center gap-1 text-[10px] font-semibold px-2 py-0.5 rounded-full bg-yellow-500/10 text-yellow-400">{t("Nenhum drill executado")}</div>
              ) : report.latestDrillStatus !== "Completed" ? (
                <div className="mt-3 inline-flex items-center gap-1 text-[10px] font-semibold px-2 py-0.5 rounded-full bg-red-500/10 text-red-400">{t("Ação Recomendada")}</div>
              ) : (
                <div className="mt-3 inline-flex items-center gap-1 text-[10px] font-semibold px-2 py-0.5 rounded-full bg-emerald-500/10 text-emerald-400">{t("Último drill aprovado")}</div>
              )}
            </CardContent>
          </Card>
        </div>
      </div>

      {/* Histórico de Simulações (Drills) */}
      <Card className="bg-slate-900/40 border-white/5">
        <CardHeader>
          <CardTitle className="text-base font-bold text-slate-200">{t("Histórico Recente de Restore Drills")}</CardTitle>
        </CardHeader>
        <CardContent>
          {report.drills.length === 0 ? (
            <div className="text-center py-10 text-sm text-slate-500">{t("Nenhuma simulação automatizada de restore executada para este banco ainda.")}</div>
          ) : (
            <div className="overflow-x-auto">
              <table className="w-full text-left text-sm text-slate-300">
                <thead>
                  <tr className="border-b border-white/10 text-xs font-semibold text-slate-400 uppercase tracking-wider">
                    <th className="pb-3">{t("Data Execução")}</th>
                    <th className="pb-3">{t("Tempo Restore")}</th>
                    <th className="pb-3">Status</th>
                    <th className="pb-3">{t("Resultado Auditoria")}</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-white/5">
                  {report.drills.map((drill) => (
                    <tr key={drill.id} className="hover:bg-white/[0.01] transition-colors">
                      <td className="py-3.5 font-mono text-xs">
                        {drill.startedAt ? formatDate(drill.startedAt) : "N/A"}
                      </td>
                      <td className="py-3.5 text-xs font-mono">
                        {drill.durationSeconds ? formatRto(drill.durationSeconds) : "N/A"}
                      </td>
                      <td className="py-3.5">
                        <span className={`inline-flex items-center gap-1 text-xs font-semibold px-2.5 py-0.5 rounded-full ${
                          drill.status === "Completed"
                            ? "bg-emerald-500/10 text-emerald-400"
                            : "bg-red-500/10 text-red-400"
                        }`}>
                          {drill.status === "Completed" ? (
                            <>
                              <CheckCircle2 className="h-3 w-3" /> {t("Sucesso")}</>
                          ) : (
                            <>
                              <XCircle className="h-3 w-3" /> {t("Falhou")}</>
                          )}
                        </span>
                      </td>
                      <td className="py-3.5 text-xs max-w-xs truncate" title={drill.errorMessage || drillEvidence(drill.validationResult)}>
                        {drill.status === "Completed" ? (
                          <span className="text-slate-400 italic">
                            {drillEvidence(drill.validationResult)}
                          </span>
                        ) : (
                          <span className="text-red-400 font-medium">
                            {drill.errorMessage || t("Erro no processo de recovery.")}
                          </span>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </CardContent>
      </Card>
    </div>
  );
}
