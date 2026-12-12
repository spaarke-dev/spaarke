/**
 * Jest configuration for CommunicationMessageActions PCF.
 *
 * Tests the pure host-context / mode-resolution helper (`hostContext.ts`) in isolation
 * (mirrors CommunicationActions/composerPrefill.test.ts).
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
  },
  setupFilesAfterEnv: ['<rootDir>/jest.setup.ts'],
  transform: {
    '^.+\\.tsx?$': ['ts-jest', { tsconfig: 'tsconfig.json' }],
  },
  moduleFileExtensions: ['ts', 'tsx', 'js', 'jsx', 'json'],
};
