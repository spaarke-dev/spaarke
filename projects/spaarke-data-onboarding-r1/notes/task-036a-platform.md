# Task 036a: platform

Part 036a of task 036 (split table in `notes/036-split-and-rulings.md`). FULL rigor. The binding inputs are the ontology-r1 Option B ruling and these uac-r2 rulings of 2026-12-08:

1. The import batch is an ownership parent. Its answer, for everything filed under it, is the batch approver team. The answer refuses when that team is outside the customer subtree.
2. The import batch is treated exactly like `sprk_servicerequest`: a non-secure core of its own family, outside the Secure family.

Not committed. The main session commits after the wave.

## What changed, per reviewer

### uac-r2 (resolver, lineage, role, guards)

**`src/server/api/Sprk.Bff.Api/Services/Dataverse/RecordOwnershipResolver.cs`**
- `sprk_importbatch` is added to `OwnershipParentEntities`.
- `NonSecureCoreRoots = { sprk_servicerequest, sprk_importbatch }` replaces the two hard-coded `sprk_servicerequest` comparisons in `IsReparentableChild` and `IsCoreRecord`.
- In `ResolveFromParentsAsync`, when the primary parent is an import batch:
  - secure-if-any is checked first;
  - then `ImportBatchApproverTeamAsync` gives the configured approver team, or refuses `record_owner_import_batch_approver_team_unresolved` (`RecordOwnerRefusal.ImportBatchApproverTeamUnresolved`).
- The batch row is never looked through, and no business-unit default team is used.

**`src/server/api/Sprk.Bff.Api/Services/Dataverse/ConfiguredOwnerTeam.cs`** (new). The team helper that 036c reuses:
- `ResolveAsync` resolves the team by id, or by name plus business unit, to exactly one non-default Owner team. Otherwise it returns NotConfigured, Misconfigured, NotFound or Ambiguous.
- `ResolveInCustomerUnitAsync` adds the subtree check (CustomerUnitUnresolved, OutsideCustomerUnit).

**`src/server/api/Sprk.Bff.Api/Services/Access/SecureChildLineage.cs`**
- The tuple `sprk_decisionrecord.sprk_regardingimportbatch` is NOT in the lineage (ruling b). It is left out like `sprk_regardingservicerequest`.
- The class remarks name the import batch.

**`src/server/api/Sprk.Bff.Api/Services/Dataverse/RecordFamilyEdges.cs`** adds two not-secure filing rows:
- `sprk_decisionrecord.sprk_regardingimportbatch -> sprk_importbatch`
- `sprk_processingjob.sprk_importbatch -> sprk_importbatch`

The source registry is `OwnershipParentEntities`.

**`src/server/api/Sprk.Bff.Api/Services/Dataverse/RecordFamilyReader.cs`**
- Display-name columns for `sprk_importbatch` and `sprk_processingjob` (both `sprk_name`). The Task 070 reader test requires one for every family table.

**`src/server/api/Sprk.Bff.Api/Services/Signals/RecordProcedureDecisionJob.cs`**
- `OwnerRefusalClasses` classifies `ImportBatchApproverTeamUnresolved` as Retryable, as the F1 test requires for every resolver code.

**`scripts/Set-FieldMappingRuleSyncMode.ps1`** (the FilingColumns registry; generated class data checked by `SyncModeMigrationClassDataTests`)
- Adds `sprk_regardingimportbatch` to the `sprk_decisionrecord` filing list.
- Adds `'sprk_processingjob' = @('sprk_importbatch')`.
- Why it is required: the registry must list every filing edge in `RecordFamilyEdges`, and the edges guard fails without these two entries. The coordinator checked this and kept the change (2026-12-08).

**`src/dataverse/solutions/SpaarkeMaster/Roles/Spaarke Ontology Service.xml`**
- `prvAppendTosprk_importbatch` (Global).

