import { defineConfig, loadEnv } from 'vite';
import react from '@vitejs/plugin-react';
import { resolve } from 'node:path';
import { existsSync, readFileSync } from 'node:fs';
import { brandLogoPlugin } from './shared-ui/brandLogoPlugin';
import { developmentPort, endpointOverrideConflicts, proxyTarget } from './devServerSettings';

const readIfPresent = (path: string) => (existsSync(path) ? readFileSync(path, 'utf8') : undefined);

export default defineConfig(({ mode, command }) => {
  if (command === 'serve') {
    const conflicts = endpointOverrideConflicts(readIfPresent('.env'), readIfPresent('.env.local'));
    if (conflicts.length > 0)
      throw new Error(`Conflicting Frontend endpoint settings: ${conflicts.join('; ')}. ` +
        'Frontend/.env is written by Configure-GCMS.ps1; remove the line from .env.local or rerun Configure-GCMS.ps1.');
  }
  const env = loadEnv(mode, '.', '');
  // Import only public GCMS_ settings; Vite exposes only VITE_ settings to browser code.
  const root = process.env.GCMS_CONFIG_DIR || resolve(process.cwd(), '..');
  const shared = loadEnv(mode, root, 'GCMS_');
  const target = proxyTarget(env.VITE_DEV_PROXY_TARGET, shared.GCMS_API_URL);
  return {
  plugins: [brandLogoPlugin(), react()],

  build: {
    rollupOptions: {
      input: ['index.html', 'operations.html'],
      output: {
        // Keep large libraries in their own cacheable files instead of one 1.3 MB bundle.
        manualChunks(id) {
          if (!id.includes('node_modules')) return undefined;
          if (/[\\/]node_modules[\\/](recharts|d3-[^\\/]+|victory-vendor|decimal\.js-light)[\\/]/.test(id)) return 'vendor-charts';
          if (id.includes('@microsoft/signalr')) return 'vendor-signalr';
          if (/[\\/]node_modules[\\/](framer-motion|motion-dom|motion-utils)[\\/]/.test(id)) return 'vendor-motion';
          if (/[\\/]node_modules[\\/](zod|react-hook-form|@hookform)[\\/]/.test(id)) return 'vendor-forms';
          if (/[\\/]node_modules[\\/](react|react-dom|scheduler|react-router|react-router-dom|@tanstack)[\\/]/.test(id)) return 'vendor-react';
          return undefined;
        }
      }
    }
  },

  server: {
    port: developmentPort(env.VITE_DEV_PORT || shared.GCMS_FRONTEND_PORT),
    // Fail clearly instead of silently choosing a different origin than the configured one.
    strictPort: true,

    proxy: {
      '/api': {
        target,
        changeOrigin: true,
        secure: true,
        // When the API is not running, answer 502 like a real gateway (Vite's default is an empty 500),
        // so the app says "Can't reach the server" instead of "The server returned an error".
        configure: proxy => {
          proxy.on('error', (_error, _request, response) => {
            if ('writeHead' in response && !response.headersSent) {
              response.writeHead(502, { 'Content-Type': 'text/plain' });
              response.end();
            }
          });
        },
      },

      '/hubs': {
        target,
        ws: true,
        changeOrigin: true,
        secure: true,
      }
    }
  }
  };
});
