import { useState, useEffect } from 'react';
import { LanguageSelector } from './LanguageSelector';
import { localizedUrl, t } from '../lib/i18n';
import { ArrowRight, Menu, X, BookOpen } from 'lucide-react';
import { GithubIcon } from './ui/GithubIcon';
import { repoUrl } from '../lib/links';

export function Navbar() {
  const [mobileOpen, setMobileOpen] = useState(false);
  const closeMobile = () => setMobileOpen(false);

  useEffect(() => {
    if (!mobileOpen) return;
    const closeOnEscape = (event: KeyboardEvent) => event.key === 'Escape' && setMobileOpen(false);
    window.addEventListener('keydown', closeOnEscape);
    return () => window.removeEventListener('keydown', closeOnEscape);
  }, [mobileOpen]);

  return (
    <nav className="site-nav fixed top-0 left-0 right-0 z-50 border-b border-white/10 bg-slate-950/95">
      <div className="mx-auto flex max-w-7xl items-center justify-between gap-4 px-4 py-3 sm:px-6 lg:px-8">
        <a href="/" className="flex shrink-0 items-center gap-3 group">
          <div className="flex h-9 w-9 items-center justify-center border border-primary-500/50 bg-primary-500/10 transition-colors group-hover:border-primary-500">
            <svg viewBox="0 0 100 100" fill="none" xmlns="http://www.w3.org/2000/svg" className="h-5 w-5 transition-transform duration-700 ease-out group-hover:rotate-[360deg]">
              <path d="M 50 15 A 35 35 0 1 1 23.5 28.5 M 23.5 16.5 L 23.5 28.5 L 35.5 28.5"
                    stroke="var(--app-primary-500)"
                    strokeWidth="7.5"
                    strokeLinecap="round"
                    strokeLinejoin="round" />
              <path d="M 33 41 C 33 36.5, 67 36.5, 67 41 C 67 45.5, 33 45.5, 33 41 Z"
                    fill="var(--app-primary-500)" />
              <path d="M 33 51 C 33 46.5, 67 46.5, 67 51 C 67 55.5, 33 55.5, 33 51 Z"
                    fill="var(--app-primary-500)"
                    opacity="0.85" />
              <path d="M 33 41 L 33 51 C 33 55.5, 67 55.5, 67 51 L 67 41"
                    stroke="var(--app-primary-500)"
                    strokeWidth="2.5" 
                    strokeLinejoin="round" 
                    opacity="0.85" />
              <path d="M 33 61 C 33 56.5, 67 56.5, 67 61 C 67 65.5, 33 65.5, 33 61 Z"
                    fill="var(--app-primary-500)"
                    opacity="0.7" />
              <path d="M 33 51 L 33 61 C 33 65.5, 67 65.5, 67 61 L 67 51"
                    stroke="var(--app-primary-500)"
                    strokeWidth="2.5" 
                    strokeLinejoin="round" 
                    opacity="0.7" />
              <circle cx="50" cy="41" r="2" fill="#ffffff" />
              <line x1="50" y1="41" x2="50" y2="34" stroke="#ffffff" strokeWidth="2.5" strokeLinecap="round" />
              <line x1="50" y1="41" x2="56" y2="41" stroke="#ffffff" strokeWidth="2.5" strokeLinecap="round" />
            </svg>
          </div>
          <span className="text-lg font-bold text-slate-50 tracking-tight group-hover:text-white transition-colors">DunckOps</span>
        </a>
        <div className="hidden items-center gap-3.5 xl:flex 2xl:gap-5">
          <a href="/#motores" className="whitespace-nowrap text-sm font-medium text-slate-400 transition-colors hover:text-slate-200">
             {t('Motores')}
          </a>
          <a href="/#como-funciona" className="whitespace-nowrap text-sm font-medium text-slate-400 transition-colors hover:text-slate-200">
             {t('Como funciona')}
          </a>
          <a href="/#recursos" className="whitespace-nowrap text-sm font-medium text-slate-400 transition-colors hover:text-slate-200">
             {t('Recuperabilidade')}
          </a>
          <a href="/#espelho" className="whitespace-nowrap text-sm font-medium text-slate-400 transition-colors hover:text-slate-200">
             {t('Espelho')}
          </a>
          <a href="/#instalar" className="whitespace-nowrap text-sm font-medium text-slate-400 transition-colors hover:text-slate-200">
             {t('Instalar')}
          </a>
          <a href="/#open-source" className="whitespace-nowrap text-sm font-medium text-slate-400 transition-colors hover:text-slate-200">
             {t('Open source')}
          </a>
          <a href="/#arquitetura" className="whitespace-nowrap text-sm font-medium text-slate-400 transition-colors hover:text-slate-200">
             {t('Arquitetura')}
          </a>
          <a href="/primeiros-passos" className="whitespace-nowrap text-sm font-medium text-slate-400 transition-colors hover:text-slate-200">
             {t('Primeiros passos')}
          </a>
        </div>
        <div className="hidden items-center gap-3 xl:flex shrink-0">
          <a
            href={repoUrl}
            target="_blank"
            rel="noreferrer"
            className="inline-flex items-center gap-1.5 whitespace-nowrap text-sm font-medium text-slate-400 transition-colors hover:text-slate-200"
          >
            <GithubIcon className="h-4 w-4" />
            GitHub
          </a>
          <a
            href="/#instalar"
            className="editorial-action inline-flex items-center gap-1.5 whitespace-nowrap rounded-none border border-primary-500/50 bg-primary-600 px-4 py-2 text-sm font-semibold text-white"
          >
            {t('Instalar grátis')}
            <ArrowRight className="h-4 w-4" />
          </a>
        </div>
        <div className="hidden xl:block shrink-0">
          <LanguageSelector />
        </div>
        <div className="flex items-center gap-2 xl:hidden">
          <LanguageSelector />
          <button
            type="button"
            className="inline-flex h-10 w-10 items-center justify-center rounded-xl border border-white/10 bg-white/5 text-slate-200 transition-colors hover:bg-white/10 active:scale-95"
            aria-label={mobileOpen ? t('Fechar menu') : t('Abrir menu')}
            aria-expanded={mobileOpen}
            onClick={() => setMobileOpen((open) => !open)}
          >
            {mobileOpen ? <X className="h-5 w-5" /> : <Menu className="h-5 w-5" />}
          </button>
        </div>
      </div>
      {mobileOpen && (
        <div className="max-h-[calc(100dvh-64px)] overflow-y-auto border-t border-white/10 bg-slate-950/98 px-4 py-4 pb-8 backdrop-blur-xl xl:hidden">
          <div className="mx-auto flex max-w-7xl flex-col gap-1.5">
            <a onClick={closeMobile} href="/#motores" className="flex items-center justify-between rounded-lg px-3.5 py-3 text-sm font-medium text-slate-200 hover:bg-white/5 active:bg-white/10">
              <span>{t('Motores')}</span>
            </a>
            <a onClick={closeMobile} href="/#como-funciona" className="flex items-center justify-between rounded-lg px-3.5 py-3 text-sm font-medium text-slate-200 hover:bg-white/5 active:bg-white/10">
              <span>{t('Como funciona')}</span>
            </a>
            <a onClick={closeMobile} href="/#recursos" className="flex items-center justify-between rounded-lg px-3.5 py-3 text-sm font-medium text-slate-200 hover:bg-white/5 active:bg-white/10">
              <span>{t('Recuperabilidade')}</span>
            </a>
            <a onClick={closeMobile} href="/#espelho" className="flex items-center justify-between rounded-lg px-3.5 py-3 text-sm font-medium text-slate-200 hover:bg-white/5 active:bg-white/10">
              <span>{t('Espelho')}</span>
            </a>
            <a onClick={closeMobile} href="/#instalar" className="flex items-center justify-between rounded-lg px-3.5 py-3 text-sm font-medium text-slate-200 hover:bg-white/5 active:bg-white/10">
              <span>{t('Instalar')}</span>
            </a>
            <a onClick={closeMobile} href="/#open-source" className="flex items-center justify-between rounded-lg px-3.5 py-3 text-sm font-medium text-slate-200 hover:bg-white/5 active:bg-white/10">
              <span>{t('Open source')}</span>
            </a>
            <a onClick={closeMobile} href="/#arquitetura" className="flex items-center justify-between rounded-lg px-3.5 py-3 text-sm font-medium text-slate-200 hover:bg-white/5 active:bg-white/10">
              <span>{t('Arquitetura')}</span>
            </a>
            <a onClick={closeMobile} href="/primeiros-passos" className="flex items-center gap-2 rounded-lg px-3.5 py-3 text-sm font-medium text-slate-200 hover:bg-white/5 active:bg-white/10">
              <BookOpen className="h-4 w-4" />
              <span>{t('Primeiros passos')}</span>
            </a>
            <div className="mt-3 pt-3 border-t border-white/10 flex flex-col gap-2">
            <a
              onClick={closeMobile}
              href={repoUrl}
              target="_blank"
              rel="noreferrer"
              className="inline-flex items-center justify-center gap-2 rounded-lg border border-white/10 bg-white/5 px-4 py-3 text-sm font-medium text-slate-200 hover:bg-white/10 active:scale-[0.98]"
            >
              <GithubIcon className="h-4 w-4" />
              GitHub
            </a>
            <a
              onClick={closeMobile}
              href="/#instalar"
              className="inline-flex items-center justify-center gap-2 rounded-lg bg-primary-600 px-4 py-3 text-sm font-semibold text-white shadow-md active:scale-[0.98]"
            >
              {t('Instalar grátis')}
              <ArrowRight className="h-4 w-4" />
            </a>
            </div>
          </div>
        </div>
      )}
    </nav>
  );
}
