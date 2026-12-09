# Spike B: template-location ribbon on one test table (task 004)

Status: done 2026-12-04. Imported (GO 1), checked three times, reverted (GO 2) and verified. **Verdict: FAIL** (template locations not usable for FR-18), section 8.
Date: 2026-12-03. Environment: dev (`spaarkedev1`). Rigor STANDARD.

Question: does one Application Ribbon command at the template locations
`Mscrm.HomepageGrid.{!EntityLogicalName}.MainTab.Actions.Controls._children` and
`Mscrm.Form.{!EntityLogicalName}.MainTab.Actions.Controls._children`, limited to one table by an EntityRule, render on that
table's views and main form and stay off its subgrids and every other table? The answer decides whether task 040 (FR-18)
can use one definition for every table.

## 1. Test table: `sprk_budget` (owner choice, 2026-12-03)

Read-only checks on dev (Web API GET only):

| Check | Result |
|---|---|
| (a) public view | Pass. Four public views: Active Budgets (default), Inactive Budgets, All Budgets, All Budgets subgrid. |
| (b) main form | Pass. Two active main forms: "Budget main form" and "Information". |
| (c) subgrid of `sprk_budget` on another table's main form | Pass. Two hosts: **Matter main form** (`sprk_matter`, control `subgrid_budgets`, tab BILLING, relationship `sprk_Matter_Budget_1n`) and **Project main form** (`sprk_project`, control `Subgrid_budgets`, tab BILLING, relationship `sprk_sprk_project_sprk_budget_sprk_project`). Use the Matter form for the render check. |
| (d) no per-entity `sprk.ThemeMenu*` custom action | Pass. `RetrieveEntityRibbon` for `sprk_budget`, locations HomepageGrid, Form and SubGrid: zero matches for `ThemeMenu` and `Spaarke.Theme`, no `sprk.SpikeB`. (`sprk_budget` is not one of the 11 tables with a per-entity copy.) |

Other facts for the render checks:

- The template locations exist in the base application ribbon on dev: `RetrieveApplicationRibbon` contains
  `Mscrm.HomepageGrid.{!EntityLogicalName}.MainTab.Actions.Controls` once and
  `Mscrm.Form.{!EntityLogicalName}.MainTab.Actions.Controls` once.
- `sprk_budget`'s SubGrid ribbon already carries an unrelated per-entity custom action (`sprk.SecureChild.sprk_budget.SubGrid.New`).
  It is not a theme control. Ignore it when judging the subgrid command bar.
- Host forms Matter and Project have their own per-entity Theme menu on the host's own command bar. When checking the
  `sprk_budget` subgrid, look at the subgrid's command bar, not the host form's.
- Suggested "other table" for the negative check: `sprk_budgetbucket` (no per-entity copy; the same area), plus `sprk_matter`.

## 2. Spike fragment

`notes/spikes/spike-b/spikeb-customaction.xml`. All ids start with `sprk.SpikeB.`:

- Two CustomActions, one per template location, Sequence 905, each a Button labelled "Theme (spike B)" bound to
  `sprk.SpikeB.ThemeMenu.Command`. No SubGrid location.
- `sprk.SpikeB.ThemeMenu.Command`: Action `Spaarke.Theme.setTheme("dark")` from `$webresource:sprk_ThemeMenu.js`;
  EnableRule `sprk.SpikeB.ThemeMenu.EnableRule` (`Spaarke.Theme.isEnabled`, the same function the global rule uses);
  DisplayRule `sprk.SpikeB.ThemeMenu.DisplayRule` = `EntityRule EntityName="sprk_budget" Default="false"`.
- Calls only existing `Spaarke.Theme` functions (ADR-006). No new script. Clicking it sets the clicker's own stored theme to
  dark and reloads the shell (expected).

## 3. Fresh export and drift (read-only)

