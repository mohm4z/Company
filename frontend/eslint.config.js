import js from '@eslint/js';
import pluginQuery from '@tanstack/eslint-plugin-query';
import boundaries from 'eslint-plugin-boundaries';
import reactHooks from 'eslint-plugin-react-hooks';
import reactRefresh from 'eslint-plugin-react-refresh';
import globals from 'globals';
import tseslint from 'typescript-eslint';

/**
 * Folder boundaries (.factory/rules-details/code/frontend.md §4), enforced with eslint-plugin-boundaries.
 * Elements are folders; a file belongs to the closest (first listed) matching folder.
 * "Only through index.ts" is expressed with fileInternalPath: 'index.ts' on the target.
 */
const elements = [
  { type: 'test', pattern: 'src/test', partialMatch: false },
  { type: 'app', pattern: 'src/app', partialMatch: false },
  { type: 'generated', pattern: 'src/shared/api/generated', partialMatch: false },
  { type: 'shared', pattern: 'src/shared', partialMatch: false },
  { type: 'feature-api', pattern: 'src/modules/*/features/*/api', partialMatch: false, capture: ['module', 'feature'] },
  { type: 'feature', pattern: 'src/modules/*/features/*', partialMatch: false, capture: ['module', 'feature'] },
  { type: 'module-shared', pattern: 'src/modules/*/shared', partialMatch: false, capture: ['module'] },
  { type: 'module', pattern: 'src/modules/*', partialMatch: false, capture: ['module'] },
];

const to = (type, extra = {}) => ({ to: { element: { type, ...extra } } });
const sameModule = { captured: { module: '{{ from.element.captured.module }}' } };
const sameFeature = { captured: { module: '{{ from.element.captured.module }}', feature: '{{ from.element.captured.feature }}' } };
const entry = { fileInternalPath: 'index.ts' };

const policies = [
  { from: { element: { type: 'test' } }, allow: [to('test'), to('app'), to('shared'), to('generated'), to('module'), to('feature')] },
  // app → modules only through modules/<m>/index.ts
  { from: { element: { type: 'app' } }, allow: [to('app'), to('shared'), to('module', entry)] },
  // shared → nothing from app or modules
  { from: { element: { type: 'shared' } }, allow: [to('shared'), to('generated')] },
  { from: { element: { type: 'generated' } }, allow: [to('generated'), to('shared')] },
  // module root files (index, routes, nav, permissions) → features of the same module through their index.ts
  {
    from: { element: { type: 'module' } },
    allow: [to('module', sameModule), to('feature', { ...sameModule, ...entry }), to('module-shared', sameModule), to('shared')],
  },
  { from: { element: { type: 'module-shared' } }, allow: [to('module-shared', sameModule), to('shared')] },
  {
    from: { element: { type: 'feature' } },
    allow: [
      to('feature', sameFeature),
      to('feature-api', sameFeature),
      // other features of the same module: index.ts only (no deep imports)
      to('feature', { ...sameModule, ...entry }),
      to('module', sameModule),
      to('module-shared', sameModule),
      to('shared'),
      // generated TYPES may be used anywhere in a feature (e.g. component props); runtime code only in /api
      { to: { element: { type: 'generated' } }, dependency: { kind: 'type' } },
    ],
  },
  {
    from: { element: { type: 'feature-api' } },
    allow: [to('feature-api', sameFeature), to('feature', sameFeature), to('module', sameModule), to('module-shared', sameModule), to('shared'), to('generated')],
  },
];

export default tseslint.config(
  { ignores: ['dist', 'coverage', 'node_modules', 'public', 'src/shared/api/generated/**'] },
  {
    files: ['**/*.{ts,tsx}'],
    extends: [js.configs.recommended, ...tseslint.configs.recommended, ...pluginQuery.configs['flat/recommended']],
    languageOptions: { ecmaVersion: 2023, globals: globals.browser },
    plugins: { 'react-hooks': reactHooks, 'react-refresh': reactRefresh },
    rules: {
      ...reactHooks.configs.recommended.rules,
      'react-refresh/only-export-components': ['warn', { allowConstantExport: true }],
      '@typescript-eslint/consistent-type-imports': ['error', { fixStyle: 'inline-type-imports' }],
      '@typescript-eslint/no-unused-vars': ['error', { argsIgnorePattern: '^_', varsIgnorePattern: '^_' }],
    },
  },
  {
    files: ['src/**/*.{ts,tsx}'],
    plugins: { boundaries },
    settings: {
      'boundaries/elements': elements,
      'boundaries/include': ['src/**/*'],
      'import/resolver': { typescript: { project: './tsconfig.app.json' } },
    },
    rules: {
      'boundaries/dependencies': [
        'error',
        {
          default: 'disallow',
          policies,
          message: '{{ from.element.types.[0] }} may not import {{ to.element.types.[0] }} here (.factory/rules-details/code/frontend.md §4).',
        },
      ],
      'no-restricted-imports': [
        'error',
        {
          patterns: [
            { group: ['**/auth/tokenStorage', '@shared/auth/tokenStorage'], message: 'Only shared/api/httpClient.ts and app/auth/* use tokenStorage.' },
            { group: ['**/auth/crypto', '@shared/auth/crypto'], message: 'crypto.ts is used only by tokenStorage.ts.' },
            { group: ['*.module.scss', '!./*.module.scss'], message: 'A .module.scss file is imported only by the component next to it.' },
          ],
        },
      ],
      'no-restricted-globals': ['error', { name: 'localStorage', message: 'Only shared/auth/tokenStorage.ts touches localStorage.' }],
      'no-restricted-properties': [
        'error',
        { object: 'window', property: 'localStorage', message: 'Only shared/auth/tokenStorage.ts touches localStorage.' },
        { object: 'import', property: 'meta', message: 'Read settings through @shared/config/env.' },
      ],
    },
  },
  // Tests and test helpers may reach across boundaries to set things up.
  {
    files: ['src/test/**', 'src/**/*.test.{ts,tsx}'],
    rules: { 'boundaries/dependencies': 'off', 'react-refresh/only-export-components': 'off' },
  },
  // The files allowed to break the restrictions above.
  {
    files: ['src/shared/api/httpClient.ts', 'src/app/auth/**', 'src/app/providers/AuthProvider.tsx'],
    rules: { 'no-restricted-imports': 'off' },
  },
  {
    files: ['src/shared/auth/tokenStorage.ts', 'src/shared/auth/crypto.ts'],
    rules: { 'no-restricted-imports': 'off', 'no-restricted-globals': 'off', 'no-restricted-properties': 'off' },
  },
  {
    // router.tsx: import.meta.env.DEV keeps the development-only routes out of production bundles.
    files: [
      'src/shared/config/env.ts',
      'src/main.tsx',
      'src/app/errors/AppErrorBoundary.tsx',
      'src/app/router/router.tsx',
      'src/shared/i18n/config.ts',
      'src/vite-env.d.ts',
    ],
    rules: { 'no-restricted-properties': 'off' },
  },
  {
    files: ['*.config.{js,ts}', 'generators/**/*.js'],
    languageOptions: { globals: globals.node },
  },
);
