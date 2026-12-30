# Task 040 notes: Theme switch per table, command-bar standard hook, merge script

Status: implemented and committed on `work/spaarke-mda-darkmode-theme-r3`. Nothing was written to Dataverse or Azure (no `-Apply`, no live read at all). Running `-Apply` is task 041.

rework: none task 040

## What was built

`infrastructure/dataverse/ribbon/ThemeSwitch/`:

- `theme-switch.template.xml`: the one definition (`{table}` placeholder). A "Dark Mode" flyout with Light and Dark at
  `Mscrm.HomepageGrid.{table}.MainTab.Actions.Controls._children` and `Mscrm.Form.{table}.MainTab.Actions.Controls._children`. Reuses the
  existing icons, labels, `sprk_ThemeMenu.js` `Spaarke.Theme.setTheme('light'|'dark')` and the `Spaarke.Theme.isEnabled` enable rule (on
  the command both placements share). No Auto, no SubGrid, no new web resource.
- `theme-switch.tables.json`: 105 tables (the 103 below plus `account` and `email`, added after the review page showed them in a Spaarke app) plus `sourceSolutions: ["SpaarkeMaster"]`.
- `command-bar-standard.json` (empty, valid) + `command-bar-standard.schema.json` + the merge hook in the script. Task 044 writes the content.
  Kinds (after the review fixes below): `hide`, `unhide`, `set`, `group`, `remove`. Ownership is enforced by the loader, and a row waits
  until its agreement is a GitHub issue-comment URL (escalation trigger 2 made mechanical).
- `Set-ThemeSwitchRibbon.ps1`: dry run (default), `-Apply`, `-Verify` in the `Set-CreatePrivilegeRibbon.ps1` shape.
- `README.md`, `fixtures/` (+ `fixtures/expected/` golden outputs).
- `tests/scripts/Set-ThemeSwitchRibbon.Tests.ps1`: 74 tests at the first commit; 150 after the review fixes below, all pass (Pester 5.7.1).

Removed: `ThemeMenuRibbons/` and `sprk_ThemeMenuRibbon.xml` (`git rm`); the `sprk.ThemeMenu.*` nodes from the five listed RibbonDiff and
customizations files (text-level removal, so no other line changed: 425 deletions, 0 insertions). Stale comments naming the deleted folder fixed in
`AccessRibbons/access-group.template.xml` and `AccessRibbons/README.md`; the Matter RibbonDiff header comment updated;
`infrastructure/dataverse/ribbon/README.md` folder tree and Theme section rewritten.

## The table list and why (decision 8: tables in a Spaarke app's navigation)

103 tables = the 116 `sprk_` tables in the 043 data, minus 14 with no navigation entry in any checked-in Spaarke app sitemap, plus `contact`;
the list is now 105 with `account` and `email` (added by the main session). All of them exist in `src/dataverse/solutions/SpaarkeMaster/Entities` (so each has a fresh-export source). The 14 left out (sub-area only or
no navigation): sprk_accounttype_ref, sprk_analysisworkingversion, sprk_attachmentartifact, sprk_budgetbucket, sprk_communicationattachment,
sprk_countryregion_ref, sprk_deliverytemplate, sprk_eventlog, sprk_externalserviceconfig, sprk_fileversion, sprk_kpiassessment, sprk_memo,
sprk_report, sprk_uploadcontext. The list's `basis` field records this.

