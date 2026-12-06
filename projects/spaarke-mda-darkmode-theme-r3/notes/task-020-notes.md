# Task 020 notes - Remove Auto; resolve the theme from the stored choice only

Spec FR-09, FR-10. Status: implemented, uncommitted (the main session reviews, commits and updates TASK-INDEX).

## What changed (UIC = src/client/shared/Spaarke.UI.Components)
- `utils/themeStorage.ts`:
  - `ThemePreference` is now `'light' | 'dark'`.
  - `getUserThemePreference()` returns `'dark'` only for a stored `'dark'`. Anything else gives `'light'`, and nothing is rewritten on read.
  - `getEffectiveDarkMode(context)` reads the stored value only and returns light if storage throws. `context` is kept and unused (ADR-012).
  - The body of `resolveCodePageThemeFromSources()` is now the one rule. Task 011's exported `resolveCodePageTheme()` wrapper and its `applyColorScheme` call are unchanged.
  - `applyMdaTheme` removes the flag for any `theme !== 'dark'`.
  - `syncThemeFromDataverse` maps a Dataverse `'auto'` to `'light'`.
  - `detectDarkModeFromUrl` and `detectDarkModeFromNavbar` are deleted.
  - JSDoc now states the single rule.
- `hooks/useTheme.ts`: there is one state, `theme`, and `themeMode` is derived from it (`theme === webDarkTheme`), so the two cannot disagree. The second state and `preferenceToMode` are gone. The public `IUseThemeResult` and `DarkLightMode` are unchanged.
- `components/ThemeToggle/ThemeToggle.tsx`: unchanged. Its logic already maps the mode to the sun or moon icon and the "Light theme"/"Dark theme" labels; it has no Auto wording.
- `components/Worklist/openInvoiceReview.ts`: only the comment changed (`theme=` is no longer read by the resolver).
- `src/client/webresources/js/sprk_ThemeMenu.js` and its SpaarkeMaster mirror (byte-identical):
  - `VALID_THEMES = ['light','dark']`.
  - `setTheme` warns once for an unknown value (including `'auto'`) and stores `'light'` for anything except `'dark'`.
  - `isSelected` and `init` treat any value except `'dark'` as light.
  - Nothing else changed: the URL routine is task 022's, and persist-before-reload is task 021's.
- Tests:
  - `utils/__tests__/themeStorage.test.ts`: updated.
  - `utils/__tests__/colorScheme.test.ts`: one case updated, as authorised by the main session. With nothing stored and the URL dark flag set, the result is now light with color-scheme `light`.
  - `hooks/__tests__/useTheme.test.tsx`: new.

## Step 1 - consumer grep (src, excluding node_modules, dist, office-addins, PCF Solution bundles)
- `'auto'` compared with a theme value outside UIC:
  - `pcf/SpeDocumentViewer/control/SpeDocumentViewerHost.tsx:39,44,249`: a local type and `getUserThemePreference` copy. This is task 031's.
  - `pcf/ThemeEnforcer/index.ts:67`: already treats `auto` as light. This is task 022's.
- Neither file imports the UIC type. No other consumer depends on `'auto'`.
- `ThemePreference` is re-exported as a type only by `pcf/RelatedDocumentCount/.../services/ThemeService.ts` and `pcf/SemanticSearchControl/.../services/ThemeService.ts`. Neither passes or compares `'auto'`.
- `external-spa` (`App.tsx:241`, `host/TeamsHostAdapter.ts`) passes `'light'`/`'dark'` only.
- `LegalWorkspaceApp.tsx:152` persists `getUserThemePreference()` on each theme-change event. With nothing stored it now writes `'light'` to Dataverse where it used to write `'auto'`. Under FR-09 these are the same choice. Task 021 rewrites that sync.

