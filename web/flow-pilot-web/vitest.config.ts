import { fileURLToPath } from 'node:url';
import { defaultExclude, defineConfig, mergeConfig } from 'vitest/config';
import viteConfig from './vite.config.ts';

const logic = [
  'src/features/methods/{domain,processing}/*.test.ts',
  'src/features/workflows/designer/workflowSchema.test.ts',
  'src/shared/ui/inputs/numberDraft.test.ts',
  'src/infrastructure/query/queryClient.test.ts',
  'src/test/eslintBoundaries.test.ts',
];

export default mergeConfig(viteConfig, defineConfig({
  test: {
    // Large workbench renders compete for CPU and memory on high-core hosts.
    maxWorkers: 3,
    css: false,
    projects: [
      { extends: true, test: { name: 'logic', environment: 'node', include: logic } },
      {
        extends: true,
        test: {
          name: 'dom',
          exclude: [...defaultExclude, ...logic],
          environment: 'jsdom',
          setupFiles: [fileURLToPath(new URL('./src/test/setup.ts', import.meta.url))],
        },
      },
    ],
  },
}));