`account` and `email` were first left out (no navigation entry in the checked-in sitemaps); the review page showed them in a Spaarke app, so
they are listed (commit c32c646989). Adding a table is one line (the script refuses, importing nothing, when a listed table is in none of the
exports). `sprk_eventtodo` (smart-todo-r3's table) is on the
list; its per-entity copy carried the wrong `sprk_eventtype` name. Report only; do not delete anything there.

## Deviations from the plan, and decisions the main session should know

1. **Generated ribbon-only package.** The POML says "fresh export of each listed table's ribbon solution". Tables' ribbons live in one
   solution (SpaarkeMaster), and re-importing all of it would touch everything. `-Apply` therefore exports SpaarkeMaster fresh (read
   only), copies each listed table's exported RibbonDiff into a generated ribbon-only package (entity shells with `behavior="2"`, publisher
   block from the fresh export), merges, and imports that with `Import-SolutionScoped.ps1`. **The first `-Apply` creates the dev
   solution `SpaarkeThemeSwitchRibbons`** (name is `-RibbonSolution`); later runs regenerate it. Task 041 / the owner should know that
   one new unmanaged solution appears on dev. Offline check done: `pac solution pack` accepts a package generated this way from all 103 real
   SpaarkeMaster entity folders (56 KB zip), and the merge ran clean over all 103 real exports.
2. The package approach means a table's ribbon stays also in SpaarkeMaster (layered); the merge result is what the effective ribbon shows.
   Task 041's re-export of SpaarkeMaster removes the 11 per-entity copies there; until then the 11 SpaarkeMaster RibbonDiff files still hold
   `sprk.ThemeMenu.*` (the dry run lists them as pending 041, never as a failure). Per the POML they were not hand-edited.
3. **Kinds.** First commit: `hide`, `set`, `remove`. The review fixes below add `unhide` and `group` so that every approved change kind of task 044 can
   be written as JSON; an unknown kind still throws "not supported".
4. **`-LiveRibbonDir`** (offline fixtures for `-Verify` and the dry run) is an addition so the tests run without a network.
5. Source strip: text-level, not a DOM rewrite (a DOM rewrite reformatted attributes and collapsed one file onto one line).
6. Defects found by the tests and fixed in the script before commit: `@(<empty List>)` throws "Argument types do not match" under
   PowerShell (would have crashed `-Apply` at the package step); `-notmatch` made the lower-case table-name check case-insensitive;
   `-Solutions A,B` passed through `pwsh -File` arrives as one string, so the SpaarkeCore guard now splits on commas.

## Task acceptance, mapped

| Criterion | Where proved |
|---|---|
| Two locations, Light/Dark only, no SubGrid/placeholder/Auto | `the Theme switch definition` tests (plus 5 negative controls on a mutated template) |
| Theme nodes gone, unrelated nodes unchanged; idempotent | `merging the switch into a table export` |
| ApplicationRibbon: global action gone, no ThemeSwitch node added; SidePaneManager and SprkChat unchanged | `merging the application ribbon` |
| Table with no customisation gets the switch only | same Describe, golden file |
| Stale export: `-Apply` refuses and imports nothing; `-Verify` with before-list names the lost command | `-Apply` Describe (stale table export, stale application export, missing table) and `-Verify as a command` |
| `-Verify` negatives: per-entity row, SubGrid, two switches, missing switch | `-Verify checks` and `-Verify as a command` |
| `-Apply` without URL, `-Apply -Verify`, SpaarkeCore | `parameter guards` (child processes) |
| Default invocation exits 0, writes nothing | `the default invocation` (also asserts `git status` is unchanged) |
| `git grep -lF "sprk.ThemeMenu."` | only the 11 SpaarkeMaster exports (pending 041), the ThemeSwitch folder, tests/projects, and `.claude/skills/ribbon-edit/SKILL.md` (below) |

The acceptance grep is read literally (`-F`): the regex form also matches `sprk_ThemeMenu.js` web resource references.

## Tests I did not write, and why (ADR-038: contract plus named edge cases)

- Dry-run failure on a stale source: needs a modified checked-in file; the dry-run source scan is one `git grep` and its pass case is asserted.
- Real `pac` / `Import-SolutionScoped.ps1` / `Test-RibbonExportCurrent.ps1`: reused as-is, mocked at the seams (`Invoke-Pac`, `Invoke-ScopedImport`,
  `Invoke-ExportCurrentCheck`); verified once by hand that `pac solution pack` accepts a generated package.

