# Task 023 notes: theme module robustness

Spec refs: FR-13, NFR-03. Status of work: implemented, verified, not committed.

## 1. Step 1 grep result (no escalation)

Pattern: `detectThemeFromHost|detectTheme\b|isDarkMode\(|IThemeContext|themeDetection` across `src/` (excluding node_modules, dist, bin, obj, office-addins), plus a multi-line-import check of every file that mentions the names and also imports `@spaarke/ui-components`.

| Where | What it is | Caller of the UIC export? |
|---|---|---|
| `Spaarke.UI.Components/src/utils/themeDetection.ts`, `__tests__/themeDetection.test.ts` | the module and its test | n/a (deleted) |
| `utils/xrmContext.ts`, `__tests__/xrmContext.test.ts` | `detectThemeFromHost` and its test block | n/a (deleted) |
| `utils/index.ts:15` | barrel export | n/a (removed) |
| `Spaarke.UI.Components/jest.config.js` | `collectCoverageFrom` entry `src/utils/themeDetection.ts` | n/a (entry removed, see deviations) |
| `code-pages/SemanticSearch/src/providers/ThemeProvider.ts` (+ `index.tsx`) | its own local `detectTheme()` | no (consumer-local) |
| `pcf/VisualHost/control/providers/ThemeProvider.ts` | its own local `isDarkMode()` | no (consumer-local) |
| `RichTextEditor`, `DocumentRelationshipViewer` (code page and PCF), `RelatedDocumentCount`, `SemanticSearchControl` | an `isDarkMode` prop or local variable | no (not a function import) |

Result: no caller of the UIC `detectThemeFromHost`, `detectTheme`, `isDarkMode` or `IThemeContext` outside UIC tests. Neither escalation trigger fired (the second one: external-spa and UIC build, see section 4).

## 2. Changes

`themeStorage.ts` (LF file; line endings kept):
- Every `localStorage` read and write is in try/catch: `getUserThemePreference` (light), `getDisplaySizePreference` (default), `getThemeChangedAt` (already guarded by 021), `storeThemePreference` (theme + stamp writes in one try; the change event is dispatched either way), `setDisplaySizePreference` (event still dispatched).
- `syncThemeFromDataverse` and `persistThemeToDataverse` validate `userId` with the existing `normalizeRecordRef('systemuser', userId)` (imported from `./guid`; no new GUID helper). Invalid: no WebApi call, one warn `[Spaarke.Theme] Theme <sync|persist> failed: invalid user id` (the value is not in the text). Valid: the normalised bare lower-case id goes into the filter and the create's `@odata.bind`.
- A failed query, update or create is caught and logs exactly one `console.warn` with the `[Spaarke.Theme]` prefix and the error message (any GUID in the text replaced by `[id]`, so the user id never reaches the log). The local value is kept. There is no separate timeout code in these functions: a timeout surfaces as a rejection of the `webApi` call and takes the same path.
- Signatures of both functions unchanged (`useTheme` and its tests stay green).

Deleted: `utils/themeDetection.ts`, `utils/__tests__/themeDetection.test.ts`, `detectThemeFromHost` + its JSDoc in `utils/xrmContext.ts`, its import and `describe` block in `utils/__tests__/xrmContext.test.ts`, the barrel line in `utils/index.ts`. `ThemeMode` in `types/DatasetTypes.ts` untouched (`git diff` empty).

`src/client/webresources/js/sprk_ThemeMenu.js` (owner-sanctioned addition, plain ES5, CRLF kept): the `STORAGE_KEY` `setItem` in `setTheme` is in try/catch; the `getItem` in `isSelected` and in `init` now goes through one small `getStoredTheme()` (try/catch, light on failure). 021's persist-before-reload order and 022's `Spaarke.Theme.buildThemeUrl` are unchanged. Copied byte-identically to `src/dataverse/solutions/SpaarkeMaster/WebResources/sprk_ThemeMenu.js` (`cmp` clean; ArchTests `WebResourceMirrorParity` passes).

Tests:
- `utils/__tests__/themeStorage.test.ts`: two new describe blocks (blocked storage; userId validation and one warn).
- `src/__tests__/themeMenuBlockedStorage.test.ts` (new, injects the real script like `themeMenuUrlParity.test.ts`): `init`, `setTheme`, `isSelected` with `getItem`/`setItem` throwing.

## 3. Deviations and test-scope justifications

