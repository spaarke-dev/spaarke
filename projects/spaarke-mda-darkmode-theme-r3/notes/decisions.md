# Decisions — spaarke-mda-darkmode-theme-r3

One entry per binding decision. The project `CLAUDE.md` §3 keeps the one-line outcome and links here.

## 2026-11-29 — D1: platform dialog frame {#d1}
The light `navigateTo` frame is a platform limit (it cannot be themed, hidden or injected into; ADR-050 D-26, Microsoft Learn re-verified 2026-11-29). The owner asked why record launches use it rather than Spaarke's themable `SprkModal`. Answer: no host on model-driven forms mounts `InAppWizardHost`, and ADR-006 restricts ribbon scripts to `navigateTo`. Outcome: spike A tests a form-level host; if it passes, record launches open in `SprkModal` and `navigateTo` stays as the fallback.

## 2026-11-29 — D2: remove Auto {#d2}
Light/Dark only. A stored `auto`, missing or unknown value reads as light; no migration.

## 2026-11-29 — D3: switch placement {#d3}
The switch appears on entity views, entity main forms and full-page custom pages. It never appears in wizards, modals, subgrids, side panes or embedded components.

## 2026-11-29 — D4: stock Fluent {#d4}
No brand palette. ADR-021's theme table is updated to match.

## 2026-11-29 — D5: separate project {#d5}
This is a separate project in its own worktree from master, aligned with r1 and r2 (alignment table in `design.md`).

## 2026-11-29 — ADR-006 amendment, Path B {#adr-006}
There are two tensions, each resolved by amending ADR-006:
1. a form-level host that mounts the shared `InAppWizardHost`, which ribbon scripts call, with a `navigateTo` fallback;
2. a named allowance for `sprk_ThemeMenu.js` to save the preference and reload the shell.

**Timing (owner, 2026-11-29): split.** They land as two revisions, because tasks 020–022 change `sprk_ThemeMenu.js` long before spike A's verdict:
- revision 2.2 (allowance 2) is task 024. It merges in the same PR as task 020, the first change to that script's behaviour.
- revision 2.3 (allowance 1) is task 062. It is drafted after spike A passes and merges with task 061. If spike A fails, 2.3 is never written and 2.2 stands alone.

## 2026-12-07 — ADR-006 revision 2.3: theme-menu dialog resume, Path B {#adr-006-dialog-resume}
Task 041 hand check: switching theme in a record dialog reloads the page and closes the dialog. The fix has `sprk_ThemeMenu.js` write a `sessionStorage` note before the reload and reopen the record once after it. Rule 1a "permits exactly" items (a)-(d), so the note needed an ADR decision. Raised as an ADR conflict; **owner: "Amend ADR-006 in PR"** (Path B).
- Revision 2.3 adds item (e): one key (`spaarke-theme-resume-record`), one reopen with `navigateTo` in the standard dialog (ADR-050), at most 30 seconds old, same theme only, no remote call, no chrome change. A Code Page reads the same note through `resumeThemeDialogRecord` (`@spaarke/ui-components`).
- Rejected: a project exception (Path A; later theme-script changes would meet an undocumented exception) and resuming only Console-hosted dialogs (Path C; a dialog opened from a list would still close).
- Lands in PR #3867 with the Console toggle move. The form host (task 062) takes the next number, revision 2.4; the split timing above is otherwise unchanged.

## 2026-11-29 — Phase 6 scope {#phase-6}
Spike and rollout both happen in r3. Home-grid "New" behaviour is decided after spike A.

## 2026-11-29 — Theme sync reuse {#sync}
`useTheme` gains optional `{ webApi, userId }`. There is no new `useThemeDataverseSync` hook.

## 2026-11-29 — Defaults accepted {#defaults}
The owner accepted these six defaults:
- a stored `auto` reads as light;
- a custom-page switch reloads the shell;
- `ThemeToggle` goes on every full-page sitemap code page;
- ThemeEnforcer is retired if FR-18 covers it;
- the EventCommands fix is minimal;
- deployment is to dev only.

