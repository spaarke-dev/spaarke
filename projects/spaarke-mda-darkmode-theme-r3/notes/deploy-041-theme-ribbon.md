# Task 041 — Theme switch + command bars on dev

## Step 2: live read-only dry run (2026-12-04, main session)

Command: `Set-ThemeSwitchRibbon.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com` (no write). Exit 0, "DRY RUN PASSED". Every listed table has both Actions groups (no preflight refusal). 338 changes apply, 39 skipped awaiting #3641/#3642/#3643/#3644.

```
DRY RUN - nothing is written. 107 table(s) in theme-switch.tables.json.
Template: valid; expands and merges for every listed table
  SKIPPED sprk_communication: sprk_communication/HomepageGrid/sprk.NativeCreate.sprk_communication.Grid.New touches field-mapping-server-write-path-r1 (#3643)'s control; no recorded agreement
  SKIPPED sprk_communication: sprk_communication/HomepageGrid/sprk.NativeCreate.sprk_communication.Grid.New touches field-mapping-server-write-path-r1 (#3643)'s control; no recorded agreement
  SKIPPED sprk_communication: sprk_communication/Form/sprk.NativeCreate.sprk_communication.Form.New touches field-mapping-server-write-path-r1 (#3643)'s control; no recorded agreement
  SKIPPED sprk_communication: sprk_communication/Form/sprk.NativeCreate.sprk_communication.Form.New touches field-mapping-server-write-path-r1 (#3643)'s control; no recorded agreement
  SKIPPED sprk_document: sprk_document/HomepageGrid/sprk.Document.NewUpload.Grid.Button touches document management (#3644)'s control; no recorded agreement
  SKIPPED sprk_document: sprk_document/HomepageGrid/sprk.Document.NewUpload.Grid.Button touches document management (#3644)'s control; no recorded agreement
  SKIPPED sprk_document: sprk_document/Form/sprk.NativeCreate.sprk_document.Form.New touches field-mapping-server-write-path-r1 (#3643)'s control; no recorded agreement
  SKIPPED sprk_document: sprk_document/Form/sprk.NativeCreate.sprk_document.Form.New touches field-mapping-server-write-path-r1 (#3643)'s control; no recorded agreement
  SKIPPED sprk_event: sprk_event/HomepageGrid/sprk.Event.NewWizard.Grid.Button touches wizard ribbon family (#3642)'s control; no recorded agreement
  SKIPPED sprk_event: sprk_event/HomepageGrid/sprk.Event.NewWizard.Grid.Button touches wizard ribbon family (#3642)'s control; no recorded agreement
  SKIPPED sprk_event: sprk_event/Form/sprk.NativeCreate.sprk_event.Form.New touches field-mapping-server-write-path-r1 (#3643)'s control; no recorded agreement
  SKIPPED sprk_event: sprk_event/Form/sprk.NativeCreate.sprk_event.Form.New touches field-mapping-server-write-path-r1 (#3643)'s control; no recorded agreement
  SKIPPED sprk_event: d6:sprk_event/Form/sprk.Wizard.Event.PlaybookLibrary.Button touches wizard ribbon family (#3642)'s control; no recorded agreement
  SKIPPED sprk_matter: sprk_matter/HomepageGrid/sprk.Matter.NewWizard.Grid.Button touches wizard ribbon family (#3642)'s control; no recorded agreement
  SKIPPED sprk_matter: sprk_matter/Form/sprk.NativeCreate.sprk_matter.Form.New touches field-mapping-server-write-path-r1 (#3643)'s control; no recorded agreement
  SKIPPED sprk_matter: sprk_matter/Form/sprk.NativeCreate.sprk_matter.Form.New touches field-mapping-server-write-path-r1 (#3643)'s control; no recorded agreement
  SKIPPED sprk_matter: sprk_matter/Form/sprk.Wizard.Matter.CreateEvent.Button + sprk_matter/Form/sprk.Wizard.Matter.CreateProject.Button + sprk_matter/Form/sprk.Wizard.Matter.CreateTodo.Button + sprk_matter/Form/sprk.Wizard.Matter.SummarizeFiles.Button + sprk_matter/Form/sprk.Wizard.Matter.FindSimilar.Button touches wizard ribbon family (#3642); smart-todo (#3641)'s control; no recorded agreement
  SKIPPED sprk_matter: sprk_matter/Form/sprk.Wizard.Matter.CreateEvent.Button touches wizard ribbon family (#3642)'s control; no recorded agreement
  SKIPPED sprk_matter: sprk_matter/Form/sprk.Wizard.Matter.CreateProject.Button touches wizard ribbon family (#3642)'s control; no recorded agreement
  SKIPPED sprk_matter: sprk_matter/Form/sprk.Wizard.Matter.FindSimilar.Button touches wizard ribbon family (#3642)'s control; no recorded agreement
  SKIPPED sprk_matter: sprk_matter/Form/sprk.Wizard.Matter.SummarizeFiles.Button touches wizard ribbon family (#3642)'s control; no recorded agreement
  SKIPPED sprk_matter: sprk_matter/Form/sprk.Wizard.Matter.UploadDocuments.Button touches wizard ribbon family (#3642)'s control; no recorded agreement
  SKIPPED sprk_matter: d4:sprk_matter/Form/sprk.Wizard.Matter.CreateTodo.Button touches smart-todo (#3641)'s control; no recorded agreement
  SKIPPED sprk_matter: sprk_matter/Form/sprk.Wizard.Matter.PlaybookLibrary.Button touches wizard ribbon family (#3642)'s control; no recorded agreement
  SKIPPED sprk_project: sprk_project/HomepageGrid/sprk.Project.NewWizard.Grid.Button touches wizard ribbon family (#3642)'s control; no recorded agreement
  SKIPPED sprk_project: sprk_project/HomepageGrid/sprk.Project.NewWizard.Grid.Button touches wizard ribbon family (#3642)'s control; no recorded agreement
  SKIPPED sprk_project: sprk_project/Form/sprk.NativeCreate.sprk_project.Form.New touches field-mapping-server-write-path-r1 (#3643)'s control; no recorded agreement
  SKIPPED sprk_project: sprk_project/Form/sprk.NativeCreate.sprk_project.Form.New touches field-mapping-server-write-path-r1 (#3643)'s control; no recorded agreement
  SKIPPED sprk_project: d6:sprk_project/Form/sprk.Wizard.Project.PlaybookLibrary.Button touches wizard ribbon family (#3642)'s control; no recorded agreement
  SKIPPED sprk_reportcard: sprk_reportcard/Form/sprk.NativeCreate.sprk_reportcard.Form.New touches field-mapping-server-write-path-r1 (#3643)'s control; no recorded agreement
  SKIPPED sprk_reportcard: sprk_reportcard/Form/sprk.NativeCreate.sprk_reportcard.Form.New touches field-mapping-server-write-path-r1 (#3643)'s control; no recorded agreement
  SKIPPED sprk_todo: sprk_todo/HomepageGrid/sprk.NativeCreate.sprk_todo.Grid.New touches field-mapping-server-write-path-r1 (#3643)'s control; no recorded agreement
  SKIPPED sprk_todo: sprk_todo/HomepageGrid/sprk.NativeCreate.sprk_todo.Grid.New touches field-mapping-server-write-path-r1 (#3643)'s control; no recorded agreement
  SKIPPED sprk_todo: sprk_todo/Form/sprk.NativeCreate.sprk_todo.Form.New touches field-mapping-server-write-path-r1 (#3643)'s control; no recorded agreement
  SKIPPED sprk_todo: sprk_todo/Form/sprk.NativeCreate.sprk_todo.Form.New touches field-mapping-server-write-path-r1 (#3643)'s control; no recorded agreement
  SKIPPED sprk_workassignment: sprk_workassignment/HomepageGrid/sprk.WorkAssignment.NewWizard.Grid.Button touches wizard ribbon family (#3642)'s control; no recorded agreement
  SKIPPED sprk_workassignment: sprk_workassignment/HomepageGrid/sprk.WorkAssignment.NewWizard.Grid.Button touches wizard ribbon family (#3642)'s control; no recorded agreement
  SKIPPED sprk_workassignment: sprk_workassignment/Form/sprk.NativeCreate.sprk_workassignment.Form.New touches field-mapping-server-write-path-r1 (#3643)'s control; no recorded agreement
  SKIPPED sprk_workassignment: sprk_workassignment/Form/sprk.NativeCreate.sprk_workassignment.Form.New touches field-mapping-server-write-path-r1 (#3643)'s control; no recorded agreement
Command-bar standard: 338 change(s) to apply, 39 skipped (waiting for another project's agreement).
Checked-in ribbon sources with sprk.ThemeMenu.* nodes outside this folder: 0 stale; 11 SpaarkeMaster RibbonDiff export(s) pending the task 041 re-export.
Application ribbon snapshot(s) still showing the global theme action (removed on dev by -Apply; refresh after task 041): infrastructure/dataverse/ribbon/ApplicationRibbon/Other/RibbonCustomization.xml
Live theme nodes (RetrieveEntityRibbon on https://spaarkedev1.crm.dynamics.com, read-only):
  account                        per-entity menus 0, ThemeSwitch menus 0
  contact                        per-entity menus 0, ThemeSwitch menus 0
  email                          per-entity menus 0, ThemeSwitch menus 0
  sprk_agreementtype             per-entity menus 0, ThemeSwitch menus 0
  sprk_aiactiontype              per-entity menus 0, ThemeSwitch menus 0
  sprk_aichatcontextmap          per-entity menus 0, ThemeSwitch menus 0
  sprk_aichatmessage             per-entity menus 0, ThemeSwitch menus 0
  sprk_aichatsummary             per-entity menus 0, ThemeSwitch menus 0
  sprk_aiknowledgedeployment     per-entity menus 0, ThemeSwitch menus 0
  sprk_aiknowledgesource         per-entity menus 0, ThemeSwitch menus 0
  sprk_aiknowledgetype           per-entity menus 0, ThemeSwitch menus 0
  sprk_aimodeldeployment         per-entity menus 0, ThemeSwitch menus 0
  sprk_aioutputtype              per-entity menus 0, ThemeSwitch menus 0
  sprk_aipersona                 per-entity menus 0, ThemeSwitch menus 0
  sprk_airetrievalmode           per-entity menus 0, ThemeSwitch menus 0
  sprk_aisearchindex             per-entity menus 0, ThemeSwitch menus 0
  sprk_aiskilltype               per-entity menus 0, ThemeSwitch menus 0
  sprk_aitooltype                per-entity menus 0, ThemeSwitch menus 0
  sprk_aitopicregistry           per-entity menus 0, ThemeSwitch menus 0
  sprk_analysis                  per-entity menus 0, ThemeSwitch menus 0
  sprk_analysisaction            per-entity menus 0, ThemeSwitch menus 0
  sprk_analysisactiontype        per-entity menus 0, ThemeSwitch menus 0
  sprk_analysischatmessage       per-entity menus 0, ThemeSwitch menus 0
  sprk_analysisdeliverytype      per-entity menus 0, ThemeSwitch menus 0
  sprk_analysisemailmetadata     per-entity menus 0, ThemeSwitch menus 0
  sprk_analysisknowledge         per-entity menus 0, ThemeSwitch menus 0
  sprk_analysisoutput            per-entity menus 2, ThemeSwitch menus 0
  sprk_analysisplaybook          per-entity menus 2, ThemeSwitch menus 0
  sprk_analysisskill             per-entity menus 0, ThemeSwitch menus 0
  sprk_analysistool              per-entity menus 0, ThemeSwitch menus 0
  sprk_approlemodulemap          per-entity menus 0, ThemeSwitch menus 0
  sprk_billingevent              per-entity menus 0, ThemeSwitch menus 0
  sprk_billingexport             per-entity menus 0, ThemeSwitch menus 0
  sprk_budget                    per-entity menus 0, ThemeSwitch menus 0
  sprk_budgetrevision            per-entity menus 0, ThemeSwitch menus 0
  sprk_chartdefinition           per-entity menus 0, ThemeSwitch menus 0
  sprk_charttype                 per-entity menus 0, ThemeSwitch menus 0
  sprk_communication             per-entity menus 2, ThemeSwitch menus 0
  sprk_communicationaccount      per-entity menus 0, ThemeSwitch menus 0
  sprk_communicationthread       per-entity menus 0, ThemeSwitch menus 0
  sprk_contacttype_ref           per-entity menus 0, ThemeSwitch menus 0
  sprk_container                 per-entity menus 0, ThemeSwitch menus 0
  sprk_dataverseenvironment      per-entity menus 0, ThemeSwitch menus 0
  sprk_decisionrecord            per-entity menus 0, ThemeSwitch menus 0
  sprk_document                  per-entity menus 1, ThemeSwitch menus 0
  sprk_documenttype              per-entity menus 0, ThemeSwitch menus 0
  sprk_documenttype_ref          per-entity menus 0, ThemeSwitch menus 0
  sprk_ebillingoverride          per-entity menus 0, ThemeSwitch menus 0
  sprk_ebillingsetting           per-entity menus 0, ThemeSwitch menus 0
  sprk_emailartifact             per-entity menus 0, ThemeSwitch menus 0
  sprk_emailsaverule             per-entity menus 0, ThemeSwitch menus 0
  sprk_emailupdatefield          per-entity menus 0, ThemeSwitch menus 0
  sprk_event                     per-entity menus 2, ThemeSwitch menus 0
  sprk_eventset                  per-entity menus 0, ThemeSwitch menus 0
  sprk_eventtodo                 per-entity menus 2, ThemeSwitch menus 0
  sprk_eventtype_ref             per-entity menus 2, ThemeSwitch menus 0
  sprk_externalrecordaccess      per-entity menus 0, ThemeSwitch menus 0
  sprk_fieldmappingprofile       per-entity menus 0, ThemeSwitch menus 0
  sprk_fieldmappingrule          per-entity menus 0, ThemeSwitch menus 0
  sprk_gridconfiguration         per-entity menus 0, ThemeSwitch menus 0
  sprk_invoice                   per-entity menus 2, ThemeSwitch menus 0
  sprk_invoiceapproval           per-entity menus 0, ThemeSwitch menus 0
  sprk_invoicecorrection         per-entity menus 0, ThemeSwitch menus 0
  sprk_invoicesubmission         per-entity menus 0, ThemeSwitch menus 0
  sprk_kpiassessment             per-entity menus 0, ThemeSwitch menus 0
  sprk_matter                    per-entity menus 1, ThemeSwitch menus 0
  sprk_mattersubtype_ref         per-entity menus 0, ThemeSwitch menus 0
  sprk_mattertype_ref            per-entity menus 0, ThemeSwitch menus 0
  sprk_memo                      per-entity menus 0, ThemeSwitch menus 0
  sprk_organization              per-entity menus 0, ThemeSwitch menus 0
  sprk_organizationtype_ref      per-entity menus 0, ThemeSwitch menus 0
  sprk_outputtypes               per-entity menus 0, ThemeSwitch menus 0
  sprk_playbookconsumer          per-entity menus 0, ThemeSwitch menus 0
  sprk_playbooknode              per-entity menus 0, ThemeSwitch menus 0
  sprk_playbooknoderun           per-entity menus 0, ThemeSwitch menus 0
  sprk_playbookrun               per-entity menus 0, ThemeSwitch menus 0
  sprk_policy                    per-entity menus 0, ThemeSwitch menus 0
  sprk_policyversion             per-entity menus 0, ThemeSwitch menus 0
  sprk_practicearea_documenttype per-entity menus 0, ThemeSwitch menus 0
  sprk_practicearea_ref          per-entity menus 0, ThemeSwitch menus 0
  sprk_precedent                 per-entity menus 0, ThemeSwitch menus 0
  sprk_processingjob             per-entity menus 0, ThemeSwitch menus 0
  sprk_project                   per-entity menus 2, ThemeSwitch menus 0
  sprk_projecttype_ref           per-entity menus 0, ThemeSwitch menus 0
  sprk_ratecard                  per-entity menus 0, ThemeSwitch menus 0
  sprk_ratecardrate              per-entity menus 0, ThemeSwitch menus 0
  sprk_recordtype_ref            per-entity menus 0, ThemeSwitch menus 0
  sprk_registrationrequest       per-entity menus 0, ThemeSwitch menus 0
  sprk_reportcard                per-entity menus 0, ThemeSwitch menus 0
  sprk_reportingentity           per-entity menus 0, ThemeSwitch menus 0
  sprk_reportingview             per-entity menus 0, ThemeSwitch menus 0
  sprk_servicerequest            per-entity menus 0, ThemeSwitch menus 0
  sprk_signal                    per-entity menus 0, ThemeSwitch menus 0
  sprk_speauditlog               per-entity menus 0, ThemeSwitch menus 0
  sprk_specontainertypeconfig    per-entity menus 0, ThemeSwitch menus 0
  sprk_speenvironment            per-entity menus 0, ThemeSwitch menus 0
  sprk_spendsignal               per-entity menus 0, ThemeSwitch menus 0
  sprk_spendsnapshot             per-entity menus 0, ThemeSwitch menus 0
  sprk_timekeeper                per-entity menus 0, ThemeSwitch menus 0
  sprk_todo                      per-entity menus 0, ThemeSwitch menus 0
  sprk_triagecategory            per-entity menus 0, ThemeSwitch menus 0
  sprk_userpreferences           per-entity menus 0, ThemeSwitch menus 0
  sprk_userprofile               per-entity menus 0, ThemeSwitch menus 0
  sprk_usertype_ref              per-entity menus 0, ThemeSwitch menus 0
  sprk_workassignment            per-entity menus 2, ThemeSwitch menus 0
  sprk_workoffice                per-entity menus 0, ThemeSwitch menus 0
  sprk_workspacelayout           per-entity menus 0, ThemeSwitch menus 0
  (application)                  theme node(s): 6
DRY RUN PASSED.
```

