import { useQuery, useMutation, useQueryClient } from '@tanstack/react-query';
import { api } from '../lib/api';
import type { ServerAgentWorkflowKind, ServerAgentWorkflowOverview } from '@dunckops/contracts';
import type { DockerContainer, PagedResult, Server } from '@dunckops/contracts';
export type { DockerContainer, Server } from '@dunckops/contracts';

export interface ServerPreparationChecks {
  postgres?: { available?: boolean };
  dataDirectory?: { found?: boolean; path?: string };
  permissions?: { readable?: boolean };
  archiveCommand?: { configured?: boolean };
}

export interface ServerPreparationResult {
  success: boolean;
  walgInstallation?: { success: boolean; logs?: string; arch?: string; error?: string };
  readiness?: { ready?: boolean; checks?: ServerPreparationChecks };
  snippet?: { sql: string; shell: string; envVars: Record<string, string> };
}

export interface ArchiveVerificationResult {
  success: boolean;
  message?: string;
}

export function useServers(page = 1, pageSize = 10, enabled = true) {
  return useQuery({
    queryKey: ['servers', page, pageSize],
    queryFn: async () => {
      const res = await api.get('/servers', { params: { page, pageSize } });
      return res.data as PagedResult<Server>;
    },
    enabled,
    refetchInterval: enabled ? 10000 : false, // 10 segundos de polling
  });
}

export function useDockerContainers(all = false, enabled = true) {
  return useQuery({
    queryKey: ['docker-containers', all],
    queryFn: async () => {
      const res = await api.get('/docker/containers', { params: { all } });
      return res.data.containers as DockerContainer[];
    },
    enabled,
    retry: false,
  });
}

export function useCreateServer() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (data: {
      name: string;
      host: string;
      sshPort: number;
      sshUser: string;
      sshKey?: string;
      sshPassword?: string;
      expectedFingerprint: string;
      operationId: string;
    }) => {
      const res = await api.post('/servers', data);
      return res.data as { server: Pick<Server, 'id' | 'name'>; bootstrap: { operationId: string; state: NonNullable<Server['bootstrapState']> } };
    },
    onSettled: () => {
      qc.invalidateQueries({ queryKey: ['servers'] });
    },
    gcTime: 0,
    retry: false,
  });
}

export function useProbeServerHostKey() {
  return useMutation({
    mutationFn: async (data: { host: string; sshPort: number }) => {
      const res = await api.post('/servers/host-key', data);
      return res.data as { code: string; fingerprint?: string };
    },
    retry: false,
  });
}

export function useReconcileServerBootstrap() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async ({ serverId, operationId }: { serverId: string; operationId: string }) => {
      const res = await api.post(`/servers/${serverId}/bootstrap/${operationId}/reconcile`);
      return res.data as { state: NonNullable<Server['bootstrapState']>; confirmed: boolean };
    },
    onSettled: () => {
      qc.invalidateQueries({ queryKey: ['servers'] });
    },
    retry: false,
  });
}

export function useResumeServerBootstrap() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async ({ serverId, operationId, ...credentials }: {
      serverId: string; operationId: string; sshUser: string; sshKey?: string; sshPassword?: string;
    }) => {
      const res = await api.post(`/servers/${serverId}/bootstrap/${operationId}/resume`, credentials);
      return res.data as { bootstrap: { operationId: string; state: NonNullable<Server['bootstrapState']> } };
    },
    onSettled: () => {
      qc.invalidateQueries({ queryKey: ['servers'] });
    },
    gcTime: 0,
    retry: false,
  });
}

export type BootstrapRecoveryOutcome = 'never_started_clean' | 'stopped_clean' | 'rebooted_clean' | 'resources_remain' | 'interrupted_unknown' |
  'busy' | 'ownership_conflict' | 'not_root' | 'unavailable' | 'legacy_unverifiable' | 'state_changed';

export function useRecoverServerBootstrap() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async ({ serverId, operationId, ...credentials }: {
      serverId: string; operationId: string; sshUser: string; sshKey?: string; sshPassword?: string;
    }) => {
      const res = await api.post(`/servers/${serverId}/bootstrap/${operationId}/recover`, credentials);
      return res.data as { state: NonNullable<Server['bootstrapState']>; outcome: BootstrapRecoveryOutcome };
    },
    onSettled: () => {
      qc.invalidateQueries({ queryKey: ['servers'] });
    },
    gcTime: 0,
    retry: false,
  });
}

