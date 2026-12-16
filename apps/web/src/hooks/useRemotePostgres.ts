import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '../lib/api';
import type { AxiosRequestConfig } from 'axios';
import type {
  RemotePostgresProvision,
  RemotePostgresCatalogEntry,
  RemotePostgresBackup,
  RemotePostgresBackups,
  RemotePostgresRestore,
  RemotePostgresRestores,
  RemotePostgresSeedResult,
  RemotePostgresProtections,
  RemotePostgresProtection,
  RemotePostgresRecoveryStatus,
} from '@dunckops/contracts';
export type { RemotePostgresProvision, RemotePostgresRestore } from '@dunckops/contracts';

const mutationConfig: AxiosRequestConfig & { _skipAuthRefresh: boolean } = { _skipAuthRefresh: true };

export function useRemotePostgres(serverId: string) {
  return useQuery({
    queryKey: ['remote-postgres', serverId],
    queryFn: async () => (await api.get(`/servers/${serverId}/remote-postgres`)).data as RemotePostgresProvision[],
    retry: false,
  });
}

export function useRemotePostgresProvisioningEnabled(serverId: string) {
  return useQuery({
    queryKey: ['remote-postgres-enabled', serverId],
    queryFn: async () => (await api.get(`/servers/${serverId}/remote-postgres/provisioning-enabled`)).data as { enabled: boolean },
    retry: false,
    staleTime: 5 * 60_000,
  });
}

export function useRemotePostgresAction(serverId: string) {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (input: { operationId: string; action: 'reserve' | 'execute' | 'reconcile' | 'catalog' | 'inspect'; projectId?: string; name?: string }) =>
      (await api.post(`/servers/${serverId}/remote-postgres/${input.operationId}/${input.action}`,
        input.action === 'reserve' ? { projectId: input.projectId, name: input.name } : {}, mutationConfig)).data as RemotePostgresProvision,
    onSettled: () => {
      qc.invalidateQueries({ queryKey: ['remote-postgres', serverId] });
      qc.invalidateQueries({ queryKey: ['remote-postgres-catalog'] });
      qc.invalidateQueries({ queryKey: ['projects'] });
      qc.invalidateQueries({ queryKey: ['project'] });
    },
    retry: false,
    gcTime: 0,
  });
}

export function useRemotePostgresCatalog(projectId?: string) {
  return useQuery({
    queryKey: ['remote-postgres-catalog', projectId],
    queryFn: async () => (await api.get<RemotePostgresCatalogEntry[]>('/remote-postgres/catalog', { params: { projectId } })).data,
    retry: false,
  });
}

export function useRemotePostgresBackups(serverId: string, provisionId: string, enabled: boolean) {
  return useQuery({
    queryKey: ['remote-postgres-backups', serverId, provisionId],
    queryFn: async () => (await api.get<RemotePostgresBackups>(`/servers/${serverId}/remote-postgres/${provisionId}/backups`)).data,
    enabled,
    retry: false,
    refetchInterval: query => query.state.error ? false : 10000,
    refetchOnWindowFocus: false,
  });
}

export function useRemotePostgresBackupAction(serverId: string, provisionId: string) {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (input: { backupId: string; reconcile?: boolean; localStorageAcknowledged?: boolean }) =>
      (await api.post<RemotePostgresBackup>(`/servers/${serverId}/remote-postgres/${provisionId}/backups/${input.backupId}${input.reconcile ? '/reconcile' : ''}`,
        input.reconcile ? {} : { localStorageAcknowledged: input.localStorageAcknowledged }, mutationConfig)).data,
    onSettled: () => { qc.invalidateQueries({ queryKey: ['remote-postgres-backups', serverId, provisionId] }); },
    retry: false,
    gcTime: 0,
  });
}

export function useRemotePostgresSeed(serverId: string, provisionId: string) {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async () =>
      (await api.post<RemotePostgresSeedResult>(`/servers/${serverId}/remote-postgres/${provisionId}/seed`, {}, mutationConfig)).data,
    onSettled: () => {
      qc.invalidateQueries({ queryKey: ['remote-postgres', serverId] });
      qc.invalidateQueries({ queryKey: ['remote-postgres-catalog'] });
    },
    retry: false,
    gcTime: 0,
  });
}

export function useRemotePostgresRestores(serverId: string, provisionId: string, enabled: boolean) {
  return useQuery({
    queryKey: ['remote-postgres-restores', serverId, provisionId],
    queryFn: async () => (await api.get<RemotePostgresRestores>(`/servers/${serverId}/remote-postgres/${provisionId}/restores`)).data,
    enabled,
    retry: false,
    refetchInterval: query => query.state.error ? false : 10000,
    refetchOnWindowFocus: false,
  });
}

export function useRemotePostgresRestoreAction(serverId: string, provisionId: string) {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (input: { restoreId: string; backupId?: string; targetName?: string; isolatedDestinationAcknowledged?: boolean; reconcile?: boolean }) =>
      (await api.post<RemotePostgresRestore>(
        `/servers/${serverId}/remote-postgres/${provisionId}/restores/${input.restoreId}${input.reconcile ? '/reconcile' : ''}`,
        input.reconcile ? {} : {
          backupId: input.backupId,
          targetName: input.targetName,
          isolatedDestinationAcknowledged: input.isolatedDestinationAcknowledged,
        },
        mutationConfig
      )).data,
    onSettled: () => {
      qc.invalidateQueries({ queryKey: ['remote-postgres-restores', serverId, provisionId] });
      qc.invalidateQueries({ queryKey: ['remote-postgres', serverId] });
    },
    retry: false,
    gcTime: 0,
  });
}

export function useRemotePostgresProtections(serverId: string, provisionId: string, enabled: boolean) {
  return useQuery({
    queryKey: ['remote-postgres-protection', serverId, provisionId],
    queryFn: async () => (await api.get<RemotePostgresProtections>(`/servers/${serverId}/remote-postgres/${provisionId}/protection`)).data,
    enabled, retry: false, refetchOnWindowFocus: false,
    refetchInterval: query => query.state.error ? false : 10000,
  });
}
export function useRemotePostgresProtectionAction(serverId: string, provisionId: string) {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (input: { protectionId: string; action: 'queue' | 'reconcile' | 'archive-backup' | 'stop' | 'fence'; storageConfigId?: string; backupId?: string }) =>
      (await api.post<RemotePostgresProtection>(`/servers/${serverId}/remote-postgres/${provisionId}/protection/${input.protectionId}${
        input.action === 'reconcile' ? '/reconcile' : input.action === 'archive-backup' ? '/backups' : input.action === 'stop' ? '/stop' : input.action === 'fence' ? '/fence-unstarted' : ''}`,
      input.action === 'reconcile' ? {} : input.action === 'fence' ? { permanentDispatchFenceAcknowledged: true } : { storageConfigId: input.storageConfigId, backupId: input.backupId, acknowledged: true }, mutationConfig)).data,
    onSettled: () => { qc.invalidateQueries({ queryKey: ['remote-postgres-protection', serverId, provisionId] }); },
    retry: false, gcTime: 0,
  });
}
export function useRemotePostgresRecovery(serverId: string, provisionId: string, enabled: boolean) {
  return useQuery({
    queryKey: ['remote-postgres-recovery', serverId, provisionId],
    queryFn: async () => (await api.get<RemotePostgresRecoveryStatus>(`/servers/${serverId}/remote-postgres/${provisionId}/recovery`)).data,
    enabled, retry: false, refetchOnWindowFocus: false,
    refetchInterval: query => query.state.error ? false : 10000,
  });
}
