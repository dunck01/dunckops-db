import { t } from './i18n';

export function formatJobType(type: string) {
  switch (type) {
    case 'backup': return 'Backup';
    case 'database_import': return t("Importação de banco");
    case 'database_provision': return t("Provisionamento de banco");
    case 'validation_restore': return t("Validação de restore");
    case 'restore': return 'Restore';
    case 'httpwebhook': return 'Webhook HTTP';
    case 'customscript': return t("Script Customizado");
    case 'engine_database_restore': return t("Restauração em banco novo");
    case 'engine_initial_protection': return t("Proteção do banco");
    case 'engine_restore_verification': return t("Verificação de restore");
    case 'engine_operation': return t("Operação nativa do banco");
    case 'storage_migration': return t("Migração de storage");
    default: return type.charAt(0).toUpperCase() + type.replace(/_/g, ' ').slice(1);
  }
}

const statusLabels: Record<string, string> = {
  COMPLETED: "concluído", FAILED: "falhou", DEADLETTER: "DLQ", CANCELED: "cancelado", CANCELLED: "cancelado",
  PENDING: "pendente", RUNNING: "em execução",
};

// Worker timeline events are persisted in Portuguese (older rows without accents): render them in the UI language.
export function formatJobLog(message: string) {
  const started = /^Execu(?:ç|c)(?:ã|a)o do job (\S+) iniciada com sucesso\.$/.exec(message);
  if (started) return t("Execução do job {{v0}} iniciada.", { v0: formatJobType(started[1].toLowerCase()) });
  const finished = /^Execu(?:ç|c)(?:ã|a)o finalizada com status: ([A-Z]+)$/.exec(message);
  if (finished) return t("Execução finalizada: {{v0}}.", { v0: t(statusLabels[finished[1]] ?? finished[1]) });
  return t(message);
}
