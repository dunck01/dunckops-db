import { ArrowLeft, Database, FileText, ShieldCheck } from 'lucide-react';
import type { ReactNode } from 'react';
import { t } from '../lib/i18n';
import { issuesUrl, licenseUrl, securityUrl } from '../lib/links';

type LegalPageProps = {
  type: 'terms' | 'privacy';
};

const updatedAt = '2026-12-16';

function Block({ title, children }: { title: string; children: ReactNode }) {
  return (
    <section className="mt-10">
      <h2 className="text-xl font-semibold text-white">{title}</h2>
      <div className="mt-3 space-y-3 text-sm leading-7 text-slate-400">{children}</div>
    </section>
  );
}

const linkClass = 'text-primary-300 hover:text-primary-200';

export function LegalPage({ type }: LegalPageProps) {
  const isPrivacy = type === 'privacy';
  const title = isPrivacy ? t('Política de Privacidade') : t('Termos de Uso');
  const description = isPrivacy
    ? t('Este site não coleta dados pessoais. O DunckOps roda inteiramente na sua infraestrutura.')
    : t('O DunckOps é software livre distribuído sob a licença Apache-2.0.');

  return (
    <main className="mx-auto max-w-4xl px-4 pb-16 pt-24 sm:px-6 sm:pt-32 lg:px-8">
      <a href="/" className="inline-flex items-center gap-2 rounded-full border border-white/10 bg-white/5 px-4 py-2 text-sm text-slate-300 transition hover:border-primary-500/40 hover:text-white">
        <ArrowLeft className="h-4 w-4" />
        {t('Voltar para a página inicial')}
      </a>

      <div className="mt-10 rounded-3xl border border-white/10 bg-white/[0.03] p-8 shadow-2xl shadow-black/30 md:p-10">
        <div className="flex items-start gap-4">
          <div className="rounded-2xl border border-primary-500/30 bg-primary-500/10 p-3">
            {isPrivacy ? <ShieldCheck className="h-6 w-6 text-primary-300" /> : <FileText className="h-6 w-6 text-primary-300" />}
          </div>
          <div>
            <p className="text-xs font-semibold uppercase tracking-[0.24em] text-primary-300">DunckOps</p>
            <h1 className="mt-2 text-3xl font-bold text-white md:text-5xl">{title}</h1>
            <p className="mt-4 text-base leading-7 text-slate-400">{description}</p>
            <p className="mt-3 text-xs text-slate-500">{t('Última atualização:')} {updatedAt}</p>
          </div>
        </div>

        {isPrivacy ? <PrivacyContent /> : <TermsContent />}
      </div>

      <div className="mt-8 flex items-center justify-center gap-3 text-xs text-slate-500">
        <Database className="h-4 w-4" />
        {t('Open source · self-hosted · perfis nativos por engine')}
      </div>
    </main>
  );
}

function TermsContent() {
  return (
    <>
      <Block title={t('Licença')}>
        <p>
          {t('O código do DunckOps é distribuído sob a licença Apache-2.0. Você pode usar, modificar e redistribuir o software, inclusive comercialmente, respeitando os termos da licença.')}{' '}
          <a href={licenseUrl} target="_blank" rel="noreferrer" className={linkClass}>{t('Leia o texto completo da licença.')}</a>
        </p>
      </Block>
      <Block title={t('Sem garantia')}>
        <p>{t('Conforme a licença, o software é fornecido "no estado em que se encontra", sem garantias de qualquer tipo. Valide backups, restores e janelas de PITR no seu ambiente antes de depender deles.')}</p>
      </Block>
      <Block title={t('Componentes de terceiros')}>
        <p>{t('As imagens de runtime incluem engines e ferramentas com licenças próprias (por exemplo, SSPL no MongoDB e AGPL-3.0 no MinIO). Verifique se o seu uso está de acordo com cada uma; a lista está em THIRD-PARTY-NOTICES.md no repositório.')}</p>
      </Block>
      <Block title={t('Responsabilidade operacional')}>
        <p>{t('A infraestrutura, o storage, os acessos e as políticas de retenção são definidos e operados por você. Resultados de RPO e RTO variam com volume, rede, storage e capacidade do servidor.')}</p>
      </Block>
    </>
  );
}

function PrivacyContent() {
  return (
    <>
      <Block title={t('Este site')}>
        <p>{t('Este é um site estático. Não usa cookies de rastreamento, analytics, formulários nem contas de usuário. A única informação guardada no seu navegador é a preferência de idioma (localStorage).')}</p>
        <p>{t('O provedor de hospedagem pode registrar dados técnicos de acesso, como endereço IP e navegador, em seus próprios logs, conforme a política dele.')}</p>
      </Block>
      <Block title={t('O software DunckOps')}>
        <p>{t('O DunckOps roda na sua infraestrutura e não envia telemetria. Bancos, credenciais, backups e logs ficam no seu ambiente e no storage que você configurar.')}</p>
        <p>{t('As únicas chamadas externas são a consulta de novas versões em get.dunckops.com, o download de imagens ao instalar ou atualizar e os canais de alerta que você configurar.')}</p>
      </Block>
      <Block title={t('Contato')}>
        <p>
          {t('Dúvidas sobre o projeto:')}{' '}
          <a href={issuesUrl} target="_blank" rel="noreferrer" className={linkClass}>GitHub Issues</a>.{' '}
          {t('Questões de segurança:')}{' '}
          <a href={securityUrl} target="_blank" rel="noreferrer" className={linkClass}>{t('política de segurança')}</a>.
        </p>
      </Block>
    </>
  );
}
