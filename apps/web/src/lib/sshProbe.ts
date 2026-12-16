import { t } from './i18n';

// Localized text for host-key discovery codes (server onboarding and SFTP storage).
export function sshProbeMessage(code: string): string {
  switch (code) {
    case 'server_probe.target_not_allowed':
      return t('Destino não autorizado para descoberta. Configure SSH_ONBOARDING_ALLOWED_HOSTS no painel ou informe um fingerprint obtido por canal confiável.');
    case 'server_probe.timeout':
      return t('Tempo esgotado ao consultar a chave SSH. Verifique endereço, porta, rede e possíveis regras de firewall.');
    case 'server_probe.dns_failed':
      return t('Não foi possível resolver o nome do servidor. Verifique o endereço e o DNS configurado no painel.');
    case 'server_probe.connection_refused':
      return t('A conexão SSH foi recusada. Verifique se o serviço está ativo e escuta na porta configurada.');
    case 'server_probe.network_unreachable':
      return t('Não há rota de rede até o servidor. Verifique a rede, VPN e regras de acesso.');
    case 'server_probe.invalid_target':
      return t('Informe um endereço e uma porta SSH válidos.');
    default:
      return t('Não foi possível consultar a chave SSH. Verifique endereço, porta e conectividade.');
  }
}
