# Task 063b notes: the runner core's row store, ids, codec and heartbeat

Design: `notes/task-063-design.md` §2.1, §2.3, §5 and §7 (row 063b). 063b adds new code only. Nothing in `src/server/api/Sprk.Bff.Api/Services/Intake/**` changes (`git diff 1d6cfd7cb3 -- …/Services/Intake` is empty). 063c makes intake delegate.

## 1. What was added

All new types are in `src/server/api/Sprk.Bff.Api/Services/Ai/DurableWorkflows/Runner/` (namespace `Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner`):

| File | Type(s) | Replicates (intake, at the base) |
|---|---|---|
| `DurableRunRowStore.cs` | `DurableRunRowStore<TState>` | `IntakeRunStore`: `ReadRunAsync`, `TryClaimAsync`, `WriteRunAsync`, `RefreshClaimAsync`, `ReleaseClaimAsync`, `RecordExternalStepResultAsync`, `StopAwaitedStepAsync` (fence plus terminal write), `MarkContinuationEnqueuedAsync`, `RecordRedriveAsync` |
| `DurableRunRow.cs` | `DurableRunRow<TState>`; the outcome records and enums (claim, fenced write, stop, fail-held, redrive); `DurableRunDispatchRules<TState>`; `DurableRunStop` | `IntakeRunSnapshot`, `IntakeExternalWriteResult`, `IntakeRedriveMark` |
| `IDurableRunState.cs` | `IDurableRunState`, `DurableRunClaim`, `DurableRunHold`, `DurableRunAwaiting` | The `IntakeRunState` members the store touches |
| `DurableRunStateCodec.cs` | `IDurableRunStateCodec<TState>`, `DurableRunStateCodec<TState>` | `IntakeRunState.Parse` and `Serialize`, with the 20 000-character cap and intake's error text |
| `DurableRunClaims.cs` | `DurableRunClaims` | Claim lease 15 min, same-job takeover at 1 min, heartbeat clamped to 5–20 s, `OwnerFor`, `CanTakeOver`, `IsTerminalStatus` |
| `DurableRunIds.cs` | `DurableRunIds` | `NameGuid` (an added copy of intake's; intake's own copy is not moved), `For(key, idem)`, `HarnessKeyFor` (the `wf:` prefix) |
| `DurableRunHeartbeat.cs` | `DurableRunHeartbeat`, `DurableRunHeartbeatCallbacks` | `IntakeRunJobHandler.WhileHeartbeatingAsync` (H:921-981) |

The core **logs nothing**:
- The store answers with outcomes.
- The heartbeat takes callbacks for the caller's claim-lost exception and its log lines.
- A lost claim is an outcome (`ClaimLost`, or `false` from `RefreshClaimAsync`). 063c turns it into `IntakeClaimLostException` at the same point as today (design §9.6).

**DI: not registered.** No BFF type resolves or constructs any core type yet. `grep` finds no use outside `Runner/`. 063c constructs the store inside `IntakeRunStore`, and 063h registers the generic handler. A registration now would be dead code that no test exercises.

## 2. Tests

| File | Tier (ADR-038 KEEP path) | Tests | What they pin |
|---|---|---|---|
| `tests/integration/data-mutation/DurableRuns/DurableRunRowStoreTests.cs` | data-mutation | 20 | 11 byte-equal scenarios against today's `IntakeRunStore` and 9 behaviour tests (listed below) |
| `tests/unit/domain/Ai/DurableRuns/DurableRunCoreDomainTests.cs` | domain | 12 | `NameGuid` golden vectors (fixed GUID literals, computed independently in Python) equal intake's `NameGuid` and `RunIdFor`; `For`/`HarnessKeyFor`; claim constants and `Heartbeat` equal intake's for every input; takeover ages; `IsTerminalStatus`; codec cap and text |
| `tests/unit/domain/Ai/DurableRuns/DurableRunHeartbeatTests.cs` | domain | 8 | Beat every interval, stopped before return; taken over → work cancelled → claim lost (also when the work returns anyway, or the refresh throws claim-lost); transient beat failure retried; caller cancel is not claim lost; work exceptions pass through. `FakeTimeProvider`, 5/5 repeated runs green |

