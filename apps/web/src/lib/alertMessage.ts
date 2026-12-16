import { t } from './i18n';

// Explicit producer templates also cover persisted Portuguese alerts. Never rewrite custom text.
const knownMessages = [
  {
    type: 'jobdelayed',
    pattern: /^Backup (?<name>.+) está atrasado ou com lock expirado\. Status atual: (?<status>[A-Za-z]+)\.$/s,
    key: 'Backup {{name}} está atrasado ou com lock expirado. Status atual: {{status}}.',
  },
  {
    type: 'jobdelayed',
    pattern: /^Job de restore está atrasado ou com lock expirado\. Status atual: (?<status>[A-Za-z]+)\.$/,
    key: 'Job de restore está atrasado ou com lock expirado. Status atual: {{status}}.',
  },
  {
    type: 'jobdelayed',
    pattern: /^Job de validação de restore está atrasado ou com lock expirado\. Status atual: (?<status>[A-Za-z]+)\.$/,
    key: 'Job de validação de restore está atrasado ou com lock expirado. Status atual: {{status}}.',
  },
  {
    type: 'repeatedbackupfailures',
    pattern: /^Backup apresentou (?<count>\d+) falhas na última hora\. Verifique os erros de backup, storage, credenciais e conectividade\.$/,
    key: 'Backup apresentou {{count}} falhas na última hora. Verifique os erros de backup, storage, credenciais e conectividade.',
  },
  {
    type: 'repeatedrestorefailures',
    pattern: /^Restore\/validação apresentou (?<count>\d+) falhas na última hora\. Verifique os erros, locks e conectividade\.$/,
    key: 'Restore/validação apresentou {{count}} falhas na última hora. Verifique os erros, locks e conectividade.',
  },
  {
    type: 'walarchiverstalled',
    pattern: /^O arquivador WAL registrou novas falhas e o último WAL confirmado excede o RPO configurado\.$/,
    key: 'O arquivador WAL registrou novas falhas e o último WAL confirmado excede o RPO configurado.',
  },
  {
    type: 'replicationunhealthy',
    pattern: /^A replicação externa possui (?<count>\d+) artefato\(s\) com falha\. Verifique credenciais, conectividade e o storage secundário\.$/,
    key: 'A replicação externa possui {{count}} artefato(s) com falha. Verifique credenciais, conectividade e o storage secundário.',
  },
  {
    type: 'replicationunhealthy',
    pattern: /^A replicação externa possui artefatos pendentes há mais de 20 minutos\. Verifique o worker e a conectividade com o storage secundário\.$/,
    key: 'A replicação externa possui artefatos pendentes há mais de 20 minutos. Verifique o worker e a conectividade com o storage secundário.',
  },
  {
    type: 'pitrcompromised',
    pattern: /^A detecção de Gaps de PITR identificou descontinuidades físicas na cadeia de backups para o banco '(?<name>.+)'\. Restores baseados em tempo podem falhar\.$/s,
    key: "A detecção de Gaps de PITR identificou descontinuidades físicas na cadeia de backups para o banco '{{name}}'. Restores baseados em tempo podem falhar.",
  },
  {
    type: 'storageunhealthy',
    pattern: /^A verificação do storage PITR não conseguiu listar ou verificar os WALs da base '(?<name>.+)'\. Verifique bucket, credenciais e conectividade\.$/s,
    key: "A verificação do storage PITR não conseguiu listar ou verificar os WALs da base '{{name}}'. Verifique bucket, credenciais e conectividade.",
  },
  {
    type: 'backupintegrityfailed',
    pattern: /^A integridade do backup (?<name>.+) não pôde ser comprovada: (?<diagnostic>.*)$/s,
    key: 'A integridade do backup {{name}} não pôde ser comprovada: {{diagnostic}}',
  },
  {
    type: 'restorevalidationfailed',
    pattern: /^A validação automatizada de restore \(Restore Drill\) para a base '(?<name>.+)' falhou\. Erro: (?<diagnostic>.*)$/s,
    key: "A validação automatizada de restore (Restore Drill) para a base '{{name}}' falhou. Erro: {{diagnostic}}",
  },
  {
    type: 'backupfailed',
    pattern: /^Backup do ERP staging falhou ao gravar o manifesto no storage; nova tentativa está pendente\.$/,
    key: 'Backup do ERP staging falhou ao gravar o manifesto no storage; nova tentativa está pendente.',
  },
  {
    type: 'walarchiverstalled',
    pattern: /^ERP staging ultrapassou o RPO de 10 minutos durante a janela de demonstração\.$/,
    key: 'ERP staging ultrapassou o RPO de 10 minutos durante a janela de demonstração.',
  },
  {
    type: 'pitrcompromised',
    pattern: /^Gap PITR detectado nas integrações de desenvolvimento; validar a cadeia de WAL antes de restaurar\.$/,
    key: 'Gap PITR detectado nas integrações de desenvolvimento; validar a cadeia de WAL antes de restaurar.',
  },
  {
    type: 'databaseunavailable',
    pattern: /^O container do banco '(?<name>.+)' não está em execução\. Backups, coleta de logs e PITR ficam interrompidos até ele voltar\.$/s,
    key: "O container do banco '{{name}}' não está em execução. Backups, coleta de logs e PITR ficam interrompidos até ele voltar.",
  },
  {
    type: 'pitrcompromised',
    pattern: /^A proteção contínua do banco '(?<name>.+)' está interrompida\. Abra o banco para ver o motivo e as ações disponíveis\.$/s,
    key: "A proteção contínua do banco '{{name}}' está interrompida. Abra o banco para ver o motivo e as ações disponíveis.",
  },
];

export function formatAlertMessage(type: string, message: string): string {
  const normalizedType = type.replaceAll('_', '').toLowerCase();
  for (const rule of knownMessages) {
    if (rule.type !== normalizedType) continue;
    const match = rule.pattern.exec(message);
    if (match?.[0] === message) return t(rule.key, match.groups);
  }
  return message;
}

const alertTypeLabels: Record<string, string> = {
  backupsizeexceeded: "Limite de tamanho excedido",
  nativerestoreverification: "Verificação de restore",
  backupfailed: "Backup falhou",
  backupintegrityfailed: "Integridade do backup",
  restorevalidationfailed: "Restore drill falhou",
  storageunhealthy: "Storage inacessível",
  replicationunhealthy: "Réplica externa com falha",
  pitrcompromised: "PITR comprometido",
  walarchiverstalled: "Archiver com falha",
  jobdelayed: "Job atrasado",
  workerschedulerstalled: "Agendador do worker parado",
  repeatedbackupfailures: "Falhas recorrentes de backup",
  repeatedrestorefailures: "Falhas recorrentes de restore",
  databaseunavailable: "Banco fora do ar",
};

export function formatAlertType(type: string): string {
  const label = alertTypeLabels[type.replaceAll('_', '').toLowerCase()];
  return label ? t(label) : type;
}
