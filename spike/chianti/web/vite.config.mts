import { fileURLToPath } from 'node:url';
import workbenchConfig from '../../../web/flow-pilot-web/vitest.config.ts';

const spikeRoot = fileURLToPath(new URL('.', import.meta.url));
const workbenchRoot = fileURLToPath(new URL('../../../web/flow-pilot-web/', import.meta.url));

export default {
  ...workbenchConfig,
  root: spikeRoot,
  optimizeDeps: {
    entries: ['index.html', '../../../web/flow-pilot-web/src/app/Workbench.tsx'],
  },
  server: {
    ...workbenchConfig.server,
    fs: { allow: [spikeRoot, workbenchRoot] },
  },
};
