# Task 022 notes: guard, no third durable host in the BFF

Detector rule, master census and seeding proof: [`022-durable-host-detector.md`](022-durable-host-detector.md). Guard: `tests/Spaarke.ArchTests/NoThirdDurableHostGuardTests.cs`.

## Rigor

POML says STANDARD; ran at FULL (the task adds a `.cs` file, and it modifies `tests/**`, so Step 9.5 is mandatory either way). Model Opus, effort high.

## Deviations from the POML

- **The detector keys on the continuation, not on a self re-enqueue.** The POML's candidate ("submits a job of a JobType it handles itself") would not detect intake at all: `IntakeRunJobHandler` never enqueues `IntakeRun` from its own delivery. The engine completion and timeout handlers do, after recording the step on `IntakeRunStore`. The rule (notes §2) covers both the self case and the sibling case.
- **Allowed list = three intake types**, not one: `IntakeRunJobHandler`, `IntakeEngineCompletionJobHandler`, `IntakeEngineTimeoutJobHandler` (pipeline findings: "022's allowed list covers the `Engine/` handlers too").
- **Narrowing recorded** (POML constraint "or the detector is narrowed"): a store's own enqueue counts only inside the delivery of a handler that holds that store. This keeps `DocumentContainerRelocator`'s relocation-release retry out without a baseline entry. Baseline is empty.
- **Step 5 (notify intake-r1): not done by this agent.** Sending peer messages is the main session's job. **Open item for the main session**: tell intake-r1 before merge that its three types are allow-listed in this guard (and that task 063 moves the entries to the extracted core), and record the reply here.
- **Step 7 (TASK-INDEX) and the POML `<status>`: skipped** on the main session's instruction. Step 10.6 master sync skipped likewise.
- The ADR-052 amendment (task 060) was being drafted in parallel; the guard and its messages cite ADR-052 generally and do not depend on the amendment's text.

## Tests beyond the stated contract (one-line justifications)

- `FindContinuations_StoreOwnedAndIndirectlyNamedContinuations_AreReported`: proves the fixes for review findings 1-4 (sender sends, store-owned enqueue, base-type store member, indirect job-type forms); without it those fixes are untested.
- `JobTypeOf_BranchingGetter_FailsLoud`: proves review finding 5's fix (the getter is read exactly or the guard fails loud, never guessed).
- `FindContinuations_StoreQueuedRetryFromAnotherFeature_IsNotReported`: the must-not-fire twin of the store-owned rule, the relocation-release shape that exists on master.
- `FindDrift_SanctionedContinuations_ReportNothing`: the positive control of the ratchet machinery, as in the canonical `NavPropDiscoveryRatchetTests`.

## Step 9.5 quality gates

**Code review** (`/code-review medium`, one full pass over the file and `IlCallScan.cs`): 9 findings, triaged:

| # | Finding | Class | Action |
|---|---|---|---|
| 1 | Jobs sent through `ServiceBusSender` (from `ServiceBusSenderCache`) are not seen | F2 (guard gap on a real path) | Fixed: sender send/schedule methods count as a send |
| 2 | Excluding every store-owned body lets a store-enqueued runner escape | F2 | Fixed: a store's own code counts inside the delivery of a handler that holds it; must-fire fixture added |
| 3 | Store members inherited, via interface, or as extension methods are missed | F2 | Fixed (`TouchesStore`) |
| 4 | Job type via a local, hoisted local or conditional arm is missed | F2 | Fixed (`Feeders` / `NamedValues`); compile-time-built or passed-in types stay a K1 limit |
| 5 | `JobTypeOf` takes the first string in the getter | F1 (wrong mapping) | Fixed: exactly one named load and return, else fail loud |
| 6 | Every same-assembly dependency is a store candidate (false-positive path) | K2 (fails closed; none on master) | Documented in remarks and notes §6 |
| 7 | `GetValue` runs a type initializer; mutable statics | F2 (small) | Fixed: read-only fields only; a failing initializer fails loud with a clear message |
| 8 | `EnqueuedBy` used the outermost type | F2 (small) | Fixed: compiler-generated nesting stripped, author-declared nesting kept |
| 9 | Allowed reasons lacked an ADR citation (tests/CLAUDE.md) | F2 | Fixed: entries cite ADR-052; the reason test now requires `ADR-` |

Re-verification of the fix scope: the guard file's 11 tests pass; the master result is unchanged (intake only, baseline empty). No second full review pass (Step 9.5 rule 3).

**ADR check** (manual; no `adr-check` skill is invocable from this agent): no production code changed. ADR-038: the test sits in the `tests/Spaarke.ArchTests/**` KEEP path, xUnit, compiled fixtures rather than mocks, must-fire and must-not-fire controls, no numeric coverage target. ADR-052 / ADR-004: the guard enforces "no third host" and treats redelivery and re-sending the delivered contract as the sanctioned retry. `WorkloadPlacementDocDriftTests` phrases avoided in the file and the notes.

**Lint**: the ArchTests build treats warnings as errors (root `TreatWarningsAsErrors`); it builds clean.

## Results

See the completion report for the final in-repo `dotnet test tests/Spaarke.ArchTests` totals.

## Out-of-scope defects found

None.

rework: fix-round-1 task 022
