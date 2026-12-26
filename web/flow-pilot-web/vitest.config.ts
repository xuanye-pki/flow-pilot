import { fileURLToPath } from 'node:url';
import { defaultExclude, defineConfig, mergeConfig } from 'vitest/config';
import viteConfig from './vite.config.ts';

export default mergeConfig(viteConfig, defineConfig({
  test: {
    // Measured on 12C/14T Windows (31.4 GB): 2=228.8s (0 fail), 3=189.4s (0 fail), 4=177.9s (0 fail),
    // default 13=168.3s (17 timeouts). On CI ubuntu-latest: 3=110s (web 154s) vs 4=142s (web 197s).
    // Keep 3 to avoid contention timeouts locally and worker thrashing on CI runners.
    maxWorkers: 3,
    pool: 'threads',
    css: false,
    projects: [
      {
        extends: true,
        test: {
          name: 'logic',
          environment: 'node',
          include: ['**/*.test.ts'],
          exclude: defaultExclude,
        },
      },
      {
        extends: true,
        test: {
          name: 'dom',
          include: ['**/*.test.tsx'],
          exclude: defaultExclude,
          environment: 'jsdom',
          setupFiles: [fileURLToPath(new URL('./src/test/setup.ts', import.meta.url))],
        },
      },
    ],
  },
}));
