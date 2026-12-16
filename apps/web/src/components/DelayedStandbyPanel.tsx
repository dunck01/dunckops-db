import { t, locale } from '../lib/i18n';
import { useState } from "react";
import { Link, useNavigate } from "react-router-dom";
import {
  Clock,
  Pause,
  Play,
  ShieldAlert,
  Snowflake,
  Timer,
  ArrowRight,
  Info,
} from "lucide-react";
import {
  Card,
  CardContent,
  CardHeader,
  CardTitle,
} from "./ui/Card";
import { Button } from "./ui/Button";
import { Input } from "./ui/Input";
import { useConfirmDialog } from "./ui/ConfirmDialog";
import { useToast } from "../contexts/ToastContext";
import { getApiErrorMessage } from "../lib/apiError";
import { formatDate } from "../lib/utils";
import {
  useCreateDelayedStandby,
  useDelayedStandbyStatus,
  usePauseDelayedStandby,
  usePromoteDelayedStandby,
  useResumeDelayedStandby,
  useUpdateDelayedStandbyDelay,
  type DelayedStandbyItem,
} from "../hooks/useDatabases";

const DELAY_OPTIONS = [
  { seconds: 5 * 60, label: t("5 minutos") },
  { seconds: 15 * 60, label: t("15 minutos") },
  { seconds: 30 * 60, label: t("30 minutos") },
  { seconds: 60 * 60, label: t("1 hora") },
  { seconds: 2 * 60 * 60, label: t("2 horas") },
  { seconds: 4 * 60 * 60, label: t("4 horas") },
  { seconds: 6 * 60 * 60, label: t("6 horas") },
  { seconds: 12 * 60 * 60, label: t("12 horas") },
  { seconds: 24 * 60 * 60, label: t("24 horas") },
];

function delayLabel(seconds: number) {
  return DELAY_OPTIONS.find((item) => item.seconds === seconds)?.label ?? `${Math.round(seconds / 60)} min`;
}

function formatLag(seconds: number | null | undefined) {
  if (seconds == null) return t("ainda calculando");
  if (seconds < 60) return t("{{v0}}s atrás da produção", { v0: seconds });
  if (seconds < 3600) return t("{{v0}} min atrás da produção", { v0: Math.round(seconds / 60) });
  const hours = Math.floor(seconds / 3600);
  const minutes = Math.round((seconds % 3600) / 60);
  return minutes > 0
    ? t("{{v0}}h {{v1}}min atrás da produção", { v0: hours, v1: minutes })
    : t("{{v0}}h atrás da produção", { v0: hours });
}

function statusCopy(status: string) {
  if (status === "paused") return { label: t("Replay congelado"), className: "border-amber-400/40 bg-amber-500/10 text-amber-200" };
  if (status === "unavailable") return { label: t("Indisponível"), className: "border-rose-400/40 bg-rose-500/10 text-rose-200" };
  if (status === "promoted") return { label: t("Promovido"), className: "border-emerald-400/40 bg-emerald-500/10 text-emerald-200" };
  return { label: t("Aplicando WAL com atraso"), className: "border-primary-400/40 bg-primary-500/10 text-primary-200" };
}

interface DelayedStandbyPanelProps {
  databaseId: string;
  databaseName: string;
  isStandby: boolean;
  canManage?: boolean;
  canPromote?: boolean;
}

