import { useEffect, useRef } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '../lib/api';
import type { Alert, BackupPolicy, DashboardData, HostMetricSnapshot, JobListItem, LocalEnvironmentStatus, MetricSnapshot, OperationalOnboardingSummary, PitrTimelineData, UseLocalDemoEnvironmentResult } from '@dunckops/contracts';
export type { Alert, BackupPolicy, DashboardData, DashboardJobMetric, HostMetricSnapshot, JobListItem, LocalEnvironmentStatus, MetricSnapshot, OperationalOnboardingSummary, PitrTimelineData, UseLocalDemoEnvironmentResult } from '@dunckops/contracts';

export function useDashboard() {
  return useQuery({
    queryKey: ['dashboard'],
    queryFn: async () => {
      const res = await api.get('/dashboard');
      return res.data as DashboardData;
    },
    refetchInterval: 30000,
  });
}

export function useAlerts(filters: Record<string, string> = {}) {
  return useQuery({
    queryKey: ['alerts', filters],
    queryFn: async () => {
      const res = await api.get('/alerts', { params: filters });
      return res.data as { alerts: Alert[]; pendingCount: number };
    },
    refetchInterval: 30000,
  });
}

export function useAcknowledgeAlert() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (alertId: string) => {
      const res = await api.post(`/alerts/${alertId}/acknowledge`);
      return res.data.alert as Alert;
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['alerts'] });
      qc.invalidateQueries({ queryKey: ['dashboard'] });
    },
  });
}

export function useDatabaseMetrics(databaseId: string | undefined) {
  return useQuery({
    queryKey: ['database-metrics', databaseId],
    queryFn: async () => {
      const res = await api.get(`/databases/${databaseId}/metrics`);
      return res.data as { latestSnapshot: MetricSnapshot | null; history: MetricSnapshot[]; advancedMetricsEnabled: boolean };
    },
    enabled: !!databaseId,
    refetchInterval: 30000,
  });
}

export function useHostMetrics() {
  return useQuery({
    queryKey: ['host-metrics'],
    queryFn: async () => {
      const res = await api.get('/host-metrics');
      return res.data as { latest: HostMetricSnapshot | null; history: HostMetricSnapshot[] };
    },
    refetchInterval: 60000,
    refetchIntervalInBackground: true,
  });
}

export function usePitrTimeline(databaseId: string | undefined) {
  return useQuery({
    queryKey: ['pitr-timeline', databaseId],
    queryFn: async () => {
      const res = await api.get(`/databases/${databaseId}/pitr/timeline`);
      return res.data as PitrTimelineData;
    },
    enabled: !!databaseId,
    refetchInterval: 30000,
  });
}

export function useBackupPolicy(databaseId: string | undefined) {
  return useQuery({
    queryKey: ['backup-policy', databaseId],
    queryFn: async () => {
      const res = await api.get(`/databases/${databaseId}/backup-policy`);
      return res.data.backupPolicy as BackupPolicy | null;
    },
    enabled: !!databaseId,
  });
}

export function useBackupPolicies() {
  return useQuery({
    queryKey: ['backup-policies'],
    queryFn: async () => {
      const res = await api.get('/backup-policies');
      return res.data.backupPolicies as BackupPolicy[];
    },
  });
}

export function useSaveBackupPolicy() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (data: Partial<BackupPolicy>) => {
      const payload = {
        ...data,
        projectId: data.projectId || null,
        databaseInstanceId: data.databaseInstanceId || null,
      };
      const res = data.id
        ? await api.put(`/backup-policies/${data.id}`, payload)
        : await api.post('/backup-policies', payload);
      return res.data;
    },
    onSuccess: (policy) => {
      qc.invalidateQueries({ queryKey: ['backup-policies'] });
      qc.invalidateQueries({ queryKey: ['backup-policy'] });
      qc.invalidateQueries({ queryKey: ['backup-policies', 'summary'] });
      qc.invalidateQueries({ queryKey: ['onboarding-summary'] });
      if (policy.databaseInstanceId) qc.invalidateQueries({ queryKey: ['backup-policy', policy.databaseInstanceId] });
    },
  });
}

