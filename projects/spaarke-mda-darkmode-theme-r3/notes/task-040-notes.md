# Task 040 notes: Theme switch per table, command-bar standard hook, merge script

Status: implemented and committed on `work/spaarke-mda-darkmode-theme-r3`. Nothing was written to Dataverse or Azure (no `-Apply`, no live read at all). Running `-Apply` is task 041.

rework: none task 040

## What was built

`infrastructure/dataverse/ribbon/ThemeSwitch/`:

- `theme-switch.template.xml`: the one definition (`{table}` placeholder). A "Dark Mode" flyout with Light and Dark at
  `Mscrm.HomepageGrid.{table}.MainTab.Actions.Controls._children` and `Mscrm.Form.{table}.MainTab.Actions.Controls._children`. Reuses the
  existing icons, labels, `sprk_ThemeMenu.js` `Spaarke.Theme.setTheme('light'|'dark')` and the `Spaarke.Theme.isEnabled` enable rule (on
  the command both placements share). No Auto, no SubGrid, no new web resource.
- `theme-switch.tables.json`: 103 tables plus `sourceSolutions: ["SpaarkeMaster"]`.
- `command-bar-standard.json` (empty, valid) + `command-bar-standard.schema.json` + the merge hook in the script. Task 044 writes the content.
  Kinds: `hide` (HideCustomAction for a platform control), `set` (attributes of a control the table's RibbonDiff defines), `remove` (a
  CustomAction the table's RibbonDiff defines). `ownedBy` without `agreement` = skipped and reported (escalation trigger 2 made mechanical).
- `Set-ThemeSwitchRibbon.ps1`: dry run (default), `-Apply`, `-Verify` in the `Set-CreatePrivilegeRibbon.ps1` shape.
- `README.md`, `fixtures/` (+ `fixtures/expected/` golden outputs).
- `tests/scripts/Set-ThemeSwitchRibbon.Tests.ps1`: 74 tests, all pass (Pester 5.7.1).

Removed: `ThemeMenuRibbons/` and `sprk_ThemeMenuRibbon.xml` (`git rm`); the `sprk.ThemeMenu.*` nodes from the five listed RibbonDiff and
customizations files (text-level removal, so no other line changed: 425 deletions, 0 insertions). Stale comments naming the deleted folder fixed in
`AccessRibbons/access-group.template.xml` and `AccessRibbons/README.md`; the Matter RibbonDiff header comment updated;
`infrastructure/dataverse/ribbon/README.md` folder tree and Theme section rewritten.

## The table list and why (decision 8: tables in a Spaarke app's navigation)

103 tables = the 116 `sprk_` tables in the 043 data, minus 14 with no navigation entry in any checked-in Spaarke app sitemap, plus `contact`.
All 103 exist in `src/dataverse/solutions/SpaarkeMaster/Entities` (so each has a fresh-export source). The 14 left out (sub-area only or
no navigation): sprk_accounttype_ref, sprk_analysisworkingversion, sprk_attachmentartifact, sprk_budgetbucket, sprk_communicationattachment,
sprk_countryregion_ref, sprk_deliverytemplate, sprk_eventlog, sprk_externalserviceconfig, sprk_fileversion, sprk_kpiassessment, sprk_memo,
sprk_report, sprk_uploadcontext. The list's `basis` field records this.

**Open for the main session / owner:** `account` and `email` are NOT listed: no navigation entry for them was found in the checked-in
sitemaps. If a Spaarke app does show them, adding each is one line in `theme-switch.tables.json` (the script refuses, importing nothing, when a listed
table is in none of the exports). `sprk_eventtodo` (smart-todo-r3's table) is on the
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
3. **Kinds `hide`, `set`, `remove` only.** The Create-menu `group` kind of the review is left to 044; the script throws "not supported" for
   an unknown kind rather than ignoring it.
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
- Stale references to the deleted folders: `docs/architecture/ui-dialog-shell-architecture.md:148`, `scripts/Export-ThemeRibbon.ps1` (hard-coded default
  `ThemeMenuRibbons` and a main-checkout path), `infrastructure/dataverse/solutions/EventsSitemap/README.md:200`, `docs/data-model/spaarke-components-inventory.json`.
- `ApplicationRibbon/Other/RibbonCustomization.xml` is the task 002 snapshot and still holds `sprk.Global.ThemeMenu.*`; refresh it after 041.
- The dev solution `ThemeMenuRibbons` is stale after 041; remove it only on the owner's go.
- Task 041: run the dry run with `-EnvironmentUrl` first (read-only), then `-Apply` on the owner's go, not concurrently with
  `Set-AccessRibbon.ps1`, `Set-CreatePrivilegeRibbon.ps1`, `scripts/Deploy-SecureChildNewCommands.ps1`.
- `account` and `email` (above).
