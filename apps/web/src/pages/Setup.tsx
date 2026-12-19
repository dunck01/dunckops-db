import { t, localizedPath } from '../lib/i18n';
import { useState } from 'react';
import type { FormEvent } from 'react';
import { Navigate } from 'react-router-dom';
import { Button } from '../components/ui/Button';
import { Input } from '../components/ui/Input';
import { Card, CardContent, CardHeader, CardTitle } from '../components/ui/Card';
import { FormAlert } from '../components/ui/FormAlert';
import { useSetup, useSetupStatus } from '../hooks/useAuth';
import { getApiErrorMessage } from '../lib/apiError';
import { LanguageSelector } from '../components/LanguageSelector';

// Only when the operator set DUNCKOPS_SETUP_TOKEN: the installer then prints /setup#token=<token>. The fragment never
// reaches the server or proxy logs; read it once and drop it from the address bar so it is not left in history or screenshots.
function takeTokenFromLink(): string {
  const match = /(?:^#|&)token=([^&]+)/.exec(window.location.hash);
  if (!match) return '';
  window.history.replaceState(null, '', window.location.pathname + window.location.search);
  try {
    return decodeURIComponent(match[1]).trim();
  } catch {
    return '';
  }
}

export function Setup() {
  const status = useSetupStatus();
  const setup = useSetup();
  const [linkToken] = useState(takeTokenFromLink);
  const [typedToken, setTypedToken] = useState('');
  const [form, setForm] = useState({ adminName: '', adminEmail: '', adminPassword: '' });
  const [error, setError] = useState<string | null>(null);

  if (status.isSuccess && status.data.installed) return <Navigate to="/login" replace />;

  const setupAvailable = status.isSuccess && status.data.installed === false && status.data.setupAvailable === true;
  const askToken = setupAvailable && status.data.requiresSetupToken === true && !linkToken;
  // `grep` on the .env shows the value in quotes; accept a pasted line or quoted value too.
  const setupToken = linkToken || typedToken.trim().replace(/^DUNCKOPS_SETUP_TOKEN=/, '').replace(/^["']|["']$/g, '');

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (!setupAvailable) return;
    setError(null);
    try {
      await setup.mutateAsync({ ...form, setupToken });
      window.location.href = localizedPath('/');
    } catch (err) {
      setError(getApiErrorMessage(err, t("Não foi possível criar a conta de administrador.")));
    }
  };

  return (
    <div className="ops-login-screen flex min-h-screen items-center justify-center p-6">
      <div className="w-full max-w-md space-y-6">
        <div className="flex justify-end"><LanguageSelector /></div>
        <div className="text-center text-white">
          <div className="mx-auto mb-4 flex h-14 w-14 items-center justify-center rounded-2xl bg-white/10 ring-1 ring-white/20">
            <img src="/logo.svg" alt="DunckOps" className="h-8 w-8" />
          </div>
          <h1 className="text-3xl font-bold tracking-tight">{t("Bem-vindo ao DunckOps")}</h1>
          <p className="mt-2 text-sm text-slate-300">{t("Crie a conta de administrador para começar. Você poderá convidar sua equipe depois.")}</p>
        </div>
        {status.isPending && <p role="status" className="text-center text-sm text-slate-300">{t("Verificando a instalação...")}</p>}
        {status.isError && (
          <FormAlert variant="error">{t("Não foi possível verificar a instalação. Configuração bloqueada por segurança.")}<Button type="button" variant="secondary" size="sm" className="mt-2" onClick={() => void status.refetch()}>{t("Tentar novamente")}</Button>
          </FormAlert>
        )}
        {status.isSuccess && !setupAvailable && (
          <FormAlert variant="error">{t("Configuração indisponível: DUNCKOPS_SETUP_TOKEN no .env da instalação deve ter 32+ caracteres ou ficar vazio. Ajuste e reinicie a API.")}</FormAlert>
        )}
        {setupAvailable && (
          <Card className="shadow-2xl">
            <CardHeader><CardTitle>{t("Conta de administrador")}</CardTitle></CardHeader>
            <CardContent>
              <form onSubmit={submit} className="space-y-3">
                {askToken && (
                  <>
                    <Input label={t("Token de instalação")} type="password" autoComplete="off" value={typedToken} onChange={(event) => setTypedToken(event.target.value)} required />
                    <p className="text-xs text-slate-400">{t("Esta instalação exige o token definido em DUNCKOPS_SETUP_TOKEN. Copie o valor com: sudo grep DUNCKOPS_SETUP_TOKEN /opt/dunckops/.env")}</p>
                  </>
                )}
                <Input label={t("Seu nome")} autoComplete="name" value={form.adminName} onChange={(event) => setForm({ ...form, adminName: event.target.value })} required />
                <Input label={t("Email")} type="email" autoComplete="email" value={form.adminEmail} onChange={(event) => setForm({ ...form, adminEmail: event.target.value })} required />
                <Input label={t("Senha")} type="password" autoComplete="new-password" minLength={8} value={form.adminPassword} onChange={(event) => setForm({ ...form, adminPassword: event.target.value })} required />
                <p className="text-xs text-slate-400">{t("Mínimo de 8 caracteres.")}</p>
                <Button type="submit" className="w-full" isLoading={setup.isPending}>{t("Criar conta e entrar")}</Button>
              </form>
              {error && <FormAlert variant="error" className="mt-3">{error}</FormAlert>}
            </CardContent>
          </Card>
        )}
      </div>
    </div>
  );
}