export function useOperationalOnboardingSummary() {
  return useQuery({
    queryKey: ['onboarding-summary'],
    queryFn: async () => {
      const res = await api.get('/onboarding-summary');
      return res.data as OperationalOnboardingSummary;
    },
    refetchInterval: 30000,
  });
}

export function useLocalEnvironmentStatus() {
  return useQuery({
    queryKey: ['local-environment'],
    queryFn: async () => {
      const res = await api.get('/local-environment');
      return res.data as LocalEnvironmentStatus;
    },
    refetchInterval: 30000,
  });
}

export function useUseLocalDemoEnvironment() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async () => {
      const res = await api.post('/local-environment/use-demo');
      return res.data as UseLocalDemoEnvironmentResult;
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['onboarding-summary'] });
      qc.invalidateQueries({ queryKey: ['local-environment'] });
      qc.invalidateQueries({ queryKey: ['projects'] });
      qc.invalidateQueries({ queryKey: ['databases'] });
      qc.invalidateQueries({ queryKey: ['storage-configs'] });
    },
  });
}

export function useBackupPolicySummary() {
  return useQuery({
    queryKey: ['backup-policies', 'summary'],
    queryFn: async () => {
      const res = await api.get('/backup-policies/summary');
      return res.data as { hasPolicies: boolean; policyCount: number };
    },
  });
}

export function useBackupPreview() {
  return useMutation({
    mutationFn: async (databaseInstanceId: string) => {
      const res = await api.post('/backups/preview', { databaseInstanceId });
      return res.data.preview as {
        command: string;
        recovery?: string | null;
        executionMode?: string | null;
        sourceContainer?: string | null;
        pgDataPath?: string | null;
        storageProvider?: string | null;
        storageBucket?: string | null;
        storagePrefix?: string | null;
      };
    },
  });
}

export function useRestorePreview() {
  return useMutation({
    mutationFn: async (data: { databaseInstanceId: string; restorePoint?: string; targetDataDirectory?: string }) => {
      const res = await api.post('/restores/preview', data);
      return res.data.preview as { command: string; recovery?: string | null };
    },
  });
}

export function useValidateRestore() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async ({ databaseId, restorePoint }: { databaseId: string; restorePoint?: string }) => {
      const res = await api.post(`/databases/${databaseId}/validate-restore`, { restorePoint });
      return res.data.restoreJob;
    },
    onSuccess: () => qc.invalidateQueries({ queryKey: ['restore-job'] }),
    onSettled: (_data, _error, variables) => {
      qc.invalidateQueries({ queryKey: ['backups', variables?.databaseId] });
      qc.invalidateQueries({ queryKey: ['jobs'] });
      qc.invalidateQueries({ queryKey: ['pitr', variables?.databaseId] });
      qc.invalidateQueries({ queryKey: ['database-compliance-report', variables?.databaseId] });
    },
  });
}

export function useJobs(filters: Record<string, string> = {}, enabled = true, companyId?: string) {
  return useQuery({
    queryKey: companyId ? ['jobs', filters, companyId] : ['jobs', filters],
    queryFn: async ({ signal }) => {
      const res = await api.get('/jobs', { params: filters, signal });
      return res.data as { jobs: JobListItem[] };
    },
    enabled,
    refetchInterval: (query) => {
      if (filters.status === 'completed') return false;
      const hasActiveJob = query.state.data?.jobs?.some((item) =>
        ['pending', 'running', 'pauserequested', 'cancellationrequested'].includes(item.job.status));
      return hasActiveJob ? 5000 : 30000;
    },
  });
}

