import { t } from '../../lib/i18n';
import { useState, useEffect } from 'react';
import type { FormEvent } from 'react';
import { ShieldCheck, Loader2 } from 'lucide-react';
import { Button } from '../ui/Button';
import { Input } from '../ui/Input';
import { FormAlert } from '../ui/FormAlert';
import { useMfaSetup, useMfaVerify } from '../../hooks/useAuth';
import { QRCodeSVG } from 'qrcode.react';
import { getApiErrorMessage } from '../../lib/apiError';
import { useApiErrorToast } from '../../hooks/useApiErrorToast';

interface MfaVerificationProps {
  mfaToken: string;
  isMfaConfigured: boolean;
}

export function MfaVerification({ mfaToken, isMfaConfigured }: MfaVerificationProps) {
  const [code, setCode] = useState('');
  const [qrCodeUri, setQrCodeUri] = useState<string | null>(null);
  const [setupSecret, setSetupSecret] = useState<string | null>(null);
  
  const setupMfa = useMfaSetup();
  const verifyMfa = useMfaVerify();
  const showApiError = useApiErrorToast(t("Não foi possível verificar MFA"));

  useEffect(() => {
    if (!isMfaConfigured) {
      setupMfa.mutate(mfaToken, {
        onSuccess: (data: { qrCodeUri: string; secretKey: string }) => {
          setQrCodeUri(data.qrCodeUri);
          setSetupSecret(data.secretKey);
        }
      });
    }
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [isMfaConfigured, mfaToken]);

  const handleSubmit = (event: FormEvent) => {
    event.preventDefault();
    if (code.length < 6) return;
    
    verifyMfa.mutate(
      { mfaToken, code },
      {
        onError: (error) => showApiError(error, t("Código inválido ou expirado. Tente novamente."))
      }
    );
  };

  const isSetupLoading = !isMfaConfigured && setupMfa.isPending;

  return (
    <div className="space-y-6">
      <div className="text-center">
        <div className="mx-auto mb-4 flex h-14 w-14 items-center justify-center rounded-2xl bg-primary-500/10 text-primary-400 ring-1 ring-primary-500/20">
          <ShieldCheck className="h-7 w-7" />
        </div>
        <h2 className="text-2xl font-bold text-white">
          {isMfaConfigured ? t("Verificação em Duas Etapas") : t("Configurar Autenticador")}
        </h2>
        <p className="mt-2 text-sm text-slate-300">
          {isMfaConfigured
            ? t("Insira o código de 6 dígitos gerado pelo seu aplicativo autenticador.")
            : t("Escaneie o QR Code abaixo com seu aplicativo (Google Authenticator, Authy, etc).")}
        </p>
      </div>

      {!isMfaConfigured && (
        <div className="flex flex-col items-center justify-center rounded-xl bg-white/5 p-6 ring-1 ring-white/10">
          {isSetupLoading ? (
            <Loader2 className="h-10 w-10 animate-spin text-slate-400" />
          ) : qrCodeUri ? (
            <div className="space-y-4 text-center">
              <div className="rounded-lg bg-white p-3 shadow-lg">
                <QRCodeSVG value={qrCodeUri} size={160} level="M" />
              </div>
              <div>
                <p className="text-xs text-slate-400 uppercase tracking-wider font-semibold">{t("Chave de Configuração Manual")}</p>
                <code className="mt-1 block rounded bg-slate-900 px-2 py-1 text-sm font-mono text-primary-300 select-all">
                  {setupSecret}
                </code>
              </div>
            </div>
          ) : (
            <FormAlert variant="error">{t("Falha ao carregar configuração MFA.")}</FormAlert>
          )}
        </div>
      )}

      <form onSubmit={handleSubmit} className="space-y-4">
        <Input
          label={t("Código de Autenticação")}
          type="text"
          inputMode="numeric"
          autoComplete="one-time-code"
          pattern="[0-9]*"
          maxLength={6}
          placeholder="000000"
          value={code}
          onChange={(event: React.ChangeEvent<HTMLInputElement>) => setCode(event.target.value)}
          required
          className="text-center text-xl tracking-[0.5em]"
        />
        
        {verifyMfa.isError && (
          <FormAlert variant="error">
            {getApiErrorMessage(verifyMfa.error, t("Código inválido ou expirado. Tente novamente."))}
          </FormAlert>
        )}

        <Button 
          type="submit" 
          className="w-full" 
          isLoading={verifyMfa.isPending}
          disabled={code.length < 6 || isSetupLoading}
        >
          {isMfaConfigured ? t("Verificar Código") : t("Concluir Configuração")}
        </Button>
      </form>
    </div>
  );
}
