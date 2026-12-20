import { t } from '../lib/i18n';
import { useState } from 'react';
import type { FormEvent } from 'react';
import { Link, Navigate } from 'react-router-dom';
import { ShieldCheck } from 'lucide-react';
import { Button } from '../components/ui/Button';
import { Input } from '../components/ui/Input';
import { Card, CardContent, CardHeader, CardTitle } from '../components/ui/Card';
import { FormAlert } from '../components/ui/FormAlert';
import { hasKnownSession, useLocalLogin, useMe, useSetupStatus } from '../hooks/useAuth';
import { MfaVerification } from '../components/auth/MfaVerification';
import { getApiErrorMessage } from '../lib/apiError';
import { useApiErrorToast } from '../hooks/useApiErrorToast';
import { LanguageSelector } from '../components/LanguageSelector';

export function Login() {
  const localLogin = useLocalLogin();
  const setupStatus = useSetupStatus();
  const me = useMe({ skipAuthRefresh: true, enabled: hasKnownSession() });
  const [form, setForm] = useState({ email: '', password: '' });
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [mfa, setMfa] = useState<{ mfaToken: string; isMfaConfigured: boolean } | null>(null);
  const showApiError = useApiErrorToast(t("Não foi possível entrar"));

  if (me.data?.user) {
    return <Navigate to="/" replace />;
  }
  // A fresh installation has no account to log in with: go straight to creating the administrator.
  if (setupStatus.isSuccess && setupStatus.data.installed === false) {
    return <Navigate to="/setup" replace />;
  }

  const handleSubmit = (event: FormEvent) => {
    event.preventDefault();
    setErrorMessage(null);
    localLogin.mutate({ email: form.email, password: form.password }, {
      onSuccess: (session) => {
        if (session.requiresMfa && session.mfaToken) {
          setMfa({ mfaToken: session.mfaToken, isMfaConfigured: Boolean(session.isMfaConfigured) });
        }
      },
      onError: (error) => {
        setErrorMessage(getApiErrorMessage(error, t("Não foi possível entrar. Verifique seu email e sua senha.")));
        showApiError(error, t("Não foi possível entrar."));
      },
    });
  };

  return (
    <div className="ops-login-screen flex min-h-screen items-center justify-center p-6">
      <div className="w-full max-w-md space-y-6">
        <div className="flex justify-end"><LanguageSelector /></div>
        <div className="text-center text-white">
          <div className="mx-auto mb-4 flex h-14 w-14 items-center justify-center rounded-2xl bg-white/10 ring-1 ring-white/20">
            <img src="/logo.svg" alt="DunckOps Logo" className="h-8 w-8" />
          </div>
          <p className="ops-eyebrow mb-2">{t("Console de recuperação")}</p>
          <h1 className="text-3xl font-bold tracking-tight">DunckOps Platform</h1>
          <p className="mt-2 text-sm text-slate-300">{t("Acesse a malha operacional de bancos, backups e restores.")}</p>
        </div>

        <Card className="shadow-2xl">
          <CardHeader>
            <CardTitle>{t("Entrar")}</CardTitle>
          </CardHeader>
          <CardContent>
            {!mfa && (
              <form onSubmit={handleSubmit} className="space-y-4">
                <Input
                  label="Email"
                  type="email"
                  autoComplete="email"
                  value={form.email}
                  onChange={(event) => setForm({ ...form, email: event.target.value })}
                  required
                />
                <Input
                  label={t("Senha")}
                  type="password"
                  autoComplete="current-password"
                  value={form.password}
                  onChange={(event) => setForm({ ...form, password: event.target.value })}
                  required
                />
                {errorMessage && <FormAlert variant="error">{errorMessage}</FormAlert>}
                <Button type="submit" className="w-full" isLoading={localLogin.isPending}>{t("Entrar")}</Button>
                <Link to="/reset-password" className="block text-center text-sm text-slate-500 hover:underline">{t("Esqueci minha senha")}</Link>
              </form>
            )}
            {mfa && <MfaVerification {...mfa} />}
          </CardContent>
        </Card>

        <div className="flex items-center justify-center text-xs text-slate-400">
          <ShieldCheck className="mr-2 h-4 w-4" />{t("Sessão por usuário, empresa e permissões por banco.")}</div>
      </div>
    </div>
  );
}
