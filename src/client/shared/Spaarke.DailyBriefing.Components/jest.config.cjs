/**
 * Jest configuration for @spaarke/daily-briefing-components.
 *
 * R2 task 019 / NFR-05: Adds Jest test infrastructure for the split hooks
 * (originally `useBriefingNotifications`, `useBriefingPreferences`,
 * `useBriefingActions`; the first and third were deleted as dead code by
 * ontology-platform-r1 task 010 / C-1, 2026-10-03 — `useBriefingPreferences`
 * remains) + smoke test mounting `DailyBriefingApp` with mocked `Xrm` and
 * asserting the BFF `/narrate` call fires with a non-empty payload.
 *
 * Mirrors `@spaarke/auth` Jest setup (the canonical Jest pattern in
 * `src/client/shared/`). Smart Todo's __tests__ folder is intentionally
 * dependency-free smoke functions and is NOT the pattern here.
 *
 * Setup:
 *   - `testEnvironment: 'jsdom'` so React Testing Library can mount components.
 *   - `ts-jest` to compile `.ts` / `.tsx` test files using the package tsconfig.
 *   - `testMatch` picks up `test/**\/*.test.{ts,tsx}` (mirrors task POML's
 *     `test/` directory choice).
 *   - `@spaarke/auth` is module-mapped to a local mock so smoke tests don't
 *     need MSAL/window-globals; per-test calls override with `jest.mock(...)`.
 */
/** @type {import('jest').Config} */
module.exports = {
  testEnvironment: "jsdom",
  transform: {
    "^.+\\.tsx?$": [
      "ts-jest",
      {
        tsconfig: "tsconfig.test.json",
        diagnostics: { ignoreCodes: [151001] },
      },
    ],
  },
  testMatch: ["<rootDir>/test/**/*.test.ts", "<rootDir>/test/**/*.test.tsx"],
  moduleFileExtensions: ["ts", "tsx", "js", "jsx", "json"],
  moduleNameMapper: {
    // Route the `@spaarke/auth` peer dep to a local test stub so smoke
    // tests don't need MSAL/window-globals to construct the package.
    "^@spaarke/auth$": "<rootDir>/test/__mocks__/spaarke-auth.ts",
    "^@spaarke/ui-components/services$":
      "<rootDir>/test/__mocks__/spaarke-ui-components-services.ts",
    "^@spaarke/ui-components$":
      "<rootDir>/test/__mocks__/spaarke-ui-components.tsx",
    // task 098: the dependency-free `dateLocal` module runs for real (deep import; no mock).
    "^@spaarke/ui-components/utils/dateLocal$":
      "<rootDir>/../Spaarke.UI.Components/src/utils/dateLocal.ts",
    // #3100: `types/notifications.ts` re-exports the shared result helpers (import-free) — runs for real.
    "^@spaarke/ui-components/utils/result$":
      "<rootDir>/../Spaarke.UI.Components/src/utils/result.ts",
    // task 092, 2026-10-04 — `legalWorkspaceSectionRegistry.test.ts` imports
    // `sectionRegistry.ts`, whose `composeEditor.registration.ts` section
    // imports `@spaarke/compose-components` (not otherwise a dependency of
    // this package). Same stub-for-type-checking pattern as the entries above.
    "^@spaarke/compose-components$":
      "<rootDir>/test/__mocks__/spaarke-compose-components.tsx",
    "^@spaarke/ai-widgets$":
      "<rootDir>/test/__mocks__/spaarke-ai-widgets.tsx",
    // ip-module task 041: the entity-view widget deep import of `ip.registration.ts` (same stand-in file).
    "^@spaarke/ai-widgets/widgets/workspace/DataverseEntityViewWidget$":
      "<rootDir>/test/__mocks__/spaarke-ai-widgets.tsx",
    // rules-engine task 609: the same for `docketing.registration.ts`.
    "^@spaarke/ai-widgets/widgets/workspace/DocketingWidget$":
      "<rootDir>/test/__mocks__/spaarke-ai-widgets.tsx",
    // task 081 round 6 (R5-3): the Code Page handler under test
    // (solutions/DailyBriefing/src/browsePlaybooks.ts) imports this package by
    // name; a package-only install (CI) has no link for it. Resolve to source,
    // mirroring package.json "exports" ("./utils" -> "./src/utils/index.ts").
    "^@spaarke/daily-briefing-components/(.*)$": "<rootDir>/src/$1/index.ts",
    // C-9 (task 052): the test mock re-exports the REAL RowActionMenu from @spaarke/ui-components SOURCE. Dedupe React and
    // Fluent v9 so that source shares this package's instances (otherwise "Invalid hook call" / two tabster cores).
    "^react$": "<rootDir>/node_modules/react",
    "^react/(.*)$": "<rootDir>/node_modules/react/$1",
    "^react-dom$": "<rootDir>/node_modules/react-dom",
    "^react-dom/(.*)$": "<rootDir>/node_modules/react-dom/$1",
    "^@fluentui/react-components$":
      "<rootDir>/node_modules/@fluentui/react-components",
    "^@fluentui/react-icons$": "<rootDir>/node_modules/@fluentui/react-icons",
    "^@fluentui/react-tabster$":
      "<rootDir>/node_modules/@fluentui/react-tabster",
    "^@fluentui/react-tabster/(.*)$":
      "<rootDir>/node_modules/@fluentui/react-tabster/$1",
    "^tabster$": "<rootDir>/node_modules/tabster",
  },
  setupFilesAfterEnv: ["<rootDir>/test/jest.setup.ts"],
  // Coverage thresholds left empty in the initial 0.1.0 release — NFR-05
  // requires test existence + a measurable report, not a hard floor.
  collectCoverageFrom: [
    "src/hooks/useBriefingRender.ts",
    "src/hooks/useBriefingPreferences.ts",
    "src/components/DailyBriefingApp.tsx",
  ],
  // jsdom polyfills (window.matchMedia is referenced by Fluent v9 in some paths).
  testPathIgnorePatterns: ["/node_modules/", "/dist/"],
};
