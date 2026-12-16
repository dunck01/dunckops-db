import { t } from '../../lib/i18n';
import { cn } from '../../lib/utils';
import type { SelectHTMLAttributes } from 'react';
import { forwardRef, useId } from 'react';
import { Tooltip } from './Tooltip';

interface SelectProps extends SelectHTMLAttributes<HTMLSelectElement> {
  label?: string;
  error?: string;
  tooltip?: string;
  showOptionalLabel?: boolean;
  options: { value: string; label: string }[];
}

export const Select = forwardRef<HTMLSelectElement, SelectProps>(
  ({ id, label, error, tooltip, options, className, showOptionalLabel = true, required, ...props }, ref) => {
    const generatedId = useId();
    const selectId = id ?? generatedId;
    const isRequired = Boolean(required);
    return (
      <div className="w-full">
        {label && (
          <label htmlFor={selectId} className="mb-1.5 flex items-center text-sm font-medium text-slate-200">
            {label}
            {isRequired && <span className="ml-1 text-red-400" aria-hidden="true">*</span>}
            {!isRequired && showOptionalLabel && <span className="ml-2 text-xs font-normal text-slate-500">{t("Opcional")}</span>}
            {tooltip && <Tooltip content={tooltip} />}
          </label>
        )}
        <select
          id={selectId}
          ref={ref}
          className={cn(
            'w-full rounded-lg border border-white/10 bg-slate-950/70 px-3 py-2 text-sm text-slate-100 shadow-inner shadow-black/20 transition-colors focus:border-primary-500 focus:outline-none focus:ring-1 focus:ring-primary-500',
            error && 'border-red-400/70 focus:border-red-500 focus:ring-red-500',
            className
          )}
          required={required}
          {...props}
        >
          {options.map((opt) => (
            <option key={opt.value} value={opt.value}>
              {opt.label}
            </option>
          ))}
        </select>
        {error && <p className="mt-1 text-xs text-red-300">{error}</p>}
      </div>
    );
  }
);

Select.displayName = 'Select';
