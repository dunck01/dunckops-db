import { t } from '../lib/i18n';
import { Component, type ErrorInfo, type ReactNode } from "react";

interface Props {
  children: ReactNode;
}

interface State {
  hasError: boolean;
  error: Error | null;
}

export class ErrorBoundary extends Component<Props, State> {
  constructor(props: Props) {
    super(props);
    this.state = { hasError: false, error: null };
  }

  static getDerivedStateFromError(error: Error): State {
    return { hasError: true, error };
  }

  componentDidCatch(error: Error, errorInfo: ErrorInfo) {
    console.error("ErrorBoundary caught:", error, errorInfo);
  }

  render() {
    if (!this.state.hasError) {
      return this.props.children;
    }

    return (
      <div className="flex min-h-screen items-center justify-center bg-slate-950">
        <div className="max-w-md space-y-6 rounded-2xl border border-white/10 bg-white/[0.04] px-8 py-10 text-center shadow-2xl shadow-black/30">
          <h1 className="text-2xl font-semibold text-slate-200">{t("Algo deu errado")}</h1>
          <p className="text-sm text-slate-400">{t("Um erro inesperado ocorreu. Tente recarregar a página.")}</p>
          {import.meta.env.DEV && this.state.error && (
            <pre className="overflow-auto rounded-lg bg-slate-900 p-4 text-left text-xs text-red-400">
              {this.state.error.message}
            </pre>
          )}
          <button
            type="button"
            onClick={() => window.location.reload()}
            className="rounded-lg bg-indigo-600 px-5 py-2 text-sm font-medium text-white transition hover:bg-indigo-500"
          >{t("Recarregar")}</button>
        </div>
      </div>
    );
  }
}
