import { useMe } from './useAuth';

export type Action =
  | 'manage_members'
  | 'manage_company'
  | 'manage_projects'
  | 'manage_databases'
  | 'manage_backups'
  | 'manage_restores'
  | 'manage_settings';

export function usePermissions() {
  const { data } = useMe();
  const member = data?.member;

  const can = (action: Action): boolean => {
    if (!member) return false;

    const { role } = member;

    switch (action) {
      case 'manage_members':
      case 'manage_company':
      case 'manage_settings':
        // Apenas owner ou admin podem gerenciar membros e configurações globais
        return role === 'owner' || role === 'admin';
      
      case 'manage_projects':
      case 'manage_databases':
      case 'manage_backups':
      case 'manage_restores':
        return role === 'owner' || role === 'admin';

      default:
        return false;
    }
  };

  return { can };
}
