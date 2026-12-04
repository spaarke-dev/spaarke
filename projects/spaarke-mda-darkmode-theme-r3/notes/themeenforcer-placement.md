# ThemeEnforcer placement check (task 022, step 5)

Spec FR-12, assumption 4; regression-inventory row C04. Read-only: source search, Dataverse Web API GETs on `spaarkedev1`, and the sitemap XML. Nothing was edited, deleted, rebuilt, imported or deployed. Checked 2026-11-30.

## Verdict: RETIRE (after task 041 / 046), keep until then

ThemeEnforcer is on **no main form and no other surface except one sitemap subarea**. Escalation trigger 1 did not fire.

Why retire:
- **It never runs on app load.** Its only placement is a navigation entry, "Theme Enforcer", in the Configuration group of Matter Management. It runs only if a user opens that page. The ribbon enable rule (`Spaarke.Theme.isEnabled` -> `init()`) is what enforces the stored theme on every ribbon load, and FR-18 (tasks 040/041) puts that rule on every view and main form. The code pages do the same through `useTheme` -> `applyMdaTheme` (task 021).
- **It is the third, unfixed copy of the URL routine** (`index.ts:41-73`): string concatenation, appends after a `#fragment`, adds a second `flags=`, not MDA-guarded. After this task the other two copies are fixed and parity-tested; this one is not, and it navigates the top window on any page it renders in.
- **Regression-inventory C04** says it is kept only unless this check shows the ribbon covers its role. The ribbon covers it.

Why not before 041: until the ribbon import lands, the Theme menu and its enable rule exist only on the entities that already carry the old ribbon. Removing the nav entry earlier loses nothing that runs today, but the retirement belongs with the ribbon rollout so task 046 can check C04 once ("open a page with the URL and storage disagreeing") and then remove the entry.

## Placements found

### Source (this worktree)

| Where | What |
|---|---|
| `src/dataverse/solutions/SpaarkeMaster/AppModuleSiteMaps/sprk_MatterManagement/AppModuleSiteMap.xml:189` | `subarea_79794859`, title "Theme Enforcer", `Url="/main.aspx?pagetype=control&controlName=sprk_Spaarke.ThemeEnforcer"`, in the "Configuration" group |
| `.../sprk_MatterManagement/AppModuleSiteMap_managed.xml:189` | the same subarea (managed copy) |
| `tests/scripts/fixtures/sitemap-matter-management-before-billingexport.xml` | the same subarea (a test fixture, a snapshot) |
| `src/client/pcf/ThemeEnforcer/` | the PCF itself: `index.ts`, `ControlManifest.Input.xml` (`control-type="standard"`, one bound output `themeStatus`), `ThemeEnforcer.pcfproj`, `ThemeEnforcerSolution/` (own solution, root component type 66 `sprk_Spaarke.ThemeEnforcer`) |
| `src/client/pcf/tsconfig.json:17` | `"ThemeEnforcer/**"` include |
| `src/client/pcf/ThemeEnforcer/ThemeEnforcerSolution/src/Controls/.../bundle.js` | built output |
| Form XML in `src/dataverse/solutions/**` | **none** (no `formxml` mentions ThemeEnforcer or `themeStatus`) |
| `scripts/`, `.github/`, `config/`, `infra/`, `deploy/` | none (only `tests/code review/PCF_Code_Review.md`, a doc) |

### Dev (`spaarkedev1`, read-only GETs)

| Query | Result |
|---|---|
| `systemforms?$filter=contains(formxml,'ThemeEnforcer')` (all form types: main, quick create, quick view, card, dashboard) | **0 rows** |
| `systemforms?$filter=contains(formxml,'themeStatus') or contains(formxml,'sprk_Spaarke.ThemeEnforcer')` | **0 rows** |
| `userforms` (personal dashboards) `contains(formxml,'ThemeEnforcer')` | **0 rows** |
| `sitemaps?$filter=contains(sitemapxml,'ThemeEnforcer')` | **1 row**: `sprk_MatterManagement` ("Matter Management", unmanaged), subarea `subarea_79794859`, same `Url` as the source. (An unfiltered `sitemaps` list returns one unrelated row on this org, so the content filter is the evidence, not the listing.) |
| `customcontrols?$filter=contains(name,'ThemeEnforcer')` | 1 row: `sprk_Spaarke.ThemeEnforcer`, v1.0.0, unmanaged, id `1027a38f-4bdd-4d6b-9422-61f6dfaea686` |
| `solutioncomponents` for that control id | in solutions `ThemeEnforcer` and `Default`, both unmanaged |
| `RetrieveDependenciesForDelete(ObjectId=<that id>, ComponentType=66)` | **0 dependencies** (no form or other component depends on it) |

Not checked (no read-only way): ribbon or command-bar references (a ribbon cannot host a PCF), and a live MDA session (see "Escalation triggers 2 and 3" in `task-022-notes.md`).

## What retirement involves (for the defer issue; each live step needs the owner's go)

1. Remove sitemap subarea `subarea_79794859` from `sprk_MatterManagement` (source `AppModuleSiteMap.xml`, `_managed.xml`; dev through the sitemap/ribbon gate the owner names; update the `tests/scripts/fixtures` snapshot only if a test needs the entry gone).
2. Delete `src/client/pcf/ThemeEnforcer/` and the `ThemeEnforcer/**` line in `src/client/pcf/tsconfig.json`.
3. On dev: remove control `sprk_Spaarke.ThemeEnforcer` and the unmanaged `ThemeEnforcer` solution. There are no form dependencies.
4. Update regression-inventory row C04 to "removed", citing this note and the owner's approval (the project's "removal needs owner approval" rule).

## Defer issue (filed as #3418, DI-004)

**Title:** Retire the ThemeEnforcer PCF and its Matter Management nav entry (after the Theme switch ribbon is live)

**Body:**
> Found by spaarke-mda-darkmode-theme-r3 task 022 (read-only placement check, 2026-11-30; evidence: `projects/spaarke-mda-darkmode-theme-r3/notes/themeenforcer-placement.md`).
>
> `sprk_Spaarke.ThemeEnforcer` (PCF, `src/client/pcf/ThemeEnforcer/`) is on no form or dashboard on dev (0 systemforms, 0 userforms, 0 dependencies). Its only placement is the "Theme Enforcer" nav entry (`subarea_79794859`, Configuration group) of the Matter Management sitemap, so it runs only when a user opens that page; it enforces nothing on app load. The ribbon enable rule in `sprk_ThemeMenu.js` (`isEnabled` -> `init()`) does the enforcement, and FR-18 (tasks 040/041) puts it on every view and main form. ThemeEnforcer is also the third, unfixed copy of the URL-flag routine (string concatenation, not fragment-safe, not MDA-guarded).
>
> To do, after task 041 is imported and task 046 passes regression row C04:
> - remove the sitemap subarea from `AppModuleSiteMap.xml` / `_managed.xml` and from dev;
> - delete `src/client/pcf/ThemeEnforcer/` and its `src/client/pcf/tsconfig.json` include;
> - remove the control and the `ThemeEnforcer` solution from dev;
> - mark regression-inventory row C04 removed.
>
> Each dev change needs the owner's go (sitemap through the sitemap/ribbon gate). Until then the control stays as it is; it is not edited by r3.
>
> Labels: `tech-debt`, `theme`, `deferred`. Source: spaarke-mda-darkmode-theme-r3 `notes/defer-issues.md` (DI-004, #3418).