## 2026-11-29 — Header logo follows the theme {#logo}
Owner: the header logo must be black in Light and white in Dark; use whichever option supports that.

Chosen: keep `sprk_ThemeMenu.js`'s logo swap as a named part of ADR-006 revision 2.2 (spec FR-26, task 025).
- The app theme's `logoWebResource` takes one logo and has no Light/Dark variant, so it cannot do this.
- Removing the swap would leave one logo for both modes.
- Limits: it changes only the `src` of the Spaarke logo image, between the two Spaarke logo web resources. This is header DOM access, which Microsoft lists as unsupported, so it fails quietly if the header changes.
- Light reuses the existing black logo `sprk_SpaarkeBlackFullLogoSVG`, found by the regression inventory, instead of recolouring the grey one.

## 2026-11-29 — Regression rule {#regression}
Owner: removing or replacing existing functionality is fine when we are building a better approach. We do not keep code just because it is built. We do leverage what we have when it is consistent with the improved theming.

Applied as: a regression inventory of today's capabilities (`notes/regression-inventory.md`), built from the live code and the r1/r2 records rather than from the r3 review. Each row gets a verdict: keep, reuse (r3 builds on it), replace (named better mechanism and task), or remove (owner-approved). A capability lost with no verdict is a defect.

## 2026-11-29 — To Do dialog frame {#todo-chrome}
Owner: use the right technical approach to achieve dark mode, consistent with the project's goal of one theming approach. They asked why To Do is different from other code pages.

**Why To Do differs.** To Do is not a code page. Smart To Do opens the platform's own `sprk_todo` record form as a `navigateTo` dialog, under an ADR-050 Path A exception: an iframe of `main.aspx` is unsupported. Its OnLoad script (`sprk_todo_hide_tabnav.js` v1.7.0, smart-todo R5 UAT) reaches into the shell document and recolours the dialog frame, and injects a scrollbar stylesheet. No other record dialog or code page does this. The script's own comment notes that the platform paints the frame white even in dark mode.

**Chosen: retire the frame recolour and scrollbar injection** (task 031).
- No supported API themes a platform dialog frame. Microsoft lists DOM access as unsupported, and the patch is a geometry heuristic that a platform update can break silently.
- One rule everywhere:
  - Spaarke-drawn dialogs (wizards) get fully dark frames through `SprkModal` (FR-20).
  - Platform record-form dialogs keep the platform frame (D1), with dark content from the platform's dark mode.
- Visible change: the To Do frame is no longer dark in Dark.
- Rejected: one shared patch applied to every record dialog. It needs an ADR-050 amendment, depends on unsupported DOM, and contradicts the spec's no-chrome-injection scope.


## 2026-11-30 — User-preference table names {#pref-table}
Task 021 found that the code queries `sprk_userpreference` (singular; key `sprk_userpreferenceid`, user lookup `sprk_user`), but dev and the source-controlled solution have `sprk_userpreferences` (plural; entity set `sprk_userpreferenceses`, key `sprk_userpreferencesid`, user lookup `sprk_userid`). The theme save and Dataverse sync that r2 shipped therefore never worked on dev; nothing reported it.

**Owner (2026-11-30): fix the code everywhere.** No schema change. Task 021 corrects the theme queries and the other consumers that use the same wrong names (SmartTodo kanban preferences, Daily Digest preferences), with tests that pin the real names. Issue #684 gets the evidence.

## 2026-11-30 — Record Decisions dialog (intake-pipeline-r1 task 018): modal review

