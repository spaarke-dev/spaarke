# Task 044 notes: command-bar standard authored (source only)

Status: authored and committed on `work/spaarke-mda-darkmode-theme-r3`. Nothing was written to Dataverse or Azure (no `-Apply`, no live `-Verify`, no network call). The import is task 041.

rework: none task 044

## What was built

- `infrastructure/dataverse/ribbon/ThemeSwitch/command-bar-standard.json`: 32 tables, 377 entries (338 hide, 21 set, 14 move, 3 remove, 1 group). The 14 move rows came with the follow-up below (new `move` kind in task 040's script and schema).
- Five new Fluent icon SVGs (Fluent System Icons 20 Regular, MIT, path data from `@fluentui/react-icons` 2.0.323) first in `src/client/assets/icons/` (`sprk_CalendarAdd.svg`, ...); **moved by the follow-up below to `SpaarkeMaster/WebResources/sprk_/icons/cmd/<kebab-name>.svg`** (ADR-025). Format as the ribbon-edit skill asks: `viewBox="0 0 20 20"`, `fill="currentColor"`, no width or height. Reused, not copied: `sprk_/icons/cmd/add.svg` (the Add icon for the New buttons) and `sprk_/icons/apps/microsoft-to-do.svg` (decision 4).
- `theme-switch.tables.json` gains `sprk_kpiassessment` and `sprk_memo` (see "Escalations").
- Fixtures `fixtures/command-bar/relabel.json`, `icon.json`, `move.json` (a Sequence change inside one group, through `set`), `empty.json`, and later `move-kind.json` (the `move` kind); 13 new tests in `tests/scripts/Set-ThemeSwitchRibbon.Tests.ps1`; README section.

## Result of the dry run

`pwsh infrastructure/dataverse/ribbon/ThemeSwitch/Set-ThemeSwitchRibbon.ps1` exits 0: `338 change(s) to apply, 25 skipped` (after the follow-up: `338 change(s) to apply, 39 skipped`, the 14 move rows added below, each held for the same owner as its New button's relabel+icon row).

**2026-12-04: the native-create New rows left the standard.** field-mapping-server-write-path-r1 (#3643) asked for them to be removed: its ribbon generator now emits the New label, icon and placement itself (form New at `MainTab.Save` seq 11, list New at `MainTab.Management` seq 5). The 20 rows (10 relabel+icon, 10 move) are gone; the dry run reads `338 change(s) to apply, 19 skipped`, and the mapping test lists the 10 review rows as handed off and checks no entry carries them.

**2026-12-05: every held row is agreed, and decision 8 adds 34 rows** (see "Decision 8" below). The dry run now prints `391 change(s) to apply, 0 skipped`. The table below is the state before that.

| Owner | Rows held (no `agreement` yet) |
|---|---|
| field-mapping-server-write-path-r1 (#3643): native-create New buttons | 10 (+10 move = 20) |
| wizard ribbon family (#3642): New buttons, Matter icons, Playbook Library removes | 12 (+3 move = 15) |
| wizard family + smart-todo (#3642, #3641): the Matter Create menu | 1 |
| smart-todo (#3641): Create To Do icon | 1 |
| Document grid New button (#3644) | 1 (+1 move = 2) |
| Platform hides, applied now | 338 |

An offline merge of every entry into the checked-in `SpaarkeMaster/Entities/*/RibbonDiff.xml` (all 25 held rows treated as agreed) succeeds on 32 of 32 tables, every row lands, and a repeat pass is stable. The test `merges into every table's checked-in RibbonDiff` does this on every run.

## Escalations (not done; the owner or the main session decides)

1. **RESOLVED (owner, 2026-12-04: "Keep them"; `decisions.md#dead-hides`; `ribbon-review.md` corrected in the follow-up below): Decision 10, the six "dead hide" unhides, are NOT authored; task 043's "dead" classification was wrong for most of them.** The review checked the effective ribbon after the hides, so each target is "absent" only because the hide works. Evidence from `ribbon-review/command-bars.json` (found by the adversarial review of this commit; the Charts count was re-checked): `Mscrm.HomepageGrid.sprk_analysis.Charts` is in the feed of 31 other list bars and absent only here; `ImportDataFromCSV` on `sprk_billingevent` is in 30 of 32 list feeds and absent here; both `MBPF.ConvertTo` targets are the "Process" button, which sits on the **Form** bar of 30 tables and is absent only on `sprk_matter` and `sprk_organization` (the review filed it under HomepageGrid by id prefix); `ExportToExcel.MenuSection.Hide` is redundant, since the parent `sprk.Mscrm.SubGrid.sprk_analysis.ExportToExcel.Hide` already hides it; `CustomizePreviewPane` is in no app feed with or without the hide. Removing the four live hides would reveal a button, including Show Chart on the sprk_analysis list, which contradicts the owner's hide standard. Task 040's `-Verify` also demands the unhide location exist in the effective ribbon (so a truly dead hide cannot pass), and the loader demands `ownedBy` and an agreement comment for an unhide. The six: `sprk.Mscrm.HomepageGrid.sprk_analysis.Charts.Hide`, `sprk.Mscrm.SubGrid.sprk_analysis.ExportToExcel.MenuSection.Hide`, `sprk.Mscrm.HomepageGrid.sprk_billingevent.ImportDataFromCSV.Hide`, `sprk.Mscrm.HomepageGrid.sprk_matter.CustomizePreviewPane.Hide`, `sprk.Mscrm.HomepageGrid.sprk_matter.MBPF.ConvertTo.Hide`, `sprk.Mscrm.HomepageGrid.sprk_organization.MBPF.ConvertTo.Hide`. Need: the owner decides each (show the control, or leave it hidden and correct `ribbon-review.md` lines about these six); removing a truly redundant hide needs a new kind in 040's script.
2. **RESOLVED by the follow-up below (`move` kind, 14 move rows): the "move" part of the 14 `relabel+icon+move` rows was not expressible.** `set` cannot change `Location` (the schema refuses it; test `a move across groups cannot be written`). New sits in the MainTab Actions group at Sequence 1 on every table except the Matter grid (Management group, Sequence 5, already first). Moving it to the first group needs a `Location` change, and on the Matter form Upload Documents sits at Sequence 0. Those rows carry the relabel and the icon only. Need: a `move` kind or a `Location` attribute in task 040's script and schema, then a follow-up row.
3. **Tables added to `theme-switch.tables.json`: `sprk_kpiassessment`, `sprk_memo`.** The loader refuses a standard that names a table outside the list, and both tables carry approved review rows and appear in a Spaarke app. They now also get the Theme switch. Undo: remove them from the list and from the standard together.

## Known limits and follow-ups for task 041 and the owners

- **Task 041's POML is stale against this commit** (not edited here: it is another task's file). Its step 7 says "only theme nodes may change", but the re-export will now carry 338 new HideCustomActions on 32 tables; it also names no held rows, no icon precondition and no command-bar verification. Amend 041 before it runs. A one-table pilot needs `-StandardPath` pointing at a filtered standard: the loader refuses a standard that names a table outside the `-TablesPath` list (README now says so).
- **The Create menu names two owners (#3642, #3641) but the schema takes one `agreement` URL**, so one comment applies the row. Enter it only when both owners have agreed in it.
- **Playbook Library's owner in the review data is "AI platform"**; the standard uses the wizard family (#3642), as `ribbon-review.md` does. The #3642 agreement should include the playbook owner.
- **The Event and Project Playbook Library removes (decision 6) are no-ops against the live ribbon:** both buttons exist only in source (`EventRibbons/customizations.xml`, `ProjectRibbons/customizations.xml`), not in SpaarkeMaster. The real removal is deleting those source definitions under #3642. The row stays so the intent is recorded.
- **No guard checks that an icon web resource exists in the environment.** The five new icons are now SpaarkeMaster web resources (`.data.xml` plus a solution component entry), so they reach the environment when SpaarkeMaster is imported or deployed, not through `scripts/Deploy-RibbonIcons.ps1`. Make "icons present on the environment" a 041 precondition before any held icon row is agreed.
- **The New buttons use the `$webresource:` Add icon** (decision 5: reuse an existing + web resource) rather than the built-in `ModernImage="Add"` the Create menu uses. Same glyph, a second mechanism and one web-resource dependency; `"ModernImage": "Add"` would drop the dependency if the owner prefers.
- **A New button has two rows (relabel+icon, and move), each with its own `agreement`.** Put the move in the text the owners agree to, and enter the comment URL on both rows; entering it on only one applies only that part.
- `sprk_kpiassessment` and `sprk_memo` now get the Theme switch although the list's basis is navigation tables (decision 8); owner to confirm.

## Judgement calls (change if the owner disagrees)

- The Create menu icon is `Add` (the owner did not name one).
- The Document grid New button's owner is written as "document management (#3644)": the brief named no owner for it.
- Email a Link (decision 2) is hidden on forms only, where the form's current bar shows it. Flow on forms is not hidden: no review row or decision approves it.
- The Create To Do icon is applied on the Matter form only (the only place the Create To Do button exists).
- Icon source folder is `src/client/assets/icons/` (where `sprk_OpenInDesktopIcon.svg` and the other `sprk_` icons live), not the `src/client/webresources/icons/` the POML names (`src/client/webresources/` has only `js/` and `ribbon/`, no icons folder).
- **ADR-025 tension (icon naming): RESOLVED by the follow-up below (the five icons now follow ADR-025). The original text:**  ADR-025 describes command icons as `sprk_/icons/cmd/<name>.svg` in the SpaarkeMaster solution, managed through the `spaarke-icons` manifest. The repo also has a flat precedent for ribbon icons: `src/client/assets/icons/sprk_<Name>.svg`, deployed by `scripts/Deploy-RibbonIcons.ps1` and referenced as `$webresource:sprk_<Name>.svg` (the Document ribbon icons, the smart-todo checkmarks). The owner asked only for `sprk_` SVG web resources, so the five follow the flat precedent (Path C-compatible: either location holds the same SVG). Task 041 or the owner picks the deploy path: add them to `Deploy-RibbonIcons.ps1`, or move them under `SpaarkeMaster/WebResources/sprk_/icons/cmd/` with a `.data.xml` and a Solution.xml root component, and then change the five names in the standard. No ADR amendment is proposed.
- The five new icons must exist as web resources on the environment before task 041 imports a row that names them, or the buttons show no icon. They are held rows (owner agreement pending), so nothing imports them yet.
- Order note (K class): the second merge pass re-orders the theme CustomAction relative to appended hides, so idempotence is the node set after pass 1 equals after pass 3, and pass 2 equals pass 3 byte for byte. Not a defect (the order has no meaning to Dataverse).

## Tests

- 13 new tests; the full file was 200 tests at task 044 and is 228 after the follow-up, all pass under Pester 5.7.1.
- Before the standard was authored (empty `command-bar-standard.json`), 7 of the new tests fail (counts, traceability, decisions 2/6/7, Create menu, ownership counts, dry run, icon sources); the 4 relabel/icon/move fixture tests exercise the unchanged script and pass either way, as they should.
- Two existing helpers had to change because the real standard is no longer empty: `Get-ChildProcessResult` now passes `-StandardPath fixtures/command-bar/empty.json` whenever a test swaps in a fixture `-TablesPath` (the loader refuses a standard that names a table outside the list), and the `-Apply` tests' `$script:NoStandard` loads that empty fixture instead of the real file (its name always meant "no standard").
- ADR-038: the real-source merge test reads 32 checked-in RibbonDiffs, which is a cost on every run (about 3 s). Justification: it is the only check that the authored rows are mergeable into the real sources, which no fixture can show; it is offline and deterministic.

## Follow-up: `move` kind, icons per ADR-025, ribbon-review correction

Nothing was written to Dataverse or Azure (no `-Apply`, no live `-Verify`, no network call).

### The `move` kind (task 040's script and schema)

`{kind: "move", bar, row, control, location, sequence, ownedBy, agreement}`: changes a top-level CustomAction's `Location` to another group's `Controls._children` on the SAME bar, and its `Sequence` (also set on a named control, as `set` does). Guards (all before any change; tests in `command-bar move ...`): `control` must be defined in the table's RibbonDiff (a Button or FlyoutAnchor that is the top-level control of its CustomAction, or the CustomAction id); a control nested in another flyout or menu is refused; the CustomAction must already be on the row's bar (a CustomAction already at the destination is the change's own earlier output, so a second run is a no-op); the destination must end `.Controls._children`, be on the row's bar and start `Mscrm.<bar>.<table>.` (the loader refuses another bar, another table or a location inside another menu); `ownedBy` rules as `set`. `-Verify` (positive): the control is in the effective ribbon, its nearest `Controls` ancestor is the destination group's, its own Sequence (when it has one) is the row's, and it sits in Sequence order among that group's controls (a sibling with a higher Sequence must follow it, one with a lower must precede it). `-Verify` finds the control by its id, so the row names the Button, not the CustomAction.

### Where New goes, per table (14 move rows; rows stay held for their owners)

Evidence: the checked-in `SpaarkeMaster/Entities/*/RibbonDiff.xml` and the feed order in `ribbon-review/command-bars.json`. Today every one of these New buttons is a CustomAction in the `MainTab.Actions` group at Sequence 1. On every list bar the group order is `MainTab.Management` first, and Management holds the platform New (`NewRecordForBPFEntity`, Sequence 10), Edit (20) and the rest; on every form bar the order is `MainTab.Save` first (Save at 10; the next control is at 15 or more: Document's Check-in at 15, `SaveAsComplete` at 20 elsewhere, `NewRecordForBPFEntity` at 45), then `MainTab.ModernClient`, then `MainTab.Actions`. Precedents in this repo: the Matter list New already sits in `MainTab.Management` at Sequence 5 (`SpaarkeMaster/Entities/sprk_Matter/RibbonDiff.xml`), and the Document form Check-in/Check-out/Discard sit in `MainTab.Save` at 15 to 17 (`MainTab.Save.Controls._children`). So: list view, Management group, Sequence 5 (before the platform New at 10); form, Save group, Sequence 11 (right after Save at 10, before the next control at 15 or more). The Matter list New is not moved (already first; the review row has no `move`), which is why there are 14 rows, not 15. On the Matter form, Upload Documents at Sequence 0 sits in the Actions group, so it no longer competes with New.

| Table | Bar | New control | From | To (group `.Controls._children`, Sequence) |
|---|---|---|---|---|
| sprk_communication | HomepageGrid | `sprk.NativeCreate.sprk_communication.Grid.New` | Actions, 1 | `Mscrm.HomepageGrid.sprk_communication.MainTab.Management`, 5 |
| sprk_communication | Form | `sprk.NativeCreate.sprk_communication.Form.New` | Actions, 1 | `Mscrm.Form.sprk_communication.MainTab.Save`, 11 |
| sprk_document | HomepageGrid | `sprk.Document.NewUpload.Grid.Button` | Actions, 1 | `Mscrm.HomepageGrid.sprk_document.MainTab.Management`, 5 |
| sprk_document | Form | `sprk.NativeCreate.sprk_document.Form.New` | Actions, 1 | `Mscrm.Form.sprk_document.MainTab.Save`, 11 (before Check-in at 15) |
| sprk_event | HomepageGrid | `sprk.Event.NewWizard.Grid.Button` | Actions, 1 | `Mscrm.HomepageGrid.sprk_event.MainTab.Management`, 5 |
| sprk_event | Form | `sprk.NativeCreate.sprk_event.Form.New` | Actions, 1 | `Mscrm.Form.sprk_event.MainTab.Save`, 11 |
| sprk_matter | Form | `sprk.NativeCreate.sprk_matter.Form.New` | Actions, 1 | `Mscrm.Form.sprk_matter.MainTab.Save`, 11 |
| sprk_project | HomepageGrid | `sprk.Project.NewWizard.Grid.Button` | Actions, 1 | `Mscrm.HomepageGrid.sprk_project.MainTab.Management`, 5 |
| sprk_project | Form | `sprk.NativeCreate.sprk_project.Form.New` | Actions, 1 | `Mscrm.Form.sprk_project.MainTab.Save`, 11 |
| sprk_reportcard | Form | `sprk.NativeCreate.sprk_reportcard.Form.New` | Actions, 1 | `Mscrm.Form.sprk_reportcard.MainTab.Save`, 11 |
| sprk_todo | HomepageGrid | `sprk.NativeCreate.sprk_todo.Grid.New` | Actions, 1 | `Mscrm.HomepageGrid.sprk_todo.MainTab.Management`, 5 |
| sprk_todo | Form | `sprk.NativeCreate.sprk_todo.Form.New` | Actions, 1 | `Mscrm.Form.sprk_todo.MainTab.Save`, 11 |
| sprk_workassignment | HomepageGrid | `sprk.WorkAssignment.NewWizard.Grid.Button` | Actions, 1 | `Mscrm.HomepageGrid.sprk_workassignment.MainTab.Management`, 5 |
| sprk_workassignment | Form | `sprk.NativeCreate.sprk_workassignment.Form.New` | Actions, 1 | `Mscrm.Form.sprk_workassignment.MainTab.Save`, 11 |

Owners and holds: unchanged from the New buttons' relabel+icon rows (#3643 for the ten native-create ones, #3642 for the three wizard ones, #3644 for the Document grid). Every move row has `ownedBy` and no `agreement`, so the dry run lists it as SKIPPED. An offline merge of all 377 entries into the 32 checked-in RibbonDiffs (every held row treated as agreed) lands every move at the listed Location and Sequence.

### Icons placed per ADR-025

`git mv` of the five SVGs to `src/dataverse/solutions/SpaarkeMaster/WebResources/sprk_/icons/cmd/`: `calendar-add.svg`, `folder-add.svg`, `document-search.svg`, `text-description.svg`, `arrow-upload.svg`. Each has a `<name>.svg.data.xml` beside it in the exact shape of `add.svg.data.xml` (BOM, CRLF, new WebResourceId GUID, `FileName` `/WebResources/sprk_iconscmd<name>svg<GUID>`) and a `<RootComponent type="61" schemaName="sprk_/icons/cmd/<name>.svg" behavior="0" />` in `Other/Solution.xml` (add.svg is registered nowhere else: not in `Other/Customizations.xml`). References changed to `$webresource:sprk_/icons/cmd/<name>.svg` in `command-bar-standard.json`, `fixtures/command-bar/icon.json` and the tests. The SVGs follow the ribbon-edit skill (`viewBox="0 0 20 20"`, `fill="currentColor"` on the svg, no width or height, no hard-coded colours); a test asserts it and the data.xml shape, GUID uniqueness and the solution entry.

Observations, not changed (outside the brief):

- **`add.svg` does not follow the skill's rule**: `<svg width="20" height="20" ... fill="none">` with the colour on the path. The ribbon-edit skill says width/height make a ribbon icon not show. Every New row uses `add.svg`, as do other cmd icons (all 40 other `cmd/*.svg` have width and height; only the five new ones follow the skill). If the New buttons show no icon after 041, this is the first thing to check; the fix would be a new add icon without width/height (or editing add.svg, which other buttons use). Not verified live.
- `cmd/document-viewer.svg` is the same Fluent glyph as the new `document-search.svg` (`DocumentSearch20Regular`). Kept as the brief says; one of them could go.
- The `spaarke-icons` manifest (ADR-025, `icon-manifest.json`) is in another repository, so the five icons are not registered there from this change.

### `ribbon-review.md` corrected

The six hides of decision 10 were called "dead"; they are not (task 044 escalation 1, owner 2026-12-04: keep all six). Corrected: finding 7, the sentence under section 4, the six element rows in 5.2 (target and verdict cells, now `keep`), a note at the end of section 5, the `sprk_analysis` sentence in finding 5, and owner question 10.

### Not verified live

That the effective ribbon puts a moved Button directly in the destination group's `Controls` element and keeps its `Sequence` (what `-Verify`'s move check reads). If it wraps differently, the first `-Verify` names the control and the parent it found. Task 041's first run should confirm on one table, the Document form (it already has controls in the Save group).
## Decision 8: deploy the source-only wizard and Create To Do form buttons (owner, 2026-12-05)

The owner decided to deploy the form buttons that exist only in the checked-in ribbon sources and were never imported, closing #3641 (smart-todo) and #3642 (wizard ribbon family). Both owners agreed in issue comments (#3641: https://github.com/spaarke-dev/spaarke/issues/3641#issuecomment-7440514847; #3642: https://github.com/spaarke-dev/spaarke/issues/3642#issuecomment-7440515121), and #3644 agreed for the Document grid New button (https://github.com/spaarke-dev/spaarke/issues/3644#issuecomment-7440515401). The 19 held review rows now carry those agreements (the Matter Create menu takes the #3642 comment), so the dry run applies every row and skips none.

- **New kind `add`** in `Set-ThemeSwitchRibbon.ps1` and the schema: `{fragment, customActions}` merges the named CustomActions from a repo-relative source fragment with the commands, rules and labels they name, in the same pass and before the table's other rows (so the `set` and `group` rows below act on the buttons it deploys). A definition already in the RibbonDiff is skipped when canonically identical and stops the merge when different. A CustomAction already in the RibbonDiff (deployed by an earlier run, then re-exported with renamed labels, the icons and the menu placement) is kept and only its controls and commands are compared, so a re-run of `-Apply` stays idempotent.
- **34 `d8:` rows.** Create To Do on ten forms (`add` from each family's `createtodo-button.xml` plus a `set` row with `sprk_/icons/apps/microsoft-to-do.svg`, as on Matter). On the Project and Event forms: `add` rows for Upload Documents, Summarize Files and Find Similar from `ProjectRibbons/customizations.xml` / `EventRibbons/customizations.xml` (Playbook Library is not added; decision 6 removes it), `set` rows with the Matter icons, and a Create menu (`group`, the Matter shape, Sequence 2 in `MainTab.Actions`) holding Create To Do, Summarize Files and Find Similar; Upload Documents stays on the bar.
- **Library name.** The ten `createtodo-button.xml` files and the Project and Event `customizations.xml` called `$webresource:sprk_wizard_commands.js`; the web resource on the environment has no extension, so they now call `$webresource:sprk_wizard_commands` (#3641).
- **Create-privilege rules carried across.** Create To Do references `sprk.CreatePrivilege.sprk_todo.DisplayRule` and Upload Documents `sprk.CreatePrivilege.sprk_document.DisplayRule`, each one `EntityPrivilegeRule` (Create, Basic) as unified-access-control-r2's create-privilege `-Verify` expects; Summarize Files and Find Similar have no create-privilege rule. An identical rule already in the target is skipped.
- **`d6` remove rows kept.** Playbook Library on Project and Event is not deployed and no row adds it; a `remove` of an absent CustomAction changes nothing.

| Decision code | Entry | State |
|---|---|---|
| `d8:contact/Form/sprk.Wizard.Contact.CreateTodo.Button` | contact #9 add sprk.Wizard.Contact.CreateTodo.CustomAction from `infrastructure/dataverse/ribbon/ContactRibbons/createtodo-button.xml` | applied (agreement recorded, #3641) |
| `d8:contact/Form/sprk.Wizard.Contact.CreateTodo.Button` | contact #10 set sprk.Wizard.Contact.CreateTodo.Button icon `sprk_/icons/apps/microsoft-to-do.svg` | applied (agreement recorded, #3641) |
| `d8:sprk_analysis/Form/sprk.Wizard.Analysis.CreateTodo.Button` | sprk_analysis #7 add sprk.Wizard.Analysis.CreateTodo.CustomAction from `infrastructure/dataverse/ribbon/AnalysisRibbons/createtodo-button.xml` | applied (agreement recorded, #3641) |
| `d8:sprk_analysis/Form/sprk.Wizard.Analysis.CreateTodo.Button` | sprk_analysis #8 set sprk.Wizard.Analysis.CreateTodo.Button icon `sprk_/icons/apps/microsoft-to-do.svg` | applied (agreement recorded, #3641) |
| `d8:sprk_budget/Form/sprk.Wizard.Budget.CreateTodo.Button` | sprk_budget #12 add sprk.Wizard.Budget.CreateTodo.CustomAction from `infrastructure/dataverse/ribbon/BudgetRibbons/createtodo-button.xml` | applied (agreement recorded, #3641) |
| `d8:sprk_budget/Form/sprk.Wizard.Budget.CreateTodo.Button` | sprk_budget #13 set sprk.Wizard.Budget.CreateTodo.Button icon `sprk_/icons/apps/microsoft-to-do.svg` | applied (agreement recorded, #3641) |
| `d8:sprk_communication/Form/sprk.Wizard.Communication.CreateTodo.Button` | sprk_communication #12 add sprk.Wizard.Communication.CreateTodo.CustomAction from `infrastructure/dataverse/ribbon/CommunicationRibbons/createtodo-button.xml` | applied (agreement recorded, #3641) |
| `d8:sprk_communication/Form/sprk.Wizard.Communication.CreateTodo.Button` | sprk_communication #13 set sprk.Wizard.Communication.CreateTodo.Button icon `sprk_/icons/apps/microsoft-to-do.svg` | applied (agreement recorded, #3641) |
| `d8:sprk_document/Form/sprk.Wizard.Document.CreateTodo.Button` | sprk_document #14 add sprk.Wizard.Document.CreateTodo.CustomAction from `infrastructure/dataverse/ribbon/DocumentRibbons/createtodo-button.xml` | applied (agreement recorded, #3641) |
| `d8:sprk_document/Form/sprk.Wizard.Document.CreateTodo.Button` | sprk_document #15 set sprk.Wizard.Document.CreateTodo.Button icon `sprk_/icons/apps/microsoft-to-do.svg` | applied (agreement recorded, #3641) |
| `d8:sprk_event/Form/sprk.Wizard.Event.CreateTodo.Button` | sprk_event #15 add sprk.Wizard.Event.CreateTodo.CustomAction from `infrastructure/dataverse/ribbon/EventRibbons/createtodo-button.xml` | applied (agreement recorded, #3641) |
| `d8:sprk_event/Form/sprk.Wizard.Event.CreateTodo.Button` | sprk_event #16 set sprk.Wizard.Event.CreateTodo.Button icon `sprk_/icons/apps/microsoft-to-do.svg` | applied (agreement recorded, #3641) |
| `d8:sprk_event/Form/sprk.Wizard.Event.UploadDocuments.Button` | sprk_event #17 add sprk.Wizard.Event.UploadDocuments.CustomAction from `infrastructure/dataverse/ribbon/EventRibbons/customizations.xml` | applied (agreement recorded, #3642) |
| `d8:sprk_event/Form/sprk.Wizard.Event.SummarizeFiles.Button` | sprk_event #18 add sprk.Wizard.Event.SummarizeFiles.CustomAction from `infrastructure/dataverse/ribbon/EventRibbons/customizations.xml` | applied (agreement recorded, #3642) |
| `d8:sprk_event/Form/sprk.Wizard.Event.FindSimilar.Button` | sprk_event #19 add sprk.Wizard.Event.FindSimilar.CustomAction from `infrastructure/dataverse/ribbon/EventRibbons/customizations.xml` | applied (agreement recorded, #3642) |
| `d8:sprk_event/Form/sprk.Wizard.Event.UploadDocuments.Button` | sprk_event #20 set sprk.Wizard.Event.UploadDocuments.Button icon `sprk_/icons/cmd/arrow-upload.svg` | applied (agreement recorded, #3642) |
| `d8:sprk_event/Form/sprk.Wizard.Event.SummarizeFiles.Button` | sprk_event #21 set sprk.Wizard.Event.SummarizeFiles.Button icon `sprk_/icons/cmd/text-description.svg` | applied (agreement recorded, #3642) |
| `d8:sprk_event/Form/sprk.Wizard.Event.FindSimilar.Button` | sprk_event #22 set sprk.Wizard.Event.FindSimilar.Button icon `sprk_/icons/cmd/document-search.svg` | applied (agreement recorded, #3642) |
| `d8:sprk_event/Form/sprk.Wizard.Event.CreateTodo.Button + d8:sprk_event/Form/sprk.Wizard.Event.SummarizeFiles.Button + d8:sprk_event/Form/sprk.Wizard.Event.FindSimilar.Button` | sprk_event #23 group sprk.CommandBar.sprk_event.Form.Create (sprk.Wizard.Event.CreateTodo.Button, sprk.Wizard.Event.SummarizeFiles.Button, sprk.Wizard.Event.FindSimilar.Button) | applied (agreement recorded, #3642) |
| `d8:sprk_invoice/Form/sprk.Wizard.Invoice.CreateTodo.Button` | sprk_invoice #12 add sprk.Wizard.Invoice.CreateTodo.CustomAction from `infrastructure/dataverse/ribbon/InvoiceRibbons/createtodo-button.xml` | applied (agreement recorded, #3641) |
| `d8:sprk_invoice/Form/sprk.Wizard.Invoice.CreateTodo.Button` | sprk_invoice #13 set sprk.Wizard.Invoice.CreateTodo.Button icon `sprk_/icons/apps/microsoft-to-do.svg` | applied (agreement recorded, #3641) |
| `d8:sprk_organization/Form/sprk.Wizard.Organization.CreateTodo.Button` | sprk_organization #7 add sprk.Wizard.Organization.CreateTodo.CustomAction from `infrastructure/dataverse/ribbon/OrganizationRibbons/createtodo-button.xml` | applied (agreement recorded, #3641) |
| `d8:sprk_organization/Form/sprk.Wizard.Organization.CreateTodo.Button` | sprk_organization #8 set sprk.Wizard.Organization.CreateTodo.Button icon `sprk_/icons/apps/microsoft-to-do.svg` | applied (agreement recorded, #3641) |
| `d8:sprk_project/Form/sprk.Wizard.Project.CreateTodo.Button` | sprk_project #15 add sprk.Wizard.Project.CreateTodo.CustomAction from `infrastructure/dataverse/ribbon/ProjectRibbons/createtodo-button.xml` | applied (agreement recorded, #3641) |
| `d8:sprk_project/Form/sprk.Wizard.Project.CreateTodo.Button` | sprk_project #16 set sprk.Wizard.Project.CreateTodo.Button icon `sprk_/icons/apps/microsoft-to-do.svg` | applied (agreement recorded, #3641) |
| `d8:sprk_project/Form/sprk.Wizard.Project.UploadDocuments.Button` | sprk_project #17 add sprk.Wizard.Project.UploadDocuments.CustomAction from `infrastructure/dataverse/ribbon/ProjectRibbons/customizations.xml` | applied (agreement recorded, #3642) |
| `d8:sprk_project/Form/sprk.Wizard.Project.SummarizeFiles.Button` | sprk_project #18 add sprk.Wizard.Project.SummarizeFiles.CustomAction from `infrastructure/dataverse/ribbon/ProjectRibbons/customizations.xml` | applied (agreement recorded, #3642) |
| `d8:sprk_project/Form/sprk.Wizard.Project.FindSimilar.Button` | sprk_project #19 add sprk.Wizard.Project.FindSimilar.CustomAction from `infrastructure/dataverse/ribbon/ProjectRibbons/customizations.xml` | applied (agreement recorded, #3642) |
| `d8:sprk_project/Form/sprk.Wizard.Project.UploadDocuments.Button` | sprk_project #20 set sprk.Wizard.Project.UploadDocuments.Button icon `sprk_/icons/cmd/arrow-upload.svg` | applied (agreement recorded, #3642) |
| `d8:sprk_project/Form/sprk.Wizard.Project.SummarizeFiles.Button` | sprk_project #21 set sprk.Wizard.Project.SummarizeFiles.Button icon `sprk_/icons/cmd/text-description.svg` | applied (agreement recorded, #3642) |
| `d8:sprk_project/Form/sprk.Wizard.Project.FindSimilar.Button` | sprk_project #22 set sprk.Wizard.Project.FindSimilar.Button icon `sprk_/icons/cmd/document-search.svg` | applied (agreement recorded, #3642) |
| `d8:sprk_project/Form/sprk.Wizard.Project.CreateTodo.Button + d8:sprk_project/Form/sprk.Wizard.Project.SummarizeFiles.Button + d8:sprk_project/Form/sprk.Wizard.Project.FindSimilar.Button` | sprk_project #23 group sprk.CommandBar.sprk_project.Form.Create (sprk.Wizard.Project.CreateTodo.Button, sprk.Wizard.Project.SummarizeFiles.Button, sprk.Wizard.Project.FindSimilar.Button) | applied (agreement recorded, #3642) |
| `d8:sprk_workassignment/Form/sprk.Wizard.WorkAssignment.CreateTodo.Button` | sprk_workassignment #14 add sprk.Wizard.WorkAssignment.CreateTodo.CustomAction from `infrastructure/dataverse/ribbon/WorkAssignmentRibbons/createtodo-button.xml` | applied (agreement recorded, #3641) |
| `d8:sprk_workassignment/Form/sprk.Wizard.WorkAssignment.CreateTodo.Button` | sprk_workassignment #15 set sprk.Wizard.WorkAssignment.CreateTodo.Button icon `sprk_/icons/apps/microsoft-to-do.svg` | applied (agreement recorded, #3641) |

## Mapping: review code to entry to state

`<table> #n` is the entry's position in that table's array in `command-bar-standard.json`. Rows marked `d2`, `d4`, `d6` come from owner decisions 2, 4 and 6 (the `d8` rows of decision 8 are listed in the section above). 510 review rows (328 top level, 182 children hidden with their parent) plus 35 decision rows (32 `d2`, 1 `d4`, 2 `d6`) and 4 repeats inside the Create menu group row.

| Review code | Entry | State |
|---|---|---|
| `account/HomepageGrid/Mscrm.HomepageGrid.account.Charts` | account #1 hide Mscrm.HomepageGrid.account.Charts | applied now |
| `account/HomepageGrid/Mscrm.HomepageGrid.account.Send` | account #2 hide Mscrm.HomepageGrid.account.Send | applied now |
| `account/HomepageGrid/Mscrm.HomepageGrid.account.Send.Selected` | account #2 hide Mscrm.HomepageGrid.account.Send (child, hidden with its parent) | applied now |
| `account/HomepageGrid/Mscrm.HomepageGrid.account.Send.View` | account #2 hide Mscrm.HomepageGrid.account.Send (child, hidden with its parent) | applied now |
| `account/HomepageGrid/Mscrm.HomepageGrid.account.Flows.RefreshCommandBar` | account #3 hide Mscrm.HomepageGrid.account.Flows.RefreshCommandBar | applied now |
| `account/HomepageGrid/Mscrm.HomepageGrid.account.Flows.RefreshCommandBar.Flows` | account #4 hide Mscrm.HomepageGrid.account.Flows.RefreshCommandBar.Flows | applied now |
| `account/HomepageGrid/Mscrm.HomepageGrid.account.Flows.RefreshCommandBar.ManageFlows` | account #4 hide Mscrm.HomepageGrid.account.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `account/HomepageGrid/Mscrm.HomepageGrid.account.Flows.RefreshCommandBar.RunFlow` | account #4 hide Mscrm.HomepageGrid.account.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `account/HomepageGrid/Mscrm.HomepageGrid.account.Flows.RefreshCommandBar.RunWorkflow` | account #4 hide Mscrm.HomepageGrid.account.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `account/Form/AccessChecker.OpenDialog.account.Button` | account #5 hide AccessChecker.OpenDialog.account.Button | applied now |
| `account/Form/Mscrm.Form.account.AddToQueue` | account #6 hide Mscrm.Form.account.AddToQueue | applied now |
| `account/Form/Mscrm.Form.account.QueueItemDetail` | account #7 hide Mscrm.Form.account.QueueItemDetail | applied now |
| `account/SubGrid/Mscrm.SubGrid.account.SendSelected` | account #8 hide Mscrm.SubGrid.account.SendSelected | applied now |
| `account/SubGrid/Mscrm.SubGrid.account.Charts` | account #9 hide Mscrm.SubGrid.account.Charts | applied now |
| `account/SubGrid/Mscrm.SubGrid.account.ChangeLayout.LeftRight` | account #9 hide Mscrm.SubGrid.account.Charts (child, hidden with its parent) | applied now |
| `account/SubGrid/Mscrm.SubGrid.account.Flows.RefreshCommandBar` | account #10 hide Mscrm.SubGrid.account.Flows.RefreshCommandBar | applied now |
| `d2:account/Form/Mscrm.Form.account.SendSelected` | account #11 hide Mscrm.Form.account.SendSelected | applied now |
| `contact/HomepageGrid/Mscrm.HomepageGrid.contact.Charts` | contact #1 hide Mscrm.HomepageGrid.contact.Charts | applied now |
| `contact/HomepageGrid/Mscrm.HomepageGrid.contact.Send` | contact #2 hide Mscrm.HomepageGrid.contact.Send | applied now |
| `contact/HomepageGrid/Mscrm.HomepageGrid.contact.Send.Selected` | contact #2 hide Mscrm.HomepageGrid.contact.Send (child, hidden with its parent) | applied now |
| `contact/HomepageGrid/Mscrm.HomepageGrid.contact.Send.View` | contact #2 hide Mscrm.HomepageGrid.contact.Send (child, hidden with its parent) | applied now |
| `contact/Form/AccessChecker.OpenDialog.contact.Button` | contact #3 hide AccessChecker.OpenDialog.contact.Button | applied now |
| `contact/Form/Mscrm.Form.contact.AddToQueue` | contact #4 hide Mscrm.Form.contact.AddToQueue | applied now |
| `contact/Form/Mscrm.Form.contact.QueueItemDetail` | contact #5 hide Mscrm.Form.contact.QueueItemDetail | applied now |
| `contact/SubGrid/Mscrm.SubGrid.contact.SendSelected` | contact #6 hide Mscrm.SubGrid.contact.SendSelected | applied now |
| `contact/SubGrid/Mscrm.SubGrid.contact.Charts` | contact #7 hide Mscrm.SubGrid.contact.Charts | applied now |
| `contact/SubGrid/Mscrm.SubGrid.contact.ChangeLayout.LeftRight` | contact #7 hide Mscrm.SubGrid.contact.Charts (child, hidden with its parent) | applied now |
| `d2:contact/Form/Mscrm.Form.contact.SendSelected` | contact #8 hide Mscrm.Form.contact.SendSelected | applied now |
| `email/HomepageGrid/Mscrm.HomepageGrid.email.Charts` | email #1 hide Mscrm.HomepageGrid.email.Charts | applied now |
| `email/HomepageGrid/Mscrm.HomepageGrid.email.Send` | email #2 hide Mscrm.HomepageGrid.email.Send | applied now |
| `email/HomepageGrid/Mscrm.HomepageGrid.email.Send.Selected` | email #2 hide Mscrm.HomepageGrid.email.Send (child, hidden with its parent) | applied now |
| `email/HomepageGrid/Mscrm.HomepageGrid.email.Send.View` | email #2 hide Mscrm.HomepageGrid.email.Send (child, hidden with its parent) | applied now |
| `email/HomepageGrid/Mscrm.HomepageGrid.email.Flows.RefreshCommandBar` | email #3 hide Mscrm.HomepageGrid.email.Flows.RefreshCommandBar | applied now |
| `email/HomepageGrid/Mscrm.HomepageGrid.email.Flows.RefreshCommandBar.Flows` | email #4 hide Mscrm.HomepageGrid.email.Flows.RefreshCommandBar.Flows | applied now |
| `email/HomepageGrid/Mscrm.HomepageGrid.email.Flows.RefreshCommandBar.ManageFlows` | email #4 hide Mscrm.HomepageGrid.email.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `email/HomepageGrid/Mscrm.HomepageGrid.email.Flows.RefreshCommandBar.RunFlow` | email #4 hide Mscrm.HomepageGrid.email.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `email/HomepageGrid/Mscrm.HomepageGrid.email.Flows.RefreshCommandBar.RunWorkflow` | email #4 hide Mscrm.HomepageGrid.email.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `email/Form/AccessChecker.OpenDialog.email.Button` | email #5 hide AccessChecker.OpenDialog.email.Button | applied now |
| `email/Form/Mscrm.Form.email.AddToQueue` | email #6 hide Mscrm.Form.email.AddToQueue | applied now |
| `email/Form/Mscrm.Form.email.QueueItemDetail` | email #7 hide Mscrm.Form.email.QueueItemDetail | applied now |
| `email/SubGrid/Mscrm.SubGrid.email.SendSelected` | email #8 hide Mscrm.SubGrid.email.SendSelected | applied now |
| `email/SubGrid/Mscrm.SubGrid.email.Charts` | email #9 hide Mscrm.SubGrid.email.Charts | applied now |
| `email/SubGrid/Mscrm.SubGrid.email.ChangeLayout.LeftRight` | email #9 hide Mscrm.SubGrid.email.Charts (child, hidden with its parent) | applied now |
| `email/SubGrid/Mscrm.SubGrid.email.Flows.RefreshCommandBar` | email #10 hide Mscrm.SubGrid.email.Flows.RefreshCommandBar | applied now |
| `d2:email/Form/Mscrm.Form.email.SendSelected` | email #11 hide Mscrm.Form.email.SendSelected | applied now |
| `sprk_aichatcontextmap/HomepageGrid/Mscrm.HomepageGrid.sprk_aichatcontextmap.Charts` | sprk_aichatcontextmap #1 hide Mscrm.HomepageGrid.sprk_aichatcontextmap.Charts | applied now |
| `sprk_aichatcontextmap/HomepageGrid/Mscrm.HomepageGrid.sprk_aichatcontextmap.Send` | sprk_aichatcontextmap #2 hide Mscrm.HomepageGrid.sprk_aichatcontextmap.Send | applied now |
| `sprk_aichatcontextmap/HomepageGrid/Mscrm.HomepageGrid.sprk_aichatcontextmap.Send.Selected` | sprk_aichatcontextmap #2 hide Mscrm.HomepageGrid.sprk_aichatcontextmap.Send (child, hidden with its parent) | applied now |
| `sprk_aichatcontextmap/HomepageGrid/Mscrm.HomepageGrid.sprk_aichatcontextmap.Send.View` | sprk_aichatcontextmap #2 hide Mscrm.HomepageGrid.sprk_aichatcontextmap.Send (child, hidden with its parent) | applied now |
| `sprk_aichatcontextmap/HomepageGrid/Mscrm.HomepageGrid.sprk_aichatcontextmap.Flows.RefreshCommandBar` | sprk_aichatcontextmap #3 hide Mscrm.HomepageGrid.sprk_aichatcontextmap.Flows.RefreshCommandBar | applied now |
| `sprk_aichatcontextmap/HomepageGrid/Mscrm.HomepageGrid.sprk_aichatcontextmap.Flows.RefreshCommandBar.Flows` | sprk_aichatcontextmap #4 hide Mscrm.HomepageGrid.sprk_aichatcontextmap.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_aichatcontextmap/HomepageGrid/Mscrm.HomepageGrid.sprk_aichatcontextmap.Flows.RefreshCommandBar.ManageFlows` | sprk_aichatcontextmap #4 hide Mscrm.HomepageGrid.sprk_aichatcontextmap.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_aichatcontextmap/HomepageGrid/Mscrm.HomepageGrid.sprk_aichatcontextmap.Flows.RefreshCommandBar.RunFlow` | sprk_aichatcontextmap #4 hide Mscrm.HomepageGrid.sprk_aichatcontextmap.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_aichatcontextmap/HomepageGrid/Mscrm.HomepageGrid.sprk_aichatcontextmap.Flows.RefreshCommandBar.RunWorkflow` | sprk_aichatcontextmap #4 hide Mscrm.HomepageGrid.sprk_aichatcontextmap.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_aichatcontextmap/Form/AccessChecker.OpenDialog.sprk_aichatcontextmap.Button` | sprk_aichatcontextmap #5 hide AccessChecker.OpenDialog.sprk_aichatcontextmap.Button | applied now |
| `sprk_aichatcontextmap/Form/Mscrm.Form.sprk_aichatcontextmap.AddToQueue` | sprk_aichatcontextmap #6 hide Mscrm.Form.sprk_aichatcontextmap.AddToQueue | applied now |
| `sprk_aichatcontextmap/Form/Mscrm.Form.sprk_aichatcontextmap.QueueItemDetail` | sprk_aichatcontextmap #7 hide Mscrm.Form.sprk_aichatcontextmap.QueueItemDetail | applied now |
| `sprk_aichatcontextmap/SubGrid/Mscrm.SubGrid.sprk_aichatcontextmap.SendSelected` | sprk_aichatcontextmap #8 hide Mscrm.SubGrid.sprk_aichatcontextmap.SendSelected | applied now |
| `sprk_aichatcontextmap/SubGrid/Mscrm.SubGrid.sprk_aichatcontextmap.Charts` | sprk_aichatcontextmap #9 hide Mscrm.SubGrid.sprk_aichatcontextmap.Charts | applied now |
| `sprk_aichatcontextmap/SubGrid/Mscrm.SubGrid.sprk_aichatcontextmap.ChangeLayout.LeftRight` | sprk_aichatcontextmap #9 hide Mscrm.SubGrid.sprk_aichatcontextmap.Charts (child, hidden with its parent) | applied now |
| `sprk_aichatcontextmap/SubGrid/Mscrm.SubGrid.sprk_aichatcontextmap.Flows.RefreshCommandBar` | sprk_aichatcontextmap #10 hide Mscrm.SubGrid.sprk_aichatcontextmap.Flows.RefreshCommandBar | applied now |
| `d2:sprk_aichatcontextmap/Form/Mscrm.Form.sprk_aichatcontextmap.SendSelected` | sprk_aichatcontextmap #11 hide Mscrm.Form.sprk_aichatcontextmap.SendSelected | applied now |
| `sprk_analysis/HomepageGrid/Mscrm.HomepageGrid.sprk_analysis.Send` | sprk_analysis #1 hide Mscrm.HomepageGrid.sprk_analysis.Send | applied now |
| `sprk_analysis/HomepageGrid/Mscrm.HomepageGrid.sprk_analysis.Send.Selected` | sprk_analysis #1 hide Mscrm.HomepageGrid.sprk_analysis.Send (child, hidden with its parent) | applied now |
| `sprk_analysis/HomepageGrid/Mscrm.HomepageGrid.sprk_analysis.Send.View` | sprk_analysis #1 hide Mscrm.HomepageGrid.sprk_analysis.Send (child, hidden with its parent) | applied now |
| `sprk_analysis/Form/AccessChecker.OpenDialog.sprk_analysis.Button` | sprk_analysis #2 hide AccessChecker.OpenDialog.sprk_analysis.Button | applied now |
| `sprk_analysis/Form/Mscrm.Form.sprk_analysis.AddToQueue` | sprk_analysis #3 hide Mscrm.Form.sprk_analysis.AddToQueue | applied now |
| `sprk_analysis/Form/Mscrm.Form.sprk_analysis.QueueItemDetail` | sprk_analysis #4 hide Mscrm.Form.sprk_analysis.QueueItemDetail | applied now |
| `sprk_analysis/SubGrid/Mscrm.SubGrid.sprk_analysis.SendSelected` | sprk_analysis #5 hide Mscrm.SubGrid.sprk_analysis.SendSelected | applied now |
| `d2:sprk_analysis/Form/Mscrm.Form.sprk_analysis.SendSelected` | sprk_analysis #6 hide Mscrm.Form.sprk_analysis.SendSelected | applied now |
| `sprk_analysisoutput/HomepageGrid/Mscrm.HomepageGrid.sprk_analysisoutput.Charts` | sprk_analysisoutput #1 hide Mscrm.HomepageGrid.sprk_analysisoutput.Charts | applied now |
| `sprk_analysisoutput/HomepageGrid/Mscrm.HomepageGrid.sprk_analysisoutput.Send` | sprk_analysisoutput #2 hide Mscrm.HomepageGrid.sprk_analysisoutput.Send | applied now |
| `sprk_analysisoutput/HomepageGrid/Mscrm.HomepageGrid.sprk_analysisoutput.Send.Selected` | sprk_analysisoutput #2 hide Mscrm.HomepageGrid.sprk_analysisoutput.Send (child, hidden with its parent) | applied now |
| `sprk_analysisoutput/HomepageGrid/Mscrm.HomepageGrid.sprk_analysisoutput.Send.View` | sprk_analysisoutput #2 hide Mscrm.HomepageGrid.sprk_analysisoutput.Send (child, hidden with its parent) | applied now |
| `sprk_analysisoutput/HomepageGrid/Mscrm.HomepageGrid.sprk_analysisoutput.Flows.RefreshCommandBar` | sprk_analysisoutput #3 hide Mscrm.HomepageGrid.sprk_analysisoutput.Flows.RefreshCommandBar | applied now |
| `sprk_analysisoutput/HomepageGrid/Mscrm.HomepageGrid.sprk_analysisoutput.Flows.RefreshCommandBar.Flows` | sprk_analysisoutput #4 hide Mscrm.HomepageGrid.sprk_analysisoutput.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_analysisoutput/HomepageGrid/Mscrm.HomepageGrid.sprk_analysisoutput.Flows.RefreshCommandBar.ManageFlows` | sprk_analysisoutput #4 hide Mscrm.HomepageGrid.sprk_analysisoutput.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_analysisoutput/HomepageGrid/Mscrm.HomepageGrid.sprk_analysisoutput.Flows.RefreshCommandBar.RunFlow` | sprk_analysisoutput #4 hide Mscrm.HomepageGrid.sprk_analysisoutput.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_analysisoutput/HomepageGrid/Mscrm.HomepageGrid.sprk_analysisoutput.Flows.RefreshCommandBar.RunWorkflow` | sprk_analysisoutput #4 hide Mscrm.HomepageGrid.sprk_analysisoutput.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_analysisoutput/Form/AccessChecker.OpenDialog.sprk_analysisoutput.Button` | sprk_analysisoutput #5 hide AccessChecker.OpenDialog.sprk_analysisoutput.Button | applied now |
| `sprk_analysisoutput/Form/Mscrm.Form.sprk_analysisoutput.AddToQueue` | sprk_analysisoutput #6 hide Mscrm.Form.sprk_analysisoutput.AddToQueue | applied now |
| `sprk_analysisoutput/Form/Mscrm.Form.sprk_analysisoutput.QueueItemDetail` | sprk_analysisoutput #7 hide Mscrm.Form.sprk_analysisoutput.QueueItemDetail | applied now |
| `sprk_analysisoutput/SubGrid/Mscrm.SubGrid.sprk_analysisoutput.SendSelected` | sprk_analysisoutput #8 hide Mscrm.SubGrid.sprk_analysisoutput.SendSelected | applied now |
| `sprk_analysisoutput/SubGrid/Mscrm.SubGrid.sprk_analysisoutput.Charts` | sprk_analysisoutput #9 hide Mscrm.SubGrid.sprk_analysisoutput.Charts | applied now |
| `sprk_analysisoutput/SubGrid/Mscrm.SubGrid.sprk_analysisoutput.ChangeLayout.LeftRight` | sprk_analysisoutput #9 hide Mscrm.SubGrid.sprk_analysisoutput.Charts (child, hidden with its parent) | applied now |
| `sprk_analysisoutput/SubGrid/Mscrm.SubGrid.sprk_analysisoutput.Flows.RefreshCommandBar` | sprk_analysisoutput #10 hide Mscrm.SubGrid.sprk_analysisoutput.Flows.RefreshCommandBar | applied now |
| `d2:sprk_analysisoutput/Form/Mscrm.Form.sprk_analysisoutput.SendSelected` | sprk_analysisoutput #11 hide Mscrm.Form.sprk_analysisoutput.SendSelected | applied now |
| `sprk_analysisplaybook/HomepageGrid/Mscrm.HomepageGrid.sprk_analysisplaybook.Charts` | sprk_analysisplaybook #1 hide Mscrm.HomepageGrid.sprk_analysisplaybook.Charts | applied now |
| `sprk_analysisplaybook/HomepageGrid/Mscrm.HomepageGrid.sprk_analysisplaybook.Send` | sprk_analysisplaybook #2 hide Mscrm.HomepageGrid.sprk_analysisplaybook.Send | applied now |
| `sprk_analysisplaybook/HomepageGrid/Mscrm.HomepageGrid.sprk_analysisplaybook.Send.Selected` | sprk_analysisplaybook #2 hide Mscrm.HomepageGrid.sprk_analysisplaybook.Send (child, hidden with its parent) | applied now |
| `sprk_analysisplaybook/HomepageGrid/Mscrm.HomepageGrid.sprk_analysisplaybook.Send.View` | sprk_analysisplaybook #2 hide Mscrm.HomepageGrid.sprk_analysisplaybook.Send (child, hidden with its parent) | applied now |
| `sprk_analysisplaybook/HomepageGrid/Mscrm.HomepageGrid.sprk_analysisplaybook.Flows.RefreshCommandBar` | sprk_analysisplaybook #3 hide Mscrm.HomepageGrid.sprk_analysisplaybook.Flows.RefreshCommandBar | applied now |
| `sprk_analysisplaybook/HomepageGrid/Mscrm.HomepageGrid.sprk_analysisplaybook.Flows.RefreshCommandBar.Flows` | sprk_analysisplaybook #4 hide Mscrm.HomepageGrid.sprk_analysisplaybook.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_analysisplaybook/HomepageGrid/Mscrm.HomepageGrid.sprk_analysisplaybook.Flows.RefreshCommandBar.ManageFlows` | sprk_analysisplaybook #4 hide Mscrm.HomepageGrid.sprk_analysisplaybook.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_analysisplaybook/HomepageGrid/Mscrm.HomepageGrid.sprk_analysisplaybook.Flows.RefreshCommandBar.RunFlow` | sprk_analysisplaybook #4 hide Mscrm.HomepageGrid.sprk_analysisplaybook.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_analysisplaybook/HomepageGrid/Mscrm.HomepageGrid.sprk_analysisplaybook.Flows.RefreshCommandBar.RunWorkflow` | sprk_analysisplaybook #4 hide Mscrm.HomepageGrid.sprk_analysisplaybook.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_analysisplaybook/Form/AccessChecker.OpenDialog.sprk_analysisplaybook.Button` | sprk_analysisplaybook #5 hide AccessChecker.OpenDialog.sprk_analysisplaybook.Button | applied now |
| `sprk_analysisplaybook/Form/Mscrm.Form.sprk_analysisplaybook.AddToQueue` | sprk_analysisplaybook #6 hide Mscrm.Form.sprk_analysisplaybook.AddToQueue | applied now |
| `sprk_analysisplaybook/Form/Mscrm.Form.sprk_analysisplaybook.QueueItemDetail` | sprk_analysisplaybook #7 hide Mscrm.Form.sprk_analysisplaybook.QueueItemDetail | applied now |
| `sprk_analysisplaybook/SubGrid/Mscrm.SubGrid.sprk_analysisplaybook.SendSelected` | sprk_analysisplaybook #8 hide Mscrm.SubGrid.sprk_analysisplaybook.SendSelected | applied now |
| `sprk_analysisplaybook/SubGrid/Mscrm.SubGrid.sprk_analysisplaybook.Charts` | sprk_analysisplaybook #9 hide Mscrm.SubGrid.sprk_analysisplaybook.Charts | applied now |
| `sprk_analysisplaybook/SubGrid/Mscrm.SubGrid.sprk_analysisplaybook.ChangeLayout.LeftRight` | sprk_analysisplaybook #9 hide Mscrm.SubGrid.sprk_analysisplaybook.Charts (child, hidden with its parent) | applied now |
| `sprk_analysisplaybook/SubGrid/Mscrm.SubGrid.sprk_analysisplaybook.Flows.RefreshCommandBar` | sprk_analysisplaybook #10 hide Mscrm.SubGrid.sprk_analysisplaybook.Flows.RefreshCommandBar | applied now |
| `d2:sprk_analysisplaybook/Form/Mscrm.Form.sprk_analysisplaybook.SendSelected` | sprk_analysisplaybook #11 hide Mscrm.Form.sprk_analysisplaybook.SendSelected | applied now |
| `sprk_billingevent/HomepageGrid/Mscrm.HomepageGrid.sprk_billingevent.Charts` | sprk_billingevent #1 hide Mscrm.HomepageGrid.sprk_billingevent.Charts | applied now |
| `sprk_billingevent/HomepageGrid/Mscrm.HomepageGrid.sprk_billingevent.Send` | sprk_billingevent #2 hide Mscrm.HomepageGrid.sprk_billingevent.Send | applied now |
| `sprk_billingevent/HomepageGrid/Mscrm.HomepageGrid.sprk_billingevent.Send.Selected` | sprk_billingevent #2 hide Mscrm.HomepageGrid.sprk_billingevent.Send (child, hidden with its parent) | applied now |
| `sprk_billingevent/HomepageGrid/Mscrm.HomepageGrid.sprk_billingevent.Send.View` | sprk_billingevent #2 hide Mscrm.HomepageGrid.sprk_billingevent.Send (child, hidden with its parent) | applied now |
| `sprk_billingevent/HomepageGrid/Mscrm.HomepageGrid.sprk_billingevent.Flows.RefreshCommandBar` | sprk_billingevent #3 hide Mscrm.HomepageGrid.sprk_billingevent.Flows.RefreshCommandBar | applied now |
| `sprk_billingevent/HomepageGrid/Mscrm.HomepageGrid.sprk_billingevent.Flows.RefreshCommandBar.Flows` | sprk_billingevent #4 hide Mscrm.HomepageGrid.sprk_billingevent.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_billingevent/HomepageGrid/Mscrm.HomepageGrid.sprk_billingevent.Flows.RefreshCommandBar.ManageFlows` | sprk_billingevent #4 hide Mscrm.HomepageGrid.sprk_billingevent.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_billingevent/HomepageGrid/Mscrm.HomepageGrid.sprk_billingevent.Flows.RefreshCommandBar.RunFlow` | sprk_billingevent #4 hide Mscrm.HomepageGrid.sprk_billingevent.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_billingevent/HomepageGrid/Mscrm.HomepageGrid.sprk_billingevent.Flows.RefreshCommandBar.RunWorkflow` | sprk_billingevent #4 hide Mscrm.HomepageGrid.sprk_billingevent.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_billingevent/Form/AccessChecker.OpenDialog.sprk_billingevent.Button` | sprk_billingevent #5 hide AccessChecker.OpenDialog.sprk_billingevent.Button | applied now |
| `sprk_billingevent/Form/Mscrm.Form.sprk_billingevent.AddToQueue` | sprk_billingevent #6 hide Mscrm.Form.sprk_billingevent.AddToQueue | applied now |
| `sprk_billingevent/Form/Mscrm.Form.sprk_billingevent.QueueItemDetail` | sprk_billingevent #7 hide Mscrm.Form.sprk_billingevent.QueueItemDetail | applied now |
| `sprk_billingevent/SubGrid/Mscrm.SubGrid.sprk_billingevent.SendSelected` | sprk_billingevent #8 hide Mscrm.SubGrid.sprk_billingevent.SendSelected | applied now |
| `sprk_billingevent/SubGrid/Mscrm.SubGrid.sprk_billingevent.Charts` | sprk_billingevent #9 hide Mscrm.SubGrid.sprk_billingevent.Charts | applied now |
| `sprk_billingevent/SubGrid/Mscrm.SubGrid.sprk_billingevent.ChangeLayout.LeftRight` | sprk_billingevent #9 hide Mscrm.SubGrid.sprk_billingevent.Charts (child, hidden with its parent) | applied now |
| `sprk_billingevent/SubGrid/Mscrm.SubGrid.sprk_billingevent.Flows.RefreshCommandBar` | sprk_billingevent #10 hide Mscrm.SubGrid.sprk_billingevent.Flows.RefreshCommandBar | applied now |
| `d2:sprk_billingevent/Form/Mscrm.Form.sprk_billingevent.SendSelected` | sprk_billingevent #11 hide Mscrm.Form.sprk_billingevent.SendSelected | applied now |
| `sprk_billingexport/HomepageGrid/Mscrm.HomepageGrid.sprk_billingexport.Charts` | sprk_billingexport #1 hide Mscrm.HomepageGrid.sprk_billingexport.Charts | applied now |
| `sprk_billingexport/HomepageGrid/Mscrm.HomepageGrid.sprk_billingexport.Send` | sprk_billingexport #2 hide Mscrm.HomepageGrid.sprk_billingexport.Send | applied now |
| `sprk_billingexport/HomepageGrid/Mscrm.HomepageGrid.sprk_billingexport.Send.Selected` | sprk_billingexport #2 hide Mscrm.HomepageGrid.sprk_billingexport.Send (child, hidden with its parent) | applied now |
| `sprk_billingexport/HomepageGrid/Mscrm.HomepageGrid.sprk_billingexport.Send.View` | sprk_billingexport #2 hide Mscrm.HomepageGrid.sprk_billingexport.Send (child, hidden with its parent) | applied now |
| `sprk_billingexport/HomepageGrid/Mscrm.HomepageGrid.sprk_billingexport.Flows.RefreshCommandBar` | sprk_billingexport #3 hide Mscrm.HomepageGrid.sprk_billingexport.Flows.RefreshCommandBar | applied now |
| `sprk_billingexport/HomepageGrid/Mscrm.HomepageGrid.sprk_billingexport.Flows.RefreshCommandBar.Flows` | sprk_billingexport #4 hide Mscrm.HomepageGrid.sprk_billingexport.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_billingexport/HomepageGrid/Mscrm.HomepageGrid.sprk_billingexport.Flows.RefreshCommandBar.ManageFlows` | sprk_billingexport #4 hide Mscrm.HomepageGrid.sprk_billingexport.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_billingexport/HomepageGrid/Mscrm.HomepageGrid.sprk_billingexport.Flows.RefreshCommandBar.RunFlow` | sprk_billingexport #4 hide Mscrm.HomepageGrid.sprk_billingexport.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_billingexport/HomepageGrid/Mscrm.HomepageGrid.sprk_billingexport.Flows.RefreshCommandBar.RunWorkflow` | sprk_billingexport #4 hide Mscrm.HomepageGrid.sprk_billingexport.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_billingexport/Form/AccessChecker.OpenDialog.sprk_billingexport.Button` | sprk_billingexport #5 hide AccessChecker.OpenDialog.sprk_billingexport.Button | applied now |
| `sprk_billingexport/Form/Mscrm.Form.sprk_billingexport.AddToQueue` | sprk_billingexport #6 hide Mscrm.Form.sprk_billingexport.AddToQueue | applied now |
| `sprk_billingexport/Form/Mscrm.Form.sprk_billingexport.QueueItemDetail` | sprk_billingexport #7 hide Mscrm.Form.sprk_billingexport.QueueItemDetail | applied now |
| `sprk_billingexport/SubGrid/Mscrm.SubGrid.sprk_billingexport.SendSelected` | sprk_billingexport #8 hide Mscrm.SubGrid.sprk_billingexport.SendSelected | applied now |
| `sprk_billingexport/SubGrid/Mscrm.SubGrid.sprk_billingexport.Charts` | sprk_billingexport #9 hide Mscrm.SubGrid.sprk_billingexport.Charts | applied now |
| `sprk_billingexport/SubGrid/Mscrm.SubGrid.sprk_billingexport.ChangeLayout.LeftRight` | sprk_billingexport #9 hide Mscrm.SubGrid.sprk_billingexport.Charts (child, hidden with its parent) | applied now |
| `sprk_billingexport/SubGrid/Mscrm.SubGrid.sprk_billingexport.Flows.RefreshCommandBar` | sprk_billingexport #10 hide Mscrm.SubGrid.sprk_billingexport.Flows.RefreshCommandBar | applied now |
| `d2:sprk_billingexport/Form/Mscrm.Form.sprk_billingexport.SendSelected` | sprk_billingexport #11 hide Mscrm.Form.sprk_billingexport.SendSelected | applied now |
| `sprk_budget/HomepageGrid/Mscrm.HomepageGrid.sprk_budget.Charts` | sprk_budget #1 hide Mscrm.HomepageGrid.sprk_budget.Charts | applied now |
| `sprk_budget/HomepageGrid/Mscrm.HomepageGrid.sprk_budget.Send` | sprk_budget #2 hide Mscrm.HomepageGrid.sprk_budget.Send | applied now |
| `sprk_budget/HomepageGrid/Mscrm.HomepageGrid.sprk_budget.Send.Selected` | sprk_budget #2 hide Mscrm.HomepageGrid.sprk_budget.Send (child, hidden with its parent) | applied now |
| `sprk_budget/HomepageGrid/Mscrm.HomepageGrid.sprk_budget.Send.View` | sprk_budget #2 hide Mscrm.HomepageGrid.sprk_budget.Send (child, hidden with its parent) | applied now |
| `sprk_budget/HomepageGrid/Mscrm.HomepageGrid.sprk_budget.Flows.RefreshCommandBar` | sprk_budget #3 hide Mscrm.HomepageGrid.sprk_budget.Flows.RefreshCommandBar | applied now |
| `sprk_budget/HomepageGrid/Mscrm.HomepageGrid.sprk_budget.Flows.RefreshCommandBar.Flows` | sprk_budget #4 hide Mscrm.HomepageGrid.sprk_budget.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_budget/HomepageGrid/Mscrm.HomepageGrid.sprk_budget.Flows.RefreshCommandBar.ManageFlows` | sprk_budget #4 hide Mscrm.HomepageGrid.sprk_budget.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_budget/HomepageGrid/Mscrm.HomepageGrid.sprk_budget.Flows.RefreshCommandBar.RunFlow` | sprk_budget #4 hide Mscrm.HomepageGrid.sprk_budget.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_budget/HomepageGrid/Mscrm.HomepageGrid.sprk_budget.Flows.RefreshCommandBar.RunWorkflow` | sprk_budget #4 hide Mscrm.HomepageGrid.sprk_budget.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_budget/Form/AccessChecker.OpenDialog.sprk_budget.Button` | sprk_budget #5 hide AccessChecker.OpenDialog.sprk_budget.Button | applied now |
| `sprk_budget/Form/Mscrm.Form.sprk_budget.AddToQueue` | sprk_budget #6 hide Mscrm.Form.sprk_budget.AddToQueue | applied now |
| `sprk_budget/Form/Mscrm.Form.sprk_budget.QueueItemDetail` | sprk_budget #7 hide Mscrm.Form.sprk_budget.QueueItemDetail | applied now |
| `sprk_budget/SubGrid/Mscrm.SubGrid.sprk_budget.SendSelected` | sprk_budget #8 hide Mscrm.SubGrid.sprk_budget.SendSelected | applied now |
| `sprk_budget/SubGrid/Mscrm.SubGrid.sprk_budget.Charts` | sprk_budget #9 hide Mscrm.SubGrid.sprk_budget.Charts | applied now |
| `sprk_budget/SubGrid/Mscrm.SubGrid.sprk_budget.ChangeLayout.LeftRight` | sprk_budget #9 hide Mscrm.SubGrid.sprk_budget.Charts (child, hidden with its parent) | applied now |
| `sprk_budget/SubGrid/Mscrm.SubGrid.sprk_budget.Flows.RefreshCommandBar` | sprk_budget #10 hide Mscrm.SubGrid.sprk_budget.Flows.RefreshCommandBar | applied now |
| `d2:sprk_budget/Form/Mscrm.Form.sprk_budget.SendSelected` | sprk_budget #11 hide Mscrm.Form.sprk_budget.SendSelected | applied now |
| `sprk_budgetrevision/HomepageGrid/Mscrm.HomepageGrid.sprk_budgetrevision.Charts` | sprk_budgetrevision #1 hide Mscrm.HomepageGrid.sprk_budgetrevision.Charts | applied now |
| `sprk_budgetrevision/HomepageGrid/Mscrm.HomepageGrid.sprk_budgetrevision.Send` | sprk_budgetrevision #2 hide Mscrm.HomepageGrid.sprk_budgetrevision.Send | applied now |
| `sprk_budgetrevision/HomepageGrid/Mscrm.HomepageGrid.sprk_budgetrevision.Send.Selected` | sprk_budgetrevision #2 hide Mscrm.HomepageGrid.sprk_budgetrevision.Send (child, hidden with its parent) | applied now |
| `sprk_budgetrevision/HomepageGrid/Mscrm.HomepageGrid.sprk_budgetrevision.Send.View` | sprk_budgetrevision #2 hide Mscrm.HomepageGrid.sprk_budgetrevision.Send (child, hidden with its parent) | applied now |
| `sprk_budgetrevision/HomepageGrid/Mscrm.HomepageGrid.sprk_budgetrevision.Flows.RefreshCommandBar` | sprk_budgetrevision #3 hide Mscrm.HomepageGrid.sprk_budgetrevision.Flows.RefreshCommandBar | applied now |
| `sprk_budgetrevision/HomepageGrid/Mscrm.HomepageGrid.sprk_budgetrevision.Flows.RefreshCommandBar.Flows` | sprk_budgetrevision #4 hide Mscrm.HomepageGrid.sprk_budgetrevision.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_budgetrevision/HomepageGrid/Mscrm.HomepageGrid.sprk_budgetrevision.Flows.RefreshCommandBar.ManageFlows` | sprk_budgetrevision #4 hide Mscrm.HomepageGrid.sprk_budgetrevision.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_budgetrevision/HomepageGrid/Mscrm.HomepageGrid.sprk_budgetrevision.Flows.RefreshCommandBar.RunFlow` | sprk_budgetrevision #4 hide Mscrm.HomepageGrid.sprk_budgetrevision.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_budgetrevision/HomepageGrid/Mscrm.HomepageGrid.sprk_budgetrevision.Flows.RefreshCommandBar.RunWorkflow` | sprk_budgetrevision #4 hide Mscrm.HomepageGrid.sprk_budgetrevision.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_budgetrevision/Form/AccessChecker.OpenDialog.sprk_budgetrevision.Button` | sprk_budgetrevision #5 hide AccessChecker.OpenDialog.sprk_budgetrevision.Button | applied now |
| `sprk_budgetrevision/Form/Mscrm.Form.sprk_budgetrevision.AddToQueue` | sprk_budgetrevision #6 hide Mscrm.Form.sprk_budgetrevision.AddToQueue | applied now |
| `sprk_budgetrevision/Form/Mscrm.Form.sprk_budgetrevision.QueueItemDetail` | sprk_budgetrevision #7 hide Mscrm.Form.sprk_budgetrevision.QueueItemDetail | applied now |
| `sprk_budgetrevision/SubGrid/Mscrm.SubGrid.sprk_budgetrevision.SendSelected` | sprk_budgetrevision #8 hide Mscrm.SubGrid.sprk_budgetrevision.SendSelected | applied now |
| `sprk_budgetrevision/SubGrid/Mscrm.SubGrid.sprk_budgetrevision.Charts` | sprk_budgetrevision #9 hide Mscrm.SubGrid.sprk_budgetrevision.Charts | applied now |
| `sprk_budgetrevision/SubGrid/Mscrm.SubGrid.sprk_budgetrevision.ChangeLayout.LeftRight` | sprk_budgetrevision #9 hide Mscrm.SubGrid.sprk_budgetrevision.Charts (child, hidden with its parent) | applied now |
| `sprk_budgetrevision/SubGrid/Mscrm.SubGrid.sprk_budgetrevision.Flows.RefreshCommandBar` | sprk_budgetrevision #10 hide Mscrm.SubGrid.sprk_budgetrevision.Flows.RefreshCommandBar | applied now |
| `d2:sprk_budgetrevision/Form/Mscrm.Form.sprk_budgetrevision.SendSelected` | sprk_budgetrevision #11 hide Mscrm.Form.sprk_budgetrevision.SendSelected | applied now |
| `sprk_communication/HomepageGrid/Mscrm.HomepageGrid.sprk_communication.Charts` | sprk_communication #1 hide Mscrm.HomepageGrid.sprk_communication.Charts | applied now |
| `sprk_communication/HomepageGrid/Mscrm.HomepageGrid.sprk_communication.Send` | sprk_communication #2 hide Mscrm.HomepageGrid.sprk_communication.Send | applied now |
| `sprk_communication/HomepageGrid/Mscrm.HomepageGrid.sprk_communication.Send.Selected` | sprk_communication #2 hide Mscrm.HomepageGrid.sprk_communication.Send (child, hidden with its parent) | applied now |
| `sprk_communication/HomepageGrid/Mscrm.HomepageGrid.sprk_communication.Send.View` | sprk_communication #2 hide Mscrm.HomepageGrid.sprk_communication.Send (child, hidden with its parent) | applied now |
| `sprk_communication/HomepageGrid/Mscrm.HomepageGrid.sprk_communication.Flows.RefreshCommandBar` | sprk_communication #3 hide Mscrm.HomepageGrid.sprk_communication.Flows.RefreshCommandBar | applied now |
| `sprk_communication/HomepageGrid/Mscrm.HomepageGrid.sprk_communication.Flows.RefreshCommandBar.Flows` | sprk_communication #4 hide Mscrm.HomepageGrid.sprk_communication.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_communication/HomepageGrid/Mscrm.HomepageGrid.sprk_communication.Flows.RefreshCommandBar.ManageFlows` | sprk_communication #4 hide Mscrm.HomepageGrid.sprk_communication.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_communication/HomepageGrid/Mscrm.HomepageGrid.sprk_communication.Flows.RefreshCommandBar.RunFlow` | sprk_communication #4 hide Mscrm.HomepageGrid.sprk_communication.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_communication/HomepageGrid/Mscrm.HomepageGrid.sprk_communication.Flows.RefreshCommandBar.RunWorkflow` | sprk_communication #4 hide Mscrm.HomepageGrid.sprk_communication.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_communication/Form/AccessChecker.OpenDialog.sprk_communication.Button` | sprk_communication #5 hide AccessChecker.OpenDialog.sprk_communication.Button | applied now |
| `sprk_communication/Form/Mscrm.Form.sprk_communication.AddToQueue` | sprk_communication #6 hide Mscrm.Form.sprk_communication.AddToQueue | applied now |
| `sprk_communication/Form/Mscrm.Form.sprk_communication.QueueItemDetail` | sprk_communication #7 hide Mscrm.Form.sprk_communication.QueueItemDetail | applied now |
| `sprk_communication/SubGrid/Mscrm.SubGrid.sprk_communication.SendSelected` | sprk_communication #8 hide Mscrm.SubGrid.sprk_communication.SendSelected | applied now |
| `sprk_communication/SubGrid/Mscrm.SubGrid.sprk_communication.Charts` | sprk_communication #9 hide Mscrm.SubGrid.sprk_communication.Charts | applied now |
| `sprk_communication/SubGrid/Mscrm.SubGrid.sprk_communication.ChangeLayout.LeftRight` | sprk_communication #9 hide Mscrm.SubGrid.sprk_communication.Charts (child, hidden with its parent) | applied now |
| `sprk_communication/SubGrid/Mscrm.SubGrid.sprk_communication.Flows.RefreshCommandBar` | sprk_communication #10 hide Mscrm.SubGrid.sprk_communication.Flows.RefreshCommandBar | applied now |
| `d2:sprk_communication/Form/Mscrm.Form.sprk_communication.SendSelected` | sprk_communication #11 hide Mscrm.Form.sprk_communication.SendSelected | applied now |
| `sprk_communication/HomepageGrid/sprk.NativeCreate.sprk_communication.Grid.New` | sprk_communication #12 set sprk.NativeCreate.sprk_communication.Grid.New + move (see the follow-up) | removed 2026-12-04: #3643's generator writes it |
| `sprk_communication/Form/sprk.NativeCreate.sprk_communication.Form.New` | sprk_communication #13 set sprk.NativeCreate.sprk_communication.Form.New + move (see the follow-up) | removed 2026-12-04: #3643's generator writes it |
| `sprk_decisionrecord/HomepageGrid/Mscrm.HomepageGrid.sprk_decisionrecord.Charts` | sprk_decisionrecord #1 hide Mscrm.HomepageGrid.sprk_decisionrecord.Charts | applied now |
| `sprk_decisionrecord/HomepageGrid/Mscrm.HomepageGrid.sprk_decisionrecord.Send` | sprk_decisionrecord #2 hide Mscrm.HomepageGrid.sprk_decisionrecord.Send | applied now |
| `sprk_decisionrecord/HomepageGrid/Mscrm.HomepageGrid.sprk_decisionrecord.Send.Selected` | sprk_decisionrecord #2 hide Mscrm.HomepageGrid.sprk_decisionrecord.Send (child, hidden with its parent) | applied now |
| `sprk_decisionrecord/HomepageGrid/Mscrm.HomepageGrid.sprk_decisionrecord.Send.View` | sprk_decisionrecord #2 hide Mscrm.HomepageGrid.sprk_decisionrecord.Send (child, hidden with its parent) | applied now |
| `sprk_decisionrecord/HomepageGrid/Mscrm.HomepageGrid.sprk_decisionrecord.Flows.RefreshCommandBar` | sprk_decisionrecord #3 hide Mscrm.HomepageGrid.sprk_decisionrecord.Flows.RefreshCommandBar | applied now |
| `sprk_decisionrecord/HomepageGrid/Mscrm.HomepageGrid.sprk_decisionrecord.Flows.RefreshCommandBar.Flows` | sprk_decisionrecord #4 hide Mscrm.HomepageGrid.sprk_decisionrecord.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_decisionrecord/HomepageGrid/Mscrm.HomepageGrid.sprk_decisionrecord.Flows.RefreshCommandBar.ManageFlows` | sprk_decisionrecord #4 hide Mscrm.HomepageGrid.sprk_decisionrecord.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_decisionrecord/HomepageGrid/Mscrm.HomepageGrid.sprk_decisionrecord.Flows.RefreshCommandBar.RunFlow` | sprk_decisionrecord #4 hide Mscrm.HomepageGrid.sprk_decisionrecord.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_decisionrecord/HomepageGrid/Mscrm.HomepageGrid.sprk_decisionrecord.Flows.RefreshCommandBar.RunWorkflow` | sprk_decisionrecord #4 hide Mscrm.HomepageGrid.sprk_decisionrecord.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_decisionrecord/Form/AccessChecker.OpenDialog.sprk_decisionrecord.Button` | sprk_decisionrecord #5 hide AccessChecker.OpenDialog.sprk_decisionrecord.Button | applied now |
| `sprk_decisionrecord/Form/Mscrm.Form.sprk_decisionrecord.AddToQueue` | sprk_decisionrecord #6 hide Mscrm.Form.sprk_decisionrecord.AddToQueue | applied now |
| `sprk_decisionrecord/Form/Mscrm.Form.sprk_decisionrecord.QueueItemDetail` | sprk_decisionrecord #7 hide Mscrm.Form.sprk_decisionrecord.QueueItemDetail | applied now |
| `sprk_decisionrecord/SubGrid/Mscrm.SubGrid.sprk_decisionrecord.SendSelected` | sprk_decisionrecord #8 hide Mscrm.SubGrid.sprk_decisionrecord.SendSelected | applied now |
| `sprk_decisionrecord/SubGrid/Mscrm.SubGrid.sprk_decisionrecord.Charts` | sprk_decisionrecord #9 hide Mscrm.SubGrid.sprk_decisionrecord.Charts | applied now |
| `sprk_decisionrecord/SubGrid/Mscrm.SubGrid.sprk_decisionrecord.ChangeLayout.LeftRight` | sprk_decisionrecord #9 hide Mscrm.SubGrid.sprk_decisionrecord.Charts (child, hidden with its parent) | applied now |
| `sprk_decisionrecord/SubGrid/Mscrm.SubGrid.sprk_decisionrecord.Flows.RefreshCommandBar` | sprk_decisionrecord #10 hide Mscrm.SubGrid.sprk_decisionrecord.Flows.RefreshCommandBar | applied now |
| `d2:sprk_decisionrecord/Form/Mscrm.Form.sprk_decisionrecord.SendSelected` | sprk_decisionrecord #11 hide Mscrm.Form.sprk_decisionrecord.SendSelected | applied now |
| `sprk_document/HomepageGrid/Mscrm.HomepageGrid.sprk_document.Charts` | sprk_document #1 hide Mscrm.HomepageGrid.sprk_document.Charts | applied now |
| `sprk_document/HomepageGrid/Mscrm.HomepageGrid.sprk_document.Send` | sprk_document #2 hide Mscrm.HomepageGrid.sprk_document.Send | applied now |
| `sprk_document/HomepageGrid/Mscrm.HomepageGrid.sprk_document.Send.Selected` | sprk_document #2 hide Mscrm.HomepageGrid.sprk_document.Send (child, hidden with its parent) | applied now |
| `sprk_document/HomepageGrid/Mscrm.HomepageGrid.sprk_document.Send.View` | sprk_document #2 hide Mscrm.HomepageGrid.sprk_document.Send (child, hidden with its parent) | applied now |
| `sprk_document/HomepageGrid/Mscrm.HomepageGrid.sprk_document.Flows.RefreshCommandBar` | sprk_document #3 hide Mscrm.HomepageGrid.sprk_document.Flows.RefreshCommandBar | applied now |
| `sprk_document/HomepageGrid/Mscrm.HomepageGrid.sprk_document.Flows.RefreshCommandBar.Flows` | sprk_document #4 hide Mscrm.HomepageGrid.sprk_document.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_document/HomepageGrid/Mscrm.HomepageGrid.sprk_document.Flows.RefreshCommandBar.ManageFlows` | sprk_document #4 hide Mscrm.HomepageGrid.sprk_document.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_document/HomepageGrid/Mscrm.HomepageGrid.sprk_document.Flows.RefreshCommandBar.RunFlow` | sprk_document #4 hide Mscrm.HomepageGrid.sprk_document.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_document/HomepageGrid/Mscrm.HomepageGrid.sprk_document.Flows.RefreshCommandBar.RunWorkflow` | sprk_document #4 hide Mscrm.HomepageGrid.sprk_document.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_document/Form/AccessChecker.OpenDialog.sprk_document.Button` | sprk_document #5 hide AccessChecker.OpenDialog.sprk_document.Button | applied now |
| `sprk_document/Form/Mscrm.Form.sprk_document.AddToQueue` | sprk_document #6 hide Mscrm.Form.sprk_document.AddToQueue | applied now |
| `sprk_document/Form/Mscrm.Form.sprk_document.QueueItemDetail` | sprk_document #7 hide Mscrm.Form.sprk_document.QueueItemDetail | applied now |
| `sprk_document/SubGrid/Mscrm.SubGrid.sprk_document.SendSelected` | sprk_document #8 hide Mscrm.SubGrid.sprk_document.SendSelected | applied now |
| `sprk_document/SubGrid/Mscrm.SubGrid.sprk_document.Charts` | sprk_document #9 hide Mscrm.SubGrid.sprk_document.Charts | applied now |
| `sprk_document/SubGrid/Mscrm.SubGrid.sprk_document.ChangeLayout.LeftRight` | sprk_document #9 hide Mscrm.SubGrid.sprk_document.Charts (child, hidden with its parent) | applied now |
| `sprk_document/SubGrid/Mscrm.SubGrid.sprk_document.Flows.RefreshCommandBar` | sprk_document #10 hide Mscrm.SubGrid.sprk_document.Flows.RefreshCommandBar | applied now |
| `d2:sprk_document/Form/Mscrm.Form.sprk_document.SendSelected` | sprk_document #11 hide Mscrm.Form.sprk_document.SendSelected | applied now |
| `sprk_document/HomepageGrid/sprk.Document.NewUpload.Grid.Button` | sprk_document #12 set sprk.Document.NewUpload.Grid.Button + move (see the follow-up) | applied (agreement recorded, #3644; 2026-12-05) |
| `sprk_document/Form/sprk.NativeCreate.sprk_document.Form.New` | sprk_document #13 set sprk.NativeCreate.sprk_document.Form.New + move (see the follow-up) | removed 2026-12-04: #3643's generator writes it |
| `sprk_event/HomepageGrid/Mscrm.HomepageGrid.sprk_event.Charts` | sprk_event #1 hide Mscrm.HomepageGrid.sprk_event.Charts | applied now |
| `sprk_event/HomepageGrid/Mscrm.HomepageGrid.sprk_event.Send` | sprk_event #2 hide Mscrm.HomepageGrid.sprk_event.Send | applied now |
| `sprk_event/HomepageGrid/Mscrm.HomepageGrid.sprk_event.Send.Selected` | sprk_event #2 hide Mscrm.HomepageGrid.sprk_event.Send (child, hidden with its parent) | applied now |
| `sprk_event/HomepageGrid/Mscrm.HomepageGrid.sprk_event.Send.View` | sprk_event #2 hide Mscrm.HomepageGrid.sprk_event.Send (child, hidden with its parent) | applied now |
| `sprk_event/HomepageGrid/Mscrm.HomepageGrid.sprk_event.Flows.RefreshCommandBar` | sprk_event #3 hide Mscrm.HomepageGrid.sprk_event.Flows.RefreshCommandBar | applied now |
| `sprk_event/HomepageGrid/Mscrm.HomepageGrid.sprk_event.Flows.RefreshCommandBar.Flows` | sprk_event #4 hide Mscrm.HomepageGrid.sprk_event.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_event/HomepageGrid/Mscrm.HomepageGrid.sprk_event.Flows.RefreshCommandBar.ManageFlows` | sprk_event #4 hide Mscrm.HomepageGrid.sprk_event.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_event/HomepageGrid/Mscrm.HomepageGrid.sprk_event.Flows.RefreshCommandBar.RunFlow` | sprk_event #4 hide Mscrm.HomepageGrid.sprk_event.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_event/HomepageGrid/Mscrm.HomepageGrid.sprk_event.Flows.RefreshCommandBar.RunWorkflow` | sprk_event #4 hide Mscrm.HomepageGrid.sprk_event.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_event/Form/AccessChecker.OpenDialog.sprk_event.Button` | sprk_event #5 hide AccessChecker.OpenDialog.sprk_event.Button | applied now |
| `sprk_event/Form/Mscrm.Form.sprk_event.AddToQueue` | sprk_event #6 hide Mscrm.Form.sprk_event.AddToQueue | applied now |
| `sprk_event/Form/Mscrm.Form.sprk_event.QueueItemDetail` | sprk_event #7 hide Mscrm.Form.sprk_event.QueueItemDetail | applied now |
| `sprk_event/SubGrid/Mscrm.SubGrid.sprk_event.SendSelected` | sprk_event #8 hide Mscrm.SubGrid.sprk_event.SendSelected | applied now |
| `sprk_event/SubGrid/Mscrm.SubGrid.sprk_event.Charts` | sprk_event #9 hide Mscrm.SubGrid.sprk_event.Charts | applied now |
| `sprk_event/SubGrid/Mscrm.SubGrid.sprk_event.ChangeLayout.LeftRight` | sprk_event #9 hide Mscrm.SubGrid.sprk_event.Charts (child, hidden with its parent) | applied now |
| `sprk_event/SubGrid/Mscrm.SubGrid.sprk_event.Flows.RefreshCommandBar` | sprk_event #10 hide Mscrm.SubGrid.sprk_event.Flows.RefreshCommandBar | applied now |
| `d2:sprk_event/Form/Mscrm.Form.sprk_event.SendSelected` | sprk_event #11 hide Mscrm.Form.sprk_event.SendSelected | applied now |
| `sprk_event/HomepageGrid/sprk.Event.NewWizard.Grid.Button` | sprk_event #12 set sprk.Event.NewWizard.Grid.Button + move (see the follow-up) | applied (agreement recorded, #3642; 2026-12-05) |
| `sprk_event/Form/sprk.NativeCreate.sprk_event.Form.New` | sprk_event #13 set sprk.NativeCreate.sprk_event.Form.New + move (see the follow-up) | removed 2026-12-04: #3643's generator writes it |
| `d6:sprk_event/Form/sprk.Wizard.Event.PlaybookLibrary.Button` | sprk_event #14 remove sprk.Wizard.Event.PlaybookLibrary.CustomAction | applied (agreement recorded, #3642; 2026-12-05) |
| `sprk_eventtodo/HomepageGrid/Mscrm.HomepageGrid.sprk_eventtodo.Charts` | sprk_eventtodo #1 hide Mscrm.HomepageGrid.sprk_eventtodo.Charts | applied now |
| `sprk_eventtodo/HomepageGrid/Mscrm.HomepageGrid.sprk_eventtodo.Send` | sprk_eventtodo #2 hide Mscrm.HomepageGrid.sprk_eventtodo.Send | applied now |
| `sprk_eventtodo/HomepageGrid/Mscrm.HomepageGrid.sprk_eventtodo.Send.Selected` | sprk_eventtodo #2 hide Mscrm.HomepageGrid.sprk_eventtodo.Send (child, hidden with its parent) | applied now |
| `sprk_eventtodo/HomepageGrid/Mscrm.HomepageGrid.sprk_eventtodo.Send.View` | sprk_eventtodo #2 hide Mscrm.HomepageGrid.sprk_eventtodo.Send (child, hidden with its parent) | applied now |
| `sprk_eventtodo/HomepageGrid/Mscrm.HomepageGrid.sprk_eventtodo.Flows.RefreshCommandBar` | sprk_eventtodo #3 hide Mscrm.HomepageGrid.sprk_eventtodo.Flows.RefreshCommandBar | applied now |
| `sprk_eventtodo/HomepageGrid/Mscrm.HomepageGrid.sprk_eventtodo.Flows.RefreshCommandBar.Flows` | sprk_eventtodo #4 hide Mscrm.HomepageGrid.sprk_eventtodo.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_eventtodo/HomepageGrid/Mscrm.HomepageGrid.sprk_eventtodo.Flows.RefreshCommandBar.ManageFlows` | sprk_eventtodo #4 hide Mscrm.HomepageGrid.sprk_eventtodo.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_eventtodo/HomepageGrid/Mscrm.HomepageGrid.sprk_eventtodo.Flows.RefreshCommandBar.RunFlow` | sprk_eventtodo #4 hide Mscrm.HomepageGrid.sprk_eventtodo.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_eventtodo/HomepageGrid/Mscrm.HomepageGrid.sprk_eventtodo.Flows.RefreshCommandBar.RunWorkflow` | sprk_eventtodo #4 hide Mscrm.HomepageGrid.sprk_eventtodo.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_eventtodo/Form/AccessChecker.OpenDialog.sprk_eventtodo.Button` | sprk_eventtodo #5 hide AccessChecker.OpenDialog.sprk_eventtodo.Button | applied now |
| `sprk_eventtodo/Form/Mscrm.Form.sprk_eventtodo.AddToQueue` | sprk_eventtodo #6 hide Mscrm.Form.sprk_eventtodo.AddToQueue | applied now |
| `sprk_eventtodo/Form/Mscrm.Form.sprk_eventtodo.QueueItemDetail` | sprk_eventtodo #7 hide Mscrm.Form.sprk_eventtodo.QueueItemDetail | applied now |
| `sprk_eventtodo/SubGrid/Mscrm.SubGrid.sprk_eventtodo.SendSelected` | sprk_eventtodo #8 hide Mscrm.SubGrid.sprk_eventtodo.SendSelected | applied now |
| `sprk_eventtodo/SubGrid/Mscrm.SubGrid.sprk_eventtodo.Charts` | sprk_eventtodo #9 hide Mscrm.SubGrid.sprk_eventtodo.Charts | applied now |
| `sprk_eventtodo/SubGrid/Mscrm.SubGrid.sprk_eventtodo.ChangeLayout.LeftRight` | sprk_eventtodo #9 hide Mscrm.SubGrid.sprk_eventtodo.Charts (child, hidden with its parent) | applied now |
| `sprk_eventtodo/SubGrid/Mscrm.SubGrid.sprk_eventtodo.Flows.RefreshCommandBar` | sprk_eventtodo #10 hide Mscrm.SubGrid.sprk_eventtodo.Flows.RefreshCommandBar | applied now |
| `d2:sprk_eventtodo/Form/Mscrm.Form.sprk_eventtodo.SendSelected` | sprk_eventtodo #11 hide Mscrm.Form.sprk_eventtodo.SendSelected | applied now |
| `sprk_eventtype_ref/HomepageGrid/Mscrm.HomepageGrid.sprk_eventtype_ref.Charts` | sprk_eventtype_ref #1 hide Mscrm.HomepageGrid.sprk_eventtype_ref.Charts | applied now |
| `sprk_eventtype_ref/HomepageGrid/Mscrm.HomepageGrid.sprk_eventtype_ref.Send` | sprk_eventtype_ref #2 hide Mscrm.HomepageGrid.sprk_eventtype_ref.Send | applied now |
| `sprk_eventtype_ref/HomepageGrid/Mscrm.HomepageGrid.sprk_eventtype_ref.Send.Selected` | sprk_eventtype_ref #2 hide Mscrm.HomepageGrid.sprk_eventtype_ref.Send (child, hidden with its parent) | applied now |
| `sprk_eventtype_ref/HomepageGrid/Mscrm.HomepageGrid.sprk_eventtype_ref.Send.View` | sprk_eventtype_ref #2 hide Mscrm.HomepageGrid.sprk_eventtype_ref.Send (child, hidden with its parent) | applied now |
| `sprk_eventtype_ref/HomepageGrid/Mscrm.HomepageGrid.sprk_eventtype_ref.Flows.RefreshCommandBar` | sprk_eventtype_ref #3 hide Mscrm.HomepageGrid.sprk_eventtype_ref.Flows.RefreshCommandBar | applied now |
| `sprk_eventtype_ref/HomepageGrid/Mscrm.HomepageGrid.sprk_eventtype_ref.Flows.RefreshCommandBar.Flows` | sprk_eventtype_ref #4 hide Mscrm.HomepageGrid.sprk_eventtype_ref.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_eventtype_ref/HomepageGrid/Mscrm.HomepageGrid.sprk_eventtype_ref.Flows.RefreshCommandBar.ManageFlows` | sprk_eventtype_ref #4 hide Mscrm.HomepageGrid.sprk_eventtype_ref.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_eventtype_ref/HomepageGrid/Mscrm.HomepageGrid.sprk_eventtype_ref.Flows.RefreshCommandBar.RunFlow` | sprk_eventtype_ref #4 hide Mscrm.HomepageGrid.sprk_eventtype_ref.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_eventtype_ref/HomepageGrid/Mscrm.HomepageGrid.sprk_eventtype_ref.Flows.RefreshCommandBar.RunWorkflow` | sprk_eventtype_ref #4 hide Mscrm.HomepageGrid.sprk_eventtype_ref.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_eventtype_ref/Form/AccessChecker.OpenDialog.sprk_eventtype_ref.Button` | sprk_eventtype_ref #5 hide AccessChecker.OpenDialog.sprk_eventtype_ref.Button | applied now |
| `sprk_eventtype_ref/Form/Mscrm.Form.sprk_eventtype_ref.AddToQueue` | sprk_eventtype_ref #6 hide Mscrm.Form.sprk_eventtype_ref.AddToQueue | applied now |
| `sprk_eventtype_ref/Form/Mscrm.Form.sprk_eventtype_ref.QueueItemDetail` | sprk_eventtype_ref #7 hide Mscrm.Form.sprk_eventtype_ref.QueueItemDetail | applied now |
| `sprk_eventtype_ref/SubGrid/Mscrm.SubGrid.sprk_eventtype_ref.SendSelected` | sprk_eventtype_ref #8 hide Mscrm.SubGrid.sprk_eventtype_ref.SendSelected | applied now |
| `sprk_eventtype_ref/SubGrid/Mscrm.SubGrid.sprk_eventtype_ref.Charts` | sprk_eventtype_ref #9 hide Mscrm.SubGrid.sprk_eventtype_ref.Charts | applied now |
| `sprk_eventtype_ref/SubGrid/Mscrm.SubGrid.sprk_eventtype_ref.ChangeLayout.LeftRight` | sprk_eventtype_ref #9 hide Mscrm.SubGrid.sprk_eventtype_ref.Charts (child, hidden with its parent) | applied now |
| `sprk_eventtype_ref/SubGrid/Mscrm.SubGrid.sprk_eventtype_ref.Flows.RefreshCommandBar` | sprk_eventtype_ref #10 hide Mscrm.SubGrid.sprk_eventtype_ref.Flows.RefreshCommandBar | applied now |
| `d2:sprk_eventtype_ref/Form/Mscrm.Form.sprk_eventtype_ref.SendSelected` | sprk_eventtype_ref #11 hide Mscrm.Form.sprk_eventtype_ref.SendSelected | applied now |
| `sprk_invoice/HomepageGrid/Mscrm.HomepageGrid.sprk_invoice.Charts` | sprk_invoice #1 hide Mscrm.HomepageGrid.sprk_invoice.Charts | applied now |
| `sprk_invoice/HomepageGrid/Mscrm.HomepageGrid.sprk_invoice.Send` | sprk_invoice #2 hide Mscrm.HomepageGrid.sprk_invoice.Send | applied now |
| `sprk_invoice/HomepageGrid/Mscrm.HomepageGrid.sprk_invoice.Send.Selected` | sprk_invoice #2 hide Mscrm.HomepageGrid.sprk_invoice.Send (child, hidden with its parent) | applied now |
| `sprk_invoice/HomepageGrid/Mscrm.HomepageGrid.sprk_invoice.Send.View` | sprk_invoice #2 hide Mscrm.HomepageGrid.sprk_invoice.Send (child, hidden with its parent) | applied now |
| `sprk_invoice/HomepageGrid/Mscrm.HomepageGrid.sprk_invoice.Flows.RefreshCommandBar` | sprk_invoice #3 hide Mscrm.HomepageGrid.sprk_invoice.Flows.RefreshCommandBar | applied now |
| `sprk_invoice/HomepageGrid/Mscrm.HomepageGrid.sprk_invoice.Flows.RefreshCommandBar.Flows` | sprk_invoice #4 hide Mscrm.HomepageGrid.sprk_invoice.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_invoice/HomepageGrid/Mscrm.HomepageGrid.sprk_invoice.Flows.RefreshCommandBar.ManageFlows` | sprk_invoice #4 hide Mscrm.HomepageGrid.sprk_invoice.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_invoice/HomepageGrid/Mscrm.HomepageGrid.sprk_invoice.Flows.RefreshCommandBar.RunFlow` | sprk_invoice #4 hide Mscrm.HomepageGrid.sprk_invoice.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_invoice/HomepageGrid/Mscrm.HomepageGrid.sprk_invoice.Flows.RefreshCommandBar.RunWorkflow` | sprk_invoice #4 hide Mscrm.HomepageGrid.sprk_invoice.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_invoice/Form/AccessChecker.OpenDialog.sprk_invoice.Button` | sprk_invoice #5 hide AccessChecker.OpenDialog.sprk_invoice.Button | applied now |
| `sprk_invoice/Form/Mscrm.Form.sprk_invoice.AddToQueue` | sprk_invoice #6 hide Mscrm.Form.sprk_invoice.AddToQueue | applied now |
| `sprk_invoice/Form/Mscrm.Form.sprk_invoice.QueueItemDetail` | sprk_invoice #7 hide Mscrm.Form.sprk_invoice.QueueItemDetail | applied now |
| `sprk_invoice/SubGrid/Mscrm.SubGrid.sprk_invoice.SendSelected` | sprk_invoice #8 hide Mscrm.SubGrid.sprk_invoice.SendSelected | applied now |
| `sprk_invoice/SubGrid/Mscrm.SubGrid.sprk_invoice.Charts` | sprk_invoice #9 hide Mscrm.SubGrid.sprk_invoice.Charts | applied now |
| `sprk_invoice/SubGrid/Mscrm.SubGrid.sprk_invoice.ChangeLayout.LeftRight` | sprk_invoice #9 hide Mscrm.SubGrid.sprk_invoice.Charts (child, hidden with its parent) | applied now |
| `sprk_invoice/SubGrid/Mscrm.SubGrid.sprk_invoice.Flows.RefreshCommandBar` | sprk_invoice #10 hide Mscrm.SubGrid.sprk_invoice.Flows.RefreshCommandBar | applied now |
| `d2:sprk_invoice/Form/Mscrm.Form.sprk_invoice.SendSelected` | sprk_invoice #11 hide Mscrm.Form.sprk_invoice.SendSelected | applied now |
| `sprk_invoiceapproval/HomepageGrid/Mscrm.HomepageGrid.sprk_invoiceapproval.Charts` | sprk_invoiceapproval #1 hide Mscrm.HomepageGrid.sprk_invoiceapproval.Charts | applied now |
| `sprk_invoiceapproval/HomepageGrid/Mscrm.HomepageGrid.sprk_invoiceapproval.Send` | sprk_invoiceapproval #2 hide Mscrm.HomepageGrid.sprk_invoiceapproval.Send | applied now |
| `sprk_invoiceapproval/HomepageGrid/Mscrm.HomepageGrid.sprk_invoiceapproval.Send.Selected` | sprk_invoiceapproval #2 hide Mscrm.HomepageGrid.sprk_invoiceapproval.Send (child, hidden with its parent) | applied now |
| `sprk_invoiceapproval/HomepageGrid/Mscrm.HomepageGrid.sprk_invoiceapproval.Send.View` | sprk_invoiceapproval #2 hide Mscrm.HomepageGrid.sprk_invoiceapproval.Send (child, hidden with its parent) | applied now |
| `sprk_invoiceapproval/HomepageGrid/Mscrm.HomepageGrid.sprk_invoiceapproval.Flows.RefreshCommandBar` | sprk_invoiceapproval #3 hide Mscrm.HomepageGrid.sprk_invoiceapproval.Flows.RefreshCommandBar | applied now |
| `sprk_invoiceapproval/HomepageGrid/Mscrm.HomepageGrid.sprk_invoiceapproval.Flows.RefreshCommandBar.Flows` | sprk_invoiceapproval #4 hide Mscrm.HomepageGrid.sprk_invoiceapproval.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_invoiceapproval/HomepageGrid/Mscrm.HomepageGrid.sprk_invoiceapproval.Flows.RefreshCommandBar.ManageFlows` | sprk_invoiceapproval #4 hide Mscrm.HomepageGrid.sprk_invoiceapproval.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_invoiceapproval/HomepageGrid/Mscrm.HomepageGrid.sprk_invoiceapproval.Flows.RefreshCommandBar.RunFlow` | sprk_invoiceapproval #4 hide Mscrm.HomepageGrid.sprk_invoiceapproval.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_invoiceapproval/HomepageGrid/Mscrm.HomepageGrid.sprk_invoiceapproval.Flows.RefreshCommandBar.RunWorkflow` | sprk_invoiceapproval #4 hide Mscrm.HomepageGrid.sprk_invoiceapproval.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_invoiceapproval/Form/AccessChecker.OpenDialog.sprk_invoiceapproval.Button` | sprk_invoiceapproval #5 hide AccessChecker.OpenDialog.sprk_invoiceapproval.Button | applied now |
| `sprk_invoiceapproval/Form/Mscrm.Form.sprk_invoiceapproval.AddToQueue` | sprk_invoiceapproval #6 hide Mscrm.Form.sprk_invoiceapproval.AddToQueue | applied now |
| `sprk_invoiceapproval/Form/Mscrm.Form.sprk_invoiceapproval.QueueItemDetail` | sprk_invoiceapproval #7 hide Mscrm.Form.sprk_invoiceapproval.QueueItemDetail | applied now |
| `sprk_invoiceapproval/SubGrid/Mscrm.SubGrid.sprk_invoiceapproval.SendSelected` | sprk_invoiceapproval #8 hide Mscrm.SubGrid.sprk_invoiceapproval.SendSelected | applied now |
| `sprk_invoiceapproval/SubGrid/Mscrm.SubGrid.sprk_invoiceapproval.Charts` | sprk_invoiceapproval #9 hide Mscrm.SubGrid.sprk_invoiceapproval.Charts | applied now |
| `sprk_invoiceapproval/SubGrid/Mscrm.SubGrid.sprk_invoiceapproval.ChangeLayout.LeftRight` | sprk_invoiceapproval #9 hide Mscrm.SubGrid.sprk_invoiceapproval.Charts (child, hidden with its parent) | applied now |
| `sprk_invoiceapproval/SubGrid/Mscrm.SubGrid.sprk_invoiceapproval.Flows.RefreshCommandBar` | sprk_invoiceapproval #10 hide Mscrm.SubGrid.sprk_invoiceapproval.Flows.RefreshCommandBar | applied now |
| `d2:sprk_invoiceapproval/Form/Mscrm.Form.sprk_invoiceapproval.SendSelected` | sprk_invoiceapproval #11 hide Mscrm.Form.sprk_invoiceapproval.SendSelected | applied now |
| `sprk_invoicecorrection/HomepageGrid/Mscrm.HomepageGrid.sprk_invoicecorrection.Charts` | sprk_invoicecorrection #1 hide Mscrm.HomepageGrid.sprk_invoicecorrection.Charts | applied now |
| `sprk_invoicecorrection/HomepageGrid/Mscrm.HomepageGrid.sprk_invoicecorrection.Send` | sprk_invoicecorrection #2 hide Mscrm.HomepageGrid.sprk_invoicecorrection.Send | applied now |
| `sprk_invoicecorrection/HomepageGrid/Mscrm.HomepageGrid.sprk_invoicecorrection.Send.Selected` | sprk_invoicecorrection #2 hide Mscrm.HomepageGrid.sprk_invoicecorrection.Send (child, hidden with its parent) | applied now |
| `sprk_invoicecorrection/HomepageGrid/Mscrm.HomepageGrid.sprk_invoicecorrection.Send.View` | sprk_invoicecorrection #2 hide Mscrm.HomepageGrid.sprk_invoicecorrection.Send (child, hidden with its parent) | applied now |
| `sprk_invoicecorrection/HomepageGrid/Mscrm.HomepageGrid.sprk_invoicecorrection.Flows.RefreshCommandBar` | sprk_invoicecorrection #3 hide Mscrm.HomepageGrid.sprk_invoicecorrection.Flows.RefreshCommandBar | applied now |
| `sprk_invoicecorrection/HomepageGrid/Mscrm.HomepageGrid.sprk_invoicecorrection.Flows.RefreshCommandBar.Flows` | sprk_invoicecorrection #4 hide Mscrm.HomepageGrid.sprk_invoicecorrection.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_invoicecorrection/HomepageGrid/Mscrm.HomepageGrid.sprk_invoicecorrection.Flows.RefreshCommandBar.ManageFlows` | sprk_invoicecorrection #4 hide Mscrm.HomepageGrid.sprk_invoicecorrection.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_invoicecorrection/HomepageGrid/Mscrm.HomepageGrid.sprk_invoicecorrection.Flows.RefreshCommandBar.RunFlow` | sprk_invoicecorrection #4 hide Mscrm.HomepageGrid.sprk_invoicecorrection.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_invoicecorrection/HomepageGrid/Mscrm.HomepageGrid.sprk_invoicecorrection.Flows.RefreshCommandBar.RunWorkflow` | sprk_invoicecorrection #4 hide Mscrm.HomepageGrid.sprk_invoicecorrection.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_invoicecorrection/Form/AccessChecker.OpenDialog.sprk_invoicecorrection.Button` | sprk_invoicecorrection #5 hide AccessChecker.OpenDialog.sprk_invoicecorrection.Button | applied now |
| `sprk_invoicecorrection/Form/Mscrm.Form.sprk_invoicecorrection.AddToQueue` | sprk_invoicecorrection #6 hide Mscrm.Form.sprk_invoicecorrection.AddToQueue | applied now |
| `sprk_invoicecorrection/Form/Mscrm.Form.sprk_invoicecorrection.QueueItemDetail` | sprk_invoicecorrection #7 hide Mscrm.Form.sprk_invoicecorrection.QueueItemDetail | applied now |
| `sprk_invoicecorrection/SubGrid/Mscrm.SubGrid.sprk_invoicecorrection.SendSelected` | sprk_invoicecorrection #8 hide Mscrm.SubGrid.sprk_invoicecorrection.SendSelected | applied now |
| `sprk_invoicecorrection/SubGrid/Mscrm.SubGrid.sprk_invoicecorrection.Charts` | sprk_invoicecorrection #9 hide Mscrm.SubGrid.sprk_invoicecorrection.Charts | applied now |
| `sprk_invoicecorrection/SubGrid/Mscrm.SubGrid.sprk_invoicecorrection.ChangeLayout.LeftRight` | sprk_invoicecorrection #9 hide Mscrm.SubGrid.sprk_invoicecorrection.Charts (child, hidden with its parent) | applied now |
| `sprk_invoicecorrection/SubGrid/Mscrm.SubGrid.sprk_invoicecorrection.Flows.RefreshCommandBar` | sprk_invoicecorrection #10 hide Mscrm.SubGrid.sprk_invoicecorrection.Flows.RefreshCommandBar | applied now |
| `d2:sprk_invoicecorrection/Form/Mscrm.Form.sprk_invoicecorrection.SendSelected` | sprk_invoicecorrection #11 hide Mscrm.Form.sprk_invoicecorrection.SendSelected | applied now |
| `sprk_invoicesubmission/HomepageGrid/Mscrm.HomepageGrid.sprk_invoicesubmission.Charts` | sprk_invoicesubmission #1 hide Mscrm.HomepageGrid.sprk_invoicesubmission.Charts | applied now |
| `sprk_invoicesubmission/HomepageGrid/Mscrm.HomepageGrid.sprk_invoicesubmission.Send` | sprk_invoicesubmission #2 hide Mscrm.HomepageGrid.sprk_invoicesubmission.Send | applied now |
| `sprk_invoicesubmission/HomepageGrid/Mscrm.HomepageGrid.sprk_invoicesubmission.Send.Selected` | sprk_invoicesubmission #2 hide Mscrm.HomepageGrid.sprk_invoicesubmission.Send (child, hidden with its parent) | applied now |
| `sprk_invoicesubmission/HomepageGrid/Mscrm.HomepageGrid.sprk_invoicesubmission.Send.View` | sprk_invoicesubmission #2 hide Mscrm.HomepageGrid.sprk_invoicesubmission.Send (child, hidden with its parent) | applied now |
| `sprk_invoicesubmission/HomepageGrid/Mscrm.HomepageGrid.sprk_invoicesubmission.Flows.RefreshCommandBar` | sprk_invoicesubmission #3 hide Mscrm.HomepageGrid.sprk_invoicesubmission.Flows.RefreshCommandBar | applied now |
| `sprk_invoicesubmission/HomepageGrid/Mscrm.HomepageGrid.sprk_invoicesubmission.Flows.RefreshCommandBar.Flows` | sprk_invoicesubmission #4 hide Mscrm.HomepageGrid.sprk_invoicesubmission.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_invoicesubmission/HomepageGrid/Mscrm.HomepageGrid.sprk_invoicesubmission.Flows.RefreshCommandBar.ManageFlows` | sprk_invoicesubmission #4 hide Mscrm.HomepageGrid.sprk_invoicesubmission.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_invoicesubmission/HomepageGrid/Mscrm.HomepageGrid.sprk_invoicesubmission.Flows.RefreshCommandBar.RunFlow` | sprk_invoicesubmission #4 hide Mscrm.HomepageGrid.sprk_invoicesubmission.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_invoicesubmission/HomepageGrid/Mscrm.HomepageGrid.sprk_invoicesubmission.Flows.RefreshCommandBar.RunWorkflow` | sprk_invoicesubmission #4 hide Mscrm.HomepageGrid.sprk_invoicesubmission.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_invoicesubmission/Form/AccessChecker.OpenDialog.sprk_invoicesubmission.Button` | sprk_invoicesubmission #5 hide AccessChecker.OpenDialog.sprk_invoicesubmission.Button | applied now |
| `sprk_invoicesubmission/Form/Mscrm.Form.sprk_invoicesubmission.AddToQueue` | sprk_invoicesubmission #6 hide Mscrm.Form.sprk_invoicesubmission.AddToQueue | applied now |
| `sprk_invoicesubmission/Form/Mscrm.Form.sprk_invoicesubmission.QueueItemDetail` | sprk_invoicesubmission #7 hide Mscrm.Form.sprk_invoicesubmission.QueueItemDetail | applied now |
| `sprk_invoicesubmission/SubGrid/Mscrm.SubGrid.sprk_invoicesubmission.SendSelected` | sprk_invoicesubmission #8 hide Mscrm.SubGrid.sprk_invoicesubmission.SendSelected | applied now |
| `sprk_invoicesubmission/SubGrid/Mscrm.SubGrid.sprk_invoicesubmission.Charts` | sprk_invoicesubmission #9 hide Mscrm.SubGrid.sprk_invoicesubmission.Charts | applied now |
| `sprk_invoicesubmission/SubGrid/Mscrm.SubGrid.sprk_invoicesubmission.ChangeLayout.LeftRight` | sprk_invoicesubmission #9 hide Mscrm.SubGrid.sprk_invoicesubmission.Charts (child, hidden with its parent) | applied now |
| `sprk_invoicesubmission/SubGrid/Mscrm.SubGrid.sprk_invoicesubmission.Flows.RefreshCommandBar` | sprk_invoicesubmission #10 hide Mscrm.SubGrid.sprk_invoicesubmission.Flows.RefreshCommandBar | applied now |
| `d2:sprk_invoicesubmission/Form/Mscrm.Form.sprk_invoicesubmission.SendSelected` | sprk_invoicesubmission #11 hide Mscrm.Form.sprk_invoicesubmission.SendSelected | applied now |
| `sprk_kpiassessment/HomepageGrid/Mscrm.HomepageGrid.sprk_kpiassessment.Charts` | sprk_kpiassessment #1 hide Mscrm.HomepageGrid.sprk_kpiassessment.Charts | applied now |
| `sprk_kpiassessment/HomepageGrid/Mscrm.HomepageGrid.sprk_kpiassessment.Send` | sprk_kpiassessment #2 hide Mscrm.HomepageGrid.sprk_kpiassessment.Send | applied now |
| `sprk_kpiassessment/HomepageGrid/Mscrm.HomepageGrid.sprk_kpiassessment.Send.Selected` | sprk_kpiassessment #2 hide Mscrm.HomepageGrid.sprk_kpiassessment.Send (child, hidden with its parent) | applied now |
| `sprk_kpiassessment/HomepageGrid/Mscrm.HomepageGrid.sprk_kpiassessment.Send.View` | sprk_kpiassessment #2 hide Mscrm.HomepageGrid.sprk_kpiassessment.Send (child, hidden with its parent) | applied now |
| `sprk_kpiassessment/HomepageGrid/Mscrm.HomepageGrid.sprk_kpiassessment.Flows.RefreshCommandBar` | sprk_kpiassessment #3 hide Mscrm.HomepageGrid.sprk_kpiassessment.Flows.RefreshCommandBar | applied now |
| `sprk_kpiassessment/HomepageGrid/Mscrm.HomepageGrid.sprk_kpiassessment.Flows.RefreshCommandBar.Flows` | sprk_kpiassessment #4 hide Mscrm.HomepageGrid.sprk_kpiassessment.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_kpiassessment/HomepageGrid/Mscrm.HomepageGrid.sprk_kpiassessment.Flows.RefreshCommandBar.ManageFlows` | sprk_kpiassessment #4 hide Mscrm.HomepageGrid.sprk_kpiassessment.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_kpiassessment/HomepageGrid/Mscrm.HomepageGrid.sprk_kpiassessment.Flows.RefreshCommandBar.RunFlow` | sprk_kpiassessment #4 hide Mscrm.HomepageGrid.sprk_kpiassessment.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_kpiassessment/HomepageGrid/Mscrm.HomepageGrid.sprk_kpiassessment.Flows.RefreshCommandBar.RunWorkflow` | sprk_kpiassessment #4 hide Mscrm.HomepageGrid.sprk_kpiassessment.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_kpiassessment/Form/AccessChecker.OpenDialog.sprk_kpiassessment.Button` | sprk_kpiassessment #5 hide AccessChecker.OpenDialog.sprk_kpiassessment.Button | applied now |
| `sprk_kpiassessment/Form/Mscrm.Form.sprk_kpiassessment.AddToQueue` | sprk_kpiassessment #6 hide Mscrm.Form.sprk_kpiassessment.AddToQueue | applied now |
| `sprk_kpiassessment/Form/Mscrm.Form.sprk_kpiassessment.QueueItemDetail` | sprk_kpiassessment #7 hide Mscrm.Form.sprk_kpiassessment.QueueItemDetail | applied now |
| `sprk_kpiassessment/SubGrid/Mscrm.SubGrid.sprk_kpiassessment.SendSelected` | sprk_kpiassessment #8 hide Mscrm.SubGrid.sprk_kpiassessment.SendSelected | applied now |
| `sprk_kpiassessment/SubGrid/Mscrm.SubGrid.sprk_kpiassessment.Charts` | sprk_kpiassessment #9 hide Mscrm.SubGrid.sprk_kpiassessment.Charts | applied now |
| `sprk_kpiassessment/SubGrid/Mscrm.SubGrid.sprk_kpiassessment.ChangeLayout.LeftRight` | sprk_kpiassessment #9 hide Mscrm.SubGrid.sprk_kpiassessment.Charts (child, hidden with its parent) | applied now |
| `sprk_kpiassessment/SubGrid/Mscrm.SubGrid.sprk_kpiassessment.Flows.RefreshCommandBar` | sprk_kpiassessment #10 hide Mscrm.SubGrid.sprk_kpiassessment.Flows.RefreshCommandBar | applied now |
| `d2:sprk_kpiassessment/Form/Mscrm.Form.sprk_kpiassessment.SendSelected` | sprk_kpiassessment #11 hide Mscrm.Form.sprk_kpiassessment.SendSelected | applied now |
| `sprk_matter/HomepageGrid/Mscrm.HomepageGrid.sprk_matter.Charts` | sprk_matter #1 hide Mscrm.HomepageGrid.sprk_matter.Charts | applied now |
| `sprk_matter/HomepageGrid/Mscrm.HomepageGrid.sprk_matter.Send` | sprk_matter #2 hide Mscrm.HomepageGrid.sprk_matter.Send | applied now |
| `sprk_matter/HomepageGrid/Mscrm.HomepageGrid.sprk_matter.Send.Selected` | sprk_matter #2 hide Mscrm.HomepageGrid.sprk_matter.Send (child, hidden with its parent) | applied now |
| `sprk_matter/HomepageGrid/Mscrm.HomepageGrid.sprk_matter.Send.View` | sprk_matter #2 hide Mscrm.HomepageGrid.sprk_matter.Send (child, hidden with its parent) | applied now |
| `sprk_matter/HomepageGrid/Mscrm.HomepageGrid.sprk_matter.Flows.RefreshCommandBar` | sprk_matter #3 hide Mscrm.HomepageGrid.sprk_matter.Flows.RefreshCommandBar | applied now |
| `sprk_matter/HomepageGrid/Mscrm.HomepageGrid.sprk_matter.Flows.RefreshCommandBar.Flows` | sprk_matter #4 hide Mscrm.HomepageGrid.sprk_matter.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_matter/HomepageGrid/Mscrm.HomepageGrid.sprk_matter.Flows.RefreshCommandBar.ManageFlows` | sprk_matter #4 hide Mscrm.HomepageGrid.sprk_matter.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_matter/HomepageGrid/Mscrm.HomepageGrid.sprk_matter.Flows.RefreshCommandBar.RunFlow` | sprk_matter #4 hide Mscrm.HomepageGrid.sprk_matter.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_matter/HomepageGrid/Mscrm.HomepageGrid.sprk_matter.Flows.RefreshCommandBar.RunWorkflow` | sprk_matter #4 hide Mscrm.HomepageGrid.sprk_matter.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_matter/Form/AccessChecker.OpenDialog.sprk_matter.Button` | sprk_matter #5 hide AccessChecker.OpenDialog.sprk_matter.Button | applied now |
| `sprk_matter/Form/Mscrm.Form.sprk_matter.AddToQueue` | sprk_matter #6 hide Mscrm.Form.sprk_matter.AddToQueue | applied now |
| `sprk_matter/Form/Mscrm.Form.sprk_matter.QueueItemDetail` | sprk_matter #7 hide Mscrm.Form.sprk_matter.QueueItemDetail | applied now |
| `sprk_matter/SubGrid/Mscrm.SubGrid.sprk_matter.SendSelected` | sprk_matter #8 hide Mscrm.SubGrid.sprk_matter.SendSelected | applied now |
| `sprk_matter/SubGrid/Mscrm.SubGrid.sprk_matter.Charts` | sprk_matter #9 hide Mscrm.SubGrid.sprk_matter.Charts | applied now |
| `sprk_matter/SubGrid/Mscrm.SubGrid.sprk_matter.ChangeLayout.LeftRight` | sprk_matter #9 hide Mscrm.SubGrid.sprk_matter.Charts (child, hidden with its parent) | applied now |
| `d2:sprk_matter/Form/Mscrm.Form.sprk_matter.SendSelected` | sprk_matter #10 hide Mscrm.Form.sprk_matter.SendSelected | applied now |
| `sprk_matter/HomepageGrid/sprk.Matter.NewWizard.Grid.Button` | sprk_matter #11 set sprk.Matter.NewWizard.Grid.Button | applied (agreement recorded, #3642; 2026-12-05) |
| `sprk_matter/Form/sprk.NativeCreate.sprk_matter.Form.New` | sprk_matter #12 set sprk.NativeCreate.sprk_matter.Form.New + move (see the follow-up) | removed 2026-12-04: #3643's generator writes it |
| `sprk_matter/Form/sprk.Wizard.Matter.CreateEvent.Button` | sprk_matter #13 group sprk.CommandBar.sprk_matter.Form.Create | applied (agreement recorded, #3642 + #3641; 2026-12-05) |
| `sprk_matter/Form/sprk.Wizard.Matter.CreateProject.Button` | sprk_matter #13 group sprk.CommandBar.sprk_matter.Form.Create | applied (agreement recorded, #3642 + #3641; 2026-12-05) |
| `sprk_matter/Form/sprk.Wizard.Matter.CreateTodo.Button` | sprk_matter #13 group sprk.CommandBar.sprk_matter.Form.Create | applied (agreement recorded, #3642 + #3641; 2026-12-05) |
| `sprk_matter/Form/sprk.Wizard.Matter.SummarizeFiles.Button` | sprk_matter #13 group sprk.CommandBar.sprk_matter.Form.Create | applied (agreement recorded, #3642 + #3641; 2026-12-05) |
| `sprk_matter/Form/sprk.Wizard.Matter.FindSimilar.Button` | sprk_matter #13 group sprk.CommandBar.sprk_matter.Form.Create | applied (agreement recorded, #3642 + #3641; 2026-12-05) |
| `sprk_matter/Form/sprk.Wizard.Matter.CreateEvent.Button` | sprk_matter #14 set sprk.Wizard.Matter.CreateEvent.Button | applied (agreement recorded, #3642; 2026-12-05) |
| `sprk_matter/Form/sprk.Wizard.Matter.CreateProject.Button` | sprk_matter #15 set sprk.Wizard.Matter.CreateProject.Button | applied (agreement recorded, #3642; 2026-12-05) |
| `sprk_matter/Form/sprk.Wizard.Matter.FindSimilar.Button` | sprk_matter #16 set sprk.Wizard.Matter.FindSimilar.Button | applied (agreement recorded, #3642; 2026-12-05) |
| `sprk_matter/Form/sprk.Wizard.Matter.SummarizeFiles.Button` | sprk_matter #17 set sprk.Wizard.Matter.SummarizeFiles.Button | applied (agreement recorded, #3642; 2026-12-05) |
| `sprk_matter/Form/sprk.Wizard.Matter.UploadDocuments.Button` | sprk_matter #18 set sprk.Wizard.Matter.UploadDocuments.Button | applied (agreement recorded, #3642; 2026-12-05) |
| `d4:sprk_matter/Form/sprk.Wizard.Matter.CreateTodo.Button` | sprk_matter #19 set sprk.Wizard.Matter.CreateTodo.Button | applied (agreement recorded, #3641; 2026-12-05) |
| `sprk_matter/Form/sprk.Wizard.Matter.PlaybookLibrary.Button` | sprk_matter #20 remove sprk.Wizard.Matter.PlaybookLibrary.Button.CustomAction | applied (agreement recorded, #3642; 2026-12-05) |
| `sprk_memo/HomepageGrid/Mscrm.HomepageGrid.sprk_memo.Charts` | sprk_memo #1 hide Mscrm.HomepageGrid.sprk_memo.Charts | applied now |
| `sprk_memo/HomepageGrid/Mscrm.HomepageGrid.sprk_memo.Send` | sprk_memo #2 hide Mscrm.HomepageGrid.sprk_memo.Send | applied now |
| `sprk_memo/HomepageGrid/Mscrm.HomepageGrid.sprk_memo.Send.Selected` | sprk_memo #2 hide Mscrm.HomepageGrid.sprk_memo.Send (child, hidden with its parent) | applied now |
| `sprk_memo/HomepageGrid/Mscrm.HomepageGrid.sprk_memo.Send.View` | sprk_memo #2 hide Mscrm.HomepageGrid.sprk_memo.Send (child, hidden with its parent) | applied now |
| `sprk_memo/HomepageGrid/Mscrm.HomepageGrid.sprk_memo.Flows.RefreshCommandBar` | sprk_memo #3 hide Mscrm.HomepageGrid.sprk_memo.Flows.RefreshCommandBar | applied now |
| `sprk_memo/HomepageGrid/Mscrm.HomepageGrid.sprk_memo.Flows.RefreshCommandBar.Flows` | sprk_memo #4 hide Mscrm.HomepageGrid.sprk_memo.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_memo/HomepageGrid/Mscrm.HomepageGrid.sprk_memo.Flows.RefreshCommandBar.ManageFlows` | sprk_memo #4 hide Mscrm.HomepageGrid.sprk_memo.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_memo/HomepageGrid/Mscrm.HomepageGrid.sprk_memo.Flows.RefreshCommandBar.RunFlow` | sprk_memo #4 hide Mscrm.HomepageGrid.sprk_memo.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_memo/HomepageGrid/Mscrm.HomepageGrid.sprk_memo.Flows.RefreshCommandBar.RunWorkflow` | sprk_memo #4 hide Mscrm.HomepageGrid.sprk_memo.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_memo/Form/AccessChecker.OpenDialog.sprk_memo.Button` | sprk_memo #5 hide AccessChecker.OpenDialog.sprk_memo.Button | applied now |
| `sprk_memo/Form/Mscrm.Form.sprk_memo.AddToQueue` | sprk_memo #6 hide Mscrm.Form.sprk_memo.AddToQueue | applied now |
| `sprk_memo/Form/Mscrm.Form.sprk_memo.QueueItemDetail` | sprk_memo #7 hide Mscrm.Form.sprk_memo.QueueItemDetail | applied now |
| `sprk_memo/SubGrid/Mscrm.SubGrid.sprk_memo.SendSelected` | sprk_memo #8 hide Mscrm.SubGrid.sprk_memo.SendSelected | applied now |
| `sprk_memo/SubGrid/Mscrm.SubGrid.sprk_memo.Charts` | sprk_memo #9 hide Mscrm.SubGrid.sprk_memo.Charts | applied now |
| `sprk_memo/SubGrid/Mscrm.SubGrid.sprk_memo.ChangeLayout.LeftRight` | sprk_memo #9 hide Mscrm.SubGrid.sprk_memo.Charts (child, hidden with its parent) | applied now |
| `sprk_memo/SubGrid/Mscrm.SubGrid.sprk_memo.Flows.RefreshCommandBar` | sprk_memo #10 hide Mscrm.SubGrid.sprk_memo.Flows.RefreshCommandBar | applied now |
| `d2:sprk_memo/Form/Mscrm.Form.sprk_memo.SendSelected` | sprk_memo #11 hide Mscrm.Form.sprk_memo.SendSelected | applied now |
| `sprk_organization/HomepageGrid/Mscrm.HomepageGrid.sprk_organization.Charts` | sprk_organization #1 hide Mscrm.HomepageGrid.sprk_organization.Charts | applied now |
| `sprk_organization/HomepageGrid/Mscrm.HomepageGrid.sprk_organization.Send` | sprk_organization #2 hide Mscrm.HomepageGrid.sprk_organization.Send | applied now |
| `sprk_organization/HomepageGrid/Mscrm.HomepageGrid.sprk_organization.Send.Selected` | sprk_organization #2 hide Mscrm.HomepageGrid.sprk_organization.Send (child, hidden with its parent) | applied now |
| `sprk_organization/HomepageGrid/Mscrm.HomepageGrid.sprk_organization.Send.View` | sprk_organization #2 hide Mscrm.HomepageGrid.sprk_organization.Send (child, hidden with its parent) | applied now |
| `sprk_organization/Form/AccessChecker.OpenDialog.sprk_organization.Button` | sprk_organization #3 hide AccessChecker.OpenDialog.sprk_organization.Button | applied now |
| `sprk_organization/SubGrid/Mscrm.SubGrid.sprk_organization.SendSelected` | sprk_organization #4 hide Mscrm.SubGrid.sprk_organization.SendSelected | applied now |
| `sprk_organization/SubGrid/Mscrm.SubGrid.sprk_organization.Charts` | sprk_organization #5 hide Mscrm.SubGrid.sprk_organization.Charts | applied now |
| `sprk_organization/SubGrid/Mscrm.SubGrid.sprk_organization.ChangeLayout.LeftRight` | sprk_organization #5 hide Mscrm.SubGrid.sprk_organization.Charts (child, hidden with its parent) | applied now |
| `d2:sprk_organization/Form/Mscrm.Form.sprk_organization.SendSelected` | sprk_organization #6 hide Mscrm.Form.sprk_organization.SendSelected | applied now |
| `sprk_project/HomepageGrid/Mscrm.HomepageGrid.sprk_project.Charts` | sprk_project #1 hide Mscrm.HomepageGrid.sprk_project.Charts | applied now |
| `sprk_project/HomepageGrid/Mscrm.HomepageGrid.sprk_project.Send` | sprk_project #2 hide Mscrm.HomepageGrid.sprk_project.Send | applied now |
| `sprk_project/HomepageGrid/Mscrm.HomepageGrid.sprk_project.Send.Selected` | sprk_project #2 hide Mscrm.HomepageGrid.sprk_project.Send (child, hidden with its parent) | applied now |
| `sprk_project/HomepageGrid/Mscrm.HomepageGrid.sprk_project.Send.View` | sprk_project #2 hide Mscrm.HomepageGrid.sprk_project.Send (child, hidden with its parent) | applied now |
| `sprk_project/HomepageGrid/Mscrm.HomepageGrid.sprk_project.Flows.RefreshCommandBar` | sprk_project #3 hide Mscrm.HomepageGrid.sprk_project.Flows.RefreshCommandBar | applied now |
| `sprk_project/HomepageGrid/Mscrm.HomepageGrid.sprk_project.Flows.RefreshCommandBar.Flows` | sprk_project #4 hide Mscrm.HomepageGrid.sprk_project.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_project/HomepageGrid/Mscrm.HomepageGrid.sprk_project.Flows.RefreshCommandBar.ManageFlows` | sprk_project #4 hide Mscrm.HomepageGrid.sprk_project.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_project/HomepageGrid/Mscrm.HomepageGrid.sprk_project.Flows.RefreshCommandBar.RunFlow` | sprk_project #4 hide Mscrm.HomepageGrid.sprk_project.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_project/HomepageGrid/Mscrm.HomepageGrid.sprk_project.Flows.RefreshCommandBar.RunWorkflow` | sprk_project #4 hide Mscrm.HomepageGrid.sprk_project.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_project/Form/AccessChecker.OpenDialog.sprk_project.Button` | sprk_project #5 hide AccessChecker.OpenDialog.sprk_project.Button | applied now |
| `sprk_project/Form/Mscrm.Form.sprk_project.AddToQueue` | sprk_project #6 hide Mscrm.Form.sprk_project.AddToQueue | applied now |
| `sprk_project/Form/Mscrm.Form.sprk_project.QueueItemDetail` | sprk_project #7 hide Mscrm.Form.sprk_project.QueueItemDetail | applied now |
| `sprk_project/SubGrid/Mscrm.SubGrid.sprk_project.SendSelected` | sprk_project #8 hide Mscrm.SubGrid.sprk_project.SendSelected | applied now |
| `sprk_project/SubGrid/Mscrm.SubGrid.sprk_project.Charts` | sprk_project #9 hide Mscrm.SubGrid.sprk_project.Charts | applied now |
| `sprk_project/SubGrid/Mscrm.SubGrid.sprk_project.ChangeLayout.LeftRight` | sprk_project #9 hide Mscrm.SubGrid.sprk_project.Charts (child, hidden with its parent) | applied now |
| `sprk_project/SubGrid/Mscrm.SubGrid.sprk_project.Flows.RefreshCommandBar` | sprk_project #10 hide Mscrm.SubGrid.sprk_project.Flows.RefreshCommandBar | applied now |
| `d2:sprk_project/Form/Mscrm.Form.sprk_project.SendSelected` | sprk_project #11 hide Mscrm.Form.sprk_project.SendSelected | applied now |
| `sprk_project/HomepageGrid/sprk.Project.NewWizard.Grid.Button` | sprk_project #12 set sprk.Project.NewWizard.Grid.Button + move (see the follow-up) | applied (agreement recorded, #3642; 2026-12-05) |
| `sprk_project/Form/sprk.NativeCreate.sprk_project.Form.New` | sprk_project #13 set sprk.NativeCreate.sprk_project.Form.New + move (see the follow-up) | removed 2026-12-04: #3643's generator writes it |
| `d6:sprk_project/Form/sprk.Wizard.Project.PlaybookLibrary.Button` | sprk_project #14 remove sprk.Wizard.Project.PlaybookLibrary.CustomAction | applied (agreement recorded, #3642; 2026-12-05) |
| `sprk_registrationrequest/HomepageGrid/Mscrm.HomepageGrid.sprk_registrationrequest.Charts` | sprk_registrationrequest #1 hide Mscrm.HomepageGrid.sprk_registrationrequest.Charts | applied now |
| `sprk_registrationrequest/HomepageGrid/Mscrm.HomepageGrid.sprk_registrationrequest.Send` | sprk_registrationrequest #2 hide Mscrm.HomepageGrid.sprk_registrationrequest.Send | applied now |
| `sprk_registrationrequest/HomepageGrid/Mscrm.HomepageGrid.sprk_registrationrequest.Send.Selected` | sprk_registrationrequest #2 hide Mscrm.HomepageGrid.sprk_registrationrequest.Send (child, hidden with its parent) | applied now |
| `sprk_registrationrequest/HomepageGrid/Mscrm.HomepageGrid.sprk_registrationrequest.Send.View` | sprk_registrationrequest #2 hide Mscrm.HomepageGrid.sprk_registrationrequest.Send (child, hidden with its parent) | applied now |
| `sprk_registrationrequest/HomepageGrid/Mscrm.HomepageGrid.sprk_registrationrequest.Flows.RefreshCommandBar` | sprk_registrationrequest #3 hide Mscrm.HomepageGrid.sprk_registrationrequest.Flows.RefreshCommandBar | applied now |
| `sprk_registrationrequest/HomepageGrid/Mscrm.HomepageGrid.sprk_registrationrequest.Flows.RefreshCommandBar.Flows` | sprk_registrationrequest #4 hide Mscrm.HomepageGrid.sprk_registrationrequest.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_registrationrequest/HomepageGrid/Mscrm.HomepageGrid.sprk_registrationrequest.Flows.RefreshCommandBar.ManageFlows` | sprk_registrationrequest #4 hide Mscrm.HomepageGrid.sprk_registrationrequest.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_registrationrequest/HomepageGrid/Mscrm.HomepageGrid.sprk_registrationrequest.Flows.RefreshCommandBar.RunFlow` | sprk_registrationrequest #4 hide Mscrm.HomepageGrid.sprk_registrationrequest.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_registrationrequest/HomepageGrid/Mscrm.HomepageGrid.sprk_registrationrequest.Flows.RefreshCommandBar.RunWorkflow` | sprk_registrationrequest #4 hide Mscrm.HomepageGrid.sprk_registrationrequest.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_registrationrequest/Form/AccessChecker.OpenDialog.sprk_registrationrequest.Button` | sprk_registrationrequest #5 hide AccessChecker.OpenDialog.sprk_registrationrequest.Button | applied now |
| `sprk_registrationrequest/Form/Mscrm.Form.sprk_registrationrequest.AddToQueue` | sprk_registrationrequest #6 hide Mscrm.Form.sprk_registrationrequest.AddToQueue | applied now |
| `sprk_registrationrequest/Form/Mscrm.Form.sprk_registrationrequest.QueueItemDetail` | sprk_registrationrequest #7 hide Mscrm.Form.sprk_registrationrequest.QueueItemDetail | applied now |
| `sprk_registrationrequest/SubGrid/Mscrm.SubGrid.sprk_registrationrequest.SendSelected` | sprk_registrationrequest #8 hide Mscrm.SubGrid.sprk_registrationrequest.SendSelected | applied now |
| `sprk_registrationrequest/SubGrid/Mscrm.SubGrid.sprk_registrationrequest.Charts` | sprk_registrationrequest #9 hide Mscrm.SubGrid.sprk_registrationrequest.Charts | applied now |
| `sprk_registrationrequest/SubGrid/Mscrm.SubGrid.sprk_registrationrequest.ChangeLayout.LeftRight` | sprk_registrationrequest #9 hide Mscrm.SubGrid.sprk_registrationrequest.Charts (child, hidden with its parent) | applied now |
| `sprk_registrationrequest/SubGrid/Mscrm.SubGrid.sprk_registrationrequest.Flows.RefreshCommandBar` | sprk_registrationrequest #10 hide Mscrm.SubGrid.sprk_registrationrequest.Flows.RefreshCommandBar | applied now |
| `d2:sprk_registrationrequest/Form/Mscrm.Form.sprk_registrationrequest.SendSelected` | sprk_registrationrequest #11 hide Mscrm.Form.sprk_registrationrequest.SendSelected | applied now |
| `sprk_reportcard/HomepageGrid/Mscrm.HomepageGrid.sprk_reportcard.Charts` | sprk_reportcard #1 hide Mscrm.HomepageGrid.sprk_reportcard.Charts | applied now |
| `sprk_reportcard/HomepageGrid/Mscrm.HomepageGrid.sprk_reportcard.Send` | sprk_reportcard #2 hide Mscrm.HomepageGrid.sprk_reportcard.Send | applied now |
| `sprk_reportcard/HomepageGrid/Mscrm.HomepageGrid.sprk_reportcard.Send.Selected` | sprk_reportcard #2 hide Mscrm.HomepageGrid.sprk_reportcard.Send (child, hidden with its parent) | applied now |
| `sprk_reportcard/HomepageGrid/Mscrm.HomepageGrid.sprk_reportcard.Send.View` | sprk_reportcard #2 hide Mscrm.HomepageGrid.sprk_reportcard.Send (child, hidden with its parent) | applied now |
| `sprk_reportcard/HomepageGrid/Mscrm.HomepageGrid.sprk_reportcard.Flows.RefreshCommandBar` | sprk_reportcard #3 hide Mscrm.HomepageGrid.sprk_reportcard.Flows.RefreshCommandBar | applied now |
| `sprk_reportcard/HomepageGrid/Mscrm.HomepageGrid.sprk_reportcard.Flows.RefreshCommandBar.Flows` | sprk_reportcard #4 hide Mscrm.HomepageGrid.sprk_reportcard.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_reportcard/HomepageGrid/Mscrm.HomepageGrid.sprk_reportcard.Flows.RefreshCommandBar.ManageFlows` | sprk_reportcard #4 hide Mscrm.HomepageGrid.sprk_reportcard.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_reportcard/HomepageGrid/Mscrm.HomepageGrid.sprk_reportcard.Flows.RefreshCommandBar.RunFlow` | sprk_reportcard #4 hide Mscrm.HomepageGrid.sprk_reportcard.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_reportcard/HomepageGrid/Mscrm.HomepageGrid.sprk_reportcard.Flows.RefreshCommandBar.RunWorkflow` | sprk_reportcard #4 hide Mscrm.HomepageGrid.sprk_reportcard.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_reportcard/Form/AccessChecker.OpenDialog.sprk_reportcard.Button` | sprk_reportcard #5 hide AccessChecker.OpenDialog.sprk_reportcard.Button | applied now |
| `sprk_reportcard/Form/Mscrm.Form.sprk_reportcard.AddToQueue` | sprk_reportcard #6 hide Mscrm.Form.sprk_reportcard.AddToQueue | applied now |
| `sprk_reportcard/Form/Mscrm.Form.sprk_reportcard.QueueItemDetail` | sprk_reportcard #7 hide Mscrm.Form.sprk_reportcard.QueueItemDetail | applied now |
| `sprk_reportcard/SubGrid/Mscrm.SubGrid.sprk_reportcard.SendSelected` | sprk_reportcard #8 hide Mscrm.SubGrid.sprk_reportcard.SendSelected | applied now |
| `sprk_reportcard/SubGrid/Mscrm.SubGrid.sprk_reportcard.Charts` | sprk_reportcard #9 hide Mscrm.SubGrid.sprk_reportcard.Charts | applied now |
| `sprk_reportcard/SubGrid/Mscrm.SubGrid.sprk_reportcard.ChangeLayout.LeftRight` | sprk_reportcard #9 hide Mscrm.SubGrid.sprk_reportcard.Charts (child, hidden with its parent) | applied now |
| `sprk_reportcard/SubGrid/Mscrm.SubGrid.sprk_reportcard.Flows.RefreshCommandBar` | sprk_reportcard #10 hide Mscrm.SubGrid.sprk_reportcard.Flows.RefreshCommandBar | applied now |
| `d2:sprk_reportcard/Form/Mscrm.Form.sprk_reportcard.SendSelected` | sprk_reportcard #11 hide Mscrm.Form.sprk_reportcard.SendSelected | applied now |
| `sprk_reportcard/Form/sprk.NativeCreate.sprk_reportcard.Form.New` | sprk_reportcard #12 set sprk.NativeCreate.sprk_reportcard.Form.New + move (see the follow-up) | removed 2026-12-04: #3643's generator writes it |
| `sprk_servicerequest/HomepageGrid/Mscrm.HomepageGrid.sprk_servicerequest.Charts` | sprk_servicerequest #1 hide Mscrm.HomepageGrid.sprk_servicerequest.Charts | applied now |
| `sprk_servicerequest/HomepageGrid/Mscrm.HomepageGrid.sprk_servicerequest.Send` | sprk_servicerequest #2 hide Mscrm.HomepageGrid.sprk_servicerequest.Send | applied now |
| `sprk_servicerequest/HomepageGrid/Mscrm.HomepageGrid.sprk_servicerequest.Send.Selected` | sprk_servicerequest #2 hide Mscrm.HomepageGrid.sprk_servicerequest.Send (child, hidden with its parent) | applied now |
| `sprk_servicerequest/HomepageGrid/Mscrm.HomepageGrid.sprk_servicerequest.Send.View` | sprk_servicerequest #2 hide Mscrm.HomepageGrid.sprk_servicerequest.Send (child, hidden with its parent) | applied now |
| `sprk_servicerequest/HomepageGrid/Mscrm.HomepageGrid.sprk_servicerequest.Flows.RefreshCommandBar` | sprk_servicerequest #3 hide Mscrm.HomepageGrid.sprk_servicerequest.Flows.RefreshCommandBar | applied now |
| `sprk_servicerequest/HomepageGrid/Mscrm.HomepageGrid.sprk_servicerequest.Flows.RefreshCommandBar.Flows` | sprk_servicerequest #4 hide Mscrm.HomepageGrid.sprk_servicerequest.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_servicerequest/HomepageGrid/Mscrm.HomepageGrid.sprk_servicerequest.Flows.RefreshCommandBar.ManageFlows` | sprk_servicerequest #4 hide Mscrm.HomepageGrid.sprk_servicerequest.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_servicerequest/HomepageGrid/Mscrm.HomepageGrid.sprk_servicerequest.Flows.RefreshCommandBar.RunFlow` | sprk_servicerequest #4 hide Mscrm.HomepageGrid.sprk_servicerequest.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_servicerequest/HomepageGrid/Mscrm.HomepageGrid.sprk_servicerequest.Flows.RefreshCommandBar.RunWorkflow` | sprk_servicerequest #4 hide Mscrm.HomepageGrid.sprk_servicerequest.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_servicerequest/Form/AccessChecker.OpenDialog.sprk_servicerequest.Button` | sprk_servicerequest #5 hide AccessChecker.OpenDialog.sprk_servicerequest.Button | applied now |
| `sprk_servicerequest/Form/Mscrm.Form.sprk_servicerequest.AddToQueue` | sprk_servicerequest #6 hide Mscrm.Form.sprk_servicerequest.AddToQueue | applied now |
| `sprk_servicerequest/Form/Mscrm.Form.sprk_servicerequest.QueueItemDetail` | sprk_servicerequest #7 hide Mscrm.Form.sprk_servicerequest.QueueItemDetail | applied now |
| `sprk_servicerequest/SubGrid/Mscrm.SubGrid.sprk_servicerequest.SendSelected` | sprk_servicerequest #8 hide Mscrm.SubGrid.sprk_servicerequest.SendSelected | applied now |
| `sprk_servicerequest/SubGrid/Mscrm.SubGrid.sprk_servicerequest.Charts` | sprk_servicerequest #9 hide Mscrm.SubGrid.sprk_servicerequest.Charts | applied now |
| `sprk_servicerequest/SubGrid/Mscrm.SubGrid.sprk_servicerequest.ChangeLayout.LeftRight` | sprk_servicerequest #9 hide Mscrm.SubGrid.sprk_servicerequest.Charts (child, hidden with its parent) | applied now |
| `sprk_servicerequest/SubGrid/Mscrm.SubGrid.sprk_servicerequest.Flows.RefreshCommandBar` | sprk_servicerequest #10 hide Mscrm.SubGrid.sprk_servicerequest.Flows.RefreshCommandBar | applied now |
| `d2:sprk_servicerequest/Form/Mscrm.Form.sprk_servicerequest.SendSelected` | sprk_servicerequest #11 hide Mscrm.Form.sprk_servicerequest.SendSelected | applied now |
| `sprk_signal/HomepageGrid/Mscrm.HomepageGrid.sprk_signal.Charts` | sprk_signal #1 hide Mscrm.HomepageGrid.sprk_signal.Charts | applied now |
| `sprk_signal/HomepageGrid/Mscrm.HomepageGrid.sprk_signal.Send` | sprk_signal #2 hide Mscrm.HomepageGrid.sprk_signal.Send | applied now |
| `sprk_signal/HomepageGrid/Mscrm.HomepageGrid.sprk_signal.Send.Selected` | sprk_signal #2 hide Mscrm.HomepageGrid.sprk_signal.Send (child, hidden with its parent) | applied now |
| `sprk_signal/HomepageGrid/Mscrm.HomepageGrid.sprk_signal.Send.View` | sprk_signal #2 hide Mscrm.HomepageGrid.sprk_signal.Send (child, hidden with its parent) | applied now |
| `sprk_signal/HomepageGrid/Mscrm.HomepageGrid.sprk_signal.Flows.RefreshCommandBar` | sprk_signal #3 hide Mscrm.HomepageGrid.sprk_signal.Flows.RefreshCommandBar | applied now |
| `sprk_signal/HomepageGrid/Mscrm.HomepageGrid.sprk_signal.Flows.RefreshCommandBar.Flows` | sprk_signal #4 hide Mscrm.HomepageGrid.sprk_signal.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_signal/HomepageGrid/Mscrm.HomepageGrid.sprk_signal.Flows.RefreshCommandBar.ManageFlows` | sprk_signal #4 hide Mscrm.HomepageGrid.sprk_signal.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_signal/HomepageGrid/Mscrm.HomepageGrid.sprk_signal.Flows.RefreshCommandBar.RunFlow` | sprk_signal #4 hide Mscrm.HomepageGrid.sprk_signal.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_signal/HomepageGrid/Mscrm.HomepageGrid.sprk_signal.Flows.RefreshCommandBar.RunWorkflow` | sprk_signal #4 hide Mscrm.HomepageGrid.sprk_signal.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_signal/Form/AccessChecker.OpenDialog.sprk_signal.Button` | sprk_signal #5 hide AccessChecker.OpenDialog.sprk_signal.Button | applied now |
| `sprk_signal/Form/Mscrm.Form.sprk_signal.AddToQueue` | sprk_signal #6 hide Mscrm.Form.sprk_signal.AddToQueue | applied now |
| `sprk_signal/Form/Mscrm.Form.sprk_signal.QueueItemDetail` | sprk_signal #7 hide Mscrm.Form.sprk_signal.QueueItemDetail | applied now |
| `sprk_signal/SubGrid/Mscrm.SubGrid.sprk_signal.SendSelected` | sprk_signal #8 hide Mscrm.SubGrid.sprk_signal.SendSelected | applied now |
| `sprk_signal/SubGrid/Mscrm.SubGrid.sprk_signal.Charts` | sprk_signal #9 hide Mscrm.SubGrid.sprk_signal.Charts | applied now |
| `sprk_signal/SubGrid/Mscrm.SubGrid.sprk_signal.ChangeLayout.LeftRight` | sprk_signal #9 hide Mscrm.SubGrid.sprk_signal.Charts (child, hidden with its parent) | applied now |
| `sprk_signal/SubGrid/Mscrm.SubGrid.sprk_signal.Flows.RefreshCommandBar` | sprk_signal #10 hide Mscrm.SubGrid.sprk_signal.Flows.RefreshCommandBar | applied now |
| `d2:sprk_signal/Form/Mscrm.Form.sprk_signal.SendSelected` | sprk_signal #11 hide Mscrm.Form.sprk_signal.SendSelected | applied now |
| `sprk_todo/HomepageGrid/Mscrm.HomepageGrid.sprk_todo.Charts` | sprk_todo #1 hide Mscrm.HomepageGrid.sprk_todo.Charts | applied now |
| `sprk_todo/HomepageGrid/Mscrm.HomepageGrid.sprk_todo.Send` | sprk_todo #2 hide Mscrm.HomepageGrid.sprk_todo.Send | applied now |
| `sprk_todo/HomepageGrid/Mscrm.HomepageGrid.sprk_todo.Send.Selected` | sprk_todo #2 hide Mscrm.HomepageGrid.sprk_todo.Send (child, hidden with its parent) | applied now |
| `sprk_todo/HomepageGrid/Mscrm.HomepageGrid.sprk_todo.Send.View` | sprk_todo #2 hide Mscrm.HomepageGrid.sprk_todo.Send (child, hidden with its parent) | applied now |
| `sprk_todo/HomepageGrid/Mscrm.HomepageGrid.sprk_todo.Flows.RefreshCommandBar` | sprk_todo #3 hide Mscrm.HomepageGrid.sprk_todo.Flows.RefreshCommandBar | applied now |
| `sprk_todo/HomepageGrid/Mscrm.HomepageGrid.sprk_todo.Flows.RefreshCommandBar.Flows` | sprk_todo #4 hide Mscrm.HomepageGrid.sprk_todo.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_todo/HomepageGrid/Mscrm.HomepageGrid.sprk_todo.Flows.RefreshCommandBar.ManageFlows` | sprk_todo #4 hide Mscrm.HomepageGrid.sprk_todo.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_todo/HomepageGrid/Mscrm.HomepageGrid.sprk_todo.Flows.RefreshCommandBar.RunFlow` | sprk_todo #4 hide Mscrm.HomepageGrid.sprk_todo.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_todo/HomepageGrid/Mscrm.HomepageGrid.sprk_todo.Flows.RefreshCommandBar.RunWorkflow` | sprk_todo #4 hide Mscrm.HomepageGrid.sprk_todo.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_todo/Form/AccessChecker.OpenDialog.sprk_todo.Button` | sprk_todo #5 hide AccessChecker.OpenDialog.sprk_todo.Button | applied now |
| `sprk_todo/Form/Mscrm.Form.sprk_todo.AddToQueue` | sprk_todo #6 hide Mscrm.Form.sprk_todo.AddToQueue | applied now |
| `sprk_todo/Form/Mscrm.Form.sprk_todo.QueueItemDetail` | sprk_todo #7 hide Mscrm.Form.sprk_todo.QueueItemDetail | applied now |
| `sprk_todo/SubGrid/Mscrm.SubGrid.sprk_todo.SendSelected` | sprk_todo #8 hide Mscrm.SubGrid.sprk_todo.SendSelected | applied now |
| `sprk_todo/SubGrid/Mscrm.SubGrid.sprk_todo.Charts` | sprk_todo #9 hide Mscrm.SubGrid.sprk_todo.Charts | applied now |
| `sprk_todo/SubGrid/Mscrm.SubGrid.sprk_todo.ChangeLayout.LeftRight` | sprk_todo #9 hide Mscrm.SubGrid.sprk_todo.Charts (child, hidden with its parent) | applied now |
| `sprk_todo/SubGrid/Mscrm.SubGrid.sprk_todo.Flows.RefreshCommandBar` | sprk_todo #10 hide Mscrm.SubGrid.sprk_todo.Flows.RefreshCommandBar | applied now |
| `d2:sprk_todo/Form/Mscrm.Form.sprk_todo.SendSelected` | sprk_todo #11 hide Mscrm.Form.sprk_todo.SendSelected | applied now |
| `sprk_todo/HomepageGrid/sprk.NativeCreate.sprk_todo.Grid.New` | sprk_todo #12 set sprk.NativeCreate.sprk_todo.Grid.New + move (see the follow-up) | removed 2026-12-04: #3643's generator writes it |
| `sprk_todo/Form/sprk.NativeCreate.sprk_todo.Form.New` | sprk_todo #13 set sprk.NativeCreate.sprk_todo.Form.New + move (see the follow-up) | removed 2026-12-04: #3643's generator writes it |
| `sprk_workassignment/HomepageGrid/Mscrm.HomepageGrid.sprk_workassignment.Charts` | sprk_workassignment #1 hide Mscrm.HomepageGrid.sprk_workassignment.Charts | applied now |
| `sprk_workassignment/HomepageGrid/Mscrm.HomepageGrid.sprk_workassignment.Send` | sprk_workassignment #2 hide Mscrm.HomepageGrid.sprk_workassignment.Send | applied now |
| `sprk_workassignment/HomepageGrid/Mscrm.HomepageGrid.sprk_workassignment.Send.Selected` | sprk_workassignment #2 hide Mscrm.HomepageGrid.sprk_workassignment.Send (child, hidden with its parent) | applied now |
| `sprk_workassignment/HomepageGrid/Mscrm.HomepageGrid.sprk_workassignment.Send.View` | sprk_workassignment #2 hide Mscrm.HomepageGrid.sprk_workassignment.Send (child, hidden with its parent) | applied now |
| `sprk_workassignment/HomepageGrid/Mscrm.HomepageGrid.sprk_workassignment.Flows.RefreshCommandBar` | sprk_workassignment #3 hide Mscrm.HomepageGrid.sprk_workassignment.Flows.RefreshCommandBar | applied now |
| `sprk_workassignment/HomepageGrid/Mscrm.HomepageGrid.sprk_workassignment.Flows.RefreshCommandBar.Flows` | sprk_workassignment #4 hide Mscrm.HomepageGrid.sprk_workassignment.Flows.RefreshCommandBar.Flows | applied now |
| `sprk_workassignment/HomepageGrid/Mscrm.HomepageGrid.sprk_workassignment.Flows.RefreshCommandBar.ManageFlows` | sprk_workassignment #4 hide Mscrm.HomepageGrid.sprk_workassignment.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_workassignment/HomepageGrid/Mscrm.HomepageGrid.sprk_workassignment.Flows.RefreshCommandBar.RunFlow` | sprk_workassignment #4 hide Mscrm.HomepageGrid.sprk_workassignment.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_workassignment/HomepageGrid/Mscrm.HomepageGrid.sprk_workassignment.Flows.RefreshCommandBar.RunWorkflow` | sprk_workassignment #4 hide Mscrm.HomepageGrid.sprk_workassignment.Flows.RefreshCommandBar.Flows (child, hidden with its parent) | applied now |
| `sprk_workassignment/Form/AccessChecker.OpenDialog.sprk_workassignment.Button` | sprk_workassignment #5 hide AccessChecker.OpenDialog.sprk_workassignment.Button | applied now |
| `sprk_workassignment/Form/Mscrm.Form.sprk_workassignment.AddToQueue` | sprk_workassignment #6 hide Mscrm.Form.sprk_workassignment.AddToQueue | applied now |
| `sprk_workassignment/Form/Mscrm.Form.sprk_workassignment.QueueItemDetail` | sprk_workassignment #7 hide Mscrm.Form.sprk_workassignment.QueueItemDetail | applied now |
| `sprk_workassignment/SubGrid/Mscrm.SubGrid.sprk_workassignment.SendSelected` | sprk_workassignment #8 hide Mscrm.SubGrid.sprk_workassignment.SendSelected | applied now |
| `sprk_workassignment/SubGrid/Mscrm.SubGrid.sprk_workassignment.Charts` | sprk_workassignment #9 hide Mscrm.SubGrid.sprk_workassignment.Charts | applied now |
| `sprk_workassignment/SubGrid/Mscrm.SubGrid.sprk_workassignment.ChangeLayout.LeftRight` | sprk_workassignment #9 hide Mscrm.SubGrid.sprk_workassignment.Charts (child, hidden with its parent) | applied now |
| `sprk_workassignment/SubGrid/Mscrm.SubGrid.sprk_workassignment.Flows.RefreshCommandBar` | sprk_workassignment #10 hide Mscrm.SubGrid.sprk_workassignment.Flows.RefreshCommandBar | applied now |
| `d2:sprk_workassignment/Form/Mscrm.Form.sprk_workassignment.SendSelected` | sprk_workassignment #11 hide Mscrm.Form.sprk_workassignment.SendSelected | applied now |
| `sprk_workassignment/HomepageGrid/sprk.WorkAssignment.NewWizard.Grid.Button` | sprk_workassignment #12 set sprk.WorkAssignment.NewWizard.Grid.Button + move (see the follow-up) | applied (agreement recorded, #3642; 2026-12-05) |
| `sprk_workassignment/Form/sprk.NativeCreate.sprk_workassignment.Form.New` | sprk_workassignment #13 set sprk.NativeCreate.sprk_workassignment.Form.New + move (see the follow-up) | removed 2026-12-04: #3643's generator writes it |
