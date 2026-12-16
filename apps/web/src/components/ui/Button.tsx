import { cn } from '../../lib/utils';
import { Loader2 } from 'lucide-react';
import type { ButtonHTMLAttributes } from 'react';

interface ButtonProps extends ButtonHTMLAttributes<HTMLButtonElement> {
  isLoading?: boolean;
  variant?: 'primary' | 'secondary' | 'danger' | 'ghost';
  size?: 'sm' | 'md';
}

export function Button({
  children,
  isLoading,
  variant = 'primary',
  size = 'md',
  className,
  disabled,
  ...props
}: ButtonProps) {
  const variants = {
    primary: 'border border-primary-500/70 bg-primary-600 text-white shadow-[0_0_15px_rgba(44,0,250,0.5)] hover:bg-primary-500 hover:shadow-[0_0_25px_rgba(44,0,250,0.7)] focus:ring-primary-500 transition-[background-color,box-shadow] duration-300',
    secondary: 'border border-white/10 bg-white/5 text-slate-100 hover:border-primary-500/40 hover:bg-primary-500/10 focus:ring-primary-500',
    danger: 'border border-red-400/50 bg-red-500/85 text-white hover:bg-red-500 focus:ring-red-500',
    ghost: 'bg-transparent text-slate-300 hover:bg-white/10 hover:text-white focus:ring-primary-500',
  };

  const sizes = {
    sm: 'px-2 py-1 text-xs',
    md: 'px-4 py-2 text-sm',
  };

  return (
    <button
      className={cn(
        'inline-flex items-center justify-center rounded-lg font-medium transition-colors focus:outline-none focus:ring-2 focus:ring-offset-2 disabled:opacity-50 disabled:cursor-not-allowed',
        'focus:ring-offset-slate-950',
        variants[variant],
        sizes[size],
        className
      )}
      disabled={disabled || isLoading}
      {...props}
    >
      {isLoading && <Loader2 className="mr-2 h-4 w-4 animate-spin" />}
      {children}
    </button>
  );
}