**How byte-equality is checked.**
- Each scenario runs twice, each time on a fresh `IntakeRunTestBed` (intake's own in-memory Dataverse, with row versions and conditional writes), seeded with the same recorded row:
  - once through `IntakeRunStore`;
  - once through `DurableRunRowStore<IntakeShapedState>`, with parent lookup `sprk_servicerequest`.
- The assertion compares every `IGenericEntityService` call, rendered exactly:
  - method;
  - table and id;
  - column list and its order;
  - row version;
  - field order and values (OptionSetValue, DateTime with its Kind, DBNull);
  - the state JSON, character for character.
- It also compares the run row each store leaves behind.
- The recorded state is realistic: classification, a requester note with `'&<>"` characters, completed stages, a route, a stored engine result under the staging root (stored relative), dispatch attempts and a continuation marker.
- `IntakeShapedState` is a test-only adapter: it maps `IDurableRunState` onto `IntakeRunState`, which 063c will implement explicitly. Its codec is intake's own `Parse`/`Serialize`.

Byte-equal scenarios:
- claim of a free run;
- claim of a held run, which clears the attention columns;
- claim refused because another job holds it;
- claim lost to a race;
- fenced write that mutates state, writes a stage field and refreshes;
- releasing write with status and completed date;
- fenced write retried after one conflict;
- fenced write lost after three conflicts;
- write after the claim was lost;
- refresh, own release, and release of another's claim;
- external result bound to its dispatch, of another dispatch, and the timeout skip at the current and a stale attempt;
- stop fence: held, busy, and another dispatch;
- a fail's fence and terminal write (compared with intake's first and last write; intake's triage writes in between stay intake's);
- continuation marker: new, already present, and on a terminal run;
- re-drive marker: held, not held, plain, terminal, another job type, unreadable state, missing row.

Behaviour tests:
- claim race (same version, exactly one wins);
- takeover at 59 s / 60 s, and at 15 min minus one tick / 15 min;
- no row version: nothing is written;
- fenced retry keeps step results written concurrently (applied to the state as stored); three conflicts lose the claim and write nothing;
- release as a no-op;
- external result bound to its execution id, written once, never on a terminal run;
- stop fence, then fail: an already-held run, a wrong code, and a re-drive claim each leave the hold standing; the terminal write is last and is never repeated;
- re-drive with `requireHeld`, and the count;
- a generic store reads no parent column; a parent column that is one of the run's own columns is refused.

**Seeding proof (2026-12-11).** I made two temporary changes to `DurableRunRowStore.cs`:
- swapped the order of `sprk_errorcode` and `sprk_errormessage` in the held-claim write;
- moved `sprk_lastredriveon` on by one tick.

Two byte-equal tests failed: held-run claim and re-drive marker. I restored the file from a copy; all 20 pass again.

## 3. 063a guards after 063b

- `RunnerCoreConsumerCensusTests` reported, as designed: `NEW Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner.DurableRunRowStore`1 (FailHeldRunAsync -> IGenericEntityService.UpdateIfRowVersionMatchesAsync)`.
  - The type is now pinned, with its reason, in both `ClaimWriters` and `TableWriters`.
  - The claim census also asserts that it is found.
- `RunnerCoreDependencyDirectionTests` passes on the new code: no reference to `Services.Intake`, compiled or in source; the intake names in doc comments are stripped before the scan.
  - It now also asserts, so it is not vacuous, that `DurableRunRowStore`1` and `DurableRunHeartbeat` are scanned and that `DurableRunRowStore.cs` is read.
