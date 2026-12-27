# Task 054 notes: Trademarks and Designs forms, views, class and design item subgrids (FR-24)

> Branch `ip-r1/task-054` (worktree `C:\wt\ip054`, cut from `work/spaarke-ip-module-r1` at 0d8949a4a0). Rigor FULL, sonnet @ high, steps directional.
> **Live state: NOTHING applied to any environment.** Only read-only calls to DEV (dry run, `-Verify`, three FetchXML executions, a collateral read). The live steps are listed below and each needs the owner's OK.
> Not edited, by the wave rules: `tasks/TASK-INDEX.md` (set task 054 to `✅ [done]` in the main session) and `current-task.md`.

## What was built

| Piece | Where |
|---|---|
| Trademark and design sections on the IP Right form, three subgrid views, structural site map check, relationship and vocabulary checks | `scripts/Deploy-IpMatterManagementUi.ps1` (extended; no second script) |
| Subgrid Add / New / Delete hidden for class and design item | `infrastructure/dataverse/ribbon/IpRibbons/ip-create-surfaces.json` (two `hideWrites` rows), README |
| Pester 5 tests for the script (21) | `tests/scripts/Deploy-IpMatterManagementUi.Tests.ps1` (new; loads the script's pure parts from its syntax tree) |
| Ribbon table list test | `tests/scripts/Merge-IpCreateRibbon.Tests.ps1` (list and the hide-writes loop now cover 8 tables) |
| Jest, 6 tests over all 50 seed filing types with the real script | `src/client/shared/Spaarke.UI.Components/src/__tests__/ipRightForm.test.ts` |

`src/client/webresources/js/sprk_ipright_form.js` is **unchanged** (still 1.0.0, so the live web resource is not touched). The POML says "extend sprk_ipright_form.js"; the library is already generic: it shows every `sec_<name>` section a filing type lists and hides the rest, and it already locks the mark columns (`sprk_markform`, `sprk_kindofmark`, `sprk_register`). The task 040 note said to add the sections to `$RightSections` in the script and keep the vocabulary guard in step, which is what was done. A version bump with no logic change would only force a live web-resource update.

### Form (one main form, not one per type)

The spec text says "per-type main forms with sections switched by filing type". The sections-by-filing-type mechanism IS the per-type form; a second or third main form would need a form-selection rule nothing else in the product has, and `-Apply` refuses more than one main form on purpose. So the right keeps one form (task 040), now with 13 sections:

| Section | Content | Listed by |
|---|---|---|
| `sec_trademarkfacts` (new) | Mark Form, Kind of Mark, Register (read-only: BFF-owned) | all 13 trademark filing types |
| `sec_classes` (new) | subgrid of `sprk_iptrademarkclass` via `sprk_ipright_iptrademarkclass_right`, view "Classes of a Trademark" (Nice class, name, edition, **filing basis**, status, first use, first use in commerce) | all trademark types |
| `sec_designitems` (new) | subgrid of `sprk_ipdesignitem` via `sprk_ipright_ipdesignitem_right`, view "Design Items of a Design" (item number, name, design number, Locarno class, product indication, status) | all 10 design types |
| `sec_designations` (new) | subgrid of child rights via `sprk_ipright_parentright`, view "Designations of an International Registration" (office, filing type, stage, lifecycle, designation date, registration date, next renewal) | `WO-TM-IR`, `WO-DES-IR` only |
| `sec_dates` | gained Registration Date and Designation Date (they exist on `sprk_ipright`, "marks and designs"; a control can sit in one section only, so they are in the shared Dates section) | every type |

A Madrid or Hague designation (`XX-TM-MD`, `XX-DES-HD`) lists `Parent`, so it shows its parent IR and the IR shows its designations.

Criterion 5 (vocabulary): the form names are the filing-type row names; every form section is on some row (the script's `-Verify`, the jest test and the Pester test check it), no name was added only to the form. `DesignFacts` is on the 10 design rows and has **no section**: the right has no design-only column (design facts are the design item's), and an empty section would show a bare header. The script reports it as PENDING with the reason; `Get-VocabularyProblems` also fails the run if a trademark or design type ever lists a patent-only section (`patentfacts`, `entitysize`, `pctfacts`) or a patent-like type lists a trademark or design one (checked against the 50 live rows in DEV: clean).

### Writes to class and design item rows (the task 042 question)

Product code never writes these rows through `Xrm.WebApi`: the form library has no write call (jest source scan), the subgrids are plain read-only grids (no editable grid, no quick create, `EnableQuickFind` false), and the two tables are added to the `IpRibbons` hide list (`hideWrites`): subgrid Add New / Add Existing / New, subgrid Delete and Bulk Delete, form Delete and the grid delete are hidden, with no replacement button. A class row or design item is created and removed only through the BFF (task 051). Same mechanism as links, inventors and owners in task 042, so one more `IpRibbons` import covers both tables. A hide is a UX steer; the BFF and the roles own enforcement.

### Site map

The four IP areas already exist (task 040) and the owner's later app-designer re-save left them intact (verified: `-Verify` passed before this change; the live map also holds `NewArea_...` areas and `area_finance`). No area or sub area changed. What changed is the check and the merge:
- `-Verify` and the read-back are **structural**: each of the four areas must exist by Id, and each of its 11 sub areas (found by Id) must open the right table on the right view. Titles, attribute order and whatever the designer added do not matter; the old check compared the whole XML and would fail on a re-save.
- `-Apply` is **additive**: it inserts a missing area, or writes back only a sub area that is missing or opens the wrong table or view, and keeps every other area, sub area and order. Before, it removed and rebuilt our four areas, which would have dropped a sub area the designer added inside one.
- Existing areas are still proven untouched by comparing their XML before and after.

### Other script changes
- Preconditions read the two new tables, every subgrid relationship (`RelationshipDefinitions`), and the live filing-type rows (vocabulary check).
- The two tables are added to the scoped publish list and to the app components (both are already in the app in DEV: the owner added them in the designer).
- Read-back checks every right-form section by name and every subgrid's relationship and target table.

## Dry run (read-only, against DEV)

Before (040 script): all 28 views run, forms up to date, 4 areas present, `-Verify` PASS.
After (this script), `pwsh scripts/Deploy-IpMatterManagementUi.ps1`:
- `WOULD` create 3 views: Classes of a Trademark, Design Items of a Design, Designations of an International Registration. The 14 existing views OK, web resource up to date (unchanged), IP Family form up to date, site map OK (4 other areas compared, the four IP areas present with 11 sub areas), all 13 app tables already in the app.
- `WOULD` rewrite the IP Right form (b1f27f03-105e-4f5f-9f94-ad6db9585e95): 52 fields, 13 sections.
- 10 subgrid relationships exist; section vocabulary clean; 1 PENDING (`designfacts`, by design). Exit 0; nothing written.
- The FetchXML of the three new views was run against DEV through a read-only query (`?fetchXml=`): all execute (0 rows, the tables are empty).
- `Get-EntityPublishCollateral` for the seven IP tables: 0 pending changes, so `-Apply`'s scoped publish will not stop on someone else's collateral.
- `-Verify` today fails with 11 problems, all "not applied yet" (3 views missing, form differs, the new sections absent); the four site map lines pass.

## Live steps (each needs the owner's OK; none run here)

1. `pwsh scripts/Deploy-IpMatterManagementUi.ps1 -Apply` (DEV host only). Creates the 3 views (added to SpaarkeMaster), rewrites the IP Right form (the previous form XML is saved to `$env:TEMP\ip040-backup-<stamp>`, printed), site map unchanged, scoped publish of the seven IP tables, web resource, site map and app module. Then `-Verify` (expect VERIFY PASS and the `designfacts` PENDING).
   - **Rollback:** PATCH `systemforms(b1f27f03-105e-4f5f-9f94-ad6db9585e95)` with `formxml` from the backup file `-Apply` saves just before the write (it holds the task 040 form); then DELETE the 3 new `savedqueries` (ids `New-StableGuid "view/class-subgrid"`, `"view/designitem-subgrid"`, `"view/designation-subgrid"`, printed by `-Apply`; nothing else uses them; delete them after the form no longer references them); publish the same scoped plan. The site map and web resource are not changed by this task.
2. `IpRibbons` import for the two new tables (`ribbon-edit` skill; `Merge-IpCreateRibbon.ps1 -Entity sprk_iptrademarkclass` and `sprk_ipdesignitem` with `-Apply`; confirm the Location ids with `RetrieveEntityRibbon` first; scoped publish). **Rollback:** import the saved pre-change `IpRibbons` ZIP of the same session (a table with no customisation has an empty `RibbonDiffXml`; deleting the solution alone does not remove the ribbon layer). After the import the command bar can lag: owner Command Checker > Regenerate ribbon metadata, then clear the browser cache. Do not re-import.
3. Owner hand check (browser, DEV): open Trademarks; open a right (needs a fixture: DEV has no IP rows yet, rows come from the wizard, task 051 for classes, or the import) and check the mark facts, the class subgrid, no patent section, no console error; same for Designs; the subgrids show no Add or Delete; dark mode (no custom colours were authored, ADR-021).

## Criteria

| Criterion | Result |
|---|---|
| 1 Areas list only their type; forms show sections for the filing type only | Met. The Trademarks and Designs lists filter on `sprk_iptype` (task 040, view executes). Form sections: met in logic against all 50 seed rows (jest); not seen in a browser. |
| 2 Class and design item subgrids shown; designations appear under the IR | Met in the form XML and the views (Pester and live FetchXML execution); applied after step 1; not seen in a browser. |
| 3 Negative: no patent section on a trademark or design form; no `Xrm.WebApi` write in the script or subgrid commands | Met (jest over all 23 trademark and design rows and all 27 patent-like rows; source scan; ribbon hides the writes, Pester per table). |
| 4 ui-tests pass, including dark mode | **NOT MET.** The browser pane has no DEV sign-in and I may not enter credentials; the forms are not applied anyway. Owner hand check above after `-Apply`. Mitigation: jest and Pester tests, live FetchXML runs, the 040 form XML pattern. |
| 5 Vocabulary | Met (see above). |

## Deferred items (not filed as issues, by the wave rules; the main session files them)

1. **Class and design item rows opened from a subgrid use the default "Information" main form, which saves straight to Dataverse.** Failure scenario: a user opens a class row, changes the Nice class, filing basis or status, and saves; the BFF rules (key fields, status transitions) are skipped. Same class as task 042 deferred 1 (form Save on an existing right, DEF-15/DEF-31). Cheap fix when wanted: author read-only main forms for the two tables in this script, or hide Save on them in `IpRibbons`. Owner: IP security roles (031/046) or the BFF update route of task 051; found in passing, not caused by this task.
2. **`DesignFacts` has no form section.** See above. A decision for the rules engine / owner only if a right-level design column is ever added.
3. **Language (`sprk_languagecode`) sits in the Patent facts section, so a trademark or design form does not show it.** A control can appear once; moving it to a shared section changes the patent layout. Decide with the trademark and design data owner.
4. **Grant Date and Registration Date both show on every type** (shared Dates section). A patent user sees an empty Registration and Designation Date; harmless, not split.
5. **Goods and services text** is not a column of the class view (long text); it is on the class row. Add it to the view if users want it in the grid.
6. **Class and design item rows have no create path in the UI until task 051** (no New button by design); the grids stay empty until the BFF writes rows. The UI test for a Madrid fixture and an EU multi-design fixture needs those fixtures (task 051, onboarding or a test run).
7. **Visual tree for family members** and `AddAppComponents` no-op: unchanged from task 040 (not this task's).

## Verification

- Pester 5.7.1: `Deploy-IpMatterManagementUi.Tests.ps1` 21 passed (against the 040 script: 7 passed, 14 failed); `Merge-IpCreateRibbon.Tests.ps1` 25 passed (8 tables).
- Jest (`ipRightForm.test.ts`, run with the Spaarke.UI.Components jest of the main checkout, the worktree has no `node_modules`): 33 passed (27 from task 040 + 6 new); against the 040 script 4 of the new 6 fail. ts-jest type-checks the test file; no web resource TypeScript was changed.
- ArchTests `SchemaScriptSolutionMembershipGuard`, `ScriptMetadataStrongConsistencyGuard`, `ContactGrantGuard`: 14 passed.
- Self-review (code-review and adr-check by reading the diff): ADR-002 (no write call; hide is a UX steer, BFF enforces), ADR-021 (no custom colour or CSS), ADR-038 (new tests are MAINTAIN: vocabulary and site map check). One found-in-passing defect (deferred 1). No K-only rounds needed. Fix-the-class check: the repeated shape "subgrid or row form writes a table outside the BFF" was grepped in `ip-create-surfaces.json`: only the eight listed tables exist; the two row forms are deferred 1.

rework: none task 054
