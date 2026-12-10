# Task 042 notes: IP create wizard (type, office, filing type, parent, family, matter)

> Branch `ip-r1/task-042` (cut from `work/spaarke-ip-module-r1` at 9091ccf095). FR-25, FR-28; DEF-19 #4021 (New and subgrid writes); task 041 hand-over.
> Live state: NOTHING applied to any environment. The ribbon import, the web resource deploys and the grid-configuration check are the live steps below.

## What was built

| Piece | Where |
|---|---|
| Wizard, one form step, data side, pure rules | `src/client/shared/Spaarke.UI.Components/src/components/CreateIpRightWizard/` (`CreateIpRightWizard.tsx`, `CreateIpRightStep.tsx`, `ipRightService.ts`, `ipRightRules.ts`, `index.ts`; exported from `components/index.ts`) |
| Shell opt-in: no "Next Steps" step | `CreateRecordWizard/types.ts` `hideNextSteps`, `CreateRecordWizard.tsx` (same pattern as `hideFilesStep`; default unchanged) |
| Code page | `src/solutions/CreateIpRightWizard/` (copy of `CreateReportCardWizard`; reads the launch seed with `readIpLaunchSeed`); entry in `scripts/Deploy-WizardCodePages.ps1` (not run) |
| In-app host | `wizardLaunchers.ts` (`IN_APP_WIZARD_NAMES` and `DEFAULT_IN_APP_WIZARD_NAMES`), `InAppWizardHost.tsx` case `sprk_createiprightwizard` |
| BFF client create set | `bffChildWriteAdapter.ts` `BFF_CHILD_CREATE_TABLES` gains `sprk_ipright` only; `ChildRecordCreateTablesAgreementTests` moves it out of the ribbon-only list |
| Grid refresh after the wizard | `DataGrid` prop `refreshSignal`, `DataverseEntityViewWidget` `data.refreshSignal`, `ip.registration.ts` bumps it when the launcher's promise resolves |
| Launchers | `sprk_wizard_commands.js`: `openCreateIpRightStandalone`, `openCreateIpRightFromForm(primaryControl, gridControl)`; `sprk_createiprightwizard` added to both `IN_APP_WIZARDS` lists; the SpaarkeMaster copies of the two scripts synced |
| Ribbon (DEF-19) | `infrastructure/dataverse/ribbon/IpRibbons/` (`ip-create-surfaces.json`, `Merge-IpCreateRibbon.ps1` dry-run default, README) |

## How the wizard works

