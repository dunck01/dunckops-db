import type { LucideIcon } from 'lucide-react';
import { Database } from 'lucide-react';
import { Card, CardContent } from './Card';
import { Button } from './Button';

interface EmptyStateProps {
  icon?: LucideIcon;
  title: string;
  description: string;
  actionLabel?: string;
  onAction?: () => void;
}

export function EmptyState({ icon: Icon = Database, title, description, actionLabel, onAction }: EmptyStateProps) {
  return (
    <Card>
      <CardContent className="py-12 text-center">
        <div className="mx-auto flex h-14 w-14 items-center justify-center rounded-2xl border border-primary-500/40 bg-primary-500/10">
          <Icon className="h-7 w-7 text-primary-300" />
        </div>
        <p className="mt-4 font-semibold text-slate-100">{title}</p>
        <p className="mx-auto mt-2 max-w-xl text-sm text-slate-500">{description}</p>
        {actionLabel && onAction && <Button className="mt-5" onClick={onAction}>{actionLabel}</Button>}
      </CardContent>
    </Card>
  );
}
