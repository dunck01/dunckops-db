import { t } from '../lib/i18n';
import { sshProbeMessage } from '../lib/sshProbe';
import { useRef, useState } from 'react';
import { useServers, useCreateServer, useDeleteServer, useTestServerConnection, useProbeServerHostKey, useReconcileServerBootstrap, useResumeServerBootstrap, useRecoverServerBootstrap } from '../hooks/useServers';
import { ServerAgentPanel } from '../components/ServerAgentPanel';
import { ServerAccessRecoveryPanel } from '../components/ServerAccessRecoveryPanel';
import type { BootstrapRecoveryOutcome } from '../hooks/useServers';
import { Card, CardContent, CardHeader, CardTitle } from '../components/ui/Card';
import { Button } from '../components/ui/Button';
import { Input } from '../components/ui/Input';
import { Textarea } from '../components/ui/Textarea';
import { StatusBadge } from '../components/ui/StatusBadge';
import { Pagination } from '../components/ui/Pagination';
import { useConfirmDialog } from '../components/ui/ConfirmDialog';
import { Plus, Trash2, RefreshCw, Terminal } from 'lucide-react';
import { formatDate } from '../lib/utils';
import { usePermissions } from '../hooks/usePermissions';
import { useToast } from '../contexts/ToastContext';
import { getApiErrorMessage } from '../lib/apiError';
import type { Server } from '@dunckops/contracts';

function createOperationId(): string {
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  bytes[6] = (bytes[6] & 0x0f) | 0x40;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const value = Array.from(bytes, b => b.toString(16).padStart(2, '0')).join('');
  return `${value.slice(0, 8)}-${value.slice(8, 12)}-${value.slice(12, 16)}-${value.slice(16, 20)}-${value.slice(20)}`;
}

function bootstrapNotice(state: Server['bootstrapState']): string {
  if (state === 'reserved') return t('Reserva disponível para retomada. Não cadastre o servidor novamente.');
  if (state === 'executing' || state === 'verifying') return t('Cadastro em andamento ou aguardando reconciliação. Não repita a operação.');
  return t('O resultado do cadastro é desconhecido ou precisa de reconciliação. Não repita a operação.');
}

function recoveryNotice(outcome: BootstrapRecoveryOutcome): string {
  switch (outcome) {
    case 'never_started_clean':
    case 'stopped_clean':
    case 'rebooted_clean':
      return t('Tentativa anterior isolada e recursos necessários livres. Use Retomar cadastro para iniciar outra tentativa manualmente.');
    case 'busy':
      return t('A preparação anterior ou outra verificação ainda pode estar em andamento. Aguarde e não repita o cadastro.');
    case 'interrupted_unknown':
      return t('Não há prova de que a execução anterior terminou. Preserve os recursos e consulte o procedimento antes de avaliar um reinício autorizado da VPS.');
    case 'resources_remain':
      return t('Existem conta, grupo ou diretório de serviço. Nenhum recurso foi removido ou assumido; verifique sua origem antes de qualquer alteração.');
    case 'ownership_conflict':
      return t('A propriedade dos recursos de controle não foi comprovada. Nenhum recurso existente foi alterado ou assumido.');
    case 'not_root':
      return t('A recuperação exige conexão SSH como root na VPS. A credencial temporária não é armazenada.');
    case 'legacy_unverifiable':
      return t('Esta tentativa não possui o protocolo necessário para comprovar seu término. Preserve os recursos e consulte o procedimento de recuperação.');
    case 'state_changed':
      return t('O estado do cadastro mudou. Atualize a lista antes de prosseguir.');
    default:
      return t('Não foi possível verificar a tentativa com segurança. Confira conexão, fingerprint e pré-requisitos; esta ação não liberou o cadastro.');
  }
}

