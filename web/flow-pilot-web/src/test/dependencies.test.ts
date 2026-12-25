// @vitest-environment node
import { parseAst } from 'vite';
import { expect, it } from 'vitest';

const sources = import.meta.glob<string>([
  '../workbench/**/*.{ts,tsx}',
  '../features/**/*.{ts,tsx}',
  '../infrastructure/**/*.{ts,tsx}',
  '../app/**/*.{ts,tsx}',
  '!../**/*.test.{ts,tsx}',
  '!../infrastructure/http/generated/**',
], { eager: true, import: 'default', query: '?raw' });

const coreLayers = new Set(['workbench', 'shared', 'infrastructure']);
const featureEntries = new Set(['/src/features/instruments', '/src/features/instruments/index']);
const importNodes = new Set(['ImportDeclaration', 'ExportNamedDeclaration', 'ExportAllDeclaration', 'ImportExpression', 'TSImportType']);

function collectUsage(node: unknown, imports: string[], calls: string[]) {
  if (!node || typeof node !== 'object') return;
  if ('type' in node && typeof node.type === 'string') {
    if (importNodes.has(node.type)) {
      const source = node.type === 'TSImportType' && 'argument' in node ? node.argument : 'source' in node ? node.source : null;
      if (source && typeof source === 'object' && 'value' in source && typeof source.value === 'string') {
        imports.push(source.value);
      }
    } else if (node.type === 'CallExpression' && 'callee' in node && node.callee && typeof node.callee === 'object') {
      const callee = node.callee;
      if ('type' in callee && callee.type === 'Identifier' && 'name' in callee && typeof callee.name === 'string') {
        calls.push(callee.name);
      } else if (
        'type' in callee &&
        callee.type === 'MemberExpression' &&
        'object' in callee &&
        callee.object &&
        typeof callee.object === 'object' &&
        'type' in callee.object &&
        callee.object.type === 'Identifier' &&
        'name' in callee.object &&
        (callee.object.name === 'globalThis' || callee.object.name === 'window') &&
        'property' in callee &&
        callee.property &&
        typeof callee.property === 'object' &&
        'type' in callee.property &&
        callee.property.type === 'Identifier' &&
        'name' in callee.property &&
        callee.property.name === 'fetch'
      ) {
        calls.push('fetch');
      }
    }
  }
  for (const child of Object.values(node)) collectUsage(child, imports, calls);
}

function dependencyViolations(files: Record<string, string>) {
  const violations: string[] = [];
  for (const [file, source] of Object.entries(files)) {
    const importer = new URL(file, 'file:///src/test/');
    const [, , layer, feature] = importer.pathname.split('/');
    const imports: string[] = [];
    const calls: string[] = [];
    collectUsage(parseAst(source, { lang: file.endsWith('.tsx') ? 'tsx' : 'ts' }, file), imports, calls);

    const isHttpInfra = layer === 'infrastructure' && feature === 'http';
    if (!isHttpInfra && calls.includes('fetch')) {
      violations.push(`${file} → fetch()`);
    }

    for (const specifier of imports) {
      if (specifier === 'openapi-fetch' && !isHttpInfra) {
        violations.push(`${file} → ${specifier}`);
        continue;
      }
      if (!specifier.startsWith('.') && !specifier.startsWith('/src/')) continue;
      const target = new URL(specifier, importer).pathname.replace(/\.[cm]?[jt]sx?$/, '');
      const [, root, targetLayer, targetFeature] = target.split('/');
      const forbiddenCoreImport = layer === 'workbench' && (root !== 'src' || !coreLayers.has(targetLayer));
      const forbiddenInfraImport = layer === 'infrastructure' && root === 'src' && targetLayer !== 'infrastructure' && targetLayer !== 'shared';
      const privateFeatureImport = layer === 'features' && targetLayer === 'features' && targetFeature !== feature
        && !featureEntries.has(target);
      if (forbiddenCoreImport || forbiddenInfraImport || privateFeatureImport) {
        violations.push(`${file} → ${specifier}`);
      }
    }
  }
  return violations;
}

it('keeps Workbench Core and infrastructure independent and restricts HTTP client usage', () => {
  expect(Object.keys(sources)).toContain('../workbench/documents.ts');
  expect(Object.keys(sources)).toContain('../features/measurement/acquisitionApi.ts');
  expect(Object.keys(sources)).toContain('../infrastructure/http/client.ts');
  expect(dependencyViolations(sources)).toEqual([]);
});

it('detects type-only, dynamic, re-exported, infrastructure, and direct fetch violations', () => {
  expect(dependencyViolations({
    '../workbench/example.ts': "type State = import('../features/measurement/internal').State;",
    '../infrastructure/query/bad.ts': "import { createHttpApiClient } from '../../features/measurement/acquisitionApi';",
    '../features/measurement/badClient.ts': "import createClient from 'openapi-fetch'; void fetch('/api/test');",
    '../features/measurement/example.ts': [
      "import type { InstrumentApiClient } from '../instruments';",
      "import type { RegisteredInstrument } from '../instruments/instrumentApi';",
      "export { store } from '../instruments/internal';",
      "const open = () => import('../instruments/workspace');",
    ].join('\n'),
  })).toEqual([
    '../workbench/example.ts → ../features/measurement/internal',
    '../infrastructure/query/bad.ts → ../../features/measurement/acquisitionApi',
    '../features/measurement/badClient.ts → fetch()',
    '../features/measurement/badClient.ts → openapi-fetch',
    '../features/measurement/example.ts → ../instruments/instrumentApi',
    '../features/measurement/example.ts → ../instruments/internal',
    '../features/measurement/example.ts → ../instruments/workspace',
  ]);
});