export function useJobCompletionRefresh(companyId: string | undefined) {
  const qc = useQueryClient();
  const { data } = useJobs({}, !!companyId, companyId);
  const observed = useRef<{ companyId?: string; statuses: Map<string, string> | null }>({ statuses: null });

  useEffect(() => {
    if (observed.current.companyId !== companyId || !companyId) {
      observed.current = { companyId, statuses: null };
    }
    if (!companyId || !data) return;

    const initialSnapshot = observed.current.statuses === null;
    const statuses = observed.current.statuses ?? new Map<string, string>();
    let shouldRefresh = false;
    for (const { job } of data.jobs) {
      if (!initialSnapshot && statuses.get(job.id) !== job.status &&
          ['completed', 'failed', 'cancelled'].includes(job.status)) {
        shouldRefresh = true;
      }
      statuses.set(job.id, job.status);
    }
    observed.current.statuses = statuses;

    if (shouldRefresh) {
      for (const key of ['projects', 'project', 'databases', 'database', 'dashboard']) {
        qc.invalidateQueries({ queryKey: [key] });
      }
    }
  }, [companyId, data, qc]);
}

export function useJob(jobId: string | undefined) {
  return useQuery({
    queryKey: ['job', jobId],
    queryFn: async () => {
      const res = await api.get(`/jobs/${jobId}`);
      return res.data;
    },
    enabled: !!jobId,
    refetchInterval: (query) => {
      const status = query.state.data?.job?.status;
      return ['pending', 'running', 'pauserequested', 'cancellationrequested'].includes(status) ? 3000 : false;
    },
  });
}

export function useReprocessJob() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (jobId: string) => {
      const res = await api.post(`/jobs/${jobId}/reprocess`);
      return res.data;
    },
    onSuccess: (_, jobId) => {
      qc.invalidateQueries({ queryKey: ['job', jobId] });
      qc.invalidateQueries({ queryKey: ['jobs'] });
    },
  });
}

export type JobControlAction = 'pause' | 'resume' | 'cancel' | 'delete';

export function useControlJob() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async ({ jobId, action }: { jobId: string; action: JobControlAction }) => {
      const res = action === 'delete'
        ? await api.delete(`/jobs/${jobId}`)
        : await api.post(`/jobs/${jobId}/${action}`);
      return res.data as { status?: string | null; deleted?: boolean };
    },
    onSuccess: (_, variables) => {
      qc.invalidateQueries({ queryKey: ['job', variables.jobId] });
      qc.invalidateQueries({ queryKey: ['jobs'] });
    },
  });
}

export function useReprocessJobsBulk() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (jobIds: string[]) => {
      const res = await api.post('/jobs/reprocess-bulk', { jobIds });
      return res.data;
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['jobs'] });
    },
  });
}

export function useDownloadDiagnostics() {
  return useMutation({
    mutationFn: async (maxLines?: number) => {
      const res = await api.get('/operational/diagnostics/logs', {
        params: maxLines ? { maxLines } : undefined,
        responseType: 'blob',
      });

      const blob = new Blob([res.data], { type: 'text/plain' });
      const url = window.URL.createObjectURL(blob);
      const link = document.createElement('a');
      link.href = url;
      link.setAttribute('download', 'dunckops-diagnostics.log');
      document.body.appendChild(link);
      link.click();

      link.parentNode?.removeChild(link);
      window.URL.revokeObjectURL(url);
    },
  });
}

export interface QueryPerformanceHistoryPoint {
  collectedAt: string;
  meanTimeMs: number;
  calls: number;
}

export interface QueryPerformanceTrend {
  queryHash: string;
  queryText: string;
  totalCalls: number;
  totalTimeMs: number;
  averageMeanTimeMs: number;
  maxTimeMs: number;
  minTimeMs: number;
  totalRows: number;
  sharedBlksHit: number;
  sharedBlksRead: number;
  history: QueryPerformanceHistoryPoint[];
}

export function useQueryPerformanceTrending(databaseId: string | undefined, period: string = '24h', top: number = 10) {
  return useQuery({
    queryKey: ['query-performance-trending', databaseId, period, top],
    queryFn: async () => {
      const res = await api.get(`/databases/${databaseId}/queries/trending`, {
        params: { period, top },
      });
      return res.data as { trends: QueryPerformanceTrend[]; advancedMetricsEnabled: boolean };
    },
    enabled: !!databaseId,
    refetchInterval: 30000,
  });
}
