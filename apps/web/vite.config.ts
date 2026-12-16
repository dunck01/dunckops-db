import { defineConfig, loadEnv } from 'vite'
import react from '@vitejs/plugin-react'
import tailwindcss from '@tailwindcss/vite'
import path from 'path'
import { fileURLToPath } from 'url'

const __dirname = path.dirname(fileURLToPath(import.meta.url))

const getApiTarget = (env: Record<string, string>) => {
  const apiUrl = env.API_URL || env.ASPNETCORE_URLS?.split(';')[0]?.trim();
  if (apiUrl) {
    return apiUrl;
  }

  const apiPort = env.API_PORT || '9000';
  return `http://localhost:${apiPort}`;
};

export default defineConfig(({ mode }) => {
  const envDir = path.resolve(__dirname, '../..');
  const env = loadEnv(mode, envDir, '');

  return {
    envDir,
    plugins: [react(), tailwindcss()],
    server: {
      port: Number(env.WEB_PORT || 5173),
      strictPort: true,
      proxy: {
        '/api': {
          target: getApiTarget(env),
          changeOrigin: true,
        },
        '/hubs': {
          target: getApiTarget(env),
          changeOrigin: true,
          ws: true,
        },
      },
    },
  };
})
