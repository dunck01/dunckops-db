import { useState } from 'react';
import {
  Database,
  ShieldCheck,
  Zap,
  Clock,
  Layers,
  CheckCircle2,
  AlertCircle,
  FileCode2,
  Terminal,
  Activity,
  ArrowRight,
  RefreshCw,
  Server
} from 'lucide-react';
import { Button } from './ui/Button';
import { t } from '../lib/i18n';
import { advertisedEngines } from '../lib/engineAvailability';

export type SupportedEngine = 'postgresql' | 'mysql' | 'mariadb' | 'mongodb' | 'cassandra';

interface EngineInfo {
  id: SupportedEngine;
  name: string;
  badge: string;
  category: string;
  accentColor: string;
  accentBorder: string;
  accentBg: string;
  accentText: string;
  description: string;
  captureMechanism: string;
  pitrGranularity: string;
  isolationMode: string;
  delayedStandbySupport: string;
  keySpecs: { label: string; value: string }[];
  terminalLog: string[];
  features: string[];
}

export const ENGINES_DATA: Record<SupportedEngine, EngineInfo> = {
  postgresql: {
    id: 'postgresql',
    name: 'PostgreSQL',
    badge: 'PITR com WAL · banco espelho',
    category: 'Relacional',
    accentColor: '#3b82f6',
    accentBorder: 'border-blue-500/40',
    accentBg: 'bg-blue-500/10',
    accentText: 'text-blue-400',
    description: 'Backup-base com WAL-G, arquivamento contínuo de WAL e PITR liberado só quando a cobertura é comprovada. Também tem branches, banco espelho com atraso e criptografia opcional dos backups.',
    captureMechanism: 'Backup-base com WAL-G e arquivamento contínuo de WAL, com manifestos SHA-256 e checksum de cada segmento.',
    pitrGranularity: 'Qualquer horário UTC dentro da janela comprovada (base, timeline e LSN com WAL contínuo e verificado).',
    isolationMode: 'Restaura em banco novo ou branch isolado; a produção nunca é sobrescrita.',
    delayedStandbySupport: 'Banco espelho que aplica o WAL com atraso de 5 min a 24 h, para congelar antes de um erro chegar nele.',
    keySpecs: [
      { label: 'Versões', value: 'PostgreSQL 14 a 19' },
      { label: 'Integridade', value: 'SHA-256 + manifesto' },
      { label: 'Restore', value: 'Banco novo ou branch' },
      { label: 'Criptografia', value: 'Backups e WAL (opcional)' }
    ],
    terminalLog: [
      '[exemplo] Backup-base concluído e verificado (6 artefatos)',
      '[exemplo] WAL arquivado e conferido: janela de PITR até 14:32 UTC',
      '[exemplo] Validação de restore em clone isolado: 42 tabelas lidas',
      '[exemplo] Nenhuma lacuna na cadeia de WAL'
    ],
    features: [
      'Detecção de lacunas no WAL e RPO observado',
      'Validação de restore em clone temporário',
      'Branches para testar sem tocar na produção',
      'Banco espelho com atraso'
    ]
  },
  mysql: {
    id: 'mysql',
    name: 'MySQL',
    badge: 'PITR com binlog',
    category: 'Relacional',
    accentColor: '#f97316',
    accentBorder: 'border-amber-500/40',
    accentBg: 'bg-amber-500/10',
    accentText: 'text-amber-400',
    description: 'Snapshot físico verificado com Percona XtraBackup e coleta contínua de binlog. A janela de recuperação aparece no painel e o restore vai para um banco novo, com prova de que os dados batem.',
    captureMechanism: 'Snapshot físico (Percona XtraBackup) restaurado em ambiente isolado para verificação, mais coleta contínua de binlog.',
    pitrGranularity: 'Qualquer instante UTC dentro da janela, com corte exclusivo: transações confirmadas naquele instante ou depois não entram.',
    isolationMode: 'Restaura em banco MySQL novo e já protegido; a origem não é alterada.',
    delayedStandbySupport: 'Não oferecido para MySQL; use o restore para um instante dentro da janela.',
    keySpecs: [
      { label: 'Versões', value: 'Banco novo: 8.4 · cópia: 8.0 e 8.4' },
      { label: 'Integridade', value: 'Snapshot verificado' },
      { label: 'Restore', value: 'Banco novo com prova' },
      { label: 'Cadeia', value: 'Renovada após DDL ou reinício' }
    ],
    terminalLog: [
      '[exemplo] Snapshot físico verificado em ambiente isolado',
      '[exemplo] Binlog selado e coletado: janela até 14:31 UTC',
      '[exemplo] Restore em banco novo: 100 linhas, dados conferidos',
      '[exemplo] Proteção do banco novo iniciada'
    ],
    features: [
      'Cadeia de binlog renovada sozinha após DDL ou reinício',
      'Restore para um instante em banco novo',
      'Prova de igualdade dos dados restaurados',
      'Explorador de tabelas e cliente SQL'
    ]
  },
  mariadb: {
    id: 'mariadb',
    name: 'MariaDB',
    badge: 'PITR com binlog',
    category: 'Relacional',
    accentColor: '#14b8a6',
    accentBorder: 'border-teal-500/40',
    accentBg: 'bg-teal-500/10',
    accentText: 'text-teal-400',
    description: 'Snapshot físico verificado com Mariabackup e coleta contínua de binlog, com o mesmo fluxo de recuperação para um instante em banco novo.',
    captureMechanism: 'Snapshot físico (Mariabackup) verificado em ambiente isolado, mais coleta contínua de binlog.',
    pitrGranularity: 'Qualquer instante UTC dentro da janela, com corte exclusivo.',
    isolationMode: 'Restaura em banco MariaDB novo e já protegido; a origem não é alterada.',
    delayedStandbySupport: 'Não oferecido para MariaDB; use o restore para um instante dentro da janela.',
    keySpecs: [
      { label: 'Versões', value: 'Banco novo: 11.4 · cópia: 10.11 e 11.4' },
      { label: 'Integridade', value: 'Snapshot verificado' },
      { label: 'Restore', value: 'Banco novo com prova' },
      { label: 'Cadeia', value: 'Renovada após DDL ou reinício' }
    ],
    terminalLog: [
      '[exemplo] Snapshot Mariabackup verificado',
      '[exemplo] Binlog coletado: janela até 14:30 UTC',
      '[exemplo] Verificação recorrente concluída em 20 s'
    ],
    features: [
      'Verificação recorrente do restore (diária ou semanal)',
      'Restore para um instante em banco novo',
      'Prova de igualdade dos dados restaurados',
      'Explorador de tabelas e cliente SQL'
    ]
  },
  mongodb: {
    id: 'mongodb',
    name: 'MongoDB',
    badge: 'PITR com oplog',
    category: 'Documentos',
    accentColor: '#10b981',
    accentBorder: 'border-emerald-500/40',
    accentBg: 'bg-emerald-500/10',
    accentText: 'text-emerald-400',
    description: 'Snapshot com mongodump verificado e coleta contínua do oplog em replica set. Restaura um instante em um banco novo, com prova de que os documentos batem.',
    captureMechanism: 'Snapshot (mongodump) verificado em ambiente isolado, mais coleta contínua do oplog do replica set.',
    pitrGranularity: 'Qualquer segundo UTC dentro da janela, com corte exclusivo.',
    isolationMode: 'Restaura em banco MongoDB novo e já protegido; a origem não é alterada.',
    delayedStandbySupport: 'Não oferecido para MongoDB; use o restore para um instante dentro da janela.',
    keySpecs: [
      { label: 'Versões', value: 'Banco novo: 8.0 e 8.2 · cópia: 7.0 a 8.2' },
      { label: 'Topologia', value: 'Replica set (sem sharding)' },
      { label: 'Restore', value: 'Banco novo com prova' },
      { label: 'Cadeia', value: 'Renovada após reinício' }
    ],
    terminalLog: [
      '[exemplo] Snapshot mongodump verificado',
      '[exemplo] Oplog coletado: janela até 14:29 UTC',
      '[exemplo] Restore em banco novo: documentos conferidos'
    ],
    features: [
      'Coleta contínua do oplog com detecção de lacunas',
      'Restore para um instante em banco novo',
      'Prova de igualdade dos dados restaurados',
      'Navegador de coleções'
    ]
  },
  cassandra: {
    id: 'cassandra',
    name: 'Apache Cassandra',
    badge: 'Snapshot e PITR por commitlog',
    category: 'Colunar distribuído',
    accentColor: '#a855f7',
    accentBorder: 'border-purple-500/40',
    accentBg: 'bg-purple-500/10',
    accentText: 'text-purple-400',
    description: 'Node único Apache Cassandra 5.0 com autenticação obrigatória: snapshot do keyspace com nodetool, restore verificado em node isolado e PITR por commitlog.',
    captureMechanism: 'nodetool snapshot (SSTables e schema) e arquivamento de commitlog em cadeia verificada por SHA-256.',
    pitrGranularity: 'Por segundo UTC; a janela aparece depois de dois segmentos de commitlog fechados.',
    isolationMode: 'Restore verificado em node isolado sem rede; o restore cria um banco novo.',
    delayedStandbySupport: 'Não se aplica: o Cassandra não oferece réplica com atraso nativa.',
    keySpecs: [
      { label: 'Versão', value: 'Apache Cassandra 5.0, node único' },
      { label: 'Limites', value: 'Sem counters, MV, triggers, UDF e UDA' },
      { label: 'Memória', value: '1,5 GiB livres para verificar' },
      { label: 'Restore', value: 'Banco novo verificado' }
    ],
    terminalLog: [
      '[exemplo] Snapshot do keyspace verificado em node isolado',
      '[exemplo] Commitlog arquivado: 2 segmentos fechados',
      '[exemplo] Janela de PITR disponível'
    ],
    features: [
      'Console CQL somente leitura e editor por chave primária',
      'Restore verificado em node isolado',
      'PITR por commitlog',
      'Recusa clara quando falta memória'
    ]
  }
};

