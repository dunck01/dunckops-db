import type { EnginePreflightResult } from "@dunckops/contracts";
import { useState } from "react";
import { t } from "../lib/i18n";
import { getEngineDisplayName, getEngineLogTerm } from "../lib/utils";
import { Button } from "./ui/Button";

export function EnginePreflightChecklist({ result, engine }: { result?: EnginePreflightResult | null; engine: string }) {
  const [copyStatus, setCopyStatus] = useState("");
  if (!result) return null;
  return <section className="space-y-3 rounded-xl border border-slate-700 p-4" aria-label={t("Pré-requisitos de backup e PITR")}>
    <h3 className="font-semibold">{t("Pré-requisitos de backup e PITR")} — {getEngineDisplayName(engine)} / {getEngineLogTerm(engine)}</h3>
    <p className="text-sm text-slate-300">{result.message}</p>
    <p className="text-xs text-slate-400">{t("Diagnóstico somente leitura. Comandos são sugestões para o administrador; revise placeholders e impacto antes de executar.")}</p>
    {result.checks.map(check => <div key={check.code} className={`rounded-lg border p-3 ${check.passed ? "border-emerald-500/30 bg-emerald-500/10 text-emerald-200" : check.severity === "blocking" ? "border-red-500/30 bg-red-500/10 text-red-200" : "border-amber-500/30 bg-amber-500/10 text-amber-200"}`}>
      <p className="text-sm font-medium">{check.passed ? "✓" : check.severity === "blocking" ? "✕" : "!"} {check.title} — {check.passed ? t("Confirmado") : check.severity === "blocking" ? t("Bloqueio") : t("Aviso")}</p>
      <p className="text-sm">{check.message}</p>
      {check.remediation && <>
        <pre className="my-2 overflow-auto whitespace-pre-wrap break-words rounded bg-slate-950 p-3 text-xs text-slate-200">{check.remediation}</pre>
        <Button type="button" variant="secondary" onClick={async () => {
          try { await navigator.clipboard.writeText(check.remediation); setCopyStatus(t("Comando copiado")); }
          catch { setCopyStatus(t("Não foi possível copiar. Selecione o comando manualmente.")); }
        }}>{t("Copiar correção")}</Button>
      </>}
    </div>)}
    <p role="status" className="text-xs text-slate-400">{copyStatus}</p>
  </section>;
}
