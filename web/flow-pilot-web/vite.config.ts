import { fileURLToPath } from 'node:url';
import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

const webRoot = fileURLToPath(new URL('.', import.meta.url));
const chiantiRoot = fileURLToPath(new URL('../../spike/chianti/web/', import.meta.url));

export default defineConfig(({ mode }) => ({
  root: mode === 'chianti' ? chiantiRoot : webRoot,
  optimizeDeps: mode === 'chianti' ? {
    entries: ['index.html', '../../../web/flow-pilot-web/src/app/Workbench.tsx'],
  } : undefined,
  resolve: {
    alias: Object.fromEntries(
      ['react', 'react-dom', '@testing-library/react', '@testing-library/user-event', 'vitest'].map(
        (name) => [name, fileURLToPath(new URL(`./node_modules/${name}`, import.meta.url))],
      ),
    ),
  },
  plugins: [react()],
  server: {
    host: '127.0.0.1',
    port: 5173,
    strictPort: true,
    fs: { allow: [webRoot, chiantiRoot] },
    proxy: {
      '/health': 'http://127.0.0.1:5100',
      '/api': 'http://127.0.0.1:5100',
      '/hubs': {
        target: 'http://127.0.0.1:5100',
        ws: true,
      },
    },
  },
}));
