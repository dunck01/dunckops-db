import { useEffect, useRef } from 'react';
import { useMutation, useQuery } from '@tanstack/react-query';
import type { AxiosRequestConfig } from 'axios';
import { isAxiosError } from 'axios';
import type { EngineJobView, EngineManagedSource, EngineOperationCapabilitiesResponse, EngineOperationSourcesResponse, EngineOperationCommand, EngineOperationResponse, PhysicalSnapshotCommand, PhysicalSnapshotResponse } from '@dunckops/contracts';
import { api } from '../lib/api';
import { createOperationId } from '../lib/createOperationId';

export function useEngineOperationCapabilities(enabled: boolean, companyId?: string) {
  return useQuery({
    queryKey: ['engine-operations', 'capabilities', companyId],
    enabled,
    retry: false,
    queryFn: async ({ signal }) => {
      try {
        return (await api.get<EngineOperationCapabilitiesResponse>('/engine-operations/capabilities', { signal })).data;
      } catch { throw new Error('capabilities_unavailable'); }
    },
  });
}

export function useEngineOperationSources(enabled: boolean, companyId?: string) {
  return useQuery({
    queryKey: ['engine-operations', 'sources', companyId],
    enabled,
    retry: false,
    queryFn: async ({ signal }) => {
      try {
        return (await api.get<EngineOperationSourcesResponse>('/engine-operations/sources', { signal })).data;
      } catch { throw new Error('sources_unavailable'); }
    },
  });
}

