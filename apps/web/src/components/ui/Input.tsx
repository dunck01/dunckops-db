import { t } from '../../lib/i18n';
import { cn } from '../../lib/utils';
import type { InputHTMLAttributes } from 'react';
import { forwardRef, useId } from 'react';
import { Tooltip } from './Tooltip';
import { maskPhone, maskCEP } from '../../lib/masks';

export type MaskType = 'phone' | 'cep';

interface InputProps extends InputHTMLAttributes<HTMLInputElement> {
  label?: string;
  error?: string;
  tooltip?: string;
  showOptionalLabel?: boolean;
  mask?: MaskType;
}

export const Input = forwardRef<HTMLInputElement, InputProps>(
  ({ id, label, error, tooltip, className, showOptionalLabel = true, required, mask, onChange, ...props }, ref) => {
    const generatedId = useId();
    const inputId = id ?? generatedId;
    const isRequired = Boolean(required);

    const handleChange = (e: React.ChangeEvent<HTMLInputElement>) => {
      if (mask) {
        let val = e.target.value;
        if (mask === 'phone') val = maskPhone(val);
        else if (mask === 'cep') val = maskCEP(val);
        e.target.value = val;
      }
      if (onChange) onChange(e);
    };

    return (
      <div className="w-full">
        {label && (
          <label htmlFor={inputId} className="mb-1.5 flex items-center text-sm font-medium text-slate-200">
            {label}
            {isRequired && <span className="ml-1 text-red-400" aria-hidden="true">*</span>}
            {!isRequired && showOptionalLabel && <span className="ml-2 text-xs font-normal text-slate-500">{t("Opcional")}</span>}
            {tooltip && <Tooltip content={tooltip} />}
          </label>
        )}
        <input
          ref={ref}
          id={inputId}
          className={cn(
            'w-full rounded-lg border border-white/10 bg-slate-950/70 px-3 py-2 text-sm text-slate-100 placeholder-slate-500 shadow-inner shadow-black/20 transition-colors focus:border-primary-500 focus:outline-none focus:ring-1 focus:ring-primary-500',
            error && 'border-red-400/70 focus:border-red-500 focus:ring-red-500',
            className
          )}
          required={required}
          onChange={handleChange}
          {...props}
        />
        {error && <p className="mt-1 text-xs text-red-300">{error}</p>}
      </div>
    );
  }
);

Input.displayName = 'Input';
