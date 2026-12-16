import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '../lib/api';
import type { PagedResult } from '@dunckops/contracts';

export type CompanyRole = 'owner' | 'admin' | 'user';
export type AccessScope = 'all_databases' | 'selected_databases';
export type DatabasePermission =
  | 'database:view'
  | 'test_connection'
  | 'backup:view'
  | 'backup:trigger'
  | 'pitr:view'
  | 'pitr:restore'
  | 'data:read'
  | 'data:write'
  | 'standby:manage'
  | 'standby:promote'
  | 'audit:view';

export interface CompanyMember {
  id: string;
  role: CompanyRole;
  accessScope: AccessScope;
  user: { id: string; name: string; email: string; status: string };
  databaseAccessCount?: number;
}

export interface DatabaseAccessGrant {
  databaseInstanceId: string;
  databaseName: string;
  projectId: string;
  permissions: DatabasePermission[];
}

export function useMembers(enabled = true, page = 1, pageSize = 10) {
  return useQuery({
    queryKey: ['members', page, pageSize],
    queryFn: async () => {
      const res = await api.get('/companies/current/members', { params: { page, pageSize } });
      return res.data as PagedResult<CompanyMember>;
    },
    enabled,
  });
}

export function useCreateMember() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (data: { name: string; email: string; password: string; role: CompanyRole; accessScope: AccessScope }) => {
      const res = await api.post('/companies/current/members', data);
      return res.data.member as CompanyMember;
    },
    onSuccess: () => qc.invalidateQueries({ queryKey: ['members'] }),
  });
}

export function useUpdateMember() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async ({ id, data }: { id: string; data: Partial<{ name: string; role: CompanyRole; accessScope: AccessScope; status: string }> }) => {
      const res = await api.patch(`/companies/current/members/${id}`, data);
      return res.data.member as CompanyMember;
    },
    onSuccess: () => qc.invalidateQueries({ queryKey: ['members'] }),
  });
}

export function useDatabaseAccess(userId: string | undefined, pageSize = 100) {
  return useQuery({
    queryKey: ['database-access', userId, pageSize],
    queryFn: async () => {
      const firstPage = await api.get<PagedResult<DatabaseAccessGrant>>(
        `/users/${userId}/database-access`,
        { params: { page: 1, pageSize } },
      );
      const result = firstPage.data;
      const items = [...result.items];

      for (let page = 2; items.length < result.totalCount; page += 1) {
        const nextPage = await api.get<PagedResult<DatabaseAccessGrant>>(
          `/users/${userId}/database-access`,
          { params: { page, pageSize } },
        );
        if (nextPage.data.items.length === 0) break;
        items.push(...nextPage.data.items);
      }

      return { ...result, items };
    },
    enabled: !!userId,
  });
}

export function useUpdateDatabaseAccess() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async ({
      userId,
      databaseAccess,
    }: {
      userId: string;
      databaseAccess: Array<Pick<DatabaseAccessGrant, 'databaseInstanceId' | 'permissions'>>;
    }) => {
      const res = await api.put(`/users/${userId}/database-access`, { databaseAccess });
      return res.data as { ok: boolean };
    },
    onSuccess: (_, vars) => {
      qc.invalidateQueries({ queryKey: ['database-access', vars.userId] });
      qc.invalidateQueries({ queryKey: ['members'] });
    },
  });
}
