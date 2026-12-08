import { defineConfig, loadEnv } from 'vite';
import react from '@vitejs/plugin-react';
import { brandLogoPlugin } from './shared-ui/brandLogoPlugin';

export default defineConfig(({ mode }) => {
  const target = loadEnv(mode, '.', '').VITE_DEV_PROXY_TARGET || 'http://localhost:5268';
  return {
  plugins: [brandLogoPlugin(), react()],

  build: {
    rollupOptions: {
      input: ['index.html', 'operations.html']
    }
  },

  server: {
    port: 5173,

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
