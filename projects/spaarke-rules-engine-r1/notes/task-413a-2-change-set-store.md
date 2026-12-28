# Task 413a-2: `sprk_rulesimulation` registration (D4) and the recalculation change-set model and store

> spaarke-rules-engine-r1 task 413, sub-slice 413a-2 (FULL rigor). Binding design: `notes/task-413-design-escalation.md` (D2 answer, D4, 413a decisions 1, 2 and 4). Branch `work/spaarke-rules-engine-r1-t413a2`, on top of e5dab23596 (413a-1). Out of scope: compute, apply and rollback (413a-3); job, release handler and module registration (413a-4).

## 1. What was built

| Piece | Where | What |
|---|---|---|
| D4 registration | `Services/RecordCreation/RecordTableRules.cs` (the one new block after `sprk_processingjob`) | `sprk_rulesimulation`, `Kind = Child`, `CreatedOnlyByItsWriter = true`, nothing else. |
| Change-set model | `Services/Rules/Recalculation/ChangeSet.cs` | `ChangeSetItemKind` (Changed, Created, Superseded); `ChangeSetMatchKey` (source Action, rule key, member key); `ChangeSetItem` (factories only: Task id, column, before, after, key, new-version intent id; `Problem()`); `SecureWaiting(int Partitions, int Items)`; `RecalculationChangeSet` (run id, items, unchanged/held/error counts, `SecureWaiting?`, `MaxItems = 5000`, `IsTooLarge`, derived counts, `Problem()`). |
| Report format | `Services/Rules/Recalculation/ChangeSetReport.cs` | Deterministic JSON (`spaarke.rules.recalculation-report/1`): run id plus one line per item. Read is strict (unknown member, other schema or run, unknown kind, or an invalid item: the report is not read). |
| Store | `Services/Rules/Recalculation/ChangeSetStore.cs` | `SaveAsync(changeSet, requestedBy)`: validate, then the size check, then the row (Running, counts), then the report through `StoredFileService.CreateForAppAsync` (purpose Rules simulation report, parent the row), then the row's `sprk_reportfile`, Completed and `sprk_completedon`. A refused report marks the row Failed. `LoadAsync(runId)`: the row (kind, domain, Completed, its own report id), then the report through `OpenForProcessingAsync`; the row counts must equal the report. Codes `rules.recalc.too_large`, `.invalid`, `.owner_unresolved`, `.report_refused`, `.conflict`. |
| Deterministic ids | `Services/Rules/Release/ReleaseManifestRow.cs` | `RecalculationSimulationIdFor(runId)` and `RecalculationReportFileIdFor(runId)`, in the rules-engine namespace, following the `EventTypeIdFor` precedent. |

No DI registration and no package, so there is no publish-size or CVE delta for this slice. The store is registered by 413a-4 in `RulesModule.Recalculation.cs`.

## 2. The `RecordTableRules` registration and why (for uac-r2)

```csharp
new RecordTableRule
{
    Table = "sprk_rulesimulation",
    Kind = RecordTableKind.Child,
    CreatedOnlyByItsWriter = true,
},
```

| Rule | Chosen | Why |
|---|---|---|
| `CreatedOnlyByItsWriter` (whole-table writer-only) | Yes | The row's counts, status and report lookup are what an approver approves and what rollback reads. Only the BFF application user holds Write on the table (data model, Security), and the generic update paths (Update Record node, output mapping, field-mapping push) run app-only as that same user, so they could re-point the report or change the counts. A generic delete would remove a rollback record. This is the same mechanism uac-r2 asked for on `sprk_processingjob` after task 401. |
| Versus uac-r2 review 10.2 (`GenericCreateRefused` plus every column but `sprk_name` writer-only) | Stricter, covers it | 10.2's form leaves generic update of `sprk_name` and generic delete open. It would also make the repair pass sweep the table, because the pass skips only whole-table writer-only tables. Keeping it out would then need an entry in `RecordCreationService.Repair.cs`, which 408b is editing in parallel. The whole-table flag refuses everything 10.2 refuses, plus those two. |
| `WriterOnlyColumns` | Empty | The table-level refusal already covers every column. |
| `GenericCreateOnlyRefused` | No | It would leave update and delete open. |
| Mapping exclusion, owner exception, for-person, defaults, server-owned, fixed-after-create, pre-write rules, autonumber, search index | None | No generic create runs (all are create-time), and the owner is resolved by the writer with no parents (I-6). |
| Kind | `Child` | It is not a root, and `RecordCreatorPerson` stamps roots only. It is not in `ChildTables` or the lineage (10.2: no census, lineage or secure-role entry). |

