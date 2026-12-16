import { defineConfig, loadEnv } from 'vite';
import react from '@vitejs/plugin-react';
import tailwindcss from '@tailwindcss/vite';
import path from 'path';
import { fileURLToPath } from 'url';
import { localizedCopy } from './scripts/localized-copy';

const __dirname = path.dirname(fileURLToPath(import.meta.url));

export default defineConfig(({ mode }) => {
  const envDir = path.resolve(__dirname, '../..');
  const env = loadEnv(mode, envDir, '');
  const portalPort = Number(env.SITE_PORT || 5174);
  const portalHost = env.SITE_HOST || '127.0.0.1';

  return {
    envDir,
    plugins: [
      localizedCopy(),
      react(),
      tailwindcss(),
      {
        name: 'defer-css',
        enforce: 'post',
        transformIndexHtml(html) {
          return html.replace(
            /<link rel="stylesheet" crossorigin href="(\/assets\/.*?\.css)">/,
            (_, href: string) =>
              `<link rel="preload" as="style" href="${href}" onload="this.onload=null;this.rel='stylesheet'"><noscript><link rel="stylesheet" href="${href}"></noscript>`,
          );
        },
      },
    ],
    server: {
      host: portalHost,
      port: portalPort,
      strictPort: true,
    },
    preview: {
      host: portalHost,
      port: portalPort,
      strictPort: true
    }
  };
});
