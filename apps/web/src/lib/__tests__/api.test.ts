import type { InternalAxiosRequestConfig } from 'axios';
import { beforeEach, describe, expect, it, vi } from 'vitest';

async function loadApi() {
  vi.resetModules();
  return import('../api');
}

describe('API interceptors', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
  });

  it('adds a cached CSRF token to protected mutating requests', async () => {
    const { api } = await loadApi();
    const requests: InternalAxiosRequestConfig[] = [];
    api.defaults.adapter = vi.fn(async (config) => {
      requests.push(config);
      if (config.url === '/auth/csrf-token') {
        return { data: { csrfToken: 'csrf-token' }, status: 200, statusText: 'OK', headers: {}, config };
      }

      return { data: {}, status: 200, statusText: 'OK', headers: {}, config };
    });

    await api.post('/databases', { name: 'primary' });
    await api.delete('/servers/1');

    expect(requests.filter((request) => request.url === '/auth/csrf-token')).toHaveLength(1);
    requests.filter((request) => request.url !== '/auth/csrf-token').forEach((request) => {
      expect(request.headers.get('X-CSRF-TOKEN')).toBe('csrf-token');
    });
  });

  it('does not request a CSRF token for public authentication requests', async () => {
    const { api } = await loadApi();
    const adapter = vi.fn(async (config) => ({ data: {}, status: 200, statusText: 'OK', headers: {}, config }));
    api.defaults.adapter = adapter;

    await api.post('/auth/login', { email: 'admin@example.com', password: 'secret' });

    expect(adapter).toHaveBeenCalledTimes(1);
    const request = adapter.mock.calls[0][0] as InternalAxiosRequestConfig;
    expect(request.headers.get('X-CSRF-TOKEN')).toBeUndefined();
  });

  it('does not request a CSRF token for safe requests', async () => {
    const { api } = await loadApi();
    const adapter = vi.fn(async (config) => ({ data: {}, status: 200, statusText: 'OK', headers: {}, config }));
    api.defaults.adapter = adapter;

    await api.get('/auth/me');

    expect(adapter).toHaveBeenCalledTimes(1);
  });
});
