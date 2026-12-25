import boundaries from 'eslint-plugin-boundaries';
import reactHooks from 'eslint-plugin-react-hooks';
import tseslint from 'typescript-eslint';

const FETCH_RESTRICTED_SYNTAX = [
  {
    selector: "CallExpression[callee.type='Identifier'][name='fetch']",
    message: 'Do not call global fetch() outside src/infrastructure/http/**.',
  },
  {
    selector:
      "CallExpression[callee.type='MemberExpression'][property.type='Identifier'][property.name='fetch'][object.type='Identifier'][object.name=/^(window|globalThis)$/]",
    message: 'Do not call window.fetch()/globalThis.fetch() outside src/infrastructure/http/**.',
  },
];

const FEATURE_RESTRICTED_PATHS = [
  {
    name: '@microsoft/signalr',
    message: 'Use src/infrastructure/realtime instead of importing @microsoft/signalr directly in features.',
  },
  {
    name: 'openapi-fetch',
    message: 'Use src/infrastructure/http instead of importing openapi-fetch directly in features.',
  },
];

const GENERATED_SCHEMA_PATTERN = {
  group: ['**/http/generated/**'],
  message: 'Import generated OpenAPI types only from *Api.ts or *Types.ts files.',
};

const STORE_RESTRICTED_PATHS = [
  {
    name: '@tanstack/react-query',
    message: 'Stores must not import @tanstack/react-query; keep server state in TanStack Query.',
  },
];

const STORE_RESTRICTED_PATTERNS = [
  {
    group: [
      '**/*Api',
      '**/*Api.ts',
      './*Api',
      './*Api.ts',
      '**/infrastructure/http/**',
    ],
    message: 'Stores must not import *Api or infrastructure/http modules directly.',
  },
];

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
      'react-hooks/rules-of-hooks': 'warn',
      'react-hooks/exhaustive-deps': 'warn',
    },
  },
  // L1 (error): architectural dependency boundaries for production source files.
  // Test files match existing src/test/dependencies.test.ts exclusions until migrated.
  {
    files: ['src/**/*.{ts,tsx}'],
    ignores: ['**/*.test.{ts,tsx}', '**/*.stories.{ts,tsx}'],
    rules: {
      'boundaries/dependencies': L1_BOUNDARIES_RULE,
    },
  },
  // L2 (warn baseline): forbid direct fetch() outside src/infrastructure/http/**.
  {
    files: ['src/**/*.{ts,tsx}'],
    ignores: ['src/infrastructure/http/**', '**/*.test.{ts,tsx}'],
    rules: {
      'no-restricted-syntax': ['warn', ...FETCH_RESTRICTED_SYNTAX],
    },
  },
  // L2 + L3 (warn baseline): feature module restrictions (SignalR, openapi-fetch, storage).
  {
    files: ['src/features/**/*.{ts,tsx}'],
    ignores: ['**/*.test.{ts,tsx}'],
    rules: {
      'no-restricted-imports': [
        'warn',
        {
          paths: FEATURE_RESTRICTED_PATHS,
        },
      ],
      'no-restricted-properties': ['warn', ...STORAGE_RESTRICTED_PROPERTIES],
      'no-restricted-globals': ['warn', ...STORAGE_RESTRICTED_GLOBALS],
    },
  },
  // L2 (warn baseline): forbid importing generated OpenAPI schema outside *Api.ts / *Types.ts.
  {
    files: ['src/features/**/*.{ts,tsx}'],
    ignores: ['**/*Api.ts', '**/*Types.ts', '**/*.test.{ts,tsx}'],
    rules: {
      'no-restricted-imports': [
        'warn',
        {
          paths: FEATURE_RESTRICTED_PATHS,
          patterns: [GENERATED_SCHEMA_PATTERN],
        },
      ],
    },
  },
  // L3 (warn baseline): Zustand *Store.ts must not import react-query, *Api modules, or infrastructure/http.
  {
    files: ['src/**/*Store.ts'],
    rules: {
      'no-restricted-imports': [
        'warn',
        {
          paths: [...FEATURE_RESTRICTED_PATHS, ...STORE_RESTRICTED_PATHS],
          patterns: [GENERATED_SCHEMA_PATTERN, ...STORE_RESTRICTED_PATTERNS],
        },
      ],
    },
  },
];
