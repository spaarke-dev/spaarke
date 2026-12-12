/**
 * Jest config for the Spaarke email compose widget (spaarkeai-mcp-bff-api-r2 task 040).
 *
 * Same shape as the decisions widget config (ts-jest, jsdom, React and lexical forced onto this package copy): the widget mounts the shared
 * EmailComposer, which reaches the rich-text editor in the shared library (lexical and @lexical/*). The MCP Apps SDK is ESM-only and is imported by
 * the shared `../shared/mcp/mcpHost.ts` alone; a test provides the host connection as a plain object through `mcpHostContext`. Pure-logic tests
 * opt into the node environment with a docblock.
 *
 * Run: `npm install --legacy-peer-deps --no-audit --no-fund && npm test` from this folder.
 */
module.exports = {
  preset: 'ts-jest',
  testEnvironment: 'jsdom',
  testTimeout: 20000,
  // `../shared` holds the shared widget MCP transport and its tests (task 021); the Decisions and briefing widgets run them, so this one need not.
  roots: ['<rootDir>/src'],
  testMatch: ['**/__tests__/**/*.test.ts', '**/__tests__/**/*.test.tsx'],
  setupFilesAfterEnv: ['<rootDir>/jest.setup.cjs'],
  // The wizard's email composer reaches RichTextEditor in the shared lib, which imports lexical and @lexical/* (react, rich-text, list,
  // html, link, utils, selection). A shared file resolves a bare name from ITS folder, and CI has no node_modules there, so the names
  // that are not mapped below are also searched in this package's node_modules. (A path mapper per package would bypass the packages'
  // own `exports`: `@lexical/react/ReactProviderExtension` is the file `LexicalReactProviderExtension.js`.)
  modulePaths: ['<rootDir>/node_modules'],
  moduleNameMapper: {
    '^@spaarke/ui-components/(.*)$': '<rootDir>/../../shared/Spaarke.UI.Components/src/$1',
    '^@fluentui/react-components$': '<rootDir>/node_modules/@fluentui/react-components',
    '^@fluentui/react-icons$': '<rootDir>/node_modules/@fluentui/react-icons',
    '^@fluentui/react-tabster$': '<rootDir>/node_modules/@fluentui/react-tabster',
    // One lexical for every package that imports it (see `modulePaths`).
    '^lexical$': '<rootDir>/node_modules/lexical',
    '^react$': '<rootDir>/node_modules/react',
    '^react-dom$': '<rootDir>/node_modules/react-dom',
    '^react-dom/client$': '<rootDir>/node_modules/react-dom/client',
    '^react/jsx-runtime$': '<rootDir>/node_modules/react/jsx-runtime',
  },
  transform: {
    '^.+\\.tsx?$': [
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
          types: ['jest', '@testing-library/jest-dom'],
        },
      },
    ],
  },
};
