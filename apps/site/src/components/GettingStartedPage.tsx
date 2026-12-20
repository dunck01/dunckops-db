import { ArrowRight, Cable, Download, KeyRound, Laptop, RefreshCw, Server, ShieldCheck, Usb } from 'lucide-react';
import type { ReactNode } from 'react';
import { t } from '../lib/i18n';
import { discussionsUrl, docsUrl, installCommand, issuesUrl, offlineBundleUrl } from '../lib/links';

function Step({ number, title, children }: { number: number; title: string; children: ReactNode }) {
  return (
    <li className="flex gap-4">
      <span className="flex h-8 w-8 shrink-0 items-center justify-center rounded-full border border-primary-500/40 bg-primary-500/10 text-sm font-bold text-primary-300">
        {number}
      </span>
      <div>
        <h3 className="font-semibold text-slate-100">{title}</h3>
        <p className="mt-1 text-sm leading-6 text-slate-400">{children}</p>
      </div>
    </li>
  );
}

export function GettingStartedPage() {
  const code = 'text-primary-200';
  return (
    <main className="mx-auto max-w-5xl px-4 pb-16 pt-24 sm:pb-20 sm:pt-32 sm:px-6 lg:px-8">
      <section className="max-w-3xl">
        <p className="text-xs font-semibold uppercase tracking-[0.24em] text-primary-400">{t('Primeiros passos')}</p>
        <h1 className="mt-4 text-3xl font-bold tracking-tight text-slate-50 sm:text-5xl">{t('Da instalação ao primeiro backup, com ou sem internet.')}</h1>
        <p className="mt-4 sm:mt-5 max-w-2xl text-sm sm:text-base leading-relaxed sm:leading-7 text-slate-400">
          {t('Escolha a instalação adequada para sua VPS. Nos dois casos, o primeiro acesso é em /setup, com o token gerado pelo instalador.')}
        </p>
      </section>

      <section className="mt-8 sm:mt-12 grid gap-6 lg:grid-cols-2">
        <article className="glass-panel rounded-2xl border border-primary-500/25 p-5 sm:p-6">
          <div className="flex h-11 w-11 items-center justify-center rounded-xl bg-primary-500/15 text-primary-300">
            <Download className="h-5 w-5" />
          </div>
          <h2 className="mt-4 sm:mt-5 text-lg sm:text-xl font-semibold text-slate-100">{t('Instalação conectada')}</h2>
          <p className="mt-2 text-xs sm:text-sm leading-6 text-slate-400">{t('Use quando a VPS pode acessar a internet durante a instalação.')}</p>
          <code className="mt-4 sm:mt-5 block rounded-xl border border-slate-800 bg-black/40 p-3.5 sm:p-4 text-xs leading-6 text-primary-200 break-all">{installCommand()}</code>
          <p className="mt-3 sm:mt-4 text-xs text-slate-500">{t('O instalador baixa a release publicada mais recente e as imagens Docker automaticamente.')}</p>
        </article>

        <article className="glass-panel rounded-2xl border border-white/10 p-5 sm:p-6">
          <div className="flex h-11 w-11 items-center justify-center rounded-xl bg-amber-500/10 text-amber-300">
            <Usb className="h-5 w-5" />
          </div>
          <h2 className="mt-4 sm:mt-5 text-lg sm:text-xl font-semibold text-slate-100">{t('Instalação offline')}</h2>
          <p className="mt-2 text-xs sm:text-sm leading-6 text-slate-400">{t('Use um bundle versionado em mídia removível quando a VPS não pode acessar a internet.')}</p>
          <a href={offlineBundleUrl} target="_blank" rel="noreferrer" className="mt-4 sm:mt-5 inline-flex items-center gap-2 text-xs sm:text-sm font-semibold text-primary-300 transition-colors hover:text-primary-200">
            {t('Baixar bundle offline')} <ArrowRight className="h-4 w-4" />
          </a>
          <p className="mt-3 sm:mt-4 text-xs text-slate-500">{t('Requer Docker Engine e Docker Compose v2 já instalados na VPS Linux amd64.')}</p>
        </article>
      </section>

      <section className="mt-8 sm:mt-12 grid gap-6 sm:gap-8 lg:grid-cols-[1.2fr_0.8fr]">
        <article className="glass-panel rounded-2xl p-5 sm:p-7">
          <div className="flex items-center gap-3">
            <Server className="h-5 w-5 text-primary-300" />
            <h2 className="text-xl font-semibold text-slate-100">{t('Instalação offline por mídia removível')}</h2>
          </div>
          <ol className="mt-6 space-y-6">
            <Step number={1} title={t('Baixe e confira o bundle')}>{t('Em uma máquina conectada, baixe da última release no GitHub o bundle e o arquivo .sha256, e confira com')} <code className={code}>sha256sum -c</code>.</Step>
            <Step number={2} title={t('Transfira para a VPS')}>{t('Copie o arquivo para a mídia removível e depois para um diretório local da VPS isolada.')}</Step>
            <Step number={3} title={t('Extraia e instale')}>{t('Extraia com')} <code className={code}>tar -xf dunckops-offline-vX.Y.Z.tar.xz</code>{t(', entre no diretório extraído e rode')} <code className={code}>sudo bash install-offline.sh</code>.</Step>
            <Step number={4} title={t('Acesse a plataforma')}>{t('Abra')} <code className={code}>http://IP_DA_VPS:8585/setup</code> {t('para concluir a configuração inicial.')}</Step>
          </ol>
        </article>

        <aside className="space-y-6">
          <article className="glass-panel rounded-2xl p-6">
            <KeyRound className="h-5 w-5 text-primary-300" />
            <h2 className="mt-4 text-lg font-semibold text-slate-100">{t('Primeiro acesso')}</h2>
            <p className="mt-2 text-sm leading-6 text-slate-400">
              {t('Abra o endereço mostrado no final da instalação e crie a conta de administrador logo em seguida: até ela existir, quem abrir o endereço pode criá-la.')}
            </p>
          </article>

          <article className="glass-panel rounded-2xl p-6">
            <Cable className="h-5 w-5 text-primary-300" />
            <h2 className="mt-4 text-lg font-semibold text-slate-100">{t('Porta do painel')}</h2>
            <p className="mt-2 text-sm leading-6 text-slate-400">
              {t('O painel usa a porta 8585. Se ela estiver ocupada, o instalador escolhe a próxima livre e mostra o endereço no final. Para escolher outra:')}
            </p>
            <code className={`${code} mt-3 block overflow-x-auto`}>{installCommand(undefined, 'WEB_PORT=8080')}</code>
            <p className="mt-3 text-sm leading-6 text-slate-400">
              {t('Não abre? Libere a porta no firewall do provedor (AWS, Google Cloud, Azure e Oracle bloqueiam por padrão). Em casa ou numa VM local, use o endereço "Na mesma rede".')}
            </p>
          </article>

          <article className="glass-panel rounded-2xl p-6">
            <RefreshCw className="h-5 w-5 text-primary-300" />
            <h2 className="mt-4 text-lg font-semibold text-slate-100">{t('Atualizações')}</h2>
            <p className="mt-2 text-sm leading-6 text-slate-400">{t('Com internet, atualize pelo painel ou com scripts/update.sh. Em uma VPS isolada, baixe um bundle mais recente e execute o instalador novamente; .env e volumes são preservados.')}</p>
          </article>

          <article className="rounded-2xl border border-emerald-500/20 bg-emerald-500/5 p-6">
            <ShieldCheck className="h-5 w-5 text-emerald-300" />
            <p className="mt-3 text-sm leading-6 text-emerald-100">{t('Sem licença, sem cadastro externo: todos os recursos ficam disponíveis assim que a instalação termina.')}</p>
          </article>
        </aside>
      </section>

      <section className="mt-12 rounded-2xl border border-white/10 bg-white/[0.03] p-6 text-sm text-slate-400">
        <Laptop className="mb-3 h-5 w-5 text-primary-300" />
        {t('Depois do primeiro backup, o restore em clone e o banco espelho com atraso ficam no detalhe do PostgreSQL. Precisa de ajuda?')}{' '}
        <a href={docsUrl} target="_blank" rel="noreferrer" className="text-primary-300 hover:text-primary-200">{t('Documentação')}</a>
        {' · '}
        <a href={issuesUrl} target="_blank" rel="noreferrer" className="text-primary-300 hover:text-primary-200">Issues</a>
        {' · '}
        <a href={discussionsUrl} target="_blank" rel="noreferrer" className="text-primary-300 hover:text-primary-200">{t('Comunidade')}</a>
      </section>
    </main>
  );
}
