/**
 * Jest configuration for CommunicationMessageActions PCF.
 *
 * Tests the pure host-context / mode-resolution helper (`hostContext.ts`) in isolation
 * (mirrors CommunicationActions/composerPrefill.test.ts), and what the App passes to the shared compose box
 * (mirrors CommunicationConversationPanel's ConversationModal.attachments.test.tsx).
 */
module.exports = {
  preset: 'ts-jest',
  testEnvironment: 'jsdom',
  roots: ['<rootDir>'],
  testMatch: ['**/__tests__/**/*.test.{ts,tsx}'],
  moduleNameMapper: {
    '\\.(css|less|scss|sass)$': 'identity-obj-proxy',
    // @spaarke/auth's dist is ESM, and hostContext.ts reaches it through the shared pcf-host barrel (#3096).
    '^@spaarke/auth$': '<rootDir>/../../shared/Spaarke.Auth/src/index.ts',
    '^@spaarke/auth/publicConfigReader$': '<rootDir>/../../shared/Spaarke.Auth/src/publicConfigReader.ts',
    // One copy of React and Fluent for the App, the shared pcf-host source and the feature-flag reader.
    '^react$': '<rootDir>/node_modules/react',
    '^react-dom$': '<rootDir>/node_modules/react-dom',
    '^react/(.*)$': '<rootDir>/node_modules/react/$1',
    '^react-dom/(.*)$': '<rootDir>/node_modules/react-dom/$1',
    '^@fluentui/react-components$': '<rootDir>/node_modules/@fluentui/react-components',
    // The feature-flag reader is exercised for real, from source (its dist is ESM).
    '^@spaarke/ui-components/dist/services/publicFeatureFlags$':
      '<rootDir>/../../shared/Spaarke.UI.Components/src/services/publicFeatureFlags.ts',
  },
  setupFilesAfterEnv: ['<rootDir>/jest.setup.ts'],
  transform: {
    // The App imports the gitignored `./generated/ManifestTypes`, so its type check is left to the PCF build.
    '^.+\\.tsx?$': [
      'ts-jest',
      { tsconfig: 'tsconfig.json', diagnostics: { exclude: ['**/CommunicationMessageActionsApp.tsx'] } },
    ],
  },
  moduleFileExtensions: ['ts', 'tsx', 'js', 'jsx', 'json'],
};
