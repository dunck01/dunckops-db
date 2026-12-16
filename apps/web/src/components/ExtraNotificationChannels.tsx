import { Mail, Webhook } from 'lucide-react';
import type { ReactNode } from 'react';
import { t } from '../lib/i18n';
import { cn } from '../lib/utils';
import { Input } from './ui/Input';

export interface EmailChannel { enabled: boolean; host?: string | null; port?: number | null; username?: string | null; password?: string | null; from?: string | null; to?: string | null; useTls: boolean }
export interface WebhookChannel { enabled: boolean; url?: string | null; secret?: string | null }
export const emptyEmail: EmailChannel = { enabled: false, host: '', port: 587, username: '', password: '', from: '', to: '', useTls: true };
export const emptyWebhook: WebhookChannel = { enabled: false, url: '', secret: '' };

// E-mail (SMTP) and generic webhook channels, styled like the other alert channels on the settings page.
export function ExtraNotificationChannels({ email, webhook, mattermost, onMattermost, onEmail, onWebhook, onTest, testing, disabled }: {
  email: EmailChannel; webhook: WebhookChannel; onEmail: (v: EmailChannel) => void; onWebhook: (v: WebhookChannel) => void;
  mattermost: WebhookChannel; onMattermost: (v: WebhookChannel) => void;
  onTest: (channel: 'email' | 'webhook' | 'mattermost') => void; testing: boolean; disabled: boolean;
}) {
  // The server reuses the saved SMTP password only for the same host and user: clear the mask so the field asks for it again.
  const editServer = (change: Partial<EmailChannel>) => onEmail({ ...email, ...change, password: email.password === '********' ? '' : email.password });
  return <>
    <ChannelBox icon={<Mail className="h-4 w-4 text-sky-400" />} title={t('E-mail (SMTP)')} enabled={email.enabled}
      onToggle={v => onEmail({ ...email, enabled: v })} onTest={() => onTest('email')} testing={testing} disabled={disabled}>
      <div className="grid gap-3 md:grid-cols-2">
        <Input required label={t('Servidor SMTP')} placeholder="smtp.exemplo.com" value={email.host ?? ''} onChange={e => editServer({ host: e.target.value })} disabled={disabled} />
        <Input type="number" label={t('Porta')} value={email.port ?? ''} onChange={e => onEmail({ ...email, port: e.target.value ? Number(e.target.value) : null })} disabled={disabled} />
        <Input label={t('Usuário')} value={email.username ?? ''} onChange={e => editServer({ username: e.target.value })} disabled={disabled} />
        <Input type="password" label={t('Senha')} value={email.password ?? ''} onChange={e => onEmail({ ...email, password: e.target.value })} disabled={disabled}
          tooltip={t('Ao trocar o servidor ou o usuário, digite a senha de novo.')} />
        <Input required type="email" label={t('Remetente')} placeholder="alertas@exemplo.com" value={email.from ?? ''} onChange={e => onEmail({ ...email, from: e.target.value })} disabled={disabled} />
        <Input required label={t('Destinatários (separados por vírgula)')} value={email.to ?? ''} onChange={e => onEmail({ ...email, to: e.target.value })} disabled={disabled} />
      </div>
      <label className="flex items-center gap-2 text-xs text-slate-300">
        <input type="checkbox" checked={email.useTls} onChange={e => onEmail({ ...email, useTls: e.target.checked })} disabled={disabled} />
        {t('Usar TLS (STARTTLS)')}
      </label>
    </ChannelBox>
    <ChannelBox icon={<Webhook className="h-4 w-4 text-emerald-400" />} title={t('Webhook genérico')} enabled={webhook.enabled}
      onToggle={v => onWebhook({ ...webhook, enabled: v })} onTest={() => onTest('webhook')} testing={testing} disabled={disabled}>
      <Input required label={t('URL do webhook')} placeholder="https://..." value={webhook.url ?? ''} onChange={e => onWebhook({ ...webhook, url: e.target.value })} disabled={disabled} />
      <Input type="password" label={t('Segredo de assinatura')} value={webhook.secret ?? ''} onChange={e => onWebhook({ ...webhook, secret: e.target.value })} disabled={disabled}
        tooltip={t('Com segredo, cada envio leva o cabeçalho X-DunckOps-Signature: sha256=<HMAC-SHA256 do corpo>.')} />
      <p className="text-xs text-slate-400">{t('Envia um POST JSON com o alerta (evento, severidade, tipo, mensagem e recurso).')}</p>
    </ChannelBox>
    <ChannelBox icon={<Webhook className="h-4 w-4 text-sky-400" />} title="Mattermost" enabled={mattermost.enabled}
      onToggle={enabled => onMattermost({ ...mattermost, enabled })} onTest={() => onTest('mattermost')} testing={testing} disabled={disabled}>
      <Input required type="password" label={t('URL do webhook')} value={mattermost.url ?? ''} onChange={e => onMattermost({ ...mattermost, url: e.target.value })} disabled={disabled} />
    </ChannelBox>
  </>;
}

function ChannelBox({ icon, title, enabled, onToggle, onTest, testing, disabled, children }: {
  icon: ReactNode; title: string; enabled: boolean; onToggle: (v: boolean) => void; onTest: () => void; testing: boolean; disabled: boolean; children: ReactNode;
}) {
  return (
    <div className={cn('rounded-xl border p-4 transition-all', enabled ? 'border-primary-500/30 bg-primary-500/[0.02]' : 'border-white/5 bg-transparent opacity-60')}>
      <div className="mb-3 flex items-center justify-between">
        <div className="flex items-center gap-2">{icon}<span className="text-xs font-semibold text-slate-200">{title}</span></div>
        <div className="flex items-center gap-3">
          {enabled && (
            <button type="button" className="text-[10px] font-bold uppercase tracking-wider text-indigo-400 transition-colors hover:text-indigo-300 disabled:opacity-50"
              disabled={testing || disabled} onClick={onTest}>{testing ? t('Enviando...') : t('Enviar Teste')}</button>
          )}
          <label className="relative inline-flex cursor-pointer items-center">
            <input type="checkbox" className="peer sr-only" aria-label={title} checked={enabled} onChange={e => onToggle(e.target.checked)} disabled={disabled} />
            <div className="peer h-5 w-9 rounded-full bg-slate-800 after:absolute after:left-[2px] after:top-[2px] after:h-4 after:w-4 after:rounded-full after:border after:border-slate-300 after:bg-slate-300 after:transition-all after:content-[''] peer-checked:bg-primary-600 peer-checked:after:translate-x-full peer-checked:after:border-white"></div>
          </label>
        </div>
      </div>
      {enabled && <div className="mt-4 space-y-3 border-t border-white/5 pt-3">{children}</div>}
    </div>
  );
}
