import { useQuery, useMutation } from '@tanstack/react-query';
import { api } from '../lib/api';
import type { PagedResult } from '@dunckops/contracts';

export interface AuditLog {
  id: string;
  projectId: string | null;
  userId: string | null;
  action: string;
  entityType: string;
  entityId: string | null;
  metadata: Record<string, unknown> | string | null;
  ipAddress: string | null;
  createdAt: string;
  hash?: string;
  previousHash?: string;
  userName: string | null;
  userEmail: string | null;
  projectName: string | null;
  databaseName: string | null;
  entityLabel: string | null;
}

export interface VerifyAuditLogsResult {
  success: boolean;
  totalVerified: number;
  message: string;
  corruptedLogId: string | null;
  reason: string | null;
}

export function useAuditLogs(projectId: string | undefined, filters: Record<string, string> = {}) {
  return useQuery({
    queryKey: ['audit-logs', projectId, filters],
    queryFn: async () => {
      const res = await api.get(`/projects/${projectId}/audit-logs`, { params: filters });
      return res.data as PagedResult<AuditLog>;
    },
    enabled: !!projectId,
  });
}

export function useVerifyAuditLogs(projectId: string | undefined) {
  return useMutation({
    mutationFn: async () => {
      const res = await api.post(`/projects/${projectId}/audit-logs/verify`);
      return res.data as VerifyAuditLogsResult;
    },
  });
}
