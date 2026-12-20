import { useState } from 'react';
import { Check, Copy, Globe, Lock } from 'lucide-react';
import { t } from '../lib/i18n';
import { copyToClipboard } from '../lib/utils';
import { getApiErrorMessage } from '../lib/apiError';
import { useToast } from '../contexts/ToastContext';
import { useRevealDatabaseConnectionString, useUpdateDatabasePublicAccess } from '../hooks/useDatabases';
import { Button } from './ui/Button';
import { Card, CardContent, CardHeader, CardTitle } from './ui/Card';
import { Input } from './ui/Input';
import { Textarea } from './ui/Textarea';
import { useConfirmDialog } from './ui/ConfirmDialog';

interface Props {
  db: {
    id: string;
    name: string;
    engine: string;
    publicAccessEnabled?: boolean;
    publicPort?: number | null;
    publicAllowedSources?: string | null;
  };
  canManage: boolean;
}

// Internet access for one managed database: the agent opens a port on the server and forwards it to the database, which
// keeps listening only on the server itself. Shown with the address the panel is opened by (the server's address).
export function DatabasePublicAccessPanel({ db, canManage }: Props) {
  const update = useUpdateDatabasePublicAccess();
  const reveal = useRevealDatabaseConnectionString();
  const { success, error: toastError } = useToast();
  const { confirm, dialog } = useConfirmDialog();
  const enabled = !!db.publicAccessEnabled && !!db.publicPort;
  // The parent remounts this panel (key) when the saved port or list changes, so the fields start from the saved values.
  const [port, setPort] = useState(db.publicPort ? String(db.publicPort) : '');
  const [allowed, setAllowed] = useState((db.publicAllowedSources ?? '').split(',').filter(Boolean).join('\n'));
  const [copied, setCopied] = useState<'address' | 'url' | null>(null);
  const host = typeof window === 'undefined' ? '' : window.location.hostname;
  const address = enabled ? `${host.includes(':') ? `[${host}]` : host}:${db.publicPort}` : '';

  if (db.engine === 'cassandra') return null;

  const markCopied = (what: 'address' | 'url') => {
    setCopied(what);
    setTimeout(() => setCopied(null), 2000);
  };

  const apply = async (turnOn: boolean) => {
    if (turnOn && !enabled) {
      const ok = await confirm({
        title: t('Abrir "{{v0}}" para a internet?', { v0: db.name }),
        description: t('Qualquer pessoa que souber o endereço poderá tentar conectar. A senha do banco continua obrigatória; se puder, limite os IPs permitidos. O banco não é reiniciado.'),
        confirmLabel: t('Abrir acesso'),
        variant: 'warning',
      });
      if (!ok) return;
    }
    const parsedPort = port.trim() ? Number(port.trim()) : null;
    if (turnOn && parsedPort !== null && (!Number.isInteger(parsedPort) || parsedPort < 1024 || parsedPort > 65535)) {
      toastError(t('Porta inválida'), t('Escolha uma porta entre 1024 e 65535.'));
      return;
    }
    update.mutate(
      { databaseId: db.id, enabled: turnOn, publicPort: turnOn ? parsedPort : null, allowedSources: turnOn ? allowed : null },
      {
        onSuccess: (res) => success(res.enabled
          ? t('Acesso pela internet ativo na porta {{v0}}.', { v0: res.publicPort })
          : t('Acesso pela internet desligado.')),
        onError: (err) => toastError(t('Não foi possível alterar o acesso'), getApiErrorMessage(err, t('Tente de novo em instantes.'))),
      },
    );
  };

  const copyUrl = () => reveal.mutate({ databaseId: db.id, publicHost: host }, {
    onSuccess: async (res) => {
      if (!res.usable || !res.connectionString) {
        toastError(t('URL indisponível'), res.reason || t('Não foi possível montar a URL pela internet.'));
        return;
      }
      if (await copyToClipboard(res.connectionString)) {
        markCopied('url');
        success(t('URL de conexão pela internet copiada.'));
      }
    },
    onError: (err) => toastError(t('URL indisponível'), getApiErrorMessage(err, t('Não foi possível montar a URL pela internet.'))),
  });

  return (
    <Card className={enabled ? 'border-amber-500/40 bg-amber-500/5' : undefined}>
      {dialog}
      <CardHeader>
        <CardTitle className="flex items-center gap-2">
          {enabled ? <Globe className="h-4 w-4 text-amber-300" /> : <Lock className="h-4 w-4 text-slate-400" />}
          {t('Acesso pela internet')}
        </CardTitle>
      </CardHeader>
      <CardContent className="space-y-3">
        <p className="text-sm text-slate-400">
          {enabled
            ? t('Este banco aceita conexões de fora do servidor por este endereço. Use-o nas suas aplicações e ferramentas.')
            : t('Hoje o banco só aceita conexões de dentro do servidor. Abra o acesso para receber um endereço (IP e porta) para usar em aplicações fora daqui.')}
        </p>
        {enabled && (
          <div className="flex flex-col gap-2 sm:flex-row sm:items-center rounded-lg border border-white/10 bg-slate-950/70 px-3 py-2">
            <code className="min-w-0 flex-1 break-all text-sm text-slate-100" data-testid="public-access-address">{address}</code>
            <Button type="button" variant="secondary" size="sm" onClick={async () => { if (await copyToClipboard(address)) markCopied('address'); }}>
              {copied === 'address' ? <Check className="mr-1.5 h-3.5 w-3.5 text-primary-400" /> : <Copy className="mr-1.5 h-3.5 w-3.5" />}
              {t('Copiar endereço')}
            </Button>
            {canManage && (
              <Button type="button" variant="secondary" size="sm" onClick={copyUrl} isLoading={reveal.isPending}>
                {copied === 'url' ? <Check className="mr-1.5 h-3.5 w-3.5 text-primary-400" /> : <Copy className="mr-1.5 h-3.5 w-3.5" />}
                {t('Copiar URL')}
              </Button>
            )}
          </div>
        )}
        {canManage && (
          <div className="grid gap-3 md:grid-cols-[180px_1fr]">
            <Input
              label={t('Porta pública')}
              inputMode="numeric"
              placeholder={t('Automática')}
              value={port}
              onChange={(e) => setPort(e.target.value.replace(/[^0-9]/g, ''))}
            />
            <Textarea
              label={t('IPs permitidos')}
              rows={2}
              placeholder={t('Vazio = qualquer IP. Ex.: 203.0.113.10 ou 203.0.113.0/24, um por linha')}
              value={allowed}
              onChange={(e) => setAllowed(e.target.value)}
            />
          </div>
        )}
        {canManage && (
          <div className="flex flex-wrap gap-2">
            {enabled ? (
              <>
                <Button type="button" onClick={() => apply(true)} isLoading={update.isPending}>{t('Salvar alterações')}</Button>
                <Button type="button" variant="secondary" onClick={() => apply(false)} isLoading={update.isPending}>{t('Fechar acesso')}</Button>
              </>
            ) : (
              <Button type="button" onClick={() => apply(true)} isLoading={update.isPending} data-testid="public-access-enable">
                <Globe className="mr-2 h-4 w-4" />{t('Abrir acesso pela internet')}
              </Button>
            )}
          </div>
        )}
        <p className="text-xs text-slate-500">
          {t('Se a sua VPS tiver firewall no painel do provedor (Hostinger, AWS, Oracle etc.), libere lá a porta pública. Para conectar sem abrir nada, use um túnel SSH.')}
        </p>
      </CardContent>
    </Card>
  );
}
