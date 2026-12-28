# Task 408: interactive preview and commit endpoints

Status: implemented and tested; committed on branch `work/spaarke-rules-engine-r1-t408` (not pushed; the main session merges). 2026-12-11.

## What changed

**Before:** a user who recorded an Action waited for the `rules.evaluate` background job. Nothing evaluated an Action inside a request, and no route let a person see the plan first.

**After:** two routes under the `/api/rules` group (`Api/Rules/RulesInteractiveEndpoints.cs`).

| Route | Does |
|---|---|
| `POST /api/rules/actions/{actionId}/preview` | Evaluates the Action against the applied release, as the caller, and returns `planHash` (the commit key), the `asOfDate` used, the release and engine versions, each intent with its explanation (task 112 renderer, with the rule's assurance tier) and the diagnostics (kind, rule, member, missing fact names, never messages). Writes nothing. |
| `POST /api/rules/actions/{actionId}/commit` | Evaluates again. If the plan does not hash to the `planHash` sent it answers 409 `rules.interactive.stale_preview` and executes nothing. Otherwise it hands the plan to the one executor (task 402) and returns, per intent, state, code and the `sprk_event` row id. |

Files:

- `Services/Rules/Interactive/InteractiveRulesService.cs`, `InteractiveModels.cs` (service, request and response records, stable codes).
- `Api/Rules/RulesInteractiveEndpoints.cs` (this area's partial; routes, filter, ProblemDetails mapping).
- `Infrastructure/DI/RulesModule.Interactive.cs` (one concrete scoped registration).
- Shared files touched: `Services/Rules/Evaluation/EvaluateActionJobHandler.cs` (`EngineVersion` private to internal, nothing else), `tests/Spaarke.ArchTests/EngineEventWriterCallerGuardTests.cs`, `tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.Ledger.cs`.

## Decisions and deviations

- **D1: write identity (U-04). Authorization is the caller's; the row writes are the executor's, app-only on the engine route. OWNER QUESTION OQ-408-1.**
  - The caller's own rights are asked first, as the caller: `RecordRouteAccessAuthorizationFilter("write", "sprk_events", "actionId")` (ADR-003, ADR-008). No Read, an absent Action or a probe fault is the uniform 404; Read without Write is 403. The right's facts are read as the caller (`FactCaller.ForUser`), so a right the caller cannot read is the same uniform 404.
  - The rows are written by the reused 402 executor (the POML says "no new commit service"). That executor writes as the system principal on the typed engine route (uac-r2 C3: the engine stamps and the atomic claim exist only on that route; `ValidateEngineRoute` refuses any other principal). 404's accept route and 402's C4 hand-off ("check the person's create right as that person, then write app-only") are the same shape.
  - So the literal default in the brief ("write as the calling user via OBO") cannot be met by reusing the executor. I did not read this as "U-04 forces the application user", because U-04 is undecided (tasks 017/018) and the app-only write is 402/uac-r2's decision, not U-04's. **If the owner wants interactive writes on the caller's own Dataverse budget (design 8.5), that is a change to the engine route (uac-r2 C3) and to `EngineEventCreator`, not to this task. Task 018 (M9) measures which identity is used and closes U-04.** Consequence today: interactive commits and the background build share the application user's service-protection budget.
- **D2: the executor-caller ArchTest is widened by one named class.** `EngineEventWriterCallerGuardTests.OnlyTheEvaluationJobRunsAPlan` (uac-r2 C1, "no endpoint can hand the executor a made-up plan") allowed only `EvaluateActionJobHandler`. It now allows `InteractiveRulesService` as well. That service never takes a plan from a request: it re-evaluates server-side and executes only a plan whose hash equals the previewed one. A new must-fire / must-not-fire control pair (`PlanRunnerControlOutsider`, `PlanRunnerControlNameOnly`) proves the detector, and the guard now also asserts both allowed callers are found. **uac-r2 should confirm this widening of C1.**
- **D3: no run row for an interactive commit.** The run id is deterministic, `RunRecorder.RunIdFor(action, right, "interactive")`, so a second commit finds every claim held by this run, calls the idempotent handlers again and creates nothing new (402 D4). No `sprk_processingjob` row is written (it would add writes to a 1 s budget and the run record is the background path's). Rows stamped with this run id have no run row, as the completion Actions of 403 (K1 there). `UndoService` looks up the `evaluate` run, so rows created by an interactive commit are not undone through it until 413/415 decide the interactive run's record.
- **D4: the evaluation is repeated, not shared.** The four calls (facts, index, `Evaluator.Evaluate`, `PlanJson.Hash`) are repeated in the service instead of extracting them from 401's handler (another session reviews that file). Only `EngineVersion` was made internal. Hand-off: if a third caller appears, extract one `ActionEvaluation` helper.
- **D5: the request shape is checked after the route filter, inside the service.** So a 400 never tells a caller anything about a record they cannot see. The service is resolved inside the handler, not as a parameter (parameters bind before filters run), and a construction fault (the fact source refuses to be built outside Development/Testing until IP 061) answers 503 `rules.interactive.not_configured` for an authorized caller only; a denied caller still gets 403/404.
- **D6: the plan's as-of date is part of the key.** The preview returns `asOfDate`; the commit sends it back. Without it the commit uses today (UTC), and a preview from yesterday is stale (409), which is correct.
- **D7: a rule with no assurance tier cannot be explained, so the preview is refused (422 `explanation_unavailable`).** The evaluator always sets the tier (213), so this is reachable only for a legacy plan; it is not unit-tested (K-class, see below).
- **D8: the executor's `Failed`/`NotExecuted` is 503 `commit_incomplete`** with the executor's stable code as `reasonCode`. Committing again is safe (claims are idempotent) and finishes the plan.

## Absent-record rules (uac-r2) and tests

- Absent Action, Action the caller cannot read, rights-probe fault, right the caller cannot read, right that does not exist: one uniform 404 body (`ProblemDetailsHelper.UniformRecordNotFound`), compared byte for byte in the tests. No count, id or message differs.
- Logs carry ids, codes and exception type names only (ADR-015, ADR-044). Responses carry rule keys, explanations and fact names for the authorized caller only; no fact values are logged.

Tests:

| File | Cases |
|---|---|
| `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Interactive/InteractiveRulesServiceTests.cs` | 27: preview explains each intent and writes nothing; deterministic hash; facts read as the caller; unreadable right = missing right; gone and incomplete Action; malformed requests (5); no release; commit executes the previewed plan under the interactive run; stale hash; stale after the Action changed; stale for another as-of date; malformed hash (6); unreadable right on commit; empty plan; executor failed / not executed (2); double commit with the real `PlanExecutor` over an in-memory alternate key creates nothing new; a background-applied intent is left `AlreadyApplied` |
| `tests/integration/auth/Rules/InteractiveAuthTests.cs` | 16 through the real `MapRulesEndpoints` and the real route filter: 401 (2), 403 (2), uniform 404 equal to an absent Action (2), probe fault fails closed (2), rights asked as the caller about `sprk_events({actionId})`, unreadable right = same uniform 404 (2), happy path preview and commit, stale 409 ProblemDetails, 400 only after authorization, service not configured is 503 and never masks a denial (2) |
| `tests/Spaarke.ArchTests/EngineEventWriterCallerGuardTests.cs` | the widened plan-runner guard and its controls |
| `tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.Ledger.cs` | `RulesInteractiveEndpoints.cs` classified (`RouteLevelGate`), `ExpectedEndpointFileCount` 163 to 164 |

**Seeding proof (2026-12-11).** Unit: three mutations at once (hash comparison removed, `ForBackgroundRun` instead of `ForUser`, a random run id) failed 6 of 27 tests (`stale 409`, `stale after change`, `stale another date`, `commit executes under the interactive run`, `double commit`, `facts as the caller`); restored, 27 pass. Auth: deleting the `.AddRecordRouteAccessAuthorizationFilter(...)` line from the endpoints failed 10 of the 16 auth tests (403, uniform 404, fail-closed, caller-rights, 400-after-auth, not-configured); restored, 16 pass.

## Latency smoke test (NFR-02)

Test `LatencySmoke_PreviewAndCommit_AreFarUnderOneSecond` (unit suite, n=100, in process, committed release, golden facts, fake Dataverse, recording executor):

| Call | p50 | p95 |
|---|---|---|
| preview | 0.34 ms | 1.76 ms |
| commit (re-evaluation plus a recording executor) | 0.33 ms | 10.73 ms |

Far under the 1 s budget, so the NFR-02 escalation trigger does not fire. This measures the evaluation and the service only; Dataverse reads, the facts source and the real executor writes are not in it. The real p95 on DEV is task 018's (M9).

## BFF hygiene (CLAUDE.md section 10, `.claude/constraints/bff-extensions.md`)

**Placement Justification:** the BFF (design section 16.3; bff-extensions.md). The in-request path needs the Dataverse write path (the 402 executor and `RecordCreationService`), the caller's rights probe, the app identity, the ADR-004/ADR-036 job infrastructure it shares claims with and the U-01 seams, and all of those live in the BFF. Pure logic (evaluator, plan hash, explanations) stays in `Spaarke.Rules`. No new background work, queue, timer or package.

**Section 11 (each new surface):**

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `InteractiveRulesService` | `EvaluateActionJobHandler` (queued, records a run), `EventDueAssigneeWrite` (one field) | The job answers no request and writes a run row; nothing evaluated without writing. The executor is reused whole. | Users wait on a background job for the Tasks of an Action they just recorded (FR-16) |
| `POST .../preview`, `POST .../commit` | `EventEndpoints` (single-field writes) | They cannot evaluate rules | As above |
| `RulesModule.Interactive.cs` registration | n/a | The area's own slot (ADR-010), concrete, no interface | The service is not resolvable |

**Publish size and CVE.** No project file or package changed (`git diff af6c447839 -- '*.csproj' '*.props'` is empty); about 650 lines of source in 3 new BFF files. Same basis as tasks 401 and 403: task 210's fresh-master measurement stands (42.73 MB framework-dependent linux-x64 zipped, +0.035 MB for 210; 403's branch +0.68 MB), so the total stays about 43.5 MB (under the 55 and 60 MB gates, under +5 MB). `dotnet list package --vulnerable --include-transitive` on `Sprk.Bff.Api`: no vulnerable packages.

**Results.** `dotnet build` of the BFF: 0 warnings, 0 errors. `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Rules`: 2116 passed, 0 failed (includes this task's 27 unit, 1 latency and 16 auth tests). `dotnet format whitespace` on every changed C# file: clean.

**Conflict check.** The skill's PR overlap check needs `gh`/GitHub; the main session runs it before the PR. By construction this task touches: a new endpoints file and service folder; `RulesModule.Interactive.cs` and `RulesInteractiveEndpoints.cs` (this area's stubs); one visibility keyword in `EvaluateActionJobHandler.cs` (hot-path-adjacent; 401's file); two ArchTests files. **Merge note for the main session:** tasks 500, 506 and 419 also add endpoint files, so each bumps `ExpectedEndpointFileCount` in `RouteAuthorizationGuardTests.Ledger.cs` from 163 and adds a `GovernedFile`; expect a textual conflict on the count line and the history comment, to be resolved to the sum.

## Hand-offs and known limits

- **K (right trusted from the caller).** As in 401, the right named in the body is not checked against the Action's own right (IP 050). The caller must be able to read that right (facts as the caller) and write the Action, so the exposure is bounded by their own access.
- **K (explanation path).** The 422 `explanation_unavailable` branch (a rule with no tier) is not covered by a test: the evaluator always stamps a tier, so a test would need a hand-built plan injected into the service. It fails closed.
- **K (no per-user rate limit).** The routes carry no `RequireRateLimiting` (the `/api/rules` group has none); the evaluation is in-memory but a caller can call preview repeatedly. Task 018 / the BFF perf project decide the policy.
- **Hand-off 409 (closures) and the confirm item.** Task 402 holds Confirm-gated intents as Pending `Confirm:` rows. Turning a confirmed item into its effect belongs to 409's confirm route (the POML for 408 says only "this task turns a confirmed item into its effect (Q-402-2 on the shape)"; the brief for 408 lists no such endpoint and 409's brief owns `POST /api/rules/tasks/{id}/confirm`). The commit here places such items (`AwaitingConfirmation`) and returns their row ids; it does not confirm them. Flagged for the main session to confirm that reading.
- **Hand-off 018.** Measure the interactive identity and the real p95 on DEV; close U-04.
- **Hand-off 415/413.** Decide whether an interactive commit needs a run record (D3).

rework: none task 408

## Review fixes (2026-12-11, branch `work/spaarke-rules-engine-r1-fix408`)

| Finding | Fix | Proof |
|---|---|---|
| **F1 security: the right in the body is trusted** | **Option 2 (coordinator decision, 2026-12-11): commit is refused** with 503 `rules.interactive.commit_unavailable` until the server can derive the Action's right. See "F1: current state" below. | 3 unit + 1 auth tests, seeding proof. |
| **F1: the 16 `InteractiveAuthTests` failed at host start** (419's GET handlers' `ProvenanceService`/`ReportByVersionService` were inferred as bodies) | The bare auth host now calls the real `AddRulesModule()` (every area's registrations, later areas included) and replaces only what the test drives (`RemoveAll` + add). `ProvenanceAuthTests` already runs on the full `Program` host (`AdminSurfaceHostFixture`), so both auth classes now build their services from the real module. | Before: 16 failed, 46 passed (`Auth.Rules`). After: 63 passed, 0 failed. |
| **F4 NFR-07: commits wrote Tasks with no run row** (was D3) | `InteractiveRulesService.RecordAndExecuteAsync` records the run through `RunRecorder` as the job does: `StartAsync` (owned over the Action, `asOfFromJob: true`), the plan, hash, release, content hash, settings and engine versions, fact source and the capped diagnostics (synthetic-facts diagnostic first when the synthetic portfolio answered), the `Started` marker written BEFORE the executor (`NoteExecutionStartedAsync`), then `FinishAsync` with the plan's status. Run id `RunIdFor(action, right, "interactive")`, the same id the executor stamps. | 5 new unit tests (below). |
| **K2 hardening** | ArchTest `InteractiveRulesCallerGuardTests`: `PreviewAsync`/`CommitAsync` are called only by `RulesEndpoints.PreviewAction`/`CommitAction` (declared only in `RulesInteractiveEndpoints.cs`), IL scan in the style of `EngineEventWriterCallerGuardTests`. | Must-fire controls (a direct call, a call in a lambda), must-not-fire (`nameof`), armed (both handlers found). |
| **F4: publish size never measured against fresh master** | Measured (below). | - |

**D3 is superseded.** An interactive commit now has a run row. Decisions in the run record:

- **One plan per run.** The run id has no as-of or hash in it, so the run records one plan. A commit of the recorded plan runs the (idempotent) executor again and leaves a complete run as it is. A commit of another plan once the recorded one began executing, a commit for another as-of date (`PayloadConflict`), a run row not written by this application alone (marked tampered, as the job marks it) and a run another commit completed meanwhile are 409 `rules.interactive.run_conflict`, and nothing is executed. Consequence (known limit): after a person commits an Action, a later change of its facts cannot be committed interactively again under the same right; the background evaluation (its own pass key) covers it.
- **A commit that does not finish** (executor `Failed` or `NotExecuted`) leaves the run InProgress with the code (`NoteAttemptFailureAsync`); the next commit of the same plan takes it up and finishes it. A run-row write that faults propagates (500); the next commit of the same plan finishes the run.
- **New codes:** `rules.interactive.run_conflict` (409), `rules.interactive.run_unavailable` (503, no owner resolved for the run), `rules.interactive.plan_too_large` (422, the plan does not fit the run row; the job refuses it the same way with `rules.run.plan_too_large`).
- **Unchanged:** a plan with no intent records no run and writes nothing; a preview records nothing.
- `UndoService` still looks up the `evaluate` run only (hand-off 413/415 stands for undoing interactive rows).

**Tests added** (`InteractiveRulesServiceTests`): a commit that writes leaves one run row whose id is the stamp of every row written (real `PlanExecutor`, in-memory claims), recording the previewed plan, and a second commit leaves it as it is; a preview and a stale commit record no run; a commit of another plan under a recorded run is 409 `run_conflict` and executes nothing; an executor failure leaves the run open with its code and the next commit finishes it; a commit over the synthetic portfolio records `rules.facts.synthetic` first and `CompletedWithDiagnostics`.

### F1: current state (option 2) and follow-up (option 1)

**Current state: option 2.** `InteractiveRulesService.CommitAsync` asks one check, `CheckActionRightAsync`, over the `ActionRightSource` seam BEFORE it reads, evaluates, executes, records or writes anything. The only production source, `InteractiveRulesService.NoActionRightSource`, answers `Unavailable`, so every commit is 503 `rules.interactive.commit_unavailable` (ProblemDetails, stable `errorCode`). The check sits after the route filter, where the other checks were already, so a caller without Read gets the uniform 404 and one with Read but not Write gets 403 first; the order leaks nothing. The request shape (400) is checked before the right source. **Preview is unchanged.** The background evaluation still applies plans. The executor and run-record path (review F4) is kept; tests reach it by setting the internal `RightSource` seam to `Matches`.

**Follow-up: option 1.** Once IP 050 gives the Action a server-held link to its right (IP's regarding-right link from `sprk_event` to `sprk_ipright`), replace only `NoActionRightSource`: read the Action's right app-only (with the type code and base date), answer `Matches` when it is the body's right and `Mismatch` otherwise. `Mismatch` is already mapped to `InteractiveRefusal.NotFound` (the uniform 404) and tested through the seam. Then decide whether the body's `rightId` is still needed at all. The same link closes 401's payload trust.

**Tests (option 2):** `Commit_WithNoActionRightSource_IsRefused_AndTouchesNothing` (503 `commit_unavailable`; no fact read, no Dataverse call, no executor call, no run; preview of the same plan still works), `Commit_WithNoRight_IsStill400`, `Commit_OfAnotherRight_IsTheUniformNotFound` (seam set to `Mismatch`); auth: `Writer_Previews_AndTheCommitIsUnavailable` (was the happy-path commit, now 503), `CommitUnavailable_IsReachedOnlyAfterTheRouteFilter` (404 identical to an absent Action, then 403, then 503; nothing read or executed). The stale-hash 409 and walled-right 404 auth tests set the seam, so they still prove those answers for when option 1 lands. **Seeding proof:** making `NoActionRightSource` answer `Matches` failed exactly the three must-fire tests (2 auth, 1 unit) of 100; restored, 100 pass.

### F1: the options as reported (for the record)

What exists today: the `sprk_event` Action row has **no lookup to an IP right** (`notes/dev-synthetic-portfolio.md`: "the right is named by the job, not by the row"). The background path does not derive the right either: `EvaluateActionPayload.RightId` is trusted from the job producer (401 K), and the only producer, `CompletionActionEnqueuer.RecordAsync` (:239), takes `RecordedTaskOutcome.RightId` from its own caller (task 409/405, not built). IP 050 ("verify the Action's right against the payload") is open. So there is nothing server-side to derive or verify the body's right against, and inventing a link was out of scope.

1. **A (recommended): IP 050 lands a server-held link** (a `sprk_event` lookup to `sprk_ipright`, or the IP module recording the Action with its right), then preview and commit read it app-only with the Action's type and base date, and a body right that differs (or the body field itself, once removed) is `InteractiveRefusal.NotFound`. Same check fixes 401's payload trust. Needs a schema change (IP module / owner).
2. **B (interim, fail closed): refuse commit** until A exists (preview stays: it only shows the caller facts they can read). Closes the integrity hole; interactive commit (FR-16) is unavailable until then.
3. **C (interim, partial): trust only a right a trusted producer already paired with the Action**, i.e. a run row `RunIdFor(action, right, "evaluate")` intact and written by this application (`RunRecorder.IsTrustedRunOf`). Fails for a freshly recorded Action (no background run yet), which is the main interactive use case.
4. **D (mitigation only): put the right into the claim key** so a wrong-right commit cannot leave the right-right evaluation `AlreadyApplied`. Does not stop the misfiled Tasks; changes 402's intent-key scheme (shared).

Today's exposure stays bounded by the caller's own access (Write on the Action, facts read as the caller), as recorded in the K above.

### Publish size (fresh master vs this branch)

Measured 2026-12-11, each side from a FRESH worktree at a short path (`C:\wt408m`, `C:\wt408b`, removed afterwards with `scripts/worktree/Remove-WorktreeSafe.ps1`). Command `dotnet publish -c Release -o <wt>\deploy\api-publish` in `src/server/api/Sprk.Bff.Api` (Release, framework-dependent; the project's default RID), zipped with PowerShell `Compress-Archive -CompressionLevel Optimal` over `deploy/api-publish/*`, PDBs included.

| Side | Commit | Files | Zip |
|---|---|---|---|
| fresh `origin/master` | `75b7978ab2` | 188 | 45,197,118 bytes = **43.10 MB** |
| this branch (408 + 419 + review fixes, and the rest of the rules-engine branch not yet on master) | `2a82374459` | 188 | 45,232,248 bytes = **43.14 MB** |
| delta | | equal | **+35,130 bytes = +0.034 MB** |

Equal file counts (no partial publish). The delta covers the whole rules-engine branch against master (master also carries commits the branch does not), so 408's own share is smaller still. Far under +5 MB, 55 MB and 60 MB. No `*.csproj`/`*.props` change in the fixes (`git diff 46efa3b706 -- '*.csproj' '*.props'` empty), so no new package or CVE surface.

### Gates (review fixes)

- `dotnet build` of the BFF and of `tests/unit/Sprk.Bff.Api.Tests`: 0 warnings, 0 errors.
- `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Rules`: 2329 passed, 0 failed (the auth tests compile into this project from `tests/integration/auth/**`; `Auth.Rules` alone: 63 passed, 0 failed; before the fixes 16 failed, 46 passed).
- `tests/Spaarke.ArchTests` (full): 3387 passed, 0 failed.
- `dotnet format whitespace --folder --include <changed files> --verify-no-changes`: clean.
- **Seeding proof (2026-12-11).** Four mutations at once (the interactive run record skipped, the applied-release index and the verified cache bypassed in provenance, the report cap back to 413, `AddRulesModule()` removed from the interactive auth host) failed 23 of 150 tests in the Interactive, Provenance and Auth.Rules sets: all 16 interactive auth tests, the 4 run-record tests that must fire, the 2 provenance cache tests and the 422 host test. The must-not-fire tests ("a preview and a stale commit record no run", the bounded-cache unit test) stayed green. Restored: 150 pass.

### Known limits added by the review (not built here)

- **Confirm effect.** Turning a confirmed item into its effect is task 409's `POST /api/rules/tasks/{id}/confirm`; the commit places `AwaitingConfirmation` items only (unchanged).
- **K1: DEV fixture fact sources ignore the caller.** The fixture and synthetic resolvers answer the same facts for any caller, so "facts read as the caller" is proven only against the resolver contract, not a real walled right, until IP 061's `IIpFactSource` is wired.
- **F1:** option 2 is in place (commit refused); option 1 is the follow-up (IP 050).

## uac-r2 review of the fix diff (2026-12-11)

The diff 376e5d8520..117b3c95d5 was ACCEPTED on a scoped check. The commit order (shape check, then `CheckActionRightAsync`, then reads, execution and writes) is fine, as are the run conflict, the real module in the auth hosts, the caller guard and the 422 report-too-large. Preview reads as the caller (`FactCaller.ForUser`), which is acceptable. Binding on 408b part B: `RightSource` stays `internal init` and settable only by tests until part B, and part B replaces `NoActionRightSource` through DI with the stored-regarding check, only once the lock is in place.

## uac-r2 pre-master rulings (2026-12-13)

Six requirements from the uac-r2 review gate, built on `work/spaarke-rules-engine-r1` before the merge to master.

1. **Internal callers only on preview and commit** (`7aeba3bf19`). `RulesInteractiveEndpoints.cs` adds `.AddEndpointFilter(RequireInternalCallerAsync)` before the existing `AddRecordRouteAccessAuthorizationFilter("write", sprk_events, actionId)` on both routes, as the closure routes do. A contact, a flagged `sprk_isexternal` or unresolvable caller, or a lookup fault, gets a 403 before any record is asked about. `InteractiveAuthTests` covers it: a must-fire case for contact, external and fault on both verbs (403, `reasonCode` internal_callers_only or the system-failure code for a fault, one caller lookup, no rights probe, no fact read, no executor call, no run row); the same body for a contact and an external caller; and a must-not-fire case for an internal writer (200). The route ledger text is updated.
2. **The rolled-back refusal is not built** (`cf8fc9823d`). The `RollbackService` remarks now say that refusing a run of a rolled-back change set is a precondition for mapping the held-change accept route, and that it is not built yet. `AcceptHeldChangeUnreachableGuardTests.Preconditions` lists it as (3). Precondition (1), the older wording of the same refusal, stays as it was.
3. **The unlock condition for `AddUpdateFieldOutcomeHandler`** (`cf8fc9823d`). Before the handler is registered in production, field security must exist on the engine columns (Q-305-2), or the 413c token must exist. This is precondition (4) in the guard and a comment at `RulesModule.AddUpdateFieldOutcomeHandler`.
4. **A hard guard on synthetic facts** (`ebf95df9bc`).
   - (a) `InteractiveRulesService.CommitAsync` refuses `Evaluated.SyntheticFacts` with **422 `rules.interactive.synthetic_facts`**. It refuses right after evaluation, before the stale-hash check and before `RecordAndExecuteAsync` (the only writer), so no run row is written and nothing is executed. Preview is unchanged. The earlier test "commit over synthetic records the diagnostic" now asserts the refusal. The synthetic diagnostic branch in `RecordAndExecuteAsync` is unreachable from commit now but was left as it was.
   - (b) The closure confirm reads `RulesRunState.FactSource` from the trusted run row that `ReadStoredPlanAsync` already reads; the tuple gains a `FactSource` member. Step (7a), `ClosureService.RunFactSourceRefusal`, runs before `BeginConfirmationAsync`, the first write. `Synthetic` gets **422 `rules.closure.synthetic_facts`**. Anything other than exactly `Fixture` or `Ip` gets **422 `rules.closure.fact_source_unknown`**, so it fails closed: that covers null, an empty value, `synthetic`, `2` and an unknown name. Both runs that store a plan (the job and the commit) always record a source. `ClosureTestRig.RunFactSource` defaults to `Fixture`.
   - `SyntheticFactsRefusalGuardTests` (ArchTest, IL) pins three things: the check is referenced, it comes in IL order before the writer, and the refusal code is loaded. It also pins the codes inside `RunFactSourceRefusal`. Its controls: a check before the write passes; no check, a check after the write, no code, or `nameof` only, fires.
5. **No party id from facts reaches an assignee** (`edbc03973e`). `ExecutionFactPartyIdGuardTests` (ArchTest, IL) checks that no type under `Services/Rules/Execution*` references a fact-snapshot type: `Spaarke.Rules` `FactSnapshot`, `FactValue`, `LinkFact` and `IpFactDocument`, or any type in `Services/Rules/Facts`. It also checks that none loads a string naming a party fact (`partyId`, `annuityProvider`, `currentOwnership`, `parties`). IL cannot follow a value into an assignee write, so the guard pins this wider rule instead. It holds today with no baseline. Must-fire controls: a snapshot `TryGet` into `sprk_assignedto`, a fact resolve inside a lambda, a `typeof`, and a party path. Must-not-fire: role codes and `nameof`. The C# fact types hold no party member; parties would arrive as `asset.*` facts or in the IP document.
6. Nothing else changed.
7. **Route pass K1-K3 (same commit as this line).** (K1) `RightSourceWiringGuardTests` (ArchTest, IL) fails if any BFF production code calls the `init` setter `set_RightSource` on `InteractiveRulesService` or `ClosureService`; the close enqueues `rules.evaluate` for the source Action without checking the caller's rights on it, so it is safe only while no `RightSource` is set (close, confirm and commit answer 503). Its `Preconditions` say the close must check the caller for Read/Write on the source Action before recording the completion Action. (K2) `GET /api/rules/tasks/{id}/provenance` now takes `RequireInternalCallerAsync` before the record filter, as the closure and interactive routes do; a contact, a flagged external or an unresolvable caller is the uniform 403 and nothing is read (`ProvenanceAuthTests`, ledger text updated). (K3) `InteractiveAuthTests.NotAnInternalCaller_GetsTheClosuresUniformRefusal` now sends the same caller to preview/commit and to `/close` and asserts identical status and normalised body. (K1 addendum) The guard's `Preconditions` also carry the background re-evaluation order (commit re-evaluates with `FactCaller.ForBackgroundRun` AFTER the caller checks, never instead of them; the same for the closure confirm if it ever evaluates facts) and one OPEN DESIGN QUESTION that needs a uac-r2 ruling, likely with the owner, before any `RightSource` is wired: what an interactive commit does when the background plan differs from what the caller previewed, and how the Tasks it writes avoid showing that caller a date derived from rights hidden from them. (Preview) Every interactive preview now carries one constant diagnostic first, `rules.preview.caller_scoped_facts` ("Computed from the rights you can see; the docket is set by the background run."), never conditional on what is hidden, and never on a background or commit run record.

### Gates

- Builds: the BFF, `tests/unit/Sprk.Bff.Api.Tests` and `tests/Spaarke.ArchTests` each had 0 warnings and 0 errors. `dotnet format whitespace --folder --include <changed files>`: clean.
- Filtered unit tests (`Rules|Interactive|Closure|HeldChange|Synthetic`): 3824 passed, 4 skipped, 0 failed.
- ArchTests, full suite: 3446 passed, 0 failed.
- Unit tests, full suite (`tests/unit/Sprk.Bff.Api.Tests`): 65103 passed, 47 skipped, 0 failed.
- **Seeding proof.** I made four mutations in one build: the internal-caller filter removed from both routes, the commit's synthetic check disabled, the confirm's check bypassed and `TaskAssigneeRoles` loading `"asset.annuityProviderId"`. Unit tests: 16 of the 114 in the Interactive and confirm sets failed. Those were all 9 new interactive-auth tests (the must-not-fire case failed because the filter's lookup never ran), the synthetic commit must-fire test, the Synthetic must-fire confirm test and 5 unknown-source confirm cases. ArchTests: the party-id guard and the commit synthetic guard failed. A second mutation removed the confirm's check outright, and the confirm synthetic guard then failed. After restoring, everything passes.