export function useTestServerConnection() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (serverId: string) => {
      const res = await api.post(`/servers/${serverId}/test`);
      return res.data as ServerPreparationResult;
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['servers'] });
    },
  });
}

export function useDeleteServer() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (serverId: string) => {
      await api.delete(`/servers/${serverId}`);
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['servers'] });
    },
  });
}

export function usePrepareServer() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async ({ serverId, storageConfigId }: { serverId: string; storageConfigId?: string }) => {
      const res = await api.post(`/servers/${serverId}/prepare`, { storageConfigId: storageConfigId || undefined });
      return res.data as ArchiveVerificationResult;
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['servers'] });
    },
  });
}

export function useVerifyArchive() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (serverId: string) => {
      const res = await api.post(`/servers/${serverId}/verify-archive`);
      return res.data;
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['servers'] });
    },
  });
}

export interface ServerAgentStatus {
  serverId: string;
  bindingId: string | null;
  bindingState: string | null;
  agentInstanceId: string | null;
  bindingRevision: number | null;
  attemptId: string | null;
  attemptState: string | null;
  attemptRevision: number | null;
  review?: {
    lastRecordedStep: 'prepare_control' | 'install_runtime' | 'stage_credential' | 'launch_agent' | 'verify_identity' | 'unknown';
    lastRecordedAt: string | null;
    canReviewLaunchRecovery: boolean;
    canReviewPreparation?: boolean;
    canConfirmPreparation?: boolean;
  } | null;
}

export interface DiscoveredServerContainer {
  id: string;
  name: string;
  image: string;
  engine: string;
  state: string;
}

export function useServerAgentStatus(serverId: string | null) {
  return useQuery({
    queryKey: ['server-agent', serverId],
    queryFn: async () => (await api.get(`/servers/${serverId}/agent`)).data as ServerAgentStatus,
    enabled: !!serverId,
    retry: false,
  });
}

function useAgentMutation<TResult>(path: (input: { serverId: string; bindingId?: string; attemptId?: string; operationId?: string }) => string) {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (input: { serverId: string; bindingId?: string; attemptId?: string; operationId?: string; body?: unknown }) => {
      const res = await api.post(path(input), input.body ?? {});
      return res.data as TResult;
    },
    onSettled: (_data, _error, input) => {
      qc.invalidateQueries({ queryKey: ['server-agent', input.serverId] });
    },
    retry: false,
    gcTime: 0,
  });
}

export function useReserveServerAgent() {
  return useAgentMutation<{ bindingId: string; state: string }>(
    ({ serverId, operationId }) => `/servers/${serverId}/agent/reservations/${operationId}`);
}

export function useReserveServerAgentAttempt() {
  return useAgentMutation<{ attemptId: string; state: string }>(
    ({ serverId, bindingId, attemptId }) => `/servers/${serverId}/agent/${bindingId}/attempts/${attemptId}`);
}

export function useInspectServerAgent() {
  return useAgentMutation<{ status: string }>(
    ({ serverId, bindingId, attemptId }) => `/servers/${serverId}/agent/${bindingId}/attempts/${attemptId}/inspect`);
}

export function useInstallServerRuntime() {
  return useAgentMutation<{ state: string; code?: string | null }>(
    ({ serverId, bindingId, attemptId }) => `/servers/${serverId}/agent/${bindingId}/attempts/${attemptId}/runtime`);
}

export function useInitializeServerAgentLedger() {
  return useAgentMutation<{ state: string }>(
    ({ serverId, bindingId, attemptId }) => `/servers/${serverId}/agent/${bindingId}/attempts/${attemptId}/ledger`);
}

export function useStageServerAgentCredential() {
  return useAgentMutation<{ state: string }>(
    ({ serverId, bindingId, attemptId }) => `/servers/${serverId}/agent/${bindingId}/attempts/${attemptId}/credential`);
}

export function useLaunchServerAgent() {
  return useAgentMutation<{ state: string; code?: string | null }>(
    ({ serverId, bindingId, attemptId }) => `/servers/${serverId}/agent/${bindingId}/attempts/${attemptId}/launch`);
}

export function useServerAgentWorkflow(serverId: string) {
  return useQuery({
    queryKey: ['server-agent-workflow', serverId],
    queryFn: async () => (await api.get(`/servers/${serverId}/agent/workflow`)).data as ServerAgentWorkflowOverview,
    retry: false,
    // Poll only the catalog, never SSH or a mutating endpoint. This also expires old observations in the UI.
    refetchInterval: 10000,
  });
}