`pwsh scripts/Export-ThemeRibbon.ps1 -SolutionName ApplicationRibbon -DataverseUrl <dev> -OutputDir notes/spikes/spike-b/pre-import`
(one `ExportSolution` call, Managed=false; no import, no publish). Unpacked with `pac solution unpack` and compared with
`infrastructure/dataverse/ribbon/ApplicationRibbon/` (task 002 copy, taken 2026-11-29).

| File | Result |
|---|---|
| `Other/RibbonCustomization.xml` (the application RibbonDiffXml) | **Identical** (same SHA-256). The three global actions, command definitions, rules and labels are unchanged since task 002. |
| `Other/Customizations.xml` | One attribute: `CRMServerServiceabilityVersion` 9.2.26113.00135 -> .00144 (server build number only). |
| `Other/Solution.xml` | Publisher block differs: option value prefix 10000 -> 65949, publisher description "Spaarke Publisher" -> "Spaarke Solutions Publisher", and one extra address entry. Same server build number change. |

Explained: the solution row itself is unchanged (version 1.3.0.1, last modified 2026-08-14), but the `Spaarke` publisher row on dev
was modified on 2026-12-02 (option value prefix now 65949, the same value as publisher `PowerAppsToolsPublisher_sprk`). That is a
publisher change outside the ribbon, not ribbon drift. Consequence: the merge must start from the FRESH export, not from the repo
copy, so the import does not push the old publisher block (10000) back. The repo copy of `Solution.xml` is now stale in its
publisher block; it is not changed here (nothing under `infrastructure/` changes in this task).

## 4. Merge and dry run

`notes/spikes/spike-b/merge-spikeb.ps1` inserts the fragment into the fresh export's `customizations.xml` by text insertion (all
other bytes unchanged), packs `ApplicationRibbon_spikeb.zip` and writes `dryrun-diff.txt`. Local only; no Dataverse call.

- Zip entries: `solution.xml` and `[Content_Types].xml` byte-identical to the fresh export; only `customizations.xml` changed.
  Solution version left at 1.3.0.1 (an unmanaged import with `--force-overwrite` does not need a bump).
- Elements added (the only five top-level additions):
  `CustomAction sprk.SpikeB.ThemeMenu.Grid.CustomAction`, `CustomAction sprk.SpikeB.ThemeMenu.Form.CustomAction`,
  `CommandDefinition sprk.SpikeB.ThemeMenu.Command`, `DisplayRule sprk.SpikeB.ThemeMenu.DisplayRule`,
  `EnableRule sprk.SpikeB.ThemeMenu.EnableRule`.
- Proof: removing every element whose Id starts with `sprk.SpikeB.` from the merged tree gives a tree equal to the fresh tree
  (script prints `OnlySpikeBElementsAdded: true`). The only non-additive line in the text diff is the empty
  `<DisplayRules />` under `RuleDefinitions` becoming a container for the one new `DisplayRule`.