**Guards:**
- **`tests/Spaarke.ArchTests/RecordFamilyEdgesGuardTests.cs`:** the two rows are added to `PinnedAccessRows`, with a remark.
- **`tests/Spaarke.ArchTests/SecureChildNewCommandAgreementTests.cs`:** the hard-coded `roots` array is replaced by `OwnershipParentEntities.Where(IsReparentableChild)`.

**Tests:**
- **`tests/unit/domain/Access/SecureChildLineageTests.cs`:**
  - the "not a lineage target" check reads `NonSecureCoreRoots`;
  - the Decision Record row has 12 lookups and no `sprk_regardingimportbatch`;
  - new test `AnImportBatch_IsANonSecureCore_LikeTheServiceRequest`.
- **`tests/unit/domain/Dataverse/RecordFamilyEdgesTests.cs`:**
  - `InSecureFamily` is false exactly for `NonSecureCoreRoots` parents;
  - the Entity.xml check takes `sprk_importbatch` from its schema script. The table is not in the solution source yet.
- **`tests/integration/data-mutation/RecordOwnership/ImportBatchDecisionOwnerTests.cs`** (new) — see "Evidence".
- **`tests/unit/Sprk.Bff.Api.Tests/Infrastructure/ExternalAccess/ExternalVisibilityTests.cs`:** a batch-only Decision Record is Undecided / NoRoot (not Visible). A batch plus a secure matter still reaches the secure matter.
- **`tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/OwnershipDirectory.cs`:** `ExtraSettings`.

### ontology-r1 (map, column, guard)

**`src/server/api/Sprk.Bff.Api/Services/Workspace/TodoRegardingBuilder.cs`**
- `DecisionRecordRegardingLookupByEntity` is the shared map plus `sprk_importbatch -> sprk_regardingimportbatch`.
- `RegardingLookupsByHostTable["sprk_decisionrecord"]` points to it. `sprk_signal` keeps the shared map, which the doc comment says.

**`tests/Spaarke.ArchTests/OntologyWriterAppendToGuardTests.cs`**
- Reads the keys of the ledger tables' maps (`RegardingParents()`).
- Asserts `prvAppendTosprk_importbatch`.

**`tests/integration/data-mutation/RegardingBuilder/RegardingBuilderHostTableTests.cs`** has four map tests:
- an import batch subject is filed under `sprk_regardingimportbatch`;
- an outside subject is still refused `decision_subject_unsupported`;
- a Signal with a batch subject is refused;
- the Signal readers' `$select` lists lack the column.

**`scripts/dataverse/Setup-OnboardingBatchSchema.ps1`** gets section D behind `-IncludeDecisionRecordLookup`:
- the lookup `sprk_regardingimportbatch` (`sprk_RegardingImportBatch`), relationship `sprk_decisionrecord_regimportbatch`;
- the `sprk_decisionrecord_reginvoice` shape: Delete and Archive RemoveLink, the rest NoCascade. The Related menu is UseCollectionName under Details, the setting every `sprk_Regarding*` relationship of the Decision Record uses in the solution source. It was DoNotDisplay; changed to match after ontology-r1's ruling;
- Verify checks every cascade key;
- without the switch the section is SKIPPED and reads nothing.

**Hand-declared solution source** (ontology-r1 ruling (a), 2026-12-08):
- `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_DecisionRecord/Entity.xml`: attribute `sprk_RegardingImportBatch`, copied from `sprk_RegardingInvoice`, with the script's display name and description.
- `src/dataverse/solutions/SpaarkeMaster/Other/Relationships/sprk_ImportBatch.xml` (new): `sprk_decisionrecord_regimportbatch`, copied from `sprk_decisionrecord_reginvoice`. It uses the script's cascade and NavPaneOrder 10000, which is what `Add-Lookup` sets.
- `src/dataverse/solutions/SpaarkeMaster/Other/Relationships.xml`: the relationship name.
- **After the live apply, diff a fresh export against the hand-written XML.**
- Until section D and task 011 are applied, a SpaarkeMaster import into an environment without `sprk_importbatch` fails on this relationship. Apply the schema script first.

