# Review B — "Theme" flyout command (sprk_ThemeMenu.js): where it is, where it is missing

Read-only review, 2026-11-29. Repo: `C:\code_files\spaarke-worktrees\confident-yonath-8d87df` (branch `claude/confident-yonath-8d87df`).
Live checks: read-only GETs against dev `https://spaarkedev1.crm.dynamics.com/api/data/v9.2` using the existing `az account get-access-token` login (no new credentials, no writes).
Labels: **VERIFIED** = read in code and/or confirmed live on dev. **SUSPECTED** = inferred, not proven.

## Summary

- The flyout is deployed **per entity**, on **11 tables only** (one of them, `sprk_eventtodo`, is retired). Every other table in the apps — about 80 sitemap tables in Matter Management alone — has no Theme command on its form or grid.
- `sprk_matter` and `sprk_document` have it on the **home grid only, not on the form**. r2's design recorded both as "HomepageGrid + Form" already done, so no task ever added the form location.
- No table has it on a **subgrid** command bar.
- r2's ribbon work (tasks 020/021/022) **was merged and was deployed to dev on 2026-03-31**. Task 042's ⚠️ and the README's "pending deployment" are stale.
- The "missing entity" that blocked 042 is `sprk_eventtype`: that table does not exist (404 on dev); the real table is `sprk_eventtype_ref`. It was fixed on dev by hand; the repo source was never corrected.
- A global (Application Ribbon) Theme flyout already exists on dev, at a location that does not show on entity forms/grids, and it is not in source control.
- Full-page code pages have no command bar. Only standalone LegalWorkspace and the external SPA have an in-page theme toggle; the Spaarke Console (the app's landing page) has none.

## 1. Ribbon definitions that reference sprk_ThemeMenu

| # | File | Entity / scope | Location(s) | Command ids | Rules | Deployed? |
|---|---|---|---|---|---|---|
| R1 | `infrastructure/dataverse/ribbon/ThemeMenuRibbons/Other/Customizations.xml` (426 lines) + `Other/Solution.xml:57-66` | sprk_Project, sprk_Invoice, sprk_Event, sprk_WorkAssignment, sprk_AnalysisPlaybook, sprk_AnalysisOutput, sprk_Communication, **sprk_EventType** (wrong name) | `Mscrm.HomepageGrid.<e>.MainTab.Actions.Controls._children` + `Mscrm.Form.<e>.MainTab.Actions.Controls._children`, Sequence 900 (lines 13/28, 64/79, 115/130, 166/181, 217/232, 268/283, 319/334, 370/385) | `sprk.ThemeMenu.<Entity>.Command` / `.SetAuto` / `.SetLight` / `.SetDark` | EnableRule `sprk.ThemeMenu.<Entity>.EnableRule` = CustomRule `Spaarke.Theme.isEnabled` in `$webresource:sprk_ThemeMenu.js`; no DisplayRules | Solution `ThemeMenuRibbons` 2.0.0.0 is on dev, modifiedon 2026-03-31T05:49Z. Live content differs from source: live has `sprk_eventtype_ref` and still has `sprk_eventtodo`. No deploy script packs this folder (only `scripts/Export-ThemeRibbon.ps1`, an export). |
| R2 | `infrastructure/dataverse/ribbon/MatterRibbons/Entities/sprk_Matter/RibbonDiff.xml:31` | sprk_matter | HomepageGrid only | `sprk.ThemeMenu.Matter.*` | same pattern | Live: HomepageGrid only, Sequence 0 (source says 900) |
| R3 | `infrastructure/dataverse/ribbon/DocumentRibbons/Entities/sprk_Document/RibbonDiff.xml:30` | sprk_document | HomepageGrid only | `sprk.ThemeMenu.*` (no entity segment) | same pattern | Live: HomepageGrid only |
| R4 | `infrastructure/dataverse/ribbon/WorkAssignmentRibbons/Entities/sprk_workassignment/RibbonDiff.xml:20,35` | sprk_workassignment | HomepageGrid + Form | `sprk.ThemeMenu.WorkAssignment.*` | same | Live: both (duplicate of R1's block for this table) |
| R5 | `infrastructure/dataverse/ribbon/sprk_ThemeMenuRibbon.xml:28-30` | Application Ribbon template (r1) | `Mscrm.GlobalTab.MainTab.More._children` | `sprk.ThemeMenu.FlyoutCommand` | — | Not deployed as written. See finding 5 for what is live. |
| R6 | `src/dataverse/solutions/SpaarkeMaster/Entities/*/RibbonDiff.xml` (11 files: sprk_Matter:61, sprk_Document:85, sprk_Project, sprk_Invoice, sprk_Event, sprk_WorkAssignment, sprk_Communication, sprk_analysisplaybook, sprk_analysisoutput, sprk_EventType_Ref:4,19, sprk_EventToDo:4,19) | export of dev | as live | as live | as live | Exported from dev 2026-10-08 (`65eb1cb2b2`, SpaarkeMaster 1.2.0.0). Matches the live `ribbondiffs` query exactly. |
| R7 | `src/solutions/spaarke_insights/Entities/sprk_Matter/RibbonDiff.xml:23`, `src/solutions/EventCommands/solution export/customizations.xml:114` | sprk_matter, sprk_event | HomepageGrid | older copies | — | Stale export copies |

Approach used: **per entity**. `SpaarkeMaster/Other/Customizations.xml` carries no application-level `RibbonDiffXml`.

Live `ribbondiffs` (difftype 0, diffid contains `ThemeMenu`) — 21 rows, VERIFIED:

```
(application)        sprk.Global.ThemeMenu.FlyoutAnchor.CustomAction   Mscrm.GlobalTab.ApplicationCommon.Controls._children
sprk_analysisoutput  ...AnalysisOutput.CustomAction / .Form.CustomAction   HomepageGrid + Form
sprk_analysisplaybook ...AnalysisPlaybook...                            HomepageGrid + Form
sprk_communication   ...Communication...                                HomepageGrid + Form
sprk_document        sprk.ThemeMenu.FlyoutAnchor.CustomAction           HomepageGrid only
sprk_event           ...Event...                                        HomepageGrid + Form
sprk_eventtodo       ...EventTodo...                                    HomepageGrid + Form
sprk_eventtype_ref   ...EventType...                                    HomepageGrid + Form
sprk_invoice         ...Invoice...                                      HomepageGrid + Form
sprk_matter          sprk.ThemeMenu.Matter.FlyoutAnchor.CustomAction    HomepageGrid only
sprk_project         ...Project...                                      HomepageGrid + Form
sprk_workassignment  ...WorkAssignment...                               HomepageGrid + Form
```

## 2. Matrix — entity × command bar

App legend: MM = Spaarke Matter Management (`sprk_MatterManagement`), AI = Spaarke AI Setup, Adm = Spaarke Administration, Doc = Spaarke Document Management. Sitemaps read from `src/dataverse/solutions/SpaarkeMaster/AppModuleSiteMaps/*/AppModuleSiteMap.xml` (the 2026-10-08 export; dev is now SpaarkeMaster 1.3.3.0, so a few newer sitemap entries may be absent — the ribbon column is from the live query and is current).

### Tables that have the flyout (VERIFIED live + `SpaarkeMaster/Entities/<e>/RibbonDiff.xml`)

| Entity | Apps | Main form | Home grid | Subgrid |
|---|---|---|---|---|
| `sprk_matter` | MM, Doc | **NO** | YES | no |
| `sprk_document` | MM, Doc | **NO** | YES | no |
| `sprk_project` | MM, Doc | YES | YES | no |
| `sprk_invoice` | MM | YES | YES | no |
| `sprk_workassignment` | MM | YES | YES | no |
| `sprk_communication` | MM, AI | YES | YES | no |
| `sprk_analysisplaybook` | MM, AI | YES | YES | no |
| `sprk_analysisoutput` | MM, AI | YES | YES | no |
| `sprk_eventtype_ref` | MM | YES | YES | no |
| `sprk_event` | AI (not in the MM sitemap) | YES | YES | no |
| `sprk_eventtodo` | none (retired by smart-todo-r3; table still exists on dev) | YES | YES | no |

### Tables with NO flyout on form, home grid or subgrid (VERIFIED: no `ThemeMenu` ribbondiff row live; no reference in their `RibbonDiff.xml`)

In the Matter Management sitemap (80):
`sprk_servicerequest`, `sprk_organization`, `contact`, `sprk_analysis`, `sprk_budget`, `sprk_billingevent`, `sprk_billingexport`, `sprk_invoiceapproval`, `sprk_invoicecorrection`, `sprk_invoicesubmission`, `sprk_ebillingsetting`, `sprk_ebillingoverride`, `sprk_ratecard`, `sprk_ratecardrate`, `sprk_timekeeper`, `sprk_signal`, `sprk_spendsignal`, `sprk_spendsnapshot`, `sprk_reportcard`, `sprk_communicationaccount`, `sprk_communicationthread`, `sprk_externalrecordaccess`, `sprk_noaccessentry`, `sprk_registrationrequest`, `sprk_userprofile`, `sprk_userpreferences`, `sprk_workspacelayout`, `sprk_container`, `sprk_speenvironment`, `sprk_speauditlog`, `sprk_specontainertypeconfig`, `sprk_dataverseenvironment`, `sprk_eventset`, `sprk_fieldmappingprofile`, `sprk_fieldmappingrule`, `sprk_gridconfiguration`, `sprk_chartdefinition`, `sprk_charttype`, `sprk_reportingentity`, `sprk_reportingview`, `sprk_approlemodulemap`, `sprk_agreementtype`, `sprk_triagecategory`, `sprk_workoffice`, `sprk_mattertype_ref`, `sprk_mattersubtype_ref`, `sprk_organizationtype_ref`, `sprk_practicearea_ref`, `sprk_projecttype_ref`, `sprk_recordtype_ref`, `sprk_usertype_ref`, `sprk_analysisaction`, `sprk_analysisactiontype`, `sprk_analysisskill`, `sprk_analysisknowledge`, `sprk_analysistool`, `sprk_analysisemailmetadata`, `sprk_playbooknode`, `sprk_playbooknoderun`, `sprk_playbookrun`, `sprk_aimodeldeployment`, `sprk_aichatcontextmap`, `sprk_aisearchindex`, `sprk_aipersona`, `sprk_emailartifact`, `sprk_emailsaverule`, `sprk_emailupdatefield`, plus platform tables `businessunit`, `systemuser`, `team`, `teamtemplate`, `template`, `documenttemplate`, `organization`, `environmentvariabledefinition`, `environmentvariablevalue`, `msdyn_aimodel`, `msdyn_aimodelcatalog`, `savedqueryvisualization`, `userqueryvisualization`.

Only in the other apps (26): `sprk_todo` (AI), `sprk_ruleset` (Adm), `sprk_billingcodeset` (Adm), `sprk_documenttype` / `sprk_documenttype_ref` / `sprk_contacttype_ref` / `sprk_practicearea_documenttype` (Adm), `sharepointdocumentlocation` (Adm), `appnotification` (AI), and the AI Setup tables `sprk_aiactiontype`, `sprk_aichatmessage`, `sprk_aichatsummary`, `sprk_aiknowledgedeployment`, `sprk_aiknowledgesource`, `sprk_aiknowledgetype`, `sprk_aioutputtype`, `sprk_airetrievalmode`, `sprk_aiskilltype`, `sprk_aitooltype`, `sprk_aitopicregistry`, `sprk_analysischatmessage`, `sprk_analysisdeliverytype`, `sprk_outputtypes`, `sprk_playbookconsumer`, `sprk_precedent`, `sprk_processingjob`.

Not in any sitemap but with main forms reached from subgrids/lookups (38, none has the flyout), the user-facing ones: `sprk_kpiassessment`, `sprk_memo`, `sprk_budgetbucket`, `sprk_budgetrevision`, `sprk_agreement`, `sprk_contactorganization`, `sprk_communicationattachment`, `sprk_communicationparticipant`, `sprk_decisionrecord`, `sprk_procedure`, `sprk_procedureversion`, `sprk_procedureassignment`, `sprk_policy`, `sprk_policyversion`, `sprk_billingcode`, `sprk_assignedaccess`, `sprk_report`.

Subgrid: **no table** has a `Mscrm.SubGrid.*` Theme action (VERIFIED: live rows carry only HomepageGrid and Form tab ids).

## 3. Full-page code pages

Full-page web resources have no entity command bar, so the ribbon flyout cannot appear on them.

| Page | In-page theme control? | Evidence |
|---|---|---|
| Spaarke Console `sprk_spaarkeai` (MM landing page) | **No** | `src/solutions/SpaarkeAi/src/App.tsx:79-83` — "SpaarkeAi has no pre-existing appearance/settings surface (ThemeToggle lives only in LegalWorkspace's standalone PageHeader)"; only `DisplaySizeMenu` is hosted |
| LegalWorkspace standalone | Yes — `<ThemeToggle />` | `src/solutions/LegalWorkspace/src/components/Shell/PageHeader.tsx:251` |
| LegalWorkspace embedded in the Console | No (header skipped when `embedded`) | `LegalWorkspaceApp.tsx:41-51`, `PageHeader.tsx:247-249` |
| EventsPage, Reporting, SmartTodo, EmailPage, DailyBriefing, AllDocuments, SpeAdminApp, RuleReview, CommunicationReconciliation, semantic search | No | grep of `src/solutions/*/src` for `ThemeToggle` / `setUserThemePreference` finds LegalWorkspace only |
| External SPA | Yes — `<ThemeToggle />` | `src/client/external-spa/src/components/AppHeader.tsx:159` |

These pages read the theme (`resolveCodePageTheme`, `setupCodePageThemeListener`) but cannot change it. A user must go to one of the 11 tables in section 2 to change theme. (VERIFIED)

## 4. Findings

**F1 — VERIFIED. Matter and Document forms have no Theme flyout.**
Evidence: live rows for `sprk_matter` / `sprk_document` are HomepageGrid only; `SpaarkeMaster/Entities/sprk_Matter/RibbonDiff.xml:61`, `sprk_Document/RibbonDiff.xml:85`; `infrastructure/dataverse/ribbon/MatterRibbons/Entities/sprk_Matter/RibbonDiff.xml:31`, `DocumentRibbons/.../RibbonDiff.xml:30`.
Cause: `projects/spaarke-mda-darkmode-theme-r2/design.md` §L states `sprk_matter` and `sprk_document` are "HomepageGrid + Form ✅". That was wrong, so task 021 covered only project/invoice/event.
Intent broken: README graduation criterion "Theme flyout on ALL entity forms and grids"; 042 acceptance "Theme flyout visible on all entities".
Fix: covered by F3's global command; if staying per-entity, add `Mscrm.Form.sprk_matter…` / `Mscrm.Form.sprk_document…` actions through the live-merge procedure used by `AccessRibbons/Merge-AccessRibbon.ps1` (these two ribbons hold 15 and 19 other actions; a blind import would drop them).
Owner: theme-r2 owner (project #1224).

**F2 — VERIFIED. About 80 Matter Management sitemap tables, and every table added since March 2026, have no Theme flyout.**
Evidence: section 2. r2 scope (spec.md:77, FR-09) named six tables only. Tables created later (ebilling: `sprk_billingevent`, `sprk_billingexport`, `sprk_invoiceapproval`, `sprk_ratecard`…; `sprk_todo`; `sprk_servicerequest`; `sprk_budget`; `sprk_kpiassessment`; `sprk_reportcard`; `sprk_organization`; `contact`) were never added, because nothing enforces `docs/architecture/ui-dialog-shell-architecture.md:148` ("Every main entity needs the Theme menu ribbon").
Intent broken: same criterion as F1; that doc rule is prose only.
Side effect (SUSPECTED): `Spaarke.Theme.isEnabled` is also the hook that re-applies the stored theme on page load (`src/client/webresources/js/sprk_ThemeMenu.js:92-96`, `init` at 102-131). On a table without the flyout, a deep link or fresh tab does not get the dark-mode URL flag re-applied.
Fix: F3.
Owner: theme-r2 owner.

**F3 — Proposed fix: one Application Ribbon command instead of per-entity copies.**
Put the flyout in the Application Ribbon with entity-template locations:
`Mscrm.Form.{!EntityLogicalName}.MainTab.Actions.Controls._children`, `Mscrm.HomepageGrid.{!EntityLogicalName}.MainTab.Actions.Controls._children`, and (if wanted) `Mscrm.SubGrid.{!EntityLogicalName}.MainTab.Actions.Controls._children`. One command set (`sprk.Global.ThemeMenu.*`), one enable rule, every current and future table, platform tables included. Then remove the 11 per-entity copies in the same change, or every one of those tables shows two Theme flyouts. Keep the new action in source control with a dry-run / -Apply / -Verify script like `CreatePrivilegeRibbons/Set-CreatePrivilegeRibbon.ps1`.
Trade-offs to decide: (a) whether to include SubGrid (it adds an item to every subgrid's overflow; home grid + form is enough for reach); (b) the enable rule then runs `Spaarke.Theme.init()` on every table's ribbon load — that is the existing design, now universal.
The template-location behaviour is standard Application Ribbon practice, but that it renders on every Spaarke form/grid in the unified interface is SUSPECTED until tried on dev with one test table.
Enforcement ladder: this replaces a prose rule with a single definition; add a `-Verify` check that no per-entity `sprk.ThemeMenu.*` rows remain.
Owner: theme-r2 owner; ribbon deploys on dev go through the current ribbon gate (uac-r2 owns `AccessRibbons` merge tooling).

**F4 — VERIFIED. No subgrid has the flyout.** Not in r2 scope (design §L lists Form and HomepageGrid only), so not a regression. Decide under F3(a).

**F5 — VERIFIED. A global Theme flyout exists on dev, at a location that does not reach entity pages, and is not in the repo.**
Evidence: live `sprk.Global.ThemeMenu.FlyoutAnchor.CustomAction`, `Location="Mscrm.GlobalTab.ApplicationCommon.Controls._children"`, label "Auto (follows system)". `grep -r "sprk.Global.ThemeMenu"` over the repo: no file. Solution `ApplicationRibbon` 1.3.0.1 (modified 2026-08-14) exists on dev; the template `infrastructure/dataverse/ribbon/sprk_ThemeMenuRibbon.xml:29` names a different location (`Mscrm.GlobalTab.MainTab.More._children`).
That this location renders nowhere useful in the unified interface is SUSPECTED (consistent with the owner's report and with the project having fallen back to per-entity copies).
Intent broken: CLAUDE.md §2 (code is the source of truth) — live ribbon with no source.
Fix: F3 replaces it; export the `ApplicationRibbon` solution into source first.
Owner: theme-r2 owner.

**F6 — VERIFIED. r2 ribbon changes were merged and deployed; the project status is stale.**
Evidence: commit `39458007b7` (2026-03-30) on master carries 020/021/022; dev solution `ThemeMenuRibbons` 2.0.0.0 modifiedon 2026-03-31T05:49:13Z; live rows include all Form locations from 021 and the 020 tables. `tasks/TASK-INDEX.md:9` ("042 — ribbon deploy blocked by missing entity"), `current-task.md` ("Active Task: 042 … not-started"), `README.md` ("Code Complete (pending deployment)", all criteria unchecked) do not reflect that. 090 is marked ✅ although it depends on 042.
Fix: update the three files to the real state, with F1/F2 recorded as the open gap.
Owner: theme-r2 owner.

**F7 — VERIFIED. The "missing entity" is `sprk_eventtype`; source still has the wrong name.**
Evidence: `ThemeMenuRibbons/Other/Customizations.xml:362,370,385` and `Solution.xml:65` use `sprk_EventType` / `sprk_eventtype`; dev `EntityDefinitions(LogicalName='sprk_eventtype')` → 404, `sprk_eventtype_ref` → 200; the live solution's root components and ribbon rows use `sprk_eventtype_ref`. Importing the source as written fails again.
Fix: correct the source, or delete the block under F3.
Owner: theme-r2 owner.

**F8 — VERIFIED. Source and dev disagree on `sprk_eventtodo`.**
Evidence: smart-todo-r3 removed the block from source (`e328beafb1`, `projects/smart-todo-decoupling-r3/notes/task-005-schema-cut.md:26-27`); dev still has the table (200), both ribbon actions, and the solution root component ("Dataverse cleanup partial", same note line 31). The replacement table `sprk_todo` has no flyout.
Fix: finish the r3 cleanup on dev (owner-approved delete), or drop under F3.
Owner: smart-todo-r3 owner.

**F9 — VERIFIED. Label drift: three flyouts still say "Auto (follows system)".**
Evidence: live LocLabels `sprk.ThemeMenu.Matter.Auto.LabelText` and `sprk.ThemeMenu.Auto.LabelText` (document) = "Auto (follows system)"; `SpaarkeMaster/Entities/sprk_Matter/RibbonDiff.xml:673`, `sprk_Document/RibbonDiff.xml:758`; the global action in F5. Task 022 changed the `infrastructure/` copies, which were never imported for these two tables.
Intent broken: 022 acceptance "No ribbon XML contains 'follows system'"; ADR-021 (OS preference is not consulted, so the label is false).
Fix: F3, or a live-merge label fix for the two tables.
Owner: theme-r2 owner.

**F10 — VERIFIED. No drift in sprk_ThemeMenu.js.**
`src/client/webresources/js/sprk_ThemeMenu.js` = `src/dataverse/solutions/SpaarkeMaster/WebResources/sprk_ThemeMenu.js` (byte-identical) = live dev content (identical ignoring line endings). Live `modifiedon` 2026-11-27T21:19:55Z for the JS and all five icons — a re-stamp by the SpaarkeMaster 1.3.3.0 import of that date, content unchanged.

**F11 — VERIFIED. The Console and other full-page code pages have no way to change theme.**
Evidence: section 3. F3 does not help here (no command bar on a full-page web resource).
Intent: README criterion "Theme changes render consistently across all surfaces" is met for reading; there is no stated requirement for an in-page control, so this is a gap to decide, not a broken rule.
Fix: host the shared `ThemeToggle` next to `DisplaySizeMenu` in the Console's scale bar (`src/solutions/SpaarkeAi/src/App.tsx:79-90`); it already persists through `themeStorage`.
Owner: Console (SpaarkeAi) owner — `src/solutions/SpaarkeAi/**` is a hot path (CLAUDE.md §10).

**F12 — VERIFIED. Three sources for the same ribbon, none authoritative.**
`infrastructure/dataverse/ribbon/ThemeMenuRibbons` (wrong entity name, 8 tables), `infrastructure/.../WorkAssignmentRibbons` (duplicate block), `SpaarkeMaster/Entities/*/RibbonDiff.xml` (export of live, 11 tables), plus stale copies in `src/solutions/spaarke_insights` and `src/solutions/EventCommands/solution export`. `infrastructure/dataverse/ribbon/AccessRibbons/README.md:138-142` already records that entity ribbons are spread over several solutions and an import must start from what is live.
Fix: F3 leaves one definition; delete the stale copies.

## 5. Read-only queries used (re-runnable)

```
GET /webresourceset?$select=name,modifiedon,createdon&$filter=startswith(name,'sprk_Theme')
GET /webresourceset(dd0777e3-19d2-f011-8543-0022482a47f5)?$select=content,modifiedon
GET /ribbondiffs?$filter=contains(diffid,'ThemeMenu') and difftype eq 0
GET /ribbondiffs?$select=diffid,entity,rdx,difftype&$filter=contains(diffid,'ThemeMenu') and contains(diffid,'Auto.LabelText')
GET /ribbondiffs?$select=diffid,rdx&$filter=contains(diffid,'sprk.Global')
GET /solutions?$select=uniquename,version,modifiedon,installedon&$filter=contains(uniquename,'Ribbon') or uniquename eq 'SpaarkeMaster'
GET /solutioncomponents?$filter=_solutionid_value eq c4fe38fe-47ab-4aa8-9712-6a1785562642
GET /EntityDefinitions(LogicalName='sprk_eventtype')?$select=LogicalName      -> 404
```

Not checked: how each action renders in the browser (no UI session), and the test/prod orgs. A browser look at one Matter form, one Budget form and the Console would confirm F1, F2, F5 and F11 visually.