export function DelayedStandbyPanel({
  databaseId,
  databaseName,
  isStandby,
  canManage = true,
  canPromote = true,
}: DelayedStandbyPanelProps) {
  const navigate = useNavigate();
  const { success, error: toastError } = useToast();
  const { confirm, dialog } = useConfirmDialog();
  const { data, isLoading } = useDelayedStandbyStatus(databaseId);
  const createStandby = useCreateDelayedStandby();
  const pauseStandby = usePauseDelayedStandby();
  const resumeStandby = useResumeDelayedStandby();
  const updateDelay = useUpdateDelayedStandbyDelay();
  const promoteStandby = usePromoteDelayedStandby();

  const [name, setName] = useState(`${databaseName}-espelho`);
  const [delaySeconds, setDelaySeconds] = useState(2 * 60 * 60);
  const [promoteMode, setPromoteMode] = useState<"now" | "time" | "catchup">("now");
  const [promoteTime, setPromoteTime] = useState("");

  const items = data?.items ?? [];
  const current = isStandby
    ? items.find((item) => item.databaseId === databaseId) ?? items[0]
    : items[0];

  const handleCreate = () => {
    createStandby.mutate(
      { databaseId, applyDelaySeconds: delaySeconds, name: name.trim() || undefined },
      {
        onSuccess: (result) => {
          success(t("Espelho em criação"), result.message);
          if (result.restoreJobId) {
            navigate(`/jobs/${result.restoreJobId}`, {
              state: { from: `/databases/${databaseId}` },
            });
          }
        },
        onError: (err: unknown) => toastError(t("Não foi possível criar o espelho"), getApiErrorMessage(err)),
      },
    );
  };

  const handlePause = async (standby: DelayedStandbyItem) => {
    const ok = await confirm({
      title: t("Congelar o replay agora?"),
      description:
        t("Use isso imediatamente após um DROP, DELETE ou alteração destrutiva na produção. O espelho para de aplicar WAL e preserva o estado atrasado."),
      confirmLabel: t("Congelar replay"),
      variant: "warning",
    });
    if (!ok) return;
    pauseStandby.mutate(standby.databaseId, {
      onSuccess: (result) => success(t("Replay congelado"), result.message),
      onError: (err: unknown) => toastError(t("Falha ao congelar"), getApiErrorMessage(err)),
    });
  };

  const handleResume = async (standby: DelayedStandbyItem) => {
    const ok = await confirm({
      title: t("Retomar o replay?"),
      description:
        t("O espelho volta a aplicar WAL com o atraso configurado. Só retome se o incidente já foi tratado ou se o comando destrutivo ainda não deve ser bloqueado."),
      confirmLabel: t("Retomar replay"),
      variant: "warning",
    });
    if (!ok) return;
    resumeStandby.mutate(standby.databaseId, {
      onSuccess: (result) => success(t("Replay retomado"), result.message),
      onError: (err: unknown) => toastError(t("Falha ao retomar"), getApiErrorMessage(err)),
    });
  };

  const handleDelayChange = async (standby: DelayedStandbyItem, nextDelay: number) => {
    if (nextDelay === standby.applyDelaySeconds) return;
    const ok = await confirm({
      title: t("Alterar atraso para {{v0}}?", { v0: delayLabel(nextDelay) }),
      description:
        t("O PostgreSQL passa a reter a aplicação do WAL por esse intervalo. Transações mais novas que o atraso continuam visíveis só depois que envelhecerem."),
      confirmLabel: t("Atualizar atraso"),
      variant: "warning",
    });
    if (!ok) return;
    updateDelay.mutate(
      { databaseId: standby.databaseId, applyDelaySeconds: nextDelay },
      {
        onSuccess: (result) => success(t("Atraso atualizado"), result.message),
        onError: (err: unknown) => toastError(t("Falha ao atualizar atraso"), getApiErrorMessage(err)),
      },
    );
  };

  const handlePromote = async (standby: DelayedStandbyItem) => {
    const targetLabel = promoteMode === "catchup"
      ? t("após aplicar o WAL restante já arquivado")
      : promoteMode === "time" && promoteTime
        ? t("até {{v0}}", { v0: new Date(promoteTime).toLocaleString(locale) })
        : t("no estado atual (replay congelado ou atrasado)");
    const ok = await confirm({
      title: t("Promover o espelho \"{{v0}}\" para produção?", { v0: standby.name }),
      description:
        t("O espelho deixa o modo de recuperação {{v0}}. O banco principal atual é preservado como backup protegido e não é apagado. O tráfego da aplicação não muda sozinho: aponte a connection string da aplicação para o espelho promovido.", { v0: targetLabel }),
      confirmText: standby.name,
      confirmLabel: t("Promover espelho"),
      variant: "danger",
    });
    if (!ok) return;
    promoteStandby.mutate(
      {
        databaseId: standby.databaseId,
        catchUp: promoteMode === "catchup",
        recoveryTargetTime: promoteMode === "time" && promoteTime
          ? new Date(promoteTime).toISOString()
          : undefined,
      },
      {
        onSuccess: (result: { message?: string }) => {
          success(t("Espelho promovido"), result?.message || t("O espelho passou a ser o banco principal."));
          navigate(`/databases/${standby.databaseId}`);
        },
        onError: (err: unknown) => toastError(t("Falha ao promover"), getApiErrorMessage(err)),
      },
    );
  };

  return (
    <div className="space-y-6">
      {dialog}
      <Card className="border-primary-500/30 bg-primary-500/5">
        <CardHeader>
          <CardTitle className="flex items-center gap-2">
            <Timer className="h-5 w-5 text-primary-400" />{t("Banco espelho com atraso")}</CardTitle>
        </CardHeader>
        <CardContent className="space-y-4 text-sm text-slate-300">
          <p>{t("O espelho já está restaurado e aplica o WAL da produção com atraso proposital. Se alguém executar um")} <code className="rounded bg-black/40 px-1 py-0.5 font-mono text-primary-300">DROP</code> {t("ou um")} <code className="rounded bg-black/40 px-1 py-0.5 font-mono text-primary-300">DELETE</code> {t("sem filtro, uma réplica comum copia o erro em milissegundos. Este espelho ainda não aplicou aquele WAL.")}</p>
          <div className="grid gap-3 md:grid-cols-3">
            {[
              { step: "1", title: t("Criar com atraso"), text: t("O container sobe a partir do backup e fica em recuperação, atrasado de 5 minutos a 24 horas.") },
              { step: "2", title: t("Escolher o caminho"), text: t("Erro lógico: congele o replay. Pane da produção: aplique o WAL restante e só então promova.") },
              { step: "3", title: t("Promover o ponto seguro"), text: t("O espelho herda agenda, retenção e WAL da PRD, vira Principal, religa o archive e dispara o primeiro backup. Depois você cria o próximo espelho.") },
            ].map((item) => (
              <div key={item.step} className="rounded-xl border border-white/10 bg-black/20 p-4">
                <p className="text-[10px] font-semibold uppercase tracking-[0.2em] text-primary-400">{t("Passo")} {item.step}</p>
                <p className="mt-2 font-semibold text-slate-100">{item.title}</p>
                <p className="mt-1 text-xs leading-relaxed text-slate-400">{item.text}</p>
              </div>
            ))}
          </div>
          <p className="flex gap-2 text-xs text-slate-500">
            <Info className="mt-0.5 h-3.5 w-3.5 shrink-0" />{t("O atraso vale para o WAL aplicado depois da criação. A proteção completa do intervalo escolhido existe após o espelho rodar por esse tempo. Restore pontual continua disponível no wizard se você precisar de um clone isolado.")}</p>
        </CardContent>
      </Card>

      {canManage && !isStandby && items.length === 0 && (
        <Card>
          <CardHeader>
            <CardTitle>{t("Criar banco espelho")}</CardTitle>
          </CardHeader>
          <CardContent className="space-y-4">
            <Input
              label={t("Nome do container")}
              value={name}
              onChange={(event) => setName(event.target.value)}
              required
              showOptionalLabel={false}
            />
            <div>
              <p className="mb-2 text-sm font-medium text-slate-200">{t("Atraso de aplicação do WAL")}</p>
              <div className="grid grid-cols-2 gap-2 sm:grid-cols-4">
                {DELAY_OPTIONS.map((option) => (
                  <button
                    key={option.seconds}
                    type="button"
                    onClick={() => setDelaySeconds(option.seconds)}
                    className={`rounded-lg border px-3 py-2 text-sm ${
                      delaySeconds === option.seconds
                        ? "border-primary-500 bg-primary-500/20 text-primary-100"
                        : "border-white/10 bg-white/5 text-slate-300 hover:border-primary-500/40"
                    }`}
                  >
                    {option.label}
                  </button>
                ))}
              </div>
              <p className="mt-2 text-xs text-slate-500">{t("Recomendado: 2 horas. Equipes de infra costumam usar entre 1h e 6h para ter tempo de perceber o erro e congelar o replay.")}</p>
            </div>
            <Button onClick={handleCreate} isLoading={createStandby.isPending}>{t("Criar espelho com")} {delayLabel(delaySeconds)} {t("de atraso")}</Button>
          </CardContent>
        </Card>
      )}

      {isLoading && items.length === 0 && (
        <p className="text-sm text-slate-500">{t("Consultando o estado do espelho…")}</p>
      )}

      {current && (
        <StandbyStatusCard
          standby={current}
          showOpenLink={!isStandby}
          canManage={canManage}
          canPromote={canPromote}
          delaySeconds={isStandby ? current.applyDelaySeconds : delaySeconds}
          onDelayChange={(value) => handleDelayChange(current, value)}
          onPause={() => handlePause(current)}
          onResume={() => handleResume(current)}
          promoteMode={promoteMode}
          promoteTime={promoteTime}
          onPromoteMode={setPromoteMode}
          onPromoteTime={setPromoteTime}
          onPromote={() => handlePromote(current)}
          pausing={pauseStandby.isPending}
          resuming={resumeStandby.isPending}
          updating={updateDelay.isPending}
          promoting={promoteStandby.isPending}
        />
      )}
    </div>
  );
}

