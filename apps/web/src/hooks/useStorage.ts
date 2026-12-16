import { useQuery, useMutation, useQueryClient } from '@tanstack/react-query';
import { api } from '../lib/api';
import type { StorageConfig } from '@dunckops/contracts';
export type { StorageConfig } from '@dunckops/contracts';

export type StorageTestOperations = Record<string, string | boolean | number | null>;
export interface StorageTestResponse {
  storageConfig: { status: string; message?: string | null };
  result: { status: string; operations: StorageTestOperations };
}

export function useStorageConfigs(projectId: string | undefined) {
  return useQuery({
    queryKey: ['storage-configs', projectId],
    queryFn: async () => {
      const res = await api.get(`/projects/${projectId}/storage`);
      return res.data.storageConfigs as StorageConfig[];
    },
    enabled: !!projectId,
  });
}

export function useCompanyStorageConfigs() {
  return useQuery({
    queryKey: ['storage-configs'],
    queryFn: async () => {
      const res = await api.get('/storage-configs');
      return res.data.storageConfigs as StorageConfig[];
    },
  });
}

export function useCreateStorageConfig() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (data: {
      projectId: string;
      name: string;
      provider: string;
      endpoint: string;
      bucket: string;
      region?: string;
      prefix?: string;
      accessKeyId: string;
      secretAccessKey: string;
      replicationStorageConfigId?: string;
      hostKeyFingerprint?: string;
    }) => {
      const res = await api.post(`/projects/${data.projectId}/storage`, data);
      return res.data;
    },
    onSuccess: (_, vars) => {
      qc.invalidateQueries({ queryKey: ['storage-configs', vars.projectId] });
      qc.invalidateQueries({ queryKey: ['storage-configs'] });
      qc.invalidateQueries({ queryKey: ['projects'] });
    },
  });
}

export function useTestStorageConfig() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (storageConfigId: string) => {
      const res = await api.post(`/storage/${storageConfigId}/test`);
      return res.data as StorageTestResponse;
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['storage-configs'] });
    },
  });
}

export function useDeleteStorageConfig() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async ({ storageConfigId }: { storageConfigId: string }) => {
      await api.delete(`/storage/${storageConfigId}`);
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['storage-configs'] });
      qc.invalidateQueries({ queryKey: ['databases'] });
      qc.invalidateQueries({ queryKey: ['projects'] });
    },
  });
}

export function useUpdateStorageConfig() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (data: {
      projectId: string;
      storageConfigId: string;
      name: string;
      provider: string;
      endpoint: string;
      bucket: string;
      region?: string;
      prefix?: string;
      accessKeyId: string;
      secretAccessKey: string;
      replicationStorageConfigId?: string;
      hostKeyFingerprint?: string;
    }) => {
      const res = await api.put(`/storage/${data.storageConfigId}`, data);
      return res.data;
    },
    onSuccess: (_, vars) => {
      qc.invalidateQueries({ queryKey: ['storage-configs', vars.projectId] });
      qc.invalidateQueries({ queryKey: ['storage-configs'] });
      qc.invalidateQueries({ queryKey: ['projects'] });
      qc.invalidateQueries({ queryKey: ['databases'] });
    },
  });
}

export function useStorageBuckets(storageConfigId: string | undefined, enabled = false) {
  return useQuery({
    queryKey: ['storage-buckets', storageConfigId],
    queryFn: async () => {
      const res = await api.get(`/storage/${storageConfigId}/buckets`);
      return res.data.buckets as { name: string; hasDatabaseLinked: boolean; linkedDatabaseName: string | null }[];
    },
    enabled: !!storageConfigId && enabled,
  });
}

export function useImportDatabaseFromBucket() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (data: {
      projectId: string;
      storageConfigId: string;
      bucketName: string;
      serverId?: string | null;
      databaseInstanceName: string;
      databaseName: string;
      provider: string;
      dbUsername: string;
      dbPassword: string;
      port?: number;
      host?: string;
      postgresVersion?: string;
      backupPrefix?: string;
    }) => {
      const { projectId, ...payload } = data;
      const res = await api.post(`/projects/${projectId}/storage/import-database`, payload);
      return res.data as { restoreJobId: string };
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['databases'] });
      qc.invalidateQueries({ queryKey: ['restore-jobs'] });
    },
  });
}

export function useStorageBucketFolders(storageConfigId: string | undefined, bucketName: string | undefined, enabled = false) {
  return useQuery({
    queryKey: ['storage-bucket-folders', storageConfigId, bucketName],
    queryFn: async () => {
      if (!storageConfigId || !bucketName) return [];
      const res = await api.get(`/storage/${storageConfigId}/buckets/${encodeURIComponent(bucketName)}/folders`);
      return res.data.folders as string[];
    },
    enabled: !!storageConfigId && !!bucketName && enabled,
  });
}
