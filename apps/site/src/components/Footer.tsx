import { Database } from 'lucide-react';
import { t } from '../lib/i18n';
import { discussionsUrl, docsUrl, issuesUrl, licenseUrl, repoUrl } from '../lib/links';

export function Footer() {
  const link = 'text-sm text-slate-500 transition-colors hover:text-slate-300';
  return (
    <footer className="border-t border-white/10 bg-black/10 py-12">
      <div className="mx-auto max-w-7xl px-4 sm:px-6 lg:px-8">
        <div className="flex flex-col items-center justify-between gap-6 sm:flex-row">
          <div className="flex items-center gap-3">
            <div className="flex h-8 w-8 items-center justify-center border border-primary-500/40 bg-primary-500/10">
              <Database className="h-4 w-4 text-primary-400" />
            </div>
            <span className="text-sm font-semibold text-slate-300">DunckOps</span>
          </div>

          <div className="flex flex-wrap items-center justify-center gap-6">
            <a href="/#como-funciona" className={link}>{t('Como funciona')}</a>
            <a href="/#recursos" className={link}>{t('Recuperabilidade')}</a>
            <a href="/#instalar" className={link}>{t('Instalar')}</a>
            <a href="/#faq" className={link}>FAQ</a>
            <a href="/primeiros-passos" className={link}>{t('Primeiros passos')}</a>
            <a href={docsUrl} target="_blank" rel="noreferrer" className={link}>{t('Documentação')}</a>
            <a href={repoUrl} target="_blank" rel="noreferrer" className={link}>GitHub</a>
            <a href={issuesUrl} target="_blank" rel="noreferrer" className={link}>Issues</a>
            <a href={discussionsUrl} target="_blank" rel="noreferrer" className={link}>{t('Comunidade')}</a>
            <a href="/privacidade" className={link}>{t('Privacidade')}</a>
          </div>

          <div className="text-xs text-slate-600">
            {t('Open source e self-hosted, com perfis nativos por engine.')}
          </div>
        </div>

        <div className="mt-8 border-t border-white/5 pt-8 text-center">
          <p className="text-xs text-slate-600">
            © {new Date().getFullYear()} {t('Autores do DunckOps.')}{' '}
            <a href={licenseUrl} target="_blank" rel="noreferrer" className="underline-offset-2 hover:text-slate-400 hover:underline">{t('Licenciado sob Apache-2.0.')}</a>
          </p>
        </div>
      </div>
    </footer>
  );
}
