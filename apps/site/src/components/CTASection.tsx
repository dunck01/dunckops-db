import { ArrowRight, Shield } from 'lucide-react';
import { Button } from './ui/Button';
import { GithubIcon } from './ui/GithubIcon';
import { t } from '../lib/i18n';
import { repoUrl } from '../lib/links';

export function CTASection() {
  return (
    <section className="py-16 sm:py-24">
      <div className="mx-auto max-w-7xl px-4 sm:px-6 lg:px-8">
        <div className="editorial-cta relative overflow-hidden px-6 py-16 text-center sm:px-12">
          <div className="mx-auto max-w-2xl">
            <div className="landing-label mb-6 inline-flex items-center gap-2 border px-4 py-1.5">
              <Shield className="h-3.5 w-3.5" />
              {t('Primeiro resultado')}
            </div>

            <h2 className="text-2xl sm:text-4xl font-bold">
              {t('Transforme backup em evidência de recuperação')}
            </h2>
            <p className="mx-auto mt-4 max-w-xl text-base sm:text-lg text-slate-400">
              {t('Instale na sua VPS, proteja o primeiro banco e veja o restore verificado em um clone isolado. Todos os recursos, sem plano e sem cadastro.')}
            </p>

            <div className="mt-8 flex flex-col sm:flex-row items-stretch sm:items-center justify-center gap-3 sm:gap-4">
              <Button variant="primary" size="lg" className="editorial-action w-full sm:w-auto justify-center gap-2 py-3.5 sm:py-4 px-6 sm:px-8 text-sm sm:text-base" onClick={() => document.getElementById('instalar')?.scrollIntoView({ behavior: 'smooth' })}>
                {t('Instalar agora')}
                <ArrowRight className="h-4 w-4 sm:h-5 sm:w-5" />
              </Button>
              <a href={repoUrl} target="_blank" rel="noreferrer" className="editorial-secondary inline-flex w-full sm:w-auto items-center justify-center gap-2 rounded-lg px-6 py-3.5 text-sm font-semibold text-slate-200 sm:px-8 sm:py-4 sm:text-base">
                <GithubIcon className="h-4 w-4 sm:h-5 sm:w-5" />
                {t('Ver no GitHub')}
              </a>
            </div>

            <p className="mt-6 text-sm leading-relaxed text-slate-500">
              {t('Open source sob Apache-2.0. Você controla a VPS, o storage e os dados.')}
            </p>
          </div>
        </div>
      </div>
    </section>
  );
}
