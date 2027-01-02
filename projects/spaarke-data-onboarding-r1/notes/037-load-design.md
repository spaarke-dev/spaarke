# 037 Load stage: slices and design

Status 2027-01-02: inventory done, slice 1 is with uac-r2 for its shape. No code yet.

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

Before code to uac-r2: slices 1, 5, 7, 8, 9, and who settles a listed row (with 062).

## Slice 1, proposed shape

1. `BulkWriteRequest.Pass`: `First` (default) or `Later`, and `Level` (0 and up). Both are in the ledger key and in the chunk hash, so a later pass or a second level never meets the chunks of the first.
2. `Later` only updates. It sends the supplied columns and no landing column, owner, creator or stamp; `sprk_sourceetag` stays. A row that is not there is refused with a code of its own and nothing is sent for it. The stored row must carry this batch and this source; otherwise refused with a code.
3. `Later` takes only columns the caller names as deferred (`DeferredColumns`); another column refuses the call. All invariants run as for any update.
4. On the four tables that take the stamp, a `First` call needs `TriggerPolicy` or `NoTriggerPolicyApplies = true`. Neither, or both, refuses the call before the first read. `Later` takes neither.
5. `againstDataverse: update` on `sprk_communication` is refused when the mapping is loaded, with its own code. The list of such tables is in the shared library (`RecordInvariants`), for the job's loader and, in slice 5, for the writer.
6. Tests: a stamped row refused in pass one is not created by pass two, and pass one again creates it with the stamp; same batch and table, two passes and two levels, each chunk sent once; a row of another batch; an undeclared column; each policy combination per table; `skip` and `flag` leave a captured message as it was.
