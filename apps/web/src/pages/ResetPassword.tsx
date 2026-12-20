import { t } from '../lib/i18n';
import { useState } from 'react';
import type { FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { KeyRound } from 'lucide-react';
import { Button } from '../components/ui/Button';
import { Input } from '../components/ui/Input';
import { Card, CardContent, CardHeader, CardTitle } from '../components/ui/Card';
import { FormAlert } from '../components/ui/FormAlert';
import { useResetPassword } from '../hooks/useAuth';
import { getApiErrorMessage } from '../lib/apiError';
import { LanguageSelector } from '../components/LanguageSelector';

const resetCommand = 'sudo docker exec -it dunckops-api dunckops reset-password';

// `dunckops reset-password` prints /reset-password#token=<code>. The fragment never reaches the server or proxy logs;
// read it once and drop it from the address bar so it is not left in history or screenshots.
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

export function ResetPassword() {
  const resetPassword = useResetPassword();
  const [linkToken] = useState(takeTokenFromLink);
  const [code, setCode] = useState('');
  const [password, setPassword] = useState('');
  const [confirmation, setConfirmation] = useState('');
  const [errorMessage, setErrorMessage] = useState<string | null>(null);

  const handleSubmit = (event: FormEvent) => {
    event.preventDefault();
    setErrorMessage(null);
    if (password !== confirmation) {
      setErrorMessage(t("As senhas não conferem."));
      return;
    }
    resetPassword.mutate({ token: linkToken || code.trim(), password }, {
      onError: (error) => setErrorMessage(getApiErrorMessage(error, t("Não foi possível redefinir a senha."))),
    });
  };

  return (
    <div className="ops-login-screen flex min-h-screen items-center justify-center p-6">
      <div className="w-full max-w-md space-y-6">
        <div className="flex justify-end"><LanguageSelector /></div>
        <div className="text-center text-white">
          <div className="mx-auto mb-4 flex h-14 w-14 items-center justify-center rounded-2xl bg-white/10 ring-1 ring-white/20">
            <KeyRound className="h-7 w-7" />
          </div>
          <h1 className="text-3xl font-bold tracking-tight">{t("Redefinir senha")}</h1>
        </div>

        <Card className="shadow-2xl">
          <CardHeader>
            <CardTitle>{resetPassword.isSuccess ? t("Senha redefinida") : t("Escolha uma senha nova")}</CardTitle>
          </CardHeader>
          <CardContent className="space-y-4">
            {resetPassword.isSuccess ? (
              <>
                <FormAlert variant="success">{t("Pronto. Todas as sessões abertas desta conta foram encerradas. Entre com a senha nova.")}</FormAlert>
                <Link to="/login" className="block"><Button className="w-full">{t("Ir para o login")}</Button></Link>
              </>
            ) : (
              <>
                {!linkToken && (
                  <div className="space-y-2 text-sm text-slate-600 dark:text-slate-300">
                    <p>{t("Membro da equipe? Peça a um Owner ou Admin para redefinir sua senha em Configurações > Membros.")}</p>
                    <p>{t("Owner ou único administrador? Quem tem acesso root ao servidor do DunckOps gera um código de uso único (vale 30 minutos):")}</p>
                    <pre className="overflow-x-auto rounded-md bg-slate-900 p-3 text-xs text-slate-100">{resetCommand} {t("seu@email.com")}</pre>
                    <p className="text-xs">{t("Perdeu o app autenticador (MFA)? Acrescente --disable-mfa ao comando.")}</p>
                  </div>
                )}
                <form onSubmit={handleSubmit} className="space-y-4">
                  {!linkToken && (
                    <Input
                      label={t("Código de redefinição")}
                      autoComplete="one-time-code"
                      value={code}
                      onChange={(event) => setCode(event.target.value)}
                      required
                    />
                  )}
                  <Input
                    label={t("Nova senha")}
                    type="password"
                    autoComplete="new-password"
                    minLength={8}
                    value={password}
                    onChange={(event) => setPassword(event.target.value)}
                    required
                  />
                  <Input
                    label={t("Confirme a nova senha")}
                    type="password"
                    autoComplete="new-password"
                    minLength={8}
                    value={confirmation}
                    onChange={(event) => setConfirmation(event.target.value)}
                    required
                  />
                  {errorMessage && <FormAlert variant="error">{errorMessage}</FormAlert>}
                  <Button type="submit" className="w-full" isLoading={resetPassword.isPending}>{t("Redefinir senha")}</Button>
                </form>
                <Link to="/login" className="block text-center text-sm text-slate-500 hover:underline">{t("Voltar ao login")}</Link>
              </>
            )}
          </CardContent>
        </Card>
      </div>
    </div>
  );
}
