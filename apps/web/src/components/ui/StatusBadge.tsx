import { t } from '../../lib/i18n';
import { cn } from '../../lib/utils';

interface StatusBadgeProps {
  status: string;
  className?: string;
}

const statusMap: Record<string, { label: string; className: string }> = {
  healthy: { label: t("Saudável"), className: 'bg-emerald-500/20 text-emerald-300 border-emerald-400/50 shadow-[0_0_10px_rgba(52,211,153,0.2)]' },
  protected: { label: t("Protegido"), className: 'bg-emerald-500/20 text-emerald-300 border-emerald-400/50 shadow-[0_0_10px_rgba(52,211,153,0.2)]' },
  active: { label: t("Ativo"), className: 'bg-emerald-500/20 text-emerald-300 border-emerald-400/50 shadow-[0_0_10px_rgba(52,211,153,0.2)]' },
  warning: { label: t("Atenção"), className: 'bg-amber-400/20 text-amber-300 border-amber-400/50 shadow-[0_0_10px_rgba(251,191,36,0.2)]' },
  critical: { label: t("Crítico"), className: 'bg-rose-500/20 text-rose-300 border-rose-400/50 shadow-[0_0_10px_rgba(244,63,94,0.2)]' },
  inactive: { label: t("Inativo"), className: 'bg-slate-500/20 text-slate-300 border-slate-500/50' },
  unreachable: { label: t("Fora do ar"), className: 'bg-rose-500/20 text-rose-300 border-rose-400/50 shadow-[0_0_10px_rgba(244,63,94,0.2)]' },
  unknown: { label: t("Sem verificação"), className: 'bg-slate-500/20 text-slate-300 border-slate-500/50' },
  pending: { label: t("Pendente"), className: 'bg-purple-500/20 text-purple-300 border-purple-400/50 shadow-[0_0_10px_rgba(139,92,246,0.2)]' },
  queued: { label: t("Na fila"), className: 'bg-purple-500/20 text-purple-300 border-purple-400/50 shadow-[0_0_10px_rgba(139,92,246,0.2)]' },
  running: { label: t("Executando"), className: 'bg-purple-500/20 text-purple-300 border-purple-400/50 shadow-[0_0_10px_rgba(139,92,246,0.2)] animate-pulse' },
  pauserequested: { label: t("Pausando"), className: 'bg-amber-400/20 text-amber-300 border-amber-400/50 animate-pulse' },
  paused: { label: t("Pausado"), className: 'bg-amber-400/20 text-amber-300 border-amber-400/50' },
  cancellationrequested: { label: t("Cancelando"), className: 'bg-rose-500/20 text-rose-300 border-rose-400/50 animate-pulse' },
  cancelled: { label: t("Cancelado"), className: 'bg-slate-500/20 text-slate-300 border-slate-500/50' },
  completed: { label: t("Concluído"), className: 'bg-emerald-500/20 text-emerald-300 border-emerald-400/50 shadow-[0_0_10px_rgba(52,211,153,0.2)]' },
  failed: { label: t("Falhou"), className: 'bg-rose-500/20 text-rose-300 border-rose-400/50 shadow-[0_0_10px_rgba(244,63,94,0.2)]' },
  prepared: { label: t("Preparado"), className: 'bg-purple-500/20 text-purple-300 border-purple-400/50' },
  verified: { label: t("Verificado"), className: 'bg-emerald-500/20 text-emerald-300 border-emerald-400/50 shadow-[0_0_10px_rgba(52,211,153,0.2)]' },
  partial: { label: t("Parcial"), className: 'bg-amber-400/20 text-amber-300 border-amber-400/50 shadow-[0_0_10px_rgba(251,191,36,0.2)]' },
  unprotected: { label: t("Sem proteção"), className: 'bg-amber-400/20 text-amber-300 border-amber-400/50 shadow-[0_0_10px_rgba(251,191,36,0.2)]' },
  protection_pending: { label: t("Proteção pendente"), className: 'bg-purple-500/20 text-purple-300 border-purple-400/50 shadow-[0_0_10px_rgba(139,92,246,0.2)]' },
};

export function StatusBadge({ status, className }: StatusBadgeProps) {
  const key = status?.toLowerCase();
  const pitrStatusMap: Record<string, string> = {
    pitrhealthy: 'verified',
    pitrdisabled: 'inactive',
    pitrpendingrestart: 'pending',
    pitrpendingbasebackup: 'pending',
    pitrpendingwalarchive: 'pending',
    pitrcoverageunverified: 'pending',
    pitrarchivefailing: 'critical',
    pitrcompromised: 'critical',
    degraded: 'warning',
    compromised: 'critical',
    disabled: 'inactive',
  };
  const config = statusMap[pitrStatusMap[key] || key] || statusMap.unknown;
  return (
    <span className={cn('inline-flex items-center rounded-full border px-2.5 py-0.5 text-xs font-semibold shadow-sm', config.className, className)}>
      {config.label}
    </span>
  );
}
