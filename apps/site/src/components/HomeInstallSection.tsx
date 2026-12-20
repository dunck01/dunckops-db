import { useState } from 'react';
import { Terminal, Copy, Check, KeyRound, Server, Cable, Zap, Container } from 'lucide-react';
import { t } from '../lib/i18n';
import { installCommand } from '../lib/links';

export function HomeInstallSection() {
  const [copied, setCopied] = useState(false);
  const command = installCommand();

  function handleCopy() {
    navigator.clipboard.writeText(command).catch(() => {});
    setCopied(true);
    setTimeout(() => setCopied(false), 3000);
  }

  const requisitos = [
    { icon: Server, label: 'Linux x64 (amd64)' },
    { icon: Container, label: 'Docker com Compose v2' },
    { icon: Cable, label: 'Painel na porta 8585 (configurável)' },
  ];

  return (
    <section id="instalar" className="py-16 sm:py-24">
      <div className="mx-auto max-w-7xl px-4 sm:px-6 lg:px-8">
        <div className="text-center relative z-10">
          <p className="text-xs font-semibold uppercase tracking-[0.24em] text-primary-500">{t('Instalação')}</p>
          <h2 className="mt-3 text-3xl font-bold text-transparent bg-clip-text bg-gradient-to-r from-white to-slate-400 sm:text-4xl">
            {t('Suba em 1 comando')}
          </h2>
          <p className="mx-auto mt-4 max-w-2xl text-slate-400">
            {t('Execute o comando no terminal do seu servidor Linux. O instalador baixa a release publicada mais recente, gera os segredos locais e sobe os containers em /opt/dunckops.')}
          </p>
        </div>

        <div className="mt-12 relative z-10 mx-auto max-w-3xl">
          <div className="group relative rounded-2xl border border-slate-800 bg-[#0a0a10] p-5 shadow-[0_0_60px_rgba(44,0,250,0.06)] transition-all duration-500 hover:border-primary-500/30 hover:shadow-[0_0_80px_rgba(44,0,250,0.12)]">
            <div className="absolute inset-0 rounded-2xl bg-gradient-to-br from-primary-500/[0.03] via-transparent to-accent-cyan/[0.03] opacity-0 transition-opacity duration-500 group-hover:opacity-100" />

            <div className="relative">
              <div className="mb-4 flex items-center gap-2">
                <div className="flex gap-[6px]">
                  <span className="block h-[10px] w-[10px] rounded-full bg-red-500/60" />
                  <span className="block h-[10px] w-[10px] rounded-full bg-amber-500/60" />
                  <span className="block h-[10px] w-[10px] rounded-full bg-emerald-500/60" />
                </div>
                <span className="ml-2 text-xs text-slate-400 font-mono">bash</span>
                <button
                  onClick={handleCopy}
                  aria-label={t('Copiar comando de instalação')}
                  className="ml-auto inline-flex items-center gap-1.5 rounded-lg border border-white/[0.08] bg-white/[0.04] px-3 py-1.5 text-xs font-medium text-slate-400 transition-all hover:border-primary-500/40 hover:bg-primary-500/10 hover:text-primary-300"
                >
                  {copied ? <Check className="h-3.5 w-3.5 text-emerald-400" /> : <Copy className="h-3.5 w-3.5" />}
                  {copied ? t('Copiado') : t('Copiar')}
                </button>
              </div>

              <div className="flex items-start gap-3">
                <span className="mt-0.5 select-none text-sm sm:text-base font-bold text-emerald-500/90">$</span>
                <code className="flex-1 font-mono text-xs sm:text-base leading-relaxed text-primary-300/80 break-all select-all">
                  {command}
                </code>
              </div>
            </div>
          </div>
        </div>

        <div className="mt-6 flex flex-wrap items-center justify-center gap-4 sm:gap-8 text-xs text-slate-400">
          {requisitos.map((req) => (
            <div key={req.label} className="flex items-center gap-2">
              <req.icon className="h-3.5 w-3.5 text-slate-500" />
              {t(req.label)}
            </div>
          ))}
        </div>

        <div className="mt-14 grid gap-6 sm:grid-cols-3 relative z-10">
          <div className="group relative rounded-2xl border border-white/5 bg-black/30 p-6 hover:border-primary-500/20 transition-all duration-300">
            <div className="flex h-10 w-10 items-center justify-center rounded-xl bg-emerald-500/10 ring-1 ring-emerald-500/20 mb-4">
              <Zap className="h-5 w-5 text-emerald-400" />
            </div>
            <h3 className="font-semibold text-slate-100 mb-1">{t('1 comando')}</h3>
            <p className="text-sm text-slate-500 leading-relaxed">
              {t('Sem dependências manuais. O instalador baixa as imagens públicas do GHCR e configura PostgreSQL, o volume de backups e o agente.')}
            </p>
          </div>

          <div className="group relative rounded-2xl border border-white/5 bg-black/30 p-6 hover:border-primary-500/20 transition-all duration-300">
            <div className="flex h-10 w-10 items-center justify-center rounded-xl bg-primary-500/10 ring-1 ring-primary-500/20 mb-4">
              <KeyRound className="h-5 w-5 text-primary-400" />
            </div>
            <h3 className="font-semibold text-slate-100 mb-1">{t('Primeiro acesso pelo link')}</h3>
            <p className="text-sm text-slate-500 leading-relaxed">
              {t('Abra o endereço mostrado no final da instalação e crie a conta de administrador com nome, email e senha. Sem cadastro externo.')}
            </p>
          </div>

          <div className="group relative rounded-2xl border border-white/5 bg-black/30 p-6 hover:border-primary-500/20 transition-all duration-300">
            <div className="flex h-10 w-10 items-center justify-center rounded-xl bg-accent-cyan/10 ring-1 ring-accent-cyan/20 mb-4">
              <Terminal className="h-5 w-5 text-accent-cyan" />
            </div>
            <h3 className="font-semibold text-slate-100 mb-1">{t('Atualização simples')}</h3>
            <p className="text-sm text-slate-500 leading-relaxed">
              {t('Atualize pelo painel ou execute')} <code className="text-xs text-primary-400 bg-white/5 px-1.5 py-0.5 rounded">cd /opt/dunckops && ./scripts/update.sh</code> {t('para baixar a versão mais recente. Rollback com')} <code className="text-xs text-primary-400 bg-white/5 px-1.5 py-0.5 rounded">cd /opt/dunckops && ./scripts/rollback.sh</code>.
            </p>
          </div>
        </div>
      </div>
    </section>
  );
}
