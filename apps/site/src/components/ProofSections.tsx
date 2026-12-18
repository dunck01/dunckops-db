import { useEffect, useRef, useState } from 'react';
import {
  BellRing,
  Building2,
  CheckCircle2,
  ChevronLeft,
  ChevronRight,
  Cloud,
  Database,
  KeyRound,
  Server,
  ShieldCheck,
  Users,
  X,
} from 'lucide-react';
import { t } from '../lib/i18n';

const productScreenshots = [
  {
    title: 'Ensaio de restore com evidência',
    description: 'Cada ensaio restaura o backup em um clone isolado e registra o tempo de recuperação, as tabelas e as linhas lidas.',
    src: '/screenshots/ensaio-restore.png',
  },
  {
    title: 'Espelho com atraso',
    description: 'Uma cópia da produção que aplica as mudanças uma hora depois. Se alguém apagar dados, você congela o espelho antes do erro chegar nele.',
    src: '/screenshots/espelho-atraso.png',
  },
  {
    title: 'PITR em MySQL',
    description: 'Snapshot verificado e coleta contínua de binlog, com a janela de recuperação exibida no painel.',
    src: '/screenshots/mysql-pitr.png',
  },
  {
    title: 'PITR em MongoDB',
    description: 'Snapshot verificado e coleta contínua de oplog, com a janela de recuperação exibida no painel.',
    src: '/screenshots/mongodb-pitr.png',
  },
  {
    title: 'Projetos protegidos',
    description: 'Agrupe os bancos por ambiente e acompanhe a cobertura de proteção de cada projeto.',
    src: '/screenshots/demo-projetos.png',
  },
  {
    title: 'Tabelas e dados',
    description: 'Explore schemas, tabelas, índices e registros de forma segura diretamente no banco protegido.',
    src: '/screenshots/explorador-tabelas.png',
  },
  {
    title: 'Backups e PITR',
    description: 'Acompanhe backups, retenção e os artefatos necessários para recuperação pontual.',
    src: '/screenshots/demo-backups-pitr.png',
  },
  {
    title: 'Alertas críticos',
    description: 'Priorize falhas de storage, WAL e PITR com sinais correlacionados na mesma visão.',
    src: '/screenshots/telemetria-alertas.png',
  },
  {
    title: 'Telemetria do PostgreSQL',
    description: 'Conexões, cache, transações, tamanho e histórico de WAL por banco protegido.',
    src: '/screenshots/telemetria-postgresql.png',
  },
  {
    title: 'Saúde de WAL e PITR',
    description: 'Acompanhe a continuidade do arquivamento e identifique lacunas que afetam a recuperação pontual.',
    src: '/screenshots/saude-wal.png',
  },
  {
    title: 'Recuperação para um ponto no tempo',
    description: 'Escolha um ponto disponível e execute a recuperação em um clone separado.',
    src: '/screenshots/demo-restore.png',
  },
];

const useCases = [
  {
    icon: Building2,
    title: 'SaaS em VPS',
    description: 'Padronize backup, PITR, cópia de bancos e réplicas com atraso para suas bases sem entregar o plano de dados a uma plataforma externa.',
  },
  {
    icon: Users,
    title: 'Software houses e MSPs',
    description: 'Centralize a leitura de risco e a operação de diferentes projetos e instalações.',
  },
  {
    icon: BellRing,
    title: 'DevOps enxuto',
    description: 'Substitua sinais fragmentados por jobs, alertas e evidências em um fluxo único.',
  },
];

export function ProofSections() {
  return (
    <>
      <ScreenshotsSection />
      <UseCasesSection />
      <ArchitectureSection />
    </>
  );
}