export function useManageServerAgentWorkflow() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (input: { serverId: string; action: 'diagnose' | 'plan' | 'execute' | 'observe' | 'cancel' | 'continue';
      workflowId?: string; planHash?: string; kind?: ServerAgentWorkflowKind; installDocker?: boolean; downloadImage?: boolean;
      access?: { useSavedSshAccess?: boolean; rootPrivateKey?: string; rootPassword?: string } }) => {
      const suffix = input.action === 'plan' || input.action === 'diagnose' ? `/${input.action}`
        : input.action === 'cancel' ? `/${input.workflowId}/cancel` : `/${input.workflowId}/${input.planHash}/${input.action}`;
      const body = input.action === 'plan' ? { kind: input.kind, installDocker: input.installDocker, downloadImage: input.downloadImage } : input.access ?? {};
      return (await api.post(`/servers/${input.serverId}/agent/workflow${suffix}`, body,
        { timeout: 13 * 60 * 1000 })).data as ServerAgentWorkflowOverview;
    },
    onSuccess: (data, input) => qc.setQueryData(['server-agent-workflow', input.serverId], data),
    onSettled: (_data, _error, input) => {
      qc.invalidateQueries({ queryKey: ['server-agent', input.serverId] });
      qc.invalidateQueries({ queryKey: ['server-agent-workflow', input.serverId] });
      qc.invalidateQueries({ queryKey: ['servers'] });
    },
    retry: false,
    gcTime: 0,
  });
}

export function useReconcileServerAgentLedger() {
  return useAgentMutation<{ state: string; code?: string }>(
    ({ serverId, bindingId, attemptId }) => `/servers/${serverId}/agent/${bindingId}/attempts/${attemptId}/ledger/reconcile`);
}

export function useConfirmServerAgentLedger() {
  return useAgentMutation<{ state: string; code?: string }>(
    ({ serverId, bindingId, attemptId }) => `/servers/${serverId}/agent/${bindingId}/attempts/${attemptId}/ledger/confirm`);
}

export type ServerAgentSavedAccessStatus = 'ready' | 'additional_access_required' | 'unavailable';

export function useCheckServerAgentSavedAccess() {
  return useMutation({
    mutationFn: async (input: { serverId: string; bindingId: string; attemptId: string }) =>
      (await api.get(`/servers/${input.serverId}/agent/${input.bindingId}/attempts/${input.attemptId}/access`)).data as { status: ServerAgentSavedAccessStatus },
    retry: false,
    gcTime: 0,
  });
}

export function useRelocateServerAgentTransport() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (input: { serverId: string; host: string; port: number }) =>
      (await api.post(`/servers/${input.serverId}/agent/transport`, { host: input.host, port: input.port })).data as
        { verified: boolean; host: string; port: number; transportRevision: number },
    onSettled: (_data, _error, input) => {
      qc.invalidateQueries({ queryKey: ['server-agent', input.serverId] });
      qc.invalidateQueries({ queryKey: ['servers'] });
    },
    retry: false,
  });
}

export function useReconcileServerAgentLaunch() {
  return useAgentMutation<{ state: string; code?: string | null }>(
    ({ serverId, bindingId, attemptId }) => `/servers/${serverId}/agent/${bindingId}/attempts/${attemptId}/reconcile`);
}

export function useActivateServerAgent() {
  return useAgentMutation<{ bindingState: string; attemptState: string; activated: boolean }>(
    ({ serverId, bindingId, attemptId }) => `/servers/${serverId}/agent/${bindingId}/attempts/${attemptId}/activate`);
}

export function useDiscoverServerContainers() {
  return useMutation({
    mutationFn: async (serverId: string) => {
      const res = await api.get(`/servers/${serverId}/containers`);
      return res.data as { containers: DiscoveredServerContainer[]; hostName: string; hostDaemonId: string };
    },
    retry: false,
  });
}

export function useRegisterDiscoveredSource() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (body: {
      projectId: string; containerId: string; engine: string; scope: string; databaseName: string; name: string; serverId: string;
      credentials?: { username: string; password: string };
    }) => (await api.post('/engine-sources', body)).data,
    onSuccess: () => { qc.invalidateQueries({ queryKey: ['engine-sources'] }); },
    retry: false,
    gcTime: 0,
  });
}
