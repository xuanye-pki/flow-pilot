import { fileURLToPath } from 'node:url';
import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

const webRoot = fileURLToPath(new URL('.', import.meta.url));
const rawDevPort = process.env.FLOWPILOT_FRONTEND_PORT?.trim();
const devPort = rawDevPort ? Number(rawDevPort) : 5273;
if (!Number.isInteger(devPort) || devPort < 1 || devPort > 65535) {
  throw new Error(`Invalid FLOWPILOT_FRONTEND_PORT '${rawDevPort}': expected integer 1-65535.`);
}
// Keep the API host loopback even if the request came from the Wails virtual origin.
const serverProxy = { target: 'http://127.0.0.1:5100', changeOrigin: true };

export default defineConfig({
  root: webRoot,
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
    port: devPort,
    strictPort: true,
    fs: { allow: [webRoot] },
    proxy: {
      '/health': serverProxy,
      '/api': serverProxy,
      '/hubs': {
        ...serverProxy,
        ws: true,
      },
    },
  },
});