## Left for the main session

- `.claude/` edit (sub-agent boundary): `.claude/skills/ribbon-edit/SKILL.md` lines 71 and 238 use `sprk.ThemeMenu.*` as naming examples; update to point
  at `ThemeSwitch/` (or change the example id).
- Stale references to the deleted folders: fixed in the review pass (see fix 7 below); only `docs/data-model/spaarke-components-inventory.json` is left, on purpose.
- `ApplicationRibbon/Other/RibbonCustomization.xml` is the task 002 snapshot and still holds `sprk.Global.ThemeMenu.*`; refresh it after 041.
- The dev solution `ThemeMenuRibbons` is stale after 041; remove it only on the owner's go.
- Task 041: run the dry run with `-EnvironmentUrl` first (read-only), then `-Apply` on the owner's go, not concurrently with
  `Set-AccessRibbon.ps1`, `Set-CreatePrivilegeRibbon.ps1`, `scripts/Deploy-SecureChildNewCommands.ps1`.
- `account` and `email` (above).

## Review fixes (second commit on task 040)

Item numbers are the review findings. Tests are in `tests/scripts/Set-ThemeSwitchRibbon.Tests.ps1` (150 pass under Pester 5.7.1; the same file run
against the first-commit script and schema fails 69 of 150, the rest being unchanged behaviour). Each guard also has a "must-not-fire" case.

