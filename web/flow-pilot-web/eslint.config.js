import boundaries from 'eslint-plugin-boundaries';
import reactHooks from 'eslint-plugin-react-hooks';
import tseslint from 'typescript-eslint';

function restrictDynamicAndTypeImports(valueMatcher, message) {
  return [
    {
      selector: `ImportExpression[source.type='Literal'][source.value=${valueMatcher}]`,
      message,
    },
    {
      selector: `TSImportType[source.type='Literal'][source.value=${valueMatcher}]`,
      message,
    },
  ];
}

const FETCH_RESTRICTED_SYNTAX = [
  {
    selector: "CallExpression[callee.type='Identifier'][callee.name='fetch']",
    message: 'Do not call global fetch() outside src/infrastructure/http/**.',
  },
  {
    selector:
      "CallExpression[callee.type='MemberExpression'][callee.property.type='Identifier'][callee.property.name='fetch'][callee.object.type='Identifier'][callee.object.name=/^(window|globalThis)$/]",
    message: 'Do not call window.fetch()/globalThis.fetch() outside src/infrastructure/http/**.',
  },
];

const OPENAPI_FETCH_MESSAGE = 'Use src/infrastructure/http instead of importing openapi-fetch directly.';
const SIGNALR_MESSAGE = 'Use src/infrastructure/realtime instead of importing @microsoft/signalr directly.';
const GENERATED_SCHEMA_MESSAGE = 'Import generated OpenAPI types only from *Api.ts or *Types.ts files.';
const STORE_QUERY_MESSAGE = 'Stores must not import @tanstack/react-query; keep server state in TanStack Query.';
const STORE_API_MESSAGE = 'Stores must not import *Api or infrastructure/http modules directly.';

const OPENAPI_FETCH_PATH = {
  name: 'openapi-fetch',
  message: OPENAPI_FETCH_MESSAGE,
};

const SIGNALR_PATH = {
  name: '@microsoft/signalr',
  message: SIGNALR_MESSAGE,
};

const GENERATED_SCHEMA_PATTERN = {
  group: ['**/http/generated/**'],
  message: GENERATED_SCHEMA_MESSAGE,
};

const STORE_RESTRICTED_PATHS = [
  {
    name: '@tanstack/react-query',
    message: STORE_QUERY_MESSAGE,
  },
];

const STORE_RESTRICTED_PATTERNS = [
  {
    regex: '(?:^|/)[^/]+Api(?:\\.tsx?)?$',
    message: STORE_API_MESSAGE,
  },
  {
    group: ['**/infrastructure/http/**'],
    message: STORE_API_MESSAGE,
  },
];

const OPENAPI_FETCH_SYNTAX = restrictDynamicAndTypeImports("'openapi-fetch'", OPENAPI_FETCH_MESSAGE);
const SIGNALR_SYNTAX = restrictDynamicAndTypeImports("'@microsoft/signalr'", SIGNALR_MESSAGE);
const GENERATED_SCHEMA_SYNTAX = restrictDynamicAndTypeImports('/(?:^|\\/)http\\/generated(?:\\/|$)/', GENERATED_SCHEMA_MESSAGE);
const STORE_RESTRICTED_SYNTAX = [
  ...restrictDynamicAndTypeImports("'@tanstack/react-query'", STORE_QUERY_MESSAGE),
  ...restrictDynamicAndTypeImports('/(?:^|\\/)[^/]+Api(?:\\.tsx?)?$/', STORE_API_MESSAGE),
  ...restrictDynamicAndTypeImports('/(?:^|\\/)infrastructure\\/http(?:\\/|$)/', STORE_API_MESSAGE),
];

function buildRestrictedImports({
  allowOpenApiFetch = false,
  allowSignalR = false,
  forbidGeneratedSchema = false,
  forbidStoreDeps = false,
} = {}) {
  const paths = [];
  const patterns = [];
  if (!allowOpenApiFetch) paths.push(OPENAPI_FETCH_PATH);
  if (!allowSignalR) paths.push(SIGNALR_PATH);
  if (forbidGeneratedSchema) patterns.push(GENERATED_SCHEMA_PATTERN);
  if (forbidStoreDeps) {
    paths.push(...STORE_RESTRICTED_PATHS);
    patterns.push(...STORE_RESTRICTED_PATTERNS);
  }
  const options = {};
  if (paths.length) options.paths = paths;
  if (patterns.length) options.patterns = patterns;
  return ['error', options];
}

