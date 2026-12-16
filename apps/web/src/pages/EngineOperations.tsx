import { cassandraErrorMessage } from '../lib/cassandraErrors';
import { useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { Link } from 'react-router-dom';
import type { EngineOperationCommand, EngineOperationResponse, OperationEngine, PhysicalSnapshotCommand } from '@dunckops/contracts';
import { useMe } from '../hooks/useAuth';
import { useEngineOperation, useEngineOperationCapabilities, useEngineOperationSources } from '../hooks/useEngineOperations';
import { DatabaseConnectionDiagnostic } from '../components/DatabaseConnectionDiagnostic';
import { Card, CardContent, CardHeader, CardTitle } from '../components/ui/Card';
import { Button } from '../components/ui/Button';
import { Input } from '../components/ui/Input';
import { Select } from '../components/ui/Select';
import { t } from '../lib/i18n';
import { isEngineAvailable } from '../lib/engineAvailability';

type Field = 'sourceContainer' | 'replicaSet' | 'keyspace' | 'snapshotId' | 'collectionId' | 'targetTimeUtc' | 'targetContainer' | 'targetMemberHost' | 'secondaryDelaySecs' | 'delaySeconds';
type Operation = EngineOperationCommand['operation'] | 'physical-snapshot';
type Marker = 'keepTarget' | 'catchUp' | 'allowDataLoss' | 'allowReplicaSetReconfigure' | 'allowSourceNetworkAttachment' | 'allowBriefLocks';
type Schema = { label: string; fields: Field[]; credentials?: boolean; replication?: boolean; markers?: Marker[] };
const mysqlSchemas: Partial<Record<Operation, Schema>> = {
  'verify-restore': { label: 'Validar restauração isolada', fields: ['snapshotId'], credentials: true },
  restore: { label: 'Restaurar em alvo novo isolado', fields: ['snapshotId'], credentials: true, markers: ['keepTarget'] },
  'start-log-collection': { label: 'Iniciar coleta contínua de binlog', fields: ['snapshotId', 'sourceContainer'], credentials: true },
  'stop-log-collection': { label: 'Parar coleta de binlog própria', fields: ['collectionId'] },
  'restore-pitr': { label: 'Restaurar até corte UTC exclusivo', fields: ['snapshotId', 'collectionId', 'targetTimeUtc'], credentials: true, markers: ['keepTarget'] },
  'configure-standby': { label: 'Criar standby novo com atraso', fields: ['snapshotId', 'sourceContainer', 'delaySeconds'], credentials: true, replication: true, markers: ['allowSourceNetworkAttachment'] },
  'promote-standby': { label: 'Promover somente standby próprio', fields: ['targetContainer'], credentials: true, markers: ['catchUp', 'allowDataLoss'] },
};
const schemas: Record<OperationEngine, Partial<Record<Operation, Schema>>> = {
  mysql: mysqlSchemas,
  mariadb: mysqlSchemas,
  mongodb: {
    snapshot: { label: 'Capturar snapshot lógico', fields: ['sourceContainer', 'replicaSet'], credentials: true },
    'start-log-collection': { label: 'Iniciar coleta de oplog', fields: ['sourceContainer', 'replicaSet', 'snapshotId'], credentials: true },
    'stop-log-collection': { label: 'Parar e selar coleta', fields: ['collectionId'] },
    'verify-restore': { label: 'Validar restauração isolada', fields: ['snapshotId'] },
    'restore-pitr': { label: 'Ensaiar replay isolado até corte exclusivo', fields: ['snapshotId', 'collectionId', 'targetTimeUtc'] },
    'configure-standby': { label: 'Configurar atraso de secundário existente', fields: ['sourceContainer', 'replicaSet', 'targetContainer', 'targetMemberHost', 'secondaryDelaySecs'], credentials: true, markers: ['allowReplicaSetReconfigure'] },
  },
  cassandra: {
    snapshot: { label: 'Capturar snapshot do keyspace', fields: ['sourceContainer', 'keyspace'], credentials: true },
    'start-log-collection': { label: 'Iniciar coleta de commitlog', fields: ['sourceContainer', 'keyspace', 'snapshotId'], credentials: true },
    'stop-log-collection': { label: 'Parar e selar coleta', fields: ['collectionId'] },
    'verify-restore': { label: 'Validar restauração em node isolado', fields: ['snapshotId'] },
    'restore-pitr': { label: 'Ensaiar replay de commitlog até instante UTC inclusivo', fields: ['snapshotId', 'collectionId', 'targetTimeUtc'] },
  },
};
const physicalSchema: Schema = { label: 'Capturar e preparar snapshot físico de instância inteira', fields: ['sourceContainer'], credentials: true, markers: ['allowBriefLocks'] };
const fieldLabels: Record<Field, string> = {
  sourceContainer: 'Container de origem autorizado', replicaSet: 'Replica set não fragmentado', keyspace: 'Keyspace gerenciado', snapshotId: 'UUID do snapshot',
  collectionId: 'UUID da coleta selada (ou ativa para parar)', targetTimeUtc: 'Instante UTC (AAAA-MM-DDTHH:mm:ssZ)',
  targetContainer: 'Referência Docker do alvo dedicado próprio', targetMemberHost: 'Hostname do membro alvo (hostname:27017)',
  secondaryDelaySecs: 'Atraso MongoDB em segundos (0 a 86400)', delaySeconds: 'Atraso em segundos',
};
const consentLabels: Record<Marker, string> = {
  keepTarget: 'Reter alvo novo, somente leitura e sem rede externa; não promover para produção.',
  allowReplicaSetReconfigure: 'Autorizar alteração do atraso de secundário existente, hidden e sem voto. Inspecionar topologia antes de repetir em caso de falha.',
  catchUp: 'Remover atraso e aguardar watermark observado antes de promover. Não impede novas escritas na origem.',
  allowDataLoss: 'Aceitar explicitamente perda de dados caso alvo ainda esteja atrasado. Origem não será parada nem fenceada.',
  allowSourceNetworkAttachment: 'Autorizar anexação da origem a novo bridge interno exclusivo para standby e replicação TLS.',
  allowBriefLocks: 'Autorizar locks breves de backup/DDL e impacto de I/O para copiar e preparar instância inteira. Captura não valida restauração.',
};
const optionalMarkers: Marker[] = ['keepTarget', 'catchUp', 'allowDataLoss'];
const uuidPattern = '(?!00000000-0000-0000-0000-000000000000)[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}';
const engineLabels: Record<OperationEngine, string> = { mysql: 'MySQL', mariadb: 'MariaDB', mongodb: 'MongoDB (snapshot lógico)', cassandra: 'Apache Cassandra (snapshot de keyspace)' };
const reasonLabels: Record<string, string> = {
  'MULTI_ENGINE_OPERATIONS_ENABLED=false': 'Flag MULTI_ENGINE_OPERATIONS_ENABLED desativada.',
  'Transactions blocked; source and runtime eligibility checked by agent during execution': 'Transações bloqueadas. Agent verifica origem e runtime na execução.',
  'Source and runtime eligibility checked by agent during execution': 'Agent verifica origem e runtime na execução.',
};

function validUtcInput(value: string, engine: OperationEngine) {
  const pattern = engine === 'mysql' ? /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,6})?Z$/ : /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$/;
  const wholeSecond = value.replace(/\.\d+Z$/, 'Z');
  const date = Date.parse(wholeSecond);
  return pattern.test(value) && Number.isFinite(date) && new Date(date).toISOString().replace('.000Z', 'Z') === wholeSecond &&
    (engine !== 'mongodb' || (date / 1000 >= 0 && date / 1000 <= 4294967295));
}

