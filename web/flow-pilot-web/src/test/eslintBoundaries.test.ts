// @vitest-environment node
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { ESLint } from 'eslint';
import { describe, expect, it } from 'vitest';

const projectRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../..');

function createEslint() {
  return new ESLint({ cwd: projectRoot });
}

async function lintBoundaryErrors(eslint: ESLint, relativeFilePath: string, code: string) {
  const [result] = await eslint.lintText(code, {
    filePath: path.join(projectRoot, relativeFilePath),
  });
  return result.messages.filter(
    (message) => message.ruleId === 'boundaries/dependencies' && message.severity === 2,
  );
}

describe('ESLint L1 boundaries/dependencies rule', () => {
  const eslint = createEslint();

  it('rejects cross-feature internal value, type-only, re-export, dynamic, and TSImportType imports', async () => {
    const cases: Array<[string, string]> = [
      ['value import', "import { createInstrumentApiClient } from '../instruments/instrumentApi';\nvoid createInstrumentApiClient;"],
      ['type-only import', "import type { RegisteredInstrument } from '../instruments/instrumentApi';\nexport type Probe = RegisteredInstrument;"],
      ['re-export', "export { createInstrumentApiClient } from '../instruments/instrumentApi';"],
      ['dynamic import', "export const load = () => import('../instruments/instrumentApi');"],
      ['TSImportType', "export type Probe = import('../instruments/instrumentApi').RegisteredInstrument;"],
    ];

    for (const [label, code] of cases) {
      const errors = await lintBoundaryErrors(eslint, 'src/features/measurement/probe.ts', code);
      expect(errors.length, `${label} should fail L1 boundaries/dependencies`).toBeGreaterThan(0);
    }
  });

  it('allows cross-feature imports via the single public entry point', async () => {
    const code = [
      "import { createInstrumentApiClient, useInstrumentsQuery } from '../instruments';",
      "import type { RegisteredInstrument } from '../instruments/index';",
      'export { createInstrumentApiClient, useInstrumentsQuery };',
      'export type Probe = RegisteredInstrument;',
    ].join('\n');

    const errors = await lintBoundaryErrors(eslint, 'src/features/measurement/probe.ts', code);
    expect(errors).toEqual([]);
  });

  it('rejects forbidden layer directions across workbench, infrastructure, and shared', async () => {
    const workbenchErrors = await lintBoundaryErrors(
      eslint,
      'src/workbench/probe.ts',
      "import { createHttpApiClient } from '../features/measurement/acquisitionApi';\nvoid createHttpApiClient;",
    );
    const infraErrors = await lintBoundaryErrors(
      eslint,
      'src/infrastructure/query/probe.ts',
      "import { createHttpApiClient } from '../../features/measurement/acquisitionApi';\nvoid createHttpApiClient;",
    );
    const sharedErrors = await lintBoundaryErrors(
      eslint,
      'src/shared/probe.ts',
      "import { createApiClient } from '../infrastructure/http/client';\nvoid createApiClient;",
    );

    expect(workbenchErrors.length).toBeGreaterThan(0);
    expect(infraErrors.length).toBeGreaterThan(0);
    expect(sharedErrors.length).toBeGreaterThan(0);
  });
});