- One info step with sections, each shown once the answers above it exist: Type -> Office (offices of that type, `GET /api/ip/lookups/offices`) -> Filing type (`filing-types?ipType&office`) -> Family (new or existing, Dataverse lookup side pane filtered to the type) -> Parent (`allowed-parents?filingType&familyId[&office]`, only when the filing type's rule is not `none` and an existing family is chosen) -> Title, application number, stage, optional matter.
- FR-25 lists the parent before the family. The allowed-parents lookup needs a family id (a parent is always in the right's own family), so the parent comes after it. A filing type whose rule is `required` disables "New family" and asks for the parent from the chosen family.
- Create = ONE `POST /api/v1/child-records/sprk_ipright`. With no family the BFF makes the one-member family in the same call (FR-09); the payload then has no `sprk_FamilyId@odata.bind` and no `sprk_MatterId@odata.bind` when no matter is chosen (FR-28: both ways work).
- A refusal (thrown `ApiError` from `@spaarke/auth`, or a returned non-2xx from the SPA's fetch) becomes an `IpRightApiError` with the BFF's message and reason code, thrown out of `onFinish`; `WizardShell` shows it and stays open. Nothing was created.
- Stage: the live stages of the type from `sprk_ipstage_ref` (a read as the caller), lowest order first (Draft by default), never a Closed-lifecycle stage (a close needs a reason and a non-routine one is a Decision, task 023).
- The data service is read only; `createRecord`, `updateRecord`, `deleteRecord` are never called (a test pins this on all four source files and a wizard test asserts the spies are untouched). No title or number is logged (no `console.*` in the folder).
- Launch seed (URL / ribbon data): `ipType` (value or word), `familyId` + `familyName`, `parentId` (only with a family), `matterId` + `matterName`. Ids that are not GUIDs are dropped.

## Decisions (D1 to D6)

- **D1: one step, not a stepper.** `CreateRecordWizard` has one entity step and every dependent list is a function of the answers above it, so the POML escalation trigger (a wizard that needs more than the shell gives) did not fire. The one shell change is the opt-in `hideNextSteps`.
- **D2: parent after family** (see above).
- **D3: only `sprk_ipright` joins the client create set.** The family is created by the right's own create (E2). The other IP tables stay server-only until task 043 needs them; the agreement test keeps them in the ribbon-only list.
- **D4: no Navigator side pane in the dialog code page** (precedent: task-075 notes in field-mapping-server-write-path-r1 and `RecordFamily`).
- **D5: the ribbon list is separate** from `native-create-surfaces.json` (guarded: the table list equals the `RecordTableRules.cs` sprk_ tables; the IP tables are not in it). Not edited.
- **D6: grid refresh by a counter** (`refreshSignal`), not by an event bus: the shim already awaits the launcher's promise. A cancelled wizard refreshes too (one extra read).

## Live steps for the main session (each needs the owner's OK)

1. Build and deploy the code page: `npm install --legacy-peer-deps --no-audit --no-fund` and `npm run build` in `src/solutions/CreateIpRightWizard`, then `scripts/Deploy-WizardCodePages.ps1` (creates `sprk_createiprightwizard`).
2. Deploy `sprk_wizard_commands` (new launchers) and the Console build that carries the in-app host case.
3. Ribbon: the `ribbon-edit` skill with `Merge-IpCreateRibbon.ps1` per table (six tables; README in `IpRibbons/`). Confirm the Delete `Location` ids with `RetrieveEntityRibbon` first.
4. The IP grid configuration row (`00000000-0000-4000-8000-000000005020`) is task 048's; nothing here needs it, but the Console New does nothing useful until step 1.

## Deferred (for the main session to file)

1. **DEF candidate: Delete of a right (and family) from the platform UI** still writes through Dataverse. The ribbon here hides New and the link, inventor and owner writes; delete of a `sprk_ipright` / `sprk_ipfamily` and the form Save on an existing right are untouched (Save goes to Dataverse and bypasses the key-field rules; task 040 note 4 and DEF-15/DEF-31 class). Owner: IP security roles (031/046).
2. **The family subgrid New button on `sprk_ipfamily`'s Members subgrid and the right's Child-rights subgrid is the `sprk_ipright` SubGrid button** (one entry). A matter's IP subgrid, if one is added, needs no new ribbon entry for the right but its host seed is `matterId` only.
3. **Quick find / lookup of a family by its reference number** in the wizard uses the Dataverse side pane (name search). The pane has no `sprk_referencenumber` search; add a lookup view or an inline search when the family numbers are what users know.
4. **The Console code path outside the in-app host** (a host with no `DEFAULT_IN_APP_WIZARD_NAMES` mounting) falls back to the dialog code page, which has no Navigator pane; behaviour is the same as the other wizard pages.
5. **Stage choice at create** lists every non-Closed stage including post-grant ones; the BFF decides what a create may start in (it refuses a stage whose required links or facts are missing unless the stage is Planned). A later change could offer only Planned stages.

## Verification (2026-12-10)

- `Spaarke.UI.Components`: tsc clean for the changed files (the only errors are the pre-existing `@spaarke/auth` dist ones); full jest 9416 passed, 2 failed (`DataGrid.ipSection` filter test and `focusReturnGaps`, both timing flakes under the parallel run: they pass alone) plus 6 suites that fail on the unbuilt `@spaarke/auth` dist (pre-existing, same as the task 041 notes).
- New or changed tests: 6 wizard, 20 rules, 20 service, 2 `hideNextSteps`, 3 `refreshSignal`, 3 launcher-host cases, 9 launchers, 1 `ten wizards` agreement, 1 adapter set, 1 `ip.registration` refresh, 10 Pester (Pester 5; Pester 6 fails on its own `Export-ModuleMember` in this environment). Fail-before shown by restoring the old `CreateRecordWizard.tsx`, `wizardLaunchers.ts`, `InAppWizardHost.tsx`, `DataGrid.tsx`, `ip.registration.ts` (7 and 1 and 1 failures respectively).
- `DailyBriefing.Components` `ipSectionRegistration.test.tsx` 13 passed; `ChildRecordCreateTablesAgreementTests` 5 passed; full `Spaarke.ArchTests` 3391 passed, 3 failed (the known three: ISS-039, Core User linking ratchet, task 022b).
- Code page `src/solutions/CreateIpRightWizard`: `vite build` succeeds (single-file `dist/index.html`, 1.5 MB).
- Review: self-review against ADR-002 (no write path other than the BFF), ADR-012/021 (shared library, semantic tokens, no hard-coded colour, a static test), ADR-028 (injected `authenticatedFetch`), ADR-044 (bare ids). No access, secure-list or guard entry changed. The one guard-adjacent edit is moving `sprk_ipright` from the ribbon-only to the client list in `ChildRecordCreateTablesAgreementTests` (reason: the wizard posts it through `createRecordViaBffWithWarnings`).

## DEV deploy 2026-12-10 (spaarkedev1 only; owner OK in decisions.md)

Applied, in this order:

1. Code page: `npm run build` in `src/solutions/CreateIpRightWizard` (cache cleared, `dist/index.html` 1.58 MB; `allowed-parents` and `child-records` strings found in the output). `scripts/Deploy-WizardCodePages.ps1` has no single-entry switch and redeploys every wizard page, so the page went up with `scripts/Deploy-WebResourceInline.ps1 -WebResourceName sprk_createiprightwizard` (create, publish), then `AddSolutionComponent` into `spaarke_core` (the step the full script does). Web resource id `9cc5997a-e3f4-f111-a5ed-00224820fd20`; read-back content length equals the file. No other wizard page touched.
2. Launchers: `scripts/Deploy-WizardCommandsJs.ps1` (`sprk_wizard_commands`, id `e03039e0-d523-f111-88b5-7c1e520aa4df`). The live copy was diffed first: the local file only adds lines (`openCreateIpRightStandalone`, `openCreateIpRightFromForm`, `sprk_createiprightwizard: true` in the in-app list), nothing live was lost. Read-back has all three.
3. Ribbon (ribbon-edit skill). The six tables had no ribbon customisation (empty `RibbonDiffXml` in the export). Created the unmanaged solution `IpRibbons` (publisher Spaarke, the six tables, no subcomponents; id `d2155792-e2f4-f111-a5ed-00224829aef9`), exported it, merged each table with `Merge-IpCreateRibbon.ps1` (dry run first, then `-Apply`), spliced the result into `customizations.xml`, imported with `scripts/Import-SolutionScoped.ps1` (6 entities, scoped publish, no tenant-wide publish).
4. `Deploy-WizardCodePages.ps1` was not used. `Deploy-IpAdministration.ps1` was run for task 044 (see that file).

**Defect found by the live check and fixed (commit `2cb45481a7`):** `RetrieveEntityRibbon` shows the subgrid Delete is `Mscrm.SubGrid.<t>.Delete` (and `.BulkDelete`); `Mscrm.SubGrid.<t>.DeleteMenu` does not exist. The merge hid the wrong id, so the subgrid Delete would have stayed on the four link/party tables. The script now hides `.Delete` and `.BulkDelete`; the Pester test pins both (old script: 4 of 10 failed; fixed: 10 of 10 pass, Pester 5.7.1). The other ids (`Mscrm.HomepageGrid.<t>.NewRecord`, `Mscrm.Form.<t>.NewRecord/SaveAndNew/Delete`, `Mscrm.SubGrid.<t>.AddNewStandard/AddExistingStandard/NewRecord`, `Mscrm.HomepageGrid.<t>.DeleteMenu`, and the three `...Controls._children` locations) were confirmed present.

Verify (effective ribbon read back with `RetrieveEntityRibbon` after the import): the 3 `sprk.IpCreate.sprk_ipright.*` buttons and the 2 `sprk.IpCreate.sprk_ipfamily.*` buttons exist; all 18 hidden control ids checked (New, Save & New, subgrid Add New / Add Existing / New / Delete / Bulk Delete, form Delete on the link and party tables) are gone. Not checked: the clicks in the app (owner list below). The model-driven app command bar can lag the server ribbon: if New still shows the old behaviour, owner runs Command Checker > Regenerate ribbon metadata, then clears the browser cache. Do not re-import.

Owner check: (a) Matter Management > IP Rights grid: "New IP Right" opens the Create IP Right wizard (one form step, no Next Steps); the platform New is gone; (b) an IP Family form and grid: same; (c) a right form: "New IP Right" opens the wizard seeded with that family and the right as parent; (d) subgrids of links, inventors, owners: no Add or Delete buttons; (e) Console IP section New: still needs the Console build with the in-app host case (not deployed here).

Rollback:
- Code page: delete web resource `sprk_createiprightwizard` (it is new); no other page was touched.
- Launchers: re-upload the previous copy (the live copy before the deploy equals master's `sprk_wizard_commands.js`; `git show master:src/client/webresources/js/sprk_wizard_commands.js` then `scripts/Deploy-WizardCommandsJs.ps1`).
- Ribbon: the six tables had no customisation, so rollback is importing an `IpRibbons` ZIP with the empty `RibbonDiffXml` (the pre-merge export is saved at `C:\tmp\ip-ribbons-backup-2026-12-10\IpRibbons_backup_20261210_164236.zip`; the imported ZIP is `IpRibbons_modified_imported.zip` beside it), via `scripts/Import-SolutionScoped.ps1 -SolutionUniqueName IpRibbons`. Deleting the `IpRibbons` solution alone does not remove the ribbon layer.