- `sprk.Global.SidePaneManager.CustomAction`, `sprk.Global.SprkChat.OpenButton.CustomAction` (DI-002 / #3393) and the Theme
  global flyout are untouched; none appears in the diff.
- Size: 3,183 bytes.

## 5. Tooling blockers found before the import (not fixed here; scripts/ is outside this task)

`scripts/Import-SolutionScoped.ps1` cannot import the ApplicationRibbon solution as it stands (nothing in it has handled an
application ribbon zip yet). Two gaps in `scripts/lib/Publish-SolutionComponents.ps1`, both checked read-only:

1. **Pre-flight refuses the zip** ("customizations.xml/RibbonDiffXml cannot be published by the scoped procedure ... Nothing was
   imported"). `$script:ZipElementTypes` (line 330) has no `RibbonDiffXml` entry. Safe failure: it happens before the import.
2. **Plan lookup fails after the import.** The `'ribbon'` lookup (line 493) does `GET ribboncustomizations(<id>)`, and Dataverse
   answers 0x80040800 ("The 'Retrieve' method does not support entities of type 'ribboncustomization'"). The ApplicationRibbon
   solution's two type-50 components both hit it. So `-PlanOnly` fails today, and a real run would import and then throw at the
   publish step, leaving the import unpublished. Querying with `GET ribboncustomizations?$select=entity&$filter=ribboncustomizationid eq <id>`
   works and returns `entity: null`, which the plan code already reads as "application ribbon".

With both gaps patched in memory only (map `RibbonDiffXml` to 50; use the filter query), pre-flight passes against the merged
zip and the plan is `<importexportxml><ribbons><ribbon /></ribbons></importexportxml>` (application ribbon only; no entities, no web
resources). The application ribbon has no read-back surface in the script; verify by `RetrieveEntityRibbon` (task step 6).

Needed before GO 1: either fix those two lines in the library (with a test), or run `pac solution import --force-overwrite` and then
POST that ParameterXml to `PublishXml` by hand. Owner chose "Fix script first": PR #3597 (merged 2026-12-03, fa250d3354; merged
into this branch before GO 1).

## 6. Render results

Before GO 1 (2026-12-04 00:4xZ, read-only): a new export of the dev ApplicationRibbon was byte-identical to `pre-import/`
(`customizations.xml`, `solution.xml`, `[Content_Types].xml`, same SHA-256), so the spike zip was not rebuilt and `pre-import/` is
still the revert copy. The `-PlanOnly` run gave `<ribbons><ribbon /></ribbons>` only. uac-r2 confirmed no other ribbon import was
running or queued.

Server side after GO 1 (all read-only):
- `RetrieveApplicationRibbon`: all five `sprk.SpikeB.*` ids present.
- `RetrieveEntityRibbon('sprk_budget')`: 8 of 8 samples carry both buttons, the command, the display rule and the enable rule; 12 of
  12 earlier HomepageGrid/Form samples carry button and command. Both buttons sit as the only control in
  `Mscrm.HomepageGrid.sprk_budget.MainTab.Actions` and `Mscrm.Form.sprk_budget.MainTab.Actions` (the template location expands).
- `sprk_matter`'s entity ribbon also carries the definition (expected: `{!EntityLogicalName}` expands for every table; the
  `EntityRule sprk_budget` display rule is what hides it elsewhere, and only the client shows that).

Client side, first check (2026-12-04 ~00:52Z–01:00Z, 1366x900, two full navigations, `ribbondebug=true`): **not rendered yet.** The
button is on neither the grid bar, the form bar nor their overflow menus. The Command checker for `HomePageGrid : sprk_budget` lists
no `MainTab.Actions` group at all: the app drops a button whose command its own ribbon feed (`GetClientMetadata`, separate from
`RetrieveEntityRibbon`) cannot resolve, and the then-empty group with it. This matches the known per-server command cache lag
(2026-11-30, converged about 5 h after the import). Not re-imported (a re-import restarts the wait). Re-check later; no conclusion
on render until the client feed has the command.

Second check (2026-12-04 02:01Z–02:04Z, 1 h 13 min after GO 1, read-only): **still not rendered** on the grid bar or its overflow.
The app's own ribbon feed, fetched twice from the page (`GetClientMetadata`, MetadataType `ribbon`, AppId Matter Management,
119 MB, `cache-control: no-store`), has **0** `SpikeB` matches (any case). That feed does carry per-table theme menus (1,172
`ThemeMenu` matches, e.g. `sprk.ThemeMenu.WorkAssignment.EnableRule`), so the search works. It also carries no
`sprk.Global.ThemeMenu` element, but that is not a comparison: task 002 found the global actions' location
(`Mscrm.GlobalTab.ApplicationCommon`) does not exist in the base ribbon, so they never render. Reading: the app feed has not picked
up the import at all yet (whole elements missing, not only the command), consistent with the lag. If it still has 0 matches after
about 5–6 h while `RetrieveEntityRibbon` stays 8/8, that is the spike's negative finding (the app feed does not take
application-ribbon template-location actions) rather than lag.

