import { useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { DatabaseBackup } from 'lucide-react';
import { t } from '../lib/i18n';
import { formatBytes, formatDate, formatNumber } from '../lib/utils';
import { getApiErrorMessage } from '../lib/apiError';
import { useToast } from '../contexts/ToastContext';
import { useConfirmDialog } from './ui/ConfirmDialog';
import { Card, CardContent, CardHeader, CardTitle } from './ui/Card';
import { Button } from './ui/Button';
import { Input } from './ui/Input';
import { useDeleteLogicalBackup, useLogicalBackups, useRestoreLogicalBackup, useStartLogicalBackup, useVerifyLogicalBackup, type LogicalBackup } from '../hooks/useLogicalBackups';

const statusLabel = (b: LogicalBackup) => ({
  pending: t("Na fila"), running: t("Em execução"), completed: t("Concluído"), failed: t("Falhou"),
} as Record<string, string>)[b.status] ?? b.status;

// Logical dumps for external / cloud-managed databases. No PITR: the provider keeps point-in-time recovery.
export function LogicalBackupsPanel({ databaseId, canManage }: { databaseId: string; canManage: boolean }) {
  const { data } = useLogicalBackups(databaseId);
  const start = useStartLogicalBackup(databaseId);
  const verify = useVerifyLogicalBackup(databaseId);
  const remove = useDeleteLogicalBackup(databaseId);
  const restore = useRestoreLogicalBackup(databaseId);
  const { success, error: toastError } = useToast();
  const { confirm, dialog } = useConfirmDialog();
  const navigate = useNavigate();
  const [restoring, setRestoring] = useState<string | null>(null);
  const [name, setName] = useState('');
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');

  if (!data?.supported) return null;
  const busy = data.items.some(b => b.status === 'pending' || b.status === 'running');

  return (
    <Card>
      {dialog}
      <CardHeader>
        <CardTitle className="flex items-center gap-2"><DatabaseBackup className="h-5 w-5" />{t("Backup lógico (banco externo)")}</CardTitle>
      </CardHeader>
      <CardContent className="space-y-4">
        <p className="text-sm text-slate-400">{t("Dump nativo do banco, criptografado e enviado ao storage do projeto na agenda da política de backup. Uma vez por semana o backup mais novo é restaurado num banco descartável para provar que funciona. Este backup não oferece PITR: a recuperação para um instante continua com o provedor (RDS, Cloud SQL, Atlas...).")}</p>
        {canManage && (
          <Button disabled={busy} isLoading={start.isPending} onClick={() => start.mutate(undefined, {
            onSuccess: () => success(t("Backup lógico iniciado")),
            onError: (err) => toastError(t("Não foi possível iniciar o backup"), getApiErrorMessage(err)),
          })}>{t("Fazer backup agora")}</Button>
        )}
        {data.items.length === 0 ? (
          <p className="text-sm text-slate-500">{t("Nenhum backup lógico ainda.")}</p>
        ) : (
          <ul className="space-y-2">
            {data.items.map(b => (
              <li key={b.id} className="rounded-xl border border-white/10 bg-slate-950/40 p-3 text-sm">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <div className="space-y-1">
                    <div className="flex items-center gap-2">
                      <span className={`rounded-full px-2 py-0.5 text-xs font-semibold ${b.status === 'completed' ? 'bg-emerald-500/15 text-emerald-300' : b.status === 'failed' ? 'bg-red-500/15 text-red-300' : 'bg-amber-500/15 text-amber-300'}`}>{statusLabel(b)}</span>
                      <span className="text-slate-300">{formatDate(b.completedAt ?? b.createdAt)}</span>
                      <span className="text-xs text-slate-500">{b.trigger === 'scheduled' ? t("agendado") : t("manual")}</span>
                    </div>
                    {b.status === 'completed' && (
                      <p className="text-xs text-slate-400">
                        {formatBytes(b.sizeBytes ?? 0)} · {t("{{v0}} tabelas/coleções, {{v1}} linhas/documentos", { v0: formatNumber(b.tableCount ?? 0), v1: formatNumber(b.rowCount ?? 0) })}
                        {b.serverVersion ? ` · ${b.serverVersion}` : ''}
                      </p>
                    )}
                    {b.error && <p role="alert" className="text-xs text-red-300">{b.error}</p>}
                    {b.verificationStatus !== 'not_verified' && (
                      <p className={`text-xs ${b.verificationStatus === 'verified' ? 'text-emerald-300' : 'text-red-300'}`}>
                        {b.verificationStatus === 'verified' ? t("Verificado") : t("Verificação falhou")}{b.verifiedAt ? ` · ${formatDate(b.verifiedAt)}` : ''}{b.verificationMessage ? ` · ${b.verificationMessage}` : ''}
                      </p>
                    )}
                  </div>
                  {canManage && b.status === 'completed' && (
                    <div className="flex flex-wrap gap-2">
                      <Button variant="secondary" isLoading={verify.isPending && verify.variables === b.id} onClick={() => verify.mutate(b.id, {
                        onSuccess: () => success(t("Verificação iniciada"), t("O dump é restaurado num banco descartável.")),
                        onError: (err) => toastError(t("Não foi possível verificar"), getApiErrorMessage(err)),
                      })}>{t("Verificar agora")}</Button>
                      <Button variant="secondary" onClick={() => { setRestoring(b.id); setName(''); setUsername(''); setPassword(''); }}>{t("Restaurar em banco novo")}</Button>
                      <Button variant="ghost" aria-label={t("Excluir backup")} onClick={async () => {
                        if (!await confirm({ title: t("Excluir backup lógico?"), description: t("O arquivo é apagado do storage. Esta ação não pode ser desfeita."), variant: 'danger' })) return;
                        remove.mutate(b.id, { onError: (err) => toastError(t("Não foi possível excluir"), getApiErrorMessage(err)) });
                      }}>{t("Excluir")}</Button>
                    </div>
                  )}
                </div>
                {restoring === b.id && (
                  <form className="mt-3 grid gap-3 md:grid-cols-3" onSubmit={(e) => {
                    e.preventDefault();
                    restore.mutate({ backupId: b.id, name: name.trim(), username: username.trim(), password }, {
                      onSuccess: (result) => { setPassword(''); setRestoring(null); success(t("Restauração iniciada"), t("Um banco novo gerenciado é criado e recebe o dump.")); if (result && 'jobId' in (result as object)) navigate(`/jobs/${(result as { jobId: string }).jobId}`); },
                      onError: (err) => toastError(t("Não foi possível restaurar"), getApiErrorMessage(err)),
                    });
                  }}>
                    <Input label={t("Nome do banco novo")} value={name} onChange={(e) => setName(e.target.value)} required />
                    <Input label={t("Usuário do banco novo")} value={username} onChange={(e) => setUsername(e.target.value)} required />
                    <Input label={t("Senha do banco novo")} type="password" autoComplete="new-password" value={password} onChange={(e) => setPassword(e.target.value)} required />
                    <div className="flex gap-2 md:col-span-3">
                      <Button type="submit" isLoading={restore.isPending}>{t("Restaurar")}</Button>
                      <Button type="button" variant="secondary" onClick={() => { setRestoring(null); setPassword(''); }}>{t("Cancelar")}</Button>
                    </div>
                  </form>
                )}
              </li>
            ))}
          </ul>
        )}
      </CardContent>
    </Card>
  );
}