export function ServersPage() {
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const { data: serversData, isLoading, isError, isFetching, refetch } = useServers(page, pageSize);
  const createServer = useCreateServer();
  const deleteServer = useDeleteServer();
  const testConnection = useTestServerConnection();
  const probeHostKey = useProbeServerHostKey();
  const reconcileBootstrap = useReconcileServerBootstrap();
  const resumeBootstrap = useResumeServerBootstrap();
  const recoverBootstrap = useRecoverServerBootstrap();
  const { confirm, dialog: confirmDialog } = useConfirmDialog();
  const { success, warning, error: toastError } = useToast();
  const { can } = usePermissions();
  const canManageServers = can('manage_settings');
  const [showForm, setShowForm] = useState(false);
  const [fingerprint, setFingerprint] = useState('');
  const [fingerprintConfirmed, setFingerprintConfirmed] = useState(false);
  const [probeMessage, setProbeMessage] = useState('');
  const probeSequence = useRef(0);
  const operationId = useRef<string | null>(null);
  const [resumingServer, setResumingServer] = useState<Server | null>(null);
  const [resumeForm, setResumeForm] = useState({ sshUser: 'root', sshKey: '', sshPassword: '' });
  const [recoveringServer, setRecoveringServer] = useState<Server | null>(null);
  const [agentServer, setAgentServer] = useState<Server | null>(null);
  const [recoverForm, setRecoverForm] = useState({ sshUser: 'root', sshKey: '', sshPassword: '' });
  const [recoveryConfirmed, setRecoveryConfirmed] = useState(false);
  const [form, setForm] = useState({
    name: '',
    host: '',
    sshPort: 22,
    sshUser: 'root',
    sshKey: '',
    sshPassword: '',
  });

  const resetFingerprint = () => {
    probeSequence.current += 1;
    setFingerprint('');
    setFingerprintConfirmed(false);
    setProbeMessage('');
  };

  const clearCreateCredentials = () => setForm(current => ({ ...current, sshKey: '', sshPassword: '' }));
  const clearResumeCredentials = () => setResumeForm(current => ({ ...current, sshKey: '', sshPassword: '' }));

  const handleProbe = () => {
    const sequence = ++probeSequence.current;
    setFingerprint('');
    setFingerprintConfirmed(false);
    setProbeMessage('');
    probeHostKey.mutate({ host: form.host, sshPort: form.sshPort }, {
      onSuccess: (result) => {
        if (sequence !== probeSequence.current) return;
        if (result.code === 'server_probe.ok' && result.fingerprint) {
          setFingerprint(result.fingerprint);
        } else {
          setProbeMessage(sshProbeMessage(result.code));
        }
      },
      onError: () => {
        if (sequence === probeSequence.current)
          setProbeMessage(t('Não foi possível consultar a chave SSH. Verifique endereço, porta e conectividade.'));
      },
    });
  };

  const handleSubmit = (e: React.FormEvent) => {
    e.preventDefault();
    if (!fingerprintConfirmed || !/^SHA256:[A-Za-z0-9+/]{43}$/.test(fingerprint)) return;
    operationId.current ??= createOperationId();
    createServer.mutate({ ...form, expectedFingerprint: fingerprint, operationId: operationId.current }, {
      onSuccess: (result) => {
        if (result.bootstrap.state === 'reserved') {
          warning(t('Cadastro não concluído'), t('A reserva está disponível para retomada. Verifique a conexão e as credenciais antes de tentar novamente.'));
          clearCreateCredentials();
          createServer.reset();
          return;
        }
        if (result.bootstrap.state === 'completed')
          success(t("Servidor criado com sucesso!"), t('Teste a conexão para verificar o novo acesso SSH.'));
        else
          warning(t('Cadastro do servidor pendente'), bootstrapNotice(result.bootstrap.state));
        setShowForm(false);
        resetFingerprint();
        operationId.current = null;
        setForm({ name: '', host: '', sshPort: 22, sshUser: 'root', sshKey: '', sshPassword: '' });
        createServer.reset();
      },
      onError: (err: unknown) => {
        const status = (err as { response?: { status?: number } })?.response?.status;
        if (!status || status >= 500)
          warning(t('Resultado do cadastro não confirmado'), t('Confira a lista de servidores antes de tentar novamente. A operação pode ainda estar em andamento.'));
        else
          toastError(t("Erro ao criar servidor"), getApiErrorMessage(err));
        clearCreateCredentials();
        createServer.reset();
      },
    });
  };

  const handleTestServer = (server: { id: string; name: string }) => {
    testConnection.mutate(server.id, {
      onSuccess: (data: any) => {
        if (data.success) {
          success(t("Servidor conectado!"), t("Conexão SSH com \"{{v0}}\" estabelecida com sucesso.", { v0: server.name }));
        } else {
          toastError(t("Falha no teste SSH"), data.error || t("Erro desconhecido na autenticação SSH."));
        }
      },
      onError: (err: unknown) => {
        toastError(t("Erro de Rede"), getApiErrorMessage(err, t("Erro interno ao testar conexão SSH.")));
      }
    });
  };

  const handleReconcile = (server: Server) => {
    if (!server.bootstrapOperationId) return;
    reconcileBootstrap.mutate({ serverId: server.id, operationId: server.bootstrapOperationId }, {
      onSuccess: (result) => {
        if (result.confirmed)
          success(t('Cadastro confirmado'), t('A evidência de conclusão foi verificada no servidor.'));
        else
          warning(t('Conclusão não comprovada'), t('Não foi possível confirmar a conclusão. A operação pode ainda estar em andamento; nenhuma alteração foi feita no servidor.'));
      },
      onError: (err: unknown) => {
        toastError(t('Não foi possível verificar o cadastro'), getApiErrorMessage(err));
      },
    });
  };

  const handleResume = (e: React.FormEvent) => {
    e.preventDefault();
    if (!resumingServer?.bootstrapOperationId) return;
    resumeBootstrap.mutate({ serverId: resumingServer.id, operationId: resumingServer.bootstrapOperationId, ...resumeForm }, {
      onSuccess: (result) => {
        if (result.bootstrap.state === 'reserved') {
          warning(t('Cadastro não concluído'), t('A reserva está disponível para retomada. Verifique a conexão e as credenciais antes de tentar novamente.'));
          clearResumeCredentials();
          resumeBootstrap.reset();
          return;
        }
        if (result.bootstrap.state === 'completed')
          success(t('Cadastro confirmado'), t('A evidência de conclusão foi verificada no servidor.'));
        else
          warning(t('Cadastro do servidor pendente'), bootstrapNotice(result.bootstrap.state));
        setResumingServer(null);
        setResumeForm({ sshUser: 'root', sshKey: '', sshPassword: '' });
        resumeBootstrap.reset();
      },
      onError: (err: unknown) => {
        const status = (err as { response?: { status?: number } })?.response?.status;
        if (!status || status >= 500)
          warning(t('Resultado do cadastro não confirmado'), t('Confira a lista de servidores antes de tentar novamente. A operação pode ainda estar em andamento.'));
        else
          toastError(t('Não foi possível retomar o cadastro'), getApiErrorMessage(err));
        clearResumeCredentials();
        resumeBootstrap.reset();
      },
    });
  };

  const handleRecover = (e: React.FormEvent) => {
    e.preventDefault();
    if (!recoveringServer?.bootstrapOperationId || !recoveryConfirmed) return;
    recoverBootstrap.mutate({ serverId: recoveringServer.id, operationId: recoveringServer.bootstrapOperationId, ...recoverForm }, {
      onSuccess: (result) => {
        if (result.state === 'reserved' && ['never_started_clean', 'stopped_clean', 'rebooted_clean'].includes(result.outcome))
          success(t('Recuperação verificada'), recoveryNotice(result.outcome));
        else
          warning(t('Recuperação não concluída'), recoveryNotice(result.outcome));
        setRecoveringServer(null);
        setRecoveryConfirmed(false);
        setRecoverForm({ sshUser: 'root', sshKey: '', sshPassword: '' });
        recoverBootstrap.reset();
      },
      onError: (err: unknown) => {
        const status = (err as { response?: { status?: number } })?.response?.status;
        if (!status || status >= 500)
          warning(t('Resultado da recuperação não confirmado'), t('Atualize a lista e verifique novamente. O servidor pode já ter recebido o bloqueio da tentativa anterior.'));
        else
          toastError(t('Não foi possível recuperar o cadastro'), getApiErrorMessage(err));
        setRecoverForm({ sshUser: 'root', sshKey: '', sshPassword: '' });
        recoverBootstrap.reset();
      },
    });
  };

  return (
    <div className="mx-auto max-w-7xl space-y-6">
      {canManageServers && <ServerAccessRecoveryPanel />}
      <div className="flex flex-col gap-4 sm:flex-row sm:items-end sm:justify-between">
        <div>
          <p className="text-xs font-semibold uppercase tracking-[0.24em] text-primary-400">{t("Infrastructure fleet")}</p>
          <h2 className="mt-1 text-3xl font-bold text-gradient-tech">{t("Servidores")}</h2>
          <p className="mt-1 text-sm text-slate-500">{t("Gerencie os servidores remotos onde residem seus bancos de dados.")}</p>
        </div>
        {canManageServers && (
          <Button disabled={createServer.isPending || resumeBootstrap.isPending || recoverBootstrap.isPending} onClick={() => { resetFingerprint(); operationId.current = null; clearCreateCredentials(); setResumingServer(null); setResumeForm({ sshUser: 'root', sshKey: '', sshPassword: '' }); setRecoveringServer(null); setRecoveryConfirmed(false); setRecoverForm({ sshUser: 'root', sshKey: '', sshPassword: '' }); setShowForm(!showForm); }}>
            <Plus className="mr-2 h-4 w-4" />{t("Adicionar Servidor")}</Button>
        )}
      </div>

      {canManageServers && showForm && (
        <Card>
          <CardHeader>
            <CardTitle>{t("Configurar Novo Servidor")}</CardTitle>
          </CardHeader>
          <CardContent>
            <form onSubmit={handleSubmit} className="space-y-4">
              <fieldset disabled={createServer.isPending} className="space-y-4">
              <div className="grid gap-4 md:grid-cols-2">
                <Input id="server-name" label={t("Nome Amigável")} placeholder={t("Ex: Produção Hetzner")} value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} required />
                <Input id="server-host" label={t("Endereço (IP ou Host)")} placeholder="1.2.3.4" value={form.host} onChange={(e) => { resetFingerprint(); setForm({ ...form, host: e.target.value }); }} required />
              </div>
              <div className="grid gap-4 md:grid-cols-2">
                <Input id="server-ssh-port" label={t("Porta SSH")} type="number" min={1} max={65535} value={form.sshPort} onChange={(e) => { resetFingerprint(); setForm({ ...form, sshPort: parseInt(e.target.value) }); }} required />
                <Input id="server-ssh-user" label={t("Usuário SSH")} placeholder="root" value={form.sshUser} onChange={(e) => setForm({ ...form, sshUser: e.target.value })} required />
              </div>
              <p className="text-xs text-slate-400">{t("O cadastro precisa do usuário root: ele é usado para criar o usuário de serviço do DunckOps no servidor.")}</p>
              <div className="grid gap-4 md:grid-cols-2">
                <Textarea id="server-ssh-key" label={t("Chave Privada SSH")} maskable rows={3} placeholder={t("Cole a chave privada SSH")} value={form.sshKey} onChange={(e) => setForm({ ...form, sshKey: e.target.value })} />
                <Input id="server-ssh-password" label={t("Senha SSH (opcional)")} type="password" value={form.sshPassword} onChange={(e) => setForm({ ...form, sshPassword: e.target.value })} />
              </div>
              <div className="space-y-3 rounded-lg border border-amber-500/40 p-4">
                <p className="text-sm text-slate-200">{t('Confirme o fingerprint SSH por um canal confiável antes de prosseguir. A primeira leitura pela rede, sozinha, não comprova a identidade da VPS.')}</p>
                <Button type="button" variant="secondary" isLoading={probeHostKey.isPending} disabled={!form.host || !Number.isInteger(form.sshPort) || form.sshPort < 1 || form.sshPort > 65535} onClick={handleProbe}>{t('Consultar fingerprint SSH')}</Button>
                {probeMessage && <p role="status" className="text-sm text-amber-300">{probeMessage}</p>}
                <label htmlFor="server-ssh-fingerprint" className="block text-sm font-medium text-slate-200">{t('Fingerprint SSH SHA-256')}</label>
                <Input id="server-ssh-fingerprint" value={fingerprint} onChange={(e) => { probeSequence.current += 1; setFingerprint(e.target.value.trim()); setFingerprintConfirmed(false); }} placeholder="SHA256:..." required />
                <label className="flex items-start gap-2 text-sm text-slate-200">
                  <input type="checkbox" checked={fingerprintConfirmed} onChange={(e) => setFingerprintConfirmed(e.target.checked)} />
                  {t('Comparei o fingerprint com uma fonte confiável e confirmo a identidade deste servidor.')}
                </label>
                <p className="text-sm text-slate-400">{t('O cadastro cria um usuário de serviço e pode adicioná-lo a grupos existentes no servidor. Acesso ao Docker pode permitir controle administrativo do host.')}</p>
                <p className="text-sm text-slate-400">{t('O cadastro exige Linux, SSH como root, utilitários flock e sync e /var/lib em ext2, ext3, ext4, XFS ou Btrfs local e persistente.')}</p>
              </div>
              <div className="flex gap-2">
                <Button type="submit" isLoading={createServer.isPending} disabled={!fingerprintConfirmed || !/^SHA256:[A-Za-z0-9+/]{43}$/.test(fingerprint)}>{t("Salvar Servidor")}</Button>
                <Button variant="secondary" type="button" onClick={() => { resetFingerprint(); operationId.current = null; clearCreateCredentials(); setShowForm(false); }}>{t("Cancelar")}</Button>
              </div>
              </fieldset>
            </form>
          </CardContent>
        </Card>
      )}

      {canManageServers && resumingServer && (
        <Card>
          <CardHeader><CardTitle>{t('Retomar cadastro do servidor')} — {resumingServer.name}</CardTitle></CardHeader>
          <CardContent>
            <form onSubmit={handleResume} className="space-y-4">
              <fieldset disabled={resumeBootstrap.isPending} className="space-y-4">
                <p className="text-sm text-slate-300">{t('A operação reutiliza o fingerprint confirmado e a chave reservada. Informe novamente o acesso SSH temporário; ele não será armazenado.')}</p>
                <label htmlFor="resume-ssh-user" className="block text-sm font-medium text-slate-200">{t('Usuário SSH temporário')}</label>
                <Input id="resume-ssh-user" value={resumeForm.sshUser} onChange={(e) => setResumeForm({ ...resumeForm, sshUser: e.target.value })} required />
                <Textarea id="resume-ssh-key" label={t('Chave privada SSH temporária (opcional)')} maskable rows={3} value={resumeForm.sshKey} onChange={(e) => setResumeForm({ ...resumeForm, sshKey: e.target.value })} placeholder="-----BEGIN ... PRIVATE KEY-----" />
                <label htmlFor="resume-ssh-password" className="block text-sm font-medium text-slate-200">{t('Senha SSH temporária (opcional)')}</label>
                <Input id="resume-ssh-password" type="password" autoComplete="new-password" value={resumeForm.sshPassword} onChange={(e) => setResumeForm({ ...resumeForm, sshPassword: e.target.value })} />
                <div className="flex gap-2">
                  <Button type="submit" isLoading={resumeBootstrap.isPending}>{t('Retomar cadastro')}</Button>
                  <Button variant="secondary" type="button" onClick={() => { setResumingServer(null); setResumeForm({ sshUser: 'root', sshKey: '', sshPassword: '' }); }}>{t('Cancelar')}</Button>
                </div>
              </fieldset>
            </form>
          </CardContent>
        </Card>
      )}

      {canManageServers && agentServer && (
        <ServerAgentPanel key={agentServer.id} serverId={agentServer.id} serverName={agentServer.name} onClose={() => setAgentServer(null)} />
      )}

      {canManageServers && recoveringServer && (
        <Card>
          <CardHeader><CardTitle>{t('Recuperar cadastro do servidor')} — {recoveringServer.name}</CardTitle></CardHeader>
          <CardContent>
            <form onSubmit={handleRecover} className="space-y-4">
              <fieldset disabled={recoverBootstrap.isPending} className="space-y-4">
                <p className="text-sm text-slate-300">{t('Esta ação tenta bloquear permanentemente a tentativa anterior na VPS e grava registros de controle. Não remove nem assume contas, grupos ou diretórios existentes.')}</p>
                <p className="text-sm text-slate-300">{t('Somente o solicitante original pode executar esta ação. Informe acesso SSH temporário como root; o fingerprint confirmado será verificado novamente.')}</p>
                <p className="text-sm text-slate-300">{t('O painel não reinicia a VPS. Qualquer reinício completo exige avaliação e janela autorizada.')}</p>
                <p className="text-sm text-slate-300">{t('O cadastro exige Linux, SSH como root, utilitários flock e sync e /var/lib em ext2, ext3, ext4, XFS ou Btrfs local e persistente.')}</p>
                <label htmlFor="recover-ssh-user" className="block text-sm font-medium text-slate-200">{t('Usuário SSH temporário')}</label>
                <Input id="recover-ssh-user" value={recoverForm.sshUser} onChange={(e) => setRecoverForm({ ...recoverForm, sshUser: e.target.value })} required />
                <Textarea id="recover-ssh-key" label={t('Chave privada SSH temporária (opcional)')} maskable rows={3} value={recoverForm.sshKey} onChange={(e) => setRecoverForm({ ...recoverForm, sshKey: e.target.value })} placeholder="-----BEGIN ... PRIVATE KEY-----" />
                <label htmlFor="recover-ssh-password" className="block text-sm font-medium text-slate-200">{t('Senha SSH temporária (opcional)')}</label>
                <Input id="recover-ssh-password" type="password" autoComplete="new-password" value={recoverForm.sshPassword} onChange={(e) => setRecoverForm({ ...recoverForm, sshPassword: e.target.value })} />
                <label className="flex items-start gap-2 text-sm text-slate-200">
                  <input type="checkbox" required checked={recoveryConfirmed} onChange={(e) => setRecoveryConfirmed(e.target.checked)} />
                  {t('Entendo que a ação grava o bloqueio da tentativa anterior no servidor.')}
                </label>
                <div className="flex gap-2">
                  <Button type="submit" disabled={!recoveryConfirmed} isLoading={recoverBootstrap.isPending}>{t('Verificar e bloquear tentativa')}</Button>
                  <Button variant="secondary" type="button" onClick={() => { setRecoveringServer(null); setRecoveryConfirmed(false); setRecoverForm({ sshUser: 'root', sshKey: '', sshPassword: '' }); }}>{t('Cancelar')}</Button>
                </div>
              </fieldset>
            </form>
          </CardContent>
        </Card>
      )}

      {isLoading ? (
        <div className="grid gap-4 md:grid-cols-2 lg:grid-cols-3">
          {Array.from({ length: 3 }).map((_, i) => <div key={i} className="h-40 animate-pulse rounded-2xl border border-white/10 bg-white/[0.04]" />)}
        </div>
      ) : isError ? (
        <Card>
          <CardContent className="py-12 text-center">
            <p role="alert" className="font-semibold text-amber-200">{t('Não foi possível carregar os servidores. Verifique a conexão e tente novamente.')}</p>
            <Button variant="secondary" className="mt-4" isLoading={isFetching} onClick={() => void refetch()}>{t('Tentar novamente')}</Button>
          </CardContent>
        </Card>
      ) : !serversData?.items?.length ? (
        <Card>
          <CardContent className="py-12 text-center">
            <Terminal className="mx-auto h-10 w-10 text-primary-400" />
            <p className="mt-4 font-semibold text-slate-100">{t("Nenhum servidor cadastrado")}</p>
            <p className="mt-2 text-sm text-slate-500">{canManageServers ? t('Cadastre um servidor para iniciar a configuração de acesso SSH.') : t('Peça a um administrador para cadastrar um servidor.')}</p>
          </CardContent>
        </Card>
      ) : (
        <div className="space-y-4">
          <div className="grid gap-6 md:grid-cols-2 lg:grid-cols-3">
            {serversData.items.map((server) => (
              <Card key={server.id} className="group relative overflow-hidden transition-all hover:border-primary-500/50">
                <CardHeader className="flex flex-row items-center justify-between space-y-0 pb-2">
                  <CardTitle className="text-lg font-bold">{server.name}</CardTitle>
                  <StatusBadge status={server.status} />
                </CardHeader>
                <CardContent>
                  <div className="space-y-1 text-sm text-slate-400">
                    <div className="flex items-center gap-2"><Terminal className="h-3 w-3" /> {server.sshUser}@{server.host}:{server.sshPort}</div>
                    {server.lastSeenAt && <div className="text-[10px]">{t("Visto em:")} {formatDate(server.lastSeenAt)}</div>}
                    {server.bootstrapState && server.bootstrapState !== 'completed' && (
                      <div role="status" className="mt-3 rounded-lg border border-amber-500/40 p-3 text-amber-200">
                        <p>{bootstrapNotice(server.bootstrapState)}</p>
                        {server.bootstrapOperationId && <p className="mt-1 break-all text-xs">{t('Operação:')} {server.bootstrapOperationId}</p>}
                      </div>
                    )}
                  </div>

                  {server.agentState === 'active' && <p className="mt-3 inline-flex items-center gap-1.5 rounded-full border border-emerald-400/40 bg-emerald-500/10 px-2.5 py-0.5 text-xs text-emerald-200">{t('Agente conectado')}</p>}
                  {canManageServers && server.bootstrapState === 'completed' && server.agentState !== 'active' && <p className="mt-3 text-xs text-slate-400">{t('Conecte este servidor ao painel para descobrir containers e cadastrar as fontes que deseja gerenciar. Ao abrir a configuração, você verá as etapas e autorizará as alterações antes da execução.')}</p>}
                  {canManageServers && <div className="mt-4 flex flex-wrap gap-2">
                    {server.bootstrapState === 'reserved' && server.bootstrapOperationId && (
                      <Button variant="secondary" className="px-3 py-1 text-xs" disabled={createServer.isPending || recoverBootstrap.isPending || resumeBootstrap.isPending} onClick={() => { setShowForm(false); clearCreateCredentials(); setRecoveringServer(null); setRecoveryConfirmed(false); setRecoverForm({ sshUser: 'root', sshKey: '', sshPassword: '' }); setResumeForm({ sshUser: 'root', sshKey: '', sshPassword: '' }); setResumingServer(server); }}>
                        {t('Retomar cadastro')}</Button>
                    )}
                    {server.bootstrapState && server.bootstrapState !== 'completed' && server.bootstrapState !== 'reserved' && server.bootstrapOperationId && (
                      <>
                        <Button variant="secondary" className="px-3 py-1 text-xs" isLoading={reconcileBootstrap.isPending && reconcileBootstrap.variables?.serverId === server.id} onClick={() => handleReconcile(server)}>
                          {t('Verificar conclusão')}</Button>
                        <Button variant="secondary" className="px-3 py-1 text-xs" disabled={createServer.isPending || recoverBootstrap.isPending || resumeBootstrap.isPending} onClick={() => { setShowForm(false); clearCreateCredentials(); setResumingServer(null); setResumeForm({ sshUser: 'root', sshKey: '', sshPassword: '' }); setRecoveryConfirmed(false); setRecoverForm({ sshUser: 'root', sshKey: '', sshPassword: '' }); setRecoveringServer(server); }}>
                          {t('Recuperar cadastro')}</Button>
                      </>
                    )}
                    {server.bootstrapState === 'completed' && (
                      <Button variant="secondary" className="px-3 py-1 text-xs" onClick={() => { setShowForm(false); setResumingServer(null); setRecoveringServer(null); setAgentServer(server); }}>
                        {server.agentState === 'active' ? t('Gerenciar agente') : server.agentState === 'pending' ? t('Continuar associação') : t('Associar agente')}</Button>
                    )}
                    <Button variant="secondary" className="px-3 py-1 text-xs" disabled={!!server.bootstrapState && server.bootstrapState !== 'completed'} isLoading={testConnection.isPending && testConnection.variables === server.id} onClick={() => handleTestServer(server)}>
                      <RefreshCw className="mr-2 h-3 w-3" /> {t("Testar")}</Button>
                    <Button
                      variant="danger"
                      aria-label={t('Excluir servidor')}
                      className="px-3 py-1 text-xs opacity-100 transition-opacity md:opacity-0 md:group-hover:opacity-100 md:focus-visible:opacity-100"
                      disabled={!!server.bootstrapState && !['reserved', 'completed'].includes(server.bootstrapState)}
                      onClick={async () => {
                        const ok = await confirm({
                          title: t("Excluir servidor \"{{v0}}\"?", { v0: server.name }),
                          description: t("O servidor será removido do painel. Se houver histórico do agente, ele será arquivado para auditoria e o endereço ficará livre para novo cadastro. Antes, desinstale o agente e remova os bancos associados. Contas e registros de controle na VPS podem permanecer; transferência de gestão exige procedimento separado."),
                          confirmText: server.name,
                          confirmLabel: t("Excluir servidor"),
                          variant: 'danger',
                        });
                        if (ok) deleteServer.mutate(server.id, {
                          onSuccess: () => {
                            success(t("Servidor excluído com sucesso!"));
                          },
                          onError: (err: unknown) => {
                            toastError(t("Erro ao excluir servidor"), getApiErrorMessage(err));
                          },
                        });
                      }}
                      isLoading={deleteServer.isPending}
                    >
                      <Trash2 className="h-3 w-3" />
                    </Button>
                  </div>}
                </CardContent>
              </Card>
            ))}
          </div>
          
          <Pagination
            page={page}
            pageSize={pageSize}
            totalCount={serversData.totalCount}
            onPageChange={setPage}
            onPageSizeChange={setPageSize}
          />
        </div>
      )}

      {confirmDialog}
    </div>
  );
}
