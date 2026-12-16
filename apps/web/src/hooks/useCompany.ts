import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '../lib/api';
import type { AuthCompany } from './useAuth';

export interface CoolifyDatabase {
  externalId: string;
  name: string;
  engine: string;
  status: string;
  description?: string;
  metadata: {
    type: string;
    destination?: string;
  };
}

export function useCompany() {
  return useQuery({
    queryKey: ['company'],
    queryFn: async () => {
      const res = await api.get('/companies/current');
      return res.data.company as AuthCompany & { coolifyUrl?: string };
    },
  });
}

export function useUpdateCompany() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (data: Partial<AuthCompany & { coolifyUrl?: string; coolifyApiKey?: string }>) => {
      const res = await api.patch('/companies/current', data);
      return res.data.company as AuthCompany;
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['company'] });
      qc.invalidateQueries({ queryKey: ['auth', 'me'] });
    },
  });
}

export function useCoolifyDatabases(enabled = true) {
  return useQuery({
    queryKey: ['coolify-databases'],
    queryFn: async () => {
      const res = await api.get('/companies/current/coolify/databases');
      return res.data.databases as CoolifyDatabase[];
    },
    enabled,
    retry: false,
  });
}

export interface CompanySsoConfig {
  active: boolean;
  providerId: string | null;
  providerName: string | null;
  clientId: string | null;
  authorityUrl: string | null;
  metadataUrl: string | null;
  domainHint: string | null;
}

export interface ConfigureSsoData {
  providerName: string;
  clientId: string;
  clientSecret?: string;
  authorityUrl: string;
  metadataUrl?: string;
  domainHint: string;
}

export interface ConfigureSsoResult {
  success: boolean;
  providerId: string | null;
  message: string;
}

export function useCompanySso() {
  return useQuery({
    queryKey: ['company-sso'],
    queryFn: async () => {
      const res = await api.get('/companies/current/sso');
      return res.data as CompanySsoConfig;
    },
  });
}

export function useConfigureCompanySso() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (data: ConfigureSsoData) => {
      const res = await api.post('/companies/current/sso', data);
      return res.data as ConfigureSsoResult;
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['company-sso'] });
    },
  });
}
