# Task 018 - the "Record Decisions" dialog over any model-driven form (FR-11)

> 2026-11-30. Rigor FULL, sonnet @ high. Third version of the task (the first plan's route was superseded by 017; the second ran the decision flow in the ribbon script and was reverted, ADR-006). Built, tested and reviewed; NOT imported or deployed (project CLAUDE.md section 5): the ui-tests run later, with the owner's OK, inside task 029's deploy.

## What changed

| Piece | Where | What |
|---|---|---|
| Shared panel | `src/client/shared/Spaarke.UI.Components/src/components/RecordDecisions/RecordDecisionsPanel.tsx` (+ `index.ts`; main barrel only, not pcf-safe) | Reads the worklist (lanes), keeps the open Decide items whose core record is this record (`itemsOfRecord`), lists them, opens the shared `DecisionWizard` (`embedded`, never `defaultMaximized`) on the picked item; `onRecorded` reads the list again. States: loading, error (fixed sentence + "Try again"), "No open decisions on this record", list, wizard. |
| Code page | `src/solutions/RecordDecisions/` (`main.tsx`, `RecordDecisionsPage.tsx`, `recordDecisionsParams.ts`, Vite config shared with the wizard pages) | `useWizardPageBootstrap` (theme from the stored choice only), validates `entity` + `id`, builds the worklist reader and the wizard service over the bootstrap's `authenticatedFetch` and host-only base, renders the panel directly: no `SprkModal` / `WizardShell` / Dialog. Output web resource `sprk_recorddecisions`. |
| Launcher | `src/solutions/webresources/sprk_recorddecisions_launcher.js` (+ SpaarkeMaster mirror, `.data.xml`, RootComponent) | `Spaarke.RecordDecisions.open(primaryControl)`: `navigateTo({pageType:"webresource", webresourceName:"sprk_recorddecisions", data:"entity=..&id=.."}, {target:2, position:1, 60% x 70%, title:"Record Decisions"})`, then `data.refresh(false)` on close (resolved or rejected). Dirty edits are saved first (the page reads the SAVED record); a failed save opens nothing. No BFF call, token, `Xrm.WebApi`, or decision logic. |
| Ribbon | `SpaarkeMaster/Entities/sprk_ServiceRequest/RibbonDiff.xml` | One "Decisions" button on the main form; enable rule `FormStateRule State="Create" InvertResult="true"` (any form state but create; a Create-state form has no saved record to read). |
| Scripts | `scripts/Deploy-WizardCodePages.ps1`, `scripts/Build-AllClientComponents.ps1` | `sprk_recorddecisions` / `RecordDecisions` entries (the deploy itself is task 029). |

Nothing in the panel, page or launcher names `sprk_servicerequest` or detects intake items. Claim is the server's: the plan's `prerequisites` (task 025) make the wizard render Claim, and the wizard service's `claim(signalId)` posts it. `claimElsewhere` is NOT set. Another table's form needs only the ribbon button.

## Modal size

`OOB_MODAL_SIZES.wizard` (60% x 70%), centred (`position: 1`); not `createForm`. Reason: the preset the modal guidance names first; the list state is a short column and the wizard embedded fills the frame like every wizard dialog (the same size the seven Get-Started wizards use). I could not look at it (no dev import); if the ui-test shows the list + wizard cramped, step up to `createForm` (70% x 80%): change the two literals in the launcher (a test pins them to the preset) and record it here. Never the 85% record size.

## Decisions and deviations

1. **Item loader is derived, not a prop.** The POML lists the item loader among the panel's props. The panel already holds the rows it read, so it builds each `DecisionWizardItem` with the Worklist's own `buildWizardItem` and passes the wizard a snapshot loader. A prop would have made every host rebuild the same groups from the same read. The panel's props are: record, worklist reader (`Pick<WorklistService,'read'>`), wizard service, and the optional lookup / openLookup / openRecord / uiScale / today. The snapshot is held while the wizard is open, so the list reloading behind a recorded decision never changes what the wizard is browsing.
2. **Launch data keys are `entity` and `id`** (as the POML says), not the RecordFamily page's `entityName`. A contract test runs the launcher's exact string through `parseDataParams` and the page's own reader.
3. **`webresourceName`, not `webResourceName`.** The POML constraint spells it `webResourceName`; the `navigateTo` API property is `webresourceName` (the Family launcher uses it).
4. **Navigator side pane not registered.** Root CLAUDE.md section 17 / SPAARKE-SIDE-PANE-NAVIGATION make `ensureNavigatorSidePane()` a standard step for a new code page. This page is a dialog over a form, like the wizard dialogs and the Record Family dialog (which states the same decision in its `main.tsx`); an app-level docked pane registered from inside a modal dialog is wrong. If the owner wants it anyway it is one line in `RecordDecisionsPage`.
5. **Code page mirror not committed to SpaarkeMaster.** The launcher is (the ribbon imported with the solution must resolve `$webresource:sprk_recorddecisions_launcher.js`, and the web-resource parity guard compares it with its source). The built code page (1.5 MB single-file HTML) is not committed: it is a generated artifact, `RecordFamily` and the other wizard pages deploy the same way (`Deploy-WizardCodePages.ps1`, task 029), and a mirror built now would be stale after any review fix. Task 029 adds `sprk_recorddecisions` to the solution when it deploys.
6. **`WizardStepHeader` is not on master** (checked `origin/master`): not used.
7. **Billing items are not listed.** An item with `invoiceReview` is decided only in Invoice Review (D-207) and the wizard does not offer it (`buildWizardItem` leaves it out of "also resolve"); listing it would open the wizard on an item it cannot decide. Known limit: on a record that has only billing items the dialog says "No open decisions on this record" while an invoice item exists.
8. **The embedded wizard draws its own title bar** (the item's headline and a Close) while an item is open, as `embedded` does for every host. So while a wizard is open the page has the platform title plus the wizard's item title bar; the list state has only the platform title. Raised in the modal review request, not worked around.
9. **The launcher saves a dirty form first** (deviation from "navigateTo then refresh"): the page reads the SAVED record, and `data.refresh(false)` on close would otherwise discard unsaved edits. A failed save opens nothing.
10. **No lookup / openLookup / openRecord on the page (known limit).** Intake actions are text-only; the lookup builder lives in AI.Widgets (out of scope). A Lookup / Person parameter in a later action says it cannot be searched. The panel accepts all three props, so a later host passes them.
11. **Stale list after a decision:** `onRecorded` drops what the commit result says closed (`closesSignal`) from the list at once, then re-reads quietly; a failed quiet re-read keeps the list.
12. **Focus:** opening moves focus into the wizard host; closing returns it to the opened row (else the count heading, else the list view).
13. **Not run:** `/conflict-check` (no hot-path watchlist trigger: no BFF, SpaarkeAi, CI or directive file is touched). client-lint does not cover `src/solutions/RecordDecisions` (nor `RecordFamily`); the shared panel is covered under `ui-components`.

## Tests (shared lib, KEEP-path style: beside the component, plus the two page-level files `src/__tests__/` like RecordFamily's)

- `RecordDecisions/__tests__/RecordDecisionsPanel.test.tsx` (12): this record's open Decide items only (another record's item, a Do-lane row, a "Not filed" row and a billing item never appear; braces and case in the id); empty state; read failure shows one fixed sentence (never the error text) and a working retry; the wizard opens embedded (no dialog role) on the picked item and reads only that plan; Claim only when the plan carries a claim prerequisite, never claimed by the panel itself, one call per click through the service; a recorded decision reads the list again, the wizard keeps its snapshot and the list shows the new answer on return; nothing is committed on open; source scan (no table name, no intake work type, no Xrm / fetch / route / claim client / modal envelope) with a control that must fire.
- `src/__tests__/recordDecisionsLauncher.test.ts` (10): the real script in a `vm` sandbox with no fetch / XHR / WebApi: navigateTo args (page, data, target 2, position 1, wizard size equal to `OOB_MODAL_SIZES.wizard`, title), refresh(false) after close (resolved and rejected), the data string through `parseDataParams` into the page's reader, no table named, unsaved record / no form refused, dirty save first and a failed save opens nothing, source scan with a control.
- `src/__tests__/recordDecisionsPage.test.tsx` (8): nothing sent before auth is ready; malformed table / id / no BFF base shows the error bar and sends nothing; the real services over a throwing `authenticatedFetch`: only this record's item listed, directly (no dialog), every call at `{host}/api/v1/signals/...` (never `/api/api`), Claim from the server's prerequisite then ONE decision POST, the other record's id never requested.
- Mutation checks (each reverted): `embedded` removed (2 fail); record filter removed (5 fail); launcher size changed (1 fail); form refresh removed (2 fail).

## Results (2026-11-30)

- New suites: 3 suites, 34 tests passing (panel 16, launcher 10, page 8). Mutation checks on the review fixes: removing the focus moves, the quiet-failure keep and the stable deps fails 3 tests (restored).
- Shared-lib run before the review fixes: 58/59 suites, 1190 tests; the one failing suite, `recordHeader.integration.test.tsx`, cannot resolve `@spaarke/auth` in this worktree. Pre-existing and unrelated (see the 025 notes); not touched.
- client-lint `--package ui-components`: ok. Prettier: clean. `tsc --noEmit` over the shared lib: no error in `RecordDecisions`. Vite build of `src/solutions/RecordDecisions`: ok (about 1.55 MB single-file HTML). ArchTests (WebResource|Ribbon|Solution) 72/72 (reviewer's run).
- The code page itself cannot be type-checked by a standalone `tsc` here (same as RecordFamily); the page test and the Vite build cover it.

## Adversarial review (opus, one pass) and fixes

No F1. Fixed (F2): unstable load dependencies (record/reader object identity re-read the list; now strings + a ref, the page memoises the record); focus lost list -> wizard -> list (focus moves and return, tests); the source-scan regex alternative `<Dialog` could never match (fixed, control extended); `recordDecisionsParams.ts` duplicated `normalizeRecordRef` (now uses it). Also: stale list after a decision (item 11), enable rule inverted to `Create` (any saved state), the same-id-other-table filter test.

Out of scope, for the operator:
- Task 029's POML step 6 still names the reverted `sprk_servicerequestribbon.js` and omits `sprk_recorddecisions` and `Deploy-WizardCodePages.ps1`. It needs the launcher `sprk_recorddecisions_launcher.js`, the code page `sprk_recorddecisions`, and the deploy entry.
- `.claude/skills/code-page-deploy` table and the code-page inventory need a RecordDecisions row (sub-agents cannot write `.claude/`).
- Navigator side pane not registered: owner to acknowledge (item 4).

Rework note: fix-round-1 task 018.

## Review requests (sent through the main session; no other session was messaged)

### To ontology-r1 (the panel and its use of the wizard)

Please review `src/client/shared/Spaarke.UI.Components/src/components/RecordDecisions/RecordDecisionsPanel.tsx` (task 018, branch `work/spaarke-intake-pipeline-r1`). It reads the lanes worklist, keeps this record's open Decide items (`itemsOfRecord`), and opens the shared `DecisionWizard` with `embedded` on the picked item. Points to check: (1) each `DecisionWizardItem` is built from the rows already read, with `buildWizardItem`, and held as a snapshot while the wizard is open (no per-item loader prop); (2) Claim comes only from the plan's `prerequisites` (task 025): the panel wires no claim, sets no `claimElsewhere` and detects no kind of item; (3) billing items (`invoiceReview`) are not listed, since the wizard cannot decide them; (4) `onRecorded` drops what `closesSignal` says closed, then re-reads quietly; (5) lookup / openLookup / openRecord are optional props and the code page passes none (text-only intake actions). Tests: `RecordDecisions/__tests__/RecordDecisionsPanel.test.tsx` and `src/__tests__/recordDecisionsPage.test.tsx`.

### To the theme / record-modal session (modal family, size, envelope, theming)

Please review the dialog's modal choices (task 018): (1) launched by a ribbon `Xrm.Navigation.navigateTo` webresource dialog (ADR-050 family: the platform frame is the modal and its title the only header; no SprkModal / WizardShell / Dialog inside the page); (2) size `OOB_MODAL_SIZES.wizard` (60% x 70%, centred), with `createForm` (70% x 80%) as the fallback if the ui-test shows it cramped; (3) no envelope; (4) theme only through `useWizardPageBootstrap` (stored choice, no `theme=` in the launch data), `thinScrollbarStyle` on the list; (5) while an item is open the embedded wizard draws its own item title bar, so the page then has two headers (platform title plus the item bar); (6) the light platform title bar in dark mode is an accepted limit; (7) `WizardStepHeader` is not on master, so not used; (8) the Navigator side pane is not registered on this dialog page. Files: `src/solutions/RecordDecisions/`, `src/solutions/webresources/sprk_recorddecisions_launcher.js`.
