import { useState } from 'react';
import { BookOpenCheck, Check, Copy, EyeOff, Heart, Scale, Star, Users } from 'lucide-react';
import { Card, CardContent } from './ui/Card';
import { GithubIcon } from './ui/GithubIcon';
import { t } from '../lib/i18n';
import { contributingUrl, licenseUrl, pixKey, repoUrl, sponsorUrl } from '../lib/links';

const pillars = [
  { icon: Scale, title: 'Apache-2.0 de verdade', description: 'Código aberto para usar, estudar, modificar e redistribuir, inclusive em empresas. Sem edição comunitária limitada.' },
  { icon: BookOpenCheck, title: 'Todos os recursos, sempre', description: 'Sem licença, plano, cota ou cadastro. PITR, restore verificado, espelho e servidores remotos em toda instalação.' },
  { icon: EyeOff, title: 'Sem telemetria', description: 'Nada é enviado para nós. Os dados, os backups e os segredos ficam na sua VPS e no storage que você escolher.' },
  { icon: Users, title: 'Feito em comunidade', description: 'Relate problemas, proponha ideias nas Discussions e envie pull requests. Tudo acontece em público, no GitHub.' },
];

export function OpenSourceSection() {
  const [copied, setCopied] = useState(false);
  const donations = Boolean(sponsorUrl || pixKey);

  function copyPix() {
    navigator.clipboard.writeText(pixKey).catch(() => {});
    setCopied(true);
    setTimeout(() => setCopied(false), 3000);
  }

  return (
    <section id="open-source" className="relative py-24 sm:py-32">
      <div className="mx-auto max-w-7xl px-4 sm:px-6 lg:px-8 relative z-10">
        <div className="text-center">
          <p className="landing-label">{t('100% open source')}</p>
          <h2 className="mt-3 text-3xl font-bold tracking-[-0.03em] text-white sm:text-4xl">
            {t('Gratuito, aberto e rodando na sua infraestrutura')}
          </h2>
        </div>
        <p className="mx-auto mt-4 max-w-2xl text-center leading-relaxed text-slate-400">
          {t('O DunckOps é software livre sob a licença Apache-2.0. Você pode ler cada linha que protege seus bancos, auditar, adaptar e contribuir.')}
        </p>

        <div className="mt-16 grid gap-6 sm:grid-cols-2 lg:grid-cols-4">
          {pillars.map((pillar) => (
            <Card key={pillar.title} className="capability-card group bg-black/50 border-white/10 hover:bg-white/[0.03] hover:border-primary-500/40">
              <CardContent className="py-8">
                <div className="flex h-12 w-12 items-center justify-center border border-primary-500/30 bg-primary-500/10">
                  <pillar.icon className="h-6 w-6 text-primary-400" />
                </div>
                <h3 className="mt-6 text-lg font-bold text-slate-100">{t(pillar.title)}</h3>
                <p className="mt-3 text-sm leading-relaxed text-slate-400">{t(pillar.description)}</p>
              </CardContent>
            </Card>
          ))}
        </div>

        <div className="mt-10 flex flex-col items-stretch justify-center gap-3 sm:flex-row sm:items-center sm:gap-4">
          <a href={repoUrl} target="_blank" rel="noreferrer" className="editorial-action inline-flex items-center justify-center gap-2 rounded-lg border border-primary-500/50 bg-primary-600 px-6 py-3.5 text-sm font-semibold text-white sm:text-base">
            <Star className="h-4 w-4 sm:h-5 sm:w-5" />
            {t('Dar uma estrela no GitHub')}
          </a>
          <a href={contributingUrl} target="_blank" rel="noreferrer" className="editorial-secondary inline-flex items-center justify-center gap-2 rounded-lg px-6 py-3.5 text-sm font-semibold text-slate-200 sm:text-base">
            <GithubIcon className="h-4 w-4 sm:h-5 sm:w-5" />
            {t('Como contribuir')}
          </a>
          <a href={licenseUrl} target="_blank" rel="noreferrer" className="inline-flex items-center justify-center gap-2 px-2 py-3 text-sm font-medium text-slate-400 underline-offset-4 hover:text-slate-200 hover:underline">
            {t('Ler a licença')}
          </a>
        </div>

        {donations && (
          <div className="mx-auto mt-16 max-w-3xl rounded-2xl border border-white/10 bg-black/50 p-6 sm:p-8">
            <div className="flex items-center gap-3">
              <div className="flex h-10 w-10 items-center justify-center border border-pink-500/30 bg-pink-500/10">
                <Heart className="h-5 w-5 text-pink-400" />
              </div>
              <h3 className="text-xl font-bold text-slate-100">{t('Apoie o projeto')}</h3>
            </div>
            <p className="mt-4 text-sm leading-relaxed text-slate-400">
              {t('Doações ajudam a manter o desenvolvimento, os testes em vários motores e a infraestrutura de distribuição. São totalmente opcionais e não liberam nada: todos os recursos continuam disponíveis para todo mundo.')}
            </p>
            <div className="mt-6 flex flex-col gap-3 sm:flex-row sm:flex-wrap sm:items-center">
              {sponsorUrl && (
                <a href={sponsorUrl} target="_blank" rel="noreferrer" className="inline-flex items-center justify-center gap-2 rounded-lg border border-pink-500/40 bg-pink-500/10 px-5 py-3 text-sm font-semibold text-slate-100 transition-colors hover:bg-pink-500/20">
                  <Heart className="h-4 w-4 text-pink-400" />
                  {t('Patrocinar no GitHub Sponsors')}
                </a>
              )}
              {pixKey && (
                <div className="flex items-center gap-2 rounded-lg border border-white/10 bg-[#0a0a10] px-4 py-2.5">
                  <span className="text-xs font-semibold uppercase tracking-wider text-slate-500">Pix</span>
                  <code className="break-all text-sm text-primary-200">{pixKey}</code>
                  <button type="button" onClick={copyPix} className="ml-1 inline-flex items-center gap-1 rounded-md border border-white/10 px-2 py-1 text-xs text-slate-300 hover:bg-white/5" aria-label={t('Copiar chave Pix')}>
                    {copied ? <Check className="h-3.5 w-3.5 text-emerald-400" /> : <Copy className="h-3.5 w-3.5" />}
                    {copied ? t('Copiado') : t('Copiar')}
                  </button>
                </div>
              )}
            </div>
          </div>
        )}
      </div>
    </section>
  );
}
