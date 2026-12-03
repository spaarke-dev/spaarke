# Task 011 notes - CSS color-scheme follows the resolved theme

Spec FR-06, finding F5. Status: implemented, uncommitted (wave run; main session commits and flips TASK-INDEX).

## What changed (UIC = src/client/shared/Spaarke.UI.Components)
- `utils/themeStorage.ts`: new `applyColorScheme(isDark, root?)` (default root `document.documentElement`; no-op without `document`; try/catch, never throws). Exported through `utils/index.ts` (`export * from './themeStorage'`) with no further edit.
- `hooks/useTheme.ts`: effect keyed on `themeMode` (mount, `setDarkLightMode`, listener all flow through it).
- `utils/useWizardPageBootstrap.ts`: effect keyed on `theme` (`theme === webDarkTheme`).
- `components/DataGrid/DataGridPageShell.tsx`: effect keyed on `resolvedTheme`, skipped when an explicit `theme` prop is set.
- `utils/__tests__/colorScheme.test.ts`: 12 tests.

## Verification
- Fail before / pass after: with the three hook/shell files restored to HEAD, 7 of 12 tests fail (all useTheme, bootstrap and shell tests); the 4 helper tests and the explicit-theme negative case pass by design. With the change: 12/12.
- `themeStorage.test.ts` passes unmodified (61 tests in that file; resolution unchanged).
- The "document undefined" branch of `applyColorScheme` is not in the committed test: jsdom's `document` is non-configurable. It was verified once with a throwaway `@jest-environment node` test (passed, then deleted). The committed suite covers the never-throws path with a root whose style setter throws, and a detached root.
- Suites `src/hooks src/components/DataGrid src/utils`: 66 of 72 suites pass. The 6 failures (relativeTime, dateLocal x3, dateOnlyColumns.tz, useDocumentActions) are in files this task does not touch; they appeared under a borrowed-node_modules harness (this worktree has no node_modules and no install is allowed in the wave) and were not re-run on a clean baseline. Main session: confirm on the full run.
- Test harness note: jest ran from another worktree's node_modules through a scratch config (not committed). `npm run build` not run (wave rule).

## Deviations / findings
1. `useTheme` derives isDark from `themeMode` (stored preference) per the task constraint. `themeMode` ignores the URL-flag and navbar tiers of `resolveCodePageTheme`, so if nothing is stored and the page resolves dark from `flags=themeOption=dark` or the navbar, the Fluent theme is dark while color-scheme stays light. The other two paths use `theme === webDarkTheme` and do not have this gap. Suggest task 021 (which edits useTheme next) switches the effect to `theme === webDarkTheme`; it is a one-line change and the useTheme tests still hold.
2. No path runs inside a PCF: grep of `src/client/pcf` for useTheme/ThemeToggle finds nothing, so escalation trigger 2 does not fire.

## Step 6 - code pages that resolve the theme directly (still lack color-scheme)
Using `resolveCodePageTheme` / `setupCodePageThemeListener` and none of the three updated paths:
- src/solutions: AllDocuments (App.tsx), CommunicationReconciliation, DailyBriefing, EmailPage, FindSimilarCodePage, NavigatorPane (App.tsx, NavigatorBody.tsx), Notepad, SmartTodo, SpaarkeAi (App.tsx, the Console, hot path), SummarizeFilesWizard, _ebilling-shared/codePageBootstrap.ts (used by InvoiceFiles/InvoiceReview/RuleReview/ApExport style pages), plus ThemeProvider.ts in CalendarSidePane, EventDetailSidePane, EventsPage, LegalWorkspace, Reporting, SpeAdminApp, WorkspaceLayoutWizard; Reporting/styles/globalStyles.ts.
- src/client/code-pages: DocumentRelationshipViewer, PlaybookBuilder, SemanticSearch (providers/ThemeProvider.ts).
Pages reachable from sitemaps among these stay light until tasks 013/030/042 or a per-page edit; per the POML trigger, none edited here. Filing through `/project-defer-issue-tracking` (notes/defer-issues.md plus a GitHub issue) is left to the main session since this agent may not touch the index or create issues in a wave: recommended issue "Code pages that resolve the theme directly do not set color-scheme" listing the above.

## Bundling consumers of the changed files (task 045 rebuild list)
- useWizardPageBootstrap: CreateEventWizard, CreateInvoiceWizard, CreateMatterWizard, CreateProjectWizard, CreateReportCardWizard, CreateTodoWizard, CreateWorkAssignmentWizard, PlaybookLibrary, RecordFamily.
- DataGridPageShell: EventsPage, sprk_communicationspage, sprk_invoicespage, sprk_kpiassessmentspage, external-spa (GridWidgetBody).
- useTheme (ui-components): LegalWorkspace (LegalWorkspaceApp, bundled into the Console), sprk_communicationconversationpage, ThemeToggle (SpaarkeAi, LegalWorkspace, external-spa AppHeader). office-addins has its own useTheme; unaffected.
- Any bundle of `@spaarke/ui-components` that re-exports these (every UIC consumer) picks up `applyColorScheme`, but only the paths above call it.

## Main-session change after review (2026-11-29)
The per-hook approach left FR-06 unmet: about 25 code pages call `resolveCodePageTheme` directly (Step 6 list) and got no `color-scheme`. And finding 1 (useTheme keyed on `themeMode`) could set light while the page rendered dark.
- `resolveCodePageTheme()` now calls `applyColorScheme(theme === webDarkTheme)` on its own result. Every code page gets it on load, and on every change through `setupCodePageThemeListener`, which re-resolves through it. No PCF calls this resolver (grep of `src/client/pcf`), so no PCF host document is touched.
- The three hook/shell effects are removed: `useTheme.ts`, `useWizardPageBootstrap.ts`, `DataGridPageShell.tsx` are back to HEAD. The shell's explicit-theme case still leaves `color-scheme` alone, because `explicitTheme ?? resolveCodePageTheme()` never calls the resolver.
- Tests added to `colorScheme.test.ts`: a page that calls only the resolver and the listener; `useTheme` with nothing stored and the URL dark flag (fails under the old `themeMode` effect).
- The Step 6 list no longer needs a defer issue: the `ThemeProvider.ts` copies and `_ebilling-shared/codePageBootstrap.ts` all call the shared `resolveCodePageTheme`, so they are covered too.
- Task 020 rewrites the resolver body: keep the `applyColorScheme` call in the exported wrapper.

rework: 1 task 011 (main-session review, FR-06 coverage)
