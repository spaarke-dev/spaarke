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
