import { t } from '../lib/i18n';
import { Link } from 'react-router-dom';
import { CheckCircle2, Circle, Database, HardDrive, RotateCcw, ShieldCheck, ClipboardCheck, FolderKanban, ArrowRight } from 'lucide-react';
import { Card, CardContent } from './ui/Card';
import { useOperationalOnboardingSummary } from '../hooks/useOperational';
import { cn } from '../lib/utils';

const steps = [
  {
    id: 'project',
    label: t("Criar projeto"),
    description: t("Agrupe bancos, storage e políticas por ambiente."),
    href: '/projects',
    icon: FolderKanban,
  },
  {
    id: 'storage',
    label: t("Configurar storage"),
    description: t("Cadastre S3/R2/MinIO para receber backups e WALs."),
    href: '/projects',
    icon: HardDrive,
  },
  {
    id: 'database',
    label: t("Conectar banco"),
    description: t("Registre a primeira instância de banco de dados protegida."),
    href: '/projects',
    icon: Database,
  },
  {
    id: 'policy',
    label: t("Definir retenção"),
    description: t("Crie uma política global, por projeto ou por banco."),
    href: '/policies',
    icon: ShieldCheck,
  },
  {
    id: 'backup',
    label: t("Executar primeiro backup"),
    description: t("Confirme que o pipeline grava um backup com sucesso."),
    href: '/jobs?type=backup',
    icon: ClipboardCheck,
  },
  {
    id: 'restore',
    label: t("Validar restore"),
    description: t("Prove recuperabilidade criando um clone seguro."),
    href: '/jobs?type=validation_restore',
    icon: RotateCcw,
  },
] as const;

export function OperationalOnboarding() {
  const { data: summary, isLoading } = useOperationalOnboardingSummary();

  const state = {
    project: Boolean(summary?.hasProjects),
    storage: Boolean(summary?.hasStorage),
    database: Boolean(summary?.hasDatabases),
    policy: Boolean(summary?.hasPolicies),
    backup: Boolean(summary?.hasCompletedBackup),
    restore: Boolean(summary?.hasValidationRestore),
  };
  const completed = steps.filter((step) => state[step.id]).length;
  const progress = Math.round((completed / steps.length) * 100);
  const nextStep = steps.find((step) => !state[step.id]);

  if (isLoading || completed === steps.length) {
    return null;
  }

  return (
    <Card className="overflow-hidden border-primary-500/40 bg-gradient-to-br from-primary-500/15 via-slate-900/80 to-slate-950">
      <CardContent className="space-y-5 py-5">
        <div className="flex flex-col gap-4 lg:flex-row lg:items-start lg:justify-between">
          <div>
            <p className="text-xs font-semibold uppercase tracking-[0.22em] text-primary-300">{t("Onboarding operacional")}</p>
            <h3 className="mt-2 text-xl font-semibold text-slate-50">{t("Leve esta instalação até um restore validado")}</h3>
            <p className="mt-2 max-w-3xl text-sm text-slate-300">{t("Siga os passos essenciais para sair de um painel recém-instalado e chegar a uma evidência real de recuperabilidade.")}</p>
          </div>
          <div className="rounded-2xl border border-white/10 bg-slate-950/60 px-4 py-3 text-right">
            <p className="text-2xl font-bold text-primary-200">{completed}/{steps.length}</p>
            <p className="text-xs text-slate-500">{t("passos concluídos")}</p>
          </div>
        </div>

        <div>
          <div className="h-2 overflow-hidden rounded-full bg-slate-800">
            <div className="h-full rounded-full bg-primary-400 transition-all" style={{ width: `${progress}%` }} />
          </div>
        </div>

        <div className="grid gap-3 md:grid-cols-2 xl:grid-cols-3">
          {steps.map((step) => {
            const done = state[step.id];
            return (
              <Link
                key={step.id}
                to={step.href}
                className={cn(
                  'group rounded-2xl border p-4 transition hover:-translate-y-0.5 hover:border-primary-400/40 hover:bg-primary-500/10',
                  done ? 'border-primary-500/40 bg-primary-500/15' : 'border-white/10 bg-slate-950/45'
                )}
              >
                <div className="flex items-start gap-3">
                  <div className={cn('rounded-xl border p-2', done ? 'border-primary-400/30 bg-primary-500/15 text-primary-300' : 'border-white/10 bg-white/[0.03] text-slate-400')}>
                    <step.icon className="h-5 w-5" />
                  </div>
                  <div className="min-w-0 flex-1">
                    <div className="flex items-center gap-2">
                      {done ? <CheckCircle2 className="h-4 w-4 text-primary-300" /> : <Circle className="h-4 w-4 text-slate-500" />}
                      <p className="font-medium text-slate-100">{step.label}</p>
                    </div>
                    <p className="mt-1 text-xs leading-5 text-slate-400">{step.description}</p>
                  </div>
                </div>
              </Link>
            );
          })}
        </div>

        {nextStep && (
          <Link to={nextStep.href} className="inline-flex items-center gap-2 rounded-lg border border-primary-500/50 bg-primary-500/15 px-4 py-2 text-sm font-semibold text-primary-100 transition hover:bg-primary-500/15">{t("Próximo passo:")} {nextStep.label}
            <ArrowRight className="h-4 w-4" />
          </Link>
        )}
      </CardContent>
    </Card>
  );
}
