import { useState } from 'react';
import { GithubIcon } from './ui/GithubIcon';
import { ArrowRight, BadgeCheck, Database, HardDrive, ShieldCheck, Layers, Server } from 'lucide-react';
import { Button } from './ui/Button';
import { t } from '../lib/i18n';
import { advertisedEngines } from '../lib/engineAvailability';

type HeroEngine = 'postgresql' | 'mysql' | 'mariadb' | 'mongodb' | 'cassandra';

interface RouteMapDetails {
  origin: string;
  engineName: string;
  stream: string;
  streamSub: string;
  backup: string;
  backupSub: string;
  target: string;
  targetSub: string;
  badge: string;
  color: string;
}

const HERO_MAPS: Record<HeroEngine, RouteMapDetails> = {
  postgresql: {
    origin: 'Origem',
    engineName: 'POSTGRESQL',
    stream: 'WAL contínuo',
    streamSub: 'RPO conforme configuração',
    backup: 'Basebackup Físico',
    backupSub: 'SHA-256 MANIFEST',
    target: 'Clone isolado',
    targetSub: 'PRONTO / VALIDADO',
    badge: 'Fluxo PostgreSQL estabelecido',
    color: '#3b82f6',
  },
  mysql: {
    origin: 'Origem',
    engineName: 'MYSQL 8.x',
    stream: 'Binlog Stream',
    streamSub: 'RPO não medido',
    backup: 'Snapshot Consistente',
    backupSub: 'SINGLE-TRANSACTION',
    target: 'Alvo isolado',
    targetSub: 'REPLAY CORTE UTC',
    badge: 'Disponível · limites por perfil',
    color: '#f97316',
  },
  mariadb: {
    origin: 'Origem',
    engineName: 'MARIADB 10/11',
    stream: 'Binlog + GTID no manifesto',
    streamSub: 'RPO não medido; replay por posição',
    backup: 'Snapshot Seguro',
    backupSub: 'GTID TRACKING',
    target: 'Sandbox dedicado',
    targetSub: 'ALVO ISOLADO · EXEMPLO',
    badge: 'Disponível · limites por perfil',
    color: '#14b8a6',
  },
  mongodb: {
    origin: 'Origem',
    engineName: 'MONGODB 8.0',
    stream: 'Oplog Tailing',
    streamSub: 'CHECKPOINT BSON',
    backup: 'Snapshot Lógico',
    backupSub: 'COLEÇÕES BSON',
    target: 'Alvo Replay',
    targetSub: 'CLUSTERTIME UTC',
    badge: 'Disponível · limites por perfil',
    color: '#10b981',
  },
  cassandra: {
    origin: 'Origem',
    engineName: 'CASSANDRA 5.0',
    stream: 'Commitlog',
    streamSub: 'CADEIA SHA-256',
    backup: 'nodetool snapshot',
    backupSub: 'SSTABLES + SCHEMA',
    target: 'Node único',
    targetSub: 'KEYSPACE GERENCIADO',
    badge: 'Disponível · snapshot e PITR por commitlog',
    color: '#8b5cf6',
  },
};

