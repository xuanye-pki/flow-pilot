import { fileURLToPath } from 'node:url';
import { defaultExclude, defineConfig, mergeConfig } from 'vitest/config';
import viteConfig from './vite.config.ts';

export default mergeConfig(viteConfig, defineConfig({
  test: {
    // Measured on 12C/14T Windows (31.4 GB): default 13 workers hit 17 timeouts (168.3s),
    // 2=228.8s (0 fail), 3=189.4s (0 fail), 4=177.9s (0 fail). Cap at 4 for stable throughput.
    maxWorkers: 4,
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
