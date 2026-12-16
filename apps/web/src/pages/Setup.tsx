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

export function Setup() {
  const status = useSetupStatus();
  const setup = useSetup();
  const [setupToken, setSetupToken] = useState('');
  const [form, setForm] = useState({ companyName: '', adminName: '', adminEmail: '', adminPassword: '' });
  const [error, setError] = useState<string | null>(null);

  if (status.isSuccess && status.data.installed) return <Navigate to="/login" replace />;

  const setupAvailable = status.isSuccess && status.data.installed === false && status.data.setupAvailable === true;

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (!setupAvailable) return;
    setError(null);
    try {
      await setup.mutateAsync({ ...form, setupToken: setupToken.trim() });
      window.location.href = localizedPath('/');
    } catch (err) {
      setError(getApiErrorMessage(err, t("Não foi possível criar a empresa e o Owner.")));
    }
  };

  return (
    <div className="ops-login-screen flex min-h-screen items-center justify-center p-6">
      <div className="w-full max-w-lg space-y-6">
        <div className="flex justify-end"><LanguageSelector /></div>
        <div className="text-center text-white">
          <img src="/logo.svg" alt="DunckOps" className="mx-auto mb-4 h-12 w-12" />
          <h1 className="text-3xl font-bold">{t("Configurar instalação")}</h1>
          <p className="mt-2 text-sm text-slate-300">{t("Crie a empresa e o Owner desta instalação. Equipe e usuários são gerenciados localmente.")}</p>
        </div>
        {status.isPending && <p role="status" className="text-sm text-slate-300">{t("Verificando a instalação...")}</p>}
        {status.isError && (
          <FormAlert variant="error">{t("Não foi possível verificar a instalação. Configuração bloqueada por segurança.")}<Button type="button" variant="secondary" size="sm" className="mt-2" onClick={() => void status.refetch()}>{t("Tentar novamente")}</Button>
          </FormAlert>
        )}
        {status.isSuccess && !setupAvailable && (
          <FormAlert variant="error">{t("Configuração indisponível: defina DUNCKOPS_SETUP_TOKEN (32+ caracteres) no .env da instalação e reinicie a API.")}</FormAlert>
        )}
        {setupAvailable && (
          <Card className="shadow-2xl">
            <CardHeader><CardTitle>{t("Empresa e Owner")}</CardTitle></CardHeader>
            <CardContent>
              <form onSubmit={submit} className="space-y-3">
                <Input label={t("Token de instalação")} type="password" autoComplete="off" value={setupToken} onChange={(event) => setSetupToken(event.target.value)} required />
                <p className="text-xs text-slate-400">{t("Valor de DUNCKOPS_SETUP_TOKEN no arquivo .env da instalação (permissão 600). Leia em sessão administrativa privada e não compartilhe.")}</p>
                <Input label={t("Nome da empresa")} value={form.companyName} onChange={(event) => setForm({ ...form, companyName: event.target.value })} required />
                <Input label={t("Nome do Owner")} value={form.adminName} onChange={(event) => setForm({ ...form, adminName: event.target.value })} required />
                <Input label={t("Email do Owner")} type="email" autoComplete="email" value={form.adminEmail} onChange={(event) => setForm({ ...form, adminEmail: event.target.value })} required />
                <Input label={t("Senha do Owner")} type="password" autoComplete="new-password" minLength={8} value={form.adminPassword} onChange={(event) => setForm({ ...form, adminPassword: event.target.value })} required />
                <p className="text-xs text-slate-400">{t("Owner administra esta empresa e os usuários locais.")}</p>
                <Button type="submit" isLoading={setup.isPending}>{t("Criar empresa e Owner")}</Button>
              </form>
              {error && <FormAlert variant="error" className="mt-3">{error}</FormAlert>}
            </CardContent>
          </Card>
        )}
      </div>
    </div>
  );
}