- intake-pipeline-r1 asked this project to review the modal choices of its new ribbon dialog `sprk_recorddecisions`: navigateTo target 2, `OOB_MODAL_SIZES.wizard`, a thin page around the shared `RecordDecisionsPanel`.
- Approved, with one required change: the embedded `DecisionWizard` must take a `hideTitle` pass-through, because ADR-050 requires `WizardShell` embedded with `hideTitle` under platform chrome. The panel draws a content-level "Back to decisions" row instead.
- **Task 061 inventory:** add `sprk_recorddecisions_launcher.js` / `sprk_recorddecisions` to the record launches moved in-app, mounting `RecordDecisionsPanel` in `SprkModal`.
- **Task 050 baseline:** `DecisionItemWizard.tsx` (rule 4) is listed until intake-pipeline adds the attribute. The PR that merges second deletes the line.
- **Hide-until-hover scrollbar (2026-11-30, branch `claude/auto-hide-scrollbar`, ADR-051 amendment session):** `thinScrollbarStyle` / `thinScrollbarDescendantStyle` keep their names and become hide-until-hover (thumb `colorNeutralStroke1`, transparent at rest, 8px), so the task 050 regex needs no change. That branch moves `ThreadList.tsx` onto the spread, so its `thin-scrollbar` baseline line goes stale: the PR that merges second deletes it. It also touches `SprkModal.tsx` scrollbar lines (textual contact only). The rest of #3455 stays a follow-up after both PRs merge.

## 2026-12-04 — Theme switch route after spike B, and a ribbon review {#ribbon-route}
Spike B (task 004) failed: a template-location action in the ApplicationRibbon reached the server ribbon but never the ribbon the app loads (`notes/spikes/spike-b-template-ribbon.md`).

**Owner (2026-12-04): "Yes, per-table route".** Task 040 keeps one source definition, but the script merges it into each table's own entity ribbon from a fresh export, at the locations the 11 working per-table theme menus already use (`Mscrm.HomepageGrid.<table>.MainTab.Actions`, `Mscrm.Form.<table>.MainTab.Actions`). The table list is checked in; adding a table is one line. The global `sprk.Global.ThemeMenu.*` action is removed (it never rendered).

**Owner (2026-12-04): "if we are updating ribbons we should review them to also see others that also need to be fixed or removed".** New task 043 (read-only) reviews every Spaarke ribbon customization in source and on dev before 040: does it reach the app, is its location valid, does its command's script exist, is it in source, is it duplicated or stale. Each gets keep / fix / remove. Theme items go into 040. Items owned by other projects are filed as issues and reported, not edited here. Every removal needs the owner's OK; every dev write stays in an owner-go task.

**Owner (2026-12-04), command-bar standard, given on the Matter list view as an example:**
- A New button uses the + icon and its label has no "+" (Matter shows "+New Matter" today; it should read "New Matter" with the + icon).
- Hide "Show Chart", "Email a Link" and "Flow".
Applied as a standard every Spaarke table's command bar is checked against in task 043 (list views; forms and subgrids are recorded so the owner can confirm whether the same applies there). The fixes ship in task 040's per-table merge, so each table goes through one import.
- Second example, Project list view (2026-12-04): same "+New Project" label and the same three buttons, and the order differs from Matter ("+New Project" after Show Chart; New is first on Matter). Read as: the same button order on every table, New first. To be confirmed by the owner when task 043 reports.
- **Matter main form command bar (owner, 2026-12-04, from a screenshot):**
  - New Matter: + icon, label without "+", first button after Save.
  - New "Create" group (menu) holding Create Event, Create Project, Create To Do, Summarize Files, Find Similar.
  - Icons to add: Create Event, Create Project, Find Similar, Summarize Files, Upload Documents. Create To Do: the Microsoft To Do blue checkmark.
  - Remove: Playbook Library. Hide: Check Access, Add to Queue, Queue Item Details.
  - Not mentioned, so unchanged: Save, Delete, Refresh, Navigator, Push Updates, Access, Word Templates, Run Report, Share.
  - Ownership to settle in 043 before any change: Playbook Library, Summarize Files and Find Similar are defined in the Matter, Event and Project ribbon sources under `infrastructure/dataverse/ribbon/`; Check Access and Access belong to the access-control ribbons (uac-r2).

