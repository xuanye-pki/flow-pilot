// @vitest-environment node
import { parseAst } from 'vite';
import { expect, it } from 'vitest';

const sources = import.meta.glob<string>([
  '../workbench/**/*.{ts,tsx}',
  '../features/**/*.{ts,tsx}',
  '!../**/*.test.{ts,tsx}',
], { eager: true, import: 'default', query: '?raw' });

const coreLayers = new Set(['workbench', 'shared', 'infrastructure']);
const featureEntries = new Set(['/src/features/instruments/instrumentApi']);
const importNodes = new Set(['ImportDeclaration', 'ExportNamedDeclaration', 'ExportAllDeclaration', 'ImportExpression', 'TSImportType']);

function collectImports(node: unknown, imports: string[]) {
  if (!node || typeof node !== 'object') return;
  if ('type' in node && typeof node.type === 'string' && importNodes.has(node.type)) {
    const source = node.type === 'TSImportType' && 'argument' in node ? node.argument : 'source' in node ? node.source : null;
    if (source && typeof source === 'object' && 'value' in source && typeof source.value === 'string') {
      imports.push(source.value);
    }
  }
  for (const child of Object.values(node)) collectImports(child, imports);
}

function dependencyViolations(files: Record<string, string>) {
  const violations: string[] = [];
  for (const [file, source] of Object.entries(files)) {
    const importer = new URL(file, 'file:///src/test/');
    const [, , layer, feature] = importer.pathname.split('/');
    const imports: string[] = [];
    collectImports(parseAst(source, { lang: file.endsWith('.tsx') ? 'tsx' : 'ts' }, file), imports);

    for (const specifier of imports) {
      if (!specifier.startsWith('.') && !specifier.startsWith('/src/')) continue;
      const target = new URL(specifier, importer).pathname.replace(/\.[cm]?[jt]sx?$/, '');
      const [, root, targetLayer, targetFeature] = target.split('/');
      const forbiddenCoreImport = layer === 'workbench' && (root !== 'src' || !coreLayers.has(targetLayer));
      const privateFeatureImport = layer === 'features' && targetLayer === 'features' && targetFeature !== feature
        && !featureEntries.has(target);
      if (forbiddenCoreImport || privateFeatureImport) violations.push(`${file} → ${specifier}`);
    }
  }
  return violations;
}

it('keeps Workbench Core independent and restricts cross-feature imports to public entries', () => {
  expect(Object.keys(sources)).toContain('../workbench/documents.ts');
  expect(Object.keys(sources)).toContain('../features/measurement/acquisitionApi.ts');
  expect(dependencyViolations(sources)).toEqual([]);
});

it('detects type-only, dynamic, and re-exported dependencies', () => {
  expect(dependencyViolations({
    '../workbench/example.ts': "type State = import('../features/measurement/internal').State;",
    '../features/measurement/example.ts': [
      "import type { InstrumentApiClient } from '../instruments/instrumentApi';",
      "export { store } from '../instruments/internal';",
      "const open = () => import('../instruments/workspace');",
    ].join('\n'),
  })).toEqual([
    '../workbench/example.ts → ../features/measurement/internal',
    '../features/measurement/example.ts → ../instruments/internal',
    '../features/measurement/example.ts → ../instruments/workspace',
  ]);
});
