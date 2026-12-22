# Task 409c: the close checks the caller on the source Action

Written 2026-12-22. Source: the first precondition in `tests/Spaarke.ArchTests/RightSourceWiringGuardTests.cs` (uac-r2 route pass K1, 2026-12-13). The 408b gate check found it unmet and blocking 408b part B.

## The gap

`ClosureService.CloseCoreAsync` (quick close, bulk items and the repeat of a close) checked Write on the Task (the route filter) and on each block sibling (`ClosureCaller.CanWrite`), but never on the Task's source Action (`sprk_sourceaction`). `RecordCompletionAsync` → `CompletionActionEnqueuer.RecordAsync` then records the completion Action and enqueues `rules.evaluate` for it. Today the production `RightSource` (Unavailable, 503) stops every close first. Once 408b part B wires a source, a caller who may write a Task but not its source Action could record and enqueue on that Action.

## Change

- `ClosureService.CloseCoreAsync` adds a check after the K3 origin check (`EngineTaskOrigin`) and before step (3), the right seam: `CallerMayWriteAsync(caller, action)`. This is the route filter's own decision (`RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync`, Write on `sprk_events`, asked as the caller through `ClosureCaller.CanWrite`). Allowed means Read and Write.
- Because the check runs before step (3), it also precedes step (5), the repeat that re-runs the enqueue, and step (8).
- Refusal: 403 `rules.closure.source_action_not_writable`, with one constant text. No Read, no Write and a check fault give the same answer, and the Action id is never named. In bulk, the item is `forbidden` with that code and the other items go on.
- `CallerMayWriteAsync` is the fail-closed try/catch the sibling loop already used, pulled out so both checks share it. The sibling behaviour is unchanged.
- `RightSourceWiringGuardTests.Preconditions` gains a STATUS line saying this precondition is met. The test asserts the line names the code. The guard stays armed: nothing sets `RightSource`.

## Why here (order)

- After the K3 origin check: that check re-derives the Task → Action link from what a person cannot set. Before it, `sprk_sourceaction` is a person-forgeable stamp, so checking access on it would ask about a row of the forger's choosing.
- Before the right seam: the guard requires it, and it keeps the 503 of the production seam from hiding a 403.

## Tests

- Unit (`ClosureServiceTests`):
  - `SourceActionNotWritable_Is403_BeforeTheRightSeam_AndNothingIsWritten` (not writable, and fault): the seam is never asked, no sibling is asked, and nothing is written, claimed or enqueued.
  - `SameCloseAgain_SourceActionNotWritable_Is403_AndEnqueuesNothingNew`.
  - Four existing assertions on the exact access-check list now include the source Action first.
- Auth (`ClosureAuthTests`; real filters and probe):
  - `SourceActionWithoutWrite_IsOne403_AndNothingIsWritten`: Read-only, no rights and a fault give byte-identical bodies, asked with the caller's token.
  - `Bulk_SourceActionWithoutWrite_IsForbiddenPerItem`.
  - `ProductionRightSource_SourceActionWithoutWrite_Is403`: 403, not the seam's 503.
  - The fixture grants Read/Write on the rig's source Action by default. The strict call-order assertion now reads Task → source Action → sibling.
- Test scope: the contract plus the repeat path and the production-source ordering, both named in the POML. Nothing beyond that.

## Seeding proof

With the check disabled (`if (false && ...)`), the closure filter gives 11 failed / 390 passed. All 6 new 409c must-fire tests fail, and so do the 5 call-order assertions. After restoring the check, 401 pass.

## Out of scope, for uac-r2

- **Confirm** (`ClosureService.ConfirmAsync`) also acts on the source Action: it applies a held intent of that Action's plan. It asks the same right seam but does not check the caller on the source Action. The guard's precondition names only the close, so confirm is unchanged here. Question for uac-r2: should confirm take the same check before 408b part B?
- **K (known limit, unchanged precedent):** `DecideRouteRecordAsync` folds a probe fault into NoRead, so a transient fault answers 403 (not retryable 503). The sibling check accepted by uac-r2 does the same.

## Gates

See the PR. BFF build, the closure filter (401 passed), the full ArchTests, the Rules filter, publish size and the CVE scan.
