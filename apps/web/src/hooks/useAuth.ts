import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { isAxiosError } from 'axios';
import type { AxiosRequestConfig } from 'axios';
import { api, clearCsrfToken } from '../lib/api';
import { localizedPath } from '../lib/i18n';

export interface AuthUser {
  id: string;
  name: string;
  email: string;
  status: string;
}

export interface AuthCompany {
  id: string;
  name: string;
  slug: string;
  status: string;
}

export interface AuthMember {
  id: string;
  role: 'owner' | 'admin' | 'user';
  accessScope: 'all_databases' | 'selected_databases';
}

export interface AuthSession {
  user: AuthUser | null;
  company: AuthCompany | null;
  member: AuthMember | null;
  authType: string;
}

type ApiRequestOptions = AxiosRequestConfig & { _skipAuthRefresh?: boolean };

const knownSessionKey = 'dcp:known-session';

export function hasKnownSession() {
  return localStorage.getItem(knownSessionKey) === 'true';
}

function setKnownSession(value: boolean) {
  if (value) {
    localStorage.setItem(knownSessionKey, 'true');
    return;
  }

  localStorage.removeItem(knownSessionKey);
}

type SessionResponse = {
  success: boolean;
  user: AuthUser;
  company: AuthCompany;
  member: AuthMember;
};

export function useMe(options?: { skipAuthRefresh?: boolean; enabled?: boolean }) {
  return useQuery({
    queryKey: ['auth', 'me'],
    queryFn: async () => {
      try {
        const res = await api.get('/auth/me', { _skipAuthRefresh: options?.skipAuthRefresh } as ApiRequestOptions);
        const session = res.data as AuthSession;
        setKnownSession(Boolean(session.user));
        return session;
      } catch (error) {
        if (isAxiosError(error) && error.response?.status === 401) {
          setKnownSession(false);
        }

        throw error;
      }
    },
    enabled: options?.enabled ?? true,
    retry: false,
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
  });
}

export function useLocalLogin() {
  const qc = useQueryClient();

  return useMutation({
    mutationFn: async (credentials: { email: string; password: string }) => {
      const response = await api.post('/auth/login', credentials);
      return response.data as SessionResponse & { requiresMfa?: boolean; mfaToken?: string; isMfaConfigured?: boolean };
    },
    onSuccess: async (session) => {
      if (session.success && !session.requiresMfa) {
        clearCsrfToken();
        setKnownSession(true);
        await qc.invalidateQueries({ queryKey: ['auth', 'me'] });
      }
    },
  });
}

export function useMfaSetup() {
  return useMutation({
    mutationFn: async (mfaToken: string) => {
      const res = await api.post('/auth/mfa/setup', {}, {
        headers: { Authorization: `Bearer ${mfaToken}` }
      });
      return res.data as { success: boolean; secretKey: string; qrCodeUri: string };
    }
  });
}

export function useMfaVerify() {
  const qc = useQueryClient();

  return useMutation({
    mutationFn: async ({ mfaToken, code }: { mfaToken: string; code: string }) => {
      const res = await api.post('/auth/mfa/verify', { code }, {
        headers: { Authorization: `Bearer ${mfaToken}` }
      });
      return res.data as {
        success: boolean;
        user: AuthUser;
        company: AuthCompany;
        member: AuthMember;
      };
    },
    onSuccess: (data) => {
      clearCsrfToken();
      if (data.success && data.user) {
        setKnownSession(true);
        qc.setQueryData(['auth', 'me'], {
          user: data.user,
          company: data.company,
          member: data.member,
          authType: 'user',
        });
      }
    },
  });
}

export function useRevokeSessions() {
  const qc = useQueryClient();

  return useMutation({
    mutationFn: async () => {
      await api.post('/auth/revoke-all');
    },
    onSuccess: () => {
      clearCsrfToken();
      setKnownSession(false);
      qc.clear();
      window.location.href = localizedPath('/login');
    }
  });
}

export interface SetupStatus {
  installed: boolean;
  setupAvailable: boolean;
  requiresSetupToken: boolean;
}

// Finishes a password reset issued on the server (`dunckops reset-password <email>`).
export function useResetPassword() {
  return useMutation({
    mutationFn: async (payload: { token: string; password: string }) => {
      const res = await api.post('/auth/reset-password', payload);
      return res.data as { success: boolean };
    },
  });
}

export function useSetupStatus() {
  return useQuery({
    queryKey: ['setup', 'status'],
    queryFn: async () => {
      const res = await api.get('/setup/status');
      return res.data as SetupStatus;
    },
    retry: false,
  });
}

export function useSetup() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (data: { companyName?: string; adminName: string; adminEmail: string; adminPassword: string; setupToken: string }) => {
      const res = await api.post('/setup', data, { _skipAuthRefresh: true } as ApiRequestOptions);
      return res.data as SessionResponse;
    },
    onSuccess: async () => {
      clearCsrfToken();
      setKnownSession(true);
      await qc.invalidateQueries({ queryKey: ['auth', 'me'] });
      await qc.invalidateQueries({ queryKey: ['setup', 'status'] });
    },
  });
}

export function useLogout() {
  const qc = useQueryClient();

  return async () => {
    clearCsrfToken();
    await api.post('/auth/logout').catch(() => null);
    setKnownSession(false);
    qc.clear();
    qc.setQueryData(['auth', 'me'], {
      user: null,
      company: null,
      member: null,
      authType: 'anonymous',
    } satisfies AuthSession);
  };
}
