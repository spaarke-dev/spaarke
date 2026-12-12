# Task 030 notes — Api.Insights endpoint contract tests

Branch `claude/ths-p3-030` (base `057873fd8d`, Phases 1 and 2 and their close-outs merged). Rigor FULL (tests/**). Worktree
`C:\code_files\spaarke-worktrees\ths-p3-030`; throwaway seed worktrees `ths-p3-030-seed-base` (the base commit) and `ths-p3-030-seed-after`
(the conversion commit), both detached and removed with `Remove-WorktreeSafe.ps1` after the runs. No seed was committed.
`git diff --stat origin/master -- src` is empty.

## 1. Fixture design per class

The four classes had one fixture each, defined at the bottom of the class's own file; `InsightsAssistantEndpointTestFixture` is also the
fixture of `InsightsAssistantEndpointStreamingContractTests`. Each fixture was already a class fixture, but every `CreateClient*` call
went through `WithWebHostBuilder`, so each test started its own host (P2) just to register the fake caller. Nothing outside these four
files uses the three fixtures (`Phase1SmokeTest.cs` only names one in a comment), so no per-test constructor had to be kept.

| Class | Fixture | Hosts before | Hosts after |
|---|---|---|---|
| `InsightsSearchEndpointContractTests` | `InsightsSearchEndpointTestFixture` | 23 | 1 |
| `InsightEndpointsContractTests` | `InsightEndpointsTestFixture` | 21 | 1 |
| `InsightsAssistantEndpointContractTests` | `InsightsAssistantEndpointTestFixture` | 15 | 1 |
| `InsightsAssistantEndpointStreamingContractTests` | `InsightsAssistantEndpointTestFixture` (xUnit builds one instance per class) | 8 | 1 |

What changed, the same in all three fixtures:

- **Identity.** The fake auth scheme (`Insights{Search,Ask,Assistant}TenantFakeAuth`) is registered once in the fixture's
  `ConfigureTestServices`, at the end of the callback (where the derived host used to add it). The `Insights*AuthOptions(includeTid)`
  singleton, which only carried the per-test choice into the handler, is gone. The handler now leaves the `tid` claim out when the
  request carries the header `X-Test-Omit-Tid` (pattern: `AdminJobsIntegrationFixture`'s `X-Test-Role`), and
  `CreateAuthenticatedClientWithoutTenantClaim` sets that header on its client. `CreateAuthenticatedTenantClient`,
  `CreateAuthenticatedClientWithoutTenantClaim` and `CreateUnauthenticatedTenantClient` keep their names and signatures; the tests that
  call them are untouched except for the constructor/base-class lines.
- **Shared mode.** The fixture implements `ISharedHostFixture` (`SharedHost = new SharedHostFixture(GetType())`, created in the
  constructor, public parameterless constructor kept). The test classes derive from `SharedHostTest<TFixture>` and keep
  `IClassFixture<TFixture>`; their constructors call `base(fixture)`.
- **Resets** (registered in the fixture constructor, run by `BeginTest()`):
  - `InsightsAiMock.Reset()`. Most tests call `Reset()` themselves first; this makes the ones that do not (the 4xx tests that never reach the facade) start from an empty mock too.
  - the recorded access checks of the shared `CallerAccessSeam.ReaderOfEverything()` (`RecordChecks.Clear()`, `DocumentChecks.Clear()`). The seam is now a field of the fixture instead of an inline `new`, so the reset can reach it. The seam's grant is not reset (nothing changes it).
- **No slots.** Nothing a test varies is a swapped service, so no `Slot<T>` and no optional override slot were needed.

`InsightEndpointsTestFixture` only (the `/ask` Binding tests):

- `CreateAuthenticatedTenantClientWithInsightsAskBindings(bindings)` built a second `Mock<IConsumerRoutingService>` and swapped it in with
  `WithWebHostBuilder`. It now sets the catalog's `ResolveBindingAsync` up on the fixture's own `ConsumerRoutingMock` (the double the host
  already registered, which the old per-test hosts also shared) and returns the plain authenticated client. The mock's class default
  (`GetBindingByPlaybookIdAsync`, "every raw GUID is a bound insights-ask playbook", which the swapped mock repeated) moved from
  `ConfigureWebHost` into `ApplyRoutingDefaults()`, re-applied by the reset after `ConsumerRoutingMock.Reset()`. This is the "mock reset with
  defaults re-applied" recipe, not a service swap, so the optional-slot rule does not apply: every test that wants the catalog sets it up,
  and every other test sees the default, as before.
- Seed S3 below proves the catalog takes effect: with the exact-code check reverted, `PostAsk_UnknownName_DefaultRowFallbackIsRejected_Returns400`
  fails in both trees.

## 2. Deviations from the POML

1. **No new files besides the notes** (the POML lists no new fixture and none was needed).
2. **`InsightsAssistantEndpointTestFixture` is shared by two classes** (Streaming takes it from the Assistant file). Both classes got the
   same change; the fixture is two hosts in all, one per class.
3. The POML says the 21 `CreateClientWithTid` tests are "fixture/header-driven claims in the fixture's auth handler": done by header, as
   in the AdminJobs pattern.
4. **K1 (known limit, stated, not changed).** The `ai-context` rate limiter (60 requests per minute per caller, sliding window) lives in
   the host and has no reset. Every test of a class uses the same caller (`TestUserOid`), so one class now sends up to 23 requests on one
   host within a minute instead of one per host. That is under the limit, and the leak check (each test alone / normal / reversed) is
   identical, but a class that grows past 60 requests in a minute on this fixture would start to see 429 or queueing. The fixture does not
   disable the limiter (it would change what the host does for every test); if a class gets near the limit, give the tests distinct callers.
5. `Request.Headers.ContainsKey(OmitTenantClaimHeader)` is the whole switch (the value is not read), the same way the old options object
   was a boolean.

## 3. Evidence

All on the same machine, which was shared (other conversion agents ran at the same time, and my own seed builds overlapped the "after" run,
so the "after" times are if anything pessimistic). The "before" run took 4 m 2 s by `dotnet test`; the "after" run is the one in section 3.1.
A second "after" run, over the whole `Api.Insights.` namespace (section 9), measured 9.5, 9.4, 9.2 and 9.7 test-seconds for the four classes.

### 3.1 Numbers (TRX + `SPRK_TEST_HOST_LEDGER`)

| Class | Tests before / after | Names identical | Hosts before / after | Test-seconds before / after |
|---|---|---|---|---|
| `InsightsSearchEndpointContractTests` | 23 / 23 | yes | 23 / 1 | 242.6 / 10.1 |
| `InsightEndpointsContractTests` | 21 / 21 | yes | 21 / 1 | 227.1 / 10.2 |
| `InsightsAssistantEndpointContractTests` | 15 / 15 | yes | 15 / 1 | 164.0 / 10.2 |
| `InsightsAssistantEndpointStreamingContractTests` | 8 / 8 | yes | 8 / 1 | 59.9 / 10.1 |
| **Total** | 67 / 67 | `diff` of the sorted (class, test name) lists is empty | 67 / 4 | 693.6 / 40.6 |

Wall for the four classes in one `dotnet test` (TRX `Times`): 258.9 s before, 32.2 s after. All 67 tests pass in both runs; none of
the four classes needs the LFS corpus. `Compare-TestHostBudget.ps1` on the after ledger: 1 host per class, verdict PASS.

### 3.2 Leak check (`scripts/quality/Invoke-TestLeakCheck.ps1 -Class <FQN> -NoBuild`, one run per class)

| Class | Methods | Results compared | Passed in all three | Failed in all three | DIFFERENT | Verdict |
|---|---|---|---|---|---|---|
| `InsightsSearchEndpointContractTests` | 21 | 23 | 23 | 0 | 0 | IDENTICAL |
| `InsightEndpointsContractTests` | 21 | 21 | 21 | 0 | 0 | IDENTICAL |
| `InsightsAssistantEndpointContractTests` | 15 | 15 | 15 | 0 | 0 | IDENTICAL |
| `InsightsAssistantEndpointStreamingContractTests` | 8 | 8 | 8 | 0 | 0 | IDENTICAL |

No LFS-corpus exclusions.

### 3.3 Must-fire seeds (patches not committed; conversion-procedure §4)

Each seed was applied in a throwaway worktree, once on the base commit (unconverted tests) and once on the conversion commit, and only the
four classes were run (all 67 tests, each run). `src` was restored (`git checkout -- src`) after every run and the worktrees were removed.

| Seed | Patch (in words) | Failing before | Failing after | Lists equal |
|---|---|---|---|---|
| S1 | `Configuration/FeatureDisabledResults.cs` `AsFeatureDisabled503`: `Status503ServiceUnavailable` becomes `Status500InternalServerError` (wrong status code) | 4 | 4 | yes |
| S2 | `Api/Insights/InsightEndpoints.cs`, `InsightsAssistantEndpoint.cs`, `InsightsSearchEndpoint.cs`: the missing-`tid` guard (`if (string.IsNullOrWhiteSpace(tenantId))`) never fires for a missing claim (`tenantId ??= string.Empty; if (... && tenantId.Length > 0)`); reverted tenant guard | 3 | 3 | yes |
| S3 | `Api/Insights/InsightEndpoints.cs` `ResolveRegisteredPlaybookAsync`: the exact-consumer-code comparison compares the question with itself, so a `default`-row fallback is accepted (reverted guard) | 1 | 1 | yes |
| S4 | `Api/Insights/InsightsSearchEndpoint.cs`: `Math.Clamp(request.Top ?? DefaultTopK, MinTopK, MaxTopK)` becomes `request.Top ?? DefaultTopK` (clamp removed) | 1 | 1 | yes |

First version of S2 (`tenantId is not null && ...`) did not compile (CS8604, nullable flow into the facade request); rewritten as above, the same
regression. Only the S2 "before" run was repeated.

Failing tests (before = after), short names:

- S1: `InsightsAssistantEndpointContractTests.Post_ClassifierDisabled_Returns503WithErrorCode`, `...Post_RagDisabled_WithForceModeRag_Returns503WithErrorCode`; `InsightsAssistantEndpointStreamingContractTests.Post_AcceptEventStream_KillSwitchPreStream_Returns503WithoutSseBody`; `InsightsSearchEndpointContractTests.PostSearch_FeatureDisabled_Returns503ProblemDetails`.
- S2: `InsightEndpointsContractTests.PostAsk_MissingTenantClaim_Returns401WithProblemDetails`; `InsightsAssistantEndpointContractTests.Post_MissingTenantClaim_Returns401WithProblemDetails`; `InsightsSearchEndpointContractTests.PostSearch_MissingTenantClaim_Returns401WithProblemDetails`.
- S3: `InsightEndpointsContractTests.PostAsk_UnknownName_DefaultRowFallbackIsRejected_Returns400`.
- S4: `InsightsSearchEndpointContractTests.PostSearch_TopOverMax_IsClampedTo20`.

The POML's note about a removed tenant filter ("cross-tenant read must still 404") belongs to `InsightsRouteAuthorizationContractTests`, which is not one
of this task's classes (it has no `WithWebHostBuilder` and no ratchet entry); S2 is the tenant-scoped seed these four classes can see.

## 4. Keeps its own host

None. No test of these classes asserts host start-up.

## 5. Ratchet entries removed (`tests/Spaarke.ArchTests/WithWebHostBuilderRatchetTests.cs`)

Reason, citation and row removed, the blank separator lines kept:

- `InsightEndpointsContractTests.cs` (2, "030")
- `InsightsAssistantEndpointContractTests.cs` (1, "030")
- `InsightsSearchEndpointContractTests.cs` (1, "030")

## 6. Reliability registry

`tests/.reliability-registry.json` has no entry for any of the four classes; nothing removed, nothing added.

## 7. Host budget

Proposal for task 039: `notes/host-budget/030.md` (four rows, 1 host each: delete the rows).

## 8. Consumers of the changed fixtures

None outside the four classes (grep of `tests/` for the three fixture names; `Phase1SmokeTest.cs` mentions one in a comment only).

## 9. Runs

Final checks, run on the committed conversion (2026-12-12, after the machine crashes and the compiler fix):

- Namespace: `dotnet test tests/unit/Sprk.Bff.Api.Tests/Sprk.Bff.Api.Tests.csproj --filter "FullyQualifiedName~Sprk.Bff.Api.Tests.Api.Insights."`
  gave Passed 129, Failed 0, Skipped 0 (1 m 9 s; the four classes (67 tests) plus `InsightsRouteAuthorizationContractTests` and the other
  Insights tests). Ledger of that run: 5 `bff` host starts, 1 per converted class, 1 for the route-authorization class.
- Full ArchTests: `dotnet test tests/Spaarke.ArchTests/` gave Passed 3396, Failed 0 (13 m 32 s), including the ratchet, the SharedHostTest
  derivation guard and `SharedHostProcessLocalGuardTests`.
- Format: `dotnet format whitespace . --folder --verify-no-changes --include <the 4 changed test files + ratchet file>` exit 0, no changes.
- Streaming-class leak check re-run (the earlier agent was stopped before it finished): 8 tests, normal / reversed / each alone,
  IDENTICAL, 0 different. Per-class verdicts for the other three classes are in section 3.2.
- Consumers of a changed factory: none outside the four files (section 8), so no extra consumer run.
- `git diff --stat 057873fd8d HEAD -- src` is empty. No zero-filled file on the branch or untracked (checked: every changed and untracked
  file has content and no NUL bytes).

Diagnosis of the earlier "Test Run Aborted" after 1120 tests (host crash): it was a run over a wider scope taken while the machine was
crashing (unclean shutdowns, then the .NET compiler "Internal CLR error" fixed at ~15:10). Both reruns here (the Insights namespace and the
full ArchTests run) completed with no abort, so it is recorded as machine instability, not a code cause. It did not recur.