function buildRestrictedSyntax({
  allowFetch = false,
  allowOpenApiFetch = false,
  allowSignalR = false,
  forbidGeneratedSchema = false,
  forbidStoreDeps = false,
} = {}) {
  const selectors = [];
  if (!allowFetch) selectors.push(...FETCH_RESTRICTED_SYNTAX);
  if (!allowOpenApiFetch) selectors.push(...OPENAPI_FETCH_SYNTAX);
  if (!allowSignalR) selectors.push(...SIGNALR_SYNTAX);
  if (forbidGeneratedSchema) selectors.push(...GENERATED_SCHEMA_SYNTAX);
  if (forbidStoreDeps) selectors.push(...STORE_RESTRICTED_SYNTAX);
  return ['error', ...selectors];
}

const STORAGE_RESTRICTED_PROPERTIES = [
  {
    object: 'window',
    property: 'sessionStorage',
    message: 'Access browser storage through src/infrastructure/storage instead of window.sessionStorage.',
  },
  {
    object: 'window',
    property: 'localStorage',
    message: 'Access browser storage through src/infrastructure/storage instead of window.localStorage.',
  },
  {
    object: 'globalThis',
    property: 'sessionStorage',
    message: 'Access browser storage through src/infrastructure/storage instead of globalThis.sessionStorage.',
  },
  {
    object: 'globalThis',
    property: 'localStorage',
    message: 'Access browser storage through src/infrastructure/storage instead of globalThis.localStorage.',
  },
];

const STORAGE_RESTRICTED_GLOBALS = [
  {
    name: 'sessionStorage',
    message: 'Access browser storage through src/infrastructure/storage instead of global sessionStorage.',
  },
  {
    name: 'localStorage',
    message: 'Access browser storage through src/infrastructure/storage instead of global localStorage.',
  },
];

const L1_BOUNDARIES_RULE = [
  'error',
  {
    default: 'disallow',
    policies: [
      {
        from: { element: { type: 'app' } },
        allow: {
          to: {
            element: {
              types: ['app', 'workbench', 'features', 'infrastructure', 'shared'],
            },
          },
        },
      },
      {
        from: { element: { type: 'workbench' } },
        allow: {
          to: {
            element: {
              types: ['workbench', 'infrastructure', 'shared'],
            },
          },
        },
      },
      {
        from: { element: { type: 'features' } },
        allow: [
          {
            to: {
              element: {
                types: ['workbench', 'infrastructure', 'shared'],
              },
            },
          },
          {
            to: {
              file: {
                categories: ['feature-public'],
              },
            },
          },
          {
            to: {
              element: {
                type: 'features',
                captured: { feature: '{{ from.element.captured.feature }}' },
              },
            },
          },
        ],
      },
      {
        from: { element: { type: 'infrastructure' } },
        allow: {
          to: {
            element: {
              types: ['infrastructure', 'shared'],
            },
          },
        },
      },
      {
        from: { element: { type: 'shared' } },
        allow: {
          to: {
            element: {
              types: ['shared'],
            },
          },
        },
      },
    ],
  },
];

