import { t } from '../lib/i18n';
import { createContext, useContext, useState, useCallback, useEffect, useRef, type ReactNode } from 'react';
import { CheckCircle2, XCircle, AlertTriangle, Info, X } from 'lucide-react';
import { cn } from '../lib/utils';

type ToastVariant = 'success' | 'error' | 'warning' | 'info';

interface Toast {
  id: string;
  title: string;
  description?: string | React.ReactNode;
  variant: ToastVariant;
}

interface ToastContextValue {
  toast: (opts: Omit<Toast, 'id'>) => void;
  success: (title: string, description?: string | React.ReactNode) => void;
  error: (title: string, description?: string | React.ReactNode) => void;
  warning: (title: string, description?: string | React.ReactNode) => void;
  info: (title: string, description?: string | React.ReactNode) => void;
}

const ToastContext = createContext<ToastContextValue | null>(null);

function generateToastId() {
  if (typeof crypto !== 'undefined') {
    if (typeof crypto.randomUUID === 'function') {
      return crypto.randomUUID();
    }

    if (typeof crypto.getRandomValues === 'function') {
      const bytes = crypto.getRandomValues(new Uint8Array(16));
      return Array.from(bytes, (byte) => byte.toString(16).padStart(2, '0')).join('');
    }
  }

  return `toast-${Date.now()}-${Math.random().toString(16).slice(2)}`;
}

export function ToastProvider({ children }: { children: ReactNode }) {
  const [toasts, setToasts] = useState<Toast[]>([]);
  const timers = useRef<Record<string, ReturnType<typeof setTimeout>>>({});

  const dismiss = useCallback((id: string) => {
    setToasts((prev) => prev.filter((t) => t.id !== id));
    clearTimeout(timers.current[id]);
    delete timers.current[id];
  }, []);

  const toast = useCallback(
    (opts: Omit<Toast, 'id'>) => {
      const id = generateToastId();
      setToasts((prev) => [...prev.slice(-4), { ...opts, id }]);
      // Se tiver elemento ReactNode na descrição, podemos aumentar o tempo ou não auto-dismissar se contiver ações (ou manter normal)
      // Para toasts com botões/interações, o ideal é aumentar o timer ou deixar sem auto-dismiss.
      // Vamos deixar um timer de 12 segundos se for ReactNode para dar tempo de ler e interagir.
      const duration = typeof opts.description === 'string' ? 5000 : 12000;
      timers.current[id] = setTimeout(() => dismiss(id), duration);
    },
    [dismiss]
  );

  const success = useCallback((title: string, description?: string | React.ReactNode) => toast({ title, description, variant: 'success' }), [toast]);
  const error   = useCallback((title: string, description?: string | React.ReactNode) => toast({ title, description, variant: 'error' }), [toast]);
  const warning = useCallback((title: string, description?: string | React.ReactNode) => toast({ title, description, variant: 'warning' }), [toast]);
  const info    = useCallback((title: string, description?: string | React.ReactNode) => toast({ title, description, variant: 'info' }), [toast]);

  useEffect(() => {
    const onSessionExpired = (event: Event) => {
      const message = event instanceof CustomEvent && typeof event.detail?.message === 'string'
        ? event.detail.message
        : t("Sua sessão expirou. Faça login novamente.");

      warning(t("Sessão expirada"), message);
    };

    window.addEventListener('dcp:session-expired', onSessionExpired);
    return () => window.removeEventListener('dcp:session-expired', onSessionExpired);
  }, [warning]);

  const icons: Record<ToastVariant, React.ReactNode> = {
    success: <CheckCircle2 className="h-4 w-4 text-primary-300 flex-shrink-0" />,
    error:   <XCircle     className="h-4 w-4 text-red-400 flex-shrink-0" />,
    warning: <AlertTriangle className="h-4 w-4 text-amber-400 flex-shrink-0" />,
    info:    <Info        className="h-4 w-4 text-sky-400 flex-shrink-0" />,
  };

  const borderColor: Record<ToastVariant, string> = {
    success: 'border-primary-400/40 shadow-primary-500/15',
    error:   'border-red-500/30 shadow-red-500/10',
    warning: 'border-amber-500/30 shadow-amber-500/10',
    info:    'border-sky-500/30 shadow-sky-500/10',
  };

  return (
    <ToastContext.Provider value={{ toast, success, error, warning, info }}>
      {children}

      {/* Toast Viewport */}
      <div
        className="fixed bottom-6 right-6 z-[100] flex flex-col gap-3 pointer-events-none"
        aria-live="polite"
        aria-label={t("Notifications")}
      >
        {toasts.map((t) => (
          <div
            key={t.id}
            className={cn(
              'pointer-events-auto flex items-start gap-3 rounded-xl border bg-zinc-900/95 px-4 py-3',
              'shadow-2xl w-80 animate-in slide-in-from-right-4 fade-in duration-300',
              borderColor[t.variant]
            )}
          >
            {icons[t.variant]}
            <div className="flex-1 min-w-0">
              <p className="text-sm font-medium text-slate-100 leading-snug">{t.title}</p>
              {t.description && (
                <p className="mt-0.5 text-xs text-slate-400 leading-relaxed">{t.description}</p>
              )}
            </div>
            <button
              onClick={() => dismiss(t.id)}
              className="flex-shrink-0 rounded p-1 text-slate-500 hover:text-slate-300 hover:bg-white/5 transition-colors"
            >
              <X className="h-3.5 w-3.5" />
            </button>
          </div>
        ))}
      </div>
    </ToastContext.Provider>
  );
}

export function useToast() {
  const ctx = useContext(ToastContext);
  if (!ctx) throw new Error('useToast must be used within ToastProvider');
  return ctx;
}