- `OnBehalfOfProducerGuardTests` is unchanged and green; the core writes no run record.
- `ExternalDocumentNarrowingGuardTests` (task 188 r4e, uac) reported the eight `DurableRunRowStore`1` write members as NEW generic update writers. Each writes only the `RunEntity` constant (`sprk_processingjob`), never a document. So each is listed in `GenericWritersThatUpdateNoDocument` with the same reason as intake's matching `IntakeRunStore` member, and it does not call `InheritedAccessPermission.RefuseAppOnlyWrite`. uac-r2 may want to see this list. 063c leaves intake's entries in place while `IntakeRunStore` still holds its request writes.

## 4. Results (2026-12-11, at the 063b working tree, `-p:NuGetAudit=false`)

| Check | Result | Baseline (063a) |
|---|---|---|
| BFF build | 0 warnings, 0 errors | — |
| New tests (40) | 40 passed | — |
| Intake parity set (same filter, regenerated identical) | **1132** passed, 0 failed, 0 skipped | 1132 |
| Run-record set (same filter, regenerated identical) | **553** passed, 1 skipped (widget not built), 554 total | 553 + 1 |
| Intake ArchTests | **13** passed | 13 |
| 063a guards | 20 passed | 20 |
| Full ArchTests | first run: 3402 passed, 2 failed (below); rerun after the fix: see the PR description | — |
| `dotnet format whitespace --verify-no-changes` over the 12 changed .cs files | exit 0 | — |
| Release publish of the BFF, base `1d6cfd7cb3` against head | +43 060 bytes in total (149 145 090 → 149 188 150, +0.03 %); `Sprk.Bff.Api.dll` +54 784 bytes; same file set | — |

## 5. Where the design was wrong or unclear, and what I did

1. **`DurableRunIds` / `DeterministicIds.NameGuid`, "S:181 moved" (§2.1).**
   - The task says to ADD `NameGuid` in the core and to leave intake's copy where it is (063c moves it, with golden vectors, §9.1).
   - `NameGuid` is a member of `DurableRunIds`. There is no separate `DeterministicIds` type.
   - Its golden vectors already assert equality with intake's `NameGuid` and `RunIdFor`, so 063c's move has a test waiting for it.
2. **`DurableRunRow` is generic (`DurableRunRow<TState>`), and parent lookups are configured at construction.**
   - §2.1 lists a non-generic snapshot, and §2.3's `IsSameRun` reads `r.RequestId`. A request id in the core would break §2.3 ("never names a request").
   - So the store takes `parentLookups` (intake: `sprk_servicerequest`), reads them before its own columns (intake's column order exactly), and exposes them as `Parents` / `Parent(column)`.
   - 063e's `IsSameRun` is then `r => r.Parent("sprk_servicerequest") == requestId && r.JobType == 7`.
3. **The stop and fail split.** Intake's `StopAwaitedStepAsync` does, in one method:
   - the fence write;
   - a fail's triage work (an intake concern);
   - the terminal write.

   The core splits this into `StopAwaitedStepAsync` (the fence, `Held`/`NotApplicable`/`Busy`), `FailHeldRunAsync` (the terminal write, re-checked on every re-read) and `IsFencedForFail` (the finish-a-half-done-fail precheck). The triage stays intake's, between the two calls. The terminal status is still written last. The byte-equal test compares the fence and the terminal write with intake's first and last writes.
4. **Intake-specific dispatch facts are predicates** (§2.4): `DurableRunDispatchRules<TState>(ExecutionBelongsToStep, IsCurrentAttempt)`. The tests' rules wrap `IntakeEngineDispatchId`, as 063c will.
5. **`IDurableRunState` needs `HasStepResult` and a typed `Awaiting`.**
   - §2.1 lists `Awaiting` without giving its type. I added `DurableRunAwaiting(Step, Since, Dispatched)`.
   - I also added `HasStepResult(step)`, so the core never reads a harness's step-result type.
6. **`DurableRunState` (the generic state, with `CancelRequestedOn`) is listed in §2.1 but is not in 063b's §7 row.** It is not built here. It belongs with the first generic run (063e/h), together with its own codec.
7. **`RecordExternalStepResultAsync` and `MarkContinuationAsync` keep intake's retry asymmetry.** A third concurrent change throws `DBConcurrencyException`; it does not return. The fenced write and the re-drive instead report the loss as an outcome.
