import { FileQuestion } from 'lucide-react';
import { t } from '../lib/i18n';

const faqItems: { question: string; answer: string }[] = [
  {
    question: 'Por que não basta um dump agendado?',
    answer: 'O dump só volta até a hora em que rodou, e ninguém confere se ele restaura. O DunckOps arquiva o log nativo de cada motor para voltar a um minuto exato, testa o restore em ambiente isolado e avisa quando a cadeia tem lacunas.',
  },
  {
    question: 'Funciona com bancos em nuvem como RDS, Cloud SQL ou Atlas?',
    answer: 'Sim, para PostgreSQL, MySQL, MariaDB e MongoDB. O DunckOps faz dumps lógicos nativos criptografados no storage que você escolher, restaura o mais novo toda semana para provar que funciona e permite restaurar em um banco gerenciado. O PITR desses bancos continua com o provedor.',
  },
  {
    question: 'Funciona com mais de um servidor?',
    answer: 'Sim. Além da VPS onde o DunckOps está instalado, você pode conectar servidores dedicados por SSH. O agente instalado neles cria e protege PostgreSQL, MySQL, MariaDB, MongoDB e Cassandra, e backup, PITR, verificação e restore passam pelo túnel do agente.',
  },
  {
    question: 'Quais versões são suportadas?',
    answer: 'PostgreSQL 14 a 19; MySQL 8.4 para bancos novos (cópias a partir do 8.0); MariaDB 11.4 (cópias a partir do 10.11); MongoDB 8.0 e 8.2 (cópias a partir do 7.0); Apache Cassandra 5.0 em node único, sem counters, materialized views, triggers, UDF e UDA.',
  },
  {
    question: 'É gratuito mesmo? Existe versão paga?',
    answer: 'Sim, é gratuito. O DunckOps é open source sob Apache-2.0, sem planos, limites comerciais ou licença para ativar. Todos os recursos estão disponíveis em qualquer instalação; você paga apenas a sua infraestrutura.',
  },
  {
    question: 'O DunckOps envia dados para fora da minha VPS?',
    answer: 'Não. Não há telemetria nem validação externa. Bancos, credenciais, backups e logs ficam na sua infraestrutura e no storage que você configurar. As únicas chamadas externas são a consulta de novas versões em get.dunckops.com, o download de imagens ao instalar ou atualizar e os canais de alerta que você configurar.',
  },
  {
    question: 'Dá para testar um restore sem risco?',
    answer: 'Sim. O restore sempre vai para um banco novo e isolado, sem tocar na produção, e a verificação automática restaura os backups na agenda que você escolher, conferindo tabelas e linhas. O teste usa CPU, disco e rede da sua VPS.',
  },
  {
    question: 'Os backups podem ser criptografados?',
    answer: 'Sim. Em PostgreSQL você ativa a criptografia ao criar o banco, e os backups e o WAL são cifrados antes de irem para o storage. Os backups lógicos de bancos em nuvem são sempre criptografados. A chave fica no seu painel: mantenha uma cópia dele, porque sem a chave esses backups não podem ser restaurados.',
  },
  {
    question: 'O que é o banco espelho com atraso?',
    answer: 'É um PostgreSQL já restaurado que aplica WAL com atraso proposital. Pode ajudar contra erro lógico ou falha restrita à origem. Na mesma VPS, não protege contra perda ou indisponibilidade dessa VPS.',
  },
  {
    question: 'Como consigo suporte?',
    answer: 'Pelo GitHub: abra uma issue para problemas (com versão, engine e logs sem segredos) e use as Discussions para dúvidas e ideias. Vulnerabilidades seguem a política de segurança, com relato privado.',
  },
  {
    question: 'Preciso contratar infraestrutura e storage?',
    answer: 'Sim: VPS, storage e tráfego ficam sob a sua contratação e controle. Os backups vão para o disco local da VPS por padrão, e você pode usar o seu próprio MinIO, S3, Cloudflare R2, S3 compatível, Azure Blob, SFTP ou um NAS, com cópia em um segundo destino.',
  },
  {
    question: 'O RPO e o RTO são garantidos?',
    answer: 'Não há garantia genérica. O DunckOps apresenta valores observados por instalação; resultados variam com volume, rede, storage, WAL e capacidade do servidor.',
  },
];

export function FAQSection() {
  return (
    <section id="faq" className="py-24">
      <div className="mx-auto max-w-7xl px-4 sm:px-6 lg:px-8">
        <div className="flex flex-col gap-4 md:flex-row md:items-end md:justify-between">
          <div>
            <p className="landing-label">{t('Dúvidas')}</p>
            <h2 className="mt-3 text-3xl font-bold text-white sm:text-4xl">{t('Perguntas frequentes')}</h2>
          </div>
           <FileQuestion className="h-10 w-10 text-primary-400" aria-hidden="true" />
        </div>
        <div className="mt-10 grid gap-4 md:grid-cols-2">
          {faqItems.map((item) => (
            <article key={item.question} className="editorial-case p-5 transition-[border-color,box-shadow]">
              <h3 className="font-semibold text-slate-100">{t(item.question)}</h3>
              <p className="mt-3 text-sm leading-6 text-slate-400">{t(item.answer)}</p>
            </article>
          ))}
          <article className="editorial-case p-5">
            <h3 className="font-semibold text-slate-100">{t('Janela PITR, retenção e RPO são a mesma coisa?')}</h3>
            <p className="mt-3 text-sm leading-6 text-slate-400">{t('Não. A janela PITR limita os pontos de recuperação autorizados, em horas. A retenção limita a conservação de backups, em dias. O RPO indica a possível perda de dados e depende da captura e confirmação dos logs. Nenhuma configuração garante cobertura sem artefatos válidos.')}</p>
          </article>
        </div>
      </div>
    </section>
  );
}
