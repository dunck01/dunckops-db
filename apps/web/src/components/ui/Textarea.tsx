import { forwardRef, useId, useState } from 'react';
import type { TextareaHTMLAttributes } from 'react';
import { Eye, EyeOff } from 'lucide-react';
import { t } from '../../lib/i18n';
import { cn } from '../../lib/utils';
import { Tooltip } from './Tooltip';

export interface TextareaProps extends TextareaHTMLAttributes<HTMLTextAreaElement> {
  label?: string;
  error?: string;
  tooltip?: string;
  showOptionalLabel?: boolean;
  maskable?: boolean;
  initialMasked?: boolean;
}

export const Textarea = forwardRef<HTMLTextAreaElement, TextareaProps>(
  (
    {
      id,
      label,
      error,
      tooltip,
      className,
      showOptionalLabel = true,
      required,
      maskable = false,
      initialMasked = true,
      style,
      ...props
    },
    ref
  ) => {
    const isRequired = Boolean(required);
    const [isMasked, setIsMasked] = useState(initialMasked);
    const generatedId = useId();
    const fieldId = id ?? generatedId;

    return (
      <div className="w-full">
        {label && (
          <div className="mb-1.5 flex items-center justify-between">
            <label htmlFor={fieldId} className="flex items-center text-sm font-medium text-slate-200">
              {label}
              {isRequired && <span className="ml-1 text-red-400" aria-hidden="true">*</span>}
              {!isRequired && showOptionalLabel && (
                <span className="ml-2 text-xs font-normal text-slate-500">{t("Opcional")}</span>
              )}
              {tooltip && <Tooltip content={tooltip} />}
            </label>
            {maskable && (
              <button
                type="button"
                onClick={() => setIsMasked((prev) => !prev)}
                className="flex items-center gap-1 text-xs text-slate-400 hover:text-slate-200 focus:outline-none"
                aria-pressed={!isMasked}
              >
                {isMasked ? (
                  <>
                    <Eye className="h-3.5 w-3.5" />
                    <span>{t("Mostrar chave")}</span>
                  </>
                ) : (
                  <>
                    <EyeOff className="h-3.5 w-3.5" />
                    <span>{t("Ocultar chave")}</span>
                  </>
                )}
              </button>
            )}
          </div>
        )}
        <textarea
          ref={ref}
          id={fieldId}
          className={cn(
            'w-full rounded-lg border border-white/10 bg-slate-950/70 px-3 py-2 text-sm text-slate-100 placeholder-slate-500 shadow-inner shadow-black/20 transition-colors focus:border-primary-500 focus:outline-none focus:ring-1 focus:ring-primary-500 font-mono text-xs',
            error && 'border-red-400/70 focus:border-red-500 focus:ring-red-500',
            className
          )}
          style={{
            ...(maskable ? { WebkitTextSecurity: isMasked ? 'disc' : 'none' } : {}),
            ...style,
          }}
          required={required}
          autoCapitalize="off"
          autoCorrect="off"
          spellCheck={false}
          {...props}
        />
        {error && <p className="mt-1 text-xs text-red-400">{error}</p>}
      </div>
    );
  }
);

Textarea.displayName = 'Textarea';
