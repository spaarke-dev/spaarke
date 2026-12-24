/**
 * Jest config for the Agent Profile code page (specialist-legal-agents-contracts-r2 task 031).
 *
 * jsdom, because the suites render the page's components with Testing Library and run jest-axe on them; the API is always mocked (a fake
 * `AuthenticatedFetchFn` or a mock `ProfileApi`). Components import only Fluent and `@spaarke/auth` types, never the `@spaarke/ui-components`
 * barrel (that is `main.tsx`'s alone), so no ESM stubs are needed. `@spaarke/auth` maps to its source so no dist build is needed.
 *
 * Run: `npm install --legacy-peer-deps --no-audit --no-fund && npm test` from this folder.
 */
module.exports = {
  preset: 'ts-jest',
  testEnvironment: 'jest-environment-jsdom',
  roots: ['<rootDir>/src'],
  testMatch: ['**/__tests__/**/*.test.{ts,tsx}'],
  setupFilesAfterEnv: ['<rootDir>/src/__tests__/setup.ts'],
  moduleNameMapper: {
    '^@spaarke/auth$': '<rootDir>/../../client/shared/Spaarke.Auth/src/index.ts',
    '^react$': '<rootDir>/node_modules/react',
    '^react/(.*)$': '<rootDir>/node_modules/react/$1',
    '^react-dom$': '<rootDir>/node_modules/react-dom',
    '^react-dom/(.*)$': '<rootDir>/node_modules/react-dom/$1',
    '\.css$': 'identity-obj-proxy',
  },
  transform: {
    '^.+\.tsx?$': [
      'ts-jest',
      {
        tsconfig: {
          jsx: 'react-jsx',
          esModuleInterop: true,
          allowSyntheticDefaultImports: true,
          module: 'commonjs',
          moduleResolution: 'node',
          strict: true,
          isolatedModules: true,
          skipLibCheck: true,
          types: ['jest', 'jest-axe', '@testing-library/jest-dom'],
        },
      },
    ],
  },
};