function ScreenshotsSection() {
  const [activeScreenshot, setActiveScreenshot] = useState(0);
  const [isExpanded, setIsExpanded] = useState(false);
  const closeButtonRef = useRef<HTMLButtonElement>(null);
  const triggerRef = useRef<HTMLButtonElement>(null);
  const current = productScreenshots[activeScreenshot];

  useEffect(() => {
    if (!isExpanded) return;

    const previousOverflow = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
    closeButtonRef.current?.focus();

    function handleKeyDown(event: KeyboardEvent) {
      if (event.key === 'Escape') setIsExpanded(false);
      if (event.key === 'ArrowLeft') previousScreenshot();
      if (event.key === 'ArrowRight') nextScreenshot();
    }

    window.addEventListener('keydown', handleKeyDown);
    return () => {
      document.body.style.overflow = previousOverflow;
      window.removeEventListener('keydown', handleKeyDown);
      triggerRef.current?.focus();
    };
  }, [isExpanded]);

  function previousScreenshot() {
    setActiveScreenshot((index) => (index === 0 ? productScreenshots.length - 1 : index - 1));
  }

  function nextScreenshot() {
    setActiveScreenshot((index) => (index + 1) % productScreenshots.length);
  }

  return (
    <section id="screenshots" className="site-band scroll-mt-24 border-y border-white/5 bg-black/20 py-20 sm:py-24">
      <div className="mx-auto max-w-7xl px-4 sm:px-6 lg:px-8">
        <div className="mx-auto max-w-3xl text-center">
          <p className="landing-label">Visibilidade operacional</p>
          <h2 className="mt-3 text-3xl font-bold text-white sm:text-4xl">Da execução do backup ao diagnóstico da recuperação.</h2>
          <p className="mx-auto mt-4 max-w-2xl leading-relaxed text-slate-400">
            Capturas de uma operação self-hosted com ambientes de Produção, Staging e Desenvolvimento. Resultados de RPO e RTO dependem de cada instalação.
          </p>
        </div>

        <div className="demo-frame mt-8 sm:mt-10 overflow-hidden rounded-2xl sm:rounded-[2rem] border border-white/10 bg-slate-950 shadow-2xl shadow-black/50">
          <div className="flex items-center justify-between border-b border-white/10 bg-white/[0.03] px-3.5 py-2.5 sm:px-5 sm:py-3">
            <span className="text-xs font-medium text-slate-500">Portfólio operacional</span>
            <span className="text-xs font-medium text-slate-500">{activeScreenshot + 1}/{productScreenshots.length}</span>
          </div>

          <div className="grid lg:grid-cols-[minmax(0,1fr)_360px]">
              <div className="relative min-w-0 bg-black">
              <button
                ref={triggerRef}
                type="button"
                onClick={() => setIsExpanded(true)}
                className="group block w-full cursor-zoom-in"
                aria-label={`Ampliar captura: ${current.title}`}
              >
                <img
                  key={current.src}
                  src={current.src}
                  alt={current.title}
                  width={1440}
                  height={900}
                  loading="lazy"
                  decoding="async"
                  className="aspect-[16/10] w-full bg-slate-950 object-contain"
                />
                <span className="absolute bottom-4 left-1/2 -translate-x-1/2 rounded-full border border-white/15 bg-black/80 px-4 py-2 text-xs font-medium text-white opacity-0 backdrop-blur transition group-hover:opacity-100 group-focus-visible:opacity-100">
                  Ampliar captura
                </span>
              </button>
              <CarouselButton direction="previous" onClick={previousScreenshot} />
              <CarouselButton direction="next" onClick={nextScreenshot} />
            </div>

            <div className="flex flex-col justify-between border-t border-white/10 p-4 sm:p-5 lg:border-l lg:border-t-0 lg:p-6">
              <div>
                <p className="text-xs font-semibold uppercase tracking-[0.22em] text-primary-400">{String(activeScreenshot + 1).padStart(2, '0')}</p>
                <h3 className="mt-2 sm:mt-3 text-xl sm:text-2xl font-bold text-white">{current.title}</h3>
                <p className="mt-2 sm:mt-3 text-xs sm:text-sm leading-relaxed sm:leading-6 text-slate-400">{current.description}</p>
              </div>
              <div className="mt-4 sm:mt-6 flex overflow-x-auto pb-1 gap-1.5 no-scrollbar lg:grid lg:grid-cols-1 lg:overflow-visible">
                {productScreenshots.map((item, index) => (
                  <button
                    key={item.src}
                    type="button"
                    onClick={() => setActiveScreenshot(index)}
                    aria-current={activeScreenshot === index ? 'true' : undefined}
                    className={`shrink-0 whitespace-nowrap lg:whitespace-normal min-h-9 sm:min-h-11 rounded-lg sm:rounded-xl border px-3 py-2 text-left text-xs transition ${
                      activeScreenshot === index
                        ? 'border-primary-400/60 bg-primary-500/15 text-white'
                        : 'border-white/10 bg-white/[0.03] text-slate-400 hover:border-white/20 hover:text-white'
                    }`}
                  >
                    {item.title}
                  </button>
                ))}
              </div>
            </div>
          </div>
        </div>

        {isExpanded && (
          <div
            className="fixed inset-0 z-50 flex items-center justify-center bg-black/95 p-4 backdrop-blur-sm"
            role="dialog"
            aria-modal="true"
            aria-label={`Captura ampliada: ${current.title}`}
            onMouseDown={(event) => event.target === event.currentTarget && setIsExpanded(false)}
          >
            <button
              ref={closeButtonRef}
              type="button"
              onClick={() => setIsExpanded(false)}
              className="absolute right-4 top-4 flex h-11 w-11 items-center justify-center rounded-full border border-white/15 bg-white/10 text-white transition hover:bg-white/20"
              aria-label="Fechar captura ampliada"
            >
              <X className="h-5 w-5" />
            </button>
            <CarouselButton direction="previous" onClick={previousScreenshot} modal />
            <div className="max-h-[92vh] max-w-[96vw]">
              <img
                src={current.src}
                alt={current.title}
                width={1440}
                height={900}
                decoding="async"
                className="max-h-[86vh] max-w-[96vw] rounded-2xl border border-white/10 bg-slate-950 object-contain shadow-2xl"
              />
              <p className="mt-3 text-center text-sm font-medium text-slate-200">{current.title}</p>
            </div>
            <CarouselButton direction="next" onClick={nextScreenshot} modal />
          </div>
        )}
      </div>
    </section>
  );
}

