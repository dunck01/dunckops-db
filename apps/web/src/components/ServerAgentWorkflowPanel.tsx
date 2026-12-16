import { useState } from 'react';
import { formatDate } from '../lib/utils';
import type { ServerAgentWorkflowKind } from '@dunckops/contracts';
import { useManageServerAgentWorkflow, useServerAgentWorkflow } from '../hooks/useServers';
import { getApiErrorMessage } from '../lib/apiError';
import { t } from '../lib/i18n';
import { useToast } from '../contexts/ToastContext';
import { Button } from './ui/Button';
import { Select } from './ui/Select';
import { Input } from './ui/Input';
import { Textarea } from './ui/Textarea';
import { useAgentArtifact, useUploadAgentArtifact } from '../hooks/useServerAccessRecovery';
import { ServerAccessRecoveryPanel } from './ServerAccessRecoveryPanel';

function label(code: string): string {
  const labels: Record<string, string> = {
    configure: 'Configurar conexão e agente', suspend: 'Suspender novos despachos', resume: 'Retomar novos despachos', revoke: 'Revogar vínculo no painel',
    rotate_ssh: 'Rotacionar chave SSH de serviço', rotate_agent: 'Rotacionar credencial do agente', update: 'Atualizar somente este agente', rollback: 'Restaurar versão anterior aprovada do agente', uninstall: 'Desinstalar somente este agente',
    quiesce: 'Comprovar parada nativa e cercar novas requisições', maintenance_pending: 'Manutenção cercada aguardando continuação autorizada',
    maintenance_ready: 'Cercamento confirmado; autorize a continuação do mesmo plano', agent_busy: 'Há trabalho nativo ativo; nada foi interrompido. Resolva a atividade antes de preparar outro plano.',
    gate_unconfirmed: 'Cercamento sem confirmação; observe a mesma operação', gate_release_unconfirmed: 'Liberação do cercamento sem confirmação; não repita a manutenção',
    restore_verified_previous_agent: 'Restaurar somente o predecessor preservado, com imagem aprovada e protocolo compatível',
    protection_disconnected: 'A desinstalação desconecta o gerenciamento e impede novos backups pelo painel; dados e backups existentes permanecem preservados',
    planned: 'Plano aguardando autorização', running: 'Execução enviada, aguardando confirmação', uncertain: 'Resultado pendente de conferência',
    completed: 'Operação concluída', paused: 'Execução pausada; confira a próxima etapa', cancelled: 'Plano cancelado antes do envio',
    review: 'Revisar alterações', preflight: 'Conferir pré-requisitos', inspect: 'Inspecionar Docker', runtime: 'Instalar Docker autorizado',
    ledger: 'Preparar arquivos de controle', image: 'Conferir imagem aprovada', credential: 'Distribuir credencial do agente', launch: 'Iniciar agente aprovado',
    identity: 'Verificar identidade pelo túnel', maintenance: 'Executar manutenção autorizada', resume_dispatch: 'Retomada enviada; conferir a época do agente antes de liberar despachos', ssh_retire: 'Retirar chave SSH anterior', ssh_retire_pending: 'Autorizar retirada da chave anterior', done: 'Finalizado',
    connected: 'Conexão e identidade verificadas', docker_ready: 'SSH e Docker disponíveis; identidade ainda não verificada',
    docker_missing: 'Docker não encontrado', docker_unreachable: 'Docker indisponível ou sem permissão confirmada',
    authentication_failed: 'Autenticação SSH recusada', host_key_mismatch: 'Identidade SSH divergente; conexão bloqueada',
    dns_unavailable: 'Endereço não pôde ser resolvido', destination_refused: 'Destino recusado pela política de segurança',
    connection_unavailable: 'Conexão indisponível; causa não confirmada', identity_unverified: 'Identidade do agente não confirmada',
    control_files: 'Criar arquivos de controle protegidos', agent_credential: 'Gravar credencial exclusiva do agente', agent_container: 'Criar e iniciar container do agente',
    agent_quiescence_fence: 'Comprovar ausência de trabalho nativo, persistir cercamento do agente e recusar requisições de gerações antigas',
    import_approved_offline_image: 'Transferir e importar o archive offline aprovado, conferindo hash, tamanho, imagem e orçamento de disco',
    operation_control_records: 'Gravar evidências de controle protegidas desta operação, sem remover registros anteriores',
    docker_administrative_access: 'Conceder ao agente capacidade administrativa sobre o Docker e o host', identity_verification: 'Confirmar identidade pelo túnel SSH',
    install_docker_if_missing: 'Instalar Docker somente se estiver ausente', download_approved_image: 'Baixar somente a imagem aprovada por digest',
    docker_initial_network_policy: 'Docker novo: criar configuração inicial sem bridge padrão nem alterações de firewall/encaminhamento e autorizar o usuário de serviço no grupo Docker',
    block_new_dispatches: 'Bloquear novos despachos pelo painel', preserve_remote_work: 'Preservar trabalho remoto já enviado; não comprova sua parada',
    verify_identity: 'Verificar identidade do agente', enable_new_dispatches: 'Habilitar novos despachos', preserve_historical_job_targets: 'Não redirecionar ou repetir jobs históricos',
    revoke_catalog_binding: 'Revogar o vínculo no catálogo', remote_credentials_not_removed: 'Credenciais remotas não serão removidas por esta ação',
    suspend_dispatch: 'Suspender novos despachos durante a manutenção', add_service_key: 'Adicionar nova chave SSH sem apagar outras autorizações',
    verify_new_service_key: 'Comprovar acesso com a nova chave', switch_encrypted_reference: 'Trocar a referência criptografada somente após confirmação',
    retire_old_service_key: 'Retirar somente a chave antiga pertencente ao produto', restart_agent_only: 'Parar e iniciar somente o agente deste vínculo',
    rotate_agent_credential: 'Substituir a credencial exclusiva do agente', preserve_databases: 'Não alterar bancos ou volumes', approved_image_only: 'Usar somente imagem imutável aprovada',
    stop_and_preserve_previous_agent: 'Parar e preservar o container anterior do agente', start_updated_agent: 'Iniciar o agente atualizado mantendo a identidade',
    no_automatic_rollback: 'Não executar rollback automático se o resultado for incerto', stop_remove_owned_agent_only: 'Parar e remover somente o container do agente comprovadamente pertencente a este vínculo',
    preserve_credentials_controls_and_data: 'Preservar chaves SSH, credenciais, arquivos de controle, bancos, backups e volumes',
    result_unknown: 'Resultado não confirmado; confira antes de continuar', docker_not_ready: 'Confira o Docker antes de preparar outro plano',
    release_unverified: 'A imagem em execução não corresponde à aprovação deste plano; nenhuma ativação foi confirmada',
    image_unavailable: 'Importe a imagem aprovada ou autorize seu download antes de continuar', image_unconfirmed: 'Transferência da imagem sem confirmação; não repetir',
    ledger_unconfirmed: 'Preparação sem confirmação; preservar arquivos e tentativa', credential_unconfirmed: 'Distribuição da credencial sem confirmação; não repetir',
    launch_unconfirmed: 'Lançamento sem confirmação; não iniciar outro container', maintenance_unconfirmed: 'Manutenção sem confirmação; observar a mesma operação',
    runtime_requires_key: 'A instalação do Docker exige acesso administrativo por chave', runtime_unconfirmed: 'Instalação do Docker sem confirmação; não repetir',
    key_retirement_unconfirmed: 'Retirada da chave anterior sem confirmação; não repetir', candidate_verified_retirement_pending: 'Nova chave comprovada; falta autorizar a retirada da anterior',
    observation_recorded: 'Conferência registrada; a tentativa pode continuar bloqueada', image_observed: 'Imagem conferida; revise um novo plano para as etapas restantes',
  };
  return t(labels[code] ?? 'Estado não reconhecido; atualize o painel e preserve a operação.');
}