export function EngineOperations() {
  const { data: me, isLoading } = useMe();
  const allowed = me?.member?.role === 'owner' || me?.member?.role === 'admin';
  if (isLoading) return <p className="p-6 text-slate-400">{t('Verificando acesso...')}</p>;
  if (!allowed) return <p role="alert" className="p-6 text-amber-300">{t('Operações disponíveis somente para administradores e proprietários.')}</p>;
  return <OperationsWorkspace key={me?.company?.id} companyId={me?.company?.id} />;
}

function OperationsWorkspace({ companyId }: { companyId?: string }) {
  const capabilities = useEngineOperationCapabilities(true, companyId);
  const sources = useEngineOperationSources(true, companyId);
  const [engine, setEngine] = useState<OperationEngine>('mysql');
  const [operation, setOperation] = useState<Operation | ''>('');
  const [pitrBoundary, setPitrBoundary] = useState<'utc' | 'cluster'>('utc');
  const [diagnostic, setDiagnostic] = useState(false);
  const [result, setResult] = useState<EngineOperationResponse | null>(null);
  const [error, setError] = useState('');
  const password = useRef<HTMLInputElement>(null);
  const username = useRef<HTMLInputElement>(null);
  const replicationUser = useRef<HTMLInputElement>(null);
  const replicationPassword = useRef<HTMLInputElement>(null);
  const inFlight = useRef<AbortController | null>(null);
  const execute = useEngineOperation();
  useEffect(() => () => { inFlight.current?.abort(); }, []);

  const capability = capabilities.data?.engines.find(item => item.engine === engine);
  const available = Object.entries(schemas[engine]).filter(([name]) => capability?.implementedOperations.includes(name));
  const physical = operation === 'physical-snapshot' && (engine === 'mysql' || engine === 'mariadb');
  const schema = physical ? physicalSchema : operation ? schemas[engine][operation] : undefined;
  const catalogSupported = !!schema && (physical || !!capability?.implementedOperations.includes(operation));
  const supported = !!schema && catalogSupported;
  const actorControl = operation === 'stop-log-collection';
  // Owned actor control still requires authenticated admin and agent ownership checks.
  const featureAvailable = operation === 'restore-pitr' ? capability?.pitrEnabled === true
    : operation === 'configure-standby' ? capability?.delayedStandbyEnabled === true : true;
  const canRun = supported && !capabilities.isError && !!capability && (actorControl || (featureAvailable && (physical
    ? capability.physicalSnapshotsEnabled === true
    : capability.enabled && capability.ready)));
  const containers = (sources.data?.sources ?? []).filter(source => source.engine === engine);
  const numericLimits: Partial<Record<Field, [number, number]>> = {
    secondaryDelaySecs: [0, 86400], delaySeconds: [1, 86400],
  };
  const credentialLabel = (engine === 'mysql' || engine === 'mariadb') && operation === 'promote-standby'
      ? 'Usuário admin com acesso ao standby e à origem'
      : (engine === 'mysql' || engine === 'mariadb') && ['restore', 'verify-restore', 'restore-pitr', 'configure-standby'].includes(operation)
        ? 'Usuário admin do servidor restaurado' : 'Usuário da origem';

  const clearSelection = (next: OperationEngine) => {
    if (inFlight.current) return;
    if (password.current) password.current.value = '';
    if (replicationPassword.current) replicationPassword.current.value = '';
    setEngine(next); setOperation(''); setPitrBoundary('utc'); setResult(null); setError('');
  };

  const handleSubmit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!canRun || inFlight.current || !schema) return;
    const form = event.currentTarget;
    const text = (name: string) => (form.elements.namedItem(name) as HTMLInputElement | HTMLSelectElement)?.value.trim() ?? '';
    const checked = (name: string) => (form.elements.namedItem(name) as HTMLInputElement)?.checked ?? false;
    if ((schema.markers ?? []).some(marker => !optionalMarkers.includes(marker) && !checked(marker))) {
      setError(t('Marque cada consentimento operacional obrigatório desta ação.')); return;
    }
    if (schema.fields.some(field => numericLimits[field] && (!Number.isInteger(Number(text(field))) ||
      Number(text(field)) < numericLimits[field]![0] || Number(text(field)) > numericLimits[field]![1]))) {
      setError(t('Informe intervalo e atraso inteiros dentro dos limites indicados.')); return;
    }
    const timeoutMinutes = Number(text('timeoutMinutes'));
    if (!Number.isInteger(timeoutMinutes) || timeoutMinutes < 1 || timeoutMinutes > 120) {
      setError(t('Limite de espera deve ser inteiro de 1 a 120 minutos.')); return;
    }
    const sourceContainer = text('sourceContainer');
    const targetContainer = text('targetContainer');
    if (schema.fields.includes('sourceContainer') && !containers.some(item => item.id === sourceContainer)) return;
    if (schema.fields.includes('targetContainer') && (targetContainer === sourceContainer ||
      (engine === 'mongodb' && !containers.some(item => item.id === targetContainer)) ||
      !/^[A-Za-z0-9][A-Za-z0-9_.-]{0,127}$/.test(targetContainer))) {
      setError(t('Informe alvo próprio diferente da origem. Ownership, labels e topologia serão verificados pelo servidor.')); return;
    }
    const targetTimeUtc = text('targetTimeUtc');
    if (operation === 'restore-pitr' && (engine !== 'mongodb' || pitrBoundary === 'utc') && !validUtcInput(targetTimeUtc, engine)) {
      setError(t('Informe UTC válido com sufixo Z. Esta interface usa segundos inteiros; MySQL admite até seis casas de microssegundos.')); return;
    }
    const targetClusterTime = { seconds: Number(text('clusterSeconds')), increment: Number(text('clusterIncrement')) };
    if (engine === 'mongodb' && operation === 'restore-pitr' && pitrBoundary === 'cluster' &&
      !Object.values(targetClusterTime).every(value => Number.isInteger(value) && value >= 0 && value <= 4294967295)) {
      setError(t('ClusterTime exige seconds e increment inteiros de 0 a 4294967295.')); return;
    }
    const credentials = { username: username.current?.value ?? '', password: password.current?.value ?? '' };
    let command: EngineOperationCommand | PhysicalSnapshotCommand;
    if (engine === 'mysql' || engine === 'mariadb') {
      switch (operation) {
        case 'physical-snapshot': command = { engine, operation, parameters: { sourceContainer, ...credentials, allowBriefLocks: true } }; break;
        case 'verify-restore': command = { engine, operation, parameters: { snapshotId: text('snapshotId'), ...credentials } }; break;
        case 'restore': command = { engine, operation, parameters: { snapshotId: text('snapshotId'), ...credentials, keepTarget: checked('keepTarget') } }; break;
        case 'start-log-collection': command = { engine, operation, parameters: { snapshotId: text('snapshotId'), sourceContainer, ...credentials } }; break;
        case 'stop-log-collection': command = { engine, operation, parameters: { collectionId: text('collectionId') } }; break;
        case 'restore-pitr': command = { engine, operation, parameters: { snapshotId: text('snapshotId'), collectionId: text('collectionId'), targetTimeUtc, ...credentials, keepTarget: checked('keepTarget') } }; break;
        case 'configure-standby': {
          const replicationSecret = replicationPassword.current?.value ?? '';
          if (new TextEncoder().encode(replicationSecret).length > (engine === 'mysql' ? 32 : 96)) {
            setError(t('Senha de replicação excede limite UTF-8: 32 bytes MySQL, 96 bytes MariaDB.')); return;
          }
          command = { engine, operation, parameters: { snapshotId: text('snapshotId'), sourceContainer, ...credentials,
            replicationUser: replicationUser.current?.value ?? '', replicationPassword: replicationSecret,
            delaySeconds: Number(text('delaySeconds')), allowSourceNetworkAttachment: true } }; break;
        }
        case 'promote-standby': command = { engine, operation, parameters: { targetContainer, ...credentials, catchUp: checked('catchUp'), allowDataLoss: checked('allowDataLoss') } }; break;
        default: return;
      }
    } else if (engine === 'cassandra') {
      switch (operation) {
        case 'snapshot': command = { engine, operation, parameters: { sourceContainer, keyspace: text('keyspace'), ...credentials } }; break;
        case 'start-log-collection': command = { engine, operation, parameters: { sourceContainer, keyspace: text('keyspace'), ...credentials, snapshotId: text('snapshotId') } }; break;
        case 'stop-log-collection': command = { engine, operation, parameters: { collectionId: text('collectionId') } }; break;
        case 'verify-restore': command = { engine, operation, parameters: { snapshotId: text('snapshotId') } }; break;
        case 'restore-pitr': command = { engine, operation, parameters: { snapshotId: text('snapshotId'), collectionId: text('collectionId'), targetTimeUtc } }; break;
        default: return;
      }
    } else {
      switch (operation) {
        case 'snapshot': command = { engine, operation, parameters: { sourceContainer, replicaSet: text('replicaSet'), ...credentials } }; break;
        case 'start-log-collection': command = { engine, operation, parameters: { sourceContainer, replicaSet: text('replicaSet'), ...credentials, snapshotId: text('snapshotId') } }; break;
        case 'stop-log-collection': command = { engine, operation, parameters: { collectionId: text('collectionId') } }; break;
        case 'verify-restore': command = { engine, operation, parameters: { snapshotId: text('snapshotId') } }; break;
        case 'restore-pitr': command = { engine, operation, parameters: {
          snapshotId: text('snapshotId'), collectionId: text('collectionId'),
          ...(pitrBoundary === 'utc' ? { targetTimeUtc } : { targetClusterTime }),
        } }; break;
        case 'configure-standby': command = { engine, operation, parameters: { sourceContainer, replicaSet: text('replicaSet'), ...credentials, targetContainer, targetMemberHost: text('targetMemberHost'), secondaryDelaySecs: Number(text('secondaryDelaySecs')), allowReplicaSetReconfigure: true } }; break;
        default: return;
      }
    }
    if (password.current) password.current.value = '';
    if (username.current) username.current.value = '';
    if (replicationPassword.current) replicationPassword.current.value = '';
    if (replicationUser.current) replicationUser.current.value = '';
    credentials.password = '';
    credentials.username = '';
    // Consent is per request, never retained as permission for the next execution.
    for (const marker of schema.markers ?? []) {
      const input = form.elements.namedItem(marker) as HTMLInputElement | null;
      if (input) input.checked = false;
    }
    const controller = new AbortController();
    inFlight.current = controller;
    const deadline = window.setTimeout(() => controller.abort(), timeoutMinutes * 60000);
    setResult(null); setError('');
    try {
      await execute.run(command, controller.signal, timeoutMinutes, response => {
        if (inFlight.current === controller) {
          setResult(response);
          if (['queued', 'executing', 'recovering', 'reserving', 'native_completed', 'publishing'].includes(response.state)) setError('');
          else if (!['completed', 'prepared', 'validated', 'running', 'collecting', 'stopped', 'standby', 'promoted'].includes(response.state)) {
            setError((engine === 'cassandra' ? cassandraErrorMessage(response.details && typeof response.details === 'object' && !Array.isArray(response.details) ? response.details.code : undefined) : undefined) ?? t('Servidor não confirmou sucesso. Consulte estado e código sanitizado. Timeout ou falha pode deixar execução ou recursos ativos; inspecione antes de repetir.'));
          }
        }
      });
    } catch (error) {
      if (error instanceof Error && error.message === 'registered_source_required') {
        setError(t('Registre uma única origem correspondente ao container e ao banco antes de capturar. Nenhum job foi enviado.'));
      } else if (error instanceof Error && error.message === 'registered_source_storage_required') {
        setError(t('Ative a origem registrada e configure seu storage antes de capturar. Nenhum job foi enviado.'));
      } else {
        setError(t('Resposta indisponível ou espera cancelada. A operação pode continuar no servidor; inspecione recursos, coleta e topologia antes de repetir. Não há repetição automática.'));
      }
    } finally {
      window.clearTimeout(deadline);
      if ('password' in command.parameters) { command.parameters.password = ''; command.parameters.username = ''; }
      if ('replicationPassword' in command.parameters) { command.parameters.replicationPassword = ''; command.parameters.replicationUser = ''; }
      if (inFlight.current === controller) inFlight.current = null;
    }
  };

  return <div className="space-y-6 p-4 md:p-6">
    <header className="space-y-2">
      <h1 className="text-2xl font-semibold text-slate-100">{t('Operações nativas por engine')}</h1>
      <p className="max-w-4xl text-sm text-slate-400">{t('Operações manuais isoladas. Não alteram cadastro de bancos, agendamentos ou suporte publicado. Capturado/preparado não significa restauração validada, integridade certificada ou PITR de produção.')}</p>
      <Link className="inline-block text-sm text-primary-300 underline md:hidden" to="/dashboard">{t('Voltar ao painel')}</Link>
    </header>
    <div className="flex flex-wrap gap-3">
      <Button variant="secondary" disabled={execute.isPending || capabilities.isFetching} onClick={() => { void capabilities.refetch(); void sources.refetch(); }}>{t('Atualizar capacidades e origens')}</Button>
      <Button variant="secondary" disabled={execute.isPending} onClick={() => setDiagnostic(!diagnostic)}>{t('Diagnosticar banco')}</Button>
    </div>
    {diagnostic && <DatabaseConnectionDiagnostic key={engine} initialEngine={engine} onClose={() => setDiagnostic(false)} />}
    {capabilities.isLoading && <p className="text-slate-400">{t('Consultando capacidades...')}</p>}
    {capabilities.isError && <p role="alert" className="text-amber-300">{t('Capacidades indisponíveis. Nenhuma operação habilitada; confira integração e sessão.')}</p>}
    <div className="grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
      {(capabilities.data?.engines ?? []).filter(item => isEngineAvailable(item.engine) && Object.hasOwn(schemas, item.engine)).map(item => <button
        key={item.engine} type="button" disabled={execute.isPending} aria-pressed={engine === item.engine} onClick={() => clearSelection(item.engine)}
        className={`min-w-0 rounded-lg border p-4 text-left disabled:opacity-50 ${engine === item.engine ? 'border-primary-400 bg-primary-500/10' : 'border-white/10 bg-slate-950/40'}`}>
        <span className="block font-semibold text-slate-100">{t(engineLabels[item.engine])}</span>
        <span className="mt-2 block text-xs text-amber-300">{t('Perfil documentado')}</span>
        <span className="mt-2 block text-xs text-slate-400">{item.enabled ? t('Flag ativada') : t('Flag desativada')}</span>
        <span className="mt-1 block text-xs text-slate-400">{item.ready ? t('Servidor permite a solicitação; elegibilidade ainda será verificada') : t('Não pronto para produção')}</span>
        {item.reason && <span className="mt-2 block break-words text-xs text-amber-200">{t('Motivo informado pelo servidor')}: {t(reasonLabels[item.reason] ?? 'Há restrição informada pelo servidor; confira configuração com operador.')}</span>}
      </button>)}
    </div>
    <Card>
      <CardHeader><CardTitle>{t('Escopo e estado das implementações')}</CardTitle></CardHeader>
      <CardContent className="overflow-x-auto">
        <table className="w-full text-left text-xs text-slate-300">
          <thead className="text-slate-400"><tr><th className="p-2">{t('Engine')}</th><th className="p-2">{t('Escopo da captura')}</th><th className="p-2">{t('Operações no catálogo atual')}</th><th className="p-2">{t('Estado')}</th></tr></thead>
          <tbody>{(capabilities.data?.engines ?? []).filter(item => isEngineAvailable(item.engine) && Object.hasOwn(schemas, item.engine)).map(item => <tr key={item.engine} className="border-t border-white/10 align-top">
            <td className="p-2">{t(engineLabels[item.engine])}</td>
            <td className="p-2">{t(item.engine === 'mongodb' ? 'Dump lógico completo com oplog; replica set não fragmentado' : item.engine === 'cassandra' ? 'Snapshot de um keyspace (sstables por tabela); node único' : 'Snapshot físico da instância inteira, todos os bancos')}</td>
            <td className="p-2 break-words">{item.implementedOperations.filter(name => Object.hasOwn(schemas[item.engine], name)).join(', ') || t('Nenhuma anunciada')}</td>
            <td className="p-2">{t('Limitado ao perfil documentado')}</td>
          </tr>)}</tbody>
        </table>
      </CardContent>
    </Card>
    <Card>
      <CardHeader><CardTitle>{t('Escopo e limites')}</CardTitle></CardHeader>
      <CardContent className="space-y-3 text-sm text-slate-400">
        {(engine === 'mysql' || engine === 'mariadb') && <>
          <p>{t('Instância inteira: restore/PITR cria alvo novo isolado, TLS e somente leitura. PITR usa corte UTC exclusivo, transações completas ROW/CRC32/InnoDB e cobertura selada; DDL, XA e eventos fora do perfil são rejeitados. Coleta ativa não comprova cobertura.')}</p>
          <p>{t('Standby cria alvo novo e bridge interno, com consentimento para anexar origem à rede. Senha de replicação persiste nos metadados nativos do alvo: proteja volume. Promoção atua somente em standby próprio, não para nem fenceia origem; operador deve quiescer escritas e planejar cutover. Timeout pode deixar promoção parcial.')}</p>
          <p>{t('Captura física tem rota e flag próprias. Use UUID do snapshot preparado retornado pela captura para validar, restaurar, coletar logs ou configurar standby. Preparado não significa restore validado.')}</p>
        </>}
        {engine === 'mongodb' && <>
          <p>{t('Snapshot lógico mongodump com oplog, não snapshot físico. Exige PRIMARY de replica set não fragmentado. Transações e registros de retryable writes são bloqueados; não altere produção para contornar essa restrição.')}</p>
          <p>{t('Coleta iniciada não comprova cobertura. Pare e sele coleta antes do replay. Corte MongoDB exclusivo: somente entradas < target são reproduzidas; entrada no timestamp exato e posteriores ficam excluídas. UTC exige segundos inteiros sem frações, mapeia para (segundos, 0) e exclui todos os incrementos daquele segundo. ClusterTime distingue escritas dentro do segundo, mas seu incremento também é exclusivo.')}</p>
          <p>{t('Intervalo aceito: baseLastClusterTime < target <= collectedLastClusterTime. Alvo igual à base é rejeitado; replay não desfaz último registro já incluído na base. Para incluir escrita desejada, escolha limite coberto estritamente posterior a ela. Não há conversão automática do texto UTC. Alvo de restauração é descartável e destruído após validação. Standby apenas altera atraso de secundário existente, hidden e sem voto; não cria nem promove membros.')}</p>
        </>}
        {engine === 'cassandra' && <>
          <p>{t("Para anunciar cobertura PITR são necessários pelo menos dois segmentos fechados de commitlog. Bancos com poucas escritas podem aguardar bastante tempo até haver cobertura.")}</p>
          <p>{t('O corte PITR usa writetime. Timestamps fornecidos pelo cliente, inclusive USING TIMESTAMP, ou relógios incorretos podem posicionar escritas antes ou depois do alvo. O guardrail do perfil gerenciado reduz esse risco, mas não substitui relógios sincronizados.')}</p>
          <p>{t('A cobertura anunciada fica um segmento selado atrás (mtime de N-1, truncado para segundos inteiros). Counters não são suportados. Truncamento, mudança de schema ou restart encerram a cadeia; a proteção inicial autorizada agenda uma nova base.')}</p>
          <p>{t('Snapshot do keyspace via nodetool flush + snapshot: consistente por tabela, não atômico entre tabelas. Exige Apache Cassandra 5.0 em node único criado pelo DunckOps. Views materializadas, triggers e funções definidas pelo usuário são rejeitadas.')}</p>
          <p>{t('A validação sobe um node descartável sem rede, recria o schema com os IDs originais das tabelas (schema.cql), importa as sstables (nodetool import) e compara o digest do conjunto de dados. O node é sempre destruído.')}</p>
          <p>{t('Coleta move segmentos de commitlog fechados para uma cadeia selada. Segmentos só fecham ao encher (8 MiB): o RPO depende desse fechamento. Alteração de schema, segmento perdido ou arquivo pulado por limite de espaço encerram a coleta; faça novo snapshot. Corte PITR inclusivo por writetime: mutações com timestamp até o instante (segundos inteiros) são reproduzidas. Intervalo aceito: fim do snapshot < alvo <= cobertura selada.')}</p>
        </>}
        <p>{t('Credenciais são enviadas somente na execução, sem armazenamento local ou cache de consulta. Use HTTPS ou transporte local confiável. Dados de backup exigem proteção e retenção administradas pelo operador.')}</p>
        {capability && !capability.enabled && <p className="text-amber-200">{t('Flag desativada: coletores próprios ainda podem ser interrompidos. Empresa/administrador devem estar ativos e agent verifica ownership. Isto não autoriza novas operações nem contorna autenticação.')}</p>}
      </CardContent>
    </Card>
    {(engine === 'mysql' || engine === 'mariadb') && <Card>
      <CardHeader><CardTitle>{t('Captura física separada')}</CardTitle></CardHeader>
      <CardContent className="space-y-3 text-sm text-slate-400">
        <p>{t('A captura física usa job durável, catálogo e publicação criptografada no storage da origem registrada. Exige PHYSICAL_SNAPSHOTS_ENABLED e origem compatível; captura preparada não certifica restauração.')}</p>
        <p className="text-amber-200">{capability?.physicalSnapshotsEnabled === true ? t('Catálogo informa flag física ativada; elegibilidade local ainda será validada.') : capability?.physicalSnapshotsEnabled === false ? t('Catálogo informa flag física desativada.') : t('Disponibilidade física não informada pelo catálogo. Envio bloqueado até backend publicar physicalSnapshotsEnabled.')}</p>
        <Button variant="secondary" disabled={execute.isPending} onClick={() => { if (password.current) password.current.value = ''; if (replicationPassword.current) replicationPassword.current.value = ''; setOperation('physical-snapshot'); setResult(null); setError(''); }}>{t('Abrir formulário de captura física')}</Button>
      </CardContent>
    </Card>}
    <Card>
      <CardHeader><CardTitle>{physical ? t('Capturar snapshot físico pela rota separada') : t('Executar operação manual')}</CardTitle></CardHeader>
      <CardContent>
        <Select label={t('Operação implementada pelo servidor')} value={physical ? '' : operation} disabled={execute.isPending}
          options={[{ value: '', label: t('Selecione uma operação') }, ...available.map(([value, item]) => ({ value, label: t(item!.label) }))]}
          onChange={event => { if (password.current) password.current.value = ''; if (replicationPassword.current) replicationPassword.current.value = ''; setOperation(event.target.value as Operation | ''); setPitrBoundary('utc'); setResult(null); setError(''); }} />
        {!available.length && <p className="mt-3 text-sm text-amber-300">{t('Nenhuma operação com formulário compatível foi anunciada pelo servidor.')}</p>}
        {supported && schema && <form key={`${engine}/${operation}`} onSubmit={handleSubmit} autoComplete="off" className="mt-5 space-y-4">
          {['physical-snapshot', 'snapshot'].includes(operation) && <p role="note" className="text-sm text-slate-300">{t('Capturas exigem origem registrada com storage configurado. O job só conclui após publicar os arquivos no storage; fechar esta página não cancela o job. Restauração deve ser validada separadamente.')}</p>}
          <fieldset disabled={execute.isPending} className="grid min-w-0 gap-4 md:grid-cols-2">
            {engine === 'mongodb' && operation === 'restore-pitr' && <Select label={t('Limite exclusivo do replay')} aria-label={t('Limite exclusivo do replay')}
              value={pitrBoundary} onChange={event => setPitrBoundary(event.target.value as 'utc' | 'cluster')}
              options={[{ value: 'utc', label: t('UTC: início do segundo, todos os incrementos excluídos') }, { value: 'cluster', label: t('BSON clusterTime exato exclusivo: recomendado') }]} />}
            {schema.fields
              .filter(field => field !== 'targetTimeUtc' || engine !== 'mongodb' || pitrBoundary === 'utc')
              .map(field => field === 'sourceContainer' || (field === 'targetContainer' && engine === 'mongodb') ? <Select
              key={field} name={field} label={t(fieldLabels[field])} aria-label={t(fieldLabels[field])} required
              options={[{ value: '', label: t('Selecione container autorizado') }, ...containers.map(source => ({ value: source.id, label: `${source.name} (${source.image})` }))]} /> : <Input
              key={field} name={field} label={t(fieldLabels[field])} aria-label={t(fieldLabels[field])} required
              type={numericLimits[field] ? 'number' : 'text'}
              min={numericLimits[field]?.[0]} max={numericLimits[field]?.[1]} step={numericLimits[field] ? 1 : undefined}
              tooltip={field === 'delaySeconds' ? t('1 a 86400 segundos; delay confirmado não é garantia de HA.') : undefined}
              maxLength={field === 'targetContainer' ? 128 : 256}
              pattern={field === 'snapshotId' || field === 'collectionId' ? uuidPattern : field === 'keyspace' ? '[A-Za-z][A-Za-z0-9_]{0,47}' : field === 'targetContainer' ? '[A-Za-z0-9][A-Za-z0-9_.\\-]{0,127}' : field === 'targetTimeUtc' ? `\\d{4}-\\d{2}-\\d{2}T\\d{2}:\\d{2}:\\d{2}${engine === 'mysql' ? '(\\.\\d{1,6})?' : ''}Z` : undefined} />)}
            {engine === 'mongodb' && operation === 'restore-pitr' && pitrBoundary === 'cluster' && <>
              <Input name="clusterSeconds" label={t('ClusterTime: seconds (uint32)')} aria-label={t('ClusterTime: seconds (uint32)')} type="number" min={0} max={4294967295} step={1} required />
              <Input name="clusterIncrement" label={t('ClusterTime: increment (uint32)')} aria-label={t('ClusterTime: increment (uint32)')} type="number" min={0} max={4294967295} step={1} required />
            </>}
            {schema.credentials && <>
              <Input ref={username} label={t(credentialLabel)} aria-label={t(credentialLabel)} required maxLength={physical ? 128 : 256} autoComplete="off" />
              <Input ref={password} label={t('Senha transitória')} aria-label={t('Senha transitória')} type="password" required maxLength={4096} autoComplete="new-password" />
            </>}
            {schema.replication && <>
              <Input ref={replicationUser} label={t('Usuário separado de replicação')} aria-label={t('Usuário separado de replicação')} required maxLength={256} autoComplete="off" />
              <Input ref={replicationPassword} label={t('Senha de replicação (persiste no alvo nativo)')} aria-label={t('Senha de replicação')} type="password" required maxLength={engine === 'mysql' ? 32 : 96} autoComplete="new-password" />
            </>}
            <Input name="timeoutMinutes" label={t('Limite de espera em minutos (1 a 120)')} aria-label={t('Limite de espera em minutos (1 a 120)')} type="number" min={1} max={120} step={1} defaultValue={65} required />
            {(schema.markers ?? []).map(marker => <label key={marker} className="flex items-start gap-2 text-sm text-slate-300 md:col-span-2"><input type="checkbox" name={marker} required={!optionalMarkers.includes(marker)} /><span>{t(consentLabels[marker])}</span></label>)}
          </fieldset>
          {schema.fields.some(field => field === 'sourceContainer' || field === 'targetContainer') && <p className="text-xs text-slate-400">{t('Origens filtradas pelo backend para esta empresa. Referência manual de alvo não comprova labels, vazio, versão ou ownership; servidor verifica tudo antes de agir.')} {sources.isError ? t('Lista de origens indisponível.') : containers.length === 0 ? t('Nenhum container de origem autorizado encontrado.') : ''}</p>}
          {!canRun && <p role="status" className="text-sm text-amber-300">{t('Execução bloqueada por configuração ou prontidão do perfil selecionado.')}</p>}
          {actorControl && <p role="status" className="text-sm text-amber-200">{t('Controle exclusivo de ator próprio: não exige flag ativa. Backend continua exigindo empresa/admin ativos e ownership verificado pelo agent. Não executa restauração, promoção ou consulta arbitrária.')}</p>}
          <p className="text-xs text-amber-200">{t('Cancelar encerra apenas espera HTTP; execução pode continuar. Perda de resposta ou timeout exige inspeção manual antes de repetir. Sair da página também cancela espera. Prazo do servidor/proxy pode ser menor.')}</p>
          <div className="flex flex-wrap gap-3">
            <Button type="submit" disabled={!canRun || execute.isPending}>{execute.isPending ? t('Aguardando resposta...') : t('Executar uma vez')}</Button>
            {execute.isPending && <Button type="button" variant="secondary" onClick={() => inFlight.current?.abort()}>{t('Cancelar espera')}</Button>}
          </div>
        </form>}
        {error && <p role="alert" className="mt-4 text-sm text-amber-300">{error}</p>}
      </CardContent>
    </Card>
    {result && <Card>
      <CardHeader><CardTitle>{t('Resultado informado pelo servidor')}</CardTitle></CardHeader>
      <CardContent className="min-w-0 space-y-3">
        <dl className="grid gap-3 text-sm sm:grid-cols-2">
          <div><dt className="text-slate-400">{t('UUID da operação')}</dt><dd className="break-all font-mono text-slate-200">{result.operationId}</dd></div>
          <div><dt className="text-slate-400">{t('Estado técnico')}</dt><dd className="break-all text-slate-200">{result.state}</dd></div>
          <div><dt className="text-slate-400">{t('Engine / operação')}</dt><dd className="text-slate-200">{result.engine} / {result.operation}</dd></div>
        </dl>
        <p className="text-sm text-amber-200">{t('Estado depende da operação: captura concluída, prepared e snapshot_verified não comprovam restauração. running apenas inicia coleta; stopped não comprova cobertura. Ensaio de restauração e validated são evidências limitadas, não certificação de integridade ou recuperabilidade de produção.')}</p>
        <details><summary className="cursor-pointer text-sm text-primary-300">{t('Detalhes JSON somente leitura (sanitizados pelo backend)')}</summary>
          <pre className="mt-3 max-h-96 overflow-auto whitespace-pre-wrap break-all rounded-lg bg-slate-950 p-4 text-xs text-slate-300">{JSON.stringify(result.details, null, 2)}</pre>
        </details>
      </CardContent>
    </Card>}
  </div>;
}
