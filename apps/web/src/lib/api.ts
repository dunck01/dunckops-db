import axios from 'axios';
import type { InternalAxiosRequestConfig } from 'axios';
import { getApiErrorMessage } from './apiError';
import { t, language, localizedPath } from './i18n';
import { isEngineAvailable } from './engineAvailability';

type RetriableRequestConfig = InternalAxiosRequestConfig & { _retry?: boolean; _skipAuthRefresh?: boolean };

const publicAuthPaths = ['/auth/login', '/auth/register', '/auth/mfa/setup', '/auth/mfa/verify', '/auth/refresh', '/auth/sso/callback', '/auth/accept-invite', '/auth/reset-password'];
const csrfExemptPaths = [
  ...publicAuthPaths,
  '/setup',
];
let sessionExpiredNotified = false;

export const api = axios.create({
  baseURL: import.meta.env.VITE_API_URL || '/api/v1',
  withCredentials: true,
  headers: {
    'Content-Type': 'application/json',
  },
});

let refreshPromise: Promise<unknown> | null = null;
let csrfToken: string | null = null;
let csrfPromise: Promise<string> | null = null;

export function clearCsrfToken() {
  csrfToken = null;
  csrfPromise = null;
}

async function getCsrfToken() {
  if (csrfToken) return csrfToken;

  csrfPromise = csrfPromise || api.get('/auth/csrf-token', {
    timeout: 10000,
    _skipAuthRefresh: true,
  } as RetriableRequestConfig)
    .then((response) => {
      csrfToken = response.data?.csrfToken;
      return csrfToken || '';
    })
    .catch((error) => {
      csrfToken = null;
      throw new Error(getApiErrorMessage(error, t("Não foi possível obter o token CSRF. Verifique a sessão, proxy reverso e cookies da VPS.")));
    })
    .finally(() => {
      csrfPromise = null;
    });

  return csrfPromise;
}

function isUnsafeMethod(method?: string) {
  return ['post', 'put', 'patch', 'delete'].includes((method || 'get').toLowerCase());
}

function isCsrfExempt(url?: string) {
  return csrfExemptPaths.some((path) => (url || '').includes(path));
}

function unavailableEngine(): never {
  throw new Error(t('Ações desta engine estão temporariamente indisponíveis na interface.'));
}

function requestObject(value: unknown): Record<string, unknown> {
  if (typeof value === 'string') {
    try { return requestObject(JSON.parse(value)); } catch { return {}; }
  }
  return value && typeof value === 'object' && !Array.isArray(value) ? value as Record<string, unknown> : {};
}

async function ensureDatabaseEngineAvailable(id: string) {
  const { data } = await api.get(`/databases/${id}`);
  if (!isEngineAvailable(data?.database?.engine)) unavailableEngine();
}

async function enforceEngineSurface(config: InternalAxiosRequestConfig) {
  if (!isUnsafeMethod(config.method) || isCsrfExempt(config.url)) return;
  const pathname = (config.url ?? '').split('?')[0];
  const body = requestObject(config.data);
  const ids = new Set<string>();
  const databasePath = pathname.match(/(?:^|\/)databases\/([0-9a-f-]{36})(?:\/|$)/i);
  if (databasePath) ids.add(databasePath[1]);
  for (const key of ['databaseId', 'databaseInstanceId', 'sourceDatabaseId', 'targetDatabaseId']) {
    if (typeof body[key] === 'string' && /^[0-9a-f-]{36}$/i.test(body[key] as string)) ids.add(body[key] as string);
  }
  const backupPath = pathname.match(/(?:^|\/)backups\/([0-9a-f-]{36})(?:\/|$)/i);
  if (backupPath) {
    const { data } = await api.get(`/backups/${backupPath[1]}`);
    if (!data?.backup?.databaseInstanceId) unavailableEngine();
    ids.add(data.backup.databaseInstanceId);
  }
  const jobPath = pathname.match(/(?:^|\/)(?:jobs|restore-jobs|engine-jobs)\/([0-9a-f-]{36})(?:\/|$)/i);
  if (jobPath) {
    const { data } = await api.get(`/jobs/${jobPath[1]}`);
    const job = data?.job;
    const payload = requestObject(job?.payloadJson);
    if (!job) unavailableEngine();
    const id = job.databaseInstance?.id ?? job.sourceDatabase?.id ?? job.targetDatabase?.id;
    if (id) ids.add(id);
    else if (job.isControllable && !isEngineAvailable(payload.engine)) unavailableEngine();
  }
  const sourcePath = pathname.match(/(?:^|\/)engine-sources\/([0-9a-f-]{36})(?:\/|$)/i);
  if (sourcePath) {
    const { data } = await api.get('/engine-sources');
    const source = data?.sources?.find((item: { id: string }) => item.id === sourcePath[1]);
    if (!source || !isEngineAvailable(source.engine)) unavailableEngine();
  }
  for (const id of ids) await ensureDatabaseEngineAvailable(id);
}

api.interceptors.response.use(
  (response) => response,
  async (error) => {
    const originalRequest = error.config as RetriableRequestConfig | undefined;
    const requestUrl = originalRequest?.url ?? '';

    if (
      error.response?.status === 401 &&
      originalRequest &&
      !originalRequest._retry &&
      !originalRequest._skipAuthRefresh &&
      !publicAuthPaths.some((path) => requestUrl.includes(path))
    ) {
      originalRequest._retry = true;
      try {
        refreshPromise = refreshPromise || api.post('/auth/refresh').finally(() => {
          refreshPromise = null;
        });
        await refreshPromise;
        clearCsrfToken();
        sessionExpiredNotified = false;
        return api(originalRequest);
      } catch (refreshError) {
        notifySessionExpired(refreshError);
      }
    }

    return Promise.reject(error);
  },
);

function notifySessionExpired(error: unknown) {
  if (!sessionExpiredNotified) {
    sessionExpiredNotified = true;
    window.dispatchEvent(new CustomEvent('dcp:session-expired', {
      detail: {
        message: getApiErrorMessage(error, t("Sua sessão expirou. Faça login novamente.")),
      },
    }));
  }

  if (window.location.pathname !== localizedPath('/login')) {
    window.location.assign(localizedPath('/login'));
  }
}

api.interceptors.request.use(async (config) => {
  config.headers.set('Accept-Language', language);
  if (config.url?.includes('/auth/login')) {
    sessionExpiredNotified = false;
  }

  await enforceEngineSurface(config);
  if (isUnsafeMethod(config.method) && !isCsrfExempt(config.url)) {
    const token = await getCsrfToken();
    if (token) {
      config.headers.set('X-CSRF-TOKEN', token);
    }
  }

  return config;
});
