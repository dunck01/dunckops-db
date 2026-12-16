import { Info } from 'lucide-react';
import { cn } from '../../lib/utils';

interface TooltipProps {
  content: string;
  className?: string;
}

export function Tooltip({ content, className }: TooltipProps) {
  return (
    <span
      className={cn('group relative z-30 ml-1.5 inline-flex cursor-help align-text-bottom focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-primary-400/70', className)}
      tabIndex={0}
      aria-label={content}
    >
      <Info className="h-4 w-4 text-slate-500 transition-colors group-hover:text-primary-300 group-focus-within:text-primary-300" aria-hidden="true" />
      <span role="tooltip" className="pointer-events-none absolute bottom-full left-1/2 z-[120] mb-2 hidden w-max max-w-xs -translate-x-1/2 rounded-sm border border-primary-500/25 bg-slate-950 px-3 py-2 text-xs leading-relaxed text-slate-100 shadow-xl shadow-black/40 group-hover:block group-focus-within:block">
        {content}
        <span className="absolute left-1/2 top-full -translate-x-1/2 border-4 border-transparent border-t-slate-950" />
      </span>
    </span>
  );
}