Third check (2026-12-04 04:17Z, 3.5 h after GO 1, after the owner ran Publish All; read-only): **still not rendered** (owner checked
the Budget list and the Budget subgrid; the spike defines no subgrid button, only list and form). The app feed is byte-identical to
02:02Z (119,325,552 bytes) and still has 0 `SpikeB` matches. In that feed:
- Budget list (HomepageGrid) groups: Management, ModernClient, QuickPowerBI, Collaborate, Workflow, ExportData. **No Actions
  group**: the app drops empty groups (118 other tables' HomepageGrid Actions groups are present), and the spike button was the
  only control in it, so a grid button at `...MainTab.Actions` has nowhere to go even if the app took it.
- Budget form groups include `Mscrm.Form.sprk_budget.MainTab.Actions`, yet the form button is absent too.
So the app's ribbon does not take the application-ribbon template-location actions at all, while `RetrieveEntityRibbon` shows them.
Publish All did not change it. Recommendation: record spike B as FAIL for the template route; task 040 uses per-table definitions
(the route the 11 existing per-table theme menus already prove), placed in the same groups those use (`Mscrm.HomepageGrid.<table>.MainTab.Actions`, `Mscrm.Form.<table>.MainTab.Actions`; correction 2026-12-04: the app keeps the Actions group whenever a per-table button is in it, it was empty for the spike only because nothing from the spike reached the app).

| Surface | Spike command rendered? |
|---|---|
| `sprk_budget` HomepageGrid (view) | **No** (3 checks to 3.5 h, after Publish All); server definition complete, app feed has none of it |
| `sprk_budget` main form | **No** (same); the app keeps a Form Actions group, the button is still absent |
| Subgrid of `sprk_budget` (Matter main form, BILLING tab) | Absent (owner checked; the spike defines no subgrid action) |
| Another table's view and main form (`sprk_budgetbucket`) | Not checked: nothing rendered on the test table, so there is nothing to leak |

## 7. Import and revert log

| Step | Owner go | Result |
|---|---|---|
| GO 1: import `ApplicationRibbon_spikeb.zip` into dev and publish | "Go, import it" (2026-12-03, in session; uac-r2 clear) | Done 2026-12-04 00:47:13Z–00:48:57Z: `Import-SolutionScoped.ps1`, scoped publish of the application ribbon only, no tenant-wide publish |
| GO 2: revert by importing the fresh pre-import export unchanged | "Yes, fail and revert" (2026-12-04, in session) | Done 04:36:35Z–04:39:33Z, scoped publish of the application ribbon only. Before it, a fresh export matched the GO 1 content (line order and server build aside), so no one else's ribbon change was overwritten |

State of dev now: reverted and verified (04:40Z). `RetrieveApplicationRibbon` has no `sprk.SpikeB.*` id; 4 of 4 `sprk_budget` HomepageGrid and Form samples have neither button nor command; `sprk_matter` has none; a fresh export's `customizations.xml` equals `pre-import/` (server build number aside) and `solution.xml` no longer lists the `sprk_budget` dependency the spike's EntityRule added.

## 8. Verdict

The command reached the server ribbon (`RetrieveEntityRibbon` complete on every sample) but never reached the app: the ribbon feed the app loads (`GetClientMetadata`, MetadataType `ribbon`) held none of the five elements after 3.5 h and after the owner's Publish All, on the form as well as the list. A template-location action in the ApplicationRibbon is therefore not a working way to put the Theme switch on every table in this app. The app drops an empty HomepageGrid Actions group, but that is a consequence, not a second cause: the 11 working per-table theme menus sit in `Mscrm.HomepageGrid.<table>.MainTab.Actions` and render.

For task 040: its escalation trigger fires (spike B failed). The per-table route (plan Risk Register row 2: one definition merged into each table's ribbon from a fresh export, as the 11 existing per-table theme menus already render) is an owner decision.

template locations usable for FR-18: no
