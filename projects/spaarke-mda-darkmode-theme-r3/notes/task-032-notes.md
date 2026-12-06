# Task 032 notes - usePcfTheme hook and its adoption

Regression inventory rows: C16 (replaced in the 8 hosts; adopted in DocumentRelationshipViewer; kept in UpdateRelatedButton), C17 and C18 (not touched).

## What changed

- `src/client/shared/Spaarke.UI.Components/src/hooks/usePcfTheme.ts` (new): `usePcfTheme(context?: unknown): { theme, isDark }`. Initial state from `getEffectiveDarkMode(context)` (synchronous); `useEffect(..., [context])` returns `setupThemeListener(...)`'s cleanup. `useState`/`useEffect` only; no `ComponentFramework` type; no high contrast; no Dataverse sync. Body copied from `MatterHeaderHost.tsx` minus the high-contrast part.
- `src/pcf-safe.ts`: exports `usePcfTheme` and `UsePcfThemeResult` in the Hooks section with a one-line React 16-safe comment. Not added to `hooks/index.ts` (main barrel): no code page needs it, and code pages have `useTheme`.
- `src/hooks/__tests__/usePcfTheme.test.tsx` (new, 13 tests): first render dark/light (light for `light`, `auto`, unknown and missing); same-tab event; cross-tab `storage` event; another key ignored; new `context` object on every re-render still follows the next change; negative unmount case (both listeners removed, no state update, no `console.error`); static checks (no React 18+ API, no `ComponentFramework`, exported from `pcf-safe`). The "another key" and "new context per render" cases go beyond the listed criteria: the first proves the storage filter the cross-tab criterion depends on, the second is escalation trigger 2.
- The 8 hosts: import `usePcfTheme` from `@spaarke/ui-components/dist/pcf-safe` instead of `resolveThemeWithUserPreference` from `dist/utils/themeStorage`; `const { theme, isDark } = usePcfTheme(context)` replaces the theme `useMemo`; `colorScheme: isDark ? 'dark' : 'light'` added to the existing FluentProvider style. `useMemo` import removed where it was only used for the theme (Attachments, ConversationPanel, Timeline, TimelineRegarding); kept where `readOnly` still uses it (Actions, Connections, MessageActions, RegardingResolver). Header comment "Theme resolution (memoized off context)" updated where present.
- DocumentRelationshipViewer (C16): the theme is read inside the `DocumentRelationshipViewer` function component, so adopted. The two local helpers `resolveTheme`/`isDarkMode` were removed; `const { theme, isDark: darkMode } = usePcfTheme(context)`; `colorScheme` added to its FluentProvider (which had no style before), matching the 8.
- UpdateRelatedButton (C16): **kept as-is**. The theme is read in the class method `renderControl()` (a `StandardControl` that calls `ReactDOM.render(createElement(FluentProvider, { theme }))` on every `updateView`), not in a React function component. `UpdateRelatedButtonApp` does not own the FluentProvider, so adopting would mean restructuring the control. Its per-`updateView` resolve stays; the ribbon theme switch reloads the page.

## Versions (bumped from the current values in the files)

| Control | Before | After | Locations bumped |
|---|---|---|---|
| CommunicationActions | 1.3.28 | 1.3.29 | manifest, `index.ts` CONTROL_VERSION, solution.xml, pack.ps1 |
| CommunicationAttachments | 1.3.6 | 1.3.7 | manifest, `index.ts`, solution.xml, pack.ps1 |
| CommunicationConnections | 1.7.6 | 1.7.7 | manifest, `index.ts`, solution.xml, pack.ps1 |
| CommunicationConversationPanel | 1.18.8 | 1.18.9 | manifest, `index.ts`, solution.xml (pack.ps1 reads solution.xml) |
| CommunicationMessageActions | 1.0.7 | 1.0.8 | manifest, `index.ts`, solution.xml, pack.ps1 |
| CommunicationTimeline | 1.0.6 | 1.0.7 | manifest, `index.ts`, solution.xml, pack.ps1 |
| CommunicationTimelineRegarding | 1.0.4 | 1.0.5 | manifest, `index.ts`, solution.xml, pack.ps1 |
| RegardingResolver | 1.6.7 | 1.6.8 | manifest, `index.ts`, solution.xml, pack.ps1 |
| DocumentRelationshipViewer | 1.0.39 | 1.0.40 | manifest (version + description text), `DocumentRelationshipViewer.tsx` and `RelationshipViewerModal.tsx` CONTROL_VERSION, solution.xml, pack.ps1 |

DocumentRelationshipViewer `pack.ps1` said `1.0.38` while everything else said `1.0.39` (pre-existing drift); it is now `1.0.40` like the rest.

