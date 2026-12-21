import { locale, t } from '../lib/i18n';
import { formatNumber } from '../lib/utils';
import { useState } from "react";
import { useQueryPerformanceTrending } from "../hooks/useOperational";
import { Card, CardContent, CardHeader, CardTitle } from "./ui/Card";
import { Button } from "./ui/Button";
import { 
  ResponsiveContainer, 
  LineChart, 
  Line, 
  XAxis, 
  YAxis, 
  CartesianGrid, 
  Tooltip,
  Legend
} from "recharts";
import { 
  Clock, 
  Activity, 
  Database, 
  AlertOctagon, 
  ChevronRight,
  RefreshCw
} from "lucide-react";

interface QueryPerformanceTabProps {
  databaseId: string;
}

export function QueryPerformanceTab({ databaseId }: QueryPerformanceTabProps) {
  const [period, setPeriod] = useState<string>("24h");
  const [topN, setTopN] = useState<number>(10);
  const [selectedQueryHash, setSelectedQueryHash] = useState<string | null>(null);

  const { data, isLoading, isError, refetch, isRefetching } = useQueryPerformanceTrending(
    databaseId,
    period,
    topN
  );

  const periods = [
    { value: "1h", label: t("1 Hora") },
    { value: "6h", label: t("6 Horas") },
    { value: "24h", label: t("24 Horas") },
    { value: "7d", label: t("7 Dias") },
    { value: "30d", label: t("30 Dias") },
  ];

  const selectedQuery = data?.trends.find(t => t.queryHash === selectedQueryHash) || data?.trends[0];

  const chartData = selectedQuery?.history.map(point => ({
    time: new Date(point.collectedAt).toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit' }),
    fullTime: new Date(point.collectedAt).toLocaleString(locale),
    'Tempo Médio (ms)': Math.round(point.meanTimeMs * 100) / 100,
    'Chamadas': point.calls,
  })) || [];

  if (isLoading) {
    return (
      <div className="flex flex-col items-center justify-center py-20 space-y-4">
        <RefreshCw className="h-8 w-8 animate-spin text-primary-400" />
        <p className="text-sm text-slate-400">{t("Carregando análise de performance de queries...")}</p>
      </div>
    );
  }

  if (isError) {
    return (
      <div className="flex flex-col items-center justify-center py-20 text-center space-y-4">
        <AlertOctagon className="h-12 w-12 text-red-500" />
        <h3 className="text-lg font-semibold text-slate-200">{t("Falha ao carregar métricas")}</h3>
        <p className="text-sm text-slate-400 max-w-md">{t("Ocorreu um erro ao buscar os dados do pg_stat_statements. Certifique-se de que a extensão está instalada no banco e que as credenciais possuem acesso.")}</p>
        <Button onClick={() => refetch()}>{t("Tentar Novamente")}</Button>
      </div>
    );
  }


  const trends = data?.trends || [];

  return (
    <div className="space-y-6 mt-6">
      <div className="flex flex-col gap-4 sm:flex-row sm:items-center sm:justify-between bg-white/[0.02] p-4 rounded-xl border border-white/5">
        <div className="flex items-center gap-2">
          <span className="text-sm font-medium text-slate-400">{t("Período:")}</span>
          <div className="flex bg-slate-950 p-1 rounded-lg border border-white/10">
            {periods.map((p) => (
              <button
                key={p.value}
                onClick={() => {
                  setPeriod(p.value);
                  setSelectedQueryHash(null);
                }}
                className={`px-3 py-1.5 text-xs font-semibold rounded-md transition-all ${
                  period === p.value
                    ? "bg-primary-600 text-white shadow"
                    : "text-slate-400 hover:text-slate-200 hover:bg-white/5"
                }`}
              >
                {p.label}
              </button>
            ))}
          </div>
        </div>

        <div className="flex items-center gap-2">
          <span className="text-sm font-medium text-slate-400">{t("Mostrar:")}</span>
          <select
            value={topN}
            onChange={(e) => {
              setTopN(Number(e.target.value));
              setSelectedQueryHash(null);
            }}
            className="bg-slate-950 border border-white/10 text-slate-300 text-xs rounded-lg px-3 py-2 focus:ring-primary-500 focus:border-primary-500"
          >
            <option value={5}>{t("Top 5 Queries")}</option>
            <option value={10}>{t("Top 10 Queries")}</option>
            <option value={25}>{t("Top 25 Queries")}</option>
          </select>

          <Button 
            variant="secondary" 
            size="sm" 
            onClick={() => refetch()} 
            className="flex items-center gap-1.5"
            disabled={isRefetching}
          >
            <RefreshCw className={`h-3.5 w-3.5 ${isRefetching ? 'animate-spin' : ''}`} />{t("Atualizar")}</Button>
        </div>
      </div>

      {!trends.length ? (
        <Card>
          <CardContent className="flex flex-col items-center justify-center py-16 text-center">
            <Activity className="h-10 w-10 text-slate-500 mb-4" />
            <h4 className="text-base font-semibold text-slate-300">{t("Aguardando histórico de queries")}</h4>
            <p className="text-sm text-slate-500 max-w-lg mt-2">{t("O monitoramento é configurado automaticamente. Assim que o banco registrar atividade, os dados aparecerão após os primeiros ciclos de coleta.")}</p>
            <div className="mt-5 w-full max-w-lg rounded-lg border border-white/5 bg-white/[0.02] p-3 text-xs text-slate-400">
              <span className="font-semibold text-slate-300">{t("Coleta automática em andamento")}</span>
              <p className="mt-1">{t("A tendência fica disponível depois de dois snapshots, normalmente em até 10 minutos.")}</p>
            </div>
          </CardContent>
        </Card>
      ) : (
        <div className="grid grid-cols-1 lg:grid-cols-3 gap-6">
          <div className="lg:col-span-2 space-y-4">
            <Card>
              <CardHeader className="pb-3 border-b border-white/5">
                <CardTitle className="flex items-center gap-2 text-sm text-slate-400">
                  <Database className="h-4 w-4 text-primary-400" />{t("Queries com Maior Impacto (Tempo Total no Período)")}</CardTitle>
              </CardHeader>
              <CardContent className="p-0">
                <div className="overflow-x-auto">
                  <table className="w-full text-left text-xs border-collapse">
                    <thead>
                      <tr className="border-b border-white/5 bg-white/[0.01] text-slate-400 font-semibold">
                        <th className="p-3 pl-4">{t("Query")}</th>
                        <th className="p-3 text-right">{t("Chamadas")}</th>
                        <th className="p-3 text-right">{t("Tempo Total")}</th>
                        <th className="p-3 text-right">{t("Tempo Médio")}</th>
                        <th className="p-3 text-right pr-4">{t("Ver Detalhes")}</th>
                      </tr>
                    </thead>
                    <tbody className="divide-y divide-white/5">
                      {trends.map((item) => {
                        const isSelected = selectedQuery?.queryHash === item.queryHash;
                        const previewText = item.queryText.length > 70 
                          ? item.queryText.slice(0, 70) + "..." 
                          : item.queryText;
                        
                        return (
                          <tr 
                            key={item.queryHash} 
                            onClick={() => setSelectedQueryHash(item.queryHash)}
                            className={`cursor-pointer transition-colors hover:bg-white/[0.02] ${
                              isSelected ? "bg-primary-500/10 hover:bg-primary-500/10" : ""
                            }`}
                          >
                            <td className="p-3 pl-4 font-mono text-slate-300">
                              <div className="truncate max-w-xs sm:max-w-md md:max-w-lg font-medium" title={item.queryText}>
                                {previewText}
                              </div>
                              <div className="text-[10px] text-slate-500 mt-0.5 font-sans">
                                Hash: {item.queryHash.slice(0, 12)}
                              </div>
                            </td>
                            <td className="p-3 text-right text-slate-200 font-semibold font-mono">
                              {item.totalCalls.toLocaleString(locale)}
                            </td>
                            <td className="p-3 text-right text-slate-200 font-mono">
                              {item.totalTimeMs >= 1000 
                                ? `${formatNumber(item.totalTimeMs / 1000, 2)}s`
                                : `${formatNumber(item.totalTimeMs, 1)}ms`
                              }
                            </td>
                            <td className="p-3 text-right text-primary-400 font-semibold font-mono">
                              {formatNumber(item.averageMeanTimeMs, 2)}ms
                            </td>
                            <td className="p-3 text-right pr-4">
                              <ChevronRight className={`h-4 w-4 ml-auto text-slate-500 transition-transform ${
                                isSelected ? "text-primary-400 translate-x-1" : ""
                              }`} />
                            </td>
                          </tr>
                        );
                      })}
                    </tbody>
                  </table>
                </div>
              </CardContent>
            </Card>
          </div>

          <div className="space-y-6">
            {selectedQuery && (
              <>
                <Card>
                  <CardHeader className="pb-3 border-b border-white/5">
                    <CardTitle className="text-sm font-semibold text-slate-200">{t("Métricas da Query no Período")}</CardTitle>
                  </CardHeader>
                  <CardContent className="pt-4 grid grid-cols-2 gap-4">
                    <div className="bg-white/[0.02] p-3 rounded-lg border border-white/5">
                      <p className="text-[10px] font-semibold text-slate-400 uppercase tracking-wider">{t("Tempo Médio")}</p>
                      <p className="text-lg font-bold text-primary-400 mt-1 font-mono">{formatNumber(selectedQuery.averageMeanTimeMs, 2)}ms</p>
                    </div>
                    <div className="bg-white/[0.02] p-3 rounded-lg border border-white/5">
                      <p className="text-[10px] font-semibold text-slate-400 uppercase tracking-wider">{t("Mínimo / Máximo")}</p>
                      <p className="text-xs font-semibold text-slate-200 mt-2 font-mono">Min: {formatNumber(selectedQuery.minTimeMs, 1)}ms</p>
                      <p className="text-xs font-semibold text-slate-200 font-mono">Max: {formatNumber(selectedQuery.maxTimeMs, 1)}ms</p>
                      <p className="text-[10px] text-slate-500 mt-1">{t("Desde o último reset das estatísticas")}</p>
                    </div>
                    <div className="bg-white/[0.02] p-3 rounded-lg border border-white/5 col-span-2">
                      <p className="text-[10px] font-semibold text-slate-400 uppercase tracking-wider">{t("Leituras / Buffer Cache")}</p>
                      <div className="flex flex-col gap-1 mt-2 text-xs font-mono">
                        <div className="flex justify-between">
                          <span className="text-slate-400">{t("Blks Hit (Cache):")}</span>
                          <span className="text-slate-200 font-semibold">{selectedQuery.sharedBlksHit.toLocaleString(locale)}</span>
                        </div>
                        <div className="flex justify-between">
                          <span className="text-slate-400">{t("Blks Read (Disco):")}</span>
                          <span className="text-slate-200 font-semibold">{selectedQuery.sharedBlksRead.toLocaleString(locale)}</span>
                        </div>
                        <div className="flex justify-between border-t border-white/5 pt-1 mt-1 text-[10px]">
                          <span className="text-slate-400">{t("Hit Ratio:")}</span>
                          <span className="text-primary-400 font-bold">
                            {formatNumber(selectedQuery.sharedBlksHit + selectedQuery.sharedBlksRead > 0
                              ? (selectedQuery.sharedBlksHit / (selectedQuery.sharedBlksHit + selectedQuery.sharedBlksRead)) * 100
                              : 0
                            , 1)}%
                          </span>
                        </div>
                      </div>
                    </div>
                    <div className="bg-white/[0.02] p-3 rounded-lg border border-white/5 col-span-2">
                      <p className="text-[10px] font-semibold text-slate-400 uppercase tracking-wider">{t("Estatísticas Operacionais")}</p>
                      <div className="flex justify-between items-center mt-1">
                        <span className="text-sm font-bold text-slate-200 font-mono">{selectedQuery.totalCalls.toLocaleString(locale)} {t("chamadas")}</span>
                        <span className="text-xs text-slate-400 font-mono">{t("Linhas:")} {selectedQuery.totalRows.toLocaleString(locale)}</span>
                      </div>
                    </div>
                  </CardContent>
                </Card>

                <Card>
                  <CardHeader className="pb-3 border-b border-white/5">
                    <CardTitle className="text-xs font-semibold text-slate-400 uppercase tracking-wider">{t("SQL Completo")}</CardTitle>
                  </CardHeader>
                  <CardContent className="pt-4">
                    <pre className="p-3 rounded-lg bg-slate-950 border border-white/10 text-[11px] font-mono text-slate-300 overflow-x-auto whitespace-pre-wrap max-h-56 select-all scrollbar-thin scrollbar-thumb-white/10">
                      {selectedQuery.queryText}
                    </pre>
                  </CardContent>
                </Card>
              </>
            )}
          </div>

          {selectedQuery && chartData.length > 0 && (
            <div className="col-span-1 lg:col-span-3">
              <Card>
                <CardHeader>
                  <CardTitle className="text-sm font-semibold text-slate-200 flex items-center gap-2">
                    <Clock className="h-4 w-4 text-primary-400" />{t("Histórico de Desempenho e Chamadas para esta Query (Período:")} {period})
                  </CardTitle>
                </CardHeader>
                <CardContent className="h-72 pt-4">
                  <ResponsiveContainer width="100%" height="100%">
                    <LineChart data={chartData}>
                      <CartesianGrid stroke="rgba(148,163,184,0.1)" vertical={false} />
                      <XAxis dataKey="time" stroke="#94a3b8" tick={{ fontSize: 10 }} />
                      <YAxis yAxisId="left" stroke="#38bdf8" tick={{ fontSize: 10 }} label={{ value: t("Tempo Médio (ms)"), angle: -90, position: 'insideLeft', fontSize: 10, fill: '#38bdf8' }} />
                      <YAxis yAxisId="right" orientation="right" stroke="#4ade80" tick={{ fontSize: 10 }} label={{ value: t("Chamadas"), angle: 90, position: 'insideRight', fontSize: 10, fill: '#4ade80' }} />
                      <Tooltip contentStyle={{ background: '#090d16', border: '1px solid rgba(255,255,255,0.1)', borderRadius: 12, color: '#e2e8f0', fontSize: 11 }} />
                      <Legend />
                      <Line yAxisId="left" type="monotone" dataKey="Tempo Médio (ms)" stroke="#38bdf8" strokeWidth={2} dot={{ r: 2 }} activeDot={{ r: 4 }} name={t("Tempo Médio (ms)")} />
                      <Line yAxisId="right" type="monotone" dataKey="Chamadas" stroke="#4ade80" strokeWidth={2} dot={{ r: 2 }} activeDot={{ r: 4 }} name={t("Chamadas")} />
                    </LineChart>
                  </ResponsiveContainer>
                </CardContent>
              </Card>
            </div>
          )}
        </div>
      )}
    </div>
  );
}
