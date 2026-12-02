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

## Fix-round-2 (2026-11-30): no double header, launcher save failure, review follow-ups

From the theme / record-modal review (approved 018 with one required change and one check) and ontology-r1's review. Not imported or deployed.

| Item | What changed |
|---|---|
| (5a) `hideTitle` | Optional `hideTitle` on `DecisionWizard` and `DecisionItemWizard`, passed to `WizardShell` as `hideTitle={hideTitle}`. Absent = the title bar, as before. `DecisionWizardHost` does not forward it: the panel mounts `DecisionWizard` directly and the Console / widget must not change. |
| (5b) panel | `RecordDecisionsPanel` passes `hideTitle`. |
| (5c) Back row | A content-level row above the wizard: "Back to decisions" (subtle Fluent button, arrow icon) and the item headline as the one level-1 heading (`Text as="h1"`, the level the title bar used). No x, no window controls, no N-of-M counter. Fluent v9 tokens only. |
| (9) launcher | The save rejection was already surfaced (error dialog), but the log wrote the whole error object, which can carry record text. It now logs the error type and numeric code only (`describeError`); the error dialog is unchanged. SpaarkeMaster mirror updated (byte-identical to the source). |
| K1 | Panel doc comment: `itemsOfRecord` matches the group's CORE record only; suits core-table forms; on a child-table form (invoice, event) it says "No open decisions". Read before adding the button to a non-core form. |
| K4 | The commit doubles in the panel re-read test and the page test use `Acted` (was `Resolved`). |

### One deviation: a small slot, `contentHeader`

The Back row must close "through the wizard's discard check", and its headline must be "exactly what the title bar would show, from one source". Neither is reachable from outside `DecisionWizard`: the discard check (`requestClose`) and the title (composed from the loaded item) are internal. So `DecisionWizard` and `DecisionItemWizard` take one more optional prop, `contentHeader?: ({ title, requestClose }) => ReactNode`. `DecisionItemWizard` renders it above the shell with the very `title` it gives `WizardShell` and its own `onClose` (= the discard-checked close). Absent: nothing renders. Justification (root section 11): existing = none (no way for a host to reach the discard check or the title); extension = it is the extension; cost of nothing = the dialog would need a recomposed headline and an unchecked close, which silently discards a review. `WizardShell` is not touched.

### Ways out with the title bar hidden

