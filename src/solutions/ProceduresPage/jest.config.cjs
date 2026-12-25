/**
 * Jest config for the Procedures code page (ebilling-r1 task 196).
 *
 * Patterned after src/solutions/RuleReview/jest.config.cjs (itself after Reporting): a node environment, because the suites test the page's
 * logic (the API client, the write-then-reload flows, the drafting poll, the access and wording decisions the views render), not
 * rendering. `@spaarke/auth` maps to its source (as Reporting does) so no dist build is needed.
 *
 * Run: `npm install --legacy-peer-deps --no-audit --no-fund && npm test` from this folder.
 */
module.exports = {
  preset: 'ts-jest',
  testEnvironment: 'node',
  roots: ['<rootDir>/src'],
  testMatch: ['**/__tests__/**/*.test.ts'],
  moduleNameMapper: {
    '^@spaarke/auth$': '<rootDir>/../../client/shared/Spaarke.Auth/src/index.ts',
    // The e-billing pages' shared folder (`../_ebilling-shared/`, #2866) has no node_modules of its own: its bare imports resolve from
    // this page's, as they do in the Vite build (`vite.ebilling.shared.ts`), so a test renders one copy of React and Fluent.
    '^react$': '<rootDir>/node_modules/react',
    '^@fluentui/react-components$': '<rootDir>/node_modules/@fluentui/react-components',
    // To the source, as `@spaarke/auth`: the package's `dist` is not built. A suite that renders a component of this page replaces it with
    // stand-ins (`rateCards.test.ts`).
    '^@spaarke/ui-components$': '<rootDir>/../../client/shared/Spaarke.UI.Components/src/index.ts',
  },
  transform: {
    '^.+\.tsx?$': [
      'ts-jest',
      {
        tsconfig: {
          jsx: 'react',
          esModuleInterop: true,
          allowSyntheticDefaultImports: true,
          module: 'commonjs',
          moduleResolution: 'node',
          strict: true,
          isolatedModules: true,
          skipLibCheck: true,
          types: ['jest'],
        },
      },
    ],
  },
};
