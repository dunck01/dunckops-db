import { t } from '../../lib/i18n';
import { useState, useEffect, useRef } from 'react';
import { AlertTriangle, Clipboard, X } from 'lucide-react';
import { cn, copyToClipboard } from '../../lib/utils';
import { Button } from './Button';

interface ConfirmDialogProps {
  open: boolean;
  onClose: () => void;
  onConfirm: () => void;
  title: string;
  description?: string;
  /** Se definido, o usuário precisa digitar este texto antes de confirmar */
  confirmText?: string;
  confirmLabel?: string;
  variant?: 'danger' | 'warning';
  isLoading?: boolean;
  checkboxLabel?: string;
  checkboxInitialValue?: boolean;
  checkboxValue?: boolean;
  onCheckboxChange?: (val: boolean) => void;
  checkbox2Label?: string;
  checkbox2InitialValue?: boolean;
  checkbox2Value?: boolean;
  onCheckbox2Change?: (val: boolean) => void;
  checkbox3Label?: string;
  checkbox3InitialValue?: boolean;
  checkbox3Value?: boolean;
  onCheckbox3Change?: (val: boolean) => void;
}

export function ConfirmDialog({
  open,
  onClose,
  onConfirm,
  title,
  description,
  confirmText,
  confirmLabel = t("Confirmar"),
  variant = 'danger',
  isLoading,
  checkboxLabel,
  checkboxValue = false,
  onCheckboxChange,
  checkbox2Label,
  checkbox2Value = false,
  onCheckbox2Change,
  checkbox3Label,
  checkbox3Value = false,
  onCheckbox3Change,
}: ConfirmDialogProps) {
  const [typed, setTyped] = useState('');
  const [copied, setCopied] = useState(false);

  useEffect(() => {
    if (!open) {
      setTyped('');
      setCopied(false);
    }
  }, [open]);

  if (!open) return null;

  const isMatch = !confirmText || typed === confirmText;

  const variantStyles = {
    danger: {
      icon: 'bg-red-500/10 text-red-400 border-red-500/20',
      title: 'text-red-400',
      confirmBtn: 'danger' as const,
      border: 'border-red-500/20',
    },
    warning: {
      icon: 'bg-amber-500/10 text-amber-400 border-amber-500/20',
      title: 'text-amber-400',
      confirmBtn: 'danger' as const,
      border: 'border-amber-500/20',
    },
  };

  const styles = variantStyles[variant];

  const handleCopyConfirmText = async () => {
    if (!confirmText) return;
    const success = await copyToClipboard(confirmText);
    setCopied(success);
  };

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center p-4">
      {/* Backdrop */}
      <div
        className="absolute inset-0 bg-black/75"
        onClick={onClose}
      />

      {/* Dialog */}
      <div
        className={cn(
          'relative w-full max-w-md rounded-2xl border bg-zinc-950 shadow-2xl',
          styles.border
        )}
        role="dialog"
        aria-modal="true"
      >
        {/* Header */}
        <div className="flex items-start gap-4 p-6">
          <div className={cn('flex-shrink-0 rounded-xl border p-3', styles.icon)}>
            <AlertTriangle className="h-5 w-5" />
          </div>
          <div className="flex-1 min-w-0">
            <h3 className={cn('font-semibold text-base', styles.title)}>{title}</h3>
            {description && (
              <p className="mt-1.5 text-sm text-slate-400 leading-relaxed">{description}</p>
            )}
          </div>
          <button
            onClick={onClose}
            className="flex-shrink-0 rounded-lg p-1.5 text-slate-500 hover:bg-white/5 hover:text-slate-300 transition-colors"
          >
            <X className="h-4 w-4" />
          </button>
        </div>

        {/* Confirm input */}
        {confirmText && (
          <div className="px-6 pb-4 space-y-2">
            <p className="text-xs text-slate-400">{t("Para continuar, copie o texto abaixo e digite a confirmação:")}</p>
            <div className="flex items-center gap-2 rounded-lg border border-white/10 bg-white/5 px-3 py-2">
              <input
                type="text"
                readOnly
                value={confirmText}
                onFocus={(event) => event.currentTarget.select()}
                className="min-w-0 flex-1 bg-transparent font-mono text-xs text-slate-200 outline-none"
                aria-label={t("Texto de confirmação")}
              />
              <Button
                type="button"
                variant="secondary"
                size="sm"
                onClick={handleCopyConfirmText}
                className="shrink-0"
              >
                <Clipboard className="mr-1 h-3.5 w-3.5" />
                {copied ? t("Copiado") : t("Copiar")}
              </Button>
            </div>
            <input
              id="confirm-dialog-input"
              type="text"
              value={typed}
              onChange={(e) => setTyped(e.target.value)}
              placeholder={confirmText}
              autoFocus
              className="w-full rounded-lg border border-white/10 bg-white/5 px-3 py-2 text-sm font-mono text-slate-200 placeholder:text-slate-600 focus:outline-none focus:ring-2 focus:ring-red-500/40 transition"
              onKeyDown={(e) => {
                if (e.key === 'Enter' && isMatch) onConfirm();
                if (e.key === 'Escape') onClose();
              }}
            />
          </div>
        )}

        {/* Checkbox opcional */}
        {checkboxLabel && (
          <div className="px-6 pb-4">
            <label className="flex items-start gap-2.5 cursor-pointer text-sm text-slate-300">
              <input
                id="confirm-dialog-checkbox"
                type="checkbox"
                checked={checkboxValue}
                onChange={(e) => onCheckboxChange?.(e.target.checked)}
                className="mt-0.5 rounded border-white/10 bg-white/5 text-red-500 focus:ring-red-500/40"
              />
              <div className="flex-1 min-w-0">
                <span className="font-medium text-slate-200">{checkboxLabel}</span>
                {checkboxValue}
              </div>
            </label>
          </div>
        )}

        {/* Segundo checkbox opcional */}
        {checkbox2Label && (
          <div className="px-6 pb-4">
            <label className="flex items-start gap-2.5 cursor-pointer text-sm text-slate-300">
              <input
                id="confirm-dialog-checkbox2"
                type="checkbox"
                checked={checkbox2Value}
                onChange={(e) => onCheckbox2Change?.(e.target.checked)}
                className="mt-0.5 rounded border-white/10 bg-white/5 text-red-500 focus:ring-red-500/40"
              />
              <div className="flex-1 min-w-0">
                <span className="font-medium text-slate-200">{checkbox2Label}</span>
              </div>
            </label>
          </div>
        )}

        {checkbox3Label && (
          <div className="px-6 pb-4">
            <label className="flex items-start gap-2.5 cursor-pointer text-sm text-slate-300">
              <input
                id="confirm-dialog-checkbox3"
                type="checkbox"
                checked={checkbox3Value}
                onChange={(e) => onCheckbox3Change?.(e.target.checked)}
                className="mt-0.5 rounded border-white/10 bg-white/5 text-red-500 focus:ring-red-500/40"
              />
              <div className="flex-1 min-w-0">
                <span className="font-medium text-red-200">{checkbox3Label}</span>
              </div>
            </label>
          </div>
        )}

        {/* Actions */}
        <div className="flex justify-end gap-3 border-t border-white/5 px-6 py-4">
          <Button variant="secondary" onClick={onClose} disabled={isLoading}>{t("Cancelar")}</Button>
          <Button
            variant={styles.confirmBtn}
            onClick={onConfirm}
            disabled={!isMatch}
            isLoading={isLoading}
          >
            {confirmLabel}
          </Button>
        </div>
      </div>
    </div>
  );
}