- `jest.config.js` (UIC): removed the `collectCoverageFrom` line `'src/utils/themeDetection.ts'`. Not in the POML file list; a one-line dangling reference to the deleted module.
- `jest` output for the existing `useTheme.test.tsx` now prints two `[Spaarke.Theme] ... failed` warns (those tests reject on purpose). Harmless; tests still pass. Not edited (021's file).
- Test cases beyond the named acceptance list, each one line:
  - non-string `userId` (undefined): the runtime-JS caller case behind `normalizeRecordRef` taking `unknown`; one case, shared table.
  - sync that wins while storage is blocked: proves the `storeThemePreference` guard (no throw, no warn, event still dispatched), which the acceptance list only covers for the two setters.
  - rejection that is not an `Error` (string): the warn helper has a second branch for it.
  - rejected query text containing the user id: proves "no error text includes the user id".
  - successful sync and persist log nothing: guards against a warn on the happy path.
  - ThemeMenu `setTheme` dispatches the event and `isSelected` returns light under blocked storage: the same NFR-03 contract applied to the web resource.
- Fail-before proof: the pre-change `themeStorage.ts` and `sprk_ThemeMenu.js` copied back from `HEAD`, the two new suites run: 26 failed, 76 passed; restored from a scratch copy.

## 4. Verification

See the final report (counts).

## 5. Bundling consumers for task 045 (re-derived from the import graph)

No consumer needs a code change (nothing used a deleted export). A rebuild is needed only to pick up the new `themeStorage.ts` behaviour. Every project that imports `@spaarke/ui-components` bundles the module; those that import `utils/themeStorage` directly (grep `themeStorage`, outside UIC):

- code pages: `code-pages/SemanticSearch`
- PCF: `CommunicationConversationPanel`, `MatterHeader`, `RecordHeader`, `RelatedDocumentCount`, `ScopeConfigEditor`, `SemanticSearchControl`, `SpeDocumentViewer`, `TrackingFieldTrio`, `VisualHost`
- solutions: `CalendarSidePane`, `DocumentUploadWizard`, `EventDetailSidePane`, `EventsPage`, `LegalWorkspace`, `Notepad`, `Reporting`, `SpeAdminApp`, `WorkspaceLayoutWizard`
- `external-spa` (`TeamsHostAdapter`, theme tests)
- web resource (not a bundle): `sprk_ThemeMenu.js` (deploys as is)

Barrel-only importers of `@spaarke/ui-components` (bundle `themeStorage` through the barrel; tree-shaking decides what ships): `code-pages/DocumentRelationshipViewer`, `PlaybookBuilder`; PCF `CommunicationActions`, `CommunicationAttachments`, `CommunicationConnections`, `CommunicationMessageActions`, `CommunicationTimeline`, `CommunicationTimelineRegarding`, `DocumentRelationshipViewer`, `EmailProcessingMonitor`, `RegardingResolver`, `UpdateRelatedButton`; `src/client/widgets/*`; `src/client/shared/Spaarke.*` libraries; solutions `AllDocuments`, `ApExport`, `CommunicationReconciliation`, `DailyBriefing`, `EmailPage`, `FindSimilarCodePage`, `InvoiceFiles`, `InvoiceReview`, `NavigatorPane`, `PlaybookLibrary`, `RecordFamily`, `RecordProcedures`, `RuleReview`, `SmartTodo`, `SpaarkeAi`, the `Create*Wizard` pages, `SummarizeFilesWizard`, `sprk_*page` solutions, `EventCommands`; office-addins (via `shared`). Task 045 should treat the first list as required and the second as "rebuild if the surface ships theme code".

## Main-session review and quality gates (2026-11-30)

- Code review (Step 9.5): no F-class finding in the task's code. Every `localStorage` access in `themeStorage.ts` is guarded; the change events dispatch outside the try; sync and persist validate `userId` with the shared `normalizeRecordRef` and log one GUID-free warn on failure.
- Fixed here (F2, docs contradicting code): four docs still named the deleted detectors or the old cascade. Updated:
  - both ADR-006 copies: the code-page entry example uses `resolveCodePageTheme()` instead of `detectTheme()`;
  - `docs/architecture/shared-ui-components-architecture.md`: utils row, PCF theming flow (`usePcfTheme`, stored choice only) and code-page theming flow (stored choice, `useTheme` sync, MDA-only `applyMdaTheme`);
  - `docs/guides/SHARED-UI-COMPONENTS-GUIDE.md`: the `themeDetection` row removed.
  A `git grep` of `docs` and `.claude` for `detectTheme`, `detectThemeFromHost` and `themeDetection` now finds nothing.
- Known limit (K2): with storage blocked, choosing Dark in the ribbon reloads once with the flag, then `init` reads light and removes it again. One round trip, no loop; it fails closed to light, which is the NFR-03 rule.
- ADR check: clean. ADR-012 public-API removal: no consumer outside UIC tests (step 1 grep); external-spa builds. ADR-006 revision 2.2: the ribbon change only guards storage.
- SemanticSearch code page keeps its local `detectTheme` (`providers/ThemeProvider.ts`): out of scope per the POML (task 050 baselines consumer wrappers).
- Full UIC jest after the docs fixes: 8,070 of 8,075 under full-suite load; the 5 failures (DecisionWizard email step, EmailComposer focus and send-failure, ConversationWorkspace send-failure modals) do not touch theme code and pass alone, 78 of 78: load flakes.

rework: none task 023
