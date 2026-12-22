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

## uac-r2 verdict round (2026-12-22, at d0815af753): CHANGES, all taken

This section supersedes the text above and below where they differ.

- **Order (#4436, fixed here).** The caller's check now runs before `EngineTaskOrigin.RefusalAsync`, so an absent Action and an unreadable one give the same 403.
- **Confirm.** `ConfirmAsync` takes a `ClosureCaller` and makes the same check before its origin check, with the same 403.
- **Bulk.** `ClosureCaller.RefusedActions` remembers refusals (never an allow) per Action for one request, so many Tasks under one refused Action ask once. A probe fault counts as a refusal for the rest of that request.
- **`ExpectedSourceAction` is `required`.** The repeat close has its own test: the Task is re-pointed during the repeat, after the check.
- **Write-time check.** The close's and the confirm's writes re-read `sprk_sourceaction`; if it moved, the answer is 409 `row_changed` and nothing is written.
- **`rules.closure.completion_refused` (new, 422).** Used only for the record's own final refusals (`CompletionCodes.All`). Every other failure, a refused create included, keeps 503 `completion_not_enqueued`, because closing again can help.
- **Client sentences** for `source_action_not_writable` and `completion_refused`.
- **Rulings.** A failed access check stays 403, and the log names the Task and the checked row. Write on both the Task and its Action is needed for every close, `NotApplicable` included.
- **Generic event complete route:** already tracked as [#4428](https://github.com/spaarke-dev/spaarke/issues/4428).

Seeding proofs, each restored afterwards. Every seed failed only its own tests:
- repeat without the expected Action, confirm without the check, close write without the re-read, and no refusal memory: 7 failed / 225 passed;
- origin check first, and an allow remembered: 3 failed / 229 passed;
- every refusal treated as final, and confirm write without the re-read: 2 failed / 193 passed.

Scoped re-check (Sonnet) of the fix diff: one F1, fixed (a refused create such as a record number collision was answered as final). It also led to the confirm's write-time check.

## Adversarial review (Opus, one full pass, at 57f650d1e3)

- **F1 (fixed).** Time of check versus time of use. The close checked the caller on the source Action from its own read of the Task, but `CompletionActionEnqueuer.RecordAsync` reads the Task again and files the completion Action under that read's `sprk_sourceaction`. A person could natively re-point the Task (with the matching intent key, which passes K3) between the write and the record.
  - Fix: `RecordedTaskOutcome.ExpectedSourceAction` (an init property, so no other caller changes). `ClosureService.RecordCompletionAsync` passes the Action it checked. The enqueuer refuses `rules.completion.stamp_mismatch` when the Task's source no longer matches it. The close then answers 503 `completion_not_enqueued` with that reason, and a repeat close re-reads the Task and checks the caller on the new Action (403).
  - Tests: `ClosureServiceTests.TaskRepointedAfterTheCheck_RecordsNothing` (the rig gains `RepointAfterWrite`) and `CompletionActionEnqueuerTests.ExpectedSourceAction_MustBeTheTasksOwn` (must-fire and must-not-fire).
  - Seeding proof: with the enqueuer check disabled, exactly those 2 tests fail (425 pass). Restored.
- **F2 (fixed).** Comments and the OpenAPI description now name the source-Action requirement:
  - the `RulesClosuresEndpoints` header and the close `WithDescription`;
  - the `ClosureService` Identity paragraph;
  - the `ClosureCaller` doc;
  - the guard's "Why" paragraph and the first sentence of `Preconditions`.
- **K2 (filed: [#4436](https://github.com/spaarke-dev/spaarke/issues/4436), `defer-issues.md`).** A forged source link reveals whether an `sprk_event` id exists (422 versus 403). Pre-existing, and nothing is written.
- **K3.** The bulk "others go on" case is not shown for this refusal, because every rig Task shares one source Action. Continuation is structural (the refusal is returned, not thrown) and is proven by `Bulk_TwoSucceed_OneForbidden`.
- **K4.** Bulk asks one more uncached access probe per item, up to 200. A per-request memo is possible if it is ever measured as slow.
- **Design note, for uac-r2 and the owner.** A caller with Write on the Task but not its Action now cannot close it at all, even with an outcome that records no completion Action. This matches the guard and the POML goal.

## Gates

- BFF build: 0 errors.
- Closure and enqueuer tests (fresh build): 427 passed.
- Full ArchTests at 57f650d1e3: 3595 passed.
- Final gates at c821682f46: BFF build 0 warnings / 0 errors; Rules filter 4871 passed; full ArchTests 3595 passed.
- Publish size, measured with Compress-Archive on fresh `git archive` trees:
  - master base `d3446e4eb4`: 44,494,549 bytes, 185 files;
  - branch `57f650d1e3`: 44,495,143 bytes, 185 files;
  - delta: **+594 bytes**. The F1 fix adds a few lines, so the delta stays negligible.
- CVE scan (`dotnet list package --vulnerable --include-transitive`): no vulnerable packages. No package was changed.
- Placement: in the BFF, inside the existing closure service (`.claude/constraints/bff-extensions.md`: the close's authorization lives with the route and its service). No new endpoint, service, DI registration, package or background work.
- §11: Existing: `ClosureCaller.CanWrite` and the route filter's decision. Extension: the same check, asked for one more row, plus one error code and one init property. Cost of doing nothing: once 408b part B wires a right source, a caller who may write a Task but not its Action records and enqueues a completion Action on that Action.

## Gates after the uac-r2 round

At `7cabad30a4` (master `85a648c47b` merged in):
- Rules filter: 4881 passed. ArchTests: 3595 passed (three shards: 781, 1454, 1360).
- Client `DocketClosing` tests: 76 passed; `docketClosingService.test.ts` alone: 51.
- Publish size (Compress-Archive, fresh `git archive` trees): master 44,494,562 bytes, branch 44,497,052 bytes, 185 files each; delta **+2,490 bytes**.
- CVE scan: no vulnerable packages.

rework: fix-round-2 task 409c
