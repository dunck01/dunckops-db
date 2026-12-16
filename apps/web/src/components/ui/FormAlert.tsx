import { AlertTriangle, CheckCircle2, Info } from 'lucide-react';
import type { ReactNode } from 'react';
import { cn } from '../../lib/utils';

type FormAlertVariant = 'error' | 'success' | 'info';

interface FormAlertProps {
  variant?: FormAlertVariant;
  title?: string;
  children: ReactNode;
  className?: string;
}

const variantClass: Record<FormAlertVariant, string> = {
  error: 'border-red-400/30 bg-red-500/10 text-red-100',
  success: 'border-primary-400/50 bg-primary-500/15 text-primary-100',
  info: 'border-sky-400/30 bg-sky-500/10 text-sky-100',
};

const iconClass: Record<FormAlertVariant, string> = {
  error: 'text-red-300',
  success: 'text-primary-200',
  info: 'text-sky-300',
};

const icons = {
  error: AlertTriangle,
  success: CheckCircle2,
  info: Info,
};

export function FormAlert({ variant = 'info', title, children, className }: FormAlertProps) {
  const Icon = icons[variant];

  return (
    <div className={cn('flex gap-3 rounded-xl border px-4 py-3 text-sm', variantClass[variant], className)}>
      <Icon className={cn('mt-0.5 h-4 w-4 shrink-0', iconClass[variant])} />
      <div>
        {title && <p className="font-semibold">{title}</p>}
        <div className={cn(title && 'mt-1', 'leading-relaxed opacity-90')}>{children}</div>
      </div>
    </div>
  );
}
