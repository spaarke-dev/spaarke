# Task 700 - DEV apply plan (runbook for the owner to approve)

Prepared 2026-12-09 by a read-only pass. **Nothing was changed on DEV or any environment.** Everything below marked "observed" was read on 2026-12-09 from `spaarkedev1` (Dataverse metadata and rows, count only), the DEV App Service settings (three keys only) and the DEV storage account (container list, role check, ARM what-if). No `-Apply`, no deploy, no secret read. Nothing was committed.

How each observation was made (so you can repeat it): `-PlanOnly` makes no connection. `-WhatIf` of the four rules schema scripts was read from the script source first: every write call sits behind the `$DryRun` guard, and the mode prints "WhatIf run: nothing was written." The scripts authenticate as the operator's own `az` identity (`az account get-access-token --resource https://spaarkedev1.crm.dynamics.com`); signed in as the owner's account. Environment URL: `https://spaarkedev1.crm.dynamics.com` (the default in every script; also `config/environments.json` `dev.dataverseUrl`). Solution the changes land in: `SpaarkeMaster` (observed: unmanaged v1.3.7.0).

All commands run from `C:\code_files\spaarke-wt-spaarke-rules-engine-r1` in `pwsh`.

## 0. Decisions and blockers to settle BEFORE step 1

| # | Item | Why it blocks | Recommendation |
|---|---|---|---|
| B1 | **`sprk_jobtype` option 8 is already taken on DEV** by "Onboarding stage" (data-onboarding-r1). Task 401's `ProcessingJobType.RulesEvaluation = 8` collides. Observed options: 0 Document Save, 1 Email Save, 2 Share Links, 3 Quick Create, 4 Profile Summary, 5 Indexing, 6 Deep Analysis, 7 Intake run, 8 Onboarding stage. | Inserting "Rules evaluation" at 8 would be refused (value taken); writing a run with 8 would record it as an Onboarding stage row that onboarding's readers pick up. | Use **9**. Needs a one-line change in `src/.../Models/ProcessingJob.cs` and `RunRecorder` tests/docs (task 401 owner; I did not touch src), and a note to data-onboarding-r1 that 9 is ours. |
| B2 | **No script owns the `sprk_jobtype` option.** `Add-ProcessingJobIntakeRunColumns.ps1` inserts only 7; the onboarding script (branch `work/spaarke-data-onboarding-r1`, `Setup-OnboardingBatchSchema.ps1`) inserts only 8. | Step 5 has nothing to run. | Write `scripts/rules/Deploy-RulesProcessingJobType.ps1` (modes `-PlanOnly/-WhatIf/-Apply/-Verify`, copy `Add-IntakeRunJobType` from `scripts/Add-ProcessingJobIntakeRunColumns.ps1:265`, value parameter default 9, exit 2 on label/value conflict). The alternative is one `InsertOptionValue` call with the owner's yes, but it would leave no repeatable record. |
| B3 | **No "Docketing administrator" security role exists on DEV.** Observed roles with Admin/Rule/Docket in the name: Approvals Administrator, Billing Rule Reader, Spaarke Access Administrator, Spaarke AI Analysis Admin, Spaarke Billing Administrator, Spaarke IP Administrator, Spaarke Ontology Administrator, Spaarke Reporting Access Admin, System Administrator. Task 303's data-model doc and the POML want "Docketing administrator: Org-depth Read on `sprk_rulesimulation`". | The role change in the POML prompt cannot be applied as written. | Not needed for the first slice (nothing reads `sprk_rulesimulation` before 414/418). Decide: new role in SpaarkeMaster, or grant to "Spaarke IP Administrator". Task 418's "docketing-admin marker" is a policy-store marker (not a role) and belongs to 418. |
| B4 | **DEV BFF runs `ASPNETCORE_ENVIRONMENT=Production`** (observed). The fixture fact reader serves only Development/Testing, so any `rules.evaluate` run ends Failed `rules.facts.not_configured`. See "IP facts" below. | Evaluation (401/402) cannot run on DEV as configured. Import (210) and the catalog sync (301) are unaffected. | Owner decision, options at the end. |
| B5 | **`scripts/check-dataverse-columns.ps1` is not a read-back for this work**: it is hard-coded to `sprk_document` columns `sprk_email*`. POML step 3 cannot be satisfied with it. | Acceptance "read-back shows every new column". | Use each script's `-Verify` (read-only, exit 0/1, names every gap) as the read-back. |
| B6 | **`Check-SprkEventTodoFieldDeps.ps1` / `Check-SprkEventFormViewDeps.ps1` check the four removed to-do fields**, not the new columns. Observed now: both exit 0 (the four fields are already gone from DEV; 12 forms, 1 user query, 0 charts on `sprk_event`, no references). The new columns are placed on no form or view, so they pass trivially. | POML step 4 adds little. | Run them once after step 1 (they are read-only GETs), record the pass, and do not pretend they prove the new columns. |
| B7 | Q-301-1 (owner question): after the full-release import about 1,600 more active `sprk_eventtype_ref` rows exist (DEV has 17 now), and the external event-type reads page 200 / throw over 5,000 / probe AppendTo per active type. | Must be settled before the full-draft import (702), not before 700. | See `owner-questions.md` line 72. |

## What is already on DEV (observed 2026-12-09)