/** Hook helper para abrir o dialog de forma imperativa */
export function useConfirmDialog() {
  const [state, setState] = useState<Omit<ConfirmDialogProps, 'open' | 'onClose' | 'onConfirm'> & {
    open: boolean;
    resolve?: (confirmed: boolean) => void;
  }>({ open: false, title: '' });

  const [checkboxChecked, setCheckboxCheckedState] = useState(false);
  const checkboxRef = useRef(false);

  const [checkbox2Checked, setCheckbox2CheckedState] = useState(false);
  const checkbox2Ref = useRef(false);

  const [checkbox3Checked, setCheckbox3CheckedState] = useState(false);
  const checkbox3Ref = useRef(false);

  const setCheckboxChecked = (val: boolean) => {
    checkboxRef.current = val;
    setCheckboxCheckedState(val);
  };

  const setCheckbox2Checked = (val: boolean) => {
    checkbox2Ref.current = val;
    setCheckbox2CheckedState(val);
  };

  const setCheckbox3Checked = (val: boolean) => {
    checkbox3Ref.current = val;
    setCheckbox3CheckedState(val);
  };

  const confirm = (opts: Omit<ConfirmDialogProps, 'open' | 'onClose' | 'onConfirm'>): Promise<boolean> => {
    setCheckboxChecked(opts.checkboxInitialValue ?? false);
    setCheckbox2Checked(opts.checkbox2InitialValue ?? false);
    setCheckbox3Checked(opts.checkbox3InitialValue ?? false);
    return new Promise((resolve) => {
      setState({ ...opts, open: true, resolve });
    });
  };

  const handleClose = () => {
    state.resolve?.(false);
    setState((s) => ({ ...s, open: false }));
  };

  const handleConfirm = () => {
    state.resolve?.(true);
    setState((s) => ({ ...s, open: false }));
  };

  const dialog = (
    <ConfirmDialog
      open={state.open}
      onClose={handleClose}
      onConfirm={handleConfirm}
      title={state.title}
      description={state.description}
      confirmText={state.confirmText}
      confirmLabel={state.confirmLabel}
      variant={state.variant}
      isLoading={state.isLoading}
      checkboxLabel={state.checkboxLabel}
      checkboxInitialValue={state.checkboxInitialValue}
      checkboxValue={checkboxChecked}
      onCheckboxChange={setCheckboxChecked}
      checkbox2Label={state.checkbox2Label}
      checkbox2InitialValue={state.checkbox2InitialValue}
      checkbox2Value={checkbox2Checked}
      onCheckbox2Change={setCheckbox2Checked}
      checkbox3Label={state.checkbox3Label}
      checkbox3InitialValue={state.checkbox3InitialValue}
      checkbox3Value={checkbox3Checked}
      onCheckbox3Change={setCheckbox3Checked}
    />
  );

  return { confirm, dialog, checkboxChecked, checkboxRef, checkbox2Checked, checkbox2Ref, checkbox3Checked, checkbox3Ref };
}