export function HeroSection() {
  const [currentEngine, setCurrentEngine] = useState<HeroEngine>('postgresql');
  const route = HERO_MAPS[currentEngine];

  return (
    <section className="relative overflow-hidden pt-24 pb-16 sm:pt-36 sm:pb-24">
      <div className="mx-auto max-w-7xl px-4 sm:px-6 lg:px-8">
        <div className="grid items-center gap-10 lg:grid-cols-[minmax(0,0.9fr)_minmax(0,1.1fr)] lg:gap-16">
          <div>
            <p className="landing-label mb-5 sm:mb-6 inline-flex items-center gap-2 border border-primary-500/30 bg-primary-500/10 px-3.5 py-1.5 text-xs">
              <Layers className="h-3.5 w-3.5 text-primary-400 shrink-0" />
              <span>{t('Gratuito e open source · PITR self-hosted · 5 motores')}</span>
            </p>

            <h1 className="max-w-3xl text-3xl font-extrabold leading-[1.08] tracking-[-0.04em] text-white sm:text-5xl lg:text-6xl">
              {t('Volte seu banco ao')} <span className="text-primary-500">{t('minuto antes do erro.')}</span>
            </h1>

            <p className="mt-4 sm:mt-6 max-w-2xl text-base sm:text-xl leading-relaxed text-slate-400">
              {t('Dump agendado só volta ao último dump. O DunckOps arquiva os logs do banco, recupera em um ponto exato no tempo e testa o restore em clone isolado, na sua VPS.')}
            </p>
            <p className="mt-3 sm:mt-4 max-w-2xl text-xs sm:text-sm leading-relaxed text-slate-500">{t('PITR para PostgreSQL, MySQL, MariaDB, MongoDB e Apache Cassandra 5.0, backup lógico de bancos em nuvem e restore testado automaticamente. Cada motor tem limites próprios, mostrados abaixo.')}</p>

            <div className="mt-8 sm:mt-10 flex flex-col gap-3 sm:flex-row sm:items-center">
              <Button variant="primary" size="lg" className="editorial-action w-full sm:w-auto justify-center gap-2 px-6 py-3.5 text-sm sm:px-8 sm:py-4 sm:text-base" onClick={() => document.getElementById('instalar')?.scrollIntoView({ behavior: 'smooth' })}>
                {t('Validar meu primeiro restore')}
                <ArrowRight className="h-4 w-4 sm:h-5 sm:w-5" />
              </Button>
              <Button variant="secondary" size="lg" className="editorial-secondary w-full sm:w-auto justify-center px-6 py-3.5 text-sm sm:px-8 sm:py-4 sm:text-base" onClick={() => document.getElementById('motores')?.scrollIntoView({ behavior: 'smooth' })}>
                {t('Ver perfis e limitações')}
              </Button>
            </div>

            <a href="#open-source" className="mt-5 inline-flex items-center gap-2 text-xs sm:text-sm font-medium text-slate-400 transition-colors hover:text-slate-200">
              <GithubIcon className="h-4 w-4 text-primary-400" />
              {t('Gratuito e open source (Apache-2.0): todos os recursos, sem licença e sem telemetria.')}
            </a>

            <div className="mt-10 sm:mt-14 grid grid-cols-1 gap-4 sm:grid-cols-3 sm:gap-3">
              {[
                { icon: HardDrive, label: 'Integridade criptográfica', desc: 'Manifestos SHA-256 e validação de blocos para identificar artefatos incompletos ou alterados.' },
                { icon: BadgeCheck, label: 'Saúde do PITR contínuo', desc: 'Acompanhe a cadeia de logs de cada banco, os gaps detectados e o RPO observado.' },
                { icon: ShieldCheck, label: 'Restore isolado e espelho', desc: 'Valide em instâncias efêmeras ou mantenha um standby com atraso para mitigar erro humano.' },
              ].map((item) => (
                <div key={item.label} className="border-l-2 border-primary-500/40 pl-3.5 sm:border-l sm:border-white/10 sm:first:border-l-0 sm:first:pl-0">
                  <div className="flex h-8 w-8 items-center justify-center rounded-lg border border-primary-500/20 bg-primary-500/10">
                    <item.icon className="h-4 w-4 text-primary-400" />
                  </div>
                  <p className="mt-2.5 sm:mt-3 text-sm font-bold text-slate-100">{t(item.label)}</p>
                  <p className="mt-1 text-xs leading-relaxed text-slate-400 sm:text-slate-500">{t(item.desc)}</p>
                </div>
              ))}
            </div>
          </div>

          {/* Interactive Multi-Engine Recovery Map */}
          <div className="flex flex-col gap-3 min-w-0">
            {/* Engine Quick Switcher */}
            <div className="flex items-center gap-1.5 overflow-x-auto pb-1.5 border-b border-white/10 no-scrollbar">
              <span className="text-[11px] font-mono uppercase text-slate-500 mr-2 flex items-center gap-1 shrink-0">
                <Server className="h-3.5 w-3.5" />
                {t('Selecione o motor:')}
              </span>
              {advertisedEngines.map((eng) => {
                const isSelected = currentEngine === eng;
                const labels: Record<HeroEngine, string> = {
                  postgresql: 'Postgres',
                  mysql: 'MySQL',
                  mariadb: 'MariaDB',
                  mongodb: 'MongoDB',
                  cassandra: 'Cassandra',
                };
                return (
                  <button
                    key={eng}
                    type="button"
                    aria-pressed={isSelected}
                    onClick={() => setCurrentEngine(eng)}
                    className={`shrink-0 px-3 py-1.5 text-xs font-semibold rounded-none transition-colors border ${
                      isSelected
                        ? 'border-primary-500/80 bg-primary-500/20 text-white'
                        : 'border-white/10 bg-white/[0.02] text-slate-400 hover:text-slate-200 hover:border-white/20'
                    }`}
                  >
                    {labels[eng]}
                  </button>
                );
              })}
            </div>

            {/* Mobile Pipeline View (< 640px) */}
            <div className="block sm:hidden border border-white/10 bg-slate-900/80 p-4 rounded-xl shadow-lg backdrop-blur-sm relative overflow-hidden" aria-label={`${t('Mapa da rota de recuperação do DunckOps')} - ${route.engineName}`}>
              <div className="flex flex-col gap-1 border-b border-white/10 pb-3 mb-4">
                <div className="flex items-center justify-between text-[11px] font-mono text-slate-400">
                  <span>{t('Exemplo ilustrativo')} / {currentEngine.toUpperCase()}</span>
                  <span className="font-bold uppercase tracking-wider text-[10px]" style={{ color: route.color }}>{t('DEMONSTRAÇÃO')}</span>
                </div>
                <div className="inline-flex items-center gap-1.5 text-xs font-semibold text-slate-200 mt-1">
                  <span className="h-2 w-2 rounded-full shrink-0" style={{ backgroundColor: route.color }} />
                  <span className="truncate">{t(route.badge)}</span>
                </div>
              </div>

              <div className="space-y-2.5 relative">
                <div className="absolute left-[15px] top-4 bottom-4 w-0.5 border-l-2 border-dashed border-primary-500/40 -z-0" />

                {/* Step 1: Origem */}
                <div className="relative z-10 flex items-start gap-3 rounded-lg border border-white/10 bg-black/40 p-3">
                  <div className="flex h-7 w-7 shrink-0 items-center justify-center rounded-full border border-primary-500/50 bg-primary-500/20 text-xs font-bold text-primary-300">
                    1
                  </div>
                  <div className="min-w-0 flex-1">
                    <span className="text-[10px] uppercase font-mono tracking-wider text-slate-400">{t(route.origin)}</span>
                    <strong className="block text-sm font-semibold text-white truncate">{route.engineName}</strong>
                  </div>
                </div>

                {/* Step 2: Stream */}
                <div className="relative z-10 flex items-start gap-3 rounded-lg border border-white/10 bg-black/40 p-3">
                  <div className="flex h-7 w-7 shrink-0 items-center justify-center rounded-full border border-primary-500/50 bg-primary-500/20 text-xs font-bold text-primary-300">
                    2
                  </div>
                  <div className="min-w-0 flex-1">
                    <span className="text-[10px] uppercase font-mono tracking-wider text-slate-400">{t('Fluxo Contínuo')}</span>
                    <strong className="block text-sm font-semibold text-white">{t(route.stream)}</strong>
                    <span className="text-xs text-slate-400 block mt-0.5">{t(route.streamSub)}</span>
                  </div>
                </div>

                {/* Step 3: Backup */}
                <div className="relative z-10 flex items-start gap-3 rounded-lg border border-white/10 bg-black/40 p-3">
                  <div className="flex h-7 w-7 shrink-0 items-center justify-center rounded-full border border-primary-500/50 bg-primary-500/20 text-xs font-bold text-primary-300">
                    3
                  </div>
                  <div className="min-w-0 flex-1">
                    <span className="text-[10px] uppercase font-mono tracking-wider text-slate-400">{t('Cópia Segura')}</span>
                    <strong className="block text-sm font-semibold text-white">{t(route.backup)}</strong>
                    <span className="text-xs text-slate-400 block mt-0.5">{t(route.backupSub)}</span>
                  </div>
                </div>

                {/* Step 4: Clone */}
                <div className="relative z-10 flex items-start gap-3 rounded-lg border border-emerald-500/30 bg-emerald-950/20 p-3">
                  <div className="flex h-7 w-7 shrink-0 items-center justify-center rounded-full border border-emerald-500/50 bg-emerald-500/20 text-xs font-bold text-emerald-300">
                    4
                  </div>
                  <div className="min-w-0 flex-1">
                    <span className="text-[10px] uppercase font-mono tracking-wider text-emerald-400">{t('Alvo Isolado')}</span>
                    <strong className="block text-sm font-semibold text-white">{t(route.target)}</strong>
                    <span className="text-xs text-emerald-300/80 block mt-0.5">{t(route.targetSub)}</span>
                  </div>
                </div>
              </div>

              <div className="mt-4 pt-3 border-t border-white/10 text-[10px] text-slate-500 text-center">
                {t('Diagrama ilustrativo; não representa telemetria real')}
              </div>
            </div>

            {/* Desktop 2D Spatial Route Map (>= 640px) */}
            <div className="hidden sm:block recovery-map transition-all duration-300" aria-label={`${t('Mapa da rota de recuperação do DunckOps')} - ${route.engineName}`}>
              <div className="recovery-map-header">
                 <span>{t('Exemplo ilustrativo')} / {currentEngine.toUpperCase()}</span>
                <span className="inline-flex items-center gap-1.5">
                  <span className="h-2 w-2 rounded-full" style={{ backgroundColor: route.color }} />
                  {t(route.badge)}
                </span>
              </div>
              <svg className="map-route" viewBox="0 0 500 350" preserveAspectRatio="none" aria-hidden="true">
                <path d="M70 150 C175 80 205 150 270 95 S382 160 430 205" />
                <path className="route-muted" d="M70 150 C120 260 205 265 270 245 S370 235 430 205" />
              </svg>
              <div className="map-node map-node-origin">
                <strong>{t(route.origin)}</strong>
                <span>{route.engineName}</span>
              </div>
              <div className="map-node map-node-wal">
                <strong>{t(route.stream)}</strong>
                <span>{t(route.streamSub)}</span>
              </div>
              <div className="map-node map-node-backup">
                <strong>{t(route.backup)}</strong>
                <span>{t(route.backupSub)}</span>
              </div>
              <div className="map-node map-node-clone">
                <strong>{t(route.target)}</strong>
                <span>{t(route.targetSub)}</span>
              </div>
              <div className="recovery-map-footer">
                 <span>{t('Diagrama ilustrativo; não representa telemetria real')}</span>
                 <b style={{ color: route.color }}>{t('DEMONSTRAÇÃO')}</b>
              </div>
            </div>
          </div>
        </div>
      </div>
    </section>
  );
}