### Review page answers (owner, 2026-12-04) {#ribbon-review-answers}
Review page: https://claude.ai/artifact/LX9QXPcfWgj34aodbDXvSv (328 changes on 32 tables; data `notes/ribbon-review/command-bars.json`). Owner: "for the To Do icon - do use the 'Microsoft To Do Icon'" and "for other proceed as recommended". Read as: every change row on the page is approved, plus the rows the answers below add.

| # | Decision | Answer |
|---|---|---|
| 1 | Standard on forms and subgrids too | Yes (the by-analogy rows are approved) |
| 2 | Hide Email a Link on forms | Yes (adds a form hide on every table where it shows) |
| 3 | Button order | New first only; no full fixed order for now |
| 4 | Create To Do icon | **The Microsoft To Do icon** (owner-approved specific asset; overrides the recommendation to keep `sprk_ToDoCheckmark32.svg`). It already exists on dev and in source as the web resource `sprk_/icons/apps/microsoft-to-do.svg` (display name "Microsoft To Do Icon"); task 044 uses it unmodified (`$webresource:sprk_/icons/apps/microsoft-to-do.svg`) on the Create To Do button(s) and adds no new copy |
| 5 | Icons | CalendarAdd, FolderAdd, DocumentSearch, TextDescription, ArrowUpload (Fluent), as `sprk_` SVG web resources |
| 6 | Playbook Library | Remove on Matter, Project and Event |
| 7 | Check Access | Hide on every table |
| 8 | Theme switch table list (040) | Only tables in a Spaarke app's navigation |
| 9 | Rule Review on `sprk_ruleset` | Leave; report to the owning project |
| 10 | 6 dead hides on dev | Remove in task 044 |
| 11 | Duplicate / source-only definitions | The owning projects, via the filed issues |
| 12 | 87 default-bar tables | Not changed; only the 32 tables on the page |
| 13 | Hiding Show Chart, Flow, Email a Link for everyone | Confirmed |

Buttons another project owns (Native-create New, Create To Do, Playbook Library and the wizard family) still change only after that project agrees on its issue (task 044 constraint).

### Decision 10 corrected (main session, 2026-12-04) {#dead-hides}
The owner approved "remove the 6 dead hides" on the review's claim that they hide nothing. Task 044 found that claim wrong: the review read the ribbon after the hides, so the targets looked absent because the hides work (`notes/task-044-notes.md`). Four of the six hide live buttons (Show Chart on the `sprk_analysis` list, Import from CSV on `sprk_billingevent`, Process on the Matter and Organization forms); one is redundant (its parent is hidden); one targets a control in no app. Removing them would show buttons the standard hides, which is the opposite of the owner's intent (no visible change). Resolution: keep all six; no unhide rows. **Owner (2026-12-04): "Keep them".**

### #3643 condition from field-mapping-r1 (2026-12-04) {#native-create-condition}
field-mapping-r1: no technical objection to the New label/icon/position change; the owner decides in that session. Condition: the "+New <label>" text is built by `infrastructure/dataverse/ribbon/NativeCreateRibbons/Merge-NativeCreateRibbon.ps1` from `native-create-surfaces.json`, so the new label, icon and position must change there in the same PR as our command-bar rows, with its checks (`tests/scripts/Test-NativeCreateSurfaces.Tests.ps1`, `scripts/Test-NativeCreateSurfaces.ps1 -Verify`, `tests/Spaarke.ArchTests/SecureChildNewCommandAgreementTests.cs`); otherwise the next native-create import restores "+New". Until then our #3643 rows stay skipped.