export function useEngineOperation() {
  const transient = useRef<{
    command: EngineOperationCommand | PhysicalSnapshotCommand;
    signal: AbortSignal;
    timeout: number;
    onResult: (result: EngineOperationResponse) => void;
  } | null>(null);

  useEffect(() => () => {
    if (transient.current && 'password' in transient.current.command.parameters) {
      transient.current.command.parameters.password = '';
      transient.current.command.parameters.username = '';
    }
    if (transient.current && 'replicationPassword' in transient.current.command.parameters) {
      transient.current.command.parameters.replicationPassword = '';
      transient.current.command.parameters.replicationUser = '';
    }
    transient.current = null;
  }, []);

  const mutation = useMutation({
    // Credentials and response payloads never become MutationCache variables/data.
    mutationFn: async () => {
      const pending = transient.current;
      if (!pending) throw new Error('operation_cancelled');
      const physical = pending.command.operation === 'physical-snapshot';
      const payload = pending.command.operation === 'physical-snapshot'
        ? { engine: pending.command.engine, ...pending.command.parameters }
        : { parameters: pending.command.parameters };
      let abort = () => {};
      const cancellation = new Promise<never>((_, reject) => {
        abort = () => reject(new Error('operation_cancelled'));
        pending.signal.addEventListener('abort', abort, { once: true });
      });
      try {
        if (pending.signal.aborted) throw new Error('operation_cancelled');
        const capture = ['physical-snapshot', 'snapshot'].includes(pending.command.operation);
        if (capture && 'sourceContainer' in pending.command.parameters) {
          const command = pending.command;
          const sourceContainer = pending.command.parameters.sourceContainer;
          const registered = (await api.get<{ sources: EngineManagedSource[] }>('/engine-sources', { signal: pending.signal })).data.sources;
          const candidates = registered.filter(s => s.engine === command.engine && s.containerId === sourceContainer && !s.isRestoreTarget);
          if (candidates.length !== 1) throw new Error('registered_source_required');
          const source = candidates[0];
          if (capture && (!source.storageConfigId || !source.isActive || source.state !== 'active')) {
            throw new Error('registered_source_storage_required');
          }
          const jobId = createOperationId();
          const response = await api.post<EngineJobView>('/engine-jobs/', {
            jobId, sourceId: source.sourceId, engine: command.engine, operation: command.operation,
            parameters: command.parameters, publishRemote: capture,
            storageConfigId: capture ? source.storageConfigId : undefined,
          }, { signal: pending.signal, timeout: 30000, _skipAuthRefresh: true } as AxiosRequestConfig & { _skipAuthRefresh: boolean })
            .then(response => { response.config.data = undefined; return response; }, (error: unknown) => {
              if (isAxiosError(error) && error.config) error.config.data = undefined;
              throw new Error('operation_request_failed');
            });
          if ('password' in command.parameters) { command.parameters.password = ''; command.parameters.username = ''; }
          let job = response.data;
           const publish = () => pending.onResult({ operationId: job.operationId, engine: command.engine, operation: command.operation,
             state: job.state, details: { jobId: job.jobId,
               ...(capture && job.state != "waiting-for-schema" ? { snapshotId: job.operationId, storageConfigId: source.storageConfigId, publishRemote: true } : {}),
               ...(command.engine === "cassandra" && job.code ? { code: job.code } : {}),
               targetSourceId: job.targetSourceId, nativeDispatchedAtUtc: job.nativeDispatchedAtUtc } });
           publish();
           const deadline = Date.now() + pending.timeout;
           let pollingDelay = 5000;
           while (!['completed', 'failed', 'cancelled', 'completion_unknown', 'waiting-for-schema'].includes(job.state)) {
             if (Date.now() >= deadline) throw new Error('operation_monitoring_timeout');
            await Promise.race([new Promise(resolve => window.setTimeout(resolve, pollingDelay)), cancellation]);
            try {
              job = (await api.get<EngineJobView>(`/engine-jobs/${jobId}`, { signal: pending.signal })).data;
              pollingDelay = 5000;
            } catch (error) {
              if (!isAxiosError(error) || error.response?.status !== 429) throw error;
              const retryAfter = String(error.response.headers['retry-after'] ?? '60');
              const seconds = Number(retryAfter);
              const delay = Number.isFinite(seconds) ? seconds * 1000 : Date.parse(retryAfter) - Date.now();
              pollingDelay = Number.isFinite(delay) ? Math.max(5000, Math.min(60000, delay)) : 60000;
              continue;
            }
            if (transient.current === pending && !pending.signal.aborted) publish();
          }
          return;
        }
        const response = await Promise.race([
          api.post<EngineOperationResponse | PhysicalSnapshotResponse>(
            physical ? '/physical-snapshots' : `/engine-operations/${pending.command.engine}/${pending.command.operation}`,
            payload,
            { signal: pending.signal, timeout: pending.timeout, _skipAuthRefresh: true, validateStatus: status => status >= 200 && status < 600 } as AxiosRequestConfig & { _skipAuthRefresh: boolean },
          ).then(response => {
            response.config.data = undefined;
            return response;
          }, (error: unknown) => {
            if (isAxiosError(error) && error.config) error.config.data = undefined;
            throw new Error('operation_request_failed');
          }),
          cancellation,
        ]);
        let data: EngineOperationResponse;
        if (physical) {
          const snapshot = response.data as PhysicalSnapshotResponse;
          if (response.status < 200 || response.status >= 300 || !snapshot || typeof snapshot.snapshotId !== 'string' ||
            snapshot.engine !== pending.command.engine || snapshot.scope !== 'instance' || typeof snapshot.state !== 'string' ||
            typeof snapshot.relativePath !== 'string' || typeof snapshot.manifestSha256 !== 'string' || !snapshot.manifest) {
            throw new Error('physical_snapshot_response_unavailable');
          }
          data = { operationId: snapshot.snapshotId, engine: snapshot.engine, operation: 'physical-snapshot', state: snapshot.state,
            details: { snapshotId: snapshot.snapshotId, scope: snapshot.scope, relativePath: snapshot.relativePath,
              manifestSha256: snapshot.manifestSha256, manifest: snapshot.manifest } };
        } else data = response.data as EngineOperationResponse;
        if (!data || typeof data.operationId !== 'string' || data.engine !== pending.command.engine ||
          data.operation !== pending.command.operation || typeof data.state !== 'string' ||
          !data.details || typeof data.details !== 'object' || Array.isArray(data.details)) {
          throw new Error('operation_invalid_response');
        }
        if (transient.current === pending && !pending.signal.aborted) pending.onResult({
          operationId: data.operationId, engine: data.engine, operation: data.operation, state: data.state, details: data.details,
        });
      } catch (error) {
        // Native/Axios errors can retain credentials, SQL output and request bodies.
        if (error instanceof Error && ['registered_source_required', 'registered_source_storage_required'].includes(error.message)) {
          // eslint-disable-next-line preserve-caught-error -- original error may hold credentials; never attach it as cause.
          throw new Error(error.message);
        }
        // eslint-disable-next-line preserve-caught-error -- original error may hold credentials; never attach it as cause.
        throw new Error('operation_response_unavailable');
      } finally {
        pending.signal.removeEventListener('abort', abort);
        if ('password' in payload) { payload.password = ''; payload.username = ''; }
        if ('password' in pending.command.parameters) {
          pending.command.parameters.password = '';
          pending.command.parameters.username = '';
        }
        if ('replicationPassword' in pending.command.parameters) {
          pending.command.parameters.replicationPassword = '';
          pending.command.parameters.replicationUser = '';
        }
        if (transient.current === pending) transient.current = null;
      }
    },
    retry: false,
    gcTime: 0,
    networkMode: 'always',
  });

  return {
    isPending: mutation.isPending,
    run: async (command: EngineOperationCommand | PhysicalSnapshotCommand, signal: AbortSignal, timeoutMinutes: number, onResult: (result: EngineOperationResponse) => void) => {
      if (transient.current) throw new Error('operation_already_pending');
      transient.current = { command, signal, timeout: Math.min(120, Math.max(1, timeoutMinutes)) * 60000, onResult };
      try { await mutation.mutateAsync(); }
      finally {
        if ('password' in command.parameters) { command.parameters.password = ''; command.parameters.username = ''; }
        if ('replicationPassword' in command.parameters) { command.parameters.replicationPassword = ''; command.parameters.replicationUser = ''; }
        transient.current = null;
        mutation.reset();
      }
    },
  };
}