- "Back to decisions": through the wizard's discard check (asks only when a choice is unrecorded; nothing is written either way; ignored while a request is out, as Close was).
- The wizard's footer Cancel (unchanged, same close).
- Escape: the panel does not pass `closeOnEscape`, so Escape inside the wizard closes nothing (as before; the title bar never gave an Escape).
- The platform dialog's own close (x) or its Escape cannot run the check: it unloads the frame. An unrecorded review (choices held only in the page's memory) is lost, nothing is written (a decision is posted only by Record decision), and the form refreshes (the launcher's close handler). Accepted, same as every other `navigateTo` wizard dialog.

### Launcher: two messages on a failed save

A save that is refused before the dialog opens can show two messages: the platform's own validation notice on the form, and the launcher's error dialog (the error's message). Accepted: the second guarantees the rejection is never silent, and the log carries the type and code only.

### Tests

- New: `DecisionWizard/__tests__/DecisionWizard.hideTitle.test.tsx` (9): embedded keeps the title bar (heading + Close); embedded + hideTitle draws neither and keeps steps/footer; `hideTitle={false}` = absent; the modal wizard (Console form) is a titled dialog; `contentHeader` gets the title bar's exact text, closes at once with nothing unrecorded, and with a choice asks first (Keep deciding closes nothing, Discard closes); `DecisionWizardHost` default keeps the title (modal: titled dialog; in-page: heading + Close).
- Panel (3 new): one level-1 heading inside the Back row, no title-bar Close / counter / window controls; Back returns to the list with nothing unrecorded; Back goes through the discard check. Two existing tests that closed the wizard through the title-bar Close now use Back.
- Launcher (2 new): a rejected save logs once, by type and code, no message or error object, opens nothing, no form refresh; a rejection with no usable error is still reported.
- Widget (`src/client/widgets/spaarke-decisions/src/__tests__/wizardTitleBar.test.tsx`, 2): the dialog is titled; master-detail draws the title bar heading and Close (the widget never passes `hideTitle`).
- Fail-before: removing the `hideTitle` pass-through fails 2; removing the `contentHeader` render fails 10; defaulting `hideTitle` to true fails 3; the old launcher fails the new log test (1; the second launcher test is a guard that passes before and after).
- Runs: shared lib DecisionWizard + RecordDecisions + Worklist + Wizard + the page/launcher tests: 61 suites, 970 tests, 2 snapshots passed (no snapshot or characterization baseline of `DecisionWizard` / `WizardShell` changed); widget jest: 21 suites, 374 passed, 2 skipped (pre-existing); client-lint `--package ui-components` ok; prettier clean on changed files; `tsc --noEmit` shows no error in the changed areas; Vite build of `src/solutions/RecordDecisions` ok (about 1.55 MB).
- Not run: ui-test in a live form (no import or deploy); the Back row's look at 60% x 70% is for task 029's ui-test.

## Review outcome

- **Theme and record-modal review (2026-11-30): approved at `1ab325587f`.** The hideTitle pass-through and the Back row match ADR-050's rule for an embedded wizard under platform chrome; nothing conflicts with the modal-selection direction. Still open: the light platform title bar in dark mode (accepted D1 limit), and 60% x 70% vs createForm, which waits for the dev ui-test.
- **Merge coordination:** the Theme session's task 050 guard (`work/spaarke-mda-darkmode-theme-r3`) has a baseline line `wizard-hide-title|...DecisionItemWizard.tsx` in `scripts/quality/theme-guards.baseline.txt`. This change makes that line stale, and the ratchet fails on a stale entry. Whichever PR merges to master second deletes that one line in the same PR.
- **ontology-r1 (2026-11-30): PASS** on `2636bade13` + `65245cdb1a..1ab325587f` (F2 and all four conditions hold). Known limit K4: `contentHeader` renders outside the shell, so it is for embedded hosts only; the prop doc now says so.
## Dev import and ui-tests (2026-11-30, owner "Yes, import to dev")

**Deployed to spaarkedev1, in task 029 step 6's order:**
- `sprk_recorddecisions` (added to `spaarke_core`) and `sprk_recorddecisions_launcher.js` (added to `SpaarkeMaster`), created and published. Only these two were deployed, with a scoped script. `Deploy-WizardCodePages.ps1` was not used because it pushes every wizard page that has a build output.
- The ribbon was imported by `scripts/Deploy-RecordDecisionsRibbon.ps1 -Apply`. That script uses a ribbon-only `ServiceRequestRibbons` solution and copies the NoAccessEntry precedent; its dry run was clean, and Verify passed.

**Open: the Decisions button does not render.**

What the server holds is correct. `RetrieveEntityRibbon` (`Deploy-RecordDecisionsRibbon.ps1 -Verify` passes) shows:
- the button in `Mscrm.Form.sprk_servicerequest.MainTab.Actions.Controls`, after `FinishStage`, template alias o1 (group template Flexible3);
- its command and its enable rule.

The command appeared about 10 minutes after the import.

The app's form command bar does not have it. The Command Checker for "Form : sprk_servicerequest" does not list the button at all, not even as hidden. The same list does show the old Assign hide from this table's diff.

These did not fix it:
- a scoped re-publish of the table (twice);
- a scoped publish of the Matter Management app (nothing was pending);
- "Regenerate ribbon metadata" in the Command Checker;
- **Publish All on dev (owner's OK, 2026-11-30)**;
- clearing this browser pane's Dynamics client state: IndexedDB, Cache Storage (14 caches), the service worker, localStorage and sessionStorage.

The server metadata version stayed at the same value through all of the above. The earlier theory, that the client was stuck on an older metadata version, was wrong.

The owner checked in their own browser: no button, so it is not this pane's cache.

**Cause found: the server's ribbon caches disagree.** `RetrieveEntityRibbon`, called repeatedly, returns two ribbons:
- on 2 of 6 calls (3 of 8 on a later run): the button, its command and its enable rule;
- on the rest: the button **without** its command and its rule.

A button whose command is not defined is dropped, and is not even listed as hidden, which matches the Command Checker.

The stored rows are clean: one ribbondiff, one ribboncommand and one ribbonrule, all unmanaged and active. So some Dataverse servers still hold a command and rule cache from before the import, and Publish All did not refresh it.

**Script defect, fixed:** `-Verify`, check (c) and `-Apply`'s post-import check tested only that the button exists, on one call. They passed on a lucky call, and `-Apply` would even have refused a re-import as "already present". They now require the button, the command AND the rule on every one of 8 calls. Must-fire on dev: `-Verify` FAIL at 3/8, exit 1. Dry run clean. Must-not-fire on dev is owed after the cache settles.

**Re-import (owner "Yes, re-import", 2026-11-30): no change.**
- Before the import: 5 of 8 calls complete.
- After the import and a scoped publish: 4, 5, 2, 3, 4 and 4 of 8 over about 3 minutes. `-Apply` exited 1.
- Other tables were consistent on all 8 of 8 calls: sprk_communication (7 sprk commands), sprk_document (20) and sprk_matter (20).
- So only sprk_servicerequest is split. It is the only one of these four that had no custom command before this import.

Likely reason the re-import changed nothing: the content was identical, so no command row changed and nothing invalidated the stale servers. Not proven.

**Content-changing re-import (owner "Yes try reimport", 2026-11-30):**
- The command and rule got new ids: `sprk.RecordDecisions.Form.Open.Command` and `sprk.RecordDecisions.Form.NotCreate.EnableRule`.
- The button got its own `Sequence` 20 (it no longer collides with Process's 10).
- The script gained `-AllowReplace`, limited to `sprk.RecordDecisions.Form.*`, and `PositionalBinding = $false`.
- Guard controls passed:
  - with no `-AllowReplace`, (b) refuses (exit 2);
  - a foreign id throws;
  - our three ids pass the dry run;
  - a stray positional argument errors, where before it had silently become `-EnvironmentUrl`.
- After `-Apply`: 2 to 3 of 8 calls complete for 3 minutes, exit 1.

**What the servers hold, per call (8 calls just after that import):**
- 4 current: the new command and rule;
- 3 one import behind: the OLD command and rule;
- 1 from before the first import (about 3.5 h earlier): no command at all.

The button row (ribbondiff) is current on every server. Only the command and rule caches lag, server by server. They do catch up: some moved from "none" to "old" between the imports. But it takes hours, and each import restarts the wait for its new ids.

**So waiting is the fix, not importing again.** In the browser pane the button was still absent right afterwards (the app also caches its ribbon).

**Re-check, 2026-12-01 07:20Z (about 5 hours after the content-changing import; owner "Yes, re-check later"):**
- At 04:12Z `-Verify` passed on 2 of 8 calls. At 07:20Z it passed on **8 of 8** (exit 0).
- The form still showed no button at first: it wasn't in the bar or the overflow. After clearing the pane's IndexedDB, Cache Storage and service worker and reloading, the button was there, in the overflow menu (the pane is narrow, so "Decisions" folds in after Process). My first look after that reload missed it, because a text search doesn't see inside a closed menu. So it is not certain the cache clear was needed.
- **The app reads its own ribbon feed, which is a different cache.** The client takes its ribbon from `GetClientMetadata` (MetadataType `ribbon`, one large app-wide payload), not from `RetrieveEntityRibbon`. At 07:23Z that feed was **one import behind**:
  - the form ribbon carried version 33253781 against metadata version 33257159;
  - the button pointed at the OLD command `sprk.RecordDecisions.Form.Command` with `sprk.RecordDecisions.Form.Saved.EnableRule`;
  - all three were present and consistent, so it renders.
  - When this feed moves to the new ids, it should stay consistent as long as the command moves with the button. If the button ever disappears again, check this feed too, not only `RetrieveEntityRibbon`.
- **The Command checker** (`&ribbondebug=true`, form command bar) lists "Decisions", not hidden, with command `sprk.RecordDecisions.Form.Command`.
- **Click (the real button, not a JS call):** PASS.
  - The launcher loaded and the `sprk_recorddecisions` page loaded with `data=entity=sprk_servicerequest&id=…`.
  - The "Record Decisions" dialog opened (platform title, expand and close). It showed "No open decisions on this record", with no "web resource not found".
- **Close refreshes the form:** PASS. Closing it was followed by a form `$batch` read and the document subgrid reloading.
- The ribbon ui-test is satisfied. Claim and approve are still NOT RUN; they need 025 merged and deployed.

Earlier options, kept for the record:
1. A content-changing re-import. For example, give the Button its own `Sequence` (it has none, and the CustomAction's 10 collides with Process's 10). The command and rule rows then really change. Check (b) refuses any stored row whose content differs from the checked-in diff, so the script needs an explicit, narrow `-AllowReplace` naming our own ids.
2. Wait for the server caches to expire.
3. Raise it with Microsoft support if it persists.

The launcher itself works when called directly (table below).

**ui-tests, run by calling `Spaarke.RecordDecisions.open` (the same call the button makes) from the form:**

| Test | Result |
|---|---|
| Empty state on a service request | PASS: "No open decisions on this record"; one header (the platform title, close and expand); one `GET /api/v1/signals/worklist?set=lanes` returning 200; no `/api/api`. Dev has no decision items on any service request (no intake door yet). |
| A matter with one open Decide item | PASS: the list shows "1 open decision"; the embedded wizard opens with a "Back to decisions" row and the item's headline, with no second title bar; Back returns to the list. |
| Discard check | PASS: after an entry was typed but not recorded, Back asked "Discard unrecorded choices?"; "Discard and close" wrote nothing. |
| First plan load | Failed once ("The decision plan could not be loaded"), right as uac-r2's dev BFF deploy went live (21:46Z). "Try again" loaded it. |
| Only this record's items | PASS: a matter whose Decide signals are not in this user's Decide lane (the route lists it only under Do) shows "No open decisions", the same as the Console would. |
| Dark mode | PASS: the list, wizard, Back row and steps follow the stored theme, and switch live; the platform title bar stays light (accepted D1 limit). |
| Claim and approve an intake item | NOT RUN: dev has no service-request decision items, and task 025's claim route is not on the dev BFF until it merges. |

A test artifact, not a product defect: calling the launcher with `Xrm.Page` while a dialog was already open showed "Form context is not available", because `Xrm.Page` then refers to the dialog. The ribbon passes the form's own PrimaryControl.