function CarouselButton({ direction, onClick, modal = false }: { direction: 'previous' | 'next'; onClick: () => void; modal?: boolean }) {
  const previous = direction === 'previous';
  return (
    <button
      type="button"
      onClick={onClick}
      className={`absolute top-1/2 z-10 flex h-9 w-9 sm:h-11 sm:w-11 -translate-y-1/2 items-center justify-center rounded-full border border-white/15 bg-black/70 text-white backdrop-blur transition hover:border-primary-400/50 hover:bg-primary-500/20 active:scale-95 ${previous ? 'left-2 sm:left-3' : 'right-2 sm:right-3'} ${modal ? 'hidden sm:flex' : ''}`}
      aria-label={previous ? 'Captura anterior' : 'Próxima captura'}
    >
      {previous ? <ChevronLeft className="h-4 w-4 sm:h-5 sm:w-5" /> : <ChevronRight className="h-4 w-4 sm:h-5 sm:w-5" />}
    </button>
  );
}

function UseCasesSection() {
  return (
    <section className="py-20 sm:py-24">
      <div className="mx-auto max-w-7xl px-4 sm:px-6 lg:px-8">
        <div className="max-w-3xl">
          <p className="landing-label">{t('Para quem opera bancos de dados críticos')}</p>
          <h2 className="mt-3 text-3xl font-bold text-white sm:text-4xl">{t('Controle local sem voltar para uma coleção de scripts.')}</h2>
        </div>
        <div className="mt-10 grid gap-5 md:grid-cols-3">
          {useCases.map((item) => (
            <article key={item.title} className="editorial-case p-6 transition-[border-color,box-shadow]">
              <item.icon className="h-6 w-6 text-primary-400" />
              <h3 className="mt-5 text-lg font-semibold text-white">{item.title}</h3>
              <p className="mt-3 text-sm leading-6 text-slate-400">{item.description}</p>
            </article>
          ))}
        </div>
      </div>
    </section>
  );
}

