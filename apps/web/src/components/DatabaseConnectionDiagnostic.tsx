import { useEffect, useRef, useState } from "react";
import type { FormEvent } from "react";
import type {
  DatabaseConnectionDiagnosticRequest,
  DatabaseConnectionDiagnosticResponse,
} from "@dunckops/contracts";
import { useDatabaseConnectionDiagnostic } from "../hooks/useDatabases";
import { t } from "../lib/i18n";
import { Button } from "./ui/Button";
import { Card, CardContent, CardHeader, CardTitle } from "./ui/Card";
import { FormAlert } from "./ui/FormAlert";
import { Input } from "./ui/Input";
import { Select } from "./ui/Select";
import { EnginePreflightChecklist } from "./EnginePreflightChecklist";
import { getEngineDisplayName } from "../lib/utils";

const enginePorts = { postgresql: "5432", mysql: "3306", mariadb: "3306", mongodb: "27017" };

export function DatabaseConnectionDiagnostic({ onClose, initialEngine = "mysql" }: { onClose: () => void; initialEngine?: string }) {
  const defaultEngine = (initialEngine in enginePorts ? initialEngine : "mysql") as keyof typeof enginePorts;
  const [form, setForm] = useState<Omit<DatabaseConnectionDiagnosticRequest, "password" | "port"> & { port: string }>({
    engine: defaultEngine,
    host: "",
    port: enginePorts[defaultEngine],
    databaseName: "",
    username: "",
    authenticationSource: "admin",
    tlsMode: "verify-full",
  });
  const [result, setResult] = useState<DatabaseConnectionDiagnosticResponse | null>(null);
  const [error, setError] = useState("");
  const password = useRef<HTMLInputElement>(null);
  const inFlight = useRef<AbortController | null>(null);
  const diagnostic = useDatabaseConnectionDiagnostic();
  const { reset } = diagnostic;
  useEffect(() => setResult(null), [form]);

  useEffect(() => () => {
    inFlight.current?.abort();
    inFlight.current = null;
    reset();
  }, [reset]);

  const handleSubmit = async (event: FormEvent) => {
    event.preventDefault();
    if (inFlight.current) return;
    const controller = new AbortController();
    inFlight.current = controller;
    setResult(null);
    setError("");
    const request: DatabaseConnectionDiagnosticRequest = {
      ...form,
      host: form.host.trim(),
      databaseName: form.databaseName.trim(),
      username: form.username.trim(),
      port: Number(form.port),
      password: password.current?.value ?? "",
    };
    // Keep passwords out of React state and clear the input before sending.
    if (password.current) password.current.value = "";
    const deadline = window.setTimeout(() => controller.abort(), 30000);
    try {
      await diagnostic.run(request, controller.signal, (response) => {
        if (inFlight.current === controller) setResult(response);
      });
    } catch {
      if (inFlight.current === controller) {
        setError(t("Diagnóstico não concluído. Verifique a sessão e a disponibilidade da API e tente novamente. Prazo máximo: 30 segundos."));
      }
    } finally {
      window.clearTimeout(deadline);
      request.password = "";
      if (inFlight.current === controller) {
        inFlight.current = null;
        if (password.current) password.current.value = "";
        diagnostic.reset();
      }
    }
  };

  const close = () => {
    if (password.current) password.current.value = "";
    inFlight.current?.abort();
    inFlight.current = null;
    diagnostic.reset();
    onClose();
  };


  return (
    <Card id="database-connection-diagnostic">
      <CardHeader>
        <CardTitle>{t("Diagnosticar banco")}</CardTitle>
      </CardHeader>
      <CardContent className="space-y-4">
        <FormAlert title={t("Pré-requisitos de backup e PITR")}>
          {t("O teste parte da API e não altera o banco nem salva credenciais. Valide também ferramentas e destinos no host do agente.")}
        </FormAlert>
        <form onSubmit={handleSubmit} autoComplete="off" className="space-y-4">
          <fieldset disabled={diagnostic.isPending} className="min-w-0 space-y-4">
            <div className="grid gap-4 sm:grid-cols-2">
              <Select
                label={t("Engine")}
                aria-label={t("Engine")}
                value={form.engine}
                onChange={(event) => { setResult(null); setForm({ ...form, engine: event.target.value as typeof form.engine,
                  port: enginePorts[event.target.value as keyof typeof enginePorts] }); }}
                options={["postgresql", "mysql", "mariadb", "mongodb"].map(value => ({ value, label: getEngineDisplayName(value) }))}
                required
              />
              <Input
                label={t("Host")}
                aria-label={t("Host")}
                placeholder="db.example.com"
                value={form.host}
                onChange={(event) => setForm({ ...form, host: event.target.value })}
                autoComplete="off"
                required
              />
              <Input
                label={t("Porta")}
                aria-label={t("Porta")}
                type="number"
                min={1}
                max={65535}
                step={1}
                value={form.port}
                onChange={(event) => setForm({ ...form, port: event.target.value })}
                required
              />
              <Input
                label={t("Nome do banco")}
                aria-label={t("Nome do banco")}
                value={form.databaseName}
                onChange={(event) => setForm({ ...form, databaseName: event.target.value })}
                autoComplete="off"
                required
              />
              <Input
                label={t("Usuário")}
                aria-label={t("Usuário")}
                value={form.username}
                onChange={(event) => setForm({ ...form, username: event.target.value })}
                autoComplete="off"
                required={form.engine !== "mongodb"}
              />
              {form.engine === "mongodb" && <Input label={t("Banco de autenticação MongoDB")} value={form.authenticationSource ?? "admin"}
                onChange={(event) => setForm({ ...form, authenticationSource: event.target.value })} autoComplete="off" required />}
              <Input
                ref={password}
                label={t("Senha")}
                aria-label={t("Senha")}
                type="password"
                autoComplete="new-password"
                tooltip={t("Pode ficar vazia se o usuário do banco permitir autenticação sem senha.")}
              />
            </div>
            <Select
              label={t("Segurança TLS")}
              aria-label={t("Segurança TLS")}
              value={form.tlsMode}
              onChange={(event) => setForm({ ...form, tlsMode: event.target.value as typeof form.tlsMode })}
              options={[
                { value: "verify-full", label: t("verify-full: criptografia com validação do certificado e host (recomendado)") },
                { value: "required", label: t("required: criptografia sem validar certificado") },
                { value: "disabled", label: t("disabled: sem criptografia") },
              ]}
              required
            />
            {form.tlsMode === "verify-full" && (
              <p className="text-xs text-slate-400">
                {t("A API precisa confiar na CA do certificado e ter dados válidos de revogação no cache do sistema. Certificado não confiável ou status de revogação indisponível causa falha, sem reduzir a segurança automaticamente.")}
              </p>
            )}
            {form.tlsMode !== "verify-full" && (
              <div role="alert" className="rounded-xl border border-amber-400/30 bg-amber-500/10 p-3 text-sm text-amber-200">
                {form.tlsMode === "required"
                  ? t("Atenção: o tráfego será criptografado, mas a identidade do servidor não será verificada. Há risco de interceptação por servidor não confiável.")
                  : t("Atenção: sem TLS, credenciais e dados trafegam sem criptografia. Use somente em rede confiável e isolada.")}
              </div>
            )}
            <Button type="submit" isLoading={diagnostic.isPending}>
              {t("Testar conexão pela API")}
            </Button>
          </fieldset>
          <Button type="button" variant="secondary" onClick={close}>
            {diagnostic.isPending ? t("Cancelar e fechar") : t("Fechar diagnóstico")}
          </Button>
        </form>
        <div aria-live="polite" className="break-words">
          {diagnostic.isPending && <p className="text-sm text-slate-400">{t("Testando pela API. Prazo máximo: 30 segundos.")}</p>}
          {error && <FormAlert variant="error">{error}</FormAlert>}
          {result && (
            <FormAlert
              variant={result.success ? "success" : "error"}
              title={result.success ? t("Conexão confirmada") : t("Conexão não confirmada")}
            >
              <p>{result.message}</p>
            </FormAlert>
          )}
          {result && <EnginePreflightChecklist result={result.preflight ?? result.capabilities.preflight} engine={result.engine} />}
        </div>
      </CardContent>
    </Card>
  );
}
