import { HardDrive, History, Bell, FileCheck2, DatabaseZap, Cloud, Server, LayoutDashboard, LockKeyhole } from 'lucide-react';
import { Card, CardContent } from './ui/Card';
import { t } from '../lib/i18n';

// Everything here must match what the self-hosted product delivers today (dunckops-db); limits are stated, not hidden.
export function FeaturesSection() {
  const features = [
    { icon: History, title: 'PITR nos 5 motores', description: 'PostgreSQL (WAL), MySQL e MariaDB (binlog), MongoDB (oplog) e Apache Cassandra 5.0 (commitlog). Volte ao minuto antes do erro, dentro da janela de recuperação comprovada.' },
    { icon: FileCheck2, title: 'Restore testado de verdade', description: 'Os backups são restaurados em ambiente isolado na agenda que você escolher, com prova de que tabelas e linhas batem. Se falhar, você recebe um alerta.' },
    { icon: DatabaseZap, title: 'Recuperação em banco novo', description: 'O restore cria um banco novo, isolado e já protegido. Em PostgreSQL também há branches para testar e banco espelho com atraso.' },
    { icon: Cloud, title: 'Bancos em nuvem também', description: 'RDS, Cloud SQL, Atlas ou servidor externo: dumps lógicos nativos criptografados, prova de restore semanal e restauração em banco gerenciado. O PITR desses bancos continua com o provedor.' },
    { icon: HardDrive, title: 'Seu storage, suas regras', description: 'S3, Cloudflare R2, MinIO, S3 compatível, Azure Blob, SFTP ou disco local/NAS, com cópia em um segundo destino e retenção GFS (hora, dia, semana, mês e ano).' },
    { icon: Server, title: 'Uma VPS ou vários servidores', description: 'O agente roda na sua VPS e, por SSH, em servidores dedicados com PostgreSQL, MySQL, MariaDB, MongoDB ou Cassandra. Bancos e backups não saem do seu ambiente.' },
    { icon: Bell, title: 'Alertas onde você já está', description: 'Falha de backup, lacuna na cadeia, RPO estourado e verificação concluída chegam por e-mail, webhook, Slack, Teams, Discord, Telegram ou Mattermost.' },
    { icon: LockKeyhole, title: 'Integridade e segurança', description: 'Manifestos SHA-256 em cada backup, criptografia dos backups lógicos e, em PostgreSQL, dos backups e do WAL. Segredos cifrados, 2FA, papéis por usuário, tokens de API e log de auditoria.' },
    { icon: LayoutDashboard, title: 'Operação no mesmo painel', description: 'Cliente SQL, explorador de tabelas, métricas do banco e da VPS, histórico de execuções e atualização pelo próprio painel, em português e inglês.' },
  ];

  return (
    <section id="recursos" className="relative py-24 sm:py-32">
      <div className="mx-auto max-w-7xl px-4 sm:px-6 lg:px-8 relative z-10">
        <div className="text-center">
          <p className="landing-label">{t('O que o DunckOps faz')}</p>
          <h2 className="mt-3 text-3xl font-bold tracking-[-0.03em] text-white sm:text-4xl">
             {t('Backup, prova de recuperação e operação, em um só lugar')}
          </h2>
         </div>
         <p className="mx-auto mt-4 max-w-2xl text-center leading-relaxed text-slate-400">
           {t('Backup existente não significa recuperação possível. O DunckOps protege, testa e mostra o que falta, rodando na sua infraestrutura.')}
         </p>

        <div className="mt-16 grid gap-6 sm:grid-cols-2 lg:grid-cols-3">
          {features.map((feature) => (
            <Card key={feature.title} className="capability-card group bg-black/50 border-white/10 hover:bg-white/[0.03] hover:border-primary-500/40">
              <CardContent className="py-8">
                <div className="flex h-12 w-12 items-center justify-center border border-primary-500/30 bg-primary-500/10">
                  <feature.icon className="h-6 w-6 text-primary-400" />
                </div>
                <h3 className="mt-6 text-lg font-bold text-slate-100">{t(feature.title)}</h3>
                <p className="mt-3 text-sm leading-relaxed text-slate-400">{t(feature.description)}</p>
              </CardContent>
            </Card>
          ))}
        </div>
      </div>
    </section>
  );
}