## Escalation (POML trigger 3) - reported to the main session
- `components/Worklist/__tests__/WorklistInvoiceReviewModal.test.tsx:252` belongs to ebilling-r1 (task 195 F2). The case "the theme is dark when the app set the dark URL flag and nothing is stored (the "auto" user with a dark app)" asserts the removed URL tier.
- It now fails with Expected "dark", Received "light". I did not edit it.
- The main session confirmed it will update that one case, because FR-10 intends this change (D2).
- A full UIC jest run gives 2 failed suites out of 536 and 3 failed tests out of 7956. Two of those failures are load flakes that pass in isolation:
  - `SprkChat/__tests__/actionOutcomeIntegration.test.tsx` (sseFlow_ActionOutcomeEvent...);
  - Worklist "#2658: closing leaves no dialog...".
- Re-run in isolation, only the URL-tier case fails. No other test outside the list asserts the URL or navbar tier.

## Deviations and decisions
1. **`syncThemeFromDataverse`**: step 2 says to drop `'auto'` from the value check, with the note that a Dataverse `'auto'` reads as light.
   - Dropping it literally would make a Dataverse `'auto'` be ignored, so a local dark would survive. That contradicts "reads as light".
   - I kept the value check (`dark`, `light`, `auto`) and mapped the value through the one rule (`'dark'` gives dark, anything else gives light). A Dataverse `'auto'` therefore syncs as `'light'`, and `'auto'` is never written locally.
   - An unknown Dataverse value is still ignored, as before.
   - Test: "a Dataverse "auto" reads as light". It is beyond the named acceptance cases, but this behaviour change needs a test.
2. **`getEffectiveDarkMode`** has a try/catch that returns light. Without it, a throwing `localStorage` would make it throw: the old version also threw there, but the code-page resolver already caught it. The catch keeps the PCF and code-page resolvers the same under NFR-03. The full blocked-storage work stays with FR-13.
3. **`getEffectiveDarkMode`'s unused `context`** has an `eslint-disable-next-line @typescript-eslint/no-unused-vars`. Renaming it to `_context` would satisfy the lint pattern, but the constraint names the parameter `context`.
4. **Test scope beyond the named cases**, one line each:
   - `useTheme.test.tsx` also checks the moon icon and "Dark theme" label for a stored dark, so the toggle shows the mode in effect in both states.
   - It checks `isSelected('auto')` is false, because `'auto'` is no longer a selectable state.
   - `themeStorage.test.ts` asserts that the module no longer exports the two detectors (acceptance 5).
