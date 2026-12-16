import { useQuery } from '@tanstack/react-query';
import { api } from '../lib/api';

export interface ComplianceDrill {
  id: string;
  startedAt: string | null;
  completedAt: string | null;
  durationSeconds: number | null;
  status: string;
  errorMessage: string | null;
  validationResult: string | null;
}

export interface DatabaseComplianceReport {
  databaseId: string;
  databaseName: string;
  resilienceScore: number;
  successRate: number;
  averageRtoSeconds: number;
  latestRtoSeconds: number;
  rpoMinutes: number;
  rpoTargetMinutes: number | null;
  totalDrills: number;
  successfulDrills: number;
  failedDrills: number;
  hasIntegrityGaps: boolean;
  confirmedWalCount: number;
  metricStale: boolean;
  latestDrillStatus: string | null;
  drills: ComplianceDrill[];
}

export function useDatabaseComplianceReport(databaseId: string | undefined) {
  return useQuery({
    queryKey: ['database-compliance-report', databaseId],
    queryFn: async () => {
      const { data } = await api.get<DatabaseComplianceReport>(`/databases/${databaseId}/compliance-report`);
      return data;
    },
    enabled: !!databaseId,
    refetchInterval: 120000, // Atualiza a cada 2 minutos
  });
}
