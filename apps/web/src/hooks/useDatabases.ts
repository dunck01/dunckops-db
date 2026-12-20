import { useQuery, useMutation, useQueryClient } from "@tanstack/react-query";
import { useEffect, useRef, useState } from "react";
import { api } from "../lib/api";
import { isEngineAvailable } from '../lib/engineAvailability';
import type {
  Backup,
  DatabaseInstance,
  DatabaseConnectionDiagnosticRequest,
  DatabaseConnectionDiagnosticResponse,
  PagedResult,
  ProvisioningCapabilities,
  CreateDatabaseResult,
  ProvisioningConsent,
} from "@dunckops/contracts";
export type { DatabaseInstance, EngineCapabilities } from "@dunckops/contracts";

export function useDatabases(
  projectId: string | undefined,
  page = 1,
  pageSize = 10,
  search = "",
) {
  return useQuery({
    queryKey: ["databases", projectId, page, pageSize, search],
    queryFn: async () => {
      const { data } = await api.get<PagedResult<DatabaseInstance>>(
        projectId ? `/projects/${projectId}/databases` : `/databases`,
        { params: { page, pageSize, search: search || undefined } },
      );
      return data;
    },
    enabled: true, // mudando para buscar globalmente também
    refetchInterval: search ? false : 30000,
  });
}

export interface PostgresRuntimeVersion {
  major: number;
  isLatest: boolean;
  isAvailableLocally: boolean;
}

export function usePostgresRuntimeVersions(enabled = true) {
  return useQuery({
    queryKey: ["postgres-runtime-versions"],
    queryFn: async () => {
      const { data } = await api.get<PostgresRuntimeVersion[]>(
        "/databases/postgres-runtime-versions",
      );
      return data;
    },
    staleTime: 5 * 60 * 1000,
    enabled,
    retry: false,
    refetchOnWindowFocus: false,
  });
}

export function useProvisioningCapabilities(enabled = true) {
  return useQuery({
    queryKey: ["provisioning-capabilities"],
    queryFn: async () => {
      const { data } = await api.get<ProvisioningCapabilities>("/databases/provisioning-capabilities");
      return data;
    },
    enabled,
    staleTime: 30000,
    retry: false,
  });
}

export function useAllDatabases(enabled = true) {
  return useQuery({
    queryKey: ["databases", "all"],
    queryFn: async () => {
      const pageSize = 100;
      const firstPage = await api.get<PagedResult<DatabaseInstance>>(
        "/databases",
        { params: { page: 1, pageSize } },
      );
      const result = firstPage.data;
      const items = [...result.items];
      let totalCount = result.totalCount;

      for (let page = 2; items.length < totalCount; page += 1) {
        const nextPage = await api.get<PagedResult<DatabaseInstance>>(
          "/databases",
          { params: { page, pageSize } },
        );
        totalCount = nextPage.data.totalCount;
        if (nextPage.data.items.length === 0) break;
        items.push(...nextPage.data.items);
      }

      return { ...result, items, totalCount, pageNumber: 1, pageSize };
    },
    enabled,
  });
}

export function useDatabase(id: string | undefined) {
  return useQuery({
    queryKey: ["database", id],
    queryFn: async () => {
      const res = await api.get(`/databases/${id}`);
      return res.data as {
        database: DatabaseInstance;
        latestBackup: Backup | null;
      };
    },
    enabled: !!id,
    refetchInterval: (query) => {
      const database = query.state.data?.database;
      if (database?.engine !== "cassandra" || !database.protectionPhase ||
          !["protection_waiting_for_schema", "protection_chain_rebuilding", "protection_scheduled", "protection_running"].includes(database.protectionPhase)) return false;
      // Follow the persisted backoff; refresh after the due time without polling throughout a one-hour wait.
      const next = database.protectionNextAttemptAtUtc ? Date.parse(database.protectionNextAttemptAtUtc) : Date.now();
      return Math.max(30000, Math.min(3600000, next - Date.now() + 5000));
    },
  });
}

export interface RevealDatabaseConnectionStringResponse {
  usable: boolean;
  connectionString: string | null;
  reason: string | null;
}

export function useRevealDatabaseConnectionString() {
  return useMutation({
    // publicHost asks for the internet URL (database with internet access on), at the address the panel is opened by.
    mutationFn: async (target: string | { databaseId: string; publicHost?: string }) => {
      const { databaseId, publicHost } = typeof target === "string" ? { databaseId: target, publicHost: undefined } : target;
      const { data } = await api.post<RevealDatabaseConnectionStringResponse>(
        `/databases/${databaseId}/connection-string`,
        undefined,
        publicHost ? { params: { publicHost } } : undefined,
      );
      return data;
    },
  });
}