The repair pass excludes it automatically (`RecordRepairPassJob.ExcludedTables` takes every `CreatedOnlyByItsWriter` table).

Guards updated in the existing style:
- `RecordTableRulesTests`: a new test with must-fire (create, update and delete refused, case- and space-insensitive) and must-not-fire controls (nothing else declared; `sprk_ruleset`, `sprk_storedfile` and lookalike names are unregistered).
- `RecordTableRulesRegistryGuardTests`: count 6.
- `WriterOnlyTablesUpdateGuardTests`: flagged list.
- `WriterOnlyTablesWritersGuardTests`: `RuleSimulationWriters` plus the IL must-not-fire test.
- `RecordOwnerAssignmentCensusTests`: an `UnscannedWriters` entry for `ChangeSetStore.cs`. The FR-27 guard needs a writer-only table's creator named there.
- The generic-path refusal theories gained `sprk_rulesimulation`, as `sprk_processingjob` did: chat create, chat update, chat delete, record-creation seam (three identities), output persistence, field-mapping push, update refusals and the repair-pass exclusion.

## 3. Decisions taken within the brief

- **Secure partitions are not stored at all, not even as a count.** The D2 answer says "nothing stored". 303 condition (b) and U-22 say the counts exclude secure events with no aggregate. The model carries `SecureWaiting` (two ints) for the caller to report; the store never reads it, and a loaded change set has it `null`. The type has no member that could hold an id, name or value, and a secure Task cannot be expressed as a `ChangeSetItem`.
- **The 5,000 cap counts listed items** (changed, created and superseded lines), checked before any read, owner question or write. `sprk_changedcount` counts distinct Tasks (the data model says "Tasks whose dates ... would change"), so one Task with two moved dates is one Task and two items.
- **A changed item needs a new date.** `EngineEventUpdate` cannot clear a date, so an item that clears one could never be applied. A changed item may have an empty before-value. **For 413a-3:** rolling back such an item would need a clear, which the writer cannot do; 413a-3 must hold it or refuse it.
- **Owner.** `ResolveOwnerAsync(ForRow("sprk_rulesimulation", [], callerSystemUserId: requestedBy))`: no parents, the acting user's business-unit team, and a refusal writes nothing. This is the 10.2 rule as written.
- **Row columns written:** name ("Recalculation {runId}"), domain Docketing, kind Recalculation 100000004, status, the six counts, owner, report file and completed-on. Not written: `sprk_processingjob` (the job is 413a-4), the release lookups (they need the 303 citation-lookup registration, which is a uac-r2 item), and `sprk_createdbyperson` (see open question 2).
- **Retry.** A retry gets the same row id, file id and bytes. A Completed row is `AlreadyStored`. A Running or Failed row with the same counts is completed. A row with other counts, kind or name is a `Conflict`.

## 4. Tests

New, in `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Recalculation/`:
- `ChangeSetModelTests`: item shape; the date columns equal the writer's `Fields()`; 9 invalid-item cases; created and superseded items listed and counted; 8 invalid-set cases; the 5,000 limit; secure is counts-only (a reflection must-fire test); secure items are not in the non-secure counts.
- `ChangeSetStoreTests` (over the real `StoredFileService` with in-memory blobs): the row holds counts only and the report is a Stored File; the owner question has no parents and names the acting user; an owner refusal writes nothing; 5,000 items are stored and load back; 5,001 are refused with nothing stored or asked; an invalid set is refused with nothing stored; secure must-fire (distinctive counts 4093/7919 appear nowhere in the row, the file row or the report, and the report bytes equal those of the same set without secure partitions); round trip; retry is AlreadyStored; retry after a refused report completes the same row; another set under the same run is a Conflict; load NotFound; load fails closed on 5 tampers.
- `ChangeSetTestSupport.cs`: fixtures.

