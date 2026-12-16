import { useRef, useState } from 'react';
import { Button } from './ui/Button';
import { Card, CardContent, CardHeader, CardTitle } from './ui/Card';
import { Input } from './ui/Input';
import { Textarea } from './ui/Textarea';
import { Select } from './ui/Select';
import { useProjects } from '../hooks/useProjects';
import {
  useActivateServerAgent,
  useCheckServerAgentSavedAccess,
  useConfirmServerAgentLedger,
  useDiscoverServerContainers,
  useInitializeServerAgentLedger,
  useInspectServerAgent,
  useInstallServerRuntime,
  useLaunchServerAgent,
  useReconcileServerAgentLaunch,
  useReconcileServerAgentLedger,
  useRelocateServerAgentTransport,
  useRegisterDiscoveredSource,
  useReserveServerAgent,
  useReserveServerAgentAttempt,
  useServerAgentStatus,
  useStageServerAgentCredential,
  type DiscoveredServerContainer,
  type ServerAgentSavedAccessStatus,
} from '../hooks/useServers';
import { getApiErrorCode, getApiErrorMessage } from '../lib/apiError';
import { t } from '../lib/i18n';
import { useToast } from '../contexts/ToastContext';
import { RemotePostgresPanel } from './RemotePostgresPanel';
import { ServerAgentWorkflowPanel } from './ServerAgentWorkflowPanel';
import { createOperationId } from '../lib/createOperationId';
import { isEngineAvailable } from '../lib/engineAvailability';

function rootBody(privateKey: string, password: string) {
  const key = privateKey.trim();
  if (key && password) return null;
  if (key) return { rootPrivateKey: key };
  if (password) return { rootPassword: password };
  return null;
}

function RootAccessHelp({ keyOnly = false }: { keyOnly?: boolean }) {
  return <div className="space-y-2 rounded-lg border border-slate-700 bg-slate-900/40 p-3 text-sm text-slate-300">
    <h4 className="font-medium text-slate-100">{t('Use um acesso root já existente neste servidor')}</h4>
    <p>{t('Estes campos não criam nem alteram a senha ou a chave do servidor. O painel usa esse acesso somente para executar a etapa administrativa autorizada e não armazena a senha ou a chave root.')}</p>
    {keyOnly ? <p>{t('Esta etapa aceita somente chave privada SSH já autorizada para o usuário root neste servidor; não aceita senha.')}</p> : <>
      <p>{t('Informe apenas uma opção: a senha atual do usuário root ou uma chave privada SSH já autorizada para esse usuário neste servidor. Não preencha as duas opções.')}</p>
      <p>{t('A senha só funciona se o servidor permitir login SSH do usuário root por senha. Não use uma senha nova, a senha do painel ou a senha de outro usuário da VPS.')}</p>
    </>}
    <p>{t('Para usar chave, cole o conteúdo completo da chave privada correspondente a uma chave pública já autorizada para root, incluindo as linhas BEGIN e END. Não informe a chave pública.')}</p>
  </div>;
}

function recordedStepLabel(step?: string) {
  switch (step) {
    case 'prepare_control': return t('Preparar registro');
    case 'install_runtime': return t('Instalar runtime');
    case 'stage_credential': return t('Distribuir credencial');
    case 'launch_agent': return t('Iniciar agente');
    case 'verify_identity': return t('Confirmar identidade do agente');
    default: return t('Etapa não identificada no histórico disponível');
  }
}

