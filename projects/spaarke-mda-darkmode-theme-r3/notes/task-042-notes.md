# Task 042 notes: Light/Dark toggle on full-page code pages

Spec FR-19, Success Criterion 1. Status: implemented for 8 of 10 sitemap pages, uncommitted. 2 pages escalated (no reliable full-page signal). The page list and per-page signals are in `custom-page-list.md`.

## 1. Page list result

10 sitemap code pages (limit 15, so trigger 1 did not fire): 8 wired, 2 escalated (POML trigger 2): `sprk_dailyupdate` and `sprk_smarttodo`.
- The live sitemap GET was not run (the brief forbids Dataverse calls). Source/live drift is unverified: task 046 should diff the live sitemap against `custom-page-list.md`.
- `sprk_communicationspage`, `sprk_invoicespage`, `sprk_kpiassessmentspage` (named in the POML as `DataGridPageShell` consumers) are not sitemap pages. Each is a drill-through dialog, form tab or deep link, so none has a sitemap full-page run. They are unchanged; `showThemeToggle` is not passed. This differs from the POML's modify list: those three files would only ever pass `false`, which is the default.
- Trigger 3 (App.tsx needing more than the strip) did not fire: the Console edit is the strip, its import, one derived boolean and comments.

## 2. Changes

| File | Change |
|---|---|
| `Spaarke.UI.Components/src/components/DataGrid/DataGridPageShell.tsx` | Optional `showThemeToggle?: boolean` (default false). True renders `ThemeToggle` in a right-aligned strip (`datagrid-theme-strip`) above the grid, inside the existing FluentProvider. False or omitted renders the grid exactly as before (no wrapper). |
| `.../DataGrid/__tests__/DataGridPageShell.themeToggle.test.tsx` (new) | 3 tests: shown once above the grid when true; absent when false; absent when omitted. |
| `SpaarkeAi/src/App.tsx` (hot path) | `ThemeToggle` import; `isFullPage` (no launch props); the `scaleBar` strip restored above `layoutShell`, holding `ThemeToggle` only. `DisplaySizeMenu` stays removed (comment updated). No change to `ThreePaneShell`, `useTheme(themeSync)` or the provider tree. |
| `EventsPage/src/App.tsx` | `showThemeToggle={isFullPage}`; `isFullPage = mode === null && parentContext === undefined`. |
| `EmailPage/src/main.tsx` | Strip above the workspace when `!launch.compose && !launch.initialSelectedId`. |
| `CommunicationReconciliation/src/main.tsx` | Strip above the workspace (no embedded run exists). |
| `Reporting/src/App.tsx` | Toggle in the page header, right of `ReportingToolbar` (toolbar and toggle in a `headerRight` group). |
| `RuleReview/src/main.tsx` | Strip above the page when there is no `ruleSetId` and no `data` envelope. |
| `SpeAdminApp/src/components/layout/AppShell.tsx` | Toggle in the app header after the version text (no embedded run exists). |
| `client/code-pages/SemanticSearch/src/App.tsx`, `index.tsx` | `showThemeToggle` prop; toggle at the right end of the command bar. `index.tsx` passes true only with no `data` envelope and no parsed launch parameter. Deep import `@spaarke/ui-components/components/ThemeToggle` (the barrel is avoided on this page, ADR-012 comment in `ThemeProvider.ts`). |
| `SemanticSearch/jest.config.js` | File-scoped mappings for the ThemeToggle deep import and `@fluentui/react-icons` (the page's App tests failed to resolve the new import without them). |

All strips use the same shape as the Console `scaleBar` (right-aligned, `tokens.spacingHorizontalS` / `spacingVerticalXXS`). Fluent v9 tokens only; no hex, rgb or named colour, no `prefers-color-scheme`, no `window.top !== window` (checked by grep of the diff).

## 3. Embedded signals (summary)

Sitemap entries all have `PassParams="false"`, so a sitemap launch has no launch data. Pages that also have in-app launchers hide the toggle on any launch data (Console props, Events `mode` or parent id, Email compose or record id, Rule Review `ruleSetId` or `data`, Semantic Search `data` or parsed params). Pages with no embedded launcher (Reconciliation, Reporting, SPE Admin) show it always. Detail and evidence per page: `custom-page-list.md`.

## 4. Escalations (owner decision needed before these two pages get the toggle)

1. `sprk_dailyupdate`: `useDailyDigestAutoPopup` opens the same web resource in a `target: 2` dialog with no data, indistinguishable from the sitemap launch.
2. `sprk_smarttodo`: LegalWorkspace `useSmartToDoBridge.onOpenTodo()` with no id opens it in a dialog with no data; `useLaunchContext()` is then `undefined`, as for the sitemap. Its header is also the shared `Header` in `Spaarke.SmartTodo.Components`.

Options: (a) add `mode=dialog` to the dialog launchers (LegalWorkspace and Console files, outside this task's list); (b) approve a page-local check that the top window URL names this web resource (`pagetype=webresource&webresourceName=...`, the one value that differs between a sitemap launch and a dialog), unverified until run on dev.

## 5. Verification

| Check | Result |
|---|---|
| New test, old shell restored (`git show HEAD:` copy) | 1 failed (toggle with `showThemeToggle` true), 2 passed (the two negatives pass vacuously on the old shell). `failbefore` run 2026-11-30 12:48 |
| New test, new shell | 3 passed |
| UIC `npx jest src/components/DataGrid` | 28 suites, 307 tests passed |
| UIC `npm run build` (`tsc`) | exit 0, no output |
| SemanticSearch `npx jest` (full) | 22 suites, 534 tests passed (App tests failed on the new import until the jest mapping was added) |
| `npm run build` per changed page | exit 0 for SpaarkeAi, EventsPage, EmailPage, CommunicationReconciliation, Reporting, RuleReview, SpeAdminApp, SemanticSearch |
| `tsc --noEmit` (pages whose build runs no type-check) | EventsPage 42 errors, Reporting 7, SpeAdminApp 79, all pre-existing; none in a line this task changed (EventsPage `App.tsx(210)` is the existing `sidePaneFilter` prop) |
| Build gates (pages that run `tsc-surface-gate`) | SpaarkeAi: surface-owned errors 0 (437 pre-existing shared-lib errors). The gate passed for EmailPage, CommunicationReconciliation and RuleReview |

`npm install` was run (legacy-peer-deps) in EventsPage, EmailPage, CommunicationReconciliation, Reporting, RuleReview, SpeAdminApp and SemanticSearch; each `package-lock.json` was restored with `git checkout`, so no lock file changed. The `dist` folders of the six new installs were deleted after measuring; SpaarkeAi `dist` and SemanticSearch `out` were rebuilt with the changes.

## 6. Bundle sizes (bytes; before = HEAD of the changed files, built the same way)

| Page | Before | After | Delta |
|---|---|---|---|
| SpaarkeAi `spaarkeai.html` | 6,512,091 | 6,512,801 | +710 |
| EventsPage `index.html` | 759,373 | 759,420 | +47 |
| EmailPage `sprk_emailpage.html` | 1,740,680 | 1,744,543 | +3,863 |
| CommunicationReconciliation `sprk_communicationreconciliation.html` | 1,592,148 | 1,595,942 | +3,794 |
| Reporting `index.html` | 1,289,042 | 1,292,534 | +3,492 |
| RuleReview `sprk_rulereviewpage.html` | 1,327,042 | 1,330,952 | +3,910 |
| SpeAdminApp `speadmin.html` | 1,514,527 | 1,517,936 | +3,409 |
| SemanticSearch `out/bundle.js` | 1,285,878 | 1,300,595 | +14,717 |

Largest delta: SemanticSearch, +14.7 KB (likely because its webpack build did not already carry `ThemeToggle`, `useTheme` and the sun and moon icons; not checked). The Console grows by 710 B.

## 7. Deviations and test-scope justifications

- **Tests**: only `DataGridPageShell` has a new test (the contract the POML names). The per-page conditions (Console props, Events `mode`, Email launch, Rule Review params, Semantic Search envelope) are one boolean each at a mount point that no existing jest suite renders (`main.tsx` bootstraps auth and mounts `#root`; the Console `App` needs the Xrm and shell stack). They are covered by the dev `<ui-tests>` (task 046): full page shows exactly one toggle, and the embedded runs show none.
- **UI tests not run**: they need the deploy (task 045). Not run locally.
- **`/conflict-check`** for the SpaarkeAi hot path is not run here; run it before the PR (root CLAUDE.md, project CLAUDE.md section 4).
- The three non-sitemap `DataGridPageShell` consumers are not edited (section 1).
- `useTheme` is untouched. `ThemeToggle` here uses `useTheme()` unconfigured; per task 021 it persists through the Console's mounted sync-configured instance where one exists. On the other pages (no sync-configured `useTheme`) it switches the page in place and stores the choice locally; Dataverse persistence from those pages is not part of this task.

## 8. Deploy list for task 045 (rebuild and redeploy)

Changed pages (web resources): `sprk_spaarkeai`, `sprk_eventspage`, `sprk_emailpage`, `sprk_communicationreconciliation`, `sprk_reporting`, `sprk_rulereviewpage`, `sprk_speadmin`, `sprk_semanticsearch`.

Other bundlers of `DataGridPageShell` (shared-library change, NFR-07), not edited but to rebuild so they carry the new shell: `sprk_communicationspage`, `sprk_invoicespage`, `sprk_kpiassessmentspage`. Anything else importing `@spaarke/ui-components` `DataGridPageShell`: confirm from the import graph at deploy time.

## 9. Main-session review (2026-11-30)

- **Fix round 1 (F2, fixed):** the Console's full-page check did not include `activeWorkType`, which a launch can carry on its own (`main.tsx` reads it from the query and the `data` envelope). A launch with only that prop would have shown the toggle inside a launched run. Added `!props.activeWorkType` to `isFullPage`. Type-check shows no error in `SpaarkeAi/src/App.tsx` (the 432 errors the Console tsconfig reports are in sibling folders it pulls in, all pre-existing).
- **Launchers checked:** every `navigateTo` of `sprk_spaarkeai` passes a `data` envelope with at least one hiding prop (analysis commands, Playbook Library, the record, compose and analysis launch scripts); the Workspace ribbon opens it `target: 1` with no data (full page, toggle shown). No `navigateTo` caller opens `sprk_reporting`, `sprk_speadmin` or `sprk_communicationreconciliation`; `sprk_rulereviewpage` and `sprk_semanticsearch` callers pass `data`.
- **Conflict check (hot path):** no open PR touches `SpaarkeAi/src/App.tsx` or `DataGridPageShell`.
- **Known limit (K4):** the strip styles (`page`, `themeBar`, `pageContent`) repeat in four page entries and `DataGridPageShell`. Each page owns its own layout and the block is styles only; a shared strip component would be new surface for no behaviour. Left as is.
- **Known limit (K2):** on pages other than the Console, `ThemeToggle` stores the choice locally; the Console's synced `useTheme` carries it to Dataverse on its next load (newer wins, task 021).
- **Owner decision (2026-11-30): `mode=dialog`.** Daily Briefing and Smart To Do are wired (see `custom-page-list.md`, rows 9 and 10). Launchers changed: `useDailyDigestAutoPopup`, `useSmartToDoBridge.onOpenTodo`, `todo.registration.ts` (widget open). The auto-popup parity test now expects `data: "mode=dialog"`. Checks: both page builds pass (Daily Briefing runs its type gate); Smart To Do jest 94/94; parity test 11/11; LegalWorkspace type-check has no error in the changed files. The page checks are one `URLSearchParams.has("data")` each, covered by the task 046 UI tests like the other pages.
- **Deploy list addition (task 045):** `sprk_dailyupdate`, `sprk_smarttodo`, and the bundles that carry the LegalWorkspace launchers: the Console (`sprk_spaarkeai`) and the LegalWorkspace page.
- **Status:** `[done]`. All ten sitemap code pages are wired.