The Pester tests are in `tests/scripts/Setup-OnboardingBatchSchema.Tests.ps1`, with a switch in `tests/scripts/fixtures/Invoke-OnboardingBatchSchemaAgainstFake.ps1`.

## Decisions

- **Approver-team configuration.** The keys are read where they are used (the Secure Record key pattern), with no options type:
  - `OnboardingAdmin:BatchApproverTeamId`, or
  - `OnboardingAdmin:BatchApproverTeamName` plus `OnboardingAdmin:BatchApproverBusinessUnitId`.

  The id wins when it is set. 036c's `OnboardingAdminOptions` must bind the same keys, or read them through `ConfiguredOwnerTeamReference.ImportBatchApprover(IConfiguration)`.
- **How the resolver learns the customer unit.** It derives it; there is no new key. It is the customer top business unit (`RestrictedContentOwnerTeam.CustomerTopBusinessUnitAsync`, the direct child of the root) of the existing `ExternalAccess:CustomerBusinessUnitId`. The approver team's top unit must equal it, or the resolver refuses (OutsideCustomerUnit). An unset or malformed customer unit refuses too (CustomerUnitUnresolved). It never means "no check". On DEV the configured unit is Spaarke Business Unit 1, where the migration app user sits.
  - If uac-r2 prefers a dedicated key, `OnboardingAdmin:CustomerBusinessUnitId` is a one-line change in `ImportBatchApproverTeamAsync`.
- **"Owned by the batch's team" means the configured approver team.** That is ruling 1, one answer per parent. ~~It is not the batch row's own owner, which is the migration identity.~~ **Superseded by owner D-ON-24 (2026-12-09), task 048:** the batch row itself is owned by the same approver team, bound by its id only. The create route asks the resolver, which has a table rule for `sprk_importbatch` rows.
- **The report StoredFile: uac-r2 ruling (B), 2026-12-08.** The batch is the ownership parent of its own import-report file.
  - The `sprk_importbatch` lookup on `sprk_storedfile` routes through the resolver's batch rule to the approver team. That replaces the restricted-content team on both create paths and on `ForExistingRowAsync`.
  - A missing or ambiguous team refuses (`StoredFileRefusal.OwnerUnresolved` over `record_owner_import_batch_approver_team_unresolved`), with no fallback.
  - The lookup stays out of `SecureChildLineage`.
  - With a source document, the batch is still the primary, because `sprk_importbatch` sorts before `sprk_sourcedocument` and neither is in a lineage order. A Secure document still gives the Secure team (secure-if-any).
  - A file with no batch lookup is unchanged.
  - Tests are in `tests/unit/Sprk.Bff.Api.Tests/Services/Finance/Files/StoredFileServiceOwnershipTests.cs`. The six Q2 ImportBatch rows moved to approver-team tests; the file also has must-fire tests (missing or ambiguous team), must-not-fire tests (no batch lookup) and parity tests.
  - It is not a `RecordFamilyEdges` row, because the ruling named only the Decision Record and the stage run.
- **036c must not set `AssigneeSystemUserId`** on the approval Decision Record. The owner comes from the resolver alone.
- **No `sprk_recordtype_ref` catalog row.** The builder writes an untyped pair for the batch. Adding one is an optional follow-up.

## OwnershipType evidence (the `OwnershipParentEntities` remarks require UserOwned)

A read-only metadata GET was run on spaarkedev1, 2026-12-08:

| Query | Result |
|---|---|
| `EntityDefinitions(LogicalName='sprk_importbatch')?$select=LogicalName,OwnershipType,PrimaryNameAttribute` | HTTP 404: the table is not on DEV yet; task 011's schema has not been applied |
| `EntityDefinitions(LogicalName='sprk_processingjob')` | `OwnershipType=UserOwned`, `PrimaryName=sprk_name` |
| `sprk_decisionrecord.sprk_regardingimportbatch` | 404 (expected; section D is not applied) |

