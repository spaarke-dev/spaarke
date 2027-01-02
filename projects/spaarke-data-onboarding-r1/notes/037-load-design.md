# 037 Load stage: slices and design

Status 2027-01-02: slices and the shape of slice 1 agreed with uac-r2, with the rules below. Slice 1 merged: PR #5216, dc1053e66b. Slice 2 is being built.

## What exists

- The bulk writer creates and updates by landing key, suppresses flows, stamps Don't Monitor and keeps a ledger per (batch, table, chunk). The ledger is in memory only. The job does not call the writer yet.
- Validate has the parts the load asks again: `AcceptedRows`, `RoleCheck`, `AutomationCheck`, `MatchConfirmations`, `UsersMapResolver.PrepareAsync`, `FieldMappingRules`, `TriggerPolicyCodeColumns`, the owner and person answers clients, `LoadOrderPlanner` (pass 1 and 2).
- Every R1 table is closed to loads (`RecordInvariants.ClosedToLoads`) until slice 4f of 015.

## Slices, one PR each

| # | Content |
|---|---|
| 1 | The writer's contract for more than one pass: update-only later pass, ledger key with a part, an explicit statement when no policy applies; `againstDataverse: update` refused on `sprk_communication` |
| 2 | The durable ledger in staging: created record ids, `DontMonitorStamped`, the version of the checks; lasting refusals and recorded row faults judged again under another version; `CreatedByBatchId` |
| 3 | `LoadGate`: status, approved fields, mapping version, report, content and policy hashes, loading identity |
| 4 | Asked again directly before the first write: role, automations, rules hash, policy codes, landing keys Active, record types, import window, people, confirmed matches |
| 5 | The writer per write block: batch status and approval read again, parents judged again; update by record id and row version (D-ON-28) |
| 6 | `LoadStage`, first pass: plan order, one call per level, lookups resolved to ids, owners asked after the parents exist, counts, resume |
| 7 | Second pass: deferred lookups, `without` rows, contacts of an organization; its line in `LoadWriters` |
| 8 | Starting the load (start rule, guard entries) and the staged BFF passes |
| 9 | The gates before the first load in an environment, with the schema and scripts they need |

Before code to uac-r2: slices 5, 7, 8, 9, who settles a listed row (with 062), and slice 4 in short: one line per check with its source, the identity that asks, and what happens when the answer cannot be read (always: nothing is written). Slices 2, 3 and 6 go there finished, at a full SHA. Independent reviews: two for 4, 5 and 6, one for the others. A change to the list of tables closed to loads goes to uac-r2 first.

## Slice 1, shape

1. `BulkWriteRequest.Pass`: `First` or `Later`, and `Level` (0 and up). Both are required, no default; they come from the plan. Both are in the ledger key and in the chunk hash, so a later pass or a second level never meets the chunks of the first.
2. `Later` only updates. It sends the supplied columns and no landing column, owner, creator or stamp; `sprk_sourceetag` stays. A row that is not there is refused with a code of its own and nothing is sent for it. The stored row must carry this batch and this source; otherwise refused with a code.
3. `Later` takes only columns the caller names as deferred (`DeferredColumns`); another column refuses the call. All invariants run as for any update.
4. On the four tables that take the stamp, a `First` call needs `TriggerPolicy` or `NoTriggerPolicyApplies = true`. Neither, or both, refuses the call before the first read. `Later` takes neither.
5. `againstDataverse: update` on `sprk_communication` is refused when the mapping is loaded, with its own code. The list of such tables is in the shared library (`RecordInvariants`), for the job's loader and, in slice 5, for the writer.
6. Tests: a stamped row refused in pass one is not created by pass two, and pass one again creates it with the stamp; same batch and table, two passes and two levels, each chunk sent once; a row of another batch; an undeclared column; each policy combination per table; `skip` and `flag` leave a captured message as it was.

### Rules added with the agreement

- A landing column that cannot be read on a later pass is refused with a code of its own, not as another batch.
- `DeferredColumns` refuses, by table and with a code: every filing column and parent link that owner, container, level or core stamps follow, and every column the batch's trigger policy tests. The lists come from the shared code. Refused when the mapping is validated, and again in the writer. A parent in the same table goes by `Level`; a circle is refused.
- A later pass fills and does not overwrite: the update goes on the row version that was read, and only where the column is empty. The same value already there: nothing is sent. Another value: refused with a code and listed. An own write that landed and answered with a conflict is not such a case.
- The record a deferred lookup names is judged as in the first pass.
- A resumed load with another level for the same row writes nothing twice.
- `sprk_communication` with `update`: until slice 5 the writer refuses it too if a request can reach it; if none can, a test says so.
- Logs and refusal lists hold ids, codes, counts and column names only.