| # | Change | Test (must-fire / must-not-fire) |
|---|---|---|
| 1 | `Invoke-Pac`, `Export-UnpackedSolution`, the pack call and `Invoke-ScopedImport` send native/child output to the host (`\| Out-Host`); `Invoke-ThemeSwitchApply` returns exactly one integer; `Resolve-ExitCode` turns anything but one integer into exit 2 (an array used to exit 0); `Select-Object -Last 1` masking removed | `pac output never becomes a function's return value` (fake pac script, noisy `Invoke-Pac` mock, `Resolve-ExitCode` cases); `-Apply` Describe no longer mocks `Export-UnpackedSolution`: `Invoke-Pac` mock prints and does export/unpack/pack; asserts `@(Invoke-Apply).Count -eq 1` and a verify failure gives exit 1. Mutation: dropping the `Out-Host`s fails 22 tests |
| 2 | `-Apply` with `-LiveRibbonDir` throws (main, and again inside `Invoke-ThemeSwitchApply`) | child-process guard test; `-Verify` and the dry run still accept the parameter |
| 3 | Kinds `hide` (any id but `sprk.ThemeSwitch.*`: `Mscrm.*`, `AccessChecker.*`, `sprk.*`), `unhide` (remove a HideCustomAction by `HideActionId`), `set` (relabel/icon/sequence; clear error when the control is not in the RibbonDiff), `group` (new FlyoutAnchor menu + members moved into its section, re-sequenced), `remove`; schema and loader updated; -Verify checks `group` (members inside the menu) | `command-bar change kinds`: one fixture (`fixtures/command-bar/<kind>.json` + `ribbondiff-matter-form.xml`) and test per kind, each asserting the change and that every other node is unchanged, plus idempotence |
| 4 | Loader (`Assert-CommandBarRow`) requires `ownedBy` on `set`/`remove`/`group`/`unhide` of anything but `sprk.ThemeSwitch.*` and on `hide` of `sprk.*`; a hide of a Theme switch control is refused; ids must be plain ribbon ids; `agreement` must match `^https://github.com/spaarke-dev/spaarke/issues/\d+#issuecomment-\d+$` or the row is SKIPPED with the reason | `command-bar ownership`: five missing-owner rows throw naming `ownedBy`; three rows that need no owner load; seven agreement values (valid applies; absent, example.invalid, other org, issue without comment, PR comment, free text skip); dry run lists the malformed agreement as SKIPPED |
| 5 | Merge guard also compares control ids (CustomAction, Button, FlyoutAnchor, SplitButton, HideActionId) and throws on a loss no row explains (`Touched`); `before.json` records each table's visible control ids (id -> parent) and the merge's touched ids; `-Verify` fails on a lost or newly visible control that no row or theme change explains (hide/remove explain descendants via the recorded parents; unhide via the live structure); the export-current check runs again on the merged staging content, ignoring theme ids and touched ids, and the application ribbon is re-checked the same way, immediately before pack. CustomAction and HideCustomAction ids are not in the effective ribbon, so they are guarded in the merge, not in before.json | `the merge guard` (mocked silent loss throws; remove-row and theme-only merges do not), `-Verify compares control ids too` (12 cases incl. lost hide, hide/remove/unhide/group explanations, old before-list shape), child-process before.json with controls, `-Apply` merged-check tests (unexplained line refuses and nothing is packed; theme/touched lines are ignored; application ribbon late command refuses, dropped theme commands do not) |
| 6 | Both packages are packed before either is imported; an import failure names the imports completed and not run; `-AllowPendingCollateral` is a script parameter passed to `scripts/Import-SolutionScoped.ps1` (script not changed; default off) | `packs BOTH packages before it imports either`, pack failure imports nothing, two failure-message cases, `passes -AllowPendingCollateral ... only when asked` (apply) and `Invoke-ScopedImport hands -AllowPendingCollateral` (stub of the real script, real wrapper) |
| 7 | Docs: `docs/architecture/ui-dialog-shell-architecture.md` (Adding the Theme switch to a New Entity), `infrastructure/dataverse/solutions/EventsSitemap/README.md`, `scripts/Export-ThemeRibbon.ps1` header, ThemeSwitch `README.md`, this file. `scripts/Export-ThemeRibbon.ps1` is NOT only for the deleted folder: it is a generic read-only exporter by solution name, so it stays; its default `-SolutionName` is still the old dev solution `ThemeMenuRibbons` (stale after 041; the owner/main session may point it at `SpaarkeThemeSwitchRibbons` or drop the default). `docs/data-model/spaarke-components-inventory.json` is a generated snapshot of the dev environment (2026-10-14) whose only mention is the `ThemeMenuRibbons` solution and its `InSolutions` lists, not a repo path; the solution still exists on dev until the owner removes it, so it is accurate and was left; regenerate it after 041 | n/a (text) |
| 8 | Test for a table with no customisation now also applies a hide row | `a table with no customisation also gets a command-bar fix (a hide row)` |
| 9 | `RootComponent schemaName` is the lower-case logical name | `builds a ribbon-only package ... lower-case RootComponent names` (mutation fails it) |
| 10 | `Get-MissingActionGroups`; the live dry run reports and fails (exit 1) a table without `Mscrm.HomepageGrid.<t>.MainTab.Actions` or `Mscrm.Form.<t>.MainTab.Actions`; the -Apply preflight throws before any export | dry run child process with `-LiveRibbonDir` fixtures (grid and form each); `-Apply` refusal test (no pac call, no import) |
| 11 | `New-RibbonPackage` empties the staging folder first (only a `*.unpacked` folder) | `empties the staging folder first` (apply with a stale table and file), `refuses to empty a folder that is not ... staging` |
| 12 | `Assert-NoSpaarkeCore` runs again after `sourceSolutions` is read from the table list | child process: `-Apply` and the dry run both refuse a table list naming SpaarkeCore; a list without it passes |

