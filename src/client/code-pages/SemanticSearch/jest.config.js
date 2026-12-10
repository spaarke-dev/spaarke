/**
 * Jest configuration for SemanticSearch code-page.
 *
 * Scope: unit + integration tests under `src/__tests__/` covering
 *  - FR-CP-01: parseUrlParams envelope parsing (`utils/`)
 *  - FR-CP-02..04: hook + service behavior (`hooks/`, `services/`)
 *  - FR-PARITY-02: request-body shape parity with PCF (`integration/`)
 *
 * Tests use React 18/19 + @testing-library/react with the jsdom environment.
 * Pattern adapted from the AnalysisWorkspace code-page (sibling code-page).
 *
 * Run locally: `npm test` from this folder.
 */
module.exports = {
  preset: 'ts-jest',
  testEnvironment: 'jsdom',
  roots: ['<rootDir>/src'],
  testMatch: ['**/__tests__/**/*.test.ts', '**/__tests__/**/*.test.tsx'],
  setupFilesAfterEnv: ['<rootDir>/jest.setup.js'],
  moduleNameMapper: {
    '\\.(css|less|scss|sass)$': 'identity-obj-proxy',
    // Map @spaarke/auth path alias (mirrors tsconfig.json) so jest can resolve
    // imports without going through the webpack alias.
    '^@spaarke/auth$': '<rootDir>/../../shared/Spaarke.Auth/src/index',
    // Map the oobModalSizes deep import (mirrors the webpack.config.js
    // barrel alias, but scoped to this one file) so jest can resolve
    // EntityRecordDialog.ts's OOB_MODAL_SIZES import. Added by
    // spaarke-modal-system P7 task 090. Deliberately NOT a blanket
    // '^@spaarke/ui-components$' mapping: the full barrel pulls in
    // useForceSimulation's `d3-force` (ESM-only), which ts-jest cannot
    // transform without additional transformIgnorePatterns config — out of
    // scope for this task. oobModalSizes.ts has zero other dependencies, so
    // a file-scoped mapping resolves cleanly.
    '^@spaarke/ui-components/utils/adapters/oobModalSizes$':
      '<rootDir>/../../shared/Spaarke.UI.Components/src/utils/adapters/oobModalSizes',
    // Same file-scoped pattern for the shared cross-frame Xrm walker
    // (task 081 / C-8). xrmContext.ts has zero dependencies.
    '^@spaarke/ui-components/utils/xrmContext$':
      '<rootDir>/../../shared/Spaarke.UI.Components/src/utils/xrmContext',
    // Same file-scoped pattern for the shared document-actions hook (moved from the retired
    // document-operations package by reuse-governance-tightening-r1 task 033). Its only
    // dependency is @spaarke/auth, mapped above.
    '^@spaarke/ui-components/hooks/useDocumentActions$':
      '<rootDir>/../../shared/Spaarke.UI.Components/src/hooks/useDocumentActions',
    // Same file-scoped pattern for the shared search filters (#3093): FilterDropdown + DateRangeFilter.
    // Their dependencies are Fluent (mapped below to this page's copy) and utils/dateLocal (none).
    '^@spaarke/ui-components/components/SearchFilters$':
      '<rootDir>/../../shared/Spaarke.UI.Components/src/components/SearchFilters',
    // Same file-scoped pattern for the shared Light/Dark ThemeToggle (spaarke-mda-darkmode-theme-r3 FR-19). It reaches
    // the stored theme through hooks/useTheme and utils/themeStorage, which import only Fluent and utils/guid.
    '^@spaarke/ui-components/components/ThemeToggle$':
      '<rootDir>/../../shared/Spaarke.UI.Components/src/components/ThemeToggle',
    // One Fluent instance, so the shared filters read this page's FluentProvider (and resolve in CI,
    // where the shared lib has no node_modules).
    '^@fluentui/react-components$': '<rootDir>/node_modules/@fluentui/react-components',
    // The toggle's sun and moon icons, from this page's copy for the same reason.
    '^@fluentui/react-icons$': '<rootDir>/node_modules/@fluentui/react-icons',
    // Force a single React instance — mirror webpack.config.js. Without this,
    // jest resolves a second react copy from the shared lib's node_modules
    // and React-19 hooks throw "Cannot read properties of null (reading 'useState')".
    '^react$': '<rootDir>/node_modules/react',
    '^react-dom$': '<rootDir>/node_modules/react-dom',
    // `^react$` does not cover the JSX runtime that compiled .tsx imports. Without this, a shared
    // component's `react/jsx-runtime` resolves from the shared lib, which has no node_modules in CI.
    '^react/jsx-runtime$': '<rootDir>/node_modules/react/jsx-runtime',
    '^react/jsx-dev-runtime$': '<rootDir>/node_modules/react/jsx-dev-runtime',
  },
  transform: {
    '^.+\\.tsx?$': [
      'ts-jest',
      {
        diagnostics: false,
        tsconfig: {
          // Override the code-page tsconfig for tests — production tsconfig
          // sets `rootDir: ./src` which excludes the @spaarke/auth alias source
          // and `module: ESNext` which ts-jest cannot consume.
          target: 'ES2020',
          module: 'commonjs',
          moduleResolution: 'node',
          jsx: 'react-jsx',
          esModuleInterop: true,
          allowSyntheticDefaultImports: true,
          skipLibCheck: true,
          strict: false,
          noImplicitAny: false,
        },
      },
    ],
  },
  moduleFileExtensions: ['ts', 'tsx', 'js', 'jsx', 'json'],
};
