# Task 011 - batch schema: notes

Status 2026-12-07: script, docs and the stored-file BFF change are done and dry-run tested. **The DEV live apply is pending the owner's OK.** Nothing was written to Dataverse.

## Live state read (read-only, Web API GET with Consistency: Strong; the Dataverse MCP `describe` was refused: "not entitled")

- `sprk_processingjob`: user-owned, auditing on. `sprk_jobtype` options: 0 Document Save, 1 Email Save, 2 Share Links, 3 Quick Create, 4 Profile Summary, 5 Indexing, 6 Deep Analysis, 7 Intake run. 8 is free.
- `sprk_storedfile`: user-owned, auditing on. Global choice `sprk_storedfilepurpose`: 100000000 Procedure source, 100000001 Invoice PDF, 100000002 Invoice supporting file, 100000003 Export file. 100000004 is free.
- `sprk_decisionrecord`: exists (user-owned).
- `sprk_importbatch`: absent.

## Decisions and deviations from the POML

1. **Purpose label is "Import report" (100000004), not "Onboarding validation report".** ebilling-r1's reply (coordination-log.md, "reply from ebilling-r1") names the new `StoredFilePurpose` "Import report", container `onboarding-reports`, `sprk_firmvisible` = No. Docs and script use that label.
2. **The stored-file change is behind `-IncludeStoredFile`** (own switched section, ebilling-r1's second option), so a run without the switch never reads or writes `sprk_storedfile`. It follows ebilling's rules: lookup named after the parent table, same RemoveLink / NoCascade shape and no Related-menu entry, field-secured with the same writer / reader profile pair, `Consistency: Strong` on every call (the script reuses `scripts/ebilling/EbillingSchema.psm1`, whose `Invoke-Dv` sends it).
3. **Reuse.** The script loads `scripts/ebilling/EbillingSchema.psm1` (one copy of the Web API plumbing and the check-then-create helpers) instead of copying 600 lines again. Field-security helpers for the one new lookup are a reduced copy of `Deploy-EbillingStoredFileSchema.ps1` (secure, grant writer/reader, revert on a failed grant). The full profile-membership checks stay in ebilling's script.
4. **Solution.** Components are added to the existing unmanaged `SpaarkeMaster` (`-SolutionUniqueName`), like the ebilling scripts; no new solution.
5. **BFF code change (widened scope, requested by ebilling-r1 through the coordinator).** `Services/Finance/Files/StoredFileContracts.cs` (`StoredFilePurpose.ImportReport`, `StoredFileParentKind.ImportBatch`, table and entity set constants, `ParentLookups`, `ReadColumns`, `TableOf`, `EntitySetOf`, `TryKindOfTable`, `ContainerOf` -> `onboarding-reports`, `Containers`, `ParentKindOf`) and `StoredFileReconcileJob.cs` (the row read's column list; `ContainerOfTable`). The reconcile's parent loop, the download gate (`DecideRowAsync` asks the caller's Read on `parent.EntitySet`) and `StoredFileRow.From` already iterate `ParentLookups` / `EntitySetOf`, so they cover the new kind without further edits. `FirmVisible` stays false: `StoredFileRowSpec.Invalid()` already refuses firm-visible on anything but an Invoice PDF.
6. **ebilling's script edited by one label.** `Deploy-EbillingStoredFileSchema.ps1` checks the purpose choice for an EXACT value set, so after 011 applies it would stop with "other values" on every re-run. Its label list now has the fifth value (and its Pester test line). Until 011's live run, that script's re-run on DEV sees four values where it now expects five and stops with exit 2; run 011 first, or revert that one line. ebilling-r1 should review it.
7. **Entity set name.** The C# constant `ImportBatchEntitySet = "sprk_importbatches"` is a convention guess (the table does not exist yet; code must not pluralize). The script's verify step reads the live `EntitySetName` and fails if it differs. **Confirm after the live run.**
8. **Container.** `onboarding-reports` must exist before the reconcile lists it (`Containers` now has four entries). Task 036 adds it to `infrastructure/bicep/modules/ebilling-file-store.bicep` (`containerNames`). The reconcile is off on DEV (`Ebilling:StoredFileReconcileEnabled` = false); do not turn it on before the container exists.

## Items from ontology-r1 that belong to task 012, not 011 (not done here)

- `sprk_sourceasof` (landing column) must set `DateTimeBehavior` explicitly (UserLocal or TimeZoneIndependent). Task 011 has no such column; `sprk_extractasof` and `sprk_statuschangedon` here set it explicitly (UserLocal) via the shared `New-DateTimeDef`; `sprk_cutoverdate` is DateOnly.
- Alternate key on `sprk_sourcesystem` + `sprk_sourceid`: native rows leave both empty; a check that many empty-pair rows do not collide on the key must be scripted and documented in task 012's script and doc, and run live later with the owner's OK. Task 012 owns the key; the check cannot be written before the columns and the key exist.

## Dry runs (DEV, read calls only)

`pwsh scripts/dataverse/Setup-OnboardingBatchSchema.ps1 -DryRun -IncludeStoredFile` -> exit 0: 27 would-create, 2 would-change (auditing on the new table, securing `sprk_storedfile.sprk_importbatch`), 0 skipped. Lines: table + 20 columns (incl. the two decision-record lookups and two choices), option 8 on `sprk_jobtype`, lookup `sprk_processingjob.sprk_importbatch`, option 100000004, lookup `sprk_storedfile.sprk_importbatch`, secure + writer (read/create/update) + reader (read) grants.

`... -DryRun` (no switch) -> exit 0: 23 would-create, 1 would-change; section C printed as SKIPPED, `sprk_storedfile` untouched.

Negative (exit-2 guard): `Get-OptionDecision` extracted and run against stub option lists: free -> Insert, exact -> Skip, value 8 taken by another label -> EscalationException, label at another value -> EscalationException. The check runs in pre-flight (section 0), before any write, for both `sprk_jobtype` 8 and `sprk_storedfilepurpose` 100000004.

## Pending owner OK: the live DEV apply

Preconditions: the owner's OK in chat; ebilling-r1 has reviewed the diff (the stored-file BFF change and the one-label edit of their script) and agreed to the apply; the BFF release containing the C# change is the one that will run against DEV (the new purpose value is unused until task 036 writes it).

```
pwsh scripts/dataverse/Setup-OnboardingBatchSchema.ps1 -IncludeStoredFile
pwsh scripts/dataverse/Setup-OnboardingBatchSchema.ps1 -IncludeStoredFile   # 2nd run: must print "Nothing to create or change", exit 0
```

Then confirm the printed `sprk_importbatch entity set:` equals `sprk_importbatches`. If it does not, fix `StoredFileSchema.ImportBatchEntitySet` and its test before any release. Then update `docs/data-model/sprk_importbatch.md` status from Draft to Current, TASK-INDEX row 011 to `✅ [done]` and the POML status to `complete`.

## Live DEV apply (2026-12-08, owner OK in chat: "Yes, apply on DEV")

Before-notice sent to ebilling-r1 (owner of `sprk_storedfile`) before the apply. Switches: `-IncludeStoredFile -IncludeDecisionRecordLookup`; no `-MigrationClientId` (the migration identity does not exist yet, task 021).

1. **Dry run:** the first attempt stopped on a transient DNS error ("No such host is known") partway through the reads. The retry exited 0: 47 would-create, 6 would-change, no conflicts.
2. **Live run 1:** exit 1. It created everything planned:
   - the table and all columns, including the D-ON-23 columns;
   - the four person lookups, secured, with writer 4/4/4 and reader 4/0/0;
   - option 8 'Onboarding stage';
   - option 100000004 'Import report';
   - `sprk_processingjob.sprk_importbatch`;
   - `sprk_storedfile.sprk_importbatch`, secured and granted;
   - `sprk_decisionrecord.sprk_regardingimportbatch`, with the custom cascade.

   Verify then failed on one item: the entity set was the derived `sprk_importbatchs`, while the C# `StoredFileSchema` pins `sprk_importbatches`. The script had verified the name but never set it.
   **Deviation:** the C# constant was kept, and the script now sets the name. The new `Set-TableEntitySet` (a full PUT, as for auditing) is supported for a custom table before any code uses it (Microsoft Learn, "Dataverse Web API service documents", entity set name). Pester covers it with the `DerivedEntitySet` scenario: a live run sets it, a second run skips it, a dry run reports it, and `-VerifyOnly` fails on it.
3. **Live run 2:** exit 0. `CHANGED sprk_importbatch entity set sprk_importbatchs -> sprk_importbatches`; Verify passed. Summary: created 0, changed 1, skipped 45.
4. **Live run 3:** exit 0. "Nothing to create or change." Summary: created 0, changed 0, skipped 46.

**Still open for 011:** step 6.5 (D-242).
- Bring `sprk_importbatch` and the new columns and relationships into SpaarkeMaster on DEV, then export.
- Replace the hand-written placeholder XML with the export, diffed, and note any differences in the PR.
- The Ontology Service role's `prvAppendTosprk_importbatch` is a role change: it needs the owner's OK.

**Edge-column probe (separate PR, branch `fix/bff-deploy-edge-column-probe`):** the read-only `-ProbeOnly` run against spaarkedev1 with a master build found all 162 edge columns on 35 tables present (exit 0).

## Step 6.5 — SpaarkeMaster export (2026-12-08, owner OK "Yes, do all three")
- Exported SpaarkeMaster 1.3.7.0 from spaarkedev1 to a scratch folder. The repo was NOT overwritten: the export differs in 602 files, mostly other teams' DEV drift. Only the import-batch components were copied into source:
  - `Entities/sprk_importbatch/**`;
  - the three lookups;
  - processingjob job type 8 and storedfile purpose 100000004;
  - the batch's system and person relationships;
  - 10 FieldPermission entries;
  - the RootComponent line;
  - `prvAppendTosprk_importbatch` on Spaarke Ontology Service.
  The four `PLACEHOLDER-DEV-EXPORT` files are replaced.
- `prvAppendTosprk_importbatch` granted at Global to the root role Spaarke Ontology Service on DEV, read back Global.
- Option values 100000004 and 8 do not collide on origin/master.
- **Closed (audit), 2026-12-08:** owner "Yes, audit them". Script 92b70b0001 adds Set-LookupAudit. On DEV: 9 changed, `-VerifyOnly` OK, a second run changes nothing. Re-exported; source flags flipped to match the export, block for block. Before that, DEV had IsAuditEnabled = 0 on all 9 new lookups. The table and its scalar columns are 1. Source mirrors DEV, as D-206 requires. The schema script's `Add-Lookup` never turns auditing on. Decide whether the person lookups and approval lookups should be audited: if yes, change the script, apply on DEV (owner OK) and re-export these blocks.
