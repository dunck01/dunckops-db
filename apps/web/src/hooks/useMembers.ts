import { t } from '../lib/i18n';
import { useQuery, useMutation, useQueryClient } from '@tanstack/react-query';
import { api } from '../lib/api';
import type { DatabasePermission } from './useUsers';

export type MemberRole = 'owner' | 'admin' | 'user';
export type MemberAccessScope = 'AllDatabases' | 'SelectedDatabases';

export const SELECTABLE_PERMISSIONS = [
  {
    id: 'test_connection' as DatabasePermission,
    label: t("Testar conexão"),
    description: t("Executar teste de conexão do banco"),
    category: t("Banco de Dados"),
  },
  {
    id: 'data:read' as DatabasePermission,
    label: t("Consultas e Dados (Leitura)"),
    description: t("Executar consultas de leitura e visualizar tabelas ou coleções"),
    category: t("Dados e Consultas"),
  },
  {
    id: 'data:write' as DatabasePermission,
    label: t("Escrita de Dados"),
    description: t("Inserir, atualizar e excluir registros ou documentos"),
    category: t("Dados e Consultas"),
  },
  {
    id: 'backup:view' as DatabasePermission,
    label: t("Visualizar Backups"),
    description: t("Consultar histórico de backups e políticas"),
    category: t("Backups e PITR"),
  },
  {
    id: 'backup:trigger' as DatabasePermission,
    label: t("Disparar Backups"),
    description: t("Iniciar backups manuais e arquivamento de logs"),
    category: t("Backups e PITR"),
  },
  {
    id: 'pitr:view' as DatabasePermission,
    label: t("Visualizar pontos de restauração"),
    description: t("Consultar a linha do tempo PITR disponível"),
    category: t("Backups e PITR"),
  },
  {
    id: 'pitr:restore' as DatabasePermission,
    label: t("Restauração e PITR"),
    description: t("Restaurar instâncias e validar pontos no tempo"),
    category: t("Backups e PITR"),
  },
  {
    id: 'standby:manage' as DatabasePermission,
    label: t("Gerenciar Delayed Standby"),
    description: t("Pausar, retomar e reconfigurar atraso do espelho"),
    category: t("Espelhos e Auditoria"),
  },
  {
    id: 'standby:promote' as DatabasePermission,
    label: t("Promover Delayed Standby"),
    description: t("Promover espelho atrasado para primário em emergências"),
    category: t("Espelhos e Auditoria"),
  },
  {
    id: 'audit:view' as DatabasePermission,
    label: t("Logs de Auditoria"),
    description: t("Visualizar trilhas de auditoria das operações"),
    category: t("Espelhos e Auditoria"),
  },
] as const;

export const PERMISSION_TEMPLATES = {
  readOnly: {
    label: t("Apenas Leitura"),
    description: t("Consultas SELECT e visualização de backups"),
    permissions: ['data:read', 'backup:view'] as DatabasePermission[],
  },
  dataEditor: {
    label: t("Editor de Dados"),
    description: t("Consultas SELECT e alteração de registros"),
    permissions: ['data:read', 'data:write', 'backup:view'] as DatabasePermission[],
  },
  devops: {
    label: t("Operações e Backups"),
    description: t("Backups, PITR e gerenciamento de espelhos"),
    permissions: [
      'backup:view',
      'backup:trigger',
      'pitr:view',
      'pitr:restore',
      'standby:manage',
      'standby:promote',
    ] as DatabasePermission[],
  },
  full: {
    label: t("Completo (Todas)"),
    description: t("Todas as permissões técnicas disponíveis"),
    permissions: [
      'test_connection',
      'data:read',
      'data:write',
      'backup:view',
      'backup:trigger',
      'pitr:view',
      'pitr:restore',
      'standby:manage',
      'standby:promote',
      'audit:view',
    ] as DatabasePermission[],
  },
};

export const MEMBER_PERMISSION_PRESETS = {
  viewer: {
    label: t("Visualizador"),
    role: 'User',
    permissions: ['database:view', 'data:read'],
  },
  devops: {
    label: 'DevOps',
    role: 'User',
    permissions: [
      'database:view',
      'backup:view',
      'backup:trigger',
      'pitr:view',
      'pitr:restore',
      'standby:manage',
      'standby:promote',
    ],
  },
  dataEditor: {
    label: t("Editor de Dados"),
    role: 'User',
    permissions: ['database:view', 'data:read', 'data:write'],
  },
  dba: {
    label: t("Completo"),
    role: 'User',
    permissions: [
      'database:view',
      'test_connection',
      'backup:view',
      'backup:trigger',
      'pitr:view',
      'pitr:restore',
      'data:read',
      'data:write',
      'standby:manage',
      'standby:promote',
      'audit:view',
    ],
  },
} satisfies Record<
  string,
  { label: string; role: 'User'; permissions: DatabasePermission[] }
>;

export type MemberPermissionPreset = keyof typeof MEMBER_PERMISSION_PRESETS;

export interface Member {
  id: string;
  userId: string;
  name: string;
  email: string;
  role: MemberRole;
  accessScope: 'alldatabases' | 'selecteddatabases' | 'AllDatabases' | 'SelectedDatabases';
  accessibleDatabaseIds: string[];
}

export function useMembers(companyId?: string) {
  return useQuery({
    queryKey: ['members', companyId],
    queryFn: async (): Promise<Member[]> => {
      if (!companyId) return [];
      const res = await api.get<{ members: Member[] }>(`/companies/${companyId}/members`);
      return res.data.members;
    },
    enabled: !!companyId,
  });
}

export function useAddMember(companyId?: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async (data: {
      name: string;
      email: string;
      password: string;
      role: 'User' | 'Admin' | 'Owner';
      permissions?: DatabasePermission[];
      accessScope: MemberAccessScope;
      databaseIds: string[];
    }) => {
      const response = await api.post<{ id: string }>(`/companies/${companyId}/members`, data);
      return response.data;
    },
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['members', companyId] });
    },
  });
}

export function useUpdateMember(companyId?: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async (data: {
      targetUserId: string;
      name?: string;
      email?: string;
      role?: 'User' | 'Admin' | 'Owner';
      permissions?: DatabasePermission[];
      accessScope?: MemberAccessScope;
      databaseIds?: string[];
    }) => {
      const { targetUserId, ...payload } = data;
      await api.put(`/companies/${companyId}/members/${targetUserId}`, payload);
    },
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['members', companyId] });
    },
  });
}

export function useRemoveMember(companyId?: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async (targetUserId: string) => {
      await api.delete(`/companies/${companyId}/members/${targetUserId}`);
    },
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['members', companyId] });
    },
  });
}

export function useChangeMemberPassword(companyId?: string) {
  return useMutation({
    mutationFn: async (data: { targetUserId: string; newPassword: string }) => {
      await api.put(`/companies/${companyId}/members/${data.targetUserId}/password`, {
        newPassword: data.newPassword,
      });
    },
  });
}