export interface PostgresImportPreflightResponse {
  serverMajor: number;
  serverVersion: string;
  encoding: string;
  extensions: string[];
  requiresVersionUpgrade: boolean;
  recommendedTargetMajor: number;
}

export function usePreflightPostgresImport() {
  const transient = useRef<{ connectionString: string } | null>(null);
  const mutation = useMutation({
    mutationFn: async () => {
      const command = transient.current;
      if (!command) throw new Error("preflight_cancelled");
      try {
        const { data } = await api.post<PostgresImportPreflightResponse>(
          "/databases/postgres-import-preflight",
          { connectionString: command.connectionString },
          { timeout: 60000 },
        );
        return data;
      } catch (error) {
        const message = (error as { response?: { data?: { message?: string; detail?: string } } }).response?.data;
        // eslint-disable-next-line preserve-caught-error -- original error may hold credentials; never attach it as cause.
        throw new Error(message?.message || message?.detail || "Não foi possível validar a origem PostgreSQL.");
      } finally {
        command.connectionString = "";
        transient.current = null;
      }
    },
    gcTime: 0,
    retry: false,
  });

  return {
    ...mutation,
    runAsync: (connectionString: string) => {
      transient.current = { connectionString };
      return mutation.mutateAsync(undefined);
    },
  };
}

export function useCreateDatabase() {
  const qc = useQueryClient();
  const transient = useRef<{
      projectId: string;
      name: string;
      connectionString: string;
      storageConfigId?: string;
      provider?: string;
      serverId?: string;
      engine?: string;
      isProvision?: boolean;
      postgresVersion?: string;
      dbUsername?: string;
      dbPassword?: string;
      enableBackupEncryption?: boolean;
    } & ProvisioningConsent | null>(null);
  const [waitingForQuota, setWaitingForQuota] = useState(false);
  const mutation = useMutation({
    mutationFn: async () => {
      const command = transient.current;
      if (!command) throw new Error("creation_cancelled");
      const { projectId, storageConfigId, serverId, ...payload } = command;
      try {
        const path = `/projects/${projectId}/databases`;
        // Provisioning is serialized per company: a busy quota lock (409) is refused before any effect,
        // so wait for the other creation to finish instead of failing.
        let res;
        for (let attempt = 0; ; attempt++) {
          try {
            res = await api.post(path, {
              ...payload,
              storageConfigId: storageConfigId || undefined,
              serverId: serverId || undefined,
            }, { timeout: 1800000 });
            break;
          } catch (busy) {
            const response = (busy as { response?: { status?: number; data?: { code?: string } } }).response;
            if (response?.status !== 409 || response.data?.code !== "company_quota.busy" || attempt >= 40) throw busy;
            setWaitingForQuota(true);
            await new Promise(resolve => setTimeout(resolve, 15000));
          }
        }
        setWaitingForQuota(false);
        // The synchronous endpoint wraps the destination; queued endpoints return the job directly.
        const result = (res.data.databaseInstance ?? res.data) as CreateDatabaseResult;
        if ("connectionString" in result) delete result.connectionString;
        return result;
      } catch (error) {
        // Axios retains credential-bearing request bodies. Cache only public error text.
        const message = (error as { response?: { data?: { message?: string; detail?: string } } }).response?.data;
        // eslint-disable-next-line preserve-caught-error -- original error may hold credentials; never attach it as cause.
        throw new Error(message?.message || message?.detail || "Falha ao criar banco. Verifique o agente.");
      } finally {
        setWaitingForQuota(false);
        command.connectionString = "";
        command.dbPassword = "";
        transient.current = null;
      }
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ["databases"] });
      qc.invalidateQueries({ queryKey: ["projects"] });
      qc.invalidateQueries({ queryKey: ["project"] });
      qc.invalidateQueries({ queryKey: ["dashboard"] });
      qc.invalidateQueries({ queryKey: ["jobs"] });
    },
    gcTime: 0,
    retry: false,
  });
  return {
    ...mutation,
    waitingForQuota,
    mutate: (data: NonNullable<typeof transient.current>, options?: {
      onSuccess?: (data: CreateDatabaseResult) => void;
      onError?: (error: Error) => void;
    }) => {
      if (transient.current) return;
      transient.current = { ...data };
      mutation.mutate(undefined, options);
    },
  };
}