function StandbyStatusCard({
  standby,
  showOpenLink,
  canManage,
  canPromote,
  onDelayChange,
  onPause,
  onResume,
  promoteMode,
  promoteTime,
  onPromoteMode,
  onPromoteTime,
  onPromote,
  pausing,
  resuming,
  updating,
  promoting,
}: {
  standby: DelayedStandbyItem;
  showOpenLink: boolean;
  canManage: boolean;
  canPromote: boolean;
  delaySeconds: number;
  onDelayChange: (value: number) => void;
  onPause: () => void;
  onResume: () => void;
  promoteMode: "now" | "time" | "catchup";
  promoteTime: string;
  onPromoteMode: (value: "now" | "time" | "catchup") => void;
  onPromoteTime: (value: string) => void;
  onPromote: () => void;
  pausing: boolean;
  resuming: boolean;
  updating: boolean;
  promoting: boolean;
}) {
  const badge = statusCopy(standby.status);
  const paused = standby.status === "paused" || standby.replayPaused;

  return (
    <Card className={paused ? "border-amber-400/40 bg-amber-500/5" : "border-white/10"}>
      <CardHeader className="flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
        <div>
          <CardTitle className="flex items-center gap-2">
            <Clock className="h-5 w-5 text-primary-400" />
            {standby.name}
          </CardTitle>
          <p className="mt-1 text-xs text-slate-500">{t("Somente leitura enquanto estiver em recuperação.")}</p>
        </div>
        <span className={`inline-flex rounded-full border px-3 py-1 text-[11px] font-semibold uppercase tracking-wider ${badge.className}`}>
          {badge.label}
        </span>
      </CardHeader>
      <CardContent className="space-y-5">
        <div className="grid gap-4 sm:grid-cols-3">
          <Metric label={t("Atraso configurado")} value={delayLabel(standby.applyDelaySeconds)} />
          <Metric label={t("Atraso observado")} value={formatLag(standby.lagSeconds)} />
          <Metric label={t("Última transação aplicada")} value={formatDate(standby.lastReplayAt)} />
        </div>
        {standby.replayLsn && (
          <p className="text-xs text-slate-500">{t("LSN aplicado:")} <span className="font-mono text-slate-300">{standby.replayLsn}</span>
            {standby.replayPausedAt ? t(" · congelado em {{v0}}", { v0: formatDate(standby.replayPausedAt) }) : ""}
          </p>
        )}

        {canManage && <div>
          <p className="mb-2 text-sm font-medium text-slate-200">{t("Alterar atraso")}</p>
          <div className="grid grid-cols-2 gap-2 sm:grid-cols-4">
            {DELAY_OPTIONS.map((option) => (
              <button
                key={option.seconds}
                type="button"
                disabled={updating}
                onClick={() => onDelayChange(option.seconds)}
                className={`rounded-lg border px-3 py-2 text-sm ${
                  standby.applyDelaySeconds === option.seconds
                    ? "border-primary-500 bg-primary-500/20 text-primary-100"
                    : "border-white/10 bg-white/5 text-slate-300 hover:border-primary-500/40"
                }`}
              >
                {option.label}
              </button>
            ))}
          </div>
        </div>}

        {canManage && <div className="flex flex-wrap gap-2">
          {paused ? (
            <Button variant="secondary" onClick={onResume} isLoading={resuming}>
              <Play className="mr-2 h-4 w-4" />{t("Retomar replay")}</Button>
          ) : (
            <Button variant="secondary" onClick={onPause} isLoading={pausing}>
              <Snowflake className="mr-2 h-4 w-4" />{t("Congelar replay")}</Button>
          )}
          {showOpenLink && (
            <Link to={`/databases/${standby.databaseId}`}>
              <Button variant="ghost">{t("Abrir espelho")}<ArrowRight className="ml-2 h-4 w-4" />
              </Button>
            </Link>
          )}
        </div>}

        {canPromote && <div className="rounded-xl border border-rose-400/30 bg-rose-500/5 p-4 space-y-3">
          <p className="flex items-center gap-2 text-sm font-semibold text-rose-200">
            <ShieldAlert className="h-4 w-4" />{t("Promoção de emergência")}</p>
          <p className="text-xs leading-relaxed text-rose-100/80">{t("Erro lógico (DROP/DELETE): congele e promova o estado atual. Pane da produção: aplique o WAL restante e depois promova. O principal antigo continua como backup protegido.")}</p>
          <div className="flex flex-wrap gap-2">
            <Button
              variant={promoteMode === "now" ? "secondary" : "ghost"}
              size="sm"
              onClick={() => onPromoteMode("now")}
            >{t("Estado atrasado")}</Button>
            <Button
              variant={promoteMode === "catchup" ? "secondary" : "ghost"}
              size="sm"
              onClick={() => onPromoteMode("catchup")}
            >{t("WAL restante e promover")}</Button>
            <Button
              variant={promoteMode === "time" ? "secondary" : "ghost"}
              size="sm"
              onClick={() => onPromoteMode("time")}
            >{t("Até um instante")}</Button>
          </div>
          {promoteMode === "catchup" && (
            <p className="text-xs text-rose-100/80">{t("O atraso vai a zero, o espelho aplica o WAL já arquivado até o último ponto disponível e só então promove. Use quando a produção caiu e o comando destrutivo não é o problema.")}</p>
          )}
          {promoteMode === "time" && (
            <Input
              label={t("Instante a restaurar no espelho (horário local)")}
              type="datetime-local"
              value={promoteTime}
              onChange={(event) => onPromoteTime(event.target.value)}
              showOptionalLabel={false}
            />
          )}
          <Button variant="danger" onClick={onPromote} isLoading={promoting}>
            <Pause className="mr-2 h-4 w-4" />{t("Promover para produção")}</Button>
        </div>}
      </CardContent>
    </Card>
  );
}

function Metric({ label, value }: { label: string; value: string }) {
  return (
    <div className="rounded-xl border border-white/10 bg-black/20 p-3">
      <p className="text-[11px] uppercase tracking-[0.16em] text-slate-500">{label}</p>
      <p className="mt-1 text-sm font-semibold text-slate-100">{value}</p>
    </div>
  );
}