### Command-bar ownership split with field-mapping-r1 (2026-12-06) {#command-bar-ownership}
Owner, verbatim: "work it out with field-mapping-r1 as to the best approach--the key is we do not want to lose any work or context so ensure that the hand off is clean and everything remains consistent". Agreed with field-mapping-r1 (its reply ~19:40Z: "Yes to 1-5, with two changes"):
1. r3 owns command-bar LAYOUT decisions and live walk-throughs for every table, including where New goes; r3 is the one voice to the owner on bar order. field-mapping-r1 asks the owner nothing more about bar order and forwards any bar answer given there.
2. One writer per node: only `infrastructure/dataverse/ribbon/NativeCreateRibbons/Merge-NativeCreateRibbon.ps1` from `native-create-surfaces.json` writes `sprk.NativeCreate.*` (label, icon, location, Sequence, rules) and `sprk.<t>.fieldmapping.*` (Push Updates). `command-bar-standard.json` never carries a row on them; `Assert-CommandBarRow` refuses one (commit 9219040970, must-fire + must-not-fire tests). For a New move r3 sends the exact location + Sequence; field-mapping-r1 changes its generator, -Verify, Pester and `SecureChildNewCommandAgreementTests` in its own PR.
3. Change (field-mapping-r1): a dev import carrying its NativeCreate change needs the owner's go given in field-mapping-r1's session (its standing rule; a relayed go does not count). A bundled ask tells the owner to answer there too; field-mapping-r1 asks at the same moment.
4. One ribbon import at a time, each exports fresh from dev (so each keeps the other's nodes); after every import both verifiers run (NativeCreate -Verify, ThemeSwitch -Verify), and uac-r2's Access -Verify after a Regenerate. One Regenerate per batch, requested by r3.
5. Recorded here, in project CLAUDE.md §4 and current-task.md; field-mapping-r1 records it in its decisions.md and current-task.md (its project CLAUDE.md only on the owner's word).

Hand-off received from field-mapping-r1:
- (a) Walk-through: `projects/field-mapping-server-write-path-r1/notes/command-bar-walkthrough-2026-12-06.md`, branch `work/field-mapping-server-write-path-r1`, commit 3585907409 (pushed).
- (b) Owner's New placement, decided in field-mapping-r1 before this split (verbatim, in order): "All eight tables", then "sorry - hold on that decision let me better understand", then after the walk-through "After Refresh on all". Form New on the eight NativeCreate-New tables (sprk_matter, sprk_project, sprk_workassignment, sprk_event, sprk_document, sprk_todo, sprk_communication, sprk_reportcard) moves from MainTab.Save 11 to `Mscrm.Form.<t>.MainTab.ModernClient.Controls._children` Sequence 18 (Refresh = RefreshModernButton 17, alone in ModernClient, group seq 11). Grid New unchanged (MainTab.Management 5 where gridButton = add; Report Card none by design). Branch `task/fm-081-new-after-refresh` (PR to follow). Resulting form order: Save, Delete, Refresh, New, Create (Actions 2), Upload (Actions 3) — matches the owner's Matter/Project order.
- (c) Open bar questions now r3's: Navigator on Event, Document, To Do and Communication; the Document form's double Refresh (document management's own `sprk.Document.Refresh.Button` from DocumentRibbons + the platform Refresh); the Report Card list putting Refresh before Show Chart.
- (d) `native-create-surfaces.json` covers 23 tables; the 8 above carry a NativeCreate New, the others only hides and rules from the same generator.
- (e) MCP-R2-049-TEST (a test Matter showing a different bar): field-mapping-r1 still to chase; it reports when found.
- Master's committed SpaarkeMaster RibbonDiffs still show NativeCreate at MainTab.Actions/1 (pre-#3643); r3's SpaarkeMaster re-export (single writer) will change them; send field-mapping-r1 the commit.

## 2026-12-11 — Command-bar decision 14: Document form bar, Event status commands, theme prompt {#command-bar-d14}
Owner answers, verbatim in part (2026-12-11):
- Document form: "one is a custom refresh and other is OOB ... if its not needed on the main form then remove it (and it needs and icon); there is also duplicate delete; other missing icons". **Outcome:** keep Spaarke's Refresh (it also clears the cached check-out state) and Spaarke's Delete (it also removes the SharePoint Embedded file through the BFF); hide the platform Refresh and Delete on the form; modern icons on the 12 Document buttons that drew a placeholder (legacy /_imgs/ribbon/*.png). New icons `sprk_/icons/cmd/download.svg` and `sprk_/icons/cmd/lock-closed.svg` (Fluent paths). Agreement: #3644 issuecomment-7612010183.
- "add eventcommands". **Outcome:** Complete, Reschedule and Reassign on the Event main form, each calling its BFF route as the signed-in user (`POST /api/v1/events/{id}/complete`, `PATCH /api/v1/events/{id}/due-assignee`); Cancel not added (no BFF route). Agreement: #3642 issuecomment-7612010500.
- Report Card list: "follow patter for other entities so they are all consistent". **Outcome:** no change; on dev its list bar already matches Budget's (Delete, Refresh, Show Chart, Run Report, Excel Templates).
- Theme switch reload: warn about unsaved edits: "yes". **Outcome:** `sprk_ThemeMenu.js` asks "Save and switch" / "Cancel" when the form is dirty (live on dev).
- Show Chart on Matter lists stays as it is; Navigator stays off Event, Document, To Do and Communication; 063 Home-grid New stays.

The standard's rows carry `d14:` (14 = the next number after the review table's 13).

## 2026-12-09 — Home-grid "New": keep navigateTo {#home-grid-new}
Owner, verbatim: "(a) Keep navigateTo". Task 063, spec FR-21, Unresolved Question 1.

- **Outcome:** the five list-view launchers in `sprk_wizard_commands.js` (`openCreateMatterStandalone`, `openCreateProjectStandalone`, `openCreateEventStandalone`, `openCreateWorkAssignmentStandalone`, `openCreateTodoStandalone`) keep `navigateTo` with `target: 2` deliberately. No code changes. The light platform frame on these five launches is a known limit. Launches from a record form, a subgrid or VisualHost "+" use the form-level host (tasks 060/061).
- **Spike A Q6 evidence** (`notes/spikes/spike-a-form-host.md` row Q6; `notes/spikes/spike-a/research-q1-q6.md` §4): the only supported in-app React host on a list view is a dataset PCF that becomes the grid, reached from the ribbon only through an undocumented window-level hand-off. A side pane bounds the modal to the pane; a custom page loses views, filters and the command bar. Option (c) was rejected as a large build for five buttons.
- **Option (b), full page `target: 1`, rejected:** the wizard pages run `embedded` (`CreateRecordWizard` sets `hideTitle={embedded}`), so at full page they show no header. `xrmNavigationServiceAdapter.closeDialog` closes by clicking the platform dialog's close button, which a full page does not have, so Cancel/Finish could not close. Making it work needs code-page changes (task 063 escalation trigger).
- **Revisit when:** Microsoft documents a page-level mount point or a themable `navigateTo` frame, or a list-view dataset PCF is built for another reason.

## 2026-12-09 — Form host on all 12 main forms {#form-host-forms}
Owner, verbatim: "yes all 12 main forms". Task 065 places `sprk_Spaarke.Wizards.FormWizardHost` on the 12 unmanaged main forms on dev that launch an in-scope wizard (command bar, subgrid "New" or VisualHost "+"): Matter main form, Project main form, Work Assignment main form, Event main form, Event Assign Work main form, Invoice main form, Budget main form, Document main form, Message main form (sprk_communication), Report Card main form, Analysis main form, Organization main form. Left on `navigateTo`: Contact forms (managed), the "Information" forms, the Event side-pane and modal forms, the To Do form (launches no in-scope wizard) and list-view "New" (#home-grid-new). Document Upload stays on `navigateTo` on every form (in-app renderer not proven; open owner question).

## 2026-12-11 — Task 090 review: two ADR-006 conflicts {#adr006-090}
Owner, verbatim: "Yes, both" (to: Path A for the Event buttons, Path C for the theme menu).
- **Theme menu (Path C):** `sprk_ThemeMenu.js` no longer offers "Save and switch". While the command's form or the page's form has unsaved edits, the switch tells the user to save first and changes nothing; it never saves a record. This replaces the 2026-12-11 "Save and switch" outcome above. Tests: `themeMenuUnsavedEdits.test.ts`.
- **Event commands (Path A):** recorded as spec ADR Tensions row 3; the rebuild as a Code Page is #4188 (DI-009).