export default [
  {
    ignores: [
      'dist/**',
      'artifacts/**',
      'node_modules/**',
      'src/infrastructure/http/generated/**',
    ],
  },
  {
    files: ['src/**/*.{ts,tsx}'],
    languageOptions: {
      parser: tseslint.parser,
      parserOptions: {
        ecmaVersion: 'latest',
        sourceType: 'module',
        ecmaFeatures: { jsx: true },
      },
    },
    linterOptions: {
      reportUnusedDisableDirectives: 'warn',
    },
    plugins: {
      boundaries,
      'react-hooks': reactHooks,
    },
    settings: {
      'import/resolver': {
        node: {
          extensions: ['.ts', '.tsx', '.js', '.jsx', '.mjs', '.cjs', '.json'],
        },
      },
      'boundaries/elements': [
        { type: 'app', pattern: 'src/app/**' },
        { type: 'workbench', pattern: 'src/workbench/**' },
        { type: 'features', pattern: 'src/features/*/**', capture: ['feature'] },
        { type: 'infrastructure', pattern: 'src/infrastructure/**' },
        { type: 'shared', pattern: 'src/shared/**' },
      ],
      // v7 file category distinguishes each feature's single public entry point (index.{ts,tsx}).
      'boundaries/files': [
        {
          pattern: 'src/features/*/index.{ts,tsx}',
          category: 'feature-public',
        },
      ],
    },
    rules: {
      'react-hooks/rules-of-hooks': 'error',
      'react-hooks/exhaustive-deps': 'warn',
    },
  },
  // L1 (error): architectural dependency boundaries for production source files.
  {
    files: ['src/**/*.{ts,tsx}'],
    ignores: ['**/*.test.{ts,tsx}', '**/*.stories.{ts,tsx}'],
    rules: {
      'boundaries/dependencies': L1_BOUNDARIES_RULE,
    },
  },
  // L2 (error): forbid direct fetch(), openapi-fetch, and @microsoft/signalr outside their owning infrastructure.
  {
    files: ['src/**/*.{ts,tsx}'],
    ignores: ['src/infrastructure/http/**', 'src/infrastructure/realtime/**', '**/*.test.{ts,tsx}'],
    rules: {
      'no-restricted-imports': buildRestrictedImports(),
      'no-restricted-syntax': buildRestrictedSyntax(),
    },
  },
  // L2 (error): src/infrastructure/http/** owns fetch() and openapi-fetch, but must not import @microsoft/signalr.
  {
    files: ['src/infrastructure/http/**/*.{ts,tsx}'],
    ignores: ['**/*.test.{ts,tsx}'],
    rules: {
      'no-restricted-imports': buildRestrictedImports({ allowOpenApiFetch: true }),
      'no-restricted-syntax': buildRestrictedSyntax({ allowFetch: true, allowOpenApiFetch: true }),
    },
  },
  // L2 (error): src/infrastructure/realtime/** owns @microsoft/signalr, but must not call fetch(), import openapi-fetch, or import generated schema.
  {
    files: ['src/infrastructure/realtime/**/*.{ts,tsx}'],
    ignores: ['**/*.test.{ts,tsx}'],
    rules: {
      'no-restricted-imports': buildRestrictedImports({ allowSignalR: true, forbidGeneratedSchema: true }),
      'no-restricted-syntax': buildRestrictedSyntax({ allowSignalR: true, forbidGeneratedSchema: true }),
    },
  },
  // L3 (error): feature modules must access browser storage through src/infrastructure/storage.
  {
    files: ['src/features/**/*.{ts,tsx}'],
    ignores: ['**/*.test.{ts,tsx}'],
    rules: {
      'no-restricted-properties': ['error', ...STORAGE_RESTRICTED_PROPERTIES],
      'no-restricted-globals': ['error', ...STORAGE_RESTRICTED_GLOBALS],
    },
  },
  // L2 (error): forbid importing generated OpenAPI schema outside feature API/Types adapters and src/infrastructure/http/**.
  {
    files: ['src/**/*.{ts,tsx}'],
    ignores: [
      'src/infrastructure/http/**',
      'src/infrastructure/realtime/**',
      'src/features/*/*Api.ts',
      'src/features/*/*Types.ts',
      'src/features/*/api/*Api.ts',
      'src/features/*/api/*Types.ts',
      '**/*.test.{ts,tsx}',
    ],
    rules: {
      'no-restricted-imports': buildRestrictedImports({ forbidGeneratedSchema: true }),
      'no-restricted-syntax': buildRestrictedSyntax({ forbidGeneratedSchema: true }),
    },
  },
  // L3 (error): Zustand *Store.ts and src/**/store/** modules must not import react-query, *Api modules, generated schema, or infrastructure/http.
  {
    files: ['src/**/*Store.ts', 'src/**/store/**/*.{ts,tsx}'],
    ignores: ['**/*.test.{ts,tsx}'],
    rules: {
      'no-restricted-imports': buildRestrictedImports({ forbidGeneratedSchema: true, forbidStoreDeps: true }),
      'no-restricted-syntax': buildRestrictedSyntax({ forbidGeneratedSchema: true, forbidStoreDeps: true }),
    },
  },
];
