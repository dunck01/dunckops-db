import { AlertTriangle, Clock, ServerCrash } from 'lucide-react';
import { t } from '../lib/i18n';

export function DelayedStandbySection() {
  const timeline = [
    { time: '14:00', title: 'Espelho em dia', detail: 'Com 1 hora de atraso, o espelho está aplicando o WAL de 13:00. Produção segue normal.' },
    { time: '15:00', title: 'Incidente na PRD', detail: 'DROP TABLE, DELETE sem filtro, ou a instância de produção fica indisponível.' },
    { time: '15:05', title: 'Operador age no painel', detail: 'Erro lógico: congela o replay. Pane da produção: aplica o WAL restante já arquivado.' },
    { time: 'minutos', title: 'Espelho vira o banco útil', detail: 'Promoção no ponto seguro. O principal antigo permanece como backup protegido; a aplicação aponta para a nova connection string.' },
  ];

  const paths = [
    {
      icon: AlertTriangle,
      title: 'Erro lógico',
      example: 'DROP TABLE clientes às 15:00, percebido às 15:05',
      steps: [
        'Congelar o replay imediatamente. O comando destrutivo tem 5 minutos; o atraso é 1 hora, então o espelho ainda não aplicou o DROP.',
        'Promover o estado atrasado (cerca de 14:05). Opcionalmente, promover até 14:59:59.',
        'Apontar a aplicação para a connection string do espelho. A PRD antiga não é apagada.',
      ],
      result: 'O espelho evita baixar o backup inteiro durante o incidente. O tempo até a aplicação voltar depende do replay, da validação e do redirecionamento do tráfego.',
    },
    {
      icon: ServerCrash,
      title: 'Pane da produção',
      example: 'Container da origem parou, mas o host e o espelho continuam disponíveis.',
      steps: [
        'Não congele. Aqui o objetivo é aproveitar o WAL que já estava no storage.',
        'Escolha “WAL restante e promover”: o atraso vai a zero, o espelho aplica até o último WAL arquivado e promove.',
        'A recuperação alcança o último WAL disponível e confirmado. Se faltar WAL necessário, a recuperação pode ficar limitada ou inviável.',
      ],
      result: 'O banco já está no ar, com índices prontos. O tempo deixa de ser “fetch do backup + replay completo”.',
    },
  ];

  return (
    <section id="espelho" className="relative py-24 sm:py-32">
      <div className="mx-auto max-w-7xl px-4 sm:px-6 lg:px-8">
        <div className="max-w-3xl">
          <p className="landing-label">Banco espelho com atraso</p>
          <h2 className="mt-3 text-3xl font-bold tracking-[-0.03em] text-white sm:text-4xl">
            Quando a PRD quebra, o restore não precisa começar do zero.
          </h2>
          <p className="mt-4 text-base leading-relaxed text-slate-400">
            {t('O espelho é um PostgreSQL já restaurado que aplica o WAL da produção com atraso proposital. Ajuda a reduzir etapas da recuperação de erros lógicos e falhas restritas à origem. Não substitui backup, PITR nem uma estratégia de recuperação fora do host.')}
          </p>
          <p className="mt-3 text-sm text-primary-300">
            {t('Disponível para PostgreSQL, com atraso configurável de 5 minutos a 24 horas.')}
          </p>
          <p className="mt-5 border-l-2 border-amber-500/60 pl-4 text-sm leading-relaxed text-amber-200/90">
            {t('Na mesma VPS, origem e espelho compartilham um domínio de falha. Perda do host, do disco compartilhado ou indisponibilidade da VPS pode afetar ambos. O espelho não é alta disponibilidade nem failover automático.')}
          </p>
        </div>

        <div className="mt-12 grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
          {timeline.map((item) => (
            <article key={item.time} className="editorial-case p-5">
              <p className="font-mono text-xs font-bold uppercase tracking-[0.18em] text-primary-400">{item.time}</p>
              <h3 className="mt-3 text-base font-bold text-slate-100">{item.title}</h3>
              <p className="mt-2 text-sm leading-relaxed text-slate-400">{item.detail}</p>
            </article>
          ))}
        </div>

        <div className="mt-12 grid gap-6 lg:grid-cols-2">
          {paths.map((path) => (
            <article key={path.title} className="editorial-case p-6 sm:p-8">
              <div className="flex h-12 w-12 items-center justify-center border border-primary-500/30 bg-primary-500/10">
                <path.icon className="h-6 w-6 text-primary-400" />
              </div>
              <h3 className="mt-5 text-xl font-bold text-slate-100">{path.title}</h3>
              <p className="mt-2 text-sm font-medium text-slate-300">{path.example}</p>
              <ol className="mt-5 space-y-3">
                {path.steps.map((step, index) => (
                  <li key={step} className="flex gap-3 text-sm leading-relaxed text-slate-400">
                    <span className="mt-0.5 flex h-5 w-5 shrink-0 items-center justify-center border border-primary-500/30 text-[11px] font-bold text-primary-400">{index + 1}</span>
                    {step}
                  </li>
                ))}
              </ol>
              <p className="mt-5 border-t border-white/10 pt-4 text-sm leading-relaxed text-slate-300">{path.result}</p>
            </article>
          ))}
        </div>

        <p className="mt-8 flex gap-3 text-sm leading-relaxed text-slate-500">
          <Clock className="mt-0.5 h-4 w-4 shrink-0 text-primary-400" />
          {t('Tudo roda na sua infraestrutura: nenhum serviço externo acessa o PostgreSQL, o WAL ou o espelho.')}
        </p>
      </div>
    </section>
  );
}
