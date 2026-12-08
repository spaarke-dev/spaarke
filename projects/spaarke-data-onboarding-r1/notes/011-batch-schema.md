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
