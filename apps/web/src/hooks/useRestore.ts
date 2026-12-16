import { useQuery, useMutation, useQueryClient } from '@tanstack/react-query';
import { api } from '../lib/api';
import type { RestoreJob, Backup, PagedResult } from '@dunckops/contracts';
export type { RestoreJob } from '@dunckops/contracts';

export interface CreateRestoreJobResponse {
  restoreJob: RestoreJob;
}

export function useRestoreBackupCatalog(databaseId: string | undefined, enabled: boolean) {
  return useQuery({
    queryKey: ['restore-backup-catalog', databaseId],
    enabled: !!databaseId && enabled,
    queryFn: async ({ signal }) => {
      const items: Backup[] = [];
      for (let page = 1; page <= 100; page++) {
        const { data } = await api.get<PagedResult<Backup>>(`/databases/${databaseId}/backups`,
          { params: { page, pageSize: 100 }, signal });
        items.push(...data.items);
        if (page * 100 >= data.totalCount || data.items.length === 0)
          return [...new Map(items.map(item => [item.id, item])).values()];
      }
      throw new Error('restore.backup_catalog_limit');
    },
    retry: false,
  });
}

export function useRestoreJob(id: string | undefined) {
  return useQuery({
    queryKey: ['restore-job', id],
    queryFn: async () => {
      const res = await api.get(`/restore-jobs/${id}`);
      return res.data.restoreJob as RestoreJob;
    },
    enabled: !!id,
    refetchInterval: (query) => {
      const status = query.state.data?.status?.toLowerCase();
      return !status || status === 'pending' || status === 'running' ? 3000 : false;
    },
  });
}

export function useCreateRestoreJob() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (data: {
      databaseId: string;
      restorePoint: string;
      targetName: string;
      targetConnectionString?: string;
      targetDataDirectory?: string;
      sourceDataDirectory?: string;
      isClone?: boolean;
      branchDatabaseName?: string;
      branchUsername?: string;
      branchPassword?: string;
      branchSourceMode?: 'backup' | 'current';
      sourceBackupId?: string;
    }) => {
      const res = await api.post(`/databases/${data.databaseId}/restore-jobs`, data);
      return res.data as CreateRestoreJobResponse;
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['databases'] });
      qc.invalidateQueries({ queryKey: ['jobs'] });
    },
    onSettled: (_data, _error, variables) => {
      qc.invalidateQueries({ queryKey: ['backups', variables?.databaseId] });
      qc.invalidateQueries({ queryKey: ['pitr', variables?.databaseId] });
      qc.invalidateQueries({ queryKey: ['jobs'] });
    },
  });
}
