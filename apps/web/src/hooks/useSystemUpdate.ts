import { useQuery, useMutation, useQueryClient } from '@tanstack/react-query';
import { api } from '../lib/api';
import type { UpdateStatusDto, SystemUpdateOperation } from '@dunckops/contracts';
import { useEffect } from 'react';
export type { UpdateStatusDto } from '@dunckops/contracts';

export interface SystemVersionDto {
  version: string;
  /** Discreet link to the project's sponsors page; false when the installation hides it. */
  supportLinks?: boolean;
}

export function isVersionGreater(v1?: string, v2?: string): boolean {
  if (!v1 || !v2) return false;
  const p1 = v1.replace(/^[vV]/, '').split('.').map(n => parseInt(n, 10) || 0);
  const p2 = v2.replace(/^[vV]/, '').split('.').map(n => parseInt(n, 10) || 0);
  for (let i = 0; i < Math.max(p1.length, p2.length); i++) {
    const n1 = p1[i] ?? 0;
    const n2 = p2[i] ?? 0;
    if (n1 > n2) return true;
    if (n1 < n2) return false;
  }
  return false;
}

// States after which the updater does nothing more (blocked: a rollback waits for the control-database decision).
export const FINISHED_OPERATION_STATES = ['completed', 'failed', 'completion_unknown', 'blocked', 'aborted'];

// The running release reached the operation's target: at least it for an update, at most it for a rollback.
export function operationTargetReached(operation?: SystemUpdateOperation | null, current?: string): boolean {
  if (!operation?.targetVersion || !current) return false;
  return operation.kind === 'rollback'
    ? !isVersionGreater(current, operation.targetVersion)
    : !isVersionGreater(operation.targetVersion, current);
}

export function useSystemVersion(enabled = true) {
  return useQuery({
    queryKey: ['system-version'],
    queryFn: async () => {
      const { data } = await api.get<SystemVersionDto>('/system/version');
      return data;
    },
    enabled,
    staleTime: 1000 * 60 * 60,
  });
}

export function useUpdateStatus(enabled = true) {
  const query = useQuery({
    queryKey: ['system-update-status'],
    queryFn: async () => {
      const { data } = await api.get<UpdateStatusDto>('/system/update-status');
      return data;
    },
    enabled,
    refetchInterval: (query) => query.state.status === 'error' || query.state.data?.operationStatusAvailable === false ||
      !!sessionStorage.getItem('system-update-operation') || (query.state.data?.operation &&
      !FINISHED_OPERATION_STATES.includes(query.state.data.operation.state))
      ? 5000 : 1000 * 60 * 60 * 6,
    refetchIntervalInBackground: true,
  });
  useEffect(() => {
    const operation = query.data?.operation;
    if (!enabled) return;
    const pendingId = sessionStorage.getItem('system-update-operation');
    if (!pendingId) return;
    if (!operation) {
      // The API hides the operation once the running version reached its target: that is the completion signal.
      const target = sessionStorage.getItem('system-update-target');
      const rollback = sessionStorage.getItem('system-update-kind') === 'rollback';
      const current = query.data?.currentVersion;
      // Tabs from older builds stored no target: no pending update then means it finished.
      const reached = target
        ? !!current && (rollback ? !isVersionGreater(current, target) : !isVersionGreater(target, current))
        : !query.data?.updateAvailable;
      if (query.data?.operationStatusAvailable && reached) {
        clearPendingOperation();
        window.location.reload();
      }
      return;
    }
    if (pendingId !== operation.operationId) {
      clearPendingOperation();
      return;
    }
    if (['failed', 'completion_unknown', 'blocked', 'aborted'].includes(operation.state)) {
      clearPendingOperation();
    } else if (operation.state === 'completed' && query.data?.currentVersion === operation.targetVersion) {
      clearPendingOperation();
      window.location.reload();
    }
  }, [query.data, enabled]);
  return query;
}

function clearPendingOperation() {
  sessionStorage.removeItem('system-update-operation');
  sessionStorage.removeItem('system-update-target');
  sessionStorage.removeItem('system-update-kind');
}

function rememberPendingOperation(operation: SystemUpdateOperation, kind: 'update' | 'rollback') {
  sessionStorage.setItem('system-update-operation', operation.operationId);
  sessionStorage.setItem('system-update-target', operation.targetVersion);
  sessionStorage.setItem('system-update-kind', kind);
}

export function useTriggerRollback() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: async ({ targetVersion, restoreControlDb }: { targetVersion: string; restoreControlDb: boolean }) => {
      const { data } = await api.post<SystemUpdateOperation>('/system/rollback', { targetVersion, restoreControlDb });
      return data;
    },
    onSuccess: (operation) => {
      rememberPendingOperation(operation, 'rollback');
      client.setQueryData<UpdateStatusDto>(['system-update-status'], (previous) =>
        previous ? { ...previous, operation: { ...operation, kind: 'rollback' } } : previous);
      return client.invalidateQueries({ queryKey: ['system-update-status'] });
    },
    onError: () => client.invalidateQueries({ queryKey: ['system-update-status'] }),
  });
}

export function useTriggerUpdate() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: async (targetVersion: string) => {
      const { data } = await api.post<SystemUpdateOperation>('/system/update', { targetVersion });
      return data;
    },
    onSuccess: (operation) => {
      rememberPendingOperation(operation, 'update');
      client.setQueryData<UpdateStatusDto>(['system-update-status'], (previous) =>
        previous ? { ...previous, operation } : previous);
      return client.invalidateQueries({ queryKey: ['system-update-status'] });
    },
    onError: () => client.invalidateQueries({ queryKey: ['system-update-status'] }),
  });
}
