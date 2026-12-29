/**
 * Jest configuration for CommunicationConversationPanel PCF.
 *
 * Tests the pure host-context / regarding-resolution helper (`hostContext.ts`),
 * the pure preview-bounding model (`previewModel.ts`), and the compact preview
 * component (`ConversationPreview.tsx`) in isolation (mirrors
 * CommunicationTimelineRegarding/jest.config.js).
 *
 * `@spaarke/ui-components` is mapped to the built `dist/` bundle so the shared
 * ConversationView / ConversationWorkspace / MessageQuickView / read-API /
 * mapping helpers resolve at test time exactly as they do at build time — the
 * PCF never re-implements any of them (NFR-06).
 */
module.exports = {
  preset: 'ts-jest',
  testEnvironment: 'jsdom',
  roots: ['<rootDir>'],
  testMatch: ['**/__tests__/**/*.test.{ts,tsx}'],
  moduleNameMapper: {
    '\\.(css|less|scss|sass)$': 'identity-obj-proxy',
    // Force ONE copy of React + Fluent so the shared-lib source (resolved via the
    // shim below) and this PCF's test share a single React/Fluent context —
    // otherwise the shared lib's nested react copy yields "Cannot read
    // properties of null (reading 'useContext')".
    '^react$': '<rootDir>/node_modules/react',
    '^react-dom$': '<rootDir>/node_modules/react-dom',
    '^react/(.*)$': '<rootDir>/node_modules/react/$1',
    '^react-dom/(.*)$': '<rootDir>/node_modules/react-dom/$1',
    '^@fluentui/react-components$': '<rootDir>/node_modules/@fluentui/react-components',
    '^@fluentui/react-icons$': '<rootDir>/node_modules/@fluentui/react-icons',
    // The shared lib ships ESM-only dist; map to a thin TS-source shim so the
    // REAL shared code (buildTimeline / mapRegardingReadResultToGroups /
    // MessageQuickView) is exercised via ts-jest (NFR-06 — no behavioral mock).
    '^@spaarke/ui-components$':
      '<rootDir>/CommunicationConversationPanel/__tests__/uiComponentsShim.ts',
    // The pcf-safe entry (`@spaarke/ui-components/dist/pcf-safe` — the ADR-012 PCF
    // deep-import form; webpack node-resolves the built `dist/pcf-safe.js`). Jest
    // has no tsconfig-paths support, so map it to a thin source shim that
    // re-exports the REAL SprkModal — the ConversationModal transform test
    // (task 070 / FR-08) exercises the actual Fluent Dialog envelope.
    '^@spaarke/ui-components/dist/pcf-safe$':
      '<rootDir>/CommunicationConversationPanel/__tests__/pcfSafeShim.ts',
    // Task 012: the ESM-only deep dist imports ConversationModal uses for message attachments, and `@spaarke/auth`
    // (imported by the shared attachment hooks), map to inert shims; the attachments test overrides each. One shim
    // file per specifier: jest keys `jest.mock` by the resolved path, so a shared file would make the mocks collide.
    '^@spaarke/ui-components/dist/components/FilePreview/RichFilePreviewDialog$':
      '<rootDir>/CommunicationConversationPanel/__tests__/richFilePreviewDialogShim.ts',
    '^@spaarke/ui-components/dist/components/EmailComposer$':
      '<rootDir>/CommunicationConversationPanel/__tests__/emailComposerShim.ts',
    '^@spaarke/ui-components/dist/utils/openInDesktopApp$':
      '<rootDir>/CommunicationConversationPanel/__tests__/openInDesktopAppShim.ts',
    '^@spaarke/auth$': '<rootDir>/CommunicationConversationPanel/__tests__/authShim.ts',
    // Task 012: the deep dist import of the BFF public feature-flag reader maps to its REAL source (its own
    // import, `@spaarke/auth/publicConfigReader`, resolves to the real package and must stay unmapped), so the attachments test exercises the actual `/api/config` read against a stubbed `fetch`.
    '^@spaarke/ui-components/dist/services/publicFeatureFlags$':
      '<rootDir>/../../shared/Spaarke.UI.Components/src/services/publicFeatureFlags.ts',
    // #2908: the deep dist import of the open-request launcher maps to its REAL source (plain DOM, no React).
    '^@spaarke/ui-components/dist/utils/conversationPanelLaunch$':
      '<rootDir>/../../shared/Spaarke.UI.Components/src/utils/conversationPanelLaunch.ts',
  },
  setupFilesAfterEnv: ['<rootDir>/jest.setup.ts'],
  transform: {
    // The App imports `./generated/ManifestTypes` (gitignored, written by pcf-scripts at build time), so its type check
    // is skipped here; `npm run build:prod` type-checks it.
    '^.+\\.tsx?$': [
      'ts-jest',
      { tsconfig: 'tsconfig.json', diagnostics: { exclude: ['**/CommunicationConversationPanelApp.tsx'] } },
    ],
  },
  moduleFileExtensions: ['ts', 'tsx', 'js', 'jsx', 'json'],
};