export function useDatabaseConnectionDiagnostic() {
  const transient = useRef<{
    request: DatabaseConnectionDiagnosticRequest;
    signal: AbortSignal;
    onResult: (response: DatabaseConnectionDiagnosticResponse) => void;
  } | null>(null);

  useEffect(() => () => {
    if (transient.current) transient.current.request.password = "";
    transient.current = null;
  }, []);

  const mutation = useMutation({
    // MutationCache must contain neither credential variables nor response payloads.
    mutationFn: async () => {
      const command = transient.current;
      if (!command) throw new Error("diagnostic_cancelled");
      const { request, signal } = command;
      let rejectOnAbort = () => {};
      const cancellation = new Promise<never>((_, reject) => {
        rejectOnAbort = () => reject(new Error("diagnostic_cancelled"));
        signal.addEventListener("abort", rejectOnAbort, { once: true });
      });
      try {
        if (signal.aborted) throw new Error("diagnostic_cancelled");
        // Bound UI wait even while the shared client's auth interceptors are running.
        const { data } = await Promise.race([
          api.post<DatabaseConnectionDiagnosticResponse>(
            "/databases/test-connection",
            request,
            { timeout: 30000, signal },
          ),
          cancellation,
        ]);
        if (transient.current === command && !signal.aborted) command.onResult(data);
      } catch {
        // Axios errors retain request credentials; never put them in mutation state.
        throw new Error("diagnostic_request_failed");
      } finally {
        signal.removeEventListener("abort", rejectOnAbort);
        request.password = "";
        if (transient.current === command) transient.current = null;
      }
    },
    retry: false,
    gcTime: 0,
    networkMode: "always",
  });

  return {
    isPending: mutation.isPending,
    reset: mutation.reset,
    run: async (
      request: DatabaseConnectionDiagnosticRequest,
      signal: AbortSignal,
      onResult: (response: DatabaseConnectionDiagnosticResponse) => void,
    ) => {
      if (transient.current) throw new Error("diagnostic_already_pending");
      const command = { request, signal, onResult };
      transient.current = command;
      try {
        await mutation.mutateAsync();
      } finally {
        request.password = "";
        if (transient.current === command) transient.current = null;
        mutation.reset();
      }
    },
  };
}

export function useTestDatabaseConnection() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (databaseId: string) => {
      const res = await api.post(`/databases/${databaseId}/test`);
      return res.data;
    },
    onSuccess: (data) => {
      qc.invalidateQueries({
        queryKey: ["database", data.databaseInstance.id],
      });
      qc.invalidateQueries({ queryKey: ["databases"] });
    },
  });
}

export function useDeleteDatabase() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async ({
      databaseId,
      removeFromDocker,
      deleteBranches,
      deleteStorageContent,
    }: {
      databaseId: string;
      removeFromDocker?: boolean;
      deleteBranches?: boolean;
      deleteStorageContent?: boolean;
    }) => {
      await api.delete(`/databases/${databaseId}`, {
        params: {
          removeFromDocker: removeFromDocker !== undefined ? removeFromDocker : undefined,
          deleteBranches: deleteBranches !== undefined ? deleteBranches : undefined,
          deleteStorageContent: deleteStorageContent !== undefined ? deleteStorageContent : undefined,
        },
      });
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ["databases"] });
      qc.invalidateQueries({ queryKey: ["projects"] });
    },
  });
}

export function useUpdateDatabaseStorage() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async ({
      databaseId,
      storageConfigId,
    }: {
      databaseId: string;
      storageConfigId: string | null;
    }) => {
      const res = await api.put(`/databases/${databaseId}/storage`, {
        storageConfigId,
      });
      return res.data;
    },
    onSuccess: (_, vars) => {
      qc.invalidateQueries({ queryKey: ["database", vars.databaseId] });
      qc.invalidateQueries({ queryKey: ["databases"] });
      qc.invalidateQueries({ queryKey: ["pitr", vars.databaseId] });
      qc.invalidateQueries({ queryKey: ["pitr-timeline", vars.databaseId] });
      qc.invalidateQueries({ queryKey: ["database-metrics", vars.databaseId] });
      qc.invalidateQueries({ queryKey: ["database-compliance-report", vars.databaseId] });
      qc.invalidateQueries({ queryKey: ["alerts"] });
      qc.invalidateQueries({ queryKey: ["dashboard"] });
    },
  });
}

export function useCreateManagedDatabase() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async ({
      masterId,
      data,
    }: {
      masterId: string;
      data: { name: string; user?: string; password?: string };
    }) => {
      const res = await api.post(`/databases/${masterId}/managed-databases`, {
        name: data.name,
        newUser: data.user,
        newPassword: data.password,
      });
      return res.data;
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ["audit-logs"] });
    },
  });
}