Not verified live (no Dataverse call was made): that a CustomAction `Location="<menuId>.Controls._children"` targets the new menu section on a real
ribbon. It is the documented convention (the Controls element's Id plus `._children`), and the menu CustomAction is placed before its members in the file,
but task 041's first run should confirm it on one table.
## Second fix round (third commit on task 040)

Tests: `tests/scripts/Set-ThemeSwitchRibbon.Tests.ps1`, 187 pass under Pester 5.7.1 (was 150). The same file run against the previous script and
schema fails 43 of 187 (new behaviour; a few of those fail only because they call the new `Get-LiveAncestors` / the `ancestors` parameter). Dry run exit 0.

| # | Change | Test |
|---|---|---|
| A | `Invoke-GroupChange` inserts the menu CustomAction before the member that is first IN THE DOCUMENT (it used the first LISTED member, so a reverse-listed member's CustomAction, location `<menu>.Controls._children`, came before the menu's) | members listed in reverse document order: the menu CustomAction precedes all five members; listed order still gives the sequences |
| B | `before.json` also records `ancestors` (control id -> every ancestor id, nearest first, Groups and Tabs included); `Get-ExplainedControlIds` explains the controls under a hidden (or removed) container through them (`Get-LiveAncestors`, `Get-ControlsUnder`). A before-list written before this change has no `ancestors`; a container hide then still reports its buttons as lost (re-record with `-Apply`) | hidden group with two buttons verifies clean; the same buttons lost without a hide row fail, each named; a hide of another group excuses nothing; JSON round trip; `-Apply` writes `ancestors` |
| C | `group` refuses before any change: a member nested in another flyout/menu (not the top-level control of its CustomAction), a member whose CustomAction is on another bar than the row's `bar` (a member already at `<menu>.Controls._children` is this change's earlier output and is exempt, so the merge stays idempotent), a `menu.id` or derived id (`.CustomAction`, `.Command`, `.Label`, `.Menu`, `.Section`, `.Controls`) that is already in the RibbonDiff (this change's own earlier output, recognised by the FlyoutAnchor with the menu id inside its CustomAction, is replaced, not a collision). `-Verify` of a group now also fails when the menu is on another bar than the row's, and when a member is also still outside the menu (it already failed a member not inside the menu) | one must-fire per guard naming row and member (document asserted unchanged), must-not-fire for a member on the menu's own bar and for a second run; two verify cases |
| D | `set` `Sequence` on a top-level Button of a CustomAction also sets that CustomAction (the placement); the Button keeps it too; a nested button (inside a flyout's menu) changes only itself; a CustomAction id still works. Expected output `fixtures/expected/sprk_matter.merged.xml` changed in exactly that one attribute (`sprk.matter.wizard.CustomAction` Sequence 30 -> 5) | three cases |
| E | `unhide` rows now carry `location` (required by schema and loader): the merge refuses a HideCustomAction that hides something else, `-Verify` fails unless that id is in the effective ribbon, and the "explained" control set uses it (no `sprk.<loc>.Hide` naming convention anywhere) | must-fire (control absent), must-not-fire (present, with a non-conventional HideActionId), convention-trap, missing location, container uncovered |
| F | An import whose error carries the `-PublishOnly` resume command (Import-SolutionScoped.ps1 prints it only after the import, in its publish step) is reported as imported, publish pending, with that resume; anything else stays "Not imported". Limit: this reads the message, there is no structured signal; a publish-plan failure after the import that names no resume would read as "Not imported" | publish-step failure on either package; a pre-import failure |
| G | `Assert-NotStagingSolution`: `-Solutions` or `sourceSolutions` naming the generated staging solution (the `-RibbonSolution` name or `SpaarkeThemeSwitchRibbons`) throws before the token, export or import (also in the dry run and `-Verify`) | function-level (four spellings, no token/pac/import call) and child process (-Solutions and the table list, -Apply and dry run) |
| H | Schema description and README: `agreement` is checked for URL shape only (not fetched) and only issue comments are accepted | n/a (text) |

Not verified live (no Dataverse call): that the effective ribbon keeps the control ancestry the `ancestors` list assumes (Group > Controls > control ids), that a
`Sequence` on the Button of a moved CustomAction is what `-Verify` finds on the effective ribbon's Button, and the group order in a menu; task 041's first run should confirm.
