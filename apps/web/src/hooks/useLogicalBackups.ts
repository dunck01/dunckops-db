import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '../lib/api';

export interface LogicalBackup {
  id: string; status: 'pending' | 'running' | 'completed' | 'failed'; trigger: string; createdAt: string; completedAt?: string | null;
  sizeBytes?: number | null; serverVersion?: string | null; tableCount?: number | null; rowCount?: number | null; error?: string | null;
  verificationStatus: 'not_verified' | 'verified' | 'failed'; verifiedAt?: string | null; verificationMessage?: string | null;
}
export interface LogicalBackupsView { supported: boolean; reason?: string | null; items: LogicalBackup[] }

// Logical dumps of external / cloud-managed databases (RDS, Cloud SQL, Atlas...).
export function useLogicalBackups(databaseId: string, enabled = true) {
  return useQuery({
    queryKey: ['logical-backups', databaseId],
    queryFn: async () => (await api.get<LogicalBackupsView>(`/databases/${databaseId}/logical-backups`)).data,
    enabled: enabled && !!databaseId,
    refetchInterval: (query) => !query.state.data?.supported ? false
      : query.state.data.items.some(b => b.status === 'pending' || b.status === 'running') ? 5000 : 60000,
  });
}

function useLogicalMutation<T>(databaseId: string, run: (input: T) => Promise<unknown>) {
  const qc = useQueryClient();
  return useMutation({ mutationFn: run, onSuccess: () => qc.invalidateQueries({ queryKey: ['logical-backups', databaseId] }), retry: false });
}

export const useStartLogicalBackup = (databaseId: string) =>
  useLogicalMutation<void>(databaseId, async () => (await api.post(`/databases/${databaseId}/logical-backups`)).data);
export const useVerifyLogicalBackup = (databaseId: string) =>
  useLogicalMutation<string>(databaseId, async (backupId) => (await api.post(`/databases/${databaseId}/logical-backups/${backupId}/verify`)).data);
export const useDeleteLogicalBackup = (databaseId: string) =>
  useLogicalMutation<string>(databaseId, async (backupId) => api.delete(`/databases/${databaseId}/logical-backups/${backupId}`));
export const useRestoreLogicalBackup = (databaseId: string) =>
  useLogicalMutation<{ backupId: string; name: string; username: string; password: string }>(databaseId, async ({ backupId, ...body }) =>
    (await api.post<{ jobId: string }>(`/databases/${databaseId}/logical-backups/${backupId}/restore`, body)).data);