export function useRestartDatabase() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (databaseId: string) => {
      const res = await api.post(`/databases/${databaseId}/restart`);
      return res.data;
    },
    onSuccess: (_, databaseId) => {
      qc.invalidateQueries({ queryKey: ["database", databaseId] });
      qc.invalidateQueries({ queryKey: ["databases"] });
    },
  });
}

export function usePromoteDatabaseBranch() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (databaseId: string) => {
      const res = await api.post(`/databases/${databaseId}/promote`);
      return res.data;
    },
    onSuccess: (_, databaseId) => {
      qc.invalidateQueries({ queryKey: ["database", databaseId] });
      qc.invalidateQueries({ queryKey: ["databases"] });
    },
  });
}

export interface DelayedStandbyItem {
  databaseId: string;
  name: string;
  applyDelaySeconds: number;
  replayPaused: boolean;
  replayPausedAt: string | null;
  inRecovery: boolean;
  lastReplayAt: string | null;
  replayLsn: string | null;
  lagSeconds: number | null;
  configuredDelay: string | null;
  status: string;
}

export interface DelayedStandbyStatus {
  primaryDatabaseId: string;
  items: DelayedStandbyItem[];
}

export function useDelayedStandbyStatus(databaseId: string | undefined, enabled = true) {
  return useQuery({
    queryKey: ["delayed-standby", databaseId],
    queryFn: async () => {
      const res = await api.get<DelayedStandbyStatus>(
        `/databases/${databaseId}/delayed-standby`,
      );
      return res.data;
    },
    enabled: !!databaseId && enabled,
    refetchInterval: enabled ? 5000 : false,
  });
}

export function useCreateDelayedStandby() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async ({
      databaseId,
      applyDelaySeconds,
      name,
    }: {
      databaseId: string;
      applyDelaySeconds: number;
      name?: string;
    }) => {
      const res = await api.post<{ restoreJobId: string; message: string }>(
        `/databases/${databaseId}/delayed-standby`,
        { applyDelaySeconds, name },
      );
      return res.data;
    },
    onSuccess: (_, vars) => {
      qc.invalidateQueries({ queryKey: ["delayed-standby", vars.databaseId] });
      qc.invalidateQueries({ queryKey: ["databases"] });
      qc.invalidateQueries({ queryKey: ["jobs"] });
    },
  });
}

export function usePauseDelayedStandby() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (databaseId: string) => {
      const res = await api.post<{ success: boolean; message: string }>(
        `/databases/${databaseId}/delayed-standby/pause`,
      );
      return res.data;
    },
    onSuccess: (_, databaseId) => {
      qc.invalidateQueries({ queryKey: ["delayed-standby"] });
      qc.invalidateQueries({ queryKey: ["database", databaseId] });
    },
  });
}

export function useResumeDelayedStandby() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (databaseId: string) => {
      const res = await api.post<{ success: boolean; message: string }>(
        `/databases/${databaseId}/delayed-standby/resume`,
      );
      return res.data;
    },
    onSuccess: (_, databaseId) => {
      qc.invalidateQueries({ queryKey: ["delayed-standby"] });
      qc.invalidateQueries({ queryKey: ["database", databaseId] });
    },
  });
}

export function useUpdateDelayedStandbyDelay() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async ({
      databaseId,
      applyDelaySeconds,
    }: {
      databaseId: string;
      applyDelaySeconds: number;
    }) => {
      const res = await api.post<{ success: boolean; message: string }>(
        `/databases/${databaseId}/delayed-standby/delay`,
        { applyDelaySeconds },
      );
      return res.data;
    },
    onSuccess: (_, vars) => {
      qc.invalidateQueries({ queryKey: ["delayed-standby"] });
      qc.invalidateQueries({ queryKey: ["database", vars.databaseId] });
    },
  });
}

export function usePromoteDelayedStandby() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async ({
      databaseId,
      recoveryTargetTime,
      catchUp,
    }: {
      databaseId: string;
      recoveryTargetTime?: string;
      catchUp?: boolean;
    }) => {
      const res = await api.post(
        `/databases/${databaseId}/delayed-standby/promote`,
        { recoveryTargetTime, catchUp },
      );
      return res.data;
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ["delayed-standby"] });
      qc.invalidateQueries({ queryKey: ["database"] });
      qc.invalidateQueries({ queryKey: ["databases"] });
    },
  });
}

