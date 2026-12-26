// @vitest-environment node
/// <reference types="node" />
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { ESLint } from 'eslint';
import { beforeAll, describe, expect, it } from 'vitest';

const projectRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../..');
const eslint = new ESLint({ cwd: projectRoot });

beforeAll(async () => {
  await eslint.lintText('', {
    filePath: path.join(projectRoot, 'src/shared/warmup.ts'),
  });
}, 30_000);

async function lintErrors(eslint: ESLint, relativeFilePath: string, code: string) {
  const [result] = await eslint.lintText(code, {
    filePath: path.join(projectRoot, relativeFilePath),
  });
  return result.messages.filter((message) => message.severity === 2);
}

async function lintRuleErrors(
  eslint: ESLint,
  relativeFilePath: string,
  code: string,
  ruleIds: readonly string[],
) {
  const errors = await lintErrors(eslint, relativeFilePath, code);
  return errors.filter((message) => message.ruleId !== null && ruleIds.includes(message.ruleId));
}

describe('ESLint L1 boundaries/dependencies rule', () => {
  it('rejects cross-feature internal value, type-only, re-export, dynamic, and TSImportType imports', async () => {
    const cases: Array<[string, string]> = [
      ['value import', "import { createInstrumentApiClient } from '../instruments/instrumentApi';\nvoid createInstrumentApiClient;"],
      ['type-only import', "import type { RegisteredInstrument } from '../instruments/instrumentApi';\nexport type Probe = RegisteredInstrument;"],
      ['re-export', "export { createInstrumentApiClient } from '../instruments/instrumentApi';"],
      ['export all', "export * from '../instruments/instrumentApi';"],
      ['dynamic import', "export const load = () => import('../instruments/instrumentApi');"],
      ['TSImportType', "export type Probe = import('../instruments/instrumentApi').RegisteredInstrument;"],
    ];

    for (const [label, code] of cases) {
      const errors = await lintRuleErrors(eslint, 'src/features/measurement/probe.ts', code, ['boundaries/dependencies']);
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

    const errors = await lintRuleErrors(eslint, 'src/features/measurement/probe.ts', code, ['boundaries/dependencies']);
    expect(errors).toEqual([]);
  });

  it('enforces all layer directions across app, workbench, features, infrastructure, and shared', async () => {
    const forbiddenCases: Array<[string, string, string]> = [
      ['workbench -> feature internal', 'src/workbench/probe.ts', "import { createHttpApiClient } from '../features/measurement/acquisitionApi';\nvoid createHttpApiClient;"],
      ['workbench -> feature TSImportType', 'src/workbench/probe.ts', "export type State = import('../features/measurement/acquisitionApi').AcquisitionRecord;"],
      ['workbench -> app', 'src/workbench/probe.ts', "import { app } from '../app/Workbench';\nvoid app;"],
      ['infrastructure -> feature', 'src/infrastructure/query/probe.ts', "import { createHttpApiClient } from '../../features/measurement/acquisitionApi';\nvoid createHttpApiClient;"],
      ['infrastructure -> workbench', 'src/infrastructure/query/probe.ts', "import { docs } from '../../workbench/documents';\nvoid docs;"],
      ['infrastructure -> app', 'src/infrastructure/query/probe.ts', "import { app } from '../../app/Workbench';\nvoid app;"],
      ['shared -> infrastructure', 'src/shared/probe.ts', "import { createApiClient } from '../infrastructure/http/client';\nvoid createApiClient;"],
      ['shared -> workbench', 'src/shared/probe.ts', "import { docs } from '../workbench/documents';\nvoid docs;"],
      ['shared -> features', 'src/shared/probe.ts', "import { createInstrumentApiClient } from '../features/instruments';\nvoid createInstrumentApiClient;"],
      ['features -> app', 'src/features/measurement/probe.ts', "import { app } from '../../app/Workbench';\nvoid app;"],
    ];

    for (const [label, filePath, code] of forbiddenCases) {
      const errors = await lintRuleErrors(eslint, filePath, code, ['boundaries/dependencies']);
      expect(errors.length, `${label} should fail L1 boundaries/dependencies`).toBeGreaterThan(0);
    }

    const allowedCases: Array<[string, string, string]> = [
      ['app -> workbench/features/infra/shared', 'src/app/probe.ts', [
        "import type { WorkspaceDocument } from '../workbench/documents';",
        "import { useInstrumentsQuery } from '../features/instruments';",
        "import { createApiClient } from '../infrastructure/http/client';",
        "import { i18n } from '../shared/i18n';",
        'export type D = WorkspaceDocument;',
        'export { useInstrumentsQuery, createApiClient, i18n };',
      ].join('\n')],
      ['workbench -> infra/shared', 'src/workbench/probe.ts', [
        "import { createApiClient } from '../infrastructure/http/client';",
        "import { i18n } from '../shared/i18n';",
        'export { createApiClient, i18n };',
      ].join('\n')],
      ['infrastructure -> shared', 'src/infrastructure/query/probe.ts', "import { i18n } from '../../shared/i18n';\nexport { i18n };"],
      ['features -> workbench/infra/shared/self', 'src/features/measurement/probe.ts', [
        "import type { WorkspaceDocument } from '../../workbench/documents';",
        "import { createApiClient } from '../../infrastructure/http/client';",
        "import { i18n } from '../../shared/i18n';",
        "import type { AcquisitionRecord } from './acquisitionTypes';",
        'export type D = WorkspaceDocument;',
        'export type R = AcquisitionRecord;',
        'export { createApiClient, i18n };',
      ].join('\n')],
    ];

    for (const [label, filePath, code] of allowedCases) {
      const errors = await lintRuleErrors(eslint, filePath, code, ['boundaries/dependencies']);
      expect(errors, `${label} should be allowed by L1 boundaries/dependencies`).toEqual([]);
    }
  });
});

describe('ESLint L2 HTTP, SignalR, fetch, and generated schema rules', () => {
  const l2Rules = ['no-restricted-imports', 'no-restricted-syntax'];

  it('rejects global fetch(), window.fetch(), and globalThis.fetch() outside src/infrastructure/http/**', async () => {
    const cases: Array<[string, string]> = [
      ['fetch()', "void fetch('/api/test');"],
      ['window.fetch()', "void window.fetch('/api/test');"],
      ['globalThis.fetch()', "void globalThis.fetch('/api/test');"],
    ];

    for (const filePath of [
      'src/features/measurement/badFetch.ts',
      'src/workbench/badFetch.ts',
      'src/infrastructure/query/badFetch.ts',
      'src/app/badFetch.ts',
      'src/shared/badFetch.ts',
    ]) {
      for (const [label, code] of cases) {
        const errors = await lintRuleErrors(eslint, filePath, code, ['no-restricted-syntax']);
        expect(errors.length, `${filePath} ${label} should fail L2 at error severity`).toBeGreaterThan(0);
      }
    }

    const allowed = await lintRuleErrors(
      eslint,
      'src/infrastructure/http/customClient.ts',
      "export const run = () => fetch('/api/test') ?? window.fetch('/api/test') ?? globalThis.fetch('/api/test');",
      ['no-restricted-syntax'],
    );
    expect(allowed).toEqual([]);
  });

  it('rejects openapi-fetch outside src/infrastructure/http/** via all import forms', async () => {
    const importForms: Array<[string, string]> = [
      ['value import', "import createClient from 'openapi-fetch';\nvoid createClient;"],
      ['type-only import', "import type { Client } from 'openapi-fetch';\nexport type Probe = Client;"],
      ['re-export', "export { default as createClient } from 'openapi-fetch';"],
      ['export all', "export * from 'openapi-fetch';"],
      ['dynamic import', "export const load = () => import('openapi-fetch');"],
      ['TSImportType', "export type Probe = import('openapi-fetch').Client;"],
    ];

    for (const filePath of [
      'src/features/measurement/badClient.ts',
      'src/workbench/badClient.ts',
      'src/infrastructure/query/badClient.ts',
      'src/app/badClient.ts',
      'src/shared/badClient.ts',
    ]) {
      for (const [label, code] of importForms) {
        const errors = await lintRuleErrors(eslint, filePath, code, l2Rules);
        expect(errors.length, `${filePath} openapi-fetch (${label}) should fail L2 at error severity`).toBeGreaterThan(0);
      }
    }

    const allowed = await lintRuleErrors(
      eslint,
      'src/infrastructure/http/clientProbe.ts',
      "import createClient from 'openapi-fetch';\nexport { createClient };",
      l2Rules,
    );
    expect(allowed).toEqual([]);
  });

  it('rejects @microsoft/signalr outside src/infrastructure/realtime/** via all import forms', async () => {
    const importForms: Array<[string, string]> = [
      ['value import', "import { HubConnectionBuilder } from '@microsoft/signalr';\nvoid HubConnectionBuilder;"],
      ['type-only import', "import type { HubConnection } from '@microsoft/signalr';\nexport type Probe = HubConnection;"],
      ['re-export', "export { HubConnectionBuilder } from '@microsoft/signalr';"],
      ['export all', "export * from '@microsoft/signalr';"],
      ['dynamic import', "export const load = () => import('@microsoft/signalr');"],
      ['TSImportType', "export type Probe = import('@microsoft/signalr').HubConnection;"],
    ];

    for (const filePath of [
      'src/features/measurement/badRealtime.ts',
      'src/workbench/badRealtime.ts',
      'src/infrastructure/http/badRealtime.ts',
      'src/app/badRealtime.ts',
      'src/shared/badRealtime.ts',
    ]) {
      for (const [label, code] of importForms) {
        const errors = await lintRuleErrors(eslint, filePath, code, l2Rules);
        expect(errors.length, `${filePath} @microsoft/signalr (${label}) should fail L2 at error severity`).toBeGreaterThan(0);
      }
    }

    const allowed = await lintRuleErrors(
      eslint,
      'src/infrastructure/realtime/connectionProbe.ts',
      "import { HubConnectionBuilder } from '@microsoft/signalr';\nexport { HubConnectionBuilder };",
      l2Rules,
    );
    expect(allowed).toEqual([]);
  });

  it('rejects direct imports of generated OpenAPI schema outside *Api.ts and *Types.ts via all import forms', async () => {
    const importForms: Array<[string, string]> = [
      ['value import', "import { type components } from '../../../infrastructure/http/generated/schema';\nexport type P = components['schemas'];"],
      ['type-only import', "import type { components } from '../../../infrastructure/http/generated/schema';\nexport type P = components['schemas'];"],
      ['re-export', "export type { components } from '../../../infrastructure/http/generated/schema';"],
      ['export all', "export * from '../../../infrastructure/http/generated/schema';"],
      ['dynamic import', "export const load = () => import('../../../infrastructure/http/generated/schema');"],
      ['TSImportType', "export type P = import('../../../infrastructure/http/generated/schema').components;"],
    ];

    for (const [label, code] of importForms) {
      for (const forbiddenFile of [
        'src/features/methods/domain/badSchema.ts',
        'src/app/badSchema.ts',
        'src/workbench/badSchema.ts',
        'src/shared/badSchema.ts',
        'src/infrastructure/query/badSchema.ts',
        'src/infrastructure/realtime/badSchema.ts',
      ]) {
        const errors = await lintRuleErrors(eslint, forbiddenFile, code, l2Rules);
        expect(errors.length, `${forbiddenFile} generated schema (${label}) should fail L2 at error severity`).toBeGreaterThan(0);
      }
    }

    for (const allowedFile of [
      'src/features/methods/api/methodContractApi.ts',
      'src/features/methods/api/methodContractTypes.ts',
      'src/features/instruments/instrumentApi.ts',
      'src/features/measurement/acquisitionTypes.ts',
      'src/features/workflows/workflowTypes.ts',
      'src/infrastructure/http/clientProbe.ts',
    ]) {
      const errors = await lintRuleErrors(
        eslint,
        allowedFile,
        "import type { components } from '../../../infrastructure/http/generated/schema';\nexport type P = components['schemas'];",
        l2Rules,
      );
      expect(errors, `${allowedFile} should be allowed to import generated schema`).toEqual([]);
    }

    for (const forbiddenTypesFile of [
      'src/features/methods/components/FakeTypes.ts',
      'src/features/measurement/hooks/BadTypes.ts',
      'src/features/methods/domain/BadTypes.ts',
      'src/app/contractApi.ts',
      'src/shared/contractTypes.ts',
    ]) {
      const errors = await lintRuleErrors(
        eslint,
        forbiddenTypesFile,
        "import type { components } from '../../../infrastructure/http/generated/schema';\nexport type P = components['schemas'];",
        l2Rules,
      );
      expect(errors.length, `${forbiddenTypesFile} should NOT bypass L2 generated-schema ban`).toBeGreaterThan(0);
    }

    const realtimeAllowed = await lintRuleErrors(
      eslint,
      'src/infrastructure/realtime/hubProbe.ts',
      "import { HubConnectionBuilder } from '@microsoft/signalr';\nexport { HubConnectionBuilder };",
      l2Rules,
    );
    expect(realtimeAllowed, 'realtime/** must still be allowed to import @microsoft/signalr').toEqual([]);
  });
});

describe('ESLint L3 store and browser storage rules', () => {
  const l3ImportRules = ['no-restricted-imports', 'no-restricted-syntax'];
  const l3StorageRules = ['no-restricted-globals', 'no-restricted-properties'];

  it('rejects *Store.ts importing @tanstack/react-query, *Api modules, or infrastructure/http/**', async () => {
    const cases: Array<[string, string]> = [
      ['react-query value import', "import { useQuery } from '@tanstack/react-query';\nvoid useQuery;"],
      ['react-query dynamic import', "export const load = () => import('@tanstack/react-query');"],
      ['react-query TSImportType', "export type Q = import('@tanstack/react-query').QueryClient;"],
      ['sibling *Api import', "import type { MethodApiClient } from './methodApi';\nexport type A = MethodApiClient;"],
      ['nested *Api dynamic import', "export const load = () => import('../api/methodApi');"],
      ['infrastructure/http import', "import { createApiClient } from '../../../infrastructure/http/client';\nvoid createApiClient;"],
      ['infrastructure/http TSImportType', "export type C = import('../../../infrastructure/http/client').ApiHttpClient;"],
      ['generated schema in *Store.ts', "import type { components } from '../../../infrastructure/http/generated/schema';\nexport type P = components;"],
    ];

    for (const storeFile of [
      'src/features/methods/store/badStore.ts',
      'src/features/methods/store/methodEditorPersistence.ts',
      'src/features/methods/store/methodEditorConflictActions.ts',
      'src/features/methods/store/methodEditorController.ts',
    ]) {
      for (const [label, code] of cases) {
        const errors = await lintRuleErrors(eslint, storeFile, code, l3ImportRules);
        expect(errors.length, `${storeFile} ${label} should fail L3 at error severity`).toBeGreaterThan(0);
      }
    }

    const storeTypesAllowed = await lintRuleErrors(
      eslint,
      'src/features/methods/store/methodEditorPersistence.ts',
      "import type { WavelengthScanMethodDetail } from '../api/methodContractTypes';\nexport type D = WavelengthScanMethodDetail;",
      l3ImportRules,
    );
    expect(storeTypesAllowed, 'store modules may import type-only *Types from ../api/').toEqual([]);

    const storeTestAllowed = await lintRuleErrors(
      eslint,
      'src/features/methods/store/methodEditorPersistence.test.ts',
      "import { QueryClient } from '@tanstack/react-query';\nexport { QueryClient };",
      l3ImportRules,
    );
    expect(storeTestAllowed, 'store test files should be exempt from L3 store restrictions').toEqual([]);
  });

  it('rejects direct sessionStorage and localStorage access in src/features/**', async () => {
    const cases: Array<[string, string]> = [
      ['sessionStorage', "export const v = sessionStorage.getItem('k');"],
      ['localStorage', "export const v = localStorage.getItem('k');"],
      ['window.sessionStorage', "export const v = window.sessionStorage.getItem('k');"],
      ['window.localStorage', "export const v = window.localStorage.getItem('k');"],
      ['globalThis.sessionStorage', "export const v = globalThis.sessionStorage.getItem('k');"],
      ['globalThis.localStorage', "export const v = globalThis.localStorage.getItem('k');"],
    ];

    for (const [label, code] of cases) {
      const errors = await lintRuleErrors(eslint, 'src/features/methods/domain/badStorage.ts', code, l3StorageRules);
      expect(errors.length, `${label} in features should fail L3 at error severity`).toBeGreaterThan(0);
    }

    const allowed = await lintRuleErrors(
      eslint,
      'src/infrastructure/storage/storageProbe.ts',
      "export const s = window.sessionStorage; export const l = window.localStorage;",
      l3StorageRules,
    );
    expect(allowed).toEqual([]);
  });

  it('rejects conditional hook calls via react-hooks/rules-of-hooks at error severity', async () => {
    const errors = await lintRuleErrors(
      eslint,
      'src/features/measurement/BadHookComponent.tsx',
      "import { useState } from 'react';\nexport function BadHookComponent({ ok }: { ok: boolean }) {\n  if (ok) { const [v] = useState(0); return <div>{v}</div>; }\n  return null;\n}",
      ['react-hooks/rules-of-hooks'],
    );
    expect(errors.length).toBeGreaterThan(0);
  });
});