## 5. Seeding proofs

A script applied each mutation, ran the slice tests (the `Recalculation` and `RecordTableRulesTests` classes, 167 tests, all passing at baseline), then copied the saved file back and confirmed it with `cmp`.

| Mutation | Failed / passed | Failing tests |
|---|---|---|
| Store adds the secure item count to `sprk_heldcount` | 1 / 166 | `ASecurePartition_LeavesNoTraceInTheRowOrTheReport_ItIsNotStoredAtAll` |
| Report writes the secure counts | 1 / 166 | same |
| `IsTooLarge` is `>= MaxItems` | 2 / 165 | `TheSizeLimit_Is5000Items_Inclusive`, `FiveThousandItems_AreStored` |
| `IsTooLarge` is `> MaxItems + 1` | 2 / 165 | `TheSizeLimit_Is5000Items_Inclusive`, `FiveThousandAndOneItems_AreRefusedTooLarge_AndNothingIsStoredOrAsked` |
| `SecureWaiting` gains a `Guid? Family` member | 1 / 166 | `ASecurePartition_CanHoldCountsOnly_NoIdNameOrValue` |
| Registry entry is `GenericCreateOnlyRefused` instead of writer-only | 3 / 164 | `RuleSimulation_IsWriterOnly_...`, `GenericCreateRefused_IsTheWriterOnlyTables_...`, `CreatedOnlyByItsWriter_IsTheThreeOntologyWriterTables_...` |

## 6. Verification

- BFF build: 0 warnings, 0 errors.
- Unit gate (`Rules|RecordCreation`, plus the suites whose table lists were edited): 5066/5066.
- ArchTests (full): 3391 passed, 1 failed (the file-store census: ChangeSetStore was a new caller), then the census entry was added (`ExternalFileStoreRouteCensusTests`) and the edited ArchTest classes re-run: 115/115. Net: 3392/3392.
- `dotnet format whitespace --verify-no-changes` on the 22 changed `.cs` files: clean.
- No package or DI change, so no publish-size note is needed.

## 7. Open questions (main session / uac-r2)

1. **A change set with no requester cannot be owned.** Decision 5 says a job- or release-started change set has no requester. 10.2's rule (no parents) then has no acting user, and the resolver refuses `record_owner_no_source`. The Stored File's own question (its parent `sprk_rulesimulation` is not an ownership parent) refuses the same way. 413a-4 cannot store a job-started change set until this is decided. Options:
   - (a) The job stores the change set only when a person started it, and a release-started recalculation waits for an approver to open it. This changes decision 6.
   - (b) A named owner for engine-written simulation rows: an org-level docketing team, through a new `RecordOwnershipContext` question like `ForOfficialRulesRelease`. This is a resolver hot path for uac-r2.
   - (c) The restricted-content owner team in the root, as for Official release files.
   **Recommendation: (b)**, decided by uac-r2 before 413a-4.
2. **`sprk_createdbyperson`** is not written, because "counts and statuses only". Four-eyes (413b) needs the requester recorded server-side. Recommendation: 413b writes it, or 413a-4 writes it when a person starts the run.
3. **Rollback of an item with an empty before-value** (section 3): 413a-3.
4. **Same run, same counts, other items (known limit).** `SaveAsync` matches an existing row to the change set by its counts only, because the row holds counts and statuses only. A second, different change set under the same run id with identical counts would be treated as the same one: AlreadyStored when the row is Completed; a new report over a Failed row otherwise. Run ids are per run, and 413a-3's compute is deterministic per run, so this does not happen on a real path today. If 413a-3 or 413a-4 can recompute under one run id, add a report content hash column, or compare the stored report before AlreadyStored.
