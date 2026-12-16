import { useQuery } from '@tanstack/react-query';
import { api } from '../lib/api';

export interface PitrGap {
  id: string;
  startAt: string;
  endAt: string;
  reason: string;
}

export function useDunckOpsGaps(databaseId: string | undefined) {
  return useQuery({
    queryKey: ['dunck-ops-gaps', databaseId],
    queryFn: async () => {
      const { data } = await api.get<PitrGap[]>(`/databases/${databaseId}/pitr-gaps`);
      return data;
    },
    enabled: !!databaseId,
    refetchInterval: 60000, // atualiza a cada minuto para manter atualizado no Wizard
  });
}