export function MultiEngineShowcase() {
  const [activeEngine, setActiveEngine] = useState<SupportedEngine>('postgresql');
  const engine = ENGINES_DATA[activeEngine];

  return (
    <section id="motores" className="relative py-24 sm:py-32 overflow-hidden border-t border-b border-white/5 bg-slate-950/60">
      <div className="absolute inset-0 bg-grid-pattern opacity-10 pointer-events-none" />

      <div className="mx-auto max-w-7xl px-4 sm:px-6 lg:px-8 relative z-10">
        <div className="text-center max-w-3xl mx-auto">
          <p className="landing-label inline-flex items-center gap-2">
            <Layers className="h-3.5 w-3.5" />
        {t('Perfis disponíveis por engine')}
          </p>
          <h2 className="mt-4 text-3xl font-extrabold tracking-[-0.035em] text-white sm:text-4xl lg:text-5xl">
            {t('Cada engine, seu perfil de recuperação')}
          </h2>
          <p className="mt-4 text-base sm:text-lg leading-relaxed text-slate-400">
            {t('Compare mecanismos nativos, capacidades e limitações de cada motor antes de escolher. Todos os motores estão disponíveis em qualquer instalação.')}
          </p>
        </div>

        {/* Engine Tabs */}
        <div className="mt-8 sm:mt-12 flex flex-wrap items-center justify-center gap-2 sm:gap-3">
          {advertisedEngines.map((key) => {
            const item = ENGINES_DATA[key];
            const isSelected = activeEngine === key;
            return (
              <button
                key={key}
                type="button"
                aria-pressed={isSelected}
                onClick={() => setActiveEngine(key)}
                className={`relative flex items-center gap-2 sm:gap-3 px-3.5 py-2 sm:px-5 sm:py-3 text-xs sm:text-sm font-semibold transition-all border ${
                  isSelected
                    ? `${item.accentBorder} ${item.accentBg} text-white shadow-lg shadow-black/40`
                    : 'border-white/10 bg-white/[0.02] text-slate-400 hover:border-white/20 hover:text-slate-200 hover:bg-white/[0.04]'
                }`}
              >
                <div
                  className="w-2 sm:w-2.5 h-2 sm:h-2.5 rounded-full shrink-0"
                  style={{ backgroundColor: item.accentColor }}
                />
                <span className="shrink-0">{item.name}</span>
                <span className={`hidden sm:inline-block text-[10px] font-mono uppercase tracking-wider px-1.5 py-0.5 border ${
                  isSelected ? 'border-white/20 bg-white/10 text-white' : 'border-white/10 text-slate-500'
                }`}>
                  {t(item.badge)}
                </span>
              </button>
            );
          })}
        </div>

        {/* Active Engine Card */}
        <div className="mt-8 sm:mt-10 grid gap-6 sm:gap-8 lg:grid-cols-12 items-stretch">
          {/* Left Column: Specifications & Capabilities */}
          <div className="lg:col-span-7 flex flex-col justify-between border border-white/10 bg-slate-900/60 p-4 sm:p-6 md:p-8 backdrop-blur-sm">
            <div>
              <div className="flex flex-wrap items-center justify-between gap-3 border-b border-white/10 pb-4 sm:pb-5">
                <div className="flex items-center gap-3">
                  <div className={`flex h-10 w-10 sm:h-11 sm:w-11 items-center justify-center border shrink-0 ${engine.accentBorder} ${engine.accentBg}`}>
                    <Database className={`h-5 w-5 sm:h-6 sm:w-6 ${engine.accentText}`} />
                  </div>
                  <div>
                    <h3 className="text-xl sm:text-2xl font-bold text-white tracking-tight">{engine.name}</h3>
                    <p className="text-xs font-mono text-slate-400">{t(engine.category)}</p>
                  </div>
                </div>
                <div className={`px-2.5 py-1 text-[11px] sm:text-xs font-semibold uppercase tracking-wider border ${engine.accentBorder} ${engine.accentBg} ${engine.accentText}`}>
                  {t(engine.badge)}
                </div>
              </div>

              <p className="mt-5 text-base leading-relaxed text-slate-300">
                {t(engine.description)}
              </p>

              {/* Architecture Details Grid */}
              <div className="mt-6 space-y-4">
                <div className="p-4 border border-white/5 bg-white/[0.02]">
                  <div className="flex items-center gap-2 text-xs font-bold uppercase tracking-wider text-slate-300">
                    <Activity className={`h-4 w-4 ${engine.accentText}`} />
                    {t('Como o backup é feito')}
                  </div>
                  <p className="mt-1.5 text-sm text-slate-400 leading-relaxed font-mono">
                    {t(engine.captureMechanism)}
                  </p>
                </div>

                <div className="p-4 border border-white/5 bg-white/[0.02]">
                  <div className="flex items-center gap-2 text-xs font-bold uppercase tracking-wider text-slate-300">
                    <Clock className={`h-4 w-4 ${engine.accentText}`} />
                    {t('Até onde dá para voltar (PITR)')}
                  </div>
                  <p className="mt-1.5 text-sm text-slate-400 leading-relaxed">
                    {t(engine.pitrGranularity)}
                  </p>
                </div>

                <div className="p-4 border border-white/5 bg-white/[0.02]">
                  <div className="flex items-center gap-2 text-xs font-bold uppercase tracking-wider text-slate-300">
                    <ShieldCheck className={`h-4 w-4 ${engine.accentText}`} />
                    {t('Banco espelho com atraso')}
                  </div>
                  <p className="mt-1.5 text-sm text-slate-400 leading-relaxed">
                    {t(engine.delayedStandbySupport)}
                  </p>
                </div>
              </div>

              {/* Key Features List */}
              <div className="mt-6 pt-5 border-t border-white/10">
                <p className="text-xs font-bold uppercase tracking-wider text-slate-400 mb-3">{t('Recursos Habilitados nesta Engine:')}</p>
                <div className="grid sm:grid-cols-2 gap-2.5">
                  {engine.features.map((feat) => (
                    <div key={feat} className="flex items-start gap-2 text-xs text-slate-300">
                      <CheckCircle2 className={`h-4 w-4 shrink-0 mt-0.5 ${engine.accentText}`} />
                      <span>{t(feat)}</span>
                    </div>
                  ))}
                </div>
              </div>
            </div>

            <div className="mt-8 pt-6 border-t border-white/10 flex flex-wrap items-center justify-between gap-4">
              <div className="text-xs text-slate-400">
                 {t('Open source e self-hosted: dados operacionais permanecem na sua infraestrutura.')}
              </div>
              <Button
                variant="primary"
                size="sm"
                className="gap-2 text-xs"
                onClick={() => document.getElementById('instalar')?.scrollIntoView({ behavior: 'smooth' })}
              >
                {t('Proteger meu banco')} {engine.name}
                <ArrowRight className="h-4 w-4" />
              </Button>
            </div>
          </div>

          {/* Right Column: Interactive Terminal & Telemetry */}
          <div className="lg:col-span-5 flex flex-col justify-between border border-white/10 bg-black/80 p-6 sm:p-8 relative overflow-hidden">
            <div>
              {/* Terminal Title Bar */}
              <div className="flex items-center justify-between border-b border-white/10 pb-4">
                <div className="flex items-center gap-2">
                  <div className="h-3 w-3 rounded-full bg-rose-500/80" />
                  <div className="h-3 w-3 rounded-full bg-amber-500/80" />
                  <div className="h-3 w-3 rounded-full bg-emerald-500/80" />
                  <span className="ml-2 font-mono text-xs text-slate-400">dunckops-agent-daemon ~ {engine.id}</span>
                  <span className="text-[10px] font-mono text-slate-500">({t('Exemplo ilustrativo')})</span>
                </div>
                <div className="flex items-center gap-1.5 font-mono text-[11px] text-emerald-400">
                  <span className="h-2 w-2 rounded-full bg-emerald-400 animate-pulse" />
                   {t('DEMONSTRAÇÃO')}
                </div>
              </div>

              {/* Terminal Logs Output */}
              <div className="mt-4 font-mono text-xs leading-relaxed space-y-2.5 text-slate-300">
                {engine.terminalLog.map((log, idx) => (
                  <div key={idx} className="flex gap-2">
                    <span className="text-slate-600 select-none">$</span>
                    <span className={idx === engine.terminalLog.length - 1 ? engine.accentText + ' font-bold' : ''}>
                      {t(log)}
                    </span>
                  </div>
                ))}
              </div>

              {/* Metrics Grid */}
              <div className="mt-8 border-t border-white/10 pt-6">
                <p className="font-mono text-[11px] uppercase tracking-wider text-slate-400 mb-3">{t('Métricas Operacionais (Exemplo Ilustrativo)')}</p>
                <div className="grid grid-cols-2 gap-3">
                  {engine.keySpecs.map((spec) => (
                    <div key={spec.label} className="border border-white/5 bg-white/[0.02] p-3">
                      <span className="block font-mono text-[10px] uppercase text-slate-500">{t(spec.label)}</span>
                      <span className="mt-1 block font-mono text-sm font-bold text-white">{t(spec.value)}</span>
                    </div>
                  ))}
                </div>
              </div>
            </div>

            {/* Visual Route Indicator */}
            <div className="mt-8 border border-primary-500/20 bg-primary-500/5 p-4 rounded-none">
              <div className="flex items-center gap-2 text-xs font-semibold text-primary-300">
                <ShieldCheck className="h-4 w-4" />
                {t('Restore em ambiente isolado')}
              </div>
              <p className="mt-1.5 text-xs text-slate-400 leading-relaxed">
                 {t('Exemplos ilustrativos, não evidência de execução. Valide o perfil e a cobertura da engine antes do uso.')}
              </p>
            </div>
          </div>
        </div>

        {/* Fleet Summary Bar */}
        <div className="mt-8 sm:mt-12 border border-white/10 bg-slate-900/40 p-4 sm:p-6 flex flex-col md:flex-row items-stretch md:items-center justify-between gap-5 sm:gap-6">
          <div className="flex items-start sm:items-center gap-3.5 sm:gap-4">
            <div className="flex h-10 w-10 sm:h-12 sm:w-12 shrink-0 items-center justify-center border border-white/10 bg-white/5">
              <Server className="h-5 w-5 sm:h-6 sm:w-6 text-slate-300" />
            </div>
            <div>
              <h4 className="text-sm font-bold text-white">{t('Centralize todas as instâncias em um único painel de recuperação')}</h4>
              <p className="text-xs text-slate-400 mt-0.5">{t('Sem necessidade de plugins isolados ou scripts caseiros em cron jobs frágeis.')}</p>
            </div>
          </div>

          <div className="flex flex-col sm:flex-row items-stretch sm:items-center gap-2.5 sm:gap-3 shrink-0 w-full md:w-auto">
            <Button
              variant="secondary"
              size="sm"
              className="w-full sm:w-auto text-xs justify-center"
              onClick={() => document.getElementById('como-funciona')?.scrollIntoView({ behavior: 'smooth' })}
            >
              {t('Ver como funciona')}
            </Button>
            <Button
              variant="primary"
              size="sm"
              className="w-full sm:w-auto text-xs justify-center"
              onClick={() => document.getElementById('instalar')?.scrollIntoView({ behavior: 'smooth' })}
            >
              {t('Instalar grátis')}
            </Button>
          </div>
        </div>
      </div>
    </section>
  );
}
