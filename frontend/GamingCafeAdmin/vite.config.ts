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