function ArchitectureSection() {
  const bullets = [
    'Código aberto sob Apache-2.0, sem telemetria',
    'Storage local, MinIO, S3, R2, Azure Blob ou SFTP, escolhido por você',
    'Espelho com atraso, clone e PITR executados no seu host',
    'Servidores adicionais conectados por SSH com agente dedicado',
  ];
  return (
    <section id="arquitetura" className="scroll-mt-24 border-y border-white/5 bg-black/20 py-20 sm:py-24">
      <div className="mx-auto max-w-7xl px-4 sm:px-6 lg:px-8">
        <div className="grid items-center gap-10 lg:grid-cols-[0.8fr_1.2fr]">
          <div>
            <p className="landing-label">{t('Arquitetura')}</p>
            <h2 className="mt-3 text-3xl font-bold text-white sm:text-4xl">{t('Tudo roda na sua infraestrutura.')}</h2>
            <p className="mt-4 leading-7 text-slate-400">
              {t('Painel, agendador e agente ficam na sua VPS. Bancos, credenciais, backups e logs nunca passam por um serviço externo.')}
            </p>
            <ul className="mt-6 space-y-3 text-sm text-slate-300">
              {bullets.map((item) => (
                <li key={item} className="flex items-start gap-3"><CheckCircle2 className="mt-0.5 h-4 w-4 shrink-0 text-primary-400" />{t(item)}</li>
              ))}
            </ul>
          </div>

          <div className="grid gap-4 sm:grid-cols-[1fr_auto_1fr] sm:items-stretch">
            <div className="editorial-case border-primary-500/50 bg-primary-500/10 p-6">
              <Cloud className="h-7 w-7 text-primary-300" />
              <h3 className="mt-5 font-semibold text-white">{t('Painel DunckOps')}</h3>
              <p className="mt-2 text-sm leading-6 text-slate-400">{t('API, agendador, painel web, banco de controle e volume de backups.')}</p>
            </div>
            <div className="flex items-center justify-center text-xs font-semibold uppercase tracking-widest text-slate-500">
              <span className="border border-white/10 bg-zinc-950 px-3 py-2">{t('Agente')}</span>
            </div>
            <div className="editorial-case p-6">
              <Server className="h-7 w-7 text-primary-500" />
              <h3 className="mt-5 font-semibold text-white">{t('Seus bancos')}</h3>
              <p className="mt-2 text-sm leading-6 text-slate-400">{t('PostgreSQL, MySQL, MariaDB, MongoDB, Apache Cassandra, credenciais, backups, storage e jobs.')}</p>
            </div>
          </div>
        </div>
        <div className="mt-8 flex flex-wrap gap-3 text-xs text-slate-400">
          <span className="inline-flex items-center gap-2 rounded-full border border-white/10 px-3 py-2"><ShieldCheck className="h-4 w-4 text-primary-400" />{t('Open source (Apache-2.0)')}</span>
          <span className="inline-flex items-center gap-2 rounded-full border border-white/10 px-3 py-2"><KeyRound className="h-4 w-4 text-primary-400" />{t('Segredos só no .env da sua instalação')}</span>
          <span className="inline-flex items-center gap-2 rounded-full border border-white/10 px-3 py-2"><Database className="h-4 w-4 text-primary-400" />{t('Nenhum dado operacional fora do seu ambiente')}</span>
        </div>
      </div>
    </section>
  );
}
