import type { EnginePreflightResult } from "@dunckops/contracts";
import { useState } from "react";
import { CheckCircle2, ChevronDown, ChevronUp } from "lucide-react";
import { t } from "../lib/i18n";
import { getEngineDisplayName, getEngineLogTerm } from "../lib/utils";
import { Button } from "./ui/Button";

// Confirmed checks collapse into one line (their names stay visible, details on demand); only blockers and warnings
// take space with their message and suggested fix.
export function EnginePreflightChecklist({ result, engine }: { result?: EnginePreflightResult | null; engine: string }) {
  const [copyStatus, setCopyStatus] = useState("");
  const [showPassed, setShowPassed] = useState(false);
  if (!result) return null;
  const passed = result.checks.filter(check => check.passed);
  const pending = result.checks.filter(check => !check.passed);
  const allPassed = pending.length === 0 && passed.length > 0;
  const title = `${t("Pré-requisitos de backup e PITR")} — ${getEngineDisplayName(engine)} / ${getEngineLogTerm(engine)}`;

  return <section className={`space-y-3 rounded-xl border p-4 ${allPassed ? "border-emerald-500/25" : "border-slate-700"}`} aria-label={t("Pré-requisitos de backup e PITR")}>
    <div className="flex flex-wrap items-center justify-between gap-2">
      <h3 className="font-semibold">{title}</h3>
      {allPassed && <span className="inline-flex items-center gap-1.5 text-sm text-emerald-300">
        <CheckCircle2 className="h-4 w-4" />{t("Tudo confirmado")}
      </span>}
    </div>
    {!allPassed && <>
      <p className="text-sm text-slate-300">{result.message}</p>
      <p className="text-xs text-slate-400">{t("Diagnóstico somente leitura. Comandos são sugestões para o administrador; revise placeholders e impacto antes de executar.")}</p>
    </>}
    {pending.map(check => <div key={check.code} className={`rounded-lg border p-3 ${check.severity === "blocking" ? "border-red-500/30 bg-red-500/10 text-red-200" : "border-amber-500/30 bg-amber-500/10 text-amber-200"}`}>
      <p className="text-sm font-medium">{check.severity === "blocking" ? "✕" : "!"} {check.title} — {check.severity === "blocking" ? t("Bloqueio") : t("Aviso")}</p>
      <p className="text-sm">{check.message}</p>
      {check.remediation && <>
        <pre className="my-2 overflow-auto whitespace-pre-wrap break-words rounded bg-slate-950 p-3 text-xs text-slate-200">{check.remediation}</pre>
        <Button type="button" variant="secondary" onClick={async () => {
          try { await navigator.clipboard.writeText(check.remediation); setCopyStatus(t("Comando copiado")); }
          catch { setCopyStatus(t("Não foi possível copiar. Selecione o comando manualmente.")); }
        }}>{t("Copiar correção")}</Button>
      </>}
    </div>)}
    {passed.length > 0 && <div className="space-y-2">
      <div className="flex flex-wrap items-center gap-1.5">
        {passed.map(check => <span key={check.code} className="inline-flex items-center gap-1 rounded-full border border-emerald-500/25 bg-emerald-500/10 px-2 py-0.5 text-xs text-emerald-200">
          ✓ {check.title}
        </span>)}
        <button type="button" className="ml-1 inline-flex items-center gap-1 text-xs text-slate-400 hover:text-slate-200"
          onClick={() => setShowPassed(value => !value)} aria-expanded={showPassed}>
          {showPassed ? <ChevronUp className="h-3.5 w-3.5" /> : <ChevronDown className="h-3.5 w-3.5" />}
          {showPassed ? t("Ocultar detalhes") : t("Ver detalhes")}
        </button>
      </div>
      {showPassed && <ul className="space-y-1 rounded-lg border border-emerald-500/20 bg-emerald-500/5 p-3 text-xs text-emerald-100/90">
        {passed.map(check => <li key={check.code}><span className="font-medium">{check.title}:</span> {check.message}</li>)}
      </ul>}
    </div>}
    {copyStatus && <p role="status" className="text-xs text-slate-400">{copyStatus}</p>}
  </section>;
}
