import { t } from '../lib/i18n';
import { Bug, ExternalLink, MessagesSquare, ShieldAlert, BookOpen } from 'lucide-react';
import { Card, CardContent } from '../components/ui/Card';

const repositoryUrl = 'https://github.com/dunck01/dunckops-db';

const links = [
  {
    icon: Bug,
    title: () => t('Relatar um problema'),
    description: () => t('Abra uma issue com a versão, a engine, os passos para reproduzir e os logs sem segredos.'),
    href: `${repositoryUrl}/issues`,
  },
  {
    icon: MessagesSquare,
    title: () => t('Perguntas e ideias'),
    description: () => t('Use as Discussions do GitHub para dúvidas de uso, sugestões e troca com a comunidade.'),
    href: `${repositoryUrl}/discussions`,
  },
  {
    icon: BookOpen,
    title: () => t('Documentação'),
    description: () => t('Guias de instalação, operação de engines, backups, PITR e restauração.'),
    href: `${repositoryUrl}/tree/main/Docs`,
  },
  {
    icon: ShieldAlert,
    title: () => t('Vulnerabilidade de segurança'),
    description: () => t('Não abra issue pública: siga a política de segurança para um relato privado.'),
    href: `${repositoryUrl}/security/policy`,
  },
];

export function SupportPage() {
  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-2xl font-semibold text-slate-100">{t('Suporte e comunidade')}</h1>
        <p className="mt-1 text-sm text-slate-400">
          {t('O DunckOps é open source (Apache-2.0). O suporte acontece no repositório público do projeto.')}
        </p>
      </div>
      <div className="grid gap-4 md:grid-cols-2">
        {links.map(({ icon: Icon, title, description, href }) => (
          <a key={href} href={href} target="_blank" rel="noopener noreferrer" className="block">
            <Card className="h-full">
              <CardContent className="flex gap-4 p-5">
                <Icon className="mt-0.5 h-5 w-5 shrink-0 text-primary-400" aria-hidden="true" />
                <div className="space-y-1">
                  <div className="flex items-center gap-2 text-sm font-semibold text-slate-100">
                    {title()}
                    <ExternalLink className="h-3.5 w-3.5 text-slate-500" aria-hidden="true" />
                  </div>
                  <p className="text-sm text-slate-400">{description()}</p>
                </div>
              </CardContent>
            </Card>
          </a>
        ))}
      </div>
    </div>
  );
}
