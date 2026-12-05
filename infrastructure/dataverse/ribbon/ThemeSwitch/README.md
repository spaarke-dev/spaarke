# Theme switch ribbon (Light / Dark)

One definition of the Light/Dark Theme switch, merged into each listed table's own entity ribbon. Project: spaarke-mda-darkmode-theme-r3 (FR-18).

| File | What it is |
|---|---|
| `theme-switch.template.xml` | The one definition. `{table}` is the table's logical name. Two placements per table: the home grid and the main form, in the Actions group. Light and Dark only. |
| `theme-switch.tables.json` | The tables that get the switch: every table in a Spaarke app's navigation. Adding a table is one line. `sourceSolutions` names the unmanaged solution(s) whose fresh export supplies each table's current ribbon. |
| `command-bar-standard.json` | Per-table command-bar changes, merged in the same pass so each table is imported once (kinds below). Schema: `command-bar-standard.schema.json`. Content is authored from the approved command-bar review. |
| `Set-ThemeSwitchRibbon.ps1` | Dry run (default), `-Apply`, `-Verify`. |
| `fixtures/` | Inputs and expected outputs for `tests/scripts/Set-ThemeSwitchRibbon.Tests.ps1`. |

## Rules

- The switch sits on the HomepageGrid and main Form command bars only. It is never defined for a sub-grid, a wizard, a modal or a side pane.
- It offers Light and Dark. The stored choice is the whole model.
- Both placements carry the `Spaarke.Theme.isEnabled` enable rule (it runs the on-load enforcement and the header logo swap) and call only the existing `sprk_ThemeMenu.js` functions. No new logic lives in ribbon XML (ADR-006).
- Every node the script owns has an id starting `sprk.ThemeSwitch.{table}.`. The merge removes nodes whose id starts `sprk.ThemeMenu.`, `sprk.Global.ThemeMenu.` or `sprk.ThemeSwitch.`, and nothing else; every other command, rule and label of the table is kept as exported.
- An unmanaged ribbon import replaces a table's whole ribbon customisation, so the merge always starts from a fresh export. A stale export is refused (`../Test-RibbonExportCurrent.ps1`), and a merge that would drop a command it does not own throws before anything is imported.
- Never use the generated staging solution (`SpaarkeThemeSwitchRibbons`, or the `-RibbonSolution` name) as a source in `-Solutions` / `sourceSolutions`: it holds only the last run's listed tables, so the script refuses it before it exports. Never import a ribbon through SpaarkeCore. The script throws on it, whether it comes from `-Solutions` / `-ApplicationSolution` / `-RibbonSolution` or from `sourceSolutions` in the table list.
- **Command-bar change kinds.** `hide` (a HideCustomAction for any control id except `sprk.ThemeSwitch.*`: platform `Mscrm.*`, `AccessChecker.*`, or Spaarke `sprk.*`), `unhide` (remove an existing HideCustomAction by its `HideActionId`, e.g. a dead hide; the row also names that hide's `location`, which the merge cross-checks and `-Verify` must find in the ribbon), `set` (relabel / icon / sequence of a control the table's RibbonDiff defines (a `Sequence` aimed at a top-level Button also sets its CustomAction, which is what places it); a clear error when it does not), `move` (change a top-level CustomAction's `Location` to another group's `Controls._children` on the SAME bar and its `Sequence`: `{control, location, sequence}`; `control` is the id of the Button or FlyoutAnchor that is the top-level control of a CustomAction (or the CustomAction's own id); the Sequence goes on the CustomAction and on a named control; refused before any change when the control is not defined in the RibbonDiff, is nested in another flyout or menu, its CustomAction is on another bar than the row's `bar`, or the destination is not a `Controls._children` of the row's bar and table; a CustomAction already at the destination just takes the Sequence, so a second run changes nothing; `-Verify` finds the control in the effective ribbon, checks that its `Controls` parent is the destination group, that its own Sequence (if it has one) is the row's, and that it sits in Sequence order among that group's controls), `group` (a new FlyoutAnchor menu `{id, label, icon, location, sequence}` and the named existing buttons moved into it: their CustomActions are re-targeted into the menu's section and re-sequenced 10, 20, ... in the listed order, and `TemplateAlias` is dropped from them; the menu's CustomAction is placed before the member that is first in the document; refused before any change when a member is nested in another flyout/menu, when its CustomAction is on a different bar than the row's `bar`, or when the menu id or an id derived from it (`.CustomAction`, `.Command`, `.Label`, `.Menu`, `.Section`, `.Controls`) is already in the RibbonDiff), `remove` (a CustomAction the table's RibbonDiff defines). Any other kind fails.
- **Ownership does not depend on the author remembering.** The loader requires `ownedBy` on any `set`, `move`, `remove`, `group` or `unhide` row whose target id does not start `sprk.ThemeSwitch.`, and on any `hide` of a `sprk.*` id; the file is refused without it. A row with `ownedBy` is applied only once `agreement` is a GitHub issue-comment URL (`https://github.com/spaarke-dev/spaarke/issues/<n>#issuecomment-<n>`); anything else (absent, or another kind of link) leaves it SKIPPED and reported. `agreement` is checked for URL SHAPE only: the script does not fetch the comment, so it cannot know the comment exists, who wrote it or what it says, and only issue comments are accepted (a pull-request comment, review or discussion link is skipped). A person reads the comment before its URL goes into the row.
- **A control is never lost silently.** The merge compares control ids (CustomAction, Button, FlyoutAnchor, SplitButton, HideActionId) as well as command ids, and fails on one that is neither a theme node nor deliberately removed or changed by a command-bar row. `-Apply` also records every table's visible control ids in `before.json`, and `-Verify` fails on a recorded control that is gone, or a control visible that was not, unless a row or the theme switch explains it (a lost hide makes a hidden control reappear). The before-list also records each control's ancestor ids, so a `hide` of a Group or Tab explains the buttons below it. `-Verify` checks an `unhide` row's `location` is in the effective ribbon, and a `group` row's menu is on the row's bar, holds every member, and no member is also outside it.

## Run

```powershell
# Dry run: writes nothing; exit 0 = pass. Validates the template, the table list and the command-bar standard,
# and lists checked-in ribbon sources that still hold sprk.ThemeMenu.* nodes.
pwsh ./Set-ThemeSwitchRibbon.ps1

# Dry run plus a read-only look at each listed table's effective ribbon on an environment
pwsh ./Set-ThemeSwitchRibbon.ps1 -EnvironmentUrl https://<org>.crm.dynamics.com

# Apply (live write; the owner gives the go): before-list, fresh exports, checks, merge, scoped import, verify
pwsh ./Set-ThemeSwitchRibbon.ps1 -EnvironmentUrl https://<org>.crm.dynamics.com -Apply

# Verify (read-only; exit 0 = pass). -BeforeList is the before.json that -Apply wrote.
pwsh ./Set-ThemeSwitchRibbon.ps1 -EnvironmentUrl https://<org>.crm.dynamics.com -Verify -BeforeList <WorkDir>/before.json
```

`-Apply` records the live command list and visible control ids of every listed table (and the application ribbon's commands) in `before.json`, and refuses a table whose live ribbon lacks `Mscrm.HomepageGrid.<table>.MainTab.Actions` or `Mscrm.Form.<table>.MainTab.Actions` (the switch would never render). It exports the application ribbon solution and the source solution(s) fresh, builds a ribbon-only package (default solution name `SpaarkeThemeSwitchRibbons`; the staging folder is emptied first, so a reused `-WorkDir` carries nothing over; the first run creates the solution, later runs regenerate it from the table list), runs every check, merges, and runs the export-current check again on the MERGED content (ignoring theme ids and ids a row touched) before it packs. It packs BOTH packages before importing either, then imports each with `scripts/Import-SolutionScoped.ps1` (which publishes only that solution's components); if an import fails the error names the imports that completed and the one not run, and a re-run is idempotent. `-AllowPendingCollateral` is passed through to that script (off by default: it stops and lists someone else's pending changes). It then runs `-Verify` with a bounded retry while the effective ribbon catches up with the publish. The process exit code is explicit: exactly one integer, else 2.

`-Apply` never takes `-LiveRibbonDir` (offline fixtures): the script throws. A dry run with `-EnvironmentUrl` (read-only) reports a table whose live ribbon lacks one of the two Actions groups and exits 1.

`-Verify` fails on a per-entity `sprk.ThemeMenu.*` node, a switch on a sub-grid bar, two switches on one bar, a missing switch on the home grid or form bar of a listed table, a switch whose command or enable rule is not wired, a command-bar standard gap, a theme node left in the application ribbon, and, with `-BeforeList`, any command that was there before the import and is gone and (with a before-list that records controls) any control lost or newly visible that no row or theme change explains. An older before-list (an array of command ids per table) still works; it skips the control comparison.

## Never run it at the same time as

`Set-AccessRibbon.ps1`, `Set-CreatePrivilegeRibbon.ps1` or `scripts/Deploy-SecureChildNewCommands.ps1`. Each one exports, merges and re-imports the whole ribbon of a table, so two interleaved runs lose one run's change. Unified-access-control-r2 sequences entity-ribbon changes.

## The authored command-bar standard (task 044)

`command-bar-standard.json` holds the owner-approved command bars for the 32 customized tables, written from `projects/spaarke-mda-darkmode-theme-r3/notes/ribbon-review/command-bars.json` (the whole review page was approved) and `notes/decisions.md#ribbon-review-answers`. Source only: nothing here has been imported. The import is task 041, and `-Apply` is the owner's go.

- **Row codes.** `row` is `<table>/<bar>/<control id>`, the review's own key. A hidden parent covers its children, so the child codes are joined onto the parent's `row` with ` + `. A `d<n>:` prefix marks a row that comes from owner decision n and has no review row (`d2` Email a Link on every form, `d4` the Create To Do icon, `d6` Playbook Library on the Project and Event forms). The mapping from every review row to its entry is in `projects/spaarke-mda-darkmode-theme-r3/notes/task-044-notes.md`.
- **Applied now: the 338 hides.** They are platform buttons, so no owner has to agree.
- **Held for an owner: 19 rows** (set, move, group and remove on other projects' buttons). Each carries `ownedBy` and no `agreement`, so the dry run lists it as SKIPPED. Add the `agreement` issue-comment URL once the owner of the button agrees, and the next run applies it. Owners: the wizard ribbon family (#3642, 15 rows), the Matter Create menu (#3642 and smart-todo #3641, 1 row), the Create To Do icon (#3641, 1 row), the Document grid New button (#3644, 2 rows: relabel+icon and move). The native-create New buttons (#3643) are not in this standard: field-mapping-server-write-path-r1's ribbon generator emits their label, icon and placement itself (form New in `MainTab.Save`, list New in `MainTab.Management`), so this script never writes them. Each New button has two rows (relabel+icon, and move) with the same owner; each row carries its own `agreement` entry, and the same comment URL can be used for both.
- **Web resources that must exist before the import.** The five new Fluent icons (Fluent System Icons, 20 px Regular, MIT) are command icons placed per ADR-025 under `src/dataverse/solutions/SpaarkeMaster/WebResources/sprk_/icons/cmd/`: `calendar-add.svg`, `folder-add.svg`, `document-search.svg`, `text-description.svg` and `arrow-upload.svg`, each with a `.data.xml` beside it (the shape of `add.svg.data.xml`) and a type-61 root component in `Other/Solution.xml`. The solution has to be imported (or the web resources deployed) to the environment before a row that names them applies. The `spaarke-icons` manifest (ADR-025) is in another repository and is not updated here. The Add icon `sprk_/icons/cmd/add.svg` and the Create To Do icon `sprk_/icons/apps/microsoft-to-do.svg` already exist under `src/dataverse/solutions/SpaarkeMaster/WebResources/`.
- **Tables added to the list.** `sprk_kpiassessment` and `sprk_memo` are in `theme-switch.tables.json` because the loader refuses a standard that names a table outside it. Both appear in a Spaarke app, and both carry review rows. Remove them from the list and the standard together to undo.
- **A table subset needs a matching standard.** The loader refuses a standard that names a table outside the `-TablesPath` list, so a one-table run passes `-StandardPath` with a filtered standard (the tests use `fixtures/command-bar/empty.json`).
- **New is placed first by `move` rows** (14 rows, one beside each New button's relabel+icon row): on a list view into the `MainTab.Management` group at Sequence 5 (the group that comes first on the bar; the platform New is at 10; the Matter grid button already sits there at 5), on a form into the `MainTab.Save` group at Sequence 11 (right after Save at 10, before the next control at 15 or more). The per-table choice and the evidence are in `projects/spaarke-mda-darkmode-theme-r3/notes/task-044-notes.md`. The decision-10 hides are all kept (owner, 2026-12-04), so no unhide row exists.

## Add a table

1. Add its logical name (lower case) to `theme-switch.tables.json`, in sorted order.
2. Run the dry run, then `-Apply` when the owner gives the go.

## Tests

```powershell
Import-Module Pester -RequiredVersion 5.7.1   # the tests fail under Pester 6
Invoke-Pester tests/scripts/Set-ThemeSwitchRibbon.Tests.ps1
```

No network and no Dataverse call: the merge and verify functions run over `fixtures/`, every outside call is mocked, and the parameter guards, `-Verify` and the dry run run as child processes over offline live-ribbon fixtures (`-LiveRibbonDir`).