- None of the 300/301/302/303 items exist yet. `-WhatIf` reports: 300 creates 22 (20 columns, alternate key `sprk_event_intentkey`, option `sprk_source`=5); 301 creates 6; 302 creates 22 (2 options, 6 columns, 2 field-security profiles, 12 field permissions) and secures 6 columns; 303 creates 25 (table + 16 columns, purposes 100000005/6, 2 lookups on `sprk_storedfile`, 4 field permissions) and secures 2 columns. Nothing skipped, nothing in conflict, exit 0 for all four.
- Prerequisites present: `sprk_storedfilepurpose` = 100000000 Procedure source .. 100000004 Import report (so 303 will not refuse); global choice `sprk_policydomain` already has 100000002 Docketing; `sprk_ruleset.sprk_scope` = 100000000..100000003 (Official absent); `sprk_policyversion.sprk_ruletype` = 100000000..100000016 (no reserved 17-21 rows); `sprk_event.sprk_source` = 0..3 (4 Migration not yet applied on DEV); no alternate keys on `sprk_event`; the uac-r2 profile pair "Spaarke BFF-Managed Field Readers/Writers" exists (303 reuses it); the rules engine profile pair does not (302 creates it: writer members `mi-bff-api-dev` and `SDAP-BFF-SPE-API`, reader on 7 business-unit default teams, 1 reserved unit's team left out).
- Row counts: `sprk_ruleset` 0, `sprk_policy` 9 (0 in domain Docketing), `sprk_policyversion` 12, `sprk_eventtype_ref` 17 (all active, hand-maintained: WRK, ACTN, TASK, REM, MLST, DDLN, NTFC, STCG, ...), `sprk_event` 143, `sprk_storedfile` 21, `sprk_processingjob` 125.
- `sprk_storedfile` has onboarding's `sprk_importbatch` already (so onboarding's schema is live on DEV, consistent with job type 8). Of the columns `StoredFileSchema.ReadColumns` names, only `sprk_ruleset` and `sprk_rulesimulation` are missing (I checked every one of the 18 by metadata read). **A BFF carrying task 210 must not deploy until step 3 has run.**
- Existing field security on `sprk_event`: only `sprk_accesspermission`, `sprk_createdbycontact`, `sprk_createdbyperson` are secured. Profiles on DEV: Integrated Search Provider Profile, Local Identity Credentials, Spaarke Access Marker Writers, Spaarke BFF-Managed Field Readers/Writers, Spaarke Identity Link Readers/Writers, Spaarke IP Inventor Personal Data, Spaarke Ontology Writer Field Writers, Spaarke Ontology Writer Firm Reason Writers, Standing Grant Administrators, System Administrator.
- Storage: account `sprkspaarkedevebillsa` (rg-spaarke-dev) has containers billing-exports, intake-staging, invoice-files, procedures (all private). **`rules-files` is absent.** `Test-EbillingFileStoreRole.ps1` today: role exact (PASS), other blob roles none (PASS), **FAIL: no assignment for `mi-bff-api-dev` on `rules-files`** (exit 1, as the POML predicts). ARM what-if of `ebilling-file-store.bicep` (params below): `Create` rules-files container, `Create` its role assignment; the three existing containers' role assignments `NoChange`; the four `Modify` entries are Azure noise (`properties.type` casing, `allowPermanentDelete`, `defaultEncryptionScope` read-only properties).
- DEV BFF app settings (three keys read): `ASPNETCORE_ENVIRONMENT=Production`, `Ebilling__Enabled=true`, `Ebilling__StoredFileReconcileEnabled=false` (must stay false until the BFF with task 210 is live).
- IP tables **do exist** on DEV (`sprk_ipright`, `sprk_ipfamily`, `sprk_ipownership`, `sprk_iprightlink`, `sprk_ipstage_ref`, `sprk_iplinktype_ref`, `sprk_ipfilingtype_ref`, `sprk_ipclosedreason_ref`, `sprk_ipinventor`, `sprk_ipinventorlink`, `sprk_patentclassification`) but the four core ones hold **0 rows**. The missing piece is code: IP task 061's `IIpFactSource` is not in this branch (only `UnavailableIpFactSource`, which answers "not found" for every right).

## The ordered steps (one live action each; each needs its own owner yes)

Mark: **SLICE** = needed for the vertical slice (DEV BFF with 210/301/305/401/402, then import of `2027.Q1-full-draft`). **LATER** = not needed for the slice.

For every script step the sequence is: `-PlanOnly` (done), `-WhatIf` (done, output above), owner yes, `-Apply`, `-Apply` again (must report created 0), `-Verify` (must exit 0). All scripts are additive and check-then-create; none deletes, renames or retypes. **There is no rollback script for any of them.** Rollback is a manual metadata delete (owner-approved) and is clean because no row is written: new columns hold no data, `sprk_ruleset` has 0 rows, `sprk_rulesimulation` is new. Option values are removable with `DeleteOptionValue` (local choices); the global `sprk_storedfilepurpose` values 100000005/6 are removable while no stored file uses them; profiles and permissions are removable by id.

### 1. Task 300: `sprk_event` engine columns (SLICE)
- Command: `pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -Apply` (twice), then `-Verify`.
- Changes on DEV: `sprk_event` gets 20 optional columns (9 provenance incl. self-lookup `sprk_sourceaction` and Memo `sprk_fieldprovenance`; 4 block; `sprk_completionoutcome`; `sprk_intentkey`; 5 intake incl. lookup `sprk_sourcedocument` -> `sprk_document`), the alternate key `sprk_event_intentkey` on `sprk_intentkey`, and option `sprk_source` = 5 Engine (4 left alone). No row written; none field-secured; no form or view touched. Publish of `sprk_event` only.
- Observed plan: all 22 would be created. Expected after apply: "created 22", second run "created 0".
- Verify: `-Verify` exit 0; confirm the key's `EntityKeyIndexStatus` is `Active` (key indexing is asynchronous; `sprk_event` has 143 rows) via `EntityDefinitions(LogicalName='sprk_event')/Keys?$select=SchemaName,EntityKeyIndexStatus`; then run `Check-SprkEventFormViewDeps.ps1` and `Check-SprkEventTodoFieldDeps.ps1` (see B6).
- Rollback: delete the key first, then the columns (self-lookup relationship `sprk_event_sourceaction` and `sprk_document_event_sourcedocument` go with their columns); delete option 5.