So the schema script is the evidence:
- `Setup-OnboardingBatchSchema.ps1` creates `sprk_importbatch` user-owned to match `sprk_processingjob`.
- Its pre-flight refuses (exit 2) if `sprk_processingjob` is not UserOwned, or if an existing batch table is not UserOwned with primary `sprk_name`.

Re-check with the same GET after 011 is applied.

## Evidence

### Gates (2026-12-08, uncommitted working tree)

| Gate | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | Succeeded, 0 errors |
| `dotnet build tests/unit/Sprk.Bff.Api.Tests` | Succeeded, 0 errors |
| Targeted BFF suites (RecordProcedureDecisionJob, SyncModeMigrationClassData, ImportBatchDecisionOwner, SecureChildLineage, RecordFamilyEdges, RecordFamilyReader, ExternalVisibility, RegardingBuilderHostTable, StoredFileServiceOwnership, SignalPairTypeSchemaAgreement, RecordOwnershipResolver*) | 858 passed, 7 failed (all listed below) |
| Full `tests/Spaarke.ArchTests` | 3101 passed, 1 failed (Task 146 census, below) |
| Pester 3.4.0, `tests/scripts/Setup-OnboardingBatchSchema.Tests.ps1` | 8/8 passed |

A full unfiltered BFF test run starved the machine (host tests timing out after 3-4 minutes) and was stopped; the filtered runs above replace it.

### Remaining failures, each with its reason

1. **Resolved (round 3, 2026-12-08):**
   - The `StoredFileServiceOwnershipTests` x6 conflict is closed by uac-r2 ruling (B); see Decisions.
   - `SignalPairTypeSchemaAgreementTests` (sprk_decisionrecord) is closed by ontology-r1 ruling (a), the hand-declared solution source.
   - Re-run of the affected suites (StoredFile*, SignalPairType, SecureChildLineage, ExternalVisibility, RecordFamilyEdges, ImportBatchDecisionOwner, RecordProcedureDecisionJob, SyncModeMigrationClassData, RecordFamilyReader, RegardingBuilderHostTable): 807 passed, 0 failed.
   - Pester 3.4.0: 8/8 passed after the Related-menu change.
   - Seed proof G: with the resolver's batch branch disabled, 13 of the new StoredFile tests fail. The mutation was restored.
2. **ArchTests, Task 146 census:** "UNLISTED create of sprk_processingjob in ImportBatchStageRuns.cs". This is expected, because the batch lookup is now an ownership parent. Per the ruling, 036b round 2 handles it; 036a does not edit that file.
3. **Seen only in the wider filtered run, not caused by 036a:**
   - `DataverseEntitySchemaTests` x2 (UpdateDocumentRequest field mappings): no 036a file is involved, so it is pre-existing or another agent's change.
   - `ProvisionProjectIdempotencyTests` (a 1-minute timeout): machine starvation.

Fixed during the gate run: the `RecordProcedureDecisionJobTests` F1 pair now passes. The new refusal code is classified Retryable in `RecordProcedureDecisionJob.cs`, because it is a configuration error an administrator clears, like `CustomerContactTeamUnresolved`.

### UAC 099b F4 and Task 146 b2

Before ruling 2, F4 failed with:
`RecordOwnerAssignmentCensusTests.cs:4474 Assert.Equal() Failure: Collections differ Expected: string[] ["sprk_externalrecordaccess"] Actual: List<string> ["sprk_externalrecordaccess", "sprk_importbatch"]`
That was the test "UAC 099b r3 F4: negative control — removing the grant table from the role config fails the guard".

F4 and b2 now pass mechanically through the `IsReparentableChild` / `NonSecureCoreRoots` exclusion, with no edit to the census file. `CommunicationBatchLinkNotFilingGuardTests` passes, so no ratchet change was needed.

### Seed proofs (every mutation was restored; `git diff` and the file hashes were checked after each one)

