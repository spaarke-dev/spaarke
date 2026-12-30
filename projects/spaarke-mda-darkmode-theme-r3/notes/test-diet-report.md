# Test diet report — spaarke-mda-darkmode-theme-r3

**Run date**: 2026-12-11 (task 090, run by a read-only agent)
**Branch**: work/spaarke-mda-darkmode-theme-r3
**Scope**: test files this project added or modified, from the project start (2026-11-29, first project commit `69b2b5bc08`) to HEAD `dfd8470fa3`.

## How scope was decided

- The project merged to master in rounds, so `master..HEAD` shows only the latest 22 commits. Scope comes from the commit list instead.
- A commit counts as the project's when its subject names `spaarke-mda-darkmode-theme-r3`, or when `notes/task-*-notes.md` and `decisions.md` assign it to a task. The decisive commits were:
  - `fcb94d7714` (task 050) and the task 011–033, 040–042 and 060–061 commits.
  - Task 046 fixes: `f63b5f7a5c`, `1c0d82b623` and `21a92aaa56`.
  - `0845921740` (#3867), `9f88afc3b2`, `27a2452f6e`, `a0bcc49ccb`, `f40cb320f4` and `c448881fa8`.
  - `92898708a2` (Worklist hover), `abfd97048a` (ISS-066), `dce979cdf8` (#3455 burn-down).
  - The events and ribbon commits `763393e488`, `c6fe53895a`, `d5c671c20a`, `7bf5f6640b`, `62dfd21ffb` and `3a387c0a79`.
- "Project-written" means the test declaration was added or changed in one of those commits. Everything else in a touched file is "swept" (pre-existing, classified under the touch-radius rule).
- Counts are test declarations: one `it`/`test`/`It`, and an `it.each` or `-ForEach` counts once. Pester and jest expand them at run time. For example, Set-ThemeSwitchRibbon showed 255 passed in task 040 against 188 declarations.
- Path heuristic 1 is N/A for client tests. ADR-038 §2 KEEP paths are .NET-only, and TEST-ARCHITECTURE.md scopes React/PCF Jest out ("no UI tests yet"; client tests next to their code are the repo norm). No PATH-VIOLATION is reported for TS/JS/Pester files.
- B1–B17 were applied by analogy. Mock-pipeline bans were rarely relevant; B6, B9, B10, B11, B14 and B16 (mirror, pass-through, no-throw/typeof filler, language feature, constant pin, getter) and the DETACHED/ORPHAN checks were the ones that fired.
- Audit depth: bodies were read for every test flagged below, for all the new files' headers and for sampled bodies elsewhere. The remaining tests were classified from names, grouping and file-level mocking shape. The long swept files (RegardingResolverApp 73, xrmContext 50, Publish-SolutionComponents 103) were not read line by line.
- Reliability registry (`tests/.reliability-registry.json`): no entry names any in-scope file or test, so no stale entry.
- ThemeEnforcer/ORPHAN check:
  - No jest, node or Pester test references `ThemeEnforcer`, `MatterRibbons/customizations.xml`, `sprk_analysisplaybook_ribbon.xml`, `EventRibbonDiffXml.xml` or `Generate-CreateTodoRibbonXmlForTenEntities.ps1`. The only hits are a prose review doc (`tests/code review/PCF_Code_Review.md`) and a sitemap fixture, neither a test.
  - Every repo path literal in `Set-ThemeSwitchRibbon.Tests.ps1`, `Test-NativeCreateSurfaces.Tests.ps1`, `Apply-DoLanePolicies.Tests.ps1` and `SecureChildNewCommandAgreementTests.cs` resolves. The few that do not are deliberate negative-case strings (`../../outside.xml`, `no-such.xml`) or fragments under `WebResources/sprk_/`.
  - Result: **0 ORPHAN**.

## Summary

| Class | Project-written | Swept (pre-existing, in touched files) | Total | Action |
|---|---|---|---|---|
| MAINTAIN | 472 | 407 | 879 | confirmed |
| FITNESS FUNCTION (source-scan guards that live in jest files) | 2 | 5 | 7 | keep |
| SCAFFOLDING | 7 | 9 | 16 | method-level removals below, review |
| AMBIGUOUS | 12 | 4 | 16 | reviewer judgment |
| ORPHAN | 0 | 0 | 0 | none |
| DETACHED | 1 | 5 | 6 | rewrite against production, or delete |
| PATH-VIOLATION | 0 | 0 | 0 | N/A for client tests |
| **Total** | **494** | **430** | **924** | |

The totals include two groups added beyond the candidate list because this project's commits touched them.

- **Task 014 email-dark tests** (all MAINTAIN): `EmailBodyView.test.tsx` has 19 declarations, 6 project-written. `MessageRow.htmlBody.test.tsx` has 5, 2 project-written. `MessageBubble.htmlBody.test.tsx` has 4, 2 project-written.
- **`tests/scripts/Publish-SolutionComponents.Tests.ps1`**: 107 declarations, 4 project-written from `62dfd21ffb`; the other 103 were swept without a body-level read. All MAINTAIN.
- **`themeMenuDialogResume.test.ts`**: 10 declarations, project-written from `0845921740`; counted under "Per-file".

## Binding classifications

- `themeGuards.test.ts` (task 050): all 30 declarations MAINTAIN.
  - They cover the repository ratchet and the nine FR-24 rules with must-fire and must-not-fire controls.
  - They also cover the comment and string walk, the ratchet, the baseline format and the scope.
  - The guard is a source-scan fitness function that lives in a jest file. It is not treated as a path problem.
- `themeMenuUrlParity.test.ts` (task 022): all 8 declarations MAINTAIN. This includes the precondition `exposes Spaarke.Theme.buildThemeUrl`, kept because the parity test is binding as a whole.

## SCAFFOLDING (16) — delete candidates, all method-level

| File : test | Origin | Ban and reason |
|---|---|---|
| `UIC/__tests__/themeMenuBlockedStorage.test.ts` : `exposes the handler` (l.64) | project (task 023) | B10: asserts `typeof init === 'function'`. The five other tests in the file fail if the script does not load. |
| `UIC/hooks/__tests__/useTheme.test.tsx` : `loads as the global Spaarke.Theme` (l.481) | project (task 020) | B10: same filler; every later test in the describe fails if the script does not load. |
| `UIC/hooks/__tests__/useTheme.test.tsx` : `the SpaarkeMaster mirror equals the source` (l.573) | project (task 021) | Duplicate of `WebResourceMirrorParityGuardTests` (28 tests pass; it pairs `sprk_ThemeMenu.js` with its mirror by basename). The fitness function is the sanctioned owner. |
| `UIC/utils/adapters/__tests__/secureChildRibbonScript.test.ts` : `the solution copy of the script is the source copy` (l.741) | project (task 061) | Same duplicate. The ArchTest pairs `sprk_/scripts/secure_child_ribbon.js` with `sprk_secure_child_ribbon.js` by name. |
| `UIC/hooks/__tests__/usePcfTheme.test.tsx` : `is exported from the pcf-safe barrel` (l.128) | project (task 032) | B3/B6: wiring assertion `pcfSafe.usePcfTheme === usePcfTheme`. A removed export fails the TypeScript compile of the PCF consumers (RegardingResolver and others), and `pcfBundleReactRuntime.guard` covers the bundle. |
| `UIC/components/Wizard/__tests__/WizardStepHeader.test.tsx` : `applies className to the wrapper` (l.38) | project (task 010) | B9/B16: prop pass-through. |
| `VisualHost/.../wizardDialogTitles.test.ts` : `pins the three expected titles` (l.66) | project (task 033) | B6/B14: restates the constant. The `it.each` parity tests against the ribbon scripts carry the real value. |
| `UIC/utils/__tests__/themeStorage.test.ts` : `should export correct storage key` (l.93) | swept | B14: constant pin. |
| `UIC/utils/__tests__/themeStorage.test.ts` : `should export correct event name` (l.97) | swept | B14: constant pin. |
| `UIC/utils/__tests__/themeStorage.test.ts` : `should add storage event listener` (l.770) | swept | B9: spy on `addEventListener`. The `should call onChange when storage event fires` tests cover the behaviour. |
| `UIC/utils/__tests__/themeStorage.test.ts` : `should add theme change event listener` (l.777) | swept | B9: same. |
| `UIC/utils/__tests__/themeStorage.test.ts` : `should return cleanup function` (l.793) | swept | B10: `typeof cleanup === 'function'`. |
| `UIC/utils/__tests__/themeStorage.test.ts` : `should add storage and theme change listeners` (l.865, `setupCodePageThemeListener`) | swept | B9: spy on `addEventListener`. |
| `SmartTodo/__tests__/todoDataLayer.test.tsx` : `the preference type is the shared Kanban record (100000000)` (l.191) | swept | B14: constant pin. |
| `DailyBriefing/test/autoPopupPreferenceContract.test.ts` : `DEFAULT_DAILY_DIGEST_PREFERENCES.autoPopup is true` (l.71) | swept | B14: constant pin. |
| `DailyBriefing/test/autoPopupPreferenceContract.test.ts` : `DailyDigestPreferences includes the autoPopup field` (l.78) | swept | B11/B16: a type-level check that asserts the value it just assigned. `tsc` already enforces it. |

## DETACHED (6) — no production code is called

| File : test | Origin | Reason and suggestion |
|---|---|---|
| `UIC/components/Worklist/__tests__/Worklist.test.tsx` : `negative: the old hover and pressed backgrounds would fail the contrast rule (why they are not used)` (l.546) | project (`92898708a2`) | Computes contrast between two Fluent tokens only. It documents a rejected design and would pass with the production component deleted. The sibling `hover and press draw an inset border and never change the background` is the real regression test, so DELETE this one. |
| `UIC/components/Worklist/__tests__/Worklist.test.tsx` : `every tier text colour has WCAG AA contrast (4.5:1) on the card background in light and dark` (l.479) | swept | Same shape: a hard-coded list of five tokens is checked against the theme palette, with no production call. Rewrite it to read the tokens the component actually applies (the `EXPECTED` table in the same describe), or delete. |
| `UIC/utils/__tests__/xrmContext.test.ts` : `SidePanesApi typed surface > exposes getPane(paneId) returning a SidePane, and pane.select()` (l.686) | swept | Builds a mock object typed as `SidePanesApi` and calls the mock. It is a pure type and mock exercise. |
| `UIC/utils/__tests__/xrmContext.test.ts` : `SidePanesApi typed surface > getPane returns undefined when no pane…` (l.711) | swept | Same. |
| `UIC/utils/__tests__/xrmContext.test.ts` : `PageInput webresource contract > uses webresourceName (not webresource)…` (l.724) | swept | Asserts on an object literal it just built (B11/B16). |
| `UIC/utils/__tests__/xrmContext.test.ts` : `PageInput webresource contract > still supports Record-shaped data…` (l.737) | swept | Same. |

(xrmContext: this project only deleted tests there. Task 023 removed the three `detectThemeFromHost` tests together with the function.)

## AMBIGUOUS (16) — reviewer judgment, no removal command

| File : test | Origin | Ambiguity and suggestion |
|---|---|---|
| `UIC/components/Wizard/__tests__/WizardStepHeader.test.tsx` : `accepts a React node as the subtitle` (l.32) | project | B11-like, but it also asserts the node lands inside the `<p>`. Keep, or fold into the first test. |
| `VisualHost/.../wizardDialogTitles.test.ts` : `passes the mapped title in the navigateTo options of the "+" launch` (l.74) | project | A regex over `VisualHostRoot` source text (B8/B12-like). No behavioural test covers the option. Replace with a render test, or accept as a source guard. |
| `VisualHost/.../inAppWizardHandOff.test.ts` : `reads the opener under the name the host publishes it` (l.32) | project | B14 constant pin, but the name is a cross-bundle contract between the host and the ribbon script. Keep if the ribbon-side test also pins it. |
| `VisualHost/.../inAppWizardHandOff.test.ts` : `VisualHostRoot handleCreateClick … offers the page and data to the host…` (l.129) | project | Regex over source text for the exact call. Wiring (B3-like) with no behavioural alternative. |
| `VisualHost/.../inAppWizardHandOff.test.ts` : `… calls navigateTo nowhere else in the handler` (l.137) | project | Counts `navigateTo(` in source text. |
| `VisualHost/.../inAppWizardHandOff.test.ts` : `… keeps the unregistered-key toast and the no-navigation toast` (l.141) | project | Matches message literals in source (B12-like). Replace all three source-text tests with one render-and-click test, or delete. |
| `src/solutions/EventCommands/__tests__/dialogs.test.mjs` : `the SpaarkeMaster web resource mirrors are byte-identical to their sources` (l.126) | project | The `.js` half duplicates `WebResourceMirrorParityGuardTests`; the dialog `.html` halves are not covered by it. Keep until the ArchTest covers `dialogs/*.html`, then delete. |
| `tests/scripts/Set-ThemeSwitchRibbon.Tests.ps1` : `covers the 32 customized tables, and its entries are hide plus add, set, move, group and remove` (l.1250) | project | Pins `32` and `add=17,group=3,hide=344,move=6,remove=7,set=41`. Behaviour and structure checks are good; the exact counts break on every owner decision. Keep the kind check and drop the count pin. |
| `tests/scripts/Set-ThemeSwitchRibbon.Tests.ps1` : `every approved review row maps to an entry, and every entry traces to a review row or a numbered owner decision` (l.1256) | project | `-Skip` unless `projects/spaarke-mda-darkmode-theme-r3/...` exists. After project archive or move it silently skips (a hidden loss). Decide before archiving: delete it, or move its input next to the test. |
| `tests/scripts/Set-ThemeSwitchRibbon.Tests.ps1` : `decision 7 / decision 2 / decision 6 …` (l.1332) | project | Pins owner decisions in the checked-in standard. It is a data contract, but each decision change edits the test. |
| `tests/scripts/Set-ThemeSwitchRibbon.Tests.ps1` : `the Matter form Create menu is a group after New Matter holding the five owner-named commands…` (l.1343) | project | Same as above: an owner-decision pin. |
| `src/client/pcf/RegardingResolver/__tests__/RegardingResolverApp.test.tsx` : `Labels use OOB-parity styling (12px, weight 400, secondary-text token colour)` (l.2380) | project (task 013 touched one assertion) | The colour assertion is `regardingRowStyles.fieldLabel.color === tokens.colorNeutralForeground3` (a B6 mirror of the style object). The font-size and weight checks are real. Drop the colour line, or assert via a guard rule. |
| `UIC/utils/__tests__/themeStorage.test.ts` : `should remove listeners on cleanup` (l.800) | swept | Spy-based, but it guards a listener leak. |
| `UIC/utils/__tests__/themeStorage.test.ts` : `should return cleanup function that removes listeners` (l.873, `setupCodePageThemeListener`) | swept | Same. Consider replacing both with a "no onChange after cleanup" behaviour test. |
| `DailyBriefing/test/autoPopupPreferenceContract.test.ts` : `PREFERENCE_TYPE_DAILY_DIGEST is the R4 canonical value (100000002)` (l.63) | swept | B14 constant pin, but a deliberate canary for an inlined copy in the LegalWorkspace hook. Already partly covered by `dailyDigestAutoPopup.parity.test.tsx` (`queries the canonical PREFERENCE_TYPE`). |
| `src/solutions/EventCommands/__tests__/ribbonStatus.test.mjs` : `the ribbon status constants are the live statuscode values…` (l.69) | swept | Compares constants to a literal table (B6/B14). It does encode live Dataverse values, so keep it if that table is the only record of them. |

## FITNESS FUNCTION (7, jest source scans)

- Project-written:
  - `usePcfTheme.test.tsx` : `imports no React 18+ API` (ADR-022/012).
  - `usePcfTheme.test.tsx` : `names no ComponentFramework type`.
- Swept in `Worklist.test.tsx`:
  - `component sources contain no hex, rgb/hsl or named colour literal` (l.378).
  - `the component has no per-type branch (D-36)` (l.392).
  - `no sort call anywhere in the component sources` (l.406).
  - `the repo has exactly one worklist row component` (l.417).
  - `only MatterCard is exported as a row component` (l.441).

themeGuards (30) is counted under MAINTAIN per the binding. The three ArchTests/Pester suites named in the task are not counted (see below).

## Per-file (project-written / swept; M = MAINTAIN unless stated)

| File | Decls | Project-written | Notes |
|---|---|---|---|
| `src/__tests__/themeGuards.test.ts` | 30 | 30 | all M (binding) |
| `src/__tests__/themeMenuUrlParity.test.ts` | 8 | 8 | all M (binding) |
| `src/__tests__/themeMenuBlockedStorage.test.ts` | 6 | 6 | 1 S |
| `src/__tests__/themeMenuUnsavedEdits.test.ts` | 10 | 10 | all M |
| `src/__tests__/themeMenuDialogResume.test.ts` (not in list) | 10 | 10 | all M |
| `src/__tests__/documentOperations.refresh.test.ts` | 4 | 4 | all M |
| `DataGrid/__tests__/DataGridPageShell.themeToggle.test.tsx` | 3 | 3 | all M |
| `Wizard/__tests__/WizardStepHeader.test.tsx` | 4 | 4 | 2 M, 1 S, 1 A |
| `Wizard/__tests__/InAppWizardHost.formHost.test.tsx` | 13 | 13 | all M |
| `WorkspaceShell/__tests__/wizardLaunchers.handOff.test.ts` | 17 | 17 | all M |
| `SprkModal/__tests__/sidePaneLayering.test.tsx` | 13 | 1 | all M |
| `hooks/__tests__/usePcfTheme.test.tsx` | 13 | 13 | 10 M, 2 F, 1 S |
| `hooks/__tests__/useTheme.test.tsx` | 24 | 24 | 22 M, 2 S |
| `utils/__tests__/adaptEmailColoursForDark.test.ts` | 17 | 17 | all M |
| `utils/__tests__/applyMdaTheme.topWindow.test.ts` | 6 | 6 | all M |
| `utils/__tests__/colorScheme.test.ts` | 14 | 14 | all M |
| `utils/__tests__/parseDataParams.test.ts` | 2 | 2 | all M |
| `utils/__tests__/themeStorage.test.ts` | 66 | about 35 | 6 S and 2 A swept; the rest M |
| `utils/__tests__/xrmContext.test.ts` | 50 | 0 (3 tests removed) | 4 D swept |
| `utils/adapters/__tests__/projectMatterSubgridCommands.test.ts` | 15 | 8 | all M |
| `utils/adapters/__tests__/secureChildRibbonScript.test.ts` | 37 | 8 | 1 S, rest M |
| `Worklist/__tests__/Worklist.test.tsx` | 43 | 2 | 1 D project, 1 D and 5 F swept |
| `Worklist/__tests__/WorklistInvoiceReviewModal.test.tsx` | 14 | 1 | all M |
| `pcf/SpeDocumentViewer/.../SpeDocumentViewerHost.theme.test.ts` | 6 | 6 | all M |
| `pcf/VisualHost/.../wizardDialogTitles.test.ts` | 6 | 6 | 4 M, 1 S, 1 A |
| `pcf/VisualHost/.../inAppWizardHandOff.test.ts` | 10 | 10 | 6 M, 4 A |
| `pcf/VisualHost/.../ChartRenderer.theme.test.tsx` | 3 | 3 | all M |
| `pcf/RegardingResolver/__tests__/RegardingResolverApp.test.tsx` | 74 | 1 | 1 A; 73 swept, M (names read, bodies sampled) |
| `DailyBriefing/test/autoPopupPreferenceContract.test.ts` | 9 | 2 | 2 S, 1 A swept |
| `SmartTodo/__tests__/todoDataLayer.test.tsx` | 33 | 1 | 1 S swept |
| `SpaarkeAi/.../dailyDigestAutoPopup.parity.test.tsx` | 5 | 0 or small (touched in tasks 021/042) | all M |
| `EventCommands/__tests__/dialogs.test.mjs` | 7 | 7 | 6 M, 1 A |
| `EventCommands/__tests__/ribbonServerCommands.test.mjs` | 19 | 19 | all M |
| `EventCommands/__tests__/ribbonDates.test.mjs` | 4 | 1 | all M |
| `EventCommands/__tests__/ribbonStatus.test.mjs` | 6 | 0 | 1 A, 5 M |
| `tests/scripts/Set-ThemeSwitchRibbon.Tests.ps1` | 188 | 188 | 184 M, 4 A |
| Extras: `EmailBodyView`, `MessageRow.htmlBody`, `MessageBubble.htmlBody` | 28 | 10 | all M |
| Extra: `tests/scripts/Publish-SolutionComponents.Tests.ps1` | 107 | 4 | all M |

## Out of scope (not added or modified by this project) or not touched

| File | Reason |
|---|---|
| `src/client/pcf/CommunicationConnections/__tests__/CommunicationConnectionsApp.test.tsx` | Only other projects' commits (`db1d07e246`, `5ae69a7d05`, `d5b93500dc`, `9135512fdc`). Task 013's POML names it as a check target only. |
| `.../utils/__tests__/pcfThemeHost.test.ts` | Last touched by `48ba54b677` (#3095, a PCF theme-host refactor by another project). |
| `.../__tests__/accessRibbon.secureCommands.test.ts` | uac-r2 only (last 2026-10-09). The project cites it as a pattern. |
| `.../__tests__/wizardLookupPatternGuard.test.ts` | Not edited (task-050 notes: "No edit to … `wizardLookupPatternGuard.test.ts`"). Last change 2026-11-14 (ontology 184). |
| `.../utils/__tests__/pcfBundleReactRuntime.guard.test.ts` | Not edited; task 032 only runs it. |
| `.../SprkChat/__tests__/actionOutcomeIntegration.test.tsx` | No commit since 2026-07-09; task-020 notes only list it as a checked file. |
| `.../services/sdap/__tests__/uploadFailureShapes.test.ts` | No commit since 2026-11-24; cited as a `@jest-environment node` precedent. |
| `.../SprkModal/__tests__/focusReturnGaps.test.tsx` | #2707 commits (`874276ca09`, `37311bd40b`) from another session. Task-060 notes mention only a slow run of it. |
| `.../Wizard/__tests__/InAppWizardHost.invoice.test.tsx` | ebilling-r1 (`9ecff29483`, 2026-11-28). It appears only in review evidence. |
| `.../Wizard/__tests__/WizardShell.characterization.test.tsx` | The test file was changed only by the master Prettier chore #4089. Note for the reviewer: the project updated its `.snap` in task 012 (`0a3a538fdf`). It is a characterization snapshot (B12 territory) of pre-existing code. Consider a separate snapshot-diet decision. |
| `DailyBriefing/test/useBriefingPreferences.test.ts` | Task-021 notes: "not edited". |
| `src/client/widgets/spaarke-{briefing,decisions,email-compose}/src/__tests__/widgetSurface.test.ts` | Other projects (MCP widgets, ISS-013, r2-040). |
| `src/solutions/ApExport/src/__tests__/ribbonScript.test.ts` | Quality-alert repair `338e0bf1bd` (#1906) by another session. |
| `src/solutions/EventCommands/__tests__/ribbonAddMemo.test.mjs` | Last touched 2026-11-26 by another session. (`run.mjs` and `ribbonHarness.mjs` are helpers, not tests; `ribbonHarness.mjs` was edited in `763393e488`.) |
| `tests/Spaarke.ArchTests/SecureChildNewCommandAgreementTests.cs` (9 `[Fact]`) | Only field-mapping-r1 and ribbon commits. FITNESS FUNCTION, keep; not counted. |
| `tests/Spaarke.ArchTests/WebResourceMirrorParityGuardTests.cs` | No project edit. FITNESS FUNCTION, keep; not counted. It is the owner of the mirror-parity rule that the three duplicate jest tests above restate. |
| `tests/scripts/Apply-DoLanePolicies.Tests.ps1` | Provisioning H7c and intake commits only. |
| `tests/scripts/Test-NativeCreateSurfaces.Tests.ps1` | field-mapping-r1, ai and rules-engine commits only. The project only reads and re-runs it (57/57). |

All 48 other candidate paths exist. No `theme*.test.ts` name was missing.

## Delete commands (DO NOT auto-execute; reviewer judgment required)

```bash
# No whole-file deletions: every file holds MAINTAIN tests.
# Method-level removals (edit the file, then run the file's own suite):

# src/client/shared/Spaarke.UI.Components/src/__tests__/themeMenuBlockedStorage.test.ts
#   - DELETE it('exposes the handler')                                         (B10)
# src/client/shared/Spaarke.UI.Components/src/hooks/__tests__/useTheme.test.tsx
#   - DELETE it('loads as the global Spaarke.Theme')                           (B10)
#   - DELETE it('the SpaarkeMaster mirror equals the source')                  (duplicate of WebResourceMirrorParityGuardTests)
# src/client/shared/Spaarke.UI.Components/src/utils/adapters/__tests__/secureChildRibbonScript.test.ts
#   - DELETE it('the solution copy of the script is the source copy')          (duplicate of WebResourceMirrorParityGuardTests)
# src/client/shared/Spaarke.UI.Components/src/hooks/__tests__/usePcfTheme.test.tsx
#   - DELETE it('is exported from the pcf-safe barrel')                        (B3/B6)
# src/client/shared/Spaarke.UI.Components/src/components/Wizard/__tests__/WizardStepHeader.test.tsx
#   - DELETE it('applies className to the wrapper')                            (B9/B16)
# src/client/pcf/VisualHost/control/components/__tests__/wizardDialogTitles.test.ts
#   - DELETE it('pins the three expected titles')                              (B6/B14)
# src/client/shared/Spaarke.UI.Components/src/utils/__tests__/themeStorage.test.ts
#   - DELETE describe('constants') (2 tests)                                   (B14)
#   - DELETE it('should add storage event listener'), it('should add theme change event listener'),
#            it('should return cleanup function'), setupCodePageThemeListener > it('should add storage and theme change listeners')   (B9/B10)
# src/client/shared/Spaarke.SmartTodo.Components/__tests__/todoDataLayer.test.tsx
#   - DELETE it('the preference type is the shared Kanban record (100000000)') (B14)
# src/client/shared/Spaarke.DailyBriefing.Components/test/autoPopupPreferenceContract.test.ts
#   - DELETE it('DEFAULT_DAILY_DIGEST_PREFERENCES.autoPopup is true (opt-out model)') and it('DailyDigestPreferences includes the autoPopup field')   (B14, B11)
# DETACHED (delete, or rewrite against production):
# src/client/shared/Spaarke.UI.Components/src/components/Worklist/__tests__/Worklist.test.tsx
#   - DELETE it('negative: the old hover and pressed backgrounds would fail the contrast rule ...')
#   - REWRITE or DELETE it('every tier text colour has WCAG AA contrast ...')
# src/client/shared/Spaarke.UI.Components/src/utils/__tests__/xrmContext.test.ts
#   - DELETE describe('SidePanesApi typed surface ...') and describe('PageInput webresource contract')   (4 tests)
```

Applied 2026-12-11 (task 090): items 1-7 removed (`exposes the handler`; `loads as the global Spaarke.Theme`; `the SpaarkeMaster mirror equals the source`; `the solution copy of the script is the source copy`; `is exported from the pcf-safe barrel`; `applies className to the wrapper`; `pins the three expected titles`), plus the now-unused `pcfSafe` import in `usePcfTheme.test.tsx`. Kept: nothing from items 1-7. `WebResourceMirrorParityGuardTests` was confirmed to cover both mirror pairs (`sprk_ThemeMenu.js` and `sprk_/scripts/secure_child_ribbon.js` against their `src/client/webresources/js` sources, matched by basename, neither in the baseline). The themeStorage, todoDataLayer, autoPopupPreferenceContract, Worklist and xrmContext entries above were NOT applied in this pass.

## Path-move commands

None. ADR-038 §2 KEEP paths are .NET-only; client tests next to their code are the repo norm.

## Count delta

- Test declarations in scope: 924 (project-written 494, swept 430).
- MAINTAIN 879 and FITNESS FUNCTION 7: keep.
- SCAFFOLDING 16: delete candidates.
- DETACHED 6: delete or rewrite.
- AMBIGUOUS 16: reviewer judgment.
- Net post-diet count if every SCAFFOLDING and DETACHED candidate is deleted: 924 - 22 = 902.
- Of the 22, 8 are project-written (7 SCAFFOLDING plus the Worklist DETACHED); 14 were swept.

## Industry citation

Build-vs-maintain criteria per ADR-038 §7 (Beck "delete the scaffolding"; Feathers characterization-vs-behavior; Google test-sizes; DHH less-tests). 17-ban classifier B1-B17, applied by analogy to Jest, node:test and Pester.