### 2. Task 302: policy-store extensions (SLICE)
- Command: `pwsh scripts/rules/Deploy-RulesPolicyStoreSchema.ps1 -Apply` (twice), then `-Verify`.
- Changes: `sprk_ruleset.sprk_scope` + 100000004 Official; `sprk_policyversion.sprk_ruletype` + 100000022 DocketingSettings (17-21 never inserted); six optional columns on `sprk_ruleset` (`sprk_releaseid`, `sprk_versionlabel`, `sprk_contenthash`, `sprk_schemaversion`, `sprk_appliedon`, lookup `sprk_appliedby` -> systemuser), each field-secured; creates profiles "Spaarke Rules Engine Field Writers" (members `mi-bff-api-dev`, `SDAP-BFF-SPE-API`) and "Spaarke Rules Engine Field Readers" (7 default teams); 12 field permissions. Publish `sprk_ruleset` and `sprk_policyversion`.
- Observed plan: 22 created, 6 "secure"; `sprk_ruleset` is empty so nothing can be masked. The script reverts a column to not secured if a grant fails.
- Verify: `-Verify` exit 0 (fails if the writer profile lacks the read grant, which is the engine's read of the release columns).
- Rollback: remove permissions, un-secure and delete the six columns, delete both profiles, delete the two options. Profile membership is never changed by the script once created.
- Follow-up: sync the six columns and the new profiles into the SpaarkeMaster source (step 10).

### 3. Task 303: `sprk_rulesimulation` + stored-file additions (SLICE; hard gate for the task-210 BFF)
- Command: `pwsh scripts/rules/Deploy-RulesSimulationTable.ps1 -Apply -IncludeStoredFile` (twice), then `-Verify -IncludeStoredFile`. (`-Apply` is refused for any URL but DEV.)
- Changes: new user-owned table `sprk_rulesimulation` with 16 columns (3 choices incl. global `sprk_policydomain`, 4 lookups, 6 counts, `sprk_completedon`, `sprk_createdbyperson`); on `sprk_storedfile`: global choice `sprk_storedfilepurpose` + 100000005 "Rules release bundle", + 100000006 "Rules simulation report", and two field-secured lookups `sprk_ruleset`, `sprk_rulesimulation` (reusing uac-r2's "Spaarke BFF-Managed Field Writers/Readers"; members are never changed). Publish touched tables and the purpose choice.
- Observed plan: 25 created, 2 secured. Pre-flight conflicts: none.
- **Gate:** the BFF carrying task 210 (`StoredFileSchema.ReadColumns` names the two lookups) must not deploy until this step's `-Verify` passes. State this in the uac-r2 DEV deploy request. Note `-Verify` checks the two new lookups only; I confirmed by direct read that the other 16 ReadColumns attributes exist on DEV today, which closes the POML's "must-fire check" for this deploy; the script itself does not check all ReadColumns.
- Ebilling order: run this BEFORE any re-run or `-Verify` of `Deploy-EbillingStoredFileSchema.ps1` (its choice check is exact-match and DEV holds 100000000-4 today). Keep `Ebilling__StoredFileReconcileEnabled=false`.
- Rollback: delete the two secured lookups on `sprk_storedfile` (and their permissions), purposes 100000005/6 (only while unused), then the table. Safe before any BFF with 210 is deployed.

### 4. Task 301: `sprk_eventtype_ref` catalog columns (SLICE; before the first import)
- Command: `pwsh scripts/rules/Deploy-RulesEventTypeSchema.ps1 -Apply` (twice), then `-Verify`.
- Changes: six optional, non-secured columns on `sprk_eventtype_ref`: choice `sprk_catalogkind` (Action type / Task type), `sprk_catalogclass`, `sprk_completionoutcomes` (memo 4000), `sprk_cataloglabel`, `sprk_catalogreleaseid`, `sprk_catalogremovedin`. No backfill: the 17 hand-maintained rows read blank = not catalog-managed. Publish `sprk_eventtype_ref`.
- Observed plan: 6 created. Without them the catalog sync faults on its first read at import (release stays applied; re-post after the apply).
- Verify: `-Verify` exit 0.
- Rollback: delete the six columns (no data until the first import).

### 5. `sprk_jobtype` option "Rules evaluation" (SLICE only if evaluation is in the slice; BLOCKED by B1/B2)
- Command (proposed, script does not exist yet): `pwsh scripts/rules/Deploy-RulesProcessingJobType.ps1 -Apply` (value 9 is fixed in the script). B1/B2 settled: value 9 (8 stays Onboarding stage, data-onboarding-r1 acknowledged); script written. `-PlanOnly` on DEV 2026-12-09: options 0-8 present, WOULD INSERT 9 Rules evaluation.
- Changes: one option on the local choice `new_sprk_processingjob_sprk_jobtype` of `sprk_processingjob` (125 rows, none touched). Publish `sprk_processingjob`.
- Verify: option 9 present with the exact label; `ProcessingJobType.RulesEvaluation` equals it in the deployed build.
- Rollback: `DeleteOptionValue` while no run row uses it.

### 6. `rules-files` blob container (SLICE; Bicep, owner go)
- Commands (account `sprkspaarkedevebillsa`, subscription `484bc857-3802-427f-9ea5-ca47b43db0f0`, principal `mi-bff-api-dev` `9fd47efb-7962-492b-ac44-e5ccd0268ebb`, scanning off as decided 2026-10-21):
  `az deployment group create -g rg-spaarke-dev --subscription 484bc857-3802-427f-9ea5-ca47b43db0f0 --name ebilling-file-store-dev --template-file infrastructure/bicep/modules/ebilling-file-store.bicep --parameters storageAccountName=sprkspaarkedevebillsa principalId=9fd47efb-7962-492b-ac44-e5ccd0268ebb enableMalwareScanning=false malwareScanningCapGBPerMonth=5000`
- Changes: creates private container `rules-files` and one container-scope role assignment (the existing custom role) for `mi-bff-api-dev`. The module also re-asserts the existing three containers, the role definition and blob soft delete (30 days); the what-if above shows those as no real change. No key, no Key Vault.
- Verify: `./scripts/ebilling/Test-EbillingFileStoreRole.ps1 -SubscriptionId 484bc857-3802-427f-9ea5-ca47b43db0f0 -ResourceGroup rg-spaarke-dev -StorageAccountName sprkspaarkedevebillsa -PrincipalId 9fd47efb-7962-492b-ac44-e5ccd0268ebb` must exit 0 (today FAIL on `rules-files` only). Allow about 10 minutes for RBAC to propagate. Then the BFF's file store must report Servable before the first import (read it back after the BFF deploy; I could not check it because the current DEV BFF predates task 210).
- Rollback: delete the role assignment, then the empty container (soft delete keeps blobs 30 days). Additive: nothing else changes.
- Open owner question from task 210 / ebilling: reconcile deletes a release bundle once its Official rule-set row is deleted; no rollback or retention path may delete those rows while the bundle is needed as evidence (check with 413).

### 7. Security role: Org-depth Read on `sprk_rulesimulation` (LATER; blocked by B3)
- Not runnable: the role does not exist. Nothing reads the table before 414/418. Decide the role (B3), then add `prvReadsprk_rulesimulation` at Organization depth and nothing else; no user gets Create/Write/Delete (BFF application user only). Via the roles tooling used for the other roles (`scripts/Set-FeatureRolePrivileges.ps1` pattern, SpaarkeMaster `Roles/`), not a script of this task.

### 8. Task 305 field security (Q-305-3, list only; LATER, owner decision)
- Question: put a field-security profile on the engine stamp columns of `sprk_event` (read: all; write: the BFF application user only), because model-driven forms, `Xrm.WebApi` and Power Automate write past every BFF guard. Real exposure: `sprk_event` has 12 forms on DEV and 143 rows.
- The 20 stamp columns (task 305 "writer-only", plus D-305-1): `sprk_rulekey`, `sprk_ruleversion`, `sprk_releaseid`, `sprk_contenthash`, `sprk_engineversion`, `sprk_calendarversion`, `sprk_sourceaction`, `sprk_runid`, `sprk_fieldprovenance`, `sprk_blockid`, `sprk_memberkey`, `sprk_closuregroup`, `sprk_familystatus`, `sprk_completionoutcome`, `sprk_intentkey`, `sprk_intakechannel`, `sprk_confidenceband`, `sprk_candidateid`, `sprk_sourcedocument`, `sprk_confirmationstate`. `sprk_source` (fixed after create) and `sprk_finalduedate` are separate questions.
- K3 list additions (uac-r2 411-pre pass 1, K3-a): `sprk_officetimezone` (task 411-pre; the miss sweep's office zone) and `sprk_candidatepayload` (task 500b-1). Both are writer-only on BFF paths only; until this profile ships, a native edit of either on an app-created engine row is trusted, bounded by K3 (the same user can edit `sprk_finalduedate` natively). The 411-pre reader already refuses a stamped row a person created (`EngineTaskRow.IsAppCreated`).
- K3 list addition (task 411c S1, R3; owner decision 2026-12-15): `sprk_engineright` (the engine's own lookup from a row to the right its run evaluated, set once at create; writer-only and an identity stamp in the BFF). It is in `EngineEventColumns.WriterOnly`, so the uac-r2 K3 plan below (every WriterOnly column except `sprk_intentkey`) covers it too. Until this profile ships, a person with native Write on an engine Task can forge a consistent set of stamps including it (411c K, in the task 411 notes): it steers engine decisions only, shows nothing to people, and every reader of it fails toward alerting.
- No script exists (task 300 deliberately secured nothing). Options: (a) a new script reusing uac-r2's "Spaarke BFF-Managed Field Writers/Readers" (consistent with 303's storedfile lookups) or the rules engine pair from 302; (b) accept as a known limit, as ebilling did for U5. Securing columns that are already written by the engine means the writer profile must hold the BFF app users before step 1's columns are used. Decide before 705 (demo), not before the slice.

### 9. DK-SETTINGS seeding on DEV (LATER; not needed for the slice)
- Task 304's seeder is a control-plane H12b scope (`docketing-settings`), not a DEV script. DEV is the authoring environment; I cannot tell from the repo whether H12b ever ran against it, and an environment whose H12b already completed is not re-driven (the idempotency key is from `scripts/seed-data/manifest.yaml`, unchanged). Observed: 0 policies in domain Docketing on DEV.
- Not needed by the slice: no BFF code reads `DK-SETTINGS` yet (only the `RuleDomain`/`RuleType` enums exist; task 401 uses a placeholder `UnversionedSettings`). It first matters for task 418 (settings service), which owns seeding version 1 from `content/docketing/settings/default-settings.json` and the pointer. If it is wanted earlier: either 418's seed, or re-run H12b with a new idempotency key (needs the Worker release carrying the new embedded resource, a control-plane publish, and step 2 applied first or the scope is Deferred).

### 10. Export the solution source (after steps 1-4; SLICE for repo parity, required for provisioning-r1)
- Read-only drift report first: `./scripts/solution-authoring/Test-SolutionCompleteness.ps1`. The schema scripts add each component to `SpaarkeMaster` through the solution header, but 302 notes the six release columns and the new profiles are not in the solution XML: if the report lists them, `Assemble-SpaarkeMasterSolution.ps1 -WhatIf`, then run it (this one writes to DEV, release owner, its own owner yes; bumps the version).
- Export: `./scripts/solution-authoring/Export-SpaarkeMasterSource.ps1 -WhatIf`, then without `-WhatIf` (reads DEV, writes `src/dataverse/solutions/SpaarkeMaster/`, strips environment-variable values, fails on an F12 leak). The `src/solutions/*/Entities/...` path in the POML is stale: the solution source is `src/dataverse/solutions/SpaarkeMaster/`. Review `git diff` shows only the expected tables/columns.
- Tell provisioning-r1 the new SpaarkeMaster version (ISS-080): H6 imports before H9 deploys the BFF, so provisioned stamps get the two `sprk_storedfile` lookups and `sprk_rulesimulation` with no manual step; they check ACME has it before any BFF with task 210 goes there.

### 11. BFF deploy and edge-column probe (not 700; request to the uac-r2 gate session)
- Never run `Deploy-BffApi.ps1`/`az webapp deploy` from this session. Ask uac-r2 for `/bff-deploy` of a build with 210/301/305/401/402 only after steps 1-4 and 6 have `-Verify` PASS, then read back with `scripts/Test-BffDevDeployReadback.ps1`. Include in the request: the 303 hard gate; run the PR #3963 probe once (`Deploy-BffApi.ps1 -ProbeOnly -DataverseUrl <env without the rules columns> -PublishPath <this build>`) and confirm it names `sprk_storedfile.sprk_ruleset` and `sprk_rulesimulation` (H9 and `deploy-bff-api.yml` do not run it yet).
- Config the build needs on DEV (BFF app settings, not Dataverse): whatever the facts decision below requires.

### 12. Import the release (702; after 701 and B7)
- `POST /api/rules/releases` with `content/docketing/releases/2027.Q1-full-draft` (rebuild first: the committed `bundle.json` was pretty-printed; confirm the sha256 `ac96b139...` from task 213, unsigned K-4a-1). Expect `HandlerFailures` 0, a re-post changing nothing, one `sprk_ruleset` row (Official, Docketing, hash), the stored file in `rules-files`, and catalog rows in `sprk_eventtype_ref` (about 1,600 added; B7 first).

## IP facts for the slice (task 401 constraint)

Observed: DEV BFF is `Production`; with `Rules:Facts:IpAdapterEnabled=false` (default) the selector refuses to be built outside Development/Testing, so each run ends Failed `rules.facts.not_configured` (other job types unaffected). With the flag true the only `IIpFactSource` in the code is `UnavailableIpFactSource` (every right "not found"). The IP tables exist on DEV but are empty.

Options (owner decision):
1. **Import-only slice now (recommended first cut).** Steps 1-6, 10-12 prove schema, container, release import, hash check and catalog sync; evaluation (401/402) waits for facts. No code or config change.
2. **Wait for IP 061** (real `IIpFactSource`), set `Rules__Facts__IpAdapterEnabled=true`, and seed synthetic IP rights into the existing empty DEV IP tables (task 015's synthetic portfolio is the source). Cleanest, slowest; IP 061 is not merged.
3. **Fixture reader on DEV by opt-in**: a small code change (ADR-018 flag, tasks 400/401 owner) so the fixture reader may serve a named non-test environment, plus shipping the fixtures (`content/` is not in the publish, so `Rules:Facts:FixtureDirectory` needs a deployed folder). Fast, but a code change and a new way to run fixtures against live-looking data.
4. **A staging slot with `ASPNETCORE_ENVIRONMENT=Development`** for the slice only, through the uac-r2 gate; still needs `FixtureDirectory`. Keeps DEV production behaviour for eBilling users; same Dataverse, so synthetic data only.
5. **Not recommended: set `ASPNETCORE_ENVIRONMENT=Development` on `spaarke-bff-dev`.** It changes CORS and the startup guards for everything on DEV, including live eBilling.

## Questions for the owner

1. B1: take 9 for "Rules evaluation" (and who tells data-onboarding-r1 / edits `ProcessingJob.cs`)?
2. B2: OK to add `scripts/rules/Deploy-RulesProcessingJobType.ps1` as a small task before step 5?
3. B3: which role is the "Docketing administrator" (new role, or Spaarke IP Administrator)?
4. B4 / IP facts: which of options 1-5?
5. Q-305-3: field security on the 20 stamp columns now, later, or accept?
6. Q-301-1: external event-type readers vs about 1,600 catalog rows, before the full-draft import.
7. DK-SETTINGS on DEV: wait for 418's seed (my recommendation), or a one-off earlier?
8. Confirm the sequence yes per step (each script run, the Bicep apply, the Assemble/export, and each BFF request is a separate yes).

## Applied on DEV (owner said "Yes, apply them", 2026-12-09)

| Step | Apply | Second apply | Verify |
|---|---|---|---|
| 1. Task 300 `Deploy-RulesEventSchema.ps1` | created 22 (20 columns, key `sprk_event_intentkey`, `sprk_source`=5); key index Active | created 0, skipped 22 | PASS, exit 0 |
| 2. Task 302 `Deploy-RulesPolicyStoreSchema.ps1` | created 22, secured 6 | created 0, skipped 14 | PASS, exit 0 |
| 3. Task 303 `Deploy-RulesSimulationTable.ps1 -IncludeStoredFile` | created 25, secured 2 | created 0, skipped 25 | PASS, exit 0 (the task-210 BFF schema gate is now met on DEV) |
| 4. Task 301 `Deploy-RulesEventTypeSchema.ps1` | created 6 | created 0, skipped 6 | PASS, exit 0 |

Run as the operator's az identity against `https://spaarkedev1.crm.dynamics.com`. No row written. Not yet done: steps 10 (SpaarkeMaster sync), 11 (BFF via uac-r2), 12 (import); each needs its own owner yes.
| 5. `Deploy-RulesProcessingJobType.ps1` (owner: "Yes, add both") | created 1 (`sprk_jobtype` = 9 Rules evaluation), published `sprk_processingjob` | created 0, skipped 1 | PASS, exit 0 |
| 6. `ebilling-file-store.bicep` (deployment `ebilling-file-store-dev`) | what-if: create `rules-files` + its role assignment; re-assert the 3 existing containers, their assignments, the role definition and blob service; Succeeded | - | `Test-EbillingFileStoreRole.ps1` exit 0: one assignment per container (4), none above container scope; data-plane 403 proof is run in the App Service SSH console (not done here) |

## 2026-12-10: view filter and release import (owner: "Yes, both")

- Event Type Lookup View {3f00f909-08a3-42c2-9212-bd2f513d6737}: `sprk_catalogkind` null condition added inside the statecode filter; published. 17 active non-catalog types remain visible.
- Quick Find Active Event Types {c82547f7-a835-480c-a589-ea673da26398}: the same PATCH is refused twice with 0x80040216 "An unexpected error occurred" (request cdf9f74c-0329-4952-87fc-cd1cf6fc04d4). `sprk_catalogkind` is IsSearchable=false; that is the likely cause (not proven). Not changed. Impact: grid quick-search on Event Types still lists catalog types; the lookups and the code pickers are filtered.
- Release import of 2027.Q1-full-draft: REFUSED 409 `rules.release.owner_unresolved` / `record_owner_restricted_content_team_unresolved` (AnswerIsRootBusinessUnit). `sprk_ruleset` is a hard-deny table (UAC 194b R4b-2), so the row goes to the restricted-content owner team of the caller's customer top business unit. The importing admin's user is in the root BU "Spaarke"; the only "Spaarke Restricted Content Owners" team on DEV is in "Spaarke Business Unit 1". Nothing was written (fail closed). Owner question Q-700-1.

## 2026-12-10: product content owner team on DEV (owner: "Yes, create them")

`scripts/rules/Deploy-RulesProductContentOwnerTeam.ps1 -Apply` at ad658bb682, before uac-r2's two review passes (owner's go; uac-r2 told):
- Team "Spaarke Product Content Owners" c12fd856-57f4-f111-a5ee-002248359bb2, root BU "Spaarke", teamtype 0, not default, 0 members, 1 role.
- Role "Product Content Owner" 62a80c54-57f4-f111-a5ee-3833c5eb8024 (root): prvReadsprk_ruleset and prvReadsprk_StoredFile at Basic, nothing else.
- Platform-injected privileges removed: prvReadSdkMessage, prvReadSdkMessageProcessingStep, prvReadSdkMessageProcessingStepImage, prvReadPluginType, prvReadPluginAssembly, prvReadSharePointDocument, prvReadSharePointData, prvWriteSharePointData, prvCreateSharePointData.
- `-Verify` PASS on 3 consecutive polls.
- The import still needs a BFF candidate carrying ad658bb682 (live candidate 74 does not).

## 2026-12-10: release 2027.Q1-full-draft imported on DEV (owner "Yes, both"; uac-r2 GATE PASS on candidate 75 a1af4ab364)

- `Import-RulesRelease.ps1 -Import`: Status applied, HandlerFailures 0, ReleaseId docketing/full/2027.Q1-full-draft, content hash sha256:ac96b139f1794c74ea2ac0d22219b3d12f2a5542e1823ce079aec7041b0b6383 (matches the manifest; unsigned, K-4a-1), RuleSetId 5e7ffa8f-b856-5764-9dbb-10bf95b2cc81, BundleFileId f840dce5-6b67-5753-91f4-222632db26cb, applied 11:18:21Z. Assurance: 42 authored-draft, 1,492 migrated-draft, 0 verified.
- Re-post: Status alreadyApplied, same ids, HandlerFailures 0 (idempotent).
- `-Current`: 2027.Q1-full-draft, schema 1.0, appliedBy the owner's user.
- Ownership (read-only): the sprk_ruleset row and the bundle sprk_storedfile are both owned by "Spaarke Product Content Owners" (c12fd856-57f4-f111-a5ee-002248359bb2) in the root BU "Spaarke"; the team has 0 members; `Deploy-RulesProductContentOwnerTeam.ps1 -Verify` PASS.
- Catalog sync (task 301): 1,611 event types now carry sprk_catalogkind (hidden from the lookup view and the code pickers; the quick-find view is unfiltered, see above).
- Next: the smoke test (`Invoke-RulesSmokeTest.ps1`), which needs the owner's OK and the two SyntheticPortfolio app settings set by the owner.

## 2026-12-10: DEV smoke test PASSED 5/5 (owner set the two SyntheticPortfolio app settings; process restart 13:51:52Z)

- **First run (rules-smoke-1b5bab45): 2 pass, 3 fail `rules.facts.not_configured`.** Cause: an overlapped recycle. The settings restart started the new process at 13:51:52Z (its startup log says SYNTHETIC PORTFOLIO mode, 3 rights, 1 allowed environment). The old 11:13Z process (candidate 75 without the settings) logged no shutdown and still took 3 of the 5 queue messages at 13:52:14-16Z. With the IP flag off and no synthetic portfolio it refused to build the fact selector (InvalidOperationException, as designed: fails closed). The 2 passes came from the new process at 13:52:19-21Z. Not a code defect. Lesson: after an app-settings change, wait for the old process to drain (a few minutes) before enqueueing jobs; /healthz 200 can come from the old process.
- **Cleanup, then the second run (rules-smoke-81f45ca5): 5/5 PASS.** Every run Completed, CompletedWithDiagnostics, factSource Synthetic, release docketing/full/2027.Q1-full-draft, diagnostic rules.facts.synthetic. Tasks: US-PAT-IDS-FILING, US-PAT-PRIORITY-CLAIM; US-TM-OA-RESPONSE (members response + extended); US-TM-OPPOSITION-PERIOD; EP-PAT-L1403; EP-PAT-ART94-3-P2M.
- **Dates (from the run result):**
  - IDS due 2026-06-02 (filing 2026-03-02).
  - Priority claim computed 2026-07-03 and rolled to Monday 2026-07-06 (2026-07-03 is the observed Independence Day holiday, then a weekend).
  - TM office action 2026-05-04: response 2026-08-04, extended / final 2026-11-04.
- **Known limit, by design (403):** the Tasks carry only sprk_finalduedate. The working sprk_duedate is not written until the #3933 single owner exists. #3933 merged 2026-12-09 (000e503f4f, PR #4009), so task 404 (constraints on lines 40-41) is unblocked for that write. Until 404, a patent Task with no statutory bar shows no date in the UI.
- Cleanup done: every smoke Action, Task and run row deleted. The two app settings stay set (DEV only; the allowlist gate holds); remove them when IP 061 ships a real fact source.

## Step 10 result (2026-12-10, owner yes): SpaarkeMaster source synced, rules-engine components only

- **Drift report** (Test-SolutionCompleteness, read-only): every rules-engine component is already in SpaarkeMaster on DEV, so no Assemble was needed. It reported 3 missing components and 6 stale exclusions, all owned by other projects: RecordSection, FormWizardHost and sprk_createiprightwizard. Not touched.
- **Export:** `Export-SpaarkeMasterSource.ps1` failed its F12 guard on 14 Active missing dependencies. All 14 are other projects' DEV form drift: 12 main forms use FormWizardHost and 2 use RecordSection. None is a rules-engine component, so the wholesale export was rejected as designed.
- **Selective copy (ontology-r1's request):** the rejected export was kept in scratch and the repo folder restored to HEAD. Only the rules-engine elements were copied, by a script. Each copied element is byte-identical to the export (XPath compare).
  - `sprk_policyversion.sprk_ruletype` option set, replaced with DEV's. It adds DocketingSettings 100000022 in DEV's order and replaces the hand-written block.
  - `sprk_ruleset`: the scope option set (Official 100000004) and six columns (sprk_appliedby, sprk_appliedon, sprk_contenthash, sprk_releaseid, sprk_schemaversion, sprk_versionlabel).
  - `sprk_storedfile`: the sprk_ruleset and sprk_rulesimulation lookups.
  - `sprk_storedfilepurpose`: Rules release bundle (100000005) and Rules simulation report (100000006).
  - `sprk_RuleSimulation`: the whole table folder, plus Other/Relationships/sprk_RuleSimulation.xml and sprk_StoredFile.xml (rules relationships only).
  - 15 relationships in BusinessUnit, Owner, SystemUser, Team, sprk_ProcessingJob, sprk_ruleset and sprk_PolicyVersion, plus the Relationships.xml index.
  - Field security: the "Spaarke Rules Engine Field Readers/Writers" profiles, and sprk_storedfile.sprk_ruleset / sprk_rulesimulation on the BFF-Managed Field Readers/Writers profiles.
  - Solution.xml root components: sprk_rulesimulation (type 1) and the two profiles (type 70).
- **Left out (other projects' DEV drift):** export-format noise (ImeMode, AppDefaultValue, ExternalValue); the Import report purpose; sprk_storedfile.sprk_importbatch; the IP-module and agent-profile tables and relationships; the 1-line ruleset RibbonDiff change; the sprk_rulereviewpage bundle (comes from master releases).
- **Checks:** 31 files parse as XML; `pac solution pack --packagetype Both` packs (19.8 MB each); Find-MissingWebResourceReferences = 0; Active missing dependencies = 0.
- **Version** stays 1.3.8.0. The release owner bumps it at publish (publish-dataverse-solutions-manifest.yml: a version publishes once).
## 2026-12-11: step 10 gap fixed (repo only)

Step 10's selective copy missed task 300 (sprk_event: 20 engine columns, alternate key sprk_event_intentkey, sprk_source option Engine = 5, relationships sprk_event_sourceaction and sprk_document_event_sourcedocument), task 301 (6 sprk_eventtype_ref columns) and step 5 (sprk_jobtype option 9 Rules evaluation). All were on DEV since 2026-12-09; only the SOURCE lacked them, so an environment provisioned from source could not store engine rows. Copied byte-identical from the same DEV export (scratch merge-700-10b.ps1, verified by verify-700-10b.ps1: 35 elements identical; negative checks: sprk_source 4, sprk_jobtype 8 and the IP regarding columns absent); packs offline. Tasks 302/303 re-checked complete. Version still 1.3.8.0.

- **B3 decided (owner, 2026-12-11):** a NEW security role, `Docketing administrator`, with Organization Read on `sprk_rulesimulation` only. Create it on DEV, add it to the SpaarkeMaster source, and assign it to the docketing administrators, who also hold the BFF Admin app role. Not an extension of Spaarke IP Administrator.

## uac-r2 K3 (2026-12-11, from the SpaarkeMaster 1.3.9.0 roles review): secure the engine stamp columns in the NEXT SpaarkeMaster after 1.3.9.0

- **The fact:** the engine stamp columns on `sprk_event` are `IsSecured=0`. Core User and Office Add In User hold Create and Write on sprk_event at Deep, so `EngineEventColumns.WriterOnly` binds only BFF paths, and a native Web API PATCH can change `sprk_sourceaction`, `sprk_blockid`, `sprk_memberkey`, `sprk_closuregroup`, provenance and the rest.
- **Now, in code, before 409 or 413a goes live beyond DEV:**
  - every engine path that acts on stamps re-derives consistency from values a person can't forge alone (the app-user createdby, plus the `sprk_intentkey` match through `IsCreateTaskRow`, plus the source Action being engine-stamped and created by the app user);
  - block closure is checked against the run's stored block plan.
  - This is being built in the 409a follow-up and 413a-3.
- **Next SpaarkeMaster after 1.3.9.0:** put every `EngineEventColumns.WriterOnly` column except `sprk_intentkey` (the alternate key) on the BFF-Managed reader/writer field-security pair, coordinated with provisioning-r1 (the profile, provisioning, and the release order). Add it as a 700-path task when 1.3.9.0 has shipped.
- **Add to the FLS set (409b, uac-r2 pass 1 K2):** `sprk_confirmationstate` too. `RunRecorder.ConfirmerOfAsync` (binding for 406) takes a Task row's Confirmed state as proof the confirmed write happened, and that column is not secured; a re-open followed by a native re-confirm revives an old confirmer record until it is.
- **Known limit until then:** rows already in a person's write reach can be mis-stamped natively. Once the code checks bind the cross-record references, that is an integrity issue, not an escalation.- **provisioning-r1's plan for K3 (2026-12-11).** Rides the release after 1.3.9.0.
  - **Profile:** reuse the existing BFF-Managed Field Readers/Writers pair, with no new profile (the S26/S27/S28 pattern). Readers are the default teams (read); Writers are the two BFF app users (read, create, update).
  - **Our side, a new 700-path task:**
    - in SpaarkeMaster source: the column list (`EngineEventColumns.WriterOnly` minus `sprk_intentkey`), `IsSecured`, and the profile grants;
    - a source guard pinning the list (copy `InvoiceFamilyFieldLockSourceGuardTests`);
    - `Set-EngineEventFieldSecurity.ps1` with -Apply/-Verify for DEV and for any environment that can't wait.
  - **provisioning-r1's side:** an H7b check that only verifies (S26–S28 style), filed with K2.
  - **Release order (binding):** the BFF that writes these columns app-only must be live on a stamp before that stamp imports the release.
  - **Pre-import check (model: the 1.3.2.0 pre-import note):** confirm every write of these columns is app-only (`EngineEventWriter`, `EngineEventCreator`, closure, recalculation, repair), and that no client bundle writes them.

## Task 407c: before any notice group is configured in an environment (uac-r2 407c pass 2 condition 2)

Run these, in order, in the environment BEFORE its docketing settings first name a notice group (`noticeGroups.groups`), and send the results to the security reviewer. Each is read-only. If the share read turns out wrong in an environment, the BFF fails closed: the read faults, the group is `rules.notify.group_unreadable`, the run is retried, and the final delivery falls back to Assigned Paralegal 1, coded and counted. No member is ever notified through an unchecked team.

1. **The SDK share read, as the BFF app identity.** Run one read-only probe of `NoticeGroups.SharesQuery(teamId)`: a `QueryExpression` on `principalobjectaccess`, top 1, `principalid = {teamId}` and (`accessrightsmask > 0` or `inheritedaccessrightsmask > 0`). Run it through the BFF's app identity (the `IGenericEntityService` app-only path), against one access team and one team with a known share. The 2026-12-13 DEV probe sent the Web API form with a delegated token. That proved the query's shape, not the app user's read of `principalobjectaccess` or the SDK form. Expect: no fault; a row for the shared team; none for the other.
2. **`pwsh ./scripts/Test-NoticeGroups.ps1 -Verify -EnvironmentUrl <url> -TeamId <team id>[,...]`** for every team about to be configured (or without `-TeamId` once the settings name them). Expect `VERIFY notice groups: PASS`. Re-run after ANY change to a notice group, and on a schedule.
3. **The #4168 role `-Verify`:** `pwsh ./scripts/Set-FeatureRolePrivileges.ps1 -EnvironmentUrl <url> -Verify`. Spaarke Core User must have neither `prvCreatesprk_notificationoutbox` nor `prvAssignsprk_notificationoutbox`. The outbox row ids are predictable (K4) and the delivered-row lookup trusts a row found at its id. This is also 407a's pre-deploy condition in every environment.

Source: `notes/task-407c-notice-groups.md` (same section). No environment has a notice group configured yet.
