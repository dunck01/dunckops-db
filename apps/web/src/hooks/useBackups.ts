import { useQuery, useMutation, useQueryClient } from '@tanstack/react-query';
import { api } from '../lib/api';
import type { Backup, PagedResult, PitrStatus, ReplicationHealth } from '@dunckops/contracts';
export type { Backup } from '@dunckops/contracts';

export function useBackups(
  databaseId: string | undefined,
  page = 1,
  pageSize = 10,
  refetchInterval?: number | false | ((query: any) => number | false | undefined)
) {
  return useQuery({
    queryKey: ['backups', databaseId, page, pageSize],
    queryFn: async () => {
      const res = await api.get(`/databases/${databaseId}/backups`, { params: { page, pageSize } });
      return res.data as PagedResult<Backup>;
    },
    enabled: !!databaseId,
    refetchInterval,
  });
}

export function useCreateBackup() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (databaseId: string) => {
      const res = await api.post(`/databases/${databaseId}/backups`, {});
      return res.data;
    },
    onSuccess: (_, databaseId) => {
      qc.invalidateQueries({ queryKey: ['backups', databaseId] });
      qc.invalidateQueries({ queryKey: ['dashboard'] });
      qc.invalidateQueries({ queryKey: ['jobs'] });
    },
  });
}

export function usePitrStatus(databaseId: string | undefined) {
  return useQuery({
    queryKey: ['pitr', databaseId],
    queryFn: async () => {
      const res = await api.get(`/databases/${databaseId}/pitr`);
      return res.data as PitrStatus;
    },
    enabled: !!databaseId,
    refetchInterval: 30000,
  });
}

export function useReplicationHealth(databaseId: string | undefined) {
  return useQuery({
    queryKey: ['replication-health', databaseId],
    queryFn: async () => {
      const res = await api.get(`/databases/${databaseId}/replication-health`);
      return res.data as ReplicationHealth;
    },
    enabled: !!databaseId,
    refetchInterval: 30000,
  });
}

export function useDeletePendingBackup() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async ({ backupId }: { backupId: string }) => {
      await api.delete(`/backups/${backupId}`);
    },
    onSuccess: (_, vars) => {
      qc.invalidateQueries({ queryKey: ['backups'] });
      qc.invalidateQueries({ queryKey: ['backup', vars.backupId] });
    },
  });
}
