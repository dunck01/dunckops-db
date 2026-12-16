import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '../lib/api';
import { t } from '../lib/i18n';

export function useAgentArtifact(serverId: string) {
  return useQuery({ queryKey: ['agent-artifact', serverId], retry: false,
    queryFn: async () => (await api.get(`/servers/${serverId}/agent/artifact`)).data as { ready: boolean; sha256: string | null; bytes: number | null } });
}
export function useUploadAgentArtifact() {
  const qc = useQueryClient();
  return useMutation({ retry: false, gcTime: 0,
    mutationFn: async (input: { serverId: string; file: File }) => (await api.post(`/servers/${input.serverId}/agent/artifact`, input.file,
      { headers: { 'Content-Type': 'application/octet-stream' }, timeout: 13 * 60 * 1000 })).data,
    onSuccess: (_data, input) => qc.invalidateQueries({ queryKey: ['agent-artifact', input.serverId] }),
  });
}
export function useServerAccessRecovery() {
  const qc = useQueryClient();
  return useMutation({ retry: false, gcTime: 0,
    mutationFn: async (input: { action: 'export' | 'preview' | 'restore' | 'rewrap'; serverId?: string; passphrase?: string; file?: File; rootPrivateKey?: string; rootPassword?: string }) => {
      let content: string | undefined;
      if (input.file) {
        if (input.file.size > 5 * 1024 * 1024) throw new Error(t('Tamanho do pacote de recuperação inválido.'));
        content = await new Promise<string>((resolve, reject) => {
          const reader = new FileReader(); reader.onload = () => resolve(String(reader.result).split(',')[1]); reader.onerror = reject; reader.readAsDataURL(input.file!);
        });
      }
      const path = input.action === 'export' ? `/${input.serverId}/export` : `/${input.action}`;
      return (await api.post(`/server-access-recovery${path}`, { consent: true, passphrase: input.passphrase, package: content,
        rootPrivateKey: input.rootPrivateKey, rootPassword: input.rootPassword },
        { responseType: input.action === 'export' ? 'blob' : 'json', timeout: 180000 })).data;
    },
    onSuccess: (_data, input) => {
      if (input.action === 'restore' || input.action === 'rewrap') {
        qc.invalidateQueries({ queryKey: ['servers'] }); qc.invalidateQueries({ queryKey: ['server-agent-workflow'] });
      }
    },
  });
}
