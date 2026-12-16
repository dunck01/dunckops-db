import { Database, ScanSearch, ShieldCheck, Timer } from 'lucide-react';
import { t } from '../lib/i18n';

export function HowItWorksSection() {
  const steps = [
    {
      step: '01',
      icon: Database,
      title: 'Crie, copie ou conecte o banco',
      description: 'Crie um banco vazio, copie um existente pela URL, vincule um container ou cadastre um banco em nuvem (RDS, Cloud SQL, Atlas). Tudo pelo painel, na sua VPS.',
    },
    {
      step: '02',
      icon: ShieldCheck,
      title: 'A proteção liga sozinha',
      description: 'Backup verificado, coleta contínua do log nativo (WAL, binlog, oplog ou commitlog) e teste do restore, sem script e sem cron.',
    },
    {
      step: '03',
      icon: ScanSearch,
      title: 'Veja até onde dá para voltar',
      description: 'O painel mostra a janela de recuperação, lacunas na cadeia e o RPO observado. Falhas viram alerta antes de você precisar do backup.',
    },
    {
      step: '04',
      icon: Timer,
      title: 'Recupere em um banco novo',
      description: 'Escolha o minuto e restaure em um banco novo, isolado e já protegido, com prova de que os dados batem. A produção nunca é sobrescrita.',
    },
  ];

  return (
    <section id="como-funciona" className="py-16 sm:py-24">
      <div className="mx-auto max-w-7xl px-4 sm:px-6 lg:px-8">
        <div className="text-center relative z-10">
          <p className="landing-label">{t('Como funciona')}</p>
          <h2 className="mt-3 text-3xl font-bold tracking-[-0.03em] text-white sm:text-4xl">
             {t('Do banco em produção à recuperação comprovada')}
          </h2>
          <p className="mx-auto mt-4 max-w-2xl text-center leading-relaxed text-slate-400">
            {t('Quatro passos, sem montar scripts. Cada motor usa o próprio mecanismo nativo de backup e log.')}
          </p>
        </div>

        <div className="mt-16 grid gap-8 sm:grid-cols-2 lg:grid-cols-4 relative z-10">
          {steps.map((item) => (
            <div key={item.step} className="relative group">
              <div className="editorial-case flex flex-col items-center text-center p-8 transition-[border-color,box-shadow]">
                <div className="relative">
                  <span className="absolute -top-8 left-1/2 -translate-x-1/2 text-7xl font-extrabold text-primary-500/10 transition-colors">{item.step}</span>
                  <div className="flex h-16 w-16 items-center justify-center border border-primary-500/40 bg-primary-500/10">
                    <item.icon className="h-7 w-7 text-primary-400" />
                  </div>
                </div>
                <h3 className="mt-8 text-xl font-bold text-slate-100">{t(item.title)}</h3>
                <p className="mt-3 text-sm leading-relaxed text-slate-400">{t(item.description)}</p>
              </div>
            </div>
          ))}
        </div>
      </div>
    </section>
  );
}