### For later slices

- Slice 3: `NoTriggerPolicyApplies` is set only when the approved batch, read again, has no policy text, no policy hash and no approved policy hash; one without the others refuses. A guard lists the files that name it. The approver sees "no trigger policy" as a statement of its own before the approval.
- Until slice 5 writes the deferred lookups of a matched row by record id and row version, a load that has such rows is refused before the first write, with a count.
- Slice 6: the order between tables, and events under an event or a communication: agreed with conditions (private notes). A resume computes the same levels as the run it continues.
- Slice 6 also: the two event lookups `sprk_regardingevent` and `sprk_regardingcommunication` lose their `deferred` mark in the descriptor and the canonical format is generated again. Until then a mapping that fills either is refused when it is loaded.
- Slice 3, or the first product caller: in both passes the writer reads the two policy columns of the batch. `NoTriggerPolicyApplies` on a batch with a text or a hash, a policy whose hash is not the batch's, and columns that cannot be read each refuse the call.
- Slice 6, tests: levels come from the stored plan or from the same frozen rows; a parent that is there already on a resume does not move its children to another level.
- To uac-r2 before a change: `DeferredColumnRule` and the lists it reads, `PassRefusal`, `LaterOutcome`, the skip in `ApplyDecision`, `EnsureNoPolicyTestsAsync`, `NeverUpdatedByAMatch`, and the first product caller of the writer.

## Slice 2, shape: the durable ledger

1. **Created records.** After each confirmed create, also of a create settled by a read after an unknown outcome and of a row found with this batch's id, the writer records source id, record id and whether the row carries the Don't Monitor stamp, before the chunk is finished. These records belong to (batch, table), across passes, levels and rounds.
2. With them the writer states `CreatedByBatchId`. A row that was created and whose record is gone is refused with a code of its own and never created again. A row that was created is not reported as created a second time; the stamped total counts each record once.
3. **Checks version.** A chunk's entry carries the release of the checks. An entry without unwritten rows holds under every version. One with unwritten rows (refusals and row faults alike) holds only under its own version; under another the chunk is judged again. A version that cannot be told refuses the load.
4. **Round.** `BulkWriteRequest.Round` (0 and up, required) is a part of the ledger key. A resume keeps its round. A higher round loads the same rows again on purpose, with the same or with changed content.
5. A refusal because of the loading identity is not lasting.
6. **Store.** `StagingBulkWriteLedger` (job, `Stages/Load`) keeps entries, start marks and created records in the staging ledger area, create-only. An entry that lacks a field, `DontMonitorStamped` included, or cannot be read stops the load; it never reads as 0 or as absent. No column value is stored.
7. A row that a later run finds counts as created by this batch when it carries the batch's id and its source key, the Migration origin where the table has that column, and was created by the loading identity. What was not read or not stated is a no. A row with the batch's id that does not fulfil this is refused with a code of its own. Only the create writes the batch's id: an update never does, and in slice 5 a matched record never gets it. The staged BFF passes (slice 8) name their own creates in the ledger.
8. On a resume of the same round the rows of a finished chunk are not read again. Whether their records are still there is a question of the verify stage (061), which reads back every created record.
9. A row that one release wrote stays written: when a chunk has entries of several releases, only a row that is unwritten in every one of them is replayed as unwritten. A written row that a newer rule refuses is listed with a code of its own, not as unwritten.
10. Known limit: a create that landed, was not recorded, and whose record was deleted before the next run is created again.
11. `onboarding.written_row_refused` is known only to the run that saw it, so the load stage (slice 6) keeps it in its own run's report. The validation's tie by batch id and key (`DedupeDecisions`) asks for the loading identity too (slice 4).

### For later slices, from the agreement on slice 2

- The first product caller takes `LoadingIdentityId` from `WhoAmI` on the connection the writer sends on, at each start and resume, never from a setting.
- 061 and 062 read each record of the ledger fresh before they act on it: it still carries the batch's id and the row's source key, otherwise it is listed and left alone; unreadable stops.
- Slice 5, in its shape: for each reader that recognises an import by the batch's id, what happens to a matched record, and how the load's report names it.
- Slice 8: a staged pass names only creates that Dataverse confirmed to it, with the same checks on a found record.
- To uac-r2 before a change: `OwnCreateFound`, `CreatorRefusal`, `CreatedRecordGone`, the place that states `CreatedByBatchId`, `WrittenRecordOf`, `WrittenRowRefused`, the choice of a ledger entry per release, the guard `OnlyACreateCarriesTheBatchId` with its list, and a second writer of the ledger.