export function ServerAgentWorkflowPanel({ serverId, bindingState, attemptState }: {
  serverId: string; bindingState: string | null | undefined; attemptState: string | null | undefined;
}) {
  const query = useServerAgentWorkflow(serverId);
  const operation = useManageServerAgentWorkflow();
  const artifact = useAgentArtifact(serverId);
  const upload = useUploadAgentArtifact();
  const [archive, setArchive] = useState<File | undefined>();
  const toast = useToast();
  const [kind, setKind] = useState<ServerAgentWorkflowKind>('configure');
  const [install, setInstall] = useState(false);
  const [download, setDownload] = useState(false);
  const [accessMode, setAccessMode] = useState('saved');
  const [key, setKey] = useState('');
  const [password, setPassword] = useState('');
  const [accepted, setAccepted] = useState<string | null>(null);
  const data = query.data;
  const row = data?.workflow;
  const holds = !!row && ['planned', 'running', 'uncertain'].includes(row.state);
  const busy = operation.isPending || upload.isPending;
  // eslint-disable-next-line react-hooks/purity -- freshness must be re-checked against the clock on every render.
  const fresh = !!data?.observation?.fresh && new Date(data.observation.validUntilUtc).getTime() > Date.now();
  const needsAccess = !!row && (['configure', 'rotate_ssh', 'rotate_agent', 'update', 'rollback', 'uninstall'].includes(row.kind)) &&
    !(row.kind === 'configure' && (attemptState === 'agent_launched' || row.step === 'identity' || bindingState === 'active' && attemptState === 'verified'));
  // Installing Docker accepts only key-based root access; a password would fail mid-plan (runtime_requires_key).
  const keyOnly = !!row?.effects?.includes('install_docker_if_missing');
  const mode = keyOnly && accessMode === 'password' ? 'key' : accessMode;
  const access = !needsAccess ? {} : mode === 'saved' ? { useSavedSshAccess: true }
    : mode === 'key' && key.trim() ? { rootPrivateKey: key.trim() }
    : mode === 'password' && password ? { rootPassword: password } : null;
  const approvalKey = row ? `${row.id}:${row.planHash}:${row.state}:${row.step}` : null;
  const send = (action: 'diagnose' | 'plan' | 'execute' | 'observe' | 'cancel' | 'continue') => {
    if (busy || (['execute', 'observe', 'continue'].includes(action) && (accepted !== approvalKey || !access))) return;
    const body = action === 'execute' || action === 'observe' || action === 'continue' ? access ?? undefined : undefined;
    setAccepted(null); setKey(''); setPassword('');
    operation.mutate({ serverId, action, kind, installDocker: install, downloadImage: download,
      workflowId: row?.id, planHash: row?.planHash, access: body }, {
      onError: error => toast.error(t('Não foi possível concluir a solicitação'), getApiErrorMessage(error)),
      onSettled: () => operation.reset(), // Do not retain root in mutation variables after completion/failure.
    });
  };
  const options = !bindingState || bindingState === 'pending' ? [{ value: 'configure', label: t('Configurar conexão e agente') }]
    : data?.dispatchSuspended ? [{ value: 'resume', label: t('Retomar novos despachos') }, { value: 'revoke', label: t('Revogar vínculo no painel') }]
    : bindingState === 'active' ? (['suspend', 'rotate_ssh', 'rotate_agent', 'update', 'rollback', 'uninstall', 'revoke'] as const).map(value => ({ value, label: label(value) })) : [];
  const selectedKind = options.some(o => o.value === kind) ? kind : options[0]?.value as ServerAgentWorkflowKind | undefined;

  return <section className="space-y-4 rounded-lg border border-slate-700 p-4" aria-label={t('Assistente SSH e agente')}>
    <h3 className="font-semibold text-slate-100">{t('Assistente SSH e agente')}</h3>
    {data?.approvedRelease && <p className="text-sm">{data.approvedRelease.approvalKind === 'signed' ? t('Release com assinatura verificada') : t('Aprovação administrativa manual; download automático desabilitado')}</p>}
    <p className="text-sm text-slate-300">{t('Conexão do servidor e proteção dos bancos são verificações independentes. Este assistente não cria, adota nem reconfigura bancos.')}</p>
    {query.isError && <p role="alert">{t('Não foi possível consultar o assistente. Confira a publicação da API e as migrações autorizadas; nenhuma instalação foi enviada.')}</p>}
    <div role="status" className="space-y-1 text-sm text-slate-200">
      <p>{fresh && data?.observation ? label(data.observation.code) : t('Conexão atual ainda não verificada ou observação vencida.')}</p>
      {data?.observation && <p>{t('Última observação:')} {formatDate(data.observation.observedAtUtc)}</p>}
      {data?.dispatchSuspended && <p>{t('Novos despachos estão suspensos. Isso não comprova a parada de operações já enviadas.')}</p>}
      {data?.revoked && <p>{t('Vínculo revogado no painel. Isso não remove credenciais nem encerra trabalho no servidor remoto.')}</p>}
    </div>
    <div className="flex flex-wrap gap-2">
      <Button variant="secondary" disabled={busy || !data} onClick={() => send('diagnose')}>{t('Diagnosticar conexão sem alterar o servidor')}</Button>
      <Button variant="secondary" disabled={busy} onClick={() => query.refetch()}>{t('Atualizar progresso do assistente')}</Button>
    </div>
    {artifact.data?.sha256 && <details className="space-y-3 text-sm">
      <summary className="cursor-pointer">{t('Enviar archive offline aprovado para o painel')}</summary>
      <p>{t('O upload confere hash e tamanho aprovados e não instala nada no alvo. A importação será incluída no próximo plano autorizado, com orçamento de disco.')}</p>
      <p className="break-all">SHA-256: {artifact.data.sha256} · {artifact.data.bytes} bytes · {artifact.data.ready ? t('Archive conferido no painel') : t('Archive ainda não disponível')}</p>
      <Input type="file" accept=".tar,application/x-tar" label={t('Archive Docker aprovado')} disabled={busy} onChange={e => setArchive(e.target.files?.[0])} />
      <Button variant="secondary" disabled={busy || !archive || archive.size !== artifact.data.bytes} onClick={() => {
        if (!archive) return;
        upload.mutate({ serverId, file: archive }, { onSuccess: () => { setArchive(undefined); toast.success(t('Archive conferido no painel'), t('Nenhuma imagem foi instalada no alvo.')); },
          onError: error => toast.error(t('Não foi possível enviar o archive'), getApiErrorMessage(error)), onSettled: () => upload.reset() });
      }}>{t('Enviar e conferir archive')}</Button>
    </details>}
    {!holds && options.length > 0 && data && <div className="space-y-3">
      <Select aria-label={t('Operação no servidor')} label={t('Operação no servidor')} value={selectedKind} options={options} onChange={e => { setKind(e.target.value as ServerAgentWorkflowKind); setAccepted(null); }} disabled={busy} />
      {(selectedKind === 'configure' || selectedKind === 'update' || selectedKind === 'rollback') && <>
        {selectedKind === 'configure' && <label className="flex gap-2 text-sm"><input type="checkbox" disabled={busy} checked={install} onChange={e => setInstall(e.target.checked)} />{t('Incluir instalação do Docker somente se estiver ausente; revisar o impacto no plano.')}</label>}
        <label className="flex gap-2 text-sm"><input type="checkbox" checked={download} disabled={busy || !data.approvedRelease?.allowRegistryDownload || !data.approvedRelease.image.startsWith('ghcr.io/')} onChange={e => setDownload(e.target.checked)} />{t('Incluir download da imagem aprovada por digest, com uso de rede e disco.')}</label>
      </>}
      <p className="text-sm text-slate-300">{t('Bancos cadastrados não impedem a manutenção. O agente comprova ausência de trabalho nativo e cerca novas requisições; operações incertas ou coletores ativos precisam ser resolvidos antes, sem apagar dados.')}</p>
      <Button disabled={busy} onClick={() => {
        if (selectedKind) { setKind(selectedKind); operation.mutate({ serverId, action: 'plan', kind: selectedKind, installDocker: selectedKind === 'configure' && install, downloadImage: (selectedKind === 'configure' || selectedKind === 'update' || selectedKind === 'rollback') && download }, {
          onError: error => toast.error(t('Não foi possível preparar o plano'), getApiErrorMessage(error)), onSettled: () => operation.reset(),
        }); }
      }}>{t('Preparar plano de alterações')}</Button>
    </div>}
    {row && <div className="space-y-3">
      <h4 className="font-medium">{label(row.kind)} — {label(row.state)}</h4>
      <p role="status" className="text-sm">{t('Etapa atual:')} {label(row.step)}</p>
      {row.kind === 'uninstall' && row.state === 'completed' && <div className="space-y-2 rounded border border-slate-700 p-3 text-sm text-slate-300">
        <p>{t('Agente desinstalado. Por segurança, o usuário de serviço SSH, a chave do painel, os registros de controle e o container de bloqueio (dunckops-maintenance-…, parado) foram preservados no servidor. Para remover tudo depois de excluir o servidor do painel, execute como root no servidor:')}</p>
        <pre className="overflow-x-auto rounded bg-slate-950 p-2 text-xs">{'docker rm $(docker ps -aq --filter name=dunckops-maintenance-)\ndocker rmi $(docker images -q ghcr.io/dunck01/dunckops-docker-agent)\nuserdel -r db-pitr-agent\nrm -rf /var/lib/dunckops-server-bootstrap-v1 /var/lib/dunckops-agent-preparation-v1'}</pre>
      </div>}
      {!['executing', 'completed', 'review_required', 'cancelled_before_dispatch'].includes(row.code) && <p className="text-sm text-amber-200">{label(row.code)}</p>}
      {holds && <>
        <ul className="list-disc space-y-1 pl-5 text-sm">{row.effects.map(effect => <li key={effect}>{label(effect)}</li>)}</ul>
        {row.release && (row.kind === 'configure' || row.kind === 'update' || row.kind === 'rollback') && <>
          <p className="break-all text-sm">{t('Imagem aprovada:')} {row.release.image} — {row.release.version}</p>
          <p className="text-sm">{row.release.approvalKind === 'signed' ? t('Release com assinatura verificada') : t('Aprovação administrativa manual; download automático desabilitado')}</p>
          {row.release.archiveBytes != null && <p className="text-sm">{t('Archive aprovado e limite expandido (bytes):')} {row.release.archiveBytes} / {row.release.expandedBytes}</p>}
        </>}
        {row.state === 'planned' && <p className="text-sm">{t('Plano válido até:')} {formatDate(row.expiresAtUtc)}</p>}
        {row.state === 'planned' && !row.canExecute && <p className="text-sm text-amber-200">{t('Plano vencido, alterado ou de outro solicitante. Somente o autor pode cancelar o plano não iniciado e preparar outro.')}</p>}
        {row.state !== 'planned' && <p className="text-sm text-amber-200">{t('Não repita a execução nem crie outro vínculo. Conferir resultado apenas observa a mesma operação e pode atualizar o catálogo com evidência comprovada; não reenvia a alteração remota.')}</p>}
        {needsAccess && <div className="space-y-3">
          <Select aria-label={t('Acesso administrativo para esta execução')} label={t('Acesso administrativo para esta execução')} disabled={busy} value={mode} onChange={e => { setAccessMode(e.target.value); setKey(''); setPassword(''); setAccepted(null); }} options={[
            { value: 'saved', label: t('Usar SSH cadastrado com privilégio já autorizado') },
            { value: 'key', label: t('Chave root temporária já autorizada') },
            ...(keyOnly ? [] : [{ value: 'password', label: t('Senha root existente permitida pelo SSH') }]),
          ]} />
          {keyOnly && <p className="text-sm text-amber-200">{t('Este plano inclui a instalação do Docker, que aceita somente chave SSH autorizada para root ou o SSH cadastrado com privilégio; senha root não é aceita.')}</p>}
          <p className="text-sm text-slate-300">{t('O acesso adicional é usado somente nesta execução autorizada e não é armazenado. Reiniciar o executor exige nova credencial, após conferir a etapa anterior. Não conceda sudo irrestrito para evitar esse pedido.')}</p>
          {mode === 'key' && <Textarea label={t('Chave privada SSH já autorizada para root')} value={key} onChange={e => setKey(e.target.value)} maskable autoComplete="off" disabled={busy} />}
          {mode === 'password' && <Input type="password" label={t('Senha atual do usuário root na VPS')} value={password} onChange={e => setPassword(e.target.value)} autoComplete="off" disabled={busy} />}
        </div>}
        <label className="flex items-start gap-2 text-sm"><input type="checkbox" checked={accepted === approvalKey} onChange={e => setAccepted(e.target.checked ? approvalKey : null)} disabled={busy} />
          {row.state === 'planned' ? t('Revisei e autorizo somente os efeitos listados neste plano, neste servidor, sem alterações em bancos, backups ou volumes.')
            : row.step === 'maintenance_pending' ? t('Autorizo continuar os efeitos do mesmo plano após a confirmação do cercamento do agente, sem repetir etapas enviadas.')
            : row.step === 'ssh_retire_pending' ? t('Autorizo retirar somente a chave SSH anterior deste produto, após comprovar a nova chave, mantendo a mesma operação.')
            : t('Autorizo conferir a operação existente e registrar somente resultados comprovados, sem repetir alterações remotas.')}
        </label>
        <div className="flex flex-wrap gap-2">
          {row.state === 'planned' ? <>
            <Button isLoading={busy} disabled={busy || !row.canExecute || !access || accepted !== approvalKey} onClick={() => send('execute')}>{t('Executar plano autorizado')}</Button>
            <Button variant="secondary" disabled={busy} onClick={() => send('cancel')}>{t('Cancelar plano não iniciado')}</Button>
          </> : row.step === 'maintenance_pending' ? <Button disabled={busy || !access || accepted !== approvalKey} onClick={() => send('continue')}>{t('Continuar manutenção cercada')}</Button>
            : row.step === 'ssh_retire_pending' ? <Button disabled={busy || !access || accepted !== approvalKey} onClick={() => send('continue')}>{t('Confirmar retirada da chave anterior')}</Button>
            : <Button variant="secondary" disabled={busy || !access || accepted !== approvalKey} onClick={() => send('observe')}>{t('Conferir resultado sem repetir operação')}</Button>}
        </div>
      </>}
    </div>}
    <ServerAccessRecoveryPanel serverId={serverId} />
  </section>;
}