Manifest platform libraries are unchanged (the manifest diffs are the version line only, plus DRV's description text).

## Bundle sizes (`out/controls/<Control>/bundle.js`, production)

Before = a baseline production build of the unchanged host (`pcf-scripts build --buildMode production`, same as `build:prod` without the dist-freshness prebuild) in this worktree. After = `npm run build:prod` with the change. All builds succeeded.

| Control | Before (bytes) | After (bytes) | Delta |
|---|---|---|---|
| CommunicationActions | 888,744 | 890,166 | +1,422 |
| CommunicationAttachments | 490,458 | 491,862 | +1,404 |
| CommunicationConnections | 487,672 | 489,081 | +1,409 |
| CommunicationConversationPanel | 636,271 | 637,680 | +1,409 |
| CommunicationMessageActions | 704,640 | 706,067 | +1,427 |
| CommunicationTimeline | 762,936 | 764,363 | +1,427 |
| CommunicationTimelineRegarding | 760,966 | 762,393 | +1,427 |
| RegardingResolver | 485,027 | 486,434 | +1,407 |
| DocumentRelationshipViewer | 618,736 | 619,123 | +387 |

All under 5 MB; every delta about 1.4 KB or less, far under the 50 KB escalation trigger, so the `dist/pcf-safe` barrel tree-shakes (UIC is ESM with `sideEffects: false`). The after bundles contain no `forceSimulation` (barrel pull-in check) and no `react.transitional.element` (React 19 runtime).

The committed `Solution/Controls/*/bundle.js` files are not refreshed here; `pack.ps1` copies the built bundle at deploy time (task 045).

## Tests

- UIC: `npx jest src/hooks/__tests__/usePcfTheme.test.tsx src/utils/__tests__/pcfBundleReactRuntime.guard.test.ts`: 2 suites, 21 tests passed. Proof the tests bite: with the effect not returning the cleanup, 1 test fails (the unmount case); with no subscription, 4 fail (the live cases). Restored afterwards.
- UIC `npm run build` (tsc): passed; `dist/pcf-safe.js` and `.d.ts` export `usePcfTheme`.
- Control jest suites after the change: CommunicationActions 8/43 passed; CommunicationAttachments 5/55; CommunicationConnections 5/57; CommunicationMessageActions 1/12; CommunicationTimeline 1/10; CommunicationTimelineRegarding 1/16; DocumentRelationshipViewer 4/55; CommunicationConversationPanel 5/43; RegardingResolver 3 suites, 150 passed, **1 failed** (below).
- No control test imports a host file, so no jest mapping or shim change was needed.

### Pre-existing failure, not caused by this task

`RegardingResolver/__tests__/RegardingResolverApp.test.tsx` "Labels use OOB-parity styling (12px, weight 400, color #616161)" expects the computed label colour to be `#616161`/`rgb(97, 97, 97)`; it is now `""`. Task 013 (commit 7703b966cc) replaced the hex label colour in `regardingRowStyles.ts` with a Fluent token, and the test was not updated. The test renders `RegardingResolverApp`, not the host this task changed. Per the escalation trigger it is reported, not fixed here; it needs filing (`/project-defer-issue-tracking`) or a test update under task 013.

## For the main session

- CAPABILITY-INDEX row 26 (`.claude/` is main-session only). Proposed replacement row:

  `| 26 | Resolve light/dark theme in a code page or PCF | theme, dark mode, Fluent theme, theme sync, PCF theme, live theme | `src/client/shared/Spaarke.UI.Components/src/utils/themeStorage.ts`; PCF: `src/client/shared/Spaarke.UI.Components/src/hooks/usePcfTheme.ts` | `resolveCodePageTheme`, `setupCodePageThemeListener`; PCF: `usePcfTheme` (from `@spaarke/ui-components/dist/pcf-safe`) | `.claude/adr/ADR-021-fluent-design-system.md` | Code page: call `resolveCodePageTheme()` at startup and `setupCodePageThemeListener` for changes. PCF host: `const { theme, isDark } = usePcfTheme(context)` and set `colorScheme` on the FluentProvider. How-to: `.claude/patterns/ui/fluent-v9-theming.md` |`

- Deploy list for task 045 (`/pcf-deploy`, solution ZIP): CommunicationActions 1.3.29, CommunicationAttachments 1.3.7, CommunicationConnections 1.7.7, CommunicationConversationPanel 1.18.9, CommunicationMessageActions 1.0.8, CommunicationTimeline 1.0.7, CommunicationTimelineRegarding 1.0.5, RegardingResolver 1.6.8, DocumentRelationshipViewer 1.0.40. Import graph: the only other `dist/pcf-safe` importer is `CommunicationConversationPanel/ConversationModal.tsx` (already listed); no other PCF bundles the barrel, so no further rebuild is needed for the barrel change.
- `<ui-tests>` were not run (task 046 runs them on dev).

## Main-session review (2026-11-30)

- Hook, `pcf-safe` export and the RegardingResolver host diff reviewed: match the POML contract.
- CAPABILITY-INDEX row 26 replaced with the text above.
- RegardingResolver "OOB-parity styling" test: fixed here (task 013 had moved the label colour to `tokens.colorNeutralForeground3` without updating it). jsdom cannot resolve a CSS variable, so the test now asserts the shared `regardingRowStyles.fieldLabel.color` is the token. Passes.
