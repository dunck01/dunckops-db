import { useState } from 'react';
import { useServerAccessRecovery } from '../hooks/useServerAccessRecovery';
import { getApiErrorMessage } from '../lib/apiError';
import { t } from '../lib/i18n';
import { useToast } from '../contexts/ToastContext';
import { Input } from './ui/Input';
import { Button } from './ui/Button';
import { Textarea } from './ui/Textarea';

export function ServerAccessRecoveryPanel({ serverId }: { serverId?: string }) {
  const command = useServerAccessRecovery();
  const toast = useToast();
  const [phrase, setPhrase] = useState('');
  const [file, setFile] = useState<File | undefined>();
  const [consent, setConsent] = useState(false);
  const [preview, setPreview] = useState<{ serverId: string; records: number } | null>(null);
  const [result, setResult] = useState<string | null>(null);
  const [rootKey, setRootKey] = useState('');
  const [rootPassword, setRootPassword] = useState('');
  const run = (action: 'export' | 'preview' | 'restore' | 'rewrap') => {
    if (!consent || command.isPending || action !== 'rewrap' && phrase.length < 20 || (action === 'preview' || action === 'restore') && !file || rootKey && rootPassword) return;
    const input = { action, serverId, passphrase: action === 'rewrap' ? undefined : phrase, file: action === 'export' ? undefined : file,
      rootPrivateKey: action === 'restore' && rootKey ? rootKey : undefined, rootPassword: action === 'restore' && rootPassword ? rootPassword : undefined };
    setRootKey(''); setRootPassword('');
    setConsent(false); if (action !== 'preview') setPhrase('');
    command.mutate(input, {
      onSuccess: data => {
        if (action === 'export') {
          const url = URL.createObjectURL(data as Blob); const link = document.createElement('a');
          link.href = url; link.download = `dunckops-ssh-${serverId}.recovery`; link.click(); URL.revokeObjectURL(url);
          setResult(t('Pacote criptografado exportado. Guarde a senha separadamente; ele não é backup dos bancos.'));
        } else if (action === 'preview') { setPreview(data); setResult(t('Pacote íntegro e da mesma empresa. A restauração ainda não foi enviada.')); }
        else { setPreview(null); setFile(undefined); setResult(action === 'rewrap'
          ? t('Credenciais recriptografadas com a chave ativa. Preserve as chaves anteriores até verificar todas as cópias e serviços.')
          : t('Acesso restaurado com identidade conferida. Bancos, volumes e catálogo de backups não foram importados por este pacote.')); }
      },
      onError: error => { setPhrase(''); setPreview(null); toast.error(t('Recuperação não confirmada'), getApiErrorMessage(error)); },
      onSettled: () => command.reset(),
    });
  };
  return <details className="space-y-3 rounded-lg border border-slate-700 p-4">
    <summary className="cursor-pointer font-medium">{serverId ? t('Recuperação criptografada do acesso deste servidor') : t('Recuperação criptografada do acesso e rotação da chave do painel')}</summary>
    <p className="text-sm text-slate-300">{t('Somente o proprietário da empresa pode exportar, restaurar ou recriptografar. O pacote contém acesso SSH/agente protegido por senha, nunca root temporário ou dados dos bancos. Restauração não sobrescreve servidor existente e exige identidade e parada nativa comprovadas.')}</p>
    <Input type="password" label={t('Senha do pacote de recuperação (mínimo 20 caracteres)')} value={phrase} autoComplete="new-password" disabled={command.isPending}
      onChange={e => { setPhrase(e.target.value); setPreview(null); setConsent(false); }} />
    {!serverId && <Input type="file" accept=".recovery,application/octet-stream" label={t('Pacote criptografado de acesso')} disabled={command.isPending}
      onChange={e => { setFile(e.target.files?.[0]); setPreview(null); setConsent(false); }} />}
    {!serverId && <details className="space-y-2 text-sm">
      <summary className="cursor-pointer">{t('Recuperar autorização SSH ausente com root temporário')}</summary>
      <p>{t('Opcional: use somente se a chave do pacote deixou de estar autorizada. Será reposta apenas a chave pública de serviço correspondente, preservando as outras linhas. Não cria usuário, não aceita outro fingerprint e não armazena root. Desative o painel anterior antes da transferência.')}</p>
      <Textarea maskable label={t('Chave privada root temporária para recuperação')} value={rootKey} autoComplete="off" disabled={command.isPending} onChange={e => { setRootKey(e.target.value); setConsent(false); }} />
      <Input type="password" label={t('Senha root existente para recuperação')} value={rootPassword} autoComplete="off" disabled={command.isPending} onChange={e => { setRootPassword(e.target.value); setConsent(false); }} />
      <p>{t('Informe somente senha ou chave, nunca ambas.')}</p>
    </details>}
    {preview && <p className="text-sm">{t('Servidor conferido:')} {preview.serverId} · {t('Registros:')} {preview.records}</p>}
    <label className="flex items-start gap-2 text-sm"><input type="checkbox" checked={consent} disabled={command.isPending} onChange={e => setConsent(e.target.checked)} />
      {t('Autorizo a operação selecionada. Para recriptografar, confirmei a chave ativa e o keyring em todos os serviços; manterei as chaves antigas. Para restaurar, autorizei a transferência de controle sem apagar dados ou evidências.')}
    </label>
    <div className="flex flex-wrap gap-2">
      {serverId ? <Button disabled={!consent || phrase.length < 20 || command.isPending} onClick={() => run('export')}>{t('Exportar acesso criptografado')}</Button>
        : <>
          <Button variant="secondary" disabled={!consent || phrase.length < 20 || !file || command.isPending} onClick={() => run('preview')}>{t('Conferir pacote de recuperação')}</Button>
          <Button disabled={!consent || !preview || phrase.length < 20 || !file || command.isPending} onClick={() => run('restore')}>{t('Restaurar acesso conferido')}</Button>
        </>}
      <Button variant="secondary" disabled={!consent || command.isPending} onClick={() => run('rewrap')}>{t('Recriptografar credenciais com a chave ativa')}</Button>
    </div>
    {result && <p role="status" className="text-sm">{result}</p>}
  </details>;
}