5. **`sprk_ThemeMenu.js`** still contains the console log text "Auto-redirecting" and the comment "Auto-initialize". Neither is a label or tooltip: the user-visible ribbon labels live in ribbon XML (tasks 040/041).
6. **Doc drift, not edited (outside this task's files)**:
   - `.claude/constraints/theme-consistency.md` "Unified Priority Chain" and `.claude/adr/ADR-012-shared-components.md:235` still describe the URL/navbar cascade. The rule-document task should replace them with the FR-10 rule.
   - The header comments of the solution `providers/ThemeProvider.ts` copies (CalendarSidePane, EventDetailSidePane, EventsPage, LegalWorkspace, Reporting, SpeAdminApp, WorkspaceLayoutWizard) list the old priority.
7. **Acceptance 5 grep** for non-comment references in `src/`:
   - `src/client/widgets/spaarke-decisions/src/__tests__/widgetSurface.test.ts:33` keeps `detectDarkModeFromNavbar` inside a forbidden-usage guard regex. It is a guard string in another project's test, not a use of the function, so I left it.
   - `widgets/spaarke-decisions/src/theme/hostTheme.ts:5` mentions it in a comment.
   - The only other matches are the assertions in `themeStorage.test.ts` that the detectors are gone.
8. **UI tests** (`<ui-tests>`) are not run. They are live checks on dev for task 046.

## Verification
Run in `src/client/shared/Spaarke.UI.Components`.

| Check | Result |
|---|---|
| `npx jest src/utils/__tests__/themeStorage.test.ts src/utils/__tests__/colorScheme.test.ts src/hooks/__tests__/useTheme.test.tsx` | 3 suites, 86 of 86 pass |
| The same suites with HEAD's `themeStorage.ts`, `useTheme.ts` and `sprk_ThemeMenu.js` copied back | 3 suites failed, 27 of 86 tests failed; the new source was then restored |
| `npm run build` (tsc) | passes |
| `npx tsc --noEmit -p .` | exit 0 |
| `npx eslint` on the changed files | 0 errors, 0 warnings |
| `npx prettier --check` on the changed tests | clean |
| `dotnet test tests/Spaarke.ArchTests --filter WebResourceMirrorParity` | 28 of 28 pass |

## Bundling consumers (task 045 rebuild list, from the import graph 2026-11-30)
- **PCFs that resolve through `dist/utils/themeStorage` or call `getEffectiveDarkMode`/`setupThemeListener`**:
  - CommunicationActions, CommunicationAttachments, CommunicationConnections, CommunicationConversationPanel, CommunicationMessageActions, CommunicationTimeline, CommunicationTimelineRegarding;
  - DocumentRelationshipViewer, MatterHeader, RecordHeader, RegardingResolver, RelatedDocumentCount, ScopeConfigEditor, SemanticSearchControl, SpeDocumentViewer, TrackingFieldTrio, UpdateRelatedButton, VisualHost.
  - Rebuild these with `npm run build:prod`.
- **Code pages and SPAs that resolve through `resolveCodePageTheme`, `useTheme`, `ThemeToggle`, `useWizardPageBootstrap`, `DataGridPageShell` or `setupCodePageThemeListener`**:
  - src/solutions: AllDocuments, CalendarSidePane, CommunicationReconciliation, CreateEventWizard, CreateInvoiceWizard, CreateMatterWizard, CreateProjectWizard, CreateReportCardWizard, CreateTodoWizard, CreateWorkAssignmentWizard, DailyBriefing, EmailPage, EventDetailSidePane, EventsPage, FindSimilarCodePage, InvoiceFiles and the other `_ebilling-shared` pages, LegalWorkspace, NavigatorPane, Notepad, PlaybookLibrary, RecordFamily, Reporting, SmartTodo, SpaarkeAi, SpeAdminApp, SummarizeFilesWizard, WorkspaceLayoutWizard, sprk_communicationconversationpage, sprk_communicationspage, sprk_invoicespage, sprk_kpiassessmentspage;
  - src/client/code-pages: DocumentRelationshipViewer, PlaybookBuilder, SemanticSearch;
  - src/client/external-spa.
- **Web resource**: upload `sprk_ThemeMenu.js` after ADR-006 revision 2.2 (task 024) is in the same PR.

## Main-session changes after review (2026-11-30)
- `WorklistInvoiceReviewModal.test.tsx` (ebilling-r1, task 195 F2): the case "the theme is dark when the app set the dark URL flag and nothing is stored" asserted the URL tier FR-10 removes. Renamed and now expects `light` (owner decision D2; FR-10). The stored-dark case in the same file still expects `dark`. No open PR touches the file. ebilling-r1 should be told in the PR.
- `.claude/adr/ADR-012-shared-components.md`: the `resolveCodePageTheme()` row described the old three-step cascade; it now states the stored-choice rule.
- Header comments of the nine `providers/ThemeProvider.ts` copies (SemanticSearch, VisualHost, CalendarSidePane, EventDetailSidePane, EventsPage, LegalWorkspace, Reporting, SpeAdminApp, WorkspaceLayoutWizard) described the cascade; comment-only rewrite to the FR-10 rule. No code change.
- `.claude/constraints/theme-consistency.md` still describes the cascade; task 051 owns it (its FR-23 constraint already requires the FR-10 rule).

## Verification (main session)
- UIC `npm run build`: exit 0.
- Full UIC jest: 7,955 of 7,956 pass. The one failure, Worklist "#2658: closing leaves no dialog or frame…", is a load timeout: that file passes 14 of 14 alone, twice. The agent's full run saw the same case fail under load.