export function ServerAgentPanel({ serverId, serverName, onClose }: { serverId: string; serverName: string; onClose: () => void }) {
  const status = useServerAgentStatus(serverId);
  const reserve = useReserveServerAgent();
  const reserveAttempt = useReserveServerAgentAttempt();
  const inspect = useInspectServerAgent();
  const checkSavedAccess = useCheckServerAgentSavedAccess();
  const installRuntime = useInstallServerRuntime();
  const ledger = useInitializeServerAgentLedger();
  const stage = useStageServerAgentCredential();
  const launch = useLaunchServerAgent();
  const reconcile = useReconcileServerAgentLaunch();
  const reconcileLedger = useReconcileServerAgentLedger();
  const confirmLedger = useConfirmServerAgentLedger();
  const activate = useActivateServerAgent();
  const relocate = useRelocateServerAgentTransport();
  const [transportHost, setTransportHost] = useState('');
  const [transportPort, setTransportPort] = useState('22');
  const discover = useDiscoverServerContainers();
  const register = useRegisterDiscoveredSource();
  const projects = useProjects(1, 50);
  const { success, warning, error: toastError } = useToast();
  const operationId = useRef(createOperationId());
  const attemptId = useRef(createOperationId());
  const [rootKey, setRootKey] = useState('');
  const [rootPassword, setRootPassword] = useState('');
  const [acceptedAction, setAcceptedAction] = useState<string | null>(null);
  const [accessInspection, setAccessInspection] = useState<{ key: string; status: ServerAgentSavedAccessStatus } | null>(null);
  const [useAdditionalAccess, setUseAdditionalAccess] = useState(false);
  const [recoveryRequestedKey, setRecoveryRequestedKey] = useState<string | null>(null);
  const [reviewMode, setReviewMode] = useState<'launch' | 'prepare' | 'confirm'>('launch');
  const [recoverySubmittedKey, setRecoverySubmittedKey] = useState<string | null>(null);
  const [dockerStatus, setDockerStatus] = useState('');
  const [containers, setContainers] = useState<DiscoveredServerContainer[]>([]);
  const [discoveryCompleted, setDiscoveryCompleted] = useState(false);
  const [selectedContainer, setSelectedContainer] = useState('');
  const [projectId, setProjectId] = useState('');
  const [sourceName, setSourceName] = useState('');
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');

  const binding = status.data;
  const progress = !binding?.bindingId ? {
    title: t('Etapa 1 de 5: iniciar configuração'),
    description: t('Inicie a configuração para registrar este servidor no painel. Nenhuma alteração será feita no servidor nesta etapa.'),
  } : !binding.attemptId && binding.bindingState === 'pending' ? {
    title: t('Configuração iniciada — etapa 1 de 5 concluída'),
    description: t('O servidor foi registrado para associação. Clique em Continuar configuração para habilitar a verificação do Docker. Nenhum agente foi instalado.'),
  } : binding.attemptState === 'reserved' ? {
    title: t('Etapa 2 de 5: verificar e preparar o servidor'),
    description: t('A configuração está pronta para continuar. Verifique o Docker e depois autorize a preparação dos arquivos de controle abaixo.'),
  } : binding.attemptState === 'ledger_ready' ? {
    title: t('Etapa 3 de 5: configurar autenticação'),
    description: t('Os arquivos de controle foram preparados. Autorize a gravação da credencial do agente para continuar.'),
  } : binding.attemptState === 'credential_staged' ? {
    title: t('Etapa 4 de 5: iniciar agente'),
    description: t('A credencial está configurada. Revise as permissões e autorize o início do agente abaixo.'),
  } : binding.attemptState === 'agent_launched' ? {
    title: t('Etapa 5 de 5: confirmar conexão'),
    description: t('O agente foi iniciado. Ative a conexão para confirmar sua identidade e concluir a associação.'),
  } : binding.bindingState === 'active' && binding.attemptState === 'verified' ? {
    title: t('Associação concluída; disponibilidade atual verificada separadamente'),
    description: t('Associação concluída. Você pode descobrir containers e cadastrar as fontes deste servidor.'),
  } : null;
  const busy = status.isFetching || reserve.isPending || reserveAttempt.isPending || inspect.isPending || checkSavedAccess.isPending || installRuntime.isPending || ledger.isPending || stage.isPending || launch.isPending || activate.isPending || reconcile.isPending || reconcileLedger.isPending || confirmLedger.isPending;
  const dispatchPending = ['dispatching', 'runtime_installing', 'credential_dispatching', 'agent_launching'].includes(binding?.attemptState ?? '');
  const blocked = binding?.bindingState === 'reconciliation_required' || binding?.attemptState === 'reconciliation_required' || dispatchPending;
  const actionKey = [serverId, binding?.bindingId, binding?.bindingRevision, binding?.attemptId, binding?.attemptRevision, binding?.attemptState].join(':');
  const canReviewRecovery = blocked && binding?.review?.canReviewLaunchRecovery === true;
  const canReviewPreparation = blocked && binding?.review?.canReviewPreparation === true;
  const canConfirmPreparation = blocked && binding?.review?.canConfirmPreparation === true;
  const preparationExpanded = recoveryRequestedKey === actionKey && ((reviewMode === 'prepare' && canReviewPreparation) || (reviewMode === 'confirm' && canConfirmPreparation));
  const recoveryExpanded = (canReviewRecovery && reviewMode === 'launch' && recoveryRequestedKey === actionKey) || preparationExpanded;
  const recoverySubmitted = recoverySubmittedKey === actionKey;
  const canCheckBlockedAccess = binding?.bindingState === 'pending' && (binding.attemptState === 'reconciliation_required' || canConfirmPreparation);
  const savedAccessStatus = accessInspection?.key === actionKey ? accessInspection.status : null;
  const additionalAccessRequired = savedAccessStatus === 'additional_access_required';
  const administrativeBody = savedAccessStatus === 'ready'
    ? { useSavedSshAccess: true as const }
    : additionalAccessRequired && useAdditionalAccess ? rootBody(rootKey, rootPassword) : null;
  const preparationCopy = binding?.attemptState === 'reserved' ? {
    description: t('Preparar registro grava arquivos de controle via SSH com permissão administrativa, para acompanhar a configuração e impedir repetições. Não instala nem inicia o agente.'),
    acknowledgement: t('Autorizo gravar os arquivos de controle desta tentativa no servidor.'),
  } : binding?.attemptState === 'ledger_ready' ? {
    description: t('Distribuir credencial grava no servidor a chave de autenticação usada pelo agente. Essa chave permanece no servidor. Se um acesso root adicional for necessário, ele será usado somente nesta etapa e não será armazenado pelo painel.'),
    acknowledgement: t('Autorizo armazenar a credencial do agente neste servidor.'),
  } : binding?.attemptState === 'credential_staged' ? {
    description: t('Iniciar agente cria e executa um novo container neste servidor, com acesso ao Docker e poder administrativo sobre o host. Usa somente a imagem aprovada já disponível; não baixa imagens nem substitui containers existentes.'),
    acknowledgement: t('Autorizo criar e iniciar o agente neste servidor com acesso administrativo ao Docker.'),
  } : null;

  const clearRoot = () => { setRootKey(''); setRootPassword(''); };

  const fail = (err: unknown, title: string) => {
    clearRoot();
    const code = getApiErrorCode(err);
    if (code === 'server.agent_saved_access_insufficient' || code === 'server.agent_saved_access_unavailable') {
      setAccessInspection({ key: actionKey, status: code === 'server.agent_saved_access_insufficient' ? 'additional_access_required' : 'unavailable' });
      setUseAdditionalAccess(false);
      setAcceptedAction(null);
    }
    const uncertain = !(err as { response?: { status?: number } })?.response?.status || ((err as { response?: { status?: number } }).response?.status ?? 0) >= 500;
    if (uncertain) warning(t('Resultado da associação não confirmado'), t('Atualize o estado antes de repetir. Uma operação já enviada não deve ser reexecutada automaticamente.'));
    else toastError(title, getApiErrorMessage(err));
  };

  const selected = containers.find(item => item.id === selectedContainer);

  return (
    <Card>
      <CardHeader><CardTitle>{binding?.bindingState === 'active' ? t('Agente do servidor') : t('Associar agente')} — {serverName}</CardTitle></CardHeader>
      <CardContent className="space-y-4">
        <ServerAgentWorkflowPanel key={serverId} serverId={serverId} bindingState={binding?.bindingState} attemptState={binding?.attemptState} />
        <details className="space-y-4 rounded-lg border border-slate-700 p-3">
          <summary className="cursor-pointer text-sm text-slate-300">{t('Controles avançados e recuperação de associação anterior')}</summary>
        {blocked && <section role="status" aria-live="polite" className="space-y-3 rounded-lg border border-amber-500/40 bg-amber-500/10 p-4">
          <h3 className="font-medium text-amber-100">{dispatchPending ? t('Operação enviada, aguardando confirmação') : t('Configuração anterior aguardando confirmação')}</h3>
          <p className="text-sm text-slate-200">{dispatchPending
            ? t('Uma etapa já foi enviada e pode ainda estar em execução. Abrir esta tela apenas consulta o estado, sem enviar outra operação. Atualize o estado para acompanhar o resultado; não repita a ação enquanto não houver confirmação.')
            : t('Ao abrir Associar agente, você está consultando uma configuração já existente, não iniciando uma nova. Uma etapa anterior está sem confirmação de resultado; por segurança, o painel mantém a associação pausada para evitar repetir alterações.')}</p>
          <p className="text-sm text-slate-200"><span className="font-medium">{t('Última ação registrada:')}</span> {recordedStepLabel(binding?.review?.lastRecordedStep)}</p>
          <p className="text-sm text-slate-300">{t('O histórico indica a última ação solicitada, mas não comprova se ela terminou no servidor. Abrir esta tela e atualizar o estado não executam a recuperação nem instalam o agente.')}</p>
          {!dispatchPending && binding?.review?.lastRecordedStep === 'prepare_control' && <p className="text-sm text-slate-200">{t('O registro disponível é da preparação dos arquivos de controle, não do início do agente. A recuperação de lançamento não se aplica a esta etapa. É necessário conferir o resultado dessa preparação antes de continuar.')}</p>}
          {!dispatchPending && !canReviewRecovery && !canReviewPreparation && !canConfirmPreparation && <p className="text-sm text-slate-200">{t('Próximo passo: atualize o estado e confira os registros da etapa indicada com o administrador. Não é necessário informar root apenas para abrir esta tela. A análise deve confirmar o que ocorreu antes de liberar a continuação; não exclua o vínculo nem repita a associação.')}</p>}
          {(canReviewPreparation || canConfirmPreparation) && <>
            <p className="text-sm text-slate-200">{t('Você pode conferir os arquivos de controle sem alterar o servidor. Se estiverem completos e corresponderem a esta tentativa, o painel confirma a preparação. Para concluir uma preparação ausente, será exigida prova de término da execução anterior e de reinício posterior do servidor, além de sua autorização para gravar os arquivos. O vínculo e a tentativa serão mantidos.')}</p>
            {canConfirmPreparation && <Button variant="secondary" disabled={busy} onClick={() => { setReviewMode('confirm'); setRecoveryRequestedKey(actionKey); clearRoot(); setAcceptedAction(null); setUseAdditionalAccess(false); }}>{t('Conferir preparação existente')}</Button>}
            {canReviewPreparation && <Button variant="secondary" disabled={busy || recoverySubmitted} onClick={() => { setReviewMode('prepare'); setRecoveryRequestedKey(actionKey); clearRoot(); setAcceptedAction(null); setUseAdditionalAccess(false); }}>{t('Concluir preparação pendente')}</Button>}
          </>}
          {canReviewRecovery && <>
            <p className="text-sm text-slate-200">{t('Há um lançamento registrado para análise. Você pode consultar as opções de recuperação, mas a continuação só será liberada se o protocolo confirmar que a execução anterior não chegou ao Docker. Nenhum agente será iniciado pela recuperação.')}</p>
            <Button variant="secondary" disabled={busy || recoverySubmitted} onClick={() => {
              setRecoveryRequestedKey(recoveryExpanded ? null : actionKey);
              setReviewMode('launch');
              clearRoot(); setAcceptedAction(null); setUseAdditionalAccess(false);
            }}>{recoveryExpanded ? t('Ocultar opções de recuperação') : t('Ver opções de recuperação do lançamento')}</Button>
          </>}
        </section>}
        {!blocked && <section aria-label={t('O que significa associar um agente')} className="space-y-3 rounded-lg border border-slate-700 bg-slate-900/40 p-4">
          <h3 className="font-medium text-slate-100">{t('O que significa associar um agente')}</h3>
          <p className="text-sm text-slate-300">{t('O agente é um serviço executado no servidor escolhido. A associação permite que o painel envie operações para esse servidor. As fontes cadastradas por este fluxo usam esse agente, em vez do agente global.')}</p>
          <ol className="list-inside list-decimal space-y-1 text-sm text-slate-300">
            <li>{t('Inicie a configuração no painel e continue para preparar o servidor; essas ações iniciais não instalam o agente.')}</li>
            <li>{t('Verifique o Docker e, se necessário, autorize sua instalação separadamente.')}</li>
            <li>{t('Autorize a gravação dos arquivos de controle, a credencial e a criação do container do agente, uma etapa por vez.')}</li>
            <li>{t('Confirme a identidade do agente pelo túnel SSH antes de ativar o vínculo.')}</li>
            <li>{t('Descubra os containers e escolha quais cadastrar como fontes neste servidor.')}</li>
          </ol>
          <div className="border-t border-slate-700 pt-3 text-sm text-slate-300">
            <h4 className="font-medium text-slate-100">{t('Próximo passo: proteção dos bancos')}</h4>
            <p className="mt-1">{t('Após conectar o agente, cadastre as fontes deste servidor e configure a proteção de cada banco. O painel acompanha backups e recuperação conforme a engine e a configuração da fonte. Consulte o estado de proteção de cada banco para saber quais recursos estão disponíveis e verificados.')}</p>
          </div>
        </section>}
        {!blocked && <p className="text-sm text-slate-400">{t('Para conectar o servidor, o painel precisa alcançar sua porta SSH. Mantenha esse acesso liberado na rede; a associação não abre portas no firewall.')}</p>}
        {!blocked && <p className="text-sm text-slate-400">{t('Use acesso root somente nas etapas administrativas indicadas. Esse acesso é temporário e não é armazenado; a credencial própria do agente permanece no servidor. O acesso do agente ao socket Docker concede controle administrativo do host, mesmo com montagem somente leitura.')}</p>}
        {!blocked && <details className="text-sm text-slate-400">
          <summary className="cursor-pointer">{t('Pré-requisitos técnicos da imagem do agente')}</summary>
          <p className="mt-2">{t('A imagem aprovada do agente precisa já estar no servidor. O administrador configura o digest de registry ou o ID imutável da imagem importada offline, junto da versão aprovada. Este fluxo não baixa imagens automaticamente.')}</p>
          <p className="mt-2">{t('A validação operacional deste fluxo ainda está em andamento. A confirmação da identidade do agente e a validação de backup e recuperação são verificações distintas.')}</p>
        </details>}
        {status.isLoading && <p className="text-sm text-slate-400">{t('Carregando estado do agente...')}</p>}
        {status.isError && <p className="text-sm text-red-300">{getApiErrorMessage(status.error)}</p>}
        {!status.isLoading && !status.isError && !blocked && progress && <div role="status" aria-live="polite" className="rounded-lg border border-blue-500/40 bg-blue-500/10 p-4">
          <h3 className="font-medium text-slate-100">{progress.title}</h3>
          <p className="mt-1 text-sm text-slate-300">{progress.description}</p>
        </div>}
        {binding && <details className="text-sm text-slate-400">
          <summary className="cursor-pointer">{t('Detalhes do estado da associação')}</summary>
          <p className="mt-2">{t('Vínculo:')} {binding.bindingState ?? t('ausente')} · {t('Tentativa:')} {binding.attemptState ?? t('ausente')}</p>
        </details>}
        <Button variant="secondary" disabled={busy || status.isFetching} isLoading={status.isFetching} onClick={() => { void status.refetch(); }}>{t('Atualizar estado')}</Button>

        {!binding?.bindingId && <div className="space-y-2">
          <Button disabled={busy || status.isLoading || status.isError} isLoading={reserve.isPending} onClick={() => reserve.mutate({ serverId, operationId: operationId.current }, {
          onSuccess: () => success(t('Configuração iniciada'), t('Clique em Continuar configuração para avançar. Nenhum agente foi instalado.')),
          onError: (err) => fail(err, t('Não foi possível reservar o vínculo')),
        })}>{t('Iniciar configuração')}</Button></div>}

        {binding?.bindingId && binding.bindingState === 'pending' && !binding.attemptId && <Button disabled={busy} isLoading={reserveAttempt.isPending} onClick={() => reserveAttempt.mutate({ serverId, bindingId: binding.bindingId!, attemptId: attemptId.current }, {
          onSuccess: () => success(t('Pronto para verificar o servidor'), t('Verifique o Docker e siga as etapas de preparação exibidas abaixo.')),
          onError: (err) => fail(err, t('Não foi possível reservar a tentativa')),
        })}>{t('Continuar configuração')}</Button>}

        {binding?.bindingId && binding.attemptId && ((!blocked && ['reserved', 'ledger_ready', 'credential_staged'].includes(binding.attemptState ?? '')) || canCheckBlockedAccess) && <section aria-label={t('Acesso administrativo para esta etapa')} className="space-y-3 rounded-lg border border-slate-700 p-4">
          <h3 className="font-medium text-slate-100">{t('Usar SSH já cadastrado')}</h3>
          <p className="text-sm text-slate-300">{t('O painel usa a chave SSH já cadastrada, sem pedir que você a informe novamente. Primeiro, verifique se esse acesso possui a permissão administrativa necessária. Essa consulta não instala nada nem altera as permissões do servidor.')}</p>
          <Button variant="secondary" disabled={busy} isLoading={checkSavedAccess.isPending} onClick={() => {
            clearRoot();
            setUseAdditionalAccess(false);
            setAcceptedAction(null);
            setAccessInspection(null);
            checkSavedAccess.mutate({ serverId, bindingId: binding.bindingId!, attemptId: binding.attemptId! }, {
              onSuccess: result => setAccessInspection({ key: actionKey, status: result.status }),
              onError: err => {
                setAccessInspection({ key: actionKey, status: 'unavailable' });
                toastError(t('Não foi possível verificar o SSH cadastrado'), getApiErrorMessage(err));
              },
            });
          }}>{t('Verificar acesso SSH cadastrado')}</Button>
          {savedAccessStatus === 'ready' && <p role="status" className="text-sm text-emerald-300">{blocked
            ? t('O SSH cadastrado possui permissão administrativa e pode ser reutilizado nas ações autorizadas. Essa verificação não resolve a tentativa pendente nem libera a associação por si só.')
            : t('O SSH cadastrado possui a permissão necessária. Não é preciso informar senha ou chave novamente. Revise e autorize a ação abaixo; a permissão será conferida novamente antes da execução.')}</p>}
          {savedAccessStatus === 'unavailable' && <p role="status" className="text-sm text-amber-200">{t('Não foi possível confirmar a conexão ou suas permissões. Nenhuma etapa administrativa foi enviada. Confira o SSH cadastrado e atualize o estado antes de continuar.')}</p>}
          {additionalAccessRequired && blocked && !recoveryExpanded && <p role="status" className="text-sm text-amber-200">{t('O SSH cadastrado conecta ao servidor, mas não possui permissão administrativa. Nenhuma recuperação foi executada. Informar root agora não resolve automaticamente o resultado pendente; primeiro, analise a etapa indicada acima.')}</p>}
          {additionalAccessRequired && (!blocked || recoveryExpanded) && <>
            <p role="status" className="text-sm text-amber-200">{t('O usuário SSH cadastrado conecta ao servidor, mas não possui a permissão administrativa necessária para esta etapa. O painel não concede essa permissão automaticamente. Para continuar, informe um acesso root temporário; a conexão cadastrada será mantida.')}</p>
            <label className="flex items-start gap-2 text-sm text-slate-200">
              <input type="checkbox" checked={useAdditionalAccess} disabled={busy} onChange={e => {
                setUseAdditionalAccess(e.target.checked);
                clearRoot();
                setAcceptedAction(null);
              }} />
              {t('Informar acesso root temporário para esta etapa')}
            </label>
            {useAdditionalAccess && <>
              <RootAccessHelp keyOnly={(blocked && reviewMode === 'launch') || dockerStatus === 'DockerMissing'} />
              <Textarea label={t('Chave privada SSH já autorizada para root')} maskable rows={4} value={rootKey} onChange={e => setRootKey(e.target.value)} placeholder="-----BEGIN ... PRIVATE KEY-----" />
              {(!blocked || preparationExpanded) && dockerStatus !== 'DockerMissing' && <Input label={t('Senha atual do usuário root na VPS')} type="password" value={rootPassword} onChange={e => setRootPassword(e.target.value)} autoComplete="off" />}
            </>}
          </>}
        </section>}

        {recoverySubmitted && blocked && <p role="status" className="text-sm text-amber-200">{t('Uma recuperação já foi enviada para este estado. Atualize o estado e confira o resultado antes de qualquer nova ação; não reenvie a operação por tentativa.')}</p>}
        {recoveryExpanded && reviewMode === 'launch' && binding?.bindingId && binding.attemptId && <form className="space-y-3" onSubmit={event => {
          event.preventDefault();
          if (busy || recoverySubmitted || acceptedAction !== `recovery:${actionKey}`) return;
          const body = administrativeBody;
          if (!body || !('useSavedSshAccess' in body || 'rootPrivateKey' in body)) return;
          setRecoverySubmittedKey(actionKey);
          setAcceptedAction(null);
          reconcile.mutate({ serverId, bindingId: binding.bindingId!, attemptId: binding.attemptId!, body }, {
            onSuccess: result => {
              clearRoot();
              if (result.state === 'credential_staged') success(t('Reconciliação confirmada'), t('A execução anterior foi cercada. Nenhum agente foi iniciado.'));
              else warning(t('Resultado da associação não confirmado'), t('O resultado é incerto ou exige reconciliação. Não repita a operação. Preserve os recursos e atualize somente o estado.'));
            },
            onError: err => fail(err, t('Não foi possível reconciliar o agente')),
          });
        }}>
          <p className="text-sm text-amber-200">{t('A recuperação só é permitida se o lançamento anterior comprovadamente não chegou ao Docker. A operação cerca a execução antiga e preserva a credencial; não inicia o agente.')}</p>
          <label className="flex items-start gap-2 text-sm text-slate-200">
            <input type="checkbox" required checked={acceptedAction === `recovery:${actionKey}`} disabled={busy || recoverySubmitted} onChange={e => setAcceptedAction(e.target.checked ? `recovery:${actionKey}` : null)} />
            {t('Autorizo verificar e cercar o lançamento anterior sem iniciar o agente nem excluir recursos.')}
          </label>
          <Button type="submit" disabled={busy || recoverySubmitted || !administrativeBody || acceptedAction !== `recovery:${actionKey}`} isLoading={reconcile.isPending}>{t('Reconciliar lançamento não iniciado')}</Button>
        </form>}

        {preparationExpanded && binding?.bindingId && binding.attemptId && <form className="space-y-3" onSubmit={event => {
          event.preventDefault();
          if (busy || (reviewMode === 'prepare' && recoverySubmitted) || acceptedAction !== `preparation:${reviewMode}:${actionKey}` || !administrativeBody) return;
          const operation = reviewMode === 'confirm' ? confirmLedger : reconcileLedger;
          if (reviewMode === 'prepare') setRecoverySubmittedKey(actionKey);
          setAcceptedAction(null);
          operation.mutate({ serverId, bindingId: binding.bindingId!, attemptId: binding.attemptId!, body: administrativeBody }, {
            onSuccess: result => {
              clearRoot();
              if (result.state === 'ledger_ready') success(t('Preparação confirmada'), t('Os arquivos de controle foram verificados para esta tentativa. Continue com a credencial do agente; nenhum agente foi iniciado.'));
              else warning(t('Preparação ainda não confirmada'), t('Não houve confirmação suficiente para avançar. Preserve a tentativa e use a conferência sem alterações antes de qualquer nova execução.'));
            },
            onError: err => {
              if (getApiErrorCode(err) === 'server.agent_administrative_access_unconfirmed' || getApiErrorCode(err) === 'server.agent_ledger_terminal_unverified') setRecoverySubmittedKey(null);
              fail(err, t('Não foi possível confirmar a preparação'));
            },
          });
        }}>
          <p className="text-sm text-slate-300">{reviewMode === 'confirm'
            ? t('Esta ação apenas lê os arquivos de controle e atualiza o estado no painel se a identidade e a integridade forem confirmadas. Não cria arquivos, não instala e não inicia o agente.')
            : t('Esta ação pode criar os arquivos de controle ausentes, somente após comprovar que a execução antiga terminou e que o servidor reiniciou depois dela. Não remove cercas, não troca a tentativa, não instala nem inicia o agente.')}</p>
          <label className="flex items-start gap-2 text-sm text-slate-200">
            <input type="checkbox" required checked={acceptedAction === `preparation:${reviewMode}:${actionKey}`} disabled={busy} onChange={e => setAcceptedAction(e.target.checked ? `preparation:${reviewMode}:${actionKey}` : null)} />
            {reviewMode === 'confirm' ? t('Autorizo conferir os arquivos existentes e registrar o resultado no painel, sem alterar o servidor.') : t('Autorizo concluir os arquivos de controle desta tentativa somente após as verificações de segurança.')}
          </label>
          <Button type="submit" disabled={busy || !administrativeBody || (reviewMode === 'prepare' && recoverySubmitted) || acceptedAction !== `preparation:${reviewMode}:${actionKey}`} isLoading={reconcileLedger.isPending || confirmLedger.isPending}>{reviewMode === 'confirm' ? t('Confirmar conferência da preparação') : t('Confirmar conclusão da preparação')}</Button>
        </form>}

        {binding?.attemptState === 'reserved' && binding.bindingId && binding.attemptId && <>
          <p className="text-sm text-slate-400">{t('Inspecionar Docker consulta o servidor por SSH para verificar se o serviço está disponível. Não instala pacotes nem inicia o agente.')}</p>
          <Button variant="secondary" disabled={busy} isLoading={inspect.isPending} onClick={() => inspect.mutate({ serverId, bindingId: binding.bindingId!, attemptId: binding.attemptId! }, {
            onSuccess: (result) => { setDockerStatus(result.status); clearRoot(); setAcceptedAction(null); },
            onError: (err) => fail(err, t('Não foi possível inspecionar o Docker')),
          })}>{t('Inspecionar Docker')}</Button>
          {dockerStatus && <p className="text-sm text-slate-300">{t('Diagnóstico Docker:')} {dockerStatus}</p>}
          {dockerStatus === 'DockerMissing' && !blocked && (
            <form className="space-y-3" onSubmit={(event) => {
              event.preventDefault();
              if (acceptedAction !== `runtime:${actionKey}` || busy || blocked) return;
              const body = administrativeBody;
              if (!body || !('useSavedSshAccess' in body || 'rootPrivateKey' in body)) { toastError(t('Acesso administrativo inválido'), t('Verifique o acesso SSH cadastrado ou informe a chave root solicitada para esta etapa.')); return; }
              installRuntime.mutate({ serverId, bindingId: binding.bindingId!, attemptId: binding.attemptId!, body }, {
                onSettled: () => setAcceptedAction(null),
                onSuccess: (result) => {
                  clearRoot();
                  if (result.code === 'server.runtime_installed' || result.code === 'server.runtime_already_ready') {
                    setDockerStatus('DockerReady');
                    success(t('Runtime instalado'), t('O Docker foi confirmado. Isso ainda não cria o banco espelho nem baixa a imagem do agente.'));
                  } else if (result.code === 'server.runtime_unsupported') warning(t('Runtime não suportado'), t('Esta VPS não usa apt. A instalação automática não foi iniciada.'));
                  else warning(t('Instalação não confirmada'), t('O resultado exige reconciliação. Não repita automaticamente.'));
                },
                onError: (err) => fail(err, t('Não foi possível instalar o runtime')),
              });
            }}>
              <p className="text-sm text-slate-300">{t('Instalar runtime atualiza a lista de pacotes, instala o Docker da distribuição e pode habilitar e iniciar seu serviço. Usa o SSH cadastrado com permissão administrativa ou, se necessário, uma chave root temporária, além de acesso aos repositórios de pacotes. O Docker pode configurar regras de rede próprias no host. Esta etapa não baixa a imagem do agente nem cria bancos.')}</p>
              {acceptedAction !== `runtime:${actionKey}` && <p className="text-sm text-amber-200">{t('Para habilitar o botão desta etapa, confirme a autorização abaixo. Verificar o acesso SSH não autoriza alterações no servidor.')}</p>}
              <label className="flex items-start gap-2 text-sm text-slate-200">
                <input type="checkbox" required checked={acceptedAction === `runtime:${actionKey}`} onChange={e => setAcceptedAction(e.target.checked ? `runtime:${actionKey}` : null)} disabled={busy} />
                {t('Autorizo instalar e iniciar o serviço Docker neste servidor.')}
              </label>
              <Button type="submit" disabled={busy || !administrativeBody || acceptedAction !== `runtime:${actionKey}`} isLoading={installRuntime.isPending}>{t('Instalar runtime')}</Button>
            </form>
          )}
        </>}

        {binding?.bindingId && binding.attemptId && ['reserved', 'ledger_ready', 'credential_staged'].includes(binding.attemptState ?? '') && !blocked && (
          <form className="space-y-3" onSubmit={(event) => {
            event.preventDefault();
            if (acceptedAction !== actionKey || busy || blocked) return;
            const body = administrativeBody;
            if (!body) { toastError(t('Acesso administrativo inválido'), t('Verifique o acesso SSH cadastrado e informe acesso adicional somente se solicitado.')); return; }
            const input = { serverId, bindingId: binding.bindingId!, attemptId: binding.attemptId!, body };
            setAcceptedAction(null);
            const done = () => { clearRoot(); success(t('Etapa registrada'), t('Confira o estado antes de avançar. Isso ainda não comprova o agente ativo.')); };
            const incomplete = () => { clearRoot(); warning(t('Resultado da associação não confirmado'), t('O resultado é incerto ou exige reconciliação. Não repita a operação. Preserve os recursos e atualize somente o estado.')); };
            if (binding.attemptState === 'reserved') ledger.mutate(input, { onSuccess: (result) => result.state === 'ledger_ready' ? done() : incomplete(), onError: (err) => fail(err, t('Não foi possível preparar o registro')) });
            else if (binding.attemptState === 'ledger_ready') stage.mutate(input, { onSuccess: (result) => result.state === 'credential_staged' ? done() : incomplete(), onError: (err) => fail(err, t('Não foi possível distribuir a credencial')) });
            else launch.mutate(input, { onSuccess: (result) => {
              clearRoot();
              if (result.code === 'server.agent_image_unavailable') warning(t('Imagem indisponível'), t('Carregue a imagem aprovada no servidor e repita somente esta etapa. Nenhum container foi iniciado.'));
              else if (result.state === 'agent_launched') done();
              else incomplete();
            }, onError: (err) => fail(err, t('Não foi possível iniciar o agente')) });
          }}>
            <p className="text-sm text-slate-300">{preparationCopy?.description}</p>
            {acceptedAction !== actionKey && <p className="text-sm text-amber-200">{t('Para habilitar o botão desta etapa, confirme a autorização abaixo. Verificar o acesso SSH não autoriza alterações no servidor.')}</p>}
            <label className="flex items-start gap-2 text-sm text-slate-200">
              <input type="checkbox" required checked={acceptedAction === actionKey} onChange={e => setAcceptedAction(e.target.checked ? actionKey : null)} disabled={busy} />
              {preparationCopy?.acknowledgement}
            </label>
            <Button type="submit" disabled={busy || !administrativeBody || acceptedAction !== actionKey} isLoading={ledger.isPending || stage.isPending || launch.isPending}>
              {binding.attemptState === 'reserved' ? t('Preparar registro') : binding.attemptState === 'ledger_ready' ? t('Distribuir credencial') : t('Iniciar agente')}
            </Button>
          </form>
        )}

        {binding?.attemptState === 'agent_launched' && binding.bindingState === 'pending' && binding.bindingId && binding.attemptId && <div className="space-y-2">
          <p className="text-sm text-slate-300">{t('Ativar vínculo confirma a identidade do agente pelo túnel SSH e conclui a conexão deste servidor ao painel. Em seguida, você pode descobrir containers, cadastrar fontes e acompanhar a proteção de cada banco.')}</p>
          <Button disabled={busy} isLoading={activate.isPending} onClick={() => activate.mutate({ serverId, bindingId: binding.bindingId!, attemptId: binding.attemptId! }, {
            onSuccess: (result) => result.activated ? success(t('Agente associado'), t('Servidor conectado e identidade confirmada. Próximo passo: descubra os containers e cadastre as fontes que deseja gerenciar.')) : warning(t('Ativação não confirmada'), t('O vínculo exige reconciliação. Não repita automaticamente.')),
            onError: (err) => fail(err, t('Não foi possível ativar o agente')),
          })}>{t('Ativar vínculo')}</Button>
        </div>}

        </details>
        {binding?.bindingState === 'active' && binding.attemptState === 'verified' && <>
          <p role="status" className="text-sm text-slate-300">{t('Vínculo ativo no catálogo. A descoberta confirma o acesso atual sem alterar containers ou cadastrar fontes.')}</p>
          <Button variant="secondary" isLoading={discover.isPending} onClick={() => discover.mutate(serverId, {
            onSuccess: (result) => { const visible = result.containers.filter(item => isEngineAvailable(item.engine)); setContainers(visible); setDiscoveryCompleted(true); setSelectedContainer(visible[0]?.id ?? ''); success(t('Containers descobertos'), t('Nenhum container foi alterado.')); },
            onError: (err) => toastError(t('Não foi possível descobrir containers'), getApiErrorMessage(err)),
          })}>{t('Descobrir containers')}</Button>
          {discoveryCompleted && containers.length === 0 && <p role="status" className="text-sm text-slate-300">{t('Consulta concluída: nenhum banco criado pelo DunckOps foi encontrado neste servidor. A descoberta lista somente containers provisionados pelo painel; bancos que já existiam no servidor ainda não podem ser vinculados. O agente permanece conectado e nada foi alterado.')}</p>}
          {containers.length > 0 && <form className="space-y-3" onSubmit={(event) => {
            event.preventDefault();
            if (!selected || !projectId || !sourceName.trim()) return;
            register.mutate({
              projectId, containerId: selected.id, engine: selected.engine, scope: 'instance', databaseName: '',
              name: sourceName.trim(), serverId, credentials: username && password ? { username, password } : undefined,
            }, {
              onSuccess: () => { setPassword(''); success(t('Fonte registrada no servidor'), t('As próximas operações dessa fonte usam o agente deste servidor, não o agente global.')); },
              onError: (err) => { setPassword(''); toastError(t('Não foi possível registrar a fonte'), getApiErrorMessage(err)); },
            });
          }}>
            <p className="text-sm text-slate-400">{t('Registrar fonte vincula o container escolhido ao projeto e ao agente deste servidor, mantendo os dados no local atual. A configuração e o estado de backup e recuperação são acompanhados por fonte. As credenciais do banco, se informadas, são armazenadas de forma criptografada para operações posteriores.')}</p>
            <Select label={t('Container descoberto')} required showOptionalLabel={false} value={selectedContainer} onChange={(e) => setSelectedContainer(e.target.value)} options={containers.map(item => ({ value: item.id, label: `${item.name} · ${item.engine}` }))} />
            <Select label={t('Projeto')} required showOptionalLabel={false} value={projectId} onChange={(e) => setProjectId(e.target.value)} options={[{ value: '', label: t('Selecione um projeto') }, ...(projects.data?.items ?? []).map(item => ({ value: item.id, label: item.name }))]} />
            <Input label={t('Nome da fonte')} value={sourceName} onChange={(e) => setSourceName(e.target.value)} required />
            <Input label={t('Usuário do banco')} value={username} onChange={(e) => setUsername(e.target.value)} />
            <Input label={t('Senha do banco')} type="password" value={password} onChange={(e) => setPassword(e.target.value)} autoComplete="new-password" />
            <Button type="submit" disabled={register.isPending || selected?.engine === 'unknown'} isLoading={register.isPending}>{t('Registrar fonte neste servidor')}</Button>
            {selected?.engine === 'unknown' && <p className="text-sm text-amber-200">{t('A engine não foi reconhecida. Não registre esta imagem por suposição.')}</p>}
          </form>}
        </>}
        {binding?.bindingState === 'active' && <>
          <form className="space-y-3 border-t border-slate-700 pt-4" onSubmit={event => {
            event.preventDefault();
            relocate.mutate({ serverId, host: transportHost, port: Number(transportPort) }, {
              onSuccess: () => { setTransportHost(''); success(t('Endereço SSH verificado'), t('Identidade preservada; histórico e recursos não foram recriados.')); },
              onError: err => toastError(t('Endereço SSH não confirmado'), getApiErrorMessage(err)),
            });
          }}>
            <p className="text-sm text-slate-400">{t('Atualizar endereço testa a conexão SSH no novo IP e porta e verifica a identidade existente do servidor e do agente antes de salvar. Não move bancos, não migra o agente e não aceita outro servidor como substituto.')}</p>
            <Input id="agent-transport-host" label={t('Novo IP do servidor')} required value={transportHost} onChange={e => setTransportHost(e.target.value)} />
            <Input id="agent-transport-port" label={t('Porta SSH')} type="number" min={1} max={65535} required value={transportPort} onChange={e => setTransportPort(e.target.value)} />
            <Button type="submit" disabled={busy || relocate.isPending}>{t('Verificar identidade e atualizar endereço')}</Button>
          </form>
          <RemotePostgresPanel serverId={serverId} />
        </>}
        <Button variant="secondary" type="button" onClick={onClose}>{t('Fechar')}</Button>
      </CardContent>
    </Card>
  );
}