| Proof | Mutation | Result |
|---|---|---|
| A | all of the following at once | 36 tests fail |
| B | customer-subtree check removed from `ResolveInCustomerUnitAsync` | the 4 outside-subtree tests fail |
| C | batch branch removed from `ResolveFromParentsAsync` | 27 fail |
| D | `sprk_importbatch` removed from `NonSecureCoreRoots` | 4 fail, including `EveryReparentableChildOfTheResolverIsMirrored` |
| E | `prvAppendTosprk_importbatch` removed from the role | "Spaarke Ontology Service holds AppendTo…" fails |
| F | processingjob family edge removed | the uac-r2 `PinnedAccessRows` pin fails |
| Pester | Archive cascade check removed from Verify | 1 fails |

### Required tests (ruling 2)

- `AnImportBatch_IsNotAReparentableChild` (`ImportBatchDecisionOwnerTests`) and `AnImportBatch_IsANonSecureCore_LikeTheServiceRequest` (`SecureChildLineageTests`).
- A Decision Record and a stage run under a batch are owned by the approver team. This is the `FiledUnderTheBatch` theory: StageRun, ReportStoredFile, Decision Record.
- A Decision Record under a batch AND a secure matter goes to the Secure team (Core / ResolvedSignalSubject cases).
- `ExternalVisibilityTests.ABatchOnlyDecisionRecord_ReachesNoRoot_AndIsNotVisible`.

### ADR check

The change set complies with:
- ADR-002: server-side and fail-closed;
- ADR-010: a static helper, no new DI;
- ADR-027: solution XML and the schema script;
- ADR-038: tests at KEEP paths;
- ADR-044: `Guid.TryParse` on the configured ids;
- ADR-029 / CLAUDE.md §10: no package was added.

**Warning:** the §10 publish-size delta against a fresh master build was not measured, because the machine was starved. The change is static code only, with no package.

**code-review** was not run in this task. The main session owns the one top-tier review per change set.

## Pending owner actions (no live step was taken)

1. Apply task 011's schema, then section D. Dry run first:
   ```
   pwsh scripts/dataverse/Setup-OnboardingBatchSchema.ps1 -DryRun -IncludeStoredFile -IncludeDecisionRecordLookup
   ```
   Then the live run, on the owner's OK, twice (the second run must report nothing to do):
   ```
   pwsh scripts/dataverse/Setup-OnboardingBatchSchema.ps1 -IncludeStoredFile -IncludeDecisionRecordLookup
   ```
2. Role edit: `prvAppendTosprk_importbatch` (Global) on "Spaarke Ontology Service". It ships with the solution import of `Spaarke Ontology Service.xml`, after the table exists.
3. Configuration before 036c goes live:
   - `OnboardingAdmin:BatchApproverTeamId`, or the name plus business unit;
   - `ExternalAccess:CustomerBusinessUnitId` must be set.

   Until both are set, every row filed under a batch refuses `record_owner_import_batch_approver_team_unresolved`.

## Census

No census entry is written by 036a; the census file belongs to other agents. The Task 146 census now reports the `sprk_processingjob` create in `ImportBatchStageRuns.cs` (036b) as UNLISTED, because its batch lookup is now an ownership parent. Per the ruling, 036b round 2 routes and lists it.

## Review fix (2026-12-08, adversarial review F1)

`ConfiguredOwnerTeam.ResolveInCustomerUnitAsync` compared only the customer's top unit with the team's top unit, so a customer unit configured AS the Secure Record unit (a direct child of the root) admitted the Secure Record Owners team. It now refuses with `OutsideCustomerUnit` when the customer's top unit is the Secure Record unit. It uses the existing check, `RestrictedContentOwnerTeam.IsSecureRecordUnit` (extracted from `IdentifyAsync`, which now calls it too), over `SecureRecordOwnerTeam.ResolveSecureBusinessUnitAsync`. An ambiguous Secure Record unit name gives `CustomerUnitUnresolved`. The method now takes `IConfiguration`. Tests in `ImportBatchDecisionOwnerTests`: `TheCustomerUnitIsTheSecureRecordUnit_Refuses` (Decision Record, StoredFile, stage run; team by id) and must-not-fire `TheCustomerUnitIsNotTheSecureRecordUnit_ById_Resolves`.
