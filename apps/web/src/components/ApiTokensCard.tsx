import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { KeyRound } from 'lucide-react';
import { api } from '../lib/api';
import { t } from '../lib/i18n';
import { copyToClipboard, formatDate } from '../lib/utils';
import { getApiErrorMessage } from '../lib/apiError';
import { Card, CardContent, CardHeader, CardTitle } from './ui/Card';
import { Button } from './ui/Button';
import { Input } from './ui/Input';
import { Select } from './ui/Select';

interface ApiToken { id: string; name: string; prefix: string; role: string; status: 'active' | 'revoked' | 'expired'; createdAt: string; lastUsedAt?: string | null; expiresAt?: string | null }

// API tokens for automation and CI: "Authorization: Bearer dko_...". The secret is shown only once.
export function ApiTokensCard() {
  const qc = useQueryClient();
  const { data } = useQuery({ queryKey: ['api-keys'], queryFn: async () => (await api.get<ApiToken[]>('/api-keys/')).data });
  const [name, setName] = useState('');
  const [role, setRole] = useState('user');
  const [days, setDays] = useState('90');
  const [created, setCreated] = useState<string | null>(null);
  const [error, setError] = useState('');
  const create = useMutation({
    mutationFn: async () => (await api.post<{ token: string }>('/api-keys/', { name, role, expiresInDays: days ? Number(days) : null })).data,
    onSuccess: (result) => { setCreated(result.token); setName(''); setError(''); qc.invalidateQueries({ queryKey: ['api-keys'] }); },
    onError: (e) => setError(getApiErrorMessage(e)),
  });
  const revoke = useMutation({
    mutationFn: async (id: string) => api.post(`/api-keys/${id}/revoke`),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['api-keys'] }),
    onError: (e) => setError(getApiErrorMessage(e)),
  });
  const statusLabel = (s: ApiToken['status']) => s === 'active' ? t('Ativo') : s === 'expired' ? t('Expirado') : t('Revogado');
  const roleLabel = (r: string) => r === 'owner' ? t('Proprietário') : r === 'admin' ? t('Admin') : t('Usuário');

  return (
    <Card>
      <CardHeader><CardTitle className="flex items-center gap-2"><KeyRound className="h-4 w-4" />{t('Tokens de API')}</CardTitle></CardHeader>
      <CardContent className="space-y-4">
        <p className="text-sm text-slate-400">{t('Para automação e CI: envie o cabeçalho Authorization: Bearer <token>. O token age como você, limitado ao papel escolhido, e não pode criar outros tokens.')}</p>
        <div className="grid gap-3 md:grid-cols-4">
          <Input label={t('Nome')} value={name} onChange={e => setName(e.target.value)} showOptionalLabel={false} />
          <Select label={t('Papel')} value={role} onChange={e => setRole(e.target.value)} showOptionalLabel={false}
            options={[{ value: 'user', label: t('Usuário') }, { value: 'admin', label: t('Admin') }, { value: 'owner', label: t('Proprietário') }]} />
          <Input type="number" min={1} max={3650} label={t('Validade (dias)')} value={days} onChange={e => setDays(e.target.value)}
            tooltip={t('Deixe vazio para não expirar.')} />
          <div className="flex items-end"><Button onClick={() => create.mutate()} isLoading={create.isPending} disabled={!name.trim()}>{t('Criar token')}</Button></div>
        </div>
        {created && (
          <div className="space-y-2 rounded-lg border border-amber-400/40 bg-amber-500/10 p-3 text-sm">
            <p className="text-amber-200">{t('Copie agora: este token não será mostrado de novo.')}</p>
            <code className="block break-all text-slate-100">{created}</code>
            <div className="flex gap-2">
              <Button variant="secondary" onClick={() => copyToClipboard(created)}>{t('Copiar')}</Button>
              <Button variant="ghost" onClick={() => setCreated(null)}>{t('Fechar')}</Button>
            </div>
          </div>
        )}
        {error && <p className="text-sm text-rose-300">{error}</p>}
        <div className="space-y-2">
          {!data?.length && <p className="text-sm text-slate-500">{t('Nenhum token criado.')}</p>}
          {data?.map(key => (
            <div key={key.id} className="flex flex-wrap items-center gap-3 rounded-lg border border-white/10 p-2 text-sm">
              <span className="font-medium text-slate-100">{key.name}</span>
              <code className="text-slate-400">{key.prefix}…</code>
              <span>{roleLabel(key.role)}</span>
              <span className={key.status === 'active' ? 'text-emerald-300' : 'text-slate-500'}>{statusLabel(key.status)}</span>
              <span className="text-slate-400">{key.lastUsedAt ? t('Último uso: {{v0}}', { v0: formatDate(key.lastUsedAt) }) : t('Nunca usado')}</span>
              {key.expiresAt && <span className="text-slate-400">{t('Expira em {{v0}}', { v0: formatDate(key.expiresAt) })}</span>}
              {key.status === 'active' && <Button variant="danger" onClick={() => revoke.mutate(key.id)} isLoading={revoke.isPending}>{t('Revogar')}</Button>}
            </div>
          ))}
        </div>
      </CardContent>
    </Card>
  );
}