## Step 3: sprk_ThemeMenu.js upload (owner "Go for both", 2026-12-04)
`scripts/Deploy-ThemeMenuJs.ps1 -DataverseUrl https://spaarkedev1.crm.dynamics.com`: updated web resource dd0777e3-…, published that web resource only (PublishXml). 17:38:11Z–17:38:27Z.

## Step 4: import slot
uac-r2: clear (no entity/application ribbon import planned; noted the ribbon command cache lag: verify with several RetrieveEntityRibbon reads). ebilling-r1: clear. field-mapping-r1: clear (and a condition for #3643, decisions.md#native-create-condition).

## Step 5: pilot -Apply, sprk_matter only (owner "Go for both")
Inputs: one-table list + the sprk_matter part of command-bar-standard.json (10 apply, 11 skipped). Live dry run of the pilot passed first.
Result 17:4xZ–17:43:09Z: **stopped before any import or publish.** Both packages packed; `Import-SolutionScoped.ps1` refused (D-103): publishing `sprk_matter` would also publish a pending, unpublished change that is not ours: the "Matter main form" (systemform 4fa382f2-c273-f011-b4cb-6045bdd6a665). Not from spike A (it used form copies, all reverted).
Checked afterwards (read-only): no `SpaarkeThemeSwitchRibbons` solution on dev; sprk_matter still has its 1 old theme menu and no ThemeSwitch; the application ribbon still has its 6 theme nodes. Dev unchanged apart from the step-3 web resource.
Waiting on the owner: publish or discard the pending Matter form change first, or re-run with `-AllowPendingCollateral` (publishes it too).

## Step 5 retry: pilot -Apply, sprk_matter only (owner published the Matter main form and all customizations first; uac-r2 clear again)
Finished 18:31:37Z, exit 0: "APPLIED and VERIFIED". sprk_matter: removed 19 old theme nodes, added 13 (switch on grid and form). Application ribbon: the 6 `sprk.Global.ThemeMenu.*` nodes removed. New unmanaged solution `SpaarkeThemeSwitchRibbons` imported and scoped-published (1 entity); ApplicationRibbon imported and scoped-published; no tenant-wide publish. Verify: one switch on grid and form, none on a subgrid, 10 command-bar changes in place, all 240 before-commands present, all 220 before-controls accounted for; application: all 424 before-commands present. WorkDir: scratchpad `pilot/work2` (before.json there).
Note: during the SpaarkeMaster unpack pac printed "Could not find a part of the path ...\botcomponents\cr140_SpaarkeDataverseMCP.topic..." (Windows path length under the long scratchpad WorkDir). Only RibbonDiffs are read from that export, so no effect here; use a short -WorkDir (e.g. C:\tmp\ts) for the full run.

## Step 6: -Verify -BeforeList, three reads
Run 1 PASSED; run 2 FAILED (old `sprk.ThemeMenu.Matter.*` commands still present and the new switch commands missing their rule/function — one server still serving cached commands); run 3 PASSED. This is the known per-server ribbon command cache lag (commands/rules cached for hours); not re-imported.
Browser check: the in-app browser needs a sign-in; asked the owner to look.

## uac-r2 check after the pilot (read-only, at uac-r2's request)
- `Set-AccessRibbon.ps1 -Verify -SecureTransitionDeployed` x3: PASS (Access group on project, matter, work assignment). Without the flag it fails only on "Make Secure is present" (it is deployed).
- `Set-CreatePrivilegeRibbon.ps1 -Verify` x2: PASS; sprk_matter 7 create commands ruled.
- `Deploy-SecureChildNewCommands.ps1 -Verify` x2: "All checks passed".
Standing for the full run (uac-r2): slot first; per-table before/after command and control diff (built into the script); then those three -Verify x3 and report to uac-r2; stop on any loss, never re-apply uac-r2's scripts.

## Owner report after the pilot (2026-12-04 ~18:50Z): "command bar not updated"; "Tab" labels in the browser pane
Read-only diagnosis, ~18:50-19:10Z.
- **App feed is still the old ribbon.** The app does not read `RetrieveEntityRibbon`; it reads `GetClientMetadata` (MetadataType ribbon, AppId 729afe6d-ca73-f011-b4cb-6045bdd8b757, ~119 MB). In it: sprk_matter HomePageGrid still carries `sprk.ThemeMenu.Matter.*` (5 commands, 24 layout hits), zero `sprk.ThemeSwitch.*` anywhere; sprk_matter ribbon VersionNumber 33883488-92 against MetadataVersion 33884895, i.e. built before the import. Separate cache from the entity ribbon.
- **Entity ribbon is half converged.** Four `-Verify -BeforeList` reads: 1 PASS; 2 and 4 FAIL on the application ribbon (old `sprk.Global.ThemeMenu.*` still served); 3 FAIL on sprk_matter (old commands present, switch commands without their rule/function). The button rows (controls) were current on all four; commands/rules lag per server.
- **Same as 2026-11-30** (memory: ribbon command cache lag): converged about 5 h after the last import; publish, Publish All, regenerate, client cache clears and identical re-imports did not help, and a re-import restarts the wait. So: no re-import; re-check from ~23:30Z (8 reads + the app feed) before the full run.
- **"Tab" labels are real, not the pane.** The published Matter main form (4fa382f2-..., publishedon 18:25:05Z, i.e. the owner's publish of the pending change that stopped the first pilot) has 51 corrupted labels against our read-only snapshot of 2026-12-03 (`notes/spikes/spike-a/live/matter-form.xml`): all 8 tab labels and 25 section labels blank, 18 cell labels blank or overwritten (People, Organization, Messages, Invoice, Budgets, KPI Assessment, Analyses, report-card subgrids all now "Projects"; Tracking cell "Monitor"). Apart from label text the form is identical to the snapshot (compared with every label blanked: 0 differing lines). The pane shows the platform default "Tab"; the owner's Chrome still has the old form cached and will show the same after a refresh. Not from this project: spike A only wrote to its own copies (`spikeA-go2*.ps1` target 4e939b06-.../b132b039-..., deleted after). Author unknown (component layer shows only Active).
- **Fix ready, not run** (needs the owner's go): `notes/matter-form-labels/Restore-MatterFormLabels.ps1` puts the 51 labels back from the snapshot (stops if any live label has no counterpart), patches formxml, publishes sprk_matter only. Dry run: 51 to restore. The SpaarkeMaster source copy already has the right labels.

## Matter form label restore (owner "Yes, restore them", 2026-12-04; uac-r2 "clear")
- Before: read-only check, no other unpublished form or view on sprk_matter (5 forms, 9 views). uac-r2's condition: change only label text; diff form libraries, events and controls before/after. Added to the script (whole document compared with all labels blanked, plus the library/handler/control inventory).
- Ran `Restore-MatterFormLabels.ps1 -Apply` 18:57:47Z: PATCH formxml + PublishXml sprk_matter only. Planned write and published result both: 8 libraries same, 10 handlers -> 10, 60 controls -> 60, 0 non-label lines differ. The script's single read right after publishing still showed the old 51 labels (a lagging server); three re-reads a minute later: 0 labels to restore. The script now re-reads up to 6 times.
- No `sprk_issecure` / `sprk_accesspermission` control is on this form (before or after); uac-r2's access scripts are the `assignedaccess_postsave.js` and `accessstatus_banner.js` libraries + OnLoad handlers, unchanged.
- Browser pane (Matter record, reloaded ~19:05Z): tabs read OVERVIEW | PROJECTS | CONTACTS | EMAIL & MESSAGES | BILLING | REPORT CARD | Analyses (first reload still showed "Tab" from the client cache).
- uac-r2 verifies after the restore (with -EnvironmentUrl): Set-AccessRibbon -Verify -SecureTransitionDeployed 3x PASS; Set-CreatePrivilegeRibbon -Verify 3x PASS; Deploy-SecureChildNewCommands -Verify 3x all checks passed. Reported to uac-r2 with the library/handler/control diff; slot released.

## Regenerate ribbon metadata fixed the server side (owner ran it in Chrome ~21:25Z; the pane cannot answer its confirm())
- Before (20:41Z, after the owner's Publish All): stored rows correct (ribbondiffs 9 switch rows + 37 hides, ribboncommands 3, ribbonrules 1, no ThemeMenu rows), but the app feed still had the pre-import Matter ribbon and entity reads were mixed.
- After (21:43Z): app feed Matter ribbons rebuilt (versions 33928503-06): switch on Form and HomePageGrid (7 commands, 22 layout hits each), none on subgrids, no ThemeMenu. `-Verify -BeforeList` 6/6 PASS (entity + application).
- The overall MetadataVersion did NOT move (33927594), so a browser that already cached the app's ribbon keeps the old one: the pane, reloaded, still showed no switch. Needs a browser cache clear (or a private window).
- **Procedure change for the 106-table run: after the import, run Command Checker > Regenerate ribbon metadata (owner, in a real browser), wait for RibbonMetadataGeneration to complete (~15 min), then verify the app feed, then clear browser caches.** Scoped publish and Publish All alone do not rebuild the app feed.

## Browser check, Matter pilot (in-app browser pane, after clearing its IndexedDB + Cache Storage for the site; 1700x1000)
- Main form bar: Save, Delete, Refresh, Create Event, Create Project, Create To Do, Find Similar, Playbook Library, Summarize Files; More commands: Upload Documents, New Matter, Navigator, Push Updates to Related Records, **Dark Mode** (flyout Light / Dark), Access, Word Templates, Run Report. Check Access, Add to Queue, Queue Item Details hidden as planned. Playbook Library and the Create grouping remain: held rows (#3642/#3645).
- Dark: page reloaded with `flags=themeOption=darkmode`, localStorage `spaarke-theme=dark`, dark render. Light: flag removed, `spaarke-theme=light`, light render.
- List view bar: New Matter, Delete, Show Chart, Refresh, Navigator, **Dark Mode**, Run Report, Excel Templates; no old ThemeMenu. Subgrids: no switch (app feed).
- Before the cache clear the same pane showed the old bar: browsers need a cache clear (or private window) after Regenerate ribbon metadata.
- Matter pilot is DONE on dev. Next: owner go for the other 106 tables, with the new step (import, owner runs Regenerate ribbon metadata, verify app feed, clear browser caches).
## Full run, re-export and close (2026-12-06 .. 2026-12-08)

Every dev write after the pilot, each with the owner's go given in this session before it ran (details in the 2026-12-06/07 checkpoints of `current-task.md` and the logs named):

| Write | Owner go | Result |
|---|---|---|
| ts6: decision 11 (#3642) on all 107 tables | given before the run, 2026-12-06 | `C:\tmp\ts6-apply.log` APPLIED and VERIFIED, exit 0, 17:00:38Z |
| sprk_ThemeMenu.js (dialog resume), ts7 PrimaryControl import, Console `sprk_spaarkeai` | "Yes, deploy all three", 2026-12-06 | ts7 APPLIED and VERIFIED 17:20–17:47Z; web resource and Console byte-checked |
| ts8 (flyout Sequence) import + `-PublishOnly` resume | owner batch go, 2026-12-06 | imported 20:23–20:41Z; publish resumed 21:35–21:55Z (107 entities); fix 2913bec2ad, #3837 |
| Console redeploy after an overwrite | owner go, 2026-12-07 03:53Z | dev copy verified; owner hand check passed |
| Regenerate ribbon metadata | run by the owner, 2026-12-07 02:58Z | app feed rebuilt |

Every write went to dev (`spaarkedev1`) only. uac-r2 cleared each import before and after (Access `-Verify` x3 PASS); field-mapping-r1's New move ran in its own session with its own go.

### Acceptance criteria

| # | Criterion | Evidence | Result |
|---|---|---|---|
| 1 | Go recorded per write | Table above; pilot steps 3 and 5 above | Met |
| 2 | `-Verify -BeforeList` exits 0 on dev | `C:\tmp\ts8-verify3.log` 03:15:35–03:17:17Z after the Regenerate: 108 PASS (107 tables + application), 0 FAIL, "VERIFY PASSED", exit 0 | Met |
| 3 | Switch on view and main form of sprk_matter, sprk_document, sprk_budget, sprk_organization, contact | Same log: each "one switch on the HomepageGrid and Form bars"; browser read of MAT-000032 and PRJ-000045 | Met |
| 4 | Negative: no subgrid switch; global action gone | Same log: "none on a SubGrid" on every table; "(application): no theme node" | Met |
| 5 | No `sprk.ThemeMenu.` in SpaarkeMaster Entities after the re-export; diff only theme + standard | Re-export merged as #3920 (94a9f81cb2). `git grep -lF "sprk.ThemeMenu."` on master's Entities: 0 files; `sprk.ThemeSwitch.`: 107. Diff: theme nodes, standard entries (hides, icons, placements, decision 11 removals), plus two already-live dev changes master lacked: field-mapping-r1's New placement and uac-r2's Access icons (#3749). Every same-id change was checked node by node (#3920 body) | Met (with those two noted) |
| 6 | Mirror `sprk_ThemeMenu.js` equal | `git diff` of the two paths on master b7d4725341: no difference | Met |
| 7 | Negative: no non-dev write, none without a go | Table above | Met |

Tests on the merged source: Set-ThemeSwitchRibbon 255 passed, 0 failed; Publish-SolutionComponents 103/103; Test-NativeCreateSurfaces 57/57 (field-mapping-r1 re-ran on master: 57/57 and SecureChildNewCommandAgreement 19/19); SpaarkePackageScope 47/47 (Pester 3.4); ArchTests 76/76. Task 041 closed 2026-12-08.

Carried out of 041 (owner decisions, not criteria): Show Chart on Matter, Navigator on Event/Document/To Do/Communication, Document double Refresh (#3644), Report Card Refresh before Show Chart, unsaved-edit warning on a theme switch; duplicate ribbon-file clean-up; closing #3641/#3642/#3644.