export function useUpdateDatabaseComputeProfile() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async ({
      databaseId,
      computeProfile,
    }: {
      databaseId: string;
      computeProfile: string;
    }) => {
      const res = await api.put(`/databases/${databaseId}/compute-profile`, {
        computeProfile,
      });
      return res.data;
    },
    onSuccess: (_, vars) => {
      qc.invalidateQueries({ queryKey: ["database", vars.databaseId] });
      qc.invalidateQueries({ queryKey: ["databases"] });
    },
  });
}

export interface DatabasePublicAccess {
  enabled: boolean;
  publicPort: number | null;
  allowedSources: string | null;
  running: boolean;
}

export function useUpdateDatabasePublicAccess() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async ({ databaseId, ...body }: { databaseId: string; enabled: boolean; publicPort?: number | null; allowedSources?: string | null }) => {
      const res = await api.put<DatabasePublicAccess>(`/databases/${databaseId}/public-access`, body);
      return res.data;
    },
    onSuccess: (_, vars) => {
      qc.invalidateQueries({ queryKey: ["database", vars.databaseId] });
      qc.invalidateQueries({ queryKey: ["databases"] });
    },
  });
}

export function useDetectDatabaseConfig() {
  return useMutation({
    mutationFn: async (containerId: string) => {
      const res = await api.get(`/databases/detect-config/${containerId}`);
      return res.data as {
        databaseName: string | null;
        username: string | null;
        password: string | null;
        port: number;
        connectionString: string | null;
        storageProvider: string | null;
        storageEndpoint: string | null;
        storageBucket: string | null;
        storagePrefix: string | null;
        storageRegion: string | null;
        storageAccessKey: string | null;
        storageSecretKey: string | null;
        hasStorageConfig: boolean;
      };
    },
  });
}

export interface ScannedDatabase {
  engine?: string;
  containerId: string;
  containerName: string;
  containerImage: string;
  ports?: string;
  ipAddress?: string;
  isDocker: boolean;
  config: {
    engine?: string;
    databaseName: string | null;
    username: string | null;
    password: string | null;
    port: number;
    connectionString: string | null;
    storageProvider: string | null;
    storageEndpoint: string | null;
    storageBucket: string | null;
    storagePrefix: string | null;
    storageRegion: string | null;
    storageAccessKey: string | null;
    storageSecretKey: string | null;
    hasStorageConfig: boolean;
  };
}

export function useScanVpsContainers() {
  // Scanner credentials live only in component state, never React Query caches.
  const [data, setData] = useState<ScannedDatabase[]>();
  const [isPending, setIsPending] = useState(false);
  const pending = useRef(false);
  return {
    data,
    isPending,
    reset: () => setData(undefined),
    mutate: (_: undefined, options?: {
      onSuccess?: (items: ScannedDatabase[]) => void;
      onError?: (error: Error) => void;
    }) => {
      if (pending.current) return;
      pending.current = true;
      setIsPending(true);
      void api.get<ScannedDatabase[]>("/databases/scan-containers").then(res => {
        const visible = res.data.filter(item => {
          const image = item.containerImage.toLowerCase();
          const detected = item.engine || item.config?.engine ||
            (image.includes('postgres') ? 'postgresql' : image.includes('mariadb') ? 'mariadb' : image.includes('mysql') ? 'mysql' : image.includes('mongo') ? 'mongodb' : undefined);
          return isEngineAvailable(detected);
        });
        setData(visible);
        options?.onSuccess?.(visible);
      }).catch(() => {
        options?.onError?.(new Error("Falha ao buscar containers. Verifique o agente e suas permissões."));
      }).finally(() => {
        pending.current = false;
        setIsPending(false);
      });
    },
  };
}

export function useRerunCassandraProtection() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (databaseId: string) => {
      const { data } = await api.post<{ jobId: string; phase: string }>(`/databases/${databaseId}/protection/rerun`, { consent: true });
      return data;
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ["database"] });
      qc.invalidateQueries({ queryKey: ["pitr"] });
      qc.invalidateQueries({ queryKey: ["jobs"] });
    },
  });
}

export interface RestoreToNewDatabaseInput {
  databaseId: string;
  name: string;
  username: string;
  password: string;
  targetTimeUtc: string | null;
  protectionConsent: boolean;
}

// Restores an engine-managed database into a NEW managed database (never over the source).
export function useRestoreToNewDatabase() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async ({ databaseId, ...body }: RestoreToNewDatabaseInput) => {
      const { data } = await api.post<{ jobId: string; phase: string }>(`/databases/${databaseId}/restore-to-new`, body);
      return data;
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ["databases"] });
      qc.invalidateQueries({ queryKey: ["jobs"] });
    },
  });
}
