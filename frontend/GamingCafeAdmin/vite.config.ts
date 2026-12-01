import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import { brandLogoPlugin } from './shared-ui/brandLogoPlugin';

export default defineConfig({
  plugins: [brandLogoPlugin(), react()],
  build: { rollupOptions: { input: ['index.html', 'operations.html'] } },
  server: {
    port: 5173,
    proxy: {
      '/api': {
        target: 'http://localhost:5268',
        changeOrigin: true,
      },
      '/hubs': {
        target: 'http://localhost:5268',
        ws: true,
        changeOrigin: true,
      }
    }
  }
});
