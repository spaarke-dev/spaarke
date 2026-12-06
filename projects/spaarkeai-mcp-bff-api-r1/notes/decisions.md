# Decisions — spaarkeai-mcp-bff-api-r1

> Full decision log. The project `CLAUDE.md` §3 keeps the one-line binding outcome of each decision that still constrains work and links here. Mark superseded entries with the date; never delete them.

## 2026-11-05 — Owner decisions O-1 to O-24 (design rounds 1–3)

Recorded in full in `design.md` §0 (O-1 to O-24, with O-25 and O-26 added 2026-11-06). Highlights that bind execution:
- O-2 / O-14: v1 includes completing a Work Item in the wizard; no model-callable complete tool.
- O-3 / O-23: federated connector primary; plugin package also built; Spaarke AI agent only as the T1 fallback.
- O-4: v1 users are in the BFF's own tenant (dev tenant).
- O-12 / O-24: production auth — OAuth at the Spaarke-tenant authority; ADR-028 amended by path B as **A10** (written, owner-approved).
- O-13: server-side lookups (B-3) in scope.
- O-15: the April 2026 Copilot surface stays (#2575, #1523) unless it interferes.
- O-16: widget embedded in the BFF; aim < 1 MB, hard ceiling 3 MB.
- O-17 / O-20: this project creates the connector and plugin package; the owner (Global Admin) runs the admin-center steps.
- O-18: `/` skill first plus direct prompts; org prompts later.
- O-19: one Copilot connector per product area, "Spaarke" + area; core member "Spaarke"; routes `/mcp/{area}`.
- O-22: a Signal produces a Work Item; resolving it writes a Decision Record.

Spec-interview decisions (2026-11-05): privileged Work Items appear to the model only as a neutral count line (FR-04); long lanes page through an app-only call (FR-05); the channel is not recorded on the Decision Record.

## 2026-11-06 — Naming conventions approved (O-25)

Route `/mcp/legal-operations`; functions are tool groups and skills, not routes; skills `spaarke-{area}-{capability}` (area dropped for core: `spaarke-decisions`); widget `ui://spaarke/decisions.html` in `src/client/widgets/spaarke-decisions/`; capability layer in `Services/Signals/`; "Spaarke AI" stays the agent name; "Spaarke Copilot" retired. Full table: `notes/coordination/2026-11-06-copilot-naming-and-ownership.md` §1.

## 2026-11-06 — Cross-project coordination is binding (O-26)

Agreements with legal-ai-accelerator-r1, ontology-platform-r1, ebilling-r1 and unified-access-control-r2: `notes/coordination/2026-11-06-copilot-naming-and-ownership.md` §2; design §20. Includes ontology rulings D-208 ("Finding" only for billing link-outs) and D-209 (qualify "playbook" by format).

## 2026-11-06 — Merge of #2580 / #2579 into this branch

The owner chose to merge ontology's held PRs into this branch so the plan covers all work with nothing deferred: #2580 `9423f37004` (merge `489f6508fc`) and #2579 `ab04492ab7` (merge `026b61554a`). BFF builds 0 warnings / 0 errors. Ontology's three conditions apply:
1. No dev BFF deploy from this branch until their pair has deployed (waits for ebilling task 112). Phase 0 runs on a master-based spike branch; if this branch must deploy sooner, back the merge out first.
2. D-207 order and replay guard unchanged; MCP commit only through `DecisionCommitService`.
3. Their pair merges to master first; re-merge on moves, never rebase.

Consequence: spec FR-12, Dependencies and the "PR #2580 timing" open question were updated the same day (only the deploy gate remains). Facts: `notes/pre-pipeline-context.md`.

## 2026-11-06 — Portfolio Epic

The project registers under Epic **#421 SPAARKE AI AND AUTOMATION** (owner choice).

## 2026-11-06 — Hot-path declaration: root-CLAUDE-md = YES

FR-18 adds a root `CLAUDE.md` §1.1 row ("Spaarke for Microsoft 365 Copilot" / "Spaarke"), so the hot-path declaration in design §16 and spec says `root-CLAUDE-md` = YES (commit `c384cf22fd`).

## 2026-11-06 — Plan-level choices (project-setup, delegated by the spec)

- FR-05 paging: a fifth **app-only, readOnly** tool with a cursor (working name `spaarke_list_decision_page`; final name fixed in task 022 under the naming note). The model-visible tool keeps its closed schema.
- Plugin package folder: `src/solutions/CopilotPlugins/spaarke/`; runbooks in `docs/guides/`. Task 040 may adjust if build tooling requires, and records the change here.
- B-4 split into two tasks (010 caller context + Dataverse client; 012 thread through executors, route cores and notifier) after discovery found `HttpContext` beyond the spec's list. **Superseded 2026-11-07** by option C (below): B-4 is deferred, 010 becomes a verification task and 012 is cancelled.
- B-5 adds `sprk_privilegeflagged` to the worklist list projection (projection only; read rules unchanged) so FR-04 can be met.

## 2026-11-06 — Phase 0 spike (task 001): deviations and findings that reach production tasks

Evidence: `notes/spikes/phase0-spike-measurements.md`. Spike head `5c9e301572` on `spike/spaarkeai-mcp-phase0` (never merged).
- Adding `ModelContextProtocol.AspNetCore` 2.3.1 lifts `Microsoft.Extensions.AI.Abstractions` to 10.11.0 and needs `Microsoft.Extensions.Logging.Abstractions >= 10.0.13`. `Spaarke.sln` restore then fails with NU1605 in `Sprk.Provisioning.ControlPlane.NightlyTests` (pins 10.0.11; references the BFF). Task 020 must bump that pin (and any other BFF-referencing project that pins lower) and fold the `Microsoft.Extensions.AI` alignment into the NFR-08 AI suites.
- Widget variants: the 1, 3 and 6 MB widgets are three extra resources plus `spike.html` (alias of 1 MB); the 3 and 6 MB ones are not bound to a tool because T13 fixes each route's tool set. 003 binds a variant by editing the spike or the tool meta.
- `spike_whoami` returns `tid` and `oid` GUIDs plus booleans for `aud` (matches the BFF app) and `scp` (has `user_impersonation`); no claim text.

## 2026-11-06 — Phase 0 spike dev deploy: option (a), short window (owner, in uac-r2's session)

- **Decision:** the spike is deployed to the shared dev BFF in a time-boxed window. A separate slot or App Service (option b) is rejected. That copy would run the whole BFF, including its scheduled reconcilers and Service Bus consumers, so two builds would compete for the same subscriptions and Dataverse rows. Feature-flagged code on master (option c) is the long-term route, through tasks 020/021.
- **Conditions (uac-r2):**
  1. The spike is rebuilt on the exact master SHA of uac-r2's queued batch deploy (#2292/#2610/044). `git diff <batch SHA>..<spike SHA>` must contain only `5c9e301572`'s files.
  2. Never-merge draft PR **#2615** with Router and Client lint green. Re-confirm the §10 numbers (+0.703 MB, no vulnerable packages) on the rebuilt SHA.
  3. The window opens after the batch gate passes and lasts at most 24 h unless the owner extends it. Master deploys pause during it. An urgent peer fix may end it early, with the owner's go.
  4. The spike gate is the master server gate plus: anonymous `/mcp/legal-operations` and `/mcp/spike-area-b` return 401, and signed-in requests return 2xx.
  5. At the end, uac-r2 redeploys the then-current master.
  6. Auth uses the default workforce scheme only. T5 includes one negative check: a CIAM or A9 token returns 401.
- **Order:** the 046c watch (until 05:40Z), then the batch deploy (its own owner go), its gate, and then our window. uac-r2 sends the batch master SHA. We merge it into `spike/spaarkeai-mcp-phase0`, push, wait for green CI, and the owner gives the per-SHA go in uac-r2's session.

### Update 2026-11-06 (owner, in uac-r2's session): no time limit; master + spike on every dev deploy
- The owner wrote: "this is a dev/test environment so no risk -- there does not need to be a short time limit". **The 24 h window is dropped, and master deploys do not pause.**
- Until we declare Phase 0 done, every dev BFF deploy uac-r2 runs is **master + `5c9e301572`**. uac-r2 merges the spike commit onto the master SHA, checks that the diff is only the spike's files, and runs the spike gate with the usual server gate.
- Our obligations:
  - keep `5c9e301572` as one commit that cherry-picks cleanly onto master, and rebase it and send the new SHA if it conflicts;
  - keep draft PR #2615 open and unmerged, for CI;
  - tell uac-r2 when Phase 0 is done, so the next deploy is plain master.
- The first combined deploy is uac-r2's queued batch (#2292/#2610/044) after the 046c watch. It needs its own owner go.

## 2026-11-07 — Option C: defer `ICallerContext` (B-4); FR-10 amended (owner)

**Decision.** The owner chose option C. B-4's `ICallerContext` is not built in v1. MCP tools get the request `HttpContext` from `IHttpContextAccessor`. When it is null or the caller is unauthenticated, a tool returns an `isError` result with `UserContextRequired`. Otherwise it calls exactly the decision services the REST endpoints call:
- `SignalReadService.ReadAsync(set, httpContext.User, ct)`;
- the `DecisionPlanEndpoints` body: `SignalCoreRecordAccess`, `DecisionPlanService.GetAsync`, `DecisionPlanReadStamp.StampAsync(http)`, `DecisionParameterSources.OptionsAsync(http)`;
- `DecisionCommitService.CommitAsync(…, http, ct)`.

B-1 only moves the endpoint bodies into capability methods that take `HttpContext` (or `ClaimsPrincipal` where that is enough). B-2 (the mapper) needs no caller context. Nothing changes in `DataverseUserClient`, `CallerWhoAmIMemo`, `CallerRecordAccessProbe` or any chat/AI path. WhoAmI stays at 1 per commit (T170). Spec FR-10 is rewritten and supersedes design §8 B-4 (design.md is not edited).

**Evidence.** In `ModelContextProtocol.AspNetCore` 2.3.1 the stateless transport runs tool handlers inside the ASP.NET request:
- `StreamableHttpHandler` passes `context.RequestServices` with `ScopeRequests=false`, so a tool resolves services from the request scope;
- the default `PerSessionExecutionContext=false` keeps the request's execution context, so `IHttpContextAccessor` keeps working inside the tool.

**v1 limitation.** Decision capabilities run only inside an HTTP request. This holds while the server stays stateless with `PerSessionExecutionContext=false`. Future off-request scenarios (durable agents, queued continuations, Teams proactive) are blocked by the user-token problem, not by this refactor. `ComposeProfileDispatcher.cs:88/117-134` shows the existing detached-context workaround.

**Regression-test set** (task 010, rewritten as the MCP caller-path verification):
1. On a real host, a tool sees a non-null accessor `HttpContext` that is the same instance a test middleware captured, and its `IServiceProvider` is `RequestServices`.
2. The real `DataverseUserClient` behind a hand-written fake wire handler (the `ConfidentialClientMigrationSeamTests` pattern): WhoAmI succeeds over the MCP route; with no bearer token or no context it returns `UserContextRequired`.
3. An MCP `spaarke_complete_decision` variant of T170 with WhoAmIs == 1.
4. A plan-read stamp written by the MCP plan tool satisfies an MCP commit.
5. A pin on the stateless transport and `PerSessionExecutionContext=false`.
6. Existing suites unchanged: T170, `CallerWhoAmIMemoIsolationTests`, the chat `dataverse.*` handler tests, the `DecisionCommitService`/Signal tests and the 011 baselines.

**Task consequences.**
- 010 keeps its id, the auth tag, FULL rigor, opus and the uac-r2 review. It depends on 020, 021, 023 and 024, and finishes before 025.
- 012 is cancelled, together with its `DecisionSliceHttpContextGuardTests` ArchTest guard and 014's "empty the ratchet baseline" step.
- 017 depends on 011 only; 013 depends on 011 and 017. The critical path now starts 011 → 017 → 013 → 014.
- The commit invariants and D-207 text in 014 are unchanged.

## 2026-11-07 — Task 017 (B-2 result mapper): deviations and decisions

- **Shape.** `Api/Signals/DecisionResultMapper.cs` (static, no DI) holds every failure mapping of the worklist, decision-plan, suppression and decision routes. REST: `ToHttp(SignalReadResult|DecisionCommitResult|SignalAccessOutcome, HttpContext)`, `PlanRefused`, `AccessUnavailable`, `RecordNotFound`, `SuppressionUnavailable`, `SuppressionPartitionUndetermined`. MCP: `ToToolError(SignalReadResult|DecisionCommitResult|SignalAccessOutcome)` and `ToToolError(reasonCode, status)`, returning `DecisionToolError(ReasonCode, Message, Status)`. The plan route has no single result type yet, so its failures are named helpers; 013 adds a typed overload when it introduces the capability's plan result.
- **No `IsError` member on `DecisionToolError`.** A non-null `DecisionToolError` is the error; 020's `McpToolResults` sets `isError: true`. Success maps to null.
- **Reason-code constants stay where they are** (`DecisionPlanEndpoints.*ReasonCode`, `SignalReadEndpoints.WorklistUnavailableReasonCode`, `DecisionCommitReasons`, `DecisionActionReasons`, `ProblemDetailsHelper.RecordUnavailableReasonCode`). Moving them would rename public-to-assembly members used by the Ontology admin endpoints and tests (POML: reuse unchanged). The one reason code written as a literal in an endpoint description (`DecidedInInvoiceReview` in `DecisionCommitEndpoints`) is now interpolated from the constant; the OpenAPI text is unchanged.
- **`DecisionPlanEndpoints.cs` L251-345 (the POML's range) is not moved.** Those lines are the success-body DTOs (`DecisionPlanResponse.From`, `DecisionActionDto.From`, ...), not failure mapping; the MCP plan tool (023) can call `DecisionPlanResponse.From` as it is. Only the failure statics (`AccessUnavailable`, `CallerUnresolved`, the inline 422/503 problems) moved.
- **The worklist `set` 400 (`Results.ValidationProblem`) stays in `SignalReadEndpoints`.** It is input validation with no reason code; the MCP list tool takes a closed enum.
- **MCP messages are fixed text per reason code**, never a result's `Detail` (some details carry writer text, e.g. `record_refused`'s `({ex.Reason})`): ADR-015. An unknown code passes through with a general message for its status class.
- **A commit failure with a null or blank reason code** (none is built today) maps to the service's own default for that status (`step_failed`, `idempotency_unavailable`, `review_in_progress`, `not_authorized`), `signal_not_open` for Conflict, `review_invalid` for any other refusal, so a domain failure never becomes an exception. REST is unchanged (it keeps the null).
- **Test scope beyond 011's inventory** (one test, `ToToolError_EveryDeclaredReasonCode_HasItsOwnFixMessage`): every `DecisionCommitReasons`/`DecisionActionReasons` constant has its own message. Justification: the goal is every code REST can return, and `gate_undeclared`, `step_failed` and the executors' own codes are returnable but not baselined; it also fails when 015 adds `ontology.worklist.cursor_invalid` without a message. `ontology.signal.partition_undetermined` (not baselined) has its own test.
- **Finance drift (recorded, not changed; POML constraint).** Finance answers with an `errorCode` extension, not `reasonCode`: 30 `["errorCode"]` sites in 13 files under `Api/Finance/` (e.g. `ApExportEndpoints.cs`, `RuleSetEndpoints.cs`). A Finance MCP slice (design §17) must map through this mapper's vocabulary or fix that drift first.

## 2026-11-07 — Spike route guard and uac-r2 approval

- The spike failed the Router ArchTests: the scanner could not read `MapMcp`.
- Guard commit `fdfd7b1d23` on `spike/spaarkeai-mcp-phase0` fixes it. The scanner now reads `MapMcp(path)` as one POST route, and the commit adds must-fire and must-not-fire controls.
- The spike routes carry Permanent waivers: CallerScopedOnly for `legal-operations` and CallerSuppliedContentOnly for `spike-area-b`.
- Spike HEAD `22487c6537` contains master `d53d67f604`. CI is green.
- **uac-r2 approved it for the next dev window.** Deploying still needs the owner's go in their session.
- **uac-r2 condition for task 021:** no Permanent waiver carries over. Real tool-level policies replace them, and the ledger entries are rebuilt from scratch. This is now a constraint in the 021 POML.

## 2026-11-07 — Ontology review of 017: OK; binding K1 for 014

- Ontology reviewed `21882337f7`: OK, no F findings.
- **Binding for 014:** the MCP tool error for a Failed commit must carry the D-17 partial-write facts as an optional `DecisionToolError.Partial`: `failedStep`, `landed`, `possiblyLanded`, `recordMayExist`, `sentButNotRecorded`, `resumable`, `replayed`. It uses codes, ids and booleans only, never record text, and a test pins it.
- **Task 024** returns it in `structuredContent`.
- Both are now constraints in the POMLs.


## 2026-11-07 — Task 013 (B-1 capability: list and plan): deviations and decisions

- **Shape.** `Services/Signals/IDecisionCapability.cs` + `DecisionCapability.cs` (sealed partial; 014 adds `DecisionCapability.Commit.cs`). Members: `ListDecideAsync(ClaimsPrincipal?, ct, WorklistSet set = Lanes)`, `GetPlanAsync(HttpContext?, Guid, ct)`, `GetSuppressionAsync(HttpContext?, Guid, ct)`. Registered `AddScoped<IDecisionCapability, DecisionCapability>()` in `SignalsModule`. The interface is the seam two hosts (REST, MCP) consume.
- **`set` on the list.** The POML signature is `ListDecideAsync(ClaimsPrincipal, ct)`; the background says it calls `ReadAsync(set, user, ct)`. The REST route serves five sets, so the set is an optional trailing parameter (default `Lanes`). The list stays unfiltered; category partitioning is 022's.
- **Typed plan and suppression results (017's follow-up).** New `DecisionPlanReadResult` / `SuppressionReadResult` (with outcome enums) in `IDecisionCapability.cs`, and typed `DecisionResultMapper.ToHttp`/`ToToolError` overloads. The named helpers (`PlanRefused`, `AccessUnavailable`, ...) stay and the overloads call them, so the REST bytes come from the same code.
- **`UserContextRequired`.** The guard is "no `HttpContext`, or no authenticated identity" (the same test as `RequireAuthorization`'s default policy, so a request that reached a REST route always passes it). Both hosts answer it alike: 401 with `reasonCode` `DATAVERSE_USER_CONTEXT_REQUIRED` (REST never reaches it: the route's own 401 comes first, so no baseline moves). It is new in the mapper vocabulary and has its own fix message. For the worklist, `SignalReadResult` is ontology's type with no such outcome, so the capability returns `DecisionCapability.UserContextRequiredReadResult` (the `CallerUnresolved` outcome tagged with that code as its `Reason`). After review round 1 (K2) the mapper recognises it by reference, not by reason, so a read-service `CallerUnresolved` that ever carries the same reason stays the single 403. No edit to `SignalReadService.cs`.
- **Log category kept.** The suppression body logs through `ILogger<SignalSuppressionService>` as the route did.
- **"Full Work Item row" (goal text, FR-06) is not in 013.** No route returns a single full row today; adding one would be a new read path, and the acceptance criteria name only the plan and the stamp. Left to 023 (with 015's projection). Recorded here so 023 does not assume 013 built it.
- **Test harness changes (no golden edit).** The 011 plan/suppression contract host registers `IDecisionCapability` (and a stateless `SignalReadService` placeholder, the host maps no worklist route). Existing route tests that called the endpoint statics with an unauthenticated `DefaultHttpContext` now pass a signed-in context (the state `RequireAuthorization` guarantees) and build the capability through `tests/unit/domain/Signals/DecisionCapabilityFixtures.cs`. The ArchTest ledger hops for the three routes now name `DecisionCapability.*` then the original seam (2 hops).
- **Test scope beyond the criteria** (one line each): the suppression no-caller case (FR-06 pairs plan + suppression in one tool, same guard); the REST-route stamp test (the plan-read stamp behaviour must not change on REST); mapper parity rows for every plan/suppression outcome (FR-09: every REST code has an MCP mapping test).
- **Review round 1 (adversarial, `ffe5b3a84f`).** F3: no test pinned that the plan read's 503 from the inquiry check writes no stamp; `DoLanePrivacyTests` now asserts it on both 503 paths, with the ordinary To Do as the positive control. F3: stale ledger line citation fixed. K2: by-reference match (above).
- **Known limit for 020/022 (review K1).** The guard and the stamp key read the `HttpContext` passed in, while the Dataverse reads take the bearer token from `IHttpContextAccessor.HttpContext`. On REST they are the same object. The MCP tools must pass the ambient context (the POML says so) and the host must stay stateless (FR-01), or a session-held context could pass the guard as one principal and read as another. 020 should test this.

## 2026-11-07 — 013 done; one-caller rule for MCP tools

- 013 is done (`51f124bb6d`, `ffe5b3a84f`, `2323a9bb3a`). The 011 baselines pass, and `IDecisionCapability` is now the REST/MCP seam.
- **Known limit, now a binding constraint in 020 and 022:** the capability's guard and stamp read the `HttpContext` argument, but the Dataverse reads use `IHttpContextAccessor`. MCP tools must pass the ambient accessor context only, never a constructed or cached one.
- 020 pins this by reference equality on a real stateless host. Task 010 test 1 covers the same ground.
- The full unit suite in 013's run stopped at about 80 minutes, with 40 failures outside Signals. These look like load timeouts on a shared machine: 4 of the classes re-ran and passed. Before the next push, we confirm them through the CI Tier 2 run on PR #2587.


## 2026-11-07 — Task 014 (B-1 capability: commit): deviations and decisions

- **Direct delegation, service untouched.** `IDecisionCapability.CommitAsync(HttpContext?, signalId, review, ct)` (`Services/Signals/DecisionCapability.Commit.cs`) calls `DecisionCommitService.CommitAsync(signalId, review, http, ct)`; `DecisionCommitService.cs` has an empty diff. Every invariant with before/after file:line: `notes/b1-commit-invariants.md`.
- **No-caller answer.** `DecisionCommitStatus` is ontology's enum (not editable here), so the guard returns `DecisionCapability.UserContextRequiredCommitResult`, a `CallerUnresolved` result tagged with `DATAVERSE_USER_CONTEXT_REQUIRED`. `DecisionResultMapper` recognises it by reference, as 013 does for the worklist: 401 on both hosts. A service `CallerUnresolved`, or a `with` copy (a ledger replay), stays the single 403.
- **D-17 facts for MCP (ontology review of 017, binding).** `DecisionToolError` has an optional `Partial` (`DecisionToolPartial`), set only for a `Failed` commit. It carries `failedStep`, `landed`, `possiblyLanded`, the steps (`DecisionToolStep`: key, code, phase, status, written, possiblyWritten, reasonCode; no `Detail`), `recordMayExist`, `sentButNotRecorded`, `resumable` and `replayed`, with the values REST returns. `reviewId` and `actionCode` (also REST Failed extensions) are not in it, because the constraint's list leaves them out; the failed action's code is in `Steps`. **For 024:** `Partial` serialises as `"partial": null` on every other error unless the tool omits nulls.
- **Deviation: one-line test-helper edit.** The POML says every `DecisionCommitServiceTests` partial passes "with no test edits". The handler now takes `IDecisionCapability`, so `ThroughTheRoute` (`DecisionCommitServiceTests.cs:1460`), which called the handler with `rig.Service()`, could not compile unchanged. It now passes `DecisionCapabilityFixtures.Capability(commits: rig.Service())`, and the three D-119 tests go through the real route path. No assertion changed; Task174 (13) and T170 were not touched. `DecisionCapabilityFixtures.Capability` gained an optional `commits` parameter.
- **Deviation: ArchTest hop limit.** The commit route's declared chain becomes handler → `DecisionCapability.CommitAsync` → `DecisionCommitService.CommitAsync` → `SignalCoreRecordAccess.AuthorizeAsync` (3 hops). First commit `d5bee692a6` raised the global cap to 3. After the adversarial review (K2: wider than needed) it was narrowed: the cap stays 2, and only `ThreeHopHandlerDecisionRoutes` (the commit route) may use 3. Must-fire controls: 3 hops on another route fails; 4 on the pinned route fails. uac-r2 should see this guard change.
- **Known limit (review K3, cost).** `DecisionCapability` is scoped and now takes `DecisionCommitService`, so worklist, plan and suppression requests also build the commit service's graph (executors, follow-ups, notifier). A constructor fault in that graph would now fail the read routes too. Every registration involved is unconditional, so nothing fails to resolve today. Fixing it means `Lazy<DecisionCommitService>` or a separate commit capability, and both need a `SignalsModule.cs` edit that this task may not make. Left as is; revisit if 015/022 measure a cost.
- **Spec/code gap: ISS-004 (#2628).** The spec says a commit needs a prior plan read, but the service takes "no stamp" as "the review started now". The acceptance criterion "no prior plan read returns the existing refusal reason code" is met in the one case where a refusal exists (`signal_not_open` for a system-closed Signal), and a positive control pins it. Making the plan read a hard gate is an owner/ontology decision.
- **Test scope beyond the criteria** (one line each): the WhoAmI = 1 test through the capability (FR-10 names it for the MCP commit, and the capability is that entry); the plan-read positive control (without it, the no-plan-read test could pass for an unrelated reason); `ToToolError_ServiceCallerUnresolvedWithTheUserContextRequiredReason_StaysTheSingle403` (pins the by-reference match against a `with` copy).
- **Mutation check.** With the guard narrowed to `http is null`, the mapper's 401 branch removed and `Partial` not set, 7 of the 17 new tests fail. With the code restored, all pass.

## 2026-11-07 — Task 016 (B-3 lookup search and REST route): decisions and deviations

- **Concrete choices for FR-07.** Cap: **25** candidates per call (`DecisionLookupSearch.MaxResults`; `$top=25` plus a server-side cut). Route: **`GET /api/v1/signals/{signalId:guid}/lookup?parameterCode=&query=`** in the existing Signals group of `DecisionPlanEndpoints.cs`, inheriting the group's `RequireAuthorization` (default workforce policy) and `dataverse-query` rate limit; no `ExternalCollaboration`, no external access guard; `EndpointMappingExtensions.cs` unchanged.
- **Deviation from step 2 (directional): not through `IDecisionCapability.GetPlanAsync`.** It writes the plan-read stamp the commit route reads as the review start (`DecisionPlanReadStamp`, "latest read wins"), so a search per keystroke would keep moving that start; its response also carries no matter id, which the budget scope needs. The search runs the plan route's own first two calls instead, unchanged and in the same order: `SignalCoreRecordAccess.AuthorizeAsync` (so an unreadable Signal gets the plan route's exact refusal) then `DecisionPlanService.GetAsync` (a refused plan is the plan route's 422). The Create budget / Mark complete plan adjustments change no Person or Lookup parameter, so they are not applied (known limit: on a matter with no active budget, `budget` answers an empty list rather than invalid_parameter).
- **Scope per table (design §8 B-3).** Person → active contacts (name or email contains the text). `sprk_budget` → active budgets with `_sprk_matter_value` = the Signal's core record when its table is `sprk_matter` (D-18; the rule `ReviseBudgetExecutor` refuses against). A Signal with no matter core reads nothing and gets an empty list (the Console also offered project budgets; the executor refuses them, so the server does not). `sprk_organization` → active organisations by name (`statecode eq 0` added; the Console's picker has none — narrowing only). A code two offered parameters disagree on, or a parameter that is not Person or a known Lookup, is invalid_parameter.
- **Typed text.** Trimmed; > 100 characters is invalid_parameter; SQL `LIKE` wildcards bracket-escaped (`[`→`[[]` first, then `%`→`[%]`, `_`→`[_]`; Dataverse runs `contains()` as `LIKE`, so a typed `%%` or `__` would otherwise list every row: adversarial review F4, same rule as `RecordContainerResolver.EscapeForLike`, which is private to another subsystem, so a local three-call chain rather than widening its visibility), then quotes doubled, then URL-encoded (`Uri.EscapeDataString`), so `'`, `&`, `#`, `?`, `+`, `%` cannot end the literal, the option or the URL. Contacts/organisations need ≥ 2 characters (empty list, no read, as the Console); a budget search with less lists the matter's budgets.
- **Vocabulary: no new reason code.** Unknown/unsearchable parameter → `ontology.decision.invalid_parameter` (422, `DecisionCommitReasons.InvalidParameter`). Search or plan read fault → `ontology.signal.access_unavailable` (503, the mapper's answer for "a read the route needs after the access check"). Mapping lives in `DecisionResultMapper.Lookup.cs`; `DecisionResultMapper` became `partial` (one-word change, to stay clear of 014's edits).
- **`[FromServices]` on the handler's search parameter** so the task 011 golden-baseline host (maps this group, does not register the search) still starts; production registers it unconditionally in `SignalsModule`.
- **Test scope beyond the criteria** (one line each): the client's `UserContextRequired` from the OBO client is passed through (FR-02 no app-only fallback); a plan-read fault is 503 (fail closed); the 200 JSON shape is pinned (new route, no golden baseline; 023 consumes it).
- **Seeding proofs (mutation, then restored):** dropping the matter clause fails the other-matter-budget tests (7 fail); removing the escaping fails the quote/operator tests; removing the cut fails the cap test; weakening the caller guard to a null check fails the no-caller tests; removing the LIKE escaping fails the wildcard tests (5 fail).
- **Known limit (K-class): "a record the caller cannot read never appears"** is proven at the module boundary (every lookup read goes through `IDataverseUserClient`; no app-only read is made), not against live Dataverse row security; a live check belongs to the deploy-gated E2E (041/042).
- **Review (adversarial, opus, one pass) and fixes.** No blocking defect. Fixed: F4 LIKE wildcards (above); F3 the unreadable-record test asserted a property of its own fake, now it asserts what the search owns (lookup rows only through the caller client; the strict app-only mock reads configuration only); F4 no end-to-end Do-lane reassign test, now `DoLanePrivacyTests` pins that the assignee lookup searches contacts for the assignee and answers a same-BU colleague exactly as an unreadable Signal (no contact read past the gate).
- **Known limits (K-class, not defects):** K4 the MCP fix text for `invalid_parameter` is commit-oriented (task 023 owns the tool wording); K2 a caller 403 on the lookup table maps to 503 "try again" rather than a permission message (fail closed; same as the plan route's after-gate reads); K3 one keystroke costs 4–6 caller round trips (WhoAmI, Signal, core pair, policy version, search) on the `dataverse-query` limiter (the Console debounces; caching the gate is out of scope); K1 a Signal whose core is a project gets an empty budget list (matches `ReviseBudgetExecutor`).
- **Observed, not adjudicated:** `IDecisionCapability` (task 013) is also a 1:1 interface counted in the ADR-010 ratchet without a documented entry; reported to the main session.

## 2026-11-07 — Ontology reviews of 014 and 016: OK; ISS-004 ruled intended

- **014 and 016:** OK, no F findings.
- **ISS-004 (#2628), closed.** "No plan-read stamp = review starts now" is intended. It is the fail-safe direction: earlier system closures count as before the review, so a system-closed Signal gets `signal_not_open`. The stamp is best-effort: cache, 4-hour TTL, never fails a read. A commit is always validated against the current plan. The spec wording is amended. For MCP, requiring the plan tool first is a usability guard only.
- **016 K2:** the class remarks now say a new plan adjustment that touches Person or Lookup parameters must also be applied in the lookup search.
- **016 K1:** type-ahead must debounce at 300 ms or more and keep the 2-character minimum. Added to task 032.
- **014 note (not blocking):** `DecisionCapability` builds `DecisionCommitService` on read routes too. If that becomes costly, use `Lazy<>`.

## 2026-11-07 - Task 015 (B-5 slim summary, privilege flag, paging cursor): decisions and deviations

- **Slim row vs. REST.** `WorklistItemRow` (the REST DTO, pinned byte for byte by the 011 baselines) gains no member. `WorklistItemSummary` is a separate projection. The privilege flag and the rank keys reach it through an `extras` side channel: `SignalReadService` keeps one public `ReadAsync`, which gains an optional last parameter `IDictionary<Guid, WorklistItemExtras>? extras = null` that it fills when given (`WorklistItemExtras`, `RankKey`). The routes call it without `extras`, so their behaviour and responses are unchanged. There is no `internal` overload: an overload pair broke the task 167 authorization guard (see Review below). The Lanes FetchXML merely selects one more column (`sprk_privilegeflagged`, added in code like the Decision Record column: `WithColumn`), so the config row in Dataverse is not edited. The 011 baselines and every existing golden file pass unedited. Step 6b (D-210) is untouched.
- **Deviation: the 600-byte row (FR-11) drops `Sentence`.** Title, subject name and rule short name are clipped by escaped-byte budget (48/56/32 bytes, now 28/36/18 after review fix F4; ellipsis when cut) and nulls are not written. The rule sentence (up to 2,000 characters) cannot share a 600-byte row; the full row, sentence included, arrives with the plan. The members a Decide-lane row never carries (evidence lines, Decision Record, closed-set members, Do-lane subject reference) are omitted. No widget-needed member was dropped. Owner awareness: if the widget wants the sentence in the list, the row needs a bigger budget (50 rows are 30 KB at 600 bytes, so the cap has room to 1 KB).
- **Paging (FR-05).** Page size 50, stateless opaque cursor (base64url of a small versioned JSON). It carries only ids, rank keys, times: no record text. It records the cursor item, its group's core id and best rank, and the core ids of the groups already returned in full (the last 256). Resuming finishes the cursor's own group first, then the other groups in the current Console order, skipping returned groups. Reason: when a returned group's best item is resolved between pages (the Start-review walk does exactly that) the group moves later in the list, and a plain position cursor lists its remaining items twice. A mutation check (dropping `Returned`) fails the stale-cursor tests. Not signed: it only positions a window in the list the caller's own read returns.
- **Reason code.** `ontology.worklist.cursor_invalid` (400, `SignalReadEndpoints.CursorInvalidReasonCode`), mapped to an isError tool error by `DecisionResultMapper.ToToolError(DecidePageResult)`. The malformed-cursor check runs before any Dataverse read.
- **Capability.** `IDecisionCapability.ListDecidePageAsync(ClaimsPrincipal?, cursor, ct)` (option C: no `ICallerContext`). A null or unauthenticated caller is `UserContextRequired`, no app-only fallback. No new interface, DI registration, endpoint or package.
- **Seed note.** The world seeded for the paging tests now has truly mixed severities (a matter's best item is not its only item); the first draft passed severity per policy and the fake ignored it.
- **Known limits (K-class).** (1) A group's remainder is remembered only for the last 256 returned groups; a lane with more groups than that may list the remainder of a long-ago group again, and (only once the cursor holds 256 groups) passes over a group that moved ahead of the cursor's group between pages. Below 256 every group not yet returned is listed wherever it now ranks (015 review F1). (2) A tampered cursor can move the window but never shows a row the caller cannot read. (3) The Decide lane never holds a no-core group (a no-core Decide row is never returned), so the cursor does not need a Not filed key.
- **Build and tests.** Sprk.Bff.Api 0 warnings, 0 errors. Sprk.Bff.Api.Tests (Signals, WorklistItemSummary, ContractBaseline): 4393 pass, 2 skipped (live). Sprk.Bff.Api.IntegrationTests (Signal filter, includes the 011 worklist baselines and the one-batched-BillingEventRead test): 153 pass, 2 skipped (live). Spaarke.ArchTests: 1998 pass. 11 new paging/privilege integration tests; the unit tests cover the slim row, the cursor wire contract (malformed, tampered, byte-flipped) and the capability guards. Mutation checks: dropping `Returned` fails the stale-cursor tests; dropping the privilege column fails the privilege test.
- **Publish size** (dotnet publish -c Release -r linux-x64 framework-dependent, Compress-Archive Optimal over the output, PDBs included, fresh worktrees C:\wt015m / C:\wt015b, 191 files each side): master 23567b2f93 = 41,168,000 B (39.26 MB); branch 4b23aec7fd = 41,199,767 B; delta +31,767 B. Under 55/60 MB. dotnet list package --vulnerable --include-transitive: none. No new package.
- **Review (self, code-review + adr-check; no subagent).** Fixed in scope: (F) the first cursor carried the group's record number and type, i.e. record text in a model-visible result (FR-04): now ids, ranks and times only; (F) the task 167 authorization guard (`ArchTests`, 2 failures) did not credit `GET /api/v1/signals/worklist` once `ReadAsync` became an overload pair whose delegating body does not reach the caller client: now one `ReadAsync` with an optional `extras` sink, and `RankKey` / `WorklistItemExtras` are public records because the public method names them; (S) the paging test seed claimed mixed severities but the fake ignored per-policy severity: now truly mixed. ADR-010 (no new interface), ADR-013 (no AI type touched), ADR-008/028 (caller identity only, no app-only fallback): no conflict. Component justification is in the headers of `WorklistItemSummary.cs` and `DecideLanePaging.cs`.
- **PrivilegeFlagged has no production writer (ontology DI-64); FR-04 source pending owner decision (2026-11-07).**
- **Review fix F1 (adversarial review).** Resuming skipped any group not yet returned whose best item now ranked ahead of the cursor's group (a new Critical Signal on its matter, a subject turned high priority, a policy severity change), so its unseen items were lost. The rank check now applies only when the cursor holds `DecideCursor.MaxReturnedGroups` (256) groups; below that `Returned` is complete, because every Decide group has a core record. Regression test: `DecidePaging_AStaleCursor_WhenAnUnreturnedGroupNowRanksAheadOfTheCursorGroup_StillReturnsItsItemsOnce`.
- **Review fix F4 (option A, coordinator 2026-11-07).** Each `WorklistItemSummary` carries its group's `CoreRecordId` (54 bytes, taken out of the text budgets: title 48→28, subject name 56→36, rule short name 32→18 escaped bytes; the worst-case row stays at 600). `DecidePageResult.Cores` maps each core record with a row on the page, once, to a `WorklistCoreSummary` (name clipped to 120 bytes, number to 40) taken from the same caller-trimmed `WorklistGroup.Core` the REST worklist returns. A record with no row on the page has no entry. Worst-case page (50 worst rows, 50 worst entries, a cursor remembering 256 groups) is pinned under 64 KiB (NFR-02). REST unchanged; no golden edits.
- **022 must also drop page-map entries (core name and number) for groups whose items are privilege-reduced in model-visible structuredContent.**
- **Master sync.** origin/master has no change to `Services/Signals/**`, `Api/Signals/**` or the two test projects since the merge base. PR #2580 (task 174) overlaps the files but is already an ancestor of this branch. Ontology reviews `Services/Signals/**` and `Api/Signals/**` (noted in the commit body).

## 2026-11-07 — Ontology review of 015: OK; FR-04 derivation is a hard gate on 022

- Ontology reviewed 015 (`4b23aec7fd`, `3eccab0c81`, `42a3a35efa`): OK, no F findings.
- **K1, binding.** The FR-04 privilege-derivation task is a hard prerequisite of 022. There is an escalation trigger in the 022 POML, and the TASK-INDEX dependency gets added when the task is created after the owner's ruling.
  - The derivation lives in `Services/Signals/` so ontology DI-143 (#2630) can reuse it for the Decision Record snapshot.
  - Its done-when test: a Privileged or Potentially Privileged communication subject has no SubjectName or Title in model-visible text.
- **K2:** each page re-reads the whole lane. If lanes grow past 256 groups, consider a short per-caller cache. No change now.
- **Recommendation to the owner (ontology agrees): "A widened."**
  - Derive at read time, as the caller, batched per page, from the subject communication's `sprk_privilegeclassification` plus its witness communications.
  - Privileged or Potentially Privileged = flagged; a read fault or an unreadable record = flagged; None or null = not flagged.
  - The owner's ruling is pending.

## 2026-11-08 — Owner ruling FR-04: option A widened; task 018 added; 022 depends on 018

- **Ruling (owner, 2026-11-08): "A widened"**, as the ontology team proposed. A Decide item is privilege-flagged when either of these communications has `sprk_communication.sprk_privilegeclassification` = Privileged or Potentially Privileged:
  - its subject, when the subject is a `sprk_communication`;
  - any of its witness or evidence communications.
- **Other rules in the ruling.**
  - Derived at read time, as the caller (`IDataverseUserClient`, no app-only fallback), with one batched read per page, shaped like D-142's batched witness read.
  - A read fault flags the item (fail closed). A communication the caller cannot read flags the item. None or null is not flagged.
  - `sprk_signal.sprk_privilegeflagged` is not the source: nothing writes it (ontology DI-64).
  - The helper lives in `Services/Signals/`, with a clear public method on an injectable type, so ontology DI-143 (#2630) can reuse it for the Decision Record snapshot. Its remarks document that reuse.
  - Privilege never gates a read on its own (owner ruling 2026-07-16). The flag only reduces model-visible text, in task 022.
- **Plan.** Task 018 (opus/high, FULL, deps 015) builds the derivation. 022 depends on 018 as a hard dependency; its hard-gate trigger now reads "do not start until 018 is done". Spec FR-04 is amended, with an Owner Clarifications row for 2026-11-08.
- **Done-when split.** 018's test (h) asserts the flag is true on the summary of a Privileged communication subject seeded with a marker in its title and subject name. The test that the marker is absent from model-visible text belongs to 022, which does the reduction.

## 2026-11-08 — Task 018 (FR-04 privilege derivation): decisions, review, limits

- **Shape.** New injectable concrete `WorkItemPrivilege` (`Services/Signals/WorkItemPrivilege.cs`, scoped, no interface: ADR-010). Public API for DI-143 (#2630):
  - `static WorkItemPrivilegeSources SourcesOf(string? subjectTable, Guid? subjectId, string? storedEvidence)` names an item's communications; `WorkItemPrivilegeSources(IReadOnlyList<Guid> CommunicationIds, bool Undetermined)` with `None` / `Unknown`.
  - `Task<IReadOnlySet<TKey>> FlaggedAsync<TKey>(IDataverseUserClient caller, IReadOnlyDictionary<TKey, WorkItemPrivilegeSources> items, CancellationToken ct)` returns the flagged keys.
- **Read.** As the caller only. One `sprk_communications?$select=sprk_communicationid,sprk_privilegeclassification&$filter=In(...)` read per 200 distinct ids (one per page in practice: a page of 50 items names fewer than 200), 0 reads when the page names no communication, 0 on REST.
- **Outcomes.** Privileged / Potentially Privileged → flagged. None or null → not flagged. Any other value → flagged. Id not returned (unreadable) → flagged. 403 (D-142 verdict) → the chunk's items flagged. 401, 5xx, 429, unparseable body, `@odata.nextLink` or an exception → every item needing the read flagged, one Warning log with ids/codes only (ADR-015). Cancellation rethrown. Evidence that is not a JSON array, a `kind:"communication"` line with an unusable ref, or a communication subject with no id → `Unknown` → flagged without a read.
- **Untyped subjects (DI-63).** `sprk_communication` has no recordtype catalog row, so a communication subject arrives untyped. An untyped subject id joins the same In-list read: a None or null communication is not flagged; a Privileged / Potentially Privileged or unreadable one is. An untyped id that is not a communication is not returned, so its item is flagged. Accepted: today every untyped subject is a communication (`SignalWriter` writes only communications untyped); a future untyped table would fail closed, not open.
- **Plumbing.** `WorklistItemExtras(RankKey Rank, WorkItemPrivilegeSources Privilege)`; `SignalRow.PrivilegeFlagged` and the `sprk_privilegeflagged` select are gone (DI-64); the Lanes fetch selects `sprk_evidencerefs` (no-op on today's config, guards a config that drops it). `DecideLanePaging` marks rows flagged until judged; `DecisionCapability.ListDecidePageAsync` judges the page with one `FlaggedAsync`. REST route unchanged, no golden edits.
- **Review.** Adversarial (opus, one pass): F4 untyped communication subjects were always flagged → fixed (above); F2 stored-evidence choice untested → test added; F2 wrong "one read per page" comment → fixed; K1 typed communication with no id → hardened to Unknown; K4 communication line with unparseable ref → hardened to Unknown; K4 evidence column config-dependent → `WithColumn`. code-review: no Critical; suggestions kept (idiom of `EarlierInvoiceReadability`; defensive null check fails closed). adr-check: no violations (ADR-002/008/010/013/015/028/029/038 compliant).
- **Tests.** Fail-before: the new and changed integration tests on the 015 code: 12 failed, 0 passed. Pass-after: Sprk.Bff.Api.Tests (Signals|WorklistItemSummary|ContractBaseline) 4424 pass, 2 skipped (live); Sprk.Bff.Api.IntegrationTests (Signal) 167 pass, 2 skipped (live); Spaarke.ArchTests 1998 pass. The unit tests target a type new in this task.
- **Publish size** (dotnet publish -c Release -r linux-x64 framework-dependent, Compress-Archive Optimal, fresh worktrees C:\wt018m / C:\wt018b, 191 files each side): master 57748ebf6d = 41,172,194 B; branch 6aec16b753 = 41,204,688 B; delta +32,494 B (whole branch vs master). No package change; `dotnet list package --vulnerable --include-transitive`: none.
- **Known limits (report to owner).** (1) No BFF code writes `sprk_privilegeclassification`; the AI privilege flag lives only in `sprk_associationprovenance`, so an AI-flagged but unclassified email reads null and is not flagged. (2) If field-level security is later put on the classification column, a caller without the column reads null and the item is not flagged. (3) The fake World does not strip unselected columns, so a dropped `sprk_evidencerefs` select is covered by `WithColumn`, not by a test.
- Ontology reviews `Services/Signals/**` (noted in the commit body).


## 2026-11-08 — FYI from legal-ai-accelerator-claude-r2 (coordination, no scope change)

- r2 v1 needs no MCP server. `/mcp/legal-operations` is r2's v2 "connected mode", and r2 won't build its own server. Its r2 work has moved to the Claude Desktop session "accelerator-claude-r2".
- **Claude as a host (future, not v1 scope):**
  - remote MCP connectors are called from Anthropic's infrastructure, and only Owners add custom connectors on Team/Enterprise plans;
  - read-only tools need read-only annotations (our tools already carry `readOnlyHint`);
  - Claude for Word in Foundry mode calls MCP servers from the user's machine and needs CORS for `https://pivot.claude.ai`;
  - an admin "bootstrap endpoint" (per-user MCP servers and up to 20 skills) is a possible v2 BFF job.
- MCP Apps (`ui://`) render in both Claude and M365 Copilot, so the same widget could serve both.
- Source: `projects/spaarke-legal-ai-accelerator-claude-r2/notes/research/` (`a727322de3`).

## 2026-11-08 — Ontology review of task 018: APPROVED (no F findings)

- Reviewed `6aec16b753` (`Services/Signals/**`). Checked:
  - the evidence ref format matches `SignalEvaluator` (`{clause.Related}:{id:D}`, Kind "communication");
  - `sprk_signal.sprk_evidencerefs` is not field-secured, so the caller's read can't null it out;
  - there are no duplicate keys in the page map;
  - flagging is the default, and only judged items are cleared; faults and 401 flag;
  - an untyped subject is read as a communication, so it can only over-flag;
  - None and null don't flag.
- Ontology accepts the three known limits as part of the ruling; they record it as D-212.
- Their DI-143 (#2630) will reuse `WorkItemPrivilege.SourcesOf` + `FlaggedAsync` with the deciding caller's client once 018 is on master.
- **Obligation:** notify ontology when 018 reaches master. It rides the project PR #2587.

## 2026-11-08 — 002 (b): the Dev Portal requires a client secret; owner confirms; ADR-028 A10 Path A (dev expiry up to 24 months)

- **Finding:** the Teams Developer Portal OAuth client registration does not save without a client secret, so A10's preferred public client with PKCE is not available. This feeds the A10 follow-up note (A10 "Open … T5").
- **Owner confirmed creating the secret** (CLAUDE.md §9).
  - The owner creates it in Entra and pastes the value straight into the Dev Portal; the agent never sees the value.
  - Named owner: the project owner.
- **Owner chose Path A (§6.5)** after the ADR-conflict notice:
  - the dev connector secret may expire up to 24 months out (the Entra portal maximum), instead of A10's 180 days;
  - the 180-day cap stays for customer stamps;
  - recorded in spec.md ADR Tensions.
- **Consequences:**
  - the connector app becomes a confidential client: "Allow public client flows" off, and the portal redirect URI goes on the **Web** platform;
  - a rotation runbook is still owed (`docs/guides/`, task 052).


## 2026-11-12 — Plan refreshed against master (1,435 commits since bcdc0e0069)

- **Why:** before Phase B, the owner asked that the open tasks be checked against current master. Read-only review: `git diff bcdc0e0069 origin/master` over every path the open POMLs, spec, design and plan cite. All 29 POMLs still parse and the status drift check is clean.
- **020 now ports the route-guard scanner vocabulary for `MapMcp`** (from spike commit `fdfd7b1d23`). The first `MapMcp` call otherwise turns `NoRouteIsRegisteredInAFormTheScannerCannotRead` red, and the Stop hook and CI `arch-tests` block on it. 020 also makes the minimum census changes the scanner forces: count 152 → 153, a `GovernedFile` entry, a `NotAuthorizationForm` entry and an interim **Pending** waiver owned by 021. The spike's Permanent waivers stay forbidden. 021 keeps the final ledger entries, tool policies and annotation checks.
- **Repo-wide changes the open tasks now follow:**
  - a blocking Tier 1 "Format (changed C# files)" check (PR #2663);
  - CS0618 is a build error again (`9456083c78`); migrate or escalate, never suppress;
  - the Stop hook runs ArchTests;
  - adding a Tier 1 job (025) needs an owner-approved §6.5 Path-A exception to FR-A02.
- **Contract additions:** 024/032 carry D-216 commit warnings (`inquiry_email_not_archived`) through unchanged; 022 maps an Unavailable lanes read (`core_pair_read_failed`) to a tool error, never a partial list.
- **Names and facts brought current:**
  - the connector is "Spaarke MCP" everywhere (ontology row updated in `324cf6e5e2`, docs branch);
  - the connector client is confidential (no PKCE);
  - T5 is answered;
  - task 050 can no longer meet "≤ 200 lines", because root CLAUDE.md is already 218. It now adds no net lines without the owner's OK.
- Report: session scratchpad `plan-drift-report.md` (not committed); this entry is the record.

## 2026-11-12 — Start 020 before 003 closes (owner go)

- **Why:** a Microsoft 365 Copilot outage blocks 003's remaining live tests. The owner chose to start 020 now rather than wait.
- **What 020 actually needs from 003 is already in hand:**
  - T0 passed live (`notes/phase0-results.md`): stateless calls through the connector, 401 / 406 / 200 / 405.
  - T13's route mechanism (one `MapMcp` per route, the tool set chosen per request path) passed in-process on the spike (`notes/spikes/phase0-spike-measurements.md` §4). The live T13 run decides naming in Sources and on the approval card, not the mechanism.
- **What 020 does not take from 003:** the widget budget (Size → 030), the confirmation wording (T3/T4 → 032), and the packaging route (T2/T14 → 040). None of those tasks start before 020 and 021 finish.
- **Risk if live T13 surprises us:** naming only. The fallback in 020's notes (one route that filters by area) keeps the `/mcp/{area}` URL shape.
- 003 stays open (🔲) until every Phase 0 row has a result and the owner has reviewed it.

## 2026-11-12 — Task 020: MCP host limits and shape

- **`mcp` rate-limit policy:** 60 requests per minute per caller, sliding window (6 segments), queue 0, partitioned like every per-user policy (`RateLimitingModule.GetUserId`, the opaque caller key: `oid`, else `sub`). A chat turn is 2 to 4 stateless calls (`initialize`, `tools/list`, `tools/call`) and a widget adds its own `callServerTool` calls, so a person at normal pace stays well under 60; a looping model or a runaway widget gets 429 at once (no queue) and every other caller keeps their own budget. Constants: `RateLimitingModule.McpPolicyName` and `McpPermitLimit`. Revisit with NFR-01 measurements on dev.
- **Request-body limit:** 256 KiB (`McpEndpoints.MaxRequestBodyBytes`, `RequestSizeLimitAttribute` metadata, enforced by Kestrel; a Decision review is a few KB). Over the limit is 413. TestServer does not enforce it, so the contract tests run a real Kestrel listener.
- **Kill switch:** `Mcp:Enabled` (default false), read once at registration; false registers `NullMcpToolCatalog` (ADR-032 P3) and `McpEnabledFilter` answers 503 `mcp.disabled` after authorization (an anonymous caller still gets 401). The SDK services and the route exist in both states. A change needs a restart.
- **Route mechanism (Phase 0 T13):** one `MapMcp` per area route; the tool set is chosen per request in `HttpServerTransportOptions.ConfigureSessionOptions` from `McpAreaMetadata` stamped on the endpoint, not from the path text. Tool classes are found by `[McpArea("legal-operations")]` on a class that derives `McpToolDefinition` (`McpToolCatalog` scans for it), so tasks 022-024 add files without editing a registration file. **Shape for 022-024:** a tool is a class with `Create(IServiceProvider services)` that returns `McpServerTool.Create(<static method group>, new McpServerToolCreateOptions { Services = services, Name, Title, ReadOnly, Description })`; the static method takes what it needs (`IHttpContextAccessor`, `IDecisionCapability`, ...) as parameters, which the SDK resolves from the request on every call. Passing `Services` is required: without it the SDK treats a service parameter as a tool argument and the call fails.
- **`PerSessionExecutionContext`:** not set. In SDK 2.3.1 the property is obsolete (MCP9006, a build error) and its default is `false`; stateless mode is `SessionMode = Stateless`. Task 010 pins both with a test.
- **Package chain (NFR-08):** `Microsoft.Extensions.AI` and `.OpenAI` 10.3.0 to 10.11.0 (required by `ModelContextProtocol.Core` 2.3.1), which pulls `OpenAI` 2.8.0 to 2.14.0 and `Microsoft.Extensions.Logging.Abstractions` to 10.0.13 (the NightlyTests pin). `Azure.AI.OpenAI` stays 2.8.0-beta.1.
- **SDK note:** SDK 2.3.1 calls `IHttpResponseBodyFeature.DisableBuffering` itself for a served request; the route's own buffering filter stays so the behaviour does not depend on that, and its test asserts it on the 503 path where the SDK never runs.

- **Deviation from the brief's likely shape (C7 reflection ban):** the first catalog used `[McpServerTool]` on methods and `Type.GetMethods` to find them. `PoaShareClientSingletonGuardTests` C7 (owner round 48) bans method lookups by reflection on any type, so the catalog uses delegate-based `McpToolDefinition` classes instead and the guard is untouched. The SDK's own attribute scan was not an option (it registers one flat tool set and cannot partition by area).

- **ArchTests ledger:** `PendingOwners` gains "021" (the interim `POST /mcp/legal-operations` waiver is owned by task 021; the set was closed over the 2026-10 sweep tasks). 021 deletes the waiver when it credits the route.

### 2026-11-12 — Task 020 review: known limits (K-class, recorded, not fixed)

- **K1 — tools stay off until 021 by task order only.** The default JwtBearer scheme accepts any workforce tenant (`organizations` authority), and the route is signed-in only until 021 adds the A10 refusals and per-tool policies. 022–024 depend on 021 in the plan, but nothing mechanical stops a `[McpArea]` class landing earlier. Candidate guard for 021: an ArchTest that fails if any `[McpArea]` type exists while the 021 Pending waiver is present.
- **K2 — `PendingOwners` gained a bare `"021"`.** Any Pending waiver that cites "021" now passes. 021 removes the owner together with its waiver.
- **K2 — the SDK registers `IdleTrackingBackgroundService`.** It is SDK-owned, and in Stateless mode its `ExecuteTask` is null, so it never starts (reviewer probe). Stateful mode would run it. 020 adds no background work of its own (ADR-052).
- **K3 — SDK sensitive logging.** SDK 2.3.1 logs whole JSON-RPC messages (tool arguments included) at Trace/Debug. `appsettings.template.json` now caps `ModelContextProtocol` at Warning (ADR-015).
- **Fixed in review:** the real-BFF kill-switch test used `ConfigureAppConfiguration`, which `AddMcpModule` never saw, so the "enabled" row ran disabled. It now uses `UseSetting` and asserts the catalog type, which also runs the real BFF tool scan. Also fixed: stale M.E.AI 10.3.0 pin comments in the csproj, a `DateTime.UtcNow` in the test token helper (tests/CLAUDE.md), and the waiver's line reference (`McpEndpoints.cs:44`).
- **Filed, out of scope:** #2756 (ISS-005), the rate-limit `OnRejected` log writes `User.Identity.Name` on every 429.

## 2026-11-12 — Task 021: A10 on /mcp, per-tool policies, MCP route credit

- **A10 is enforced by an endpoint filter, not by changing a scheme.** `McpConnectorTokenFilter` (`Api/Mcp/McpToolAuthorization.cs`), chained right after `.RequireAuthorization()`, refuses with 401 (`WWW-Authenticate: Bearer error="invalid_token"`, ProblemDetails `errorCode` `mcp.token_not_accepted`) every caller that is not: an identity from the default scheme (never `Ciam` or `WorkforceHome`); `tid` = `AzureAd:TenantId`; `iss` exactly `https://login.microsoftonline.com/{tid}/v2.0`; every `aud` the BFF app (bare or `api://`; the Copilot audience is refused); `idtyp`, if present, `user`; `scp` containing `user_impersonation`; a GUID `oid`. Claims are read in short and mapped form; a multi-valued claim passes only if every value does. Unset or non-GUID `AzureAd:TenantId`/`ClientId` fails closed. It logs the reason only (NFR-05). `AuthorizationModule.cs` and every shared scheme and policy are unchanged, so the "change an existing scheme" escalation trigger did not fire. A policy failure would have been 403; a filter gives the 401 the spec asks for.
- **Why a filter at all, given the default scheme.** That scheme already refuses CIAM (FR-23) and A9 home tokens (its tenant-specific metadata pins the Spaarke issuer; `AuthorizationModuleWorkforceHomeTests.ValidHomeToken_OnRouteOutsideExternalCollaboration_Returns401`). It also accepts what A10 does not: the April Copilot audience, app-only tokens and tokens without `user_impersonation`. The filter states A10 explicitly instead of relying on library defaults (the FR-23 principle). **Correction to 020's K1:** the default scheme is not on the `organizations` authority; the A9 refusal held before 021 (the CIAM and A9 tests pass without 021's production change, as pinning tests).
- **Per-tool policies (B-7).** `AddMcpServer().AddAuthorizationFilters()`: `tools/list` hides a tool whose policy the caller fails and `tools/call` refuses it (JSON-RPC error "Access forbidden", not an isError result; SDK behaviour). Every tool carries `[Authorize]` on its `McpToolDefinition` class (bare = the DefaultPolicy, the REST Signals group's policy) or names an existing workforce policy. `McpToolCatalog` refuses (and, since fix round 1, the app refuses to start: the catalog is built at startup) on a tool with no `[Authorize]`, `ExternalCollaboration`/`CiamExternal`/`RagApiKey`, a scheme on the attribute, no explicit `ReadOnly`, or no title (`McpToolAuthorization.ValidateTool`). `[AllowAnonymous]` is refused in source, not at runtime: the task-167 anonymity guard bans the identifier anywhere in BFF source, so the catalog cannot name it either. The SDK builds tool metadata from the static method's declaring class plus the method, so a lambda (closure class) loses the class attribute and is refused; tools use a static method group (020's shape already said so).
- **MCP route credit (B-8) instead of a waiver.** A `MapMcp` route has no handler and takes no record id, so no existing credit (per-resource form, HandlerDecision, ProvenByTest: real-app factory plus a sweep finding) fits and a Permanent basis would misdescribe it. New ledgers in `tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.Mcp.cs`: `McpRoutes` (route, area, reason citing A10) and `McpTools` (class, policy, caller seam, reason; empty until 022–024). Rule A counts an MCP route as declared only while: it is a `MapMcp` registration in `McpRoutes`, not anonymous, carries `RequireAuthorization()` with no named policy (so never `ExternalCollaboration`) and `RequireMcpConnectorToken`, has no waiver, and the tool rule is clean. Tool rule (source): every `[McpArea]` class is in `McpTools`; exactly one class-level `[Authorize]` with the ledger's policy, no scheme, no forbidden policy, no `[AllowAnonymous]`; explicit `ReadOnly = true|false` and `Title =`; no type declared under `Services/Ai/**` outside `PublicContracts` (ADR-013); names its seam; no `[McpServerTool]` or `WithTools*` anywhere in the BFF. `RequireMcpConnectorToken` is a `NotAuthorizationForm` (a token rule; never a per-resource credit). The 020 interim Pending waiver and `"021"` in `PendingOwners` are gone. Census stays 153 (dated note added). This also closes 020's K1: a tool can no longer land without its ledger entry and policy.
- **Seeding proof.** `McpRouteCredit_SeedingProof_OnTheRealSource` reads the real `McpEndpoints.cs`, scans it as is (credit holds), then with `.RequireMcpConnectorToken()` removed and with `.RequireAuthorization()` removed: each fails the credit with its own reason. Seeded live once as well (2026-11-12): with `.RequireMcpConnectorToken()` deleted from the real `McpEndpoints.cs`, both `EveryRouteDeclaresHowItIsAuthorized` (Rule A names `POST /mcp/legal-operations`) and `EveryMcpRouteAndToolIsDeclared` went red; restored. The fixture controls cover each other cause (not listed, named policy, waiver beside the entry, tool violations, reason without A10) and each tool-rule cause, with must-not-fire controls for `[Authorize]`, a named workforce policy and a `PublicContracts` facade.
- **Deviation: "UserContextRequired" for a token with no systemuser.** Through the real `DecisionCapability`, a valid token whose caller has no Dataverse user surfaces as `sdap.access.deny.caller_unresolved` (`SignalCoreRecordAccess`: the Signal read is denied, WhoAmI is denied too, so `CallerUnresolved`; D-29), the same code the REST plan route returns. `UserContextRequired` itself is only the "no HttpContext / not signed in" case, which cannot reach a tool behind the A10 filter. The test asserts the REST route's code; FR-02's wording names the older code.
- **🔔 Escalation (POML trigger fired, not worked around): the RFC 9728 challenge.** FR-02 says the 401 challenge "points to the protected-resource metadata". That needs an anonymous `/.well-known/oauth-protected-resource` route, which FR-02's own uac-r2 condition forbids ("no anonymous route other than /healthz and /ping") and which is a POML escalation trigger. 021 keeps the plain `Bearer` challenge (`invalid_token` on A10 refusals), which meets the POML criterion. Options for the owner and uac-r2: (a) amend FR-02 to a plain challenge, since T0 and T5 show the federated connector works without discovery (recommended); (b) an owner-approved anonymous metadata route as an `AnonymousByDesign` exception; (c) host the metadata off the BFF.
- **Test scope (one line each beyond the stated contract).** `ValidA10Token` runs for both audience forms because the app is v2 and the default scheme accepts both; the A10 theory adds Copilot-audience, no-scope and app tokens because those are what the default scheme accepts and A10 refuses (each with a control that the plain workforce route accepts the same token); `A10DenyReason` fail-closed cases pin the misconfiguration branch; the `ValidateTool` cases pin the startup refusal; the admin-policy probe proves B-7 policies are enforced, not only declared.
- **Fixture change, behaviour unchanged.** The 020 contract host (`McpTestHost`) now mints realistic A10 tokens (Spaarke-tenant v2 issuer, BFF GUID audience) and sets `AzureAd:TenantId`/`ClientId`; its probe tools carry `[Authorize]`, `probe_other_area` uses a static method, and it registers a deny-all `SystemAdmin` policy because the A10 suite's admin probe is in the same assembly. No 020 assertion changed (AP-9 not triggered).
- **Known limits (K-class).** K2: the tool rule reads TEXT — a seam named but never called passes; the runtime A10 suite proves behaviour. K2: `ValidateTool` accepts `[Authorize]` on the static method at runtime, the source guard requires it on the class (stricter; documented). K3: a refused `tools/call` for a policy failure is a JSON-RPC error, not an isError result (SDK 2.3.1 behaviour); tasks 022–024 use the default policy, so callers who passed A10 are not refused there.
- **Fix round 1 (two adversarial reviews + uac-r2; the route gate held in every case; these were test gaps and guard holes).**
  - F4 runtime policy vs class: `ValidateTool` now requires the `IAuthorizeData` the SDK enforces (`tool.Metadata`: the handler's declaring class + method, or `McpServerToolCreateOptions.Metadata`) to equal the tool class's own `[Authorize]` (Policy, Roles, AuthenticationSchemes, as a multiset) and refuses anonymity metadata (matched by interface full name: the anonymity guard bans the identifier in BFF source). The ArchTest refuses `Metadata =` in a tool body and a handler that is not an unqualified method of the tool class (`X.Method`, a lambda). Reproduced case (tool class SystemAdmin, handler from a bare-`[Authorize]` helper) now stops startup. This retires the earlier K2 "`ValidateTool` accepts `[Authorize]` on the static method": a method-level `[Authorize]` now makes the enforced set differ from the class's and is refused.
  - F3 attribute spelling / alias / split partial: the source rule matches `McpArea` and `McpAreaAttribute`; a `partial` tool class is refused; a reflection cross-check over the compiled BFF assembly requires the `McpAreaAttribute` types to equal the text-found set and `McpTools`, each with exactly one `[Authorize]` (ledger policy, allow-listed, no scheme or roles), no anonymity attribute, and no AI-internal (`Sprk.Bff.Api.Services.Ai` outside `PublicContracts`) method/ctor parameter, field or property type, nested types included (ADR-013).
  - F3 non-literal policy: `Policy = X` / a positional argument resolves a literal or an `AuthPolicies` constant (Rule A's `ResolvePolicyName`); anything else, and `Roles`, is reported as unreadable instead of reading as the default policy.
  - F4 allow-list: `McpToolAuthorization.AllowedToolPolicies` = {`""`, `"SystemAdmin"`} replaces the deny-list; the ArchTest reads it from production (no copy). `McpToolCatalog` also refuses a named policy that is not registered, via `IOptions<AuthorizationOptions>.Value.GetPolicy(name)`. Deviation from the review's wording (`IAuthorizationPolicyProvider.GetPolicyAsync`): the sign-in guard (`NothingButAnAuthenticatedUserSatisfiesSignIn`) bans naming the provider in BFF source, and because the BFF never replaces the default provider, the options lookup is what that provider does (ADR §6.5 path C: comply). Named schemes stay refused.
  - K3→fixed "refuses to start": `MapMcpEndpoints` resolves `McpToolCatalog` at startup. With `Mcp:Enabled=true` a bad tool stops startup (test: a host serving the helper-class tool throws from `MapMcpEndpoints`); switched off, the null catalog validates nothing (test: same tool, host starts, route answers 503). The module now takes a type list (`AddMcpModule(config, IEnumerable<Type>)`) so test hosts can leave the deliberate startup-refusal tools (`tests/integration/auth/Mcp/McpStartupRefusalTools.cs`, namespace `...Auth.Mcp.StartupRefusals`) out of their scan set; production passes the BFF assembly's types, enumerated only when the real catalog is built.
  - K2→fixed bypass guard: also refuses `.WithPrompts*`, `.WithResources*`, `.With*Handler`, `[McpServerPrompt]`, `[McpServerResource]`, `[McpServer*Type]`, `McpServerHandlers`, `Handlers.XHandler =`, the list/call/read handler properties, and prompt/resource collections. `Handlers.` alone was too broad (namespace references such as `Services.Ai.Handlers.X` in ~30 BFF files). Must-not-fire control: the real `McpModule.cs`, `McpToolCatalog.cs`, `McpEndpoints.cs`, `McpToolAuthorization.cs`.
  - K1→fixed: `EveryMcpRouteAndToolIsDeclared` names any live `.MapMcp(` registration missing from `McpRoutes`, so none can be credited by a waiver.
  - F2 token checks exercised: the route theory adds a v1-issuer Spaarke token (`iss` `https://sts.windows.net/{tid}/`, `ver` 1.0, aud BFF; the workforce route accepts it) → `IssuerNotExactV2`, and an app-only token without `idtyp` (roles, no `scp`) → `ScopeMissing` (uac-r2). `A10DenyReason` rows in `McpAuthTests.cs`: CIAM-shaped and A9 principals → `TenantNotSpaarke`; Spaarke `tid` with a foreign v2 or a v1 `iss` → `IssuerNotExactV2`; `oid` missing / non-GUID → `ObjectIdMissing`; a WorkforceHome identity → `ForeignScheme`. Deleting the tid, the iss or the oid check each turns a row red.
  - uac-r2 every MapMcp method: GET, DELETE and HEAD to `/mcp/legal-operations`, with the Copilot-audience token and with a valid A10 token, answer **405** (SDK 2.3.1 stateless maps POST only); never 200 or an event stream, no tool runs.
  - F3 CIAM half of the scheme check removed: the Ciam JwtBearer scheme sets no `AuthenticationType`, so only the WorkforceHome comparison stays; CIAM refusal rests on `tid`/`iss` (auth owner confirmed nothing relied on it). `AuthorizationModule.cs`, shared schemes and policies, the 401 challenge shape and `caller_unresolved` are unchanged.
- **Known limits accepted by uac-r2 (fix round 1).** A10 does not pin `azp`/`appid` (any client of the Spaarke tenant holding a `user_impersonation` token for the BFF passes). The dev BFF has two app ids and only `AzureAd:ClientId` is accepted as the audience: a token for the other one is refused (fails closed). The SDK's per-tool filter judges every tool's policy against the caller the A10 filter admitted (`HttpContext.User`); it does not re-run a policy's own authentication schemes, which is one reason a policy that names another scheme cannot be allow-listed.

## 2026-11-14 — Task 022: spaarke_show_decisions and the paging tool

- **Final paging tool name: `spaarke_list_decision_page`** (naming note §1, `spaarke_{verb}_{object}`; the 2026-11-06 working name kept). App-only (`_meta.ui.visibility ["app"]`), read-only, input `cursor` only; returns the capability's page (full slim rows, privileged included) for the widget.
- **`spaarke_show_decisions`** (model + app, read-only, `_meta.ui.resourceUri ui://spaarke/decisions.html`): input one optional closed `category` (`all`, `invoiceDecisions`, `askOutsideCounsel`, `approveOrRebudget`, `chaseReply`, `other`; `additionalProperties: false`, enforced by the handler too). Counts are over the WHOLE lane (`ListDecideAsync`) through `DecideLaneCategories`, parity-tested against `laneCountFilters.ts` on one shared corpus (`tests/fixtures/decide-lane-category-parity/`); page 1 comes from `ListDecidePageAsync`. Two lane reads per call (K2; folding the partition into the page result is a capability change, left as a follow-up).
- **`category` is a lens** on the text's top items and the echoed `category`; page 1's rows are not filtered, so the widget's cursor chain stays the lane's. `nextCursor` of `spaarke_show_decisions` equals the paging tool's page-1 cursor.
- **FR-04:** privileged rows of page 1 are removed from `structuredContent` (and a core record that only privileged rows sit in is not named); the text and `structuredContent.privileged` carry only "N privileged items — open to review". N is page 1's count (privilege is derived per page, 018) — owner question.
- **Links:** from `Dataverse:EnvironmentUrl` only (https, no user info, else no links): non-billing items → the Console root (`sprk_spaarkeai` has no per-item launch parameter — owner question); billing items → Invoice Review with `openInvoiceReview.ts`'s `data` rules.
- **Errors:** read failures via `DecisionResultMapper.ToToolError` (`too_many_signals` and `core_pair_read_failed` → `ontology.signal.worklist_unavailable`, the REST route's code, internal reason hidden); bad or extra arguments → `ontology.decision.invalid_parameter` with the valid values; malformed cursor → `ontology.worklist.cursor_invalid`.
- **Telemetry (NFR-05):** one Information line per call from the tool's own logger: tool name, elapsed ms, row count, outcome (`ok`, a reasonCode, or `exception`), correlation id (`HttpContext.TraceIdentifier`); never an argument, cursor or record text.
- **Guard false positive (not fixed here):** the MCP tool rule's AI-internal-type text scan reports the C# `is` keyword as an AI-internal type; 022's tool classes use `==`/`!=` null checks instead. The main session owns the scanner fix.

## 2026-11-14 — Task 031: the Decide lane in the widget

- **Standalone mount works; no `WorklistWidget` single-lane prop.** `WorklistLanePanel` (deep import) + `buildLaneView` + `createWorklistService` mount outside `WorklistWidget`. The only shared-lib change is one optional seam, `renderItem?: (item) => ReactNode`, on `WorklistLanePanel` and `MatterCard` (default: every item is the standard `IssueLine`, so the Console, AI.Widgets and DailyBriefing mounts are unchanged). The widget uses it to replace a billing item's line with a "Finding" link-out row.
- **The lane is read to the end before it is shown.** `GET /api/v1/signals/worklist?set=lanes` is answered by following `spaarke_list_decision_page`'s cursor chain (`lane/decideLaneFetch.ts`), then building the route's body, so the REAL `createWorklistService` parses it and the cards' counts describe the whole lane (Console-equal), never page 1's. No paging seam in `WorklistLanePanel` was needed. A failure on any page fails the whole read (no partial counts); a repeated cursor or more than 100 pages is a 502, not a loop.
- **Page 1 comes from the paging tool, not from `spaarke_show_decisions`.** The show tool's rows are reduced for the model (privileged items only counted, FR-04); the widget needs the whole lane. The show tool's `structuredContent` (delivered by the host) supplies only `consoleBaseUrl`, for billing links.
- **Start review is the lane's own walker.** It walks the non-billing items of the current view (whole lane, every page) with an "n of N" label and Previous / Next / Stop, raising `onOpenWizard({ signalId, core, visibleList, position, total })` per step. Opening a row raises the same event; billing items are never in `visibleList`. Task 032 either keeps the walker as the stepper that opens one wizard per step, or hands `visibleList` to `DecisionWizard`'s own browse from `onOpenWizard`.
- **"Done today" is not shown.** No v1 tool returns the items closed today (the Console reads that `closedToday` set from the worklist route). `DecideLane` has an optional `doneToday` prop that drives the All card's "n of m done today" line; nothing passes it yet. Owner question.
- **A core record's type is not on the slim page**, so the lane's group headings carry the name and number but no type word (the placeholder `recordType` is `core`). Owner question.
- **Test setup:** `jest.setup.cjs` gains a `ResizeObserver` stand-in (jsdom lacks it; Fluent `MessageBar` needs it), the same stand-in the shared lib's setup has.

## 2026-11-14 — Task 032: the Decision wizard in the widget

- **Display chain (O-5), read as: fullscreen granted -> dialog; refused or not offered -> master-detail; too narrow or failed -> `openLink`.** The acceptance line says "fullscreen refused -> master-detail; unavailable -> openLink". The widget asks the host for fullscreen as the wizard opens (an inline frame is about 640 px tall, too short for a dialog), and the shared modal shell (ADR-050) is shown in the frame when it is granted. The design's "master-detail in fullscreen" is taken as the layout (the lane stays visible beside the embedded wizard), not a second use of fullscreen. The last place calls `openLink` to the Console at once and keeps a banner with the link, because the host may not open it. Owner to confirm the reading (a one-line reorder in `WizardDialog` if not).
- **Three optional seams on the shared wizard, all off by default** (the Console posts and renders what it did): `collectBecause` (FR-15: an optional "Because" box on Confirm; `review.because` only when non-empty), `signalId` on the lookup request (the widget's tool is scoped by the Work Item, not the core record), `embedded` (the wizard in the page, no dialog). The BFF's `DecisionReview.Because` already exists and is stored in the fact snapshot.
- **The item's row comes from the plan tool, the core and siblings from the lane snapshot.** The paging tool's rows are slim (no sentence, no evidence). One plan-tool call per open of an item serves the loader, the plan read and the suppression read (the tool does a whole-lane read and writes the plan-read stamp); opening again calls again. The loader fails closed (not in the lane, `row` null, `rowError`, another Signal's row).
- **No empty-query browse in the type-ahead.** An empty or one-character query never calls the tool (the lookup budget of 60 a minute is shared with the commit); the Console's "show the candidates" on an empty field is not offered. Debounce 300 ms in the widget, plus the shared field's own 300 ms.
- **One decision at a time** is enforced in the lane (`canOpenWizard`) as well as in the dialog: a refused row click or review step leaves the lane's "n of N" where it was.
- **Lane reads in place after a record** (`reloadToken`): no loading state; filter, notice and a review under way are kept (the review is pruned to what is still in the lane); a new service is a new read and resets the filter.
- **Bundle 1.53 MB** (aim 1 MB, ceiling 3 MB): the wizard stack added about 0.73 MB, of which lexical + the email composer (the inquiry action's editor) are about 254 KB. Composition in `task-032-notes.md`.
- **ui-tests (basic-host) not run**: no local MCP Apps basic-host exists here; behaviour is covered through the real wizard in jest, live acceptance stays with 042.

## 2026-11-14 — Task 010 review fix: Stateless is the caller-path guard; PerSessionExecutionContext is inert

- **Finding (two adversarial reviews of 010).** In SDK 2.3.1, `HttpServerTransportOptions.PerSessionExecutionContext` is read only in the stateful branch (SDK source `StreamableHttpHandler.cs:551` and `:629`, its only two reads, both on the stateful path; the NuGet package ships no source, so this was read from the 2.3.1 tag). On `/mcp/*` (Stateless) flipping it changes nothing: test 1 passes with it on (the 010 seeding proof, mutation A). The wording "task 010 pins both … `PerSessionExecutionContext=false`" in the project `CLAUDE.md` §2, in `McpModule.cs` and in test 5's `because` implied that the flag protects `IHttpContextAccessor`. It does not.
- **Decision.** The guard is **Stateless**: each request carries its own short-lived server context, so a tool runs on its request's execution context. Test 5 pins `Stateless` as the guard, and test 1 now also runs two callers in flight at once, so a context shared between requests would be seen. The flag stays pinned `false` only so that a future switch to a stateful transport (`Stateful`, `StatefulForInitializeClients`) cannot silently put tools on the session's execution context, where the SDK documents `IHttpContextAccessor` as unsupported. Wording corrected in the project `CLAUDE.md` §2, the `McpModule.cs` remarks (comment only) and test 5's `because`.
- **Scope of the pin.** Task 010's host is composed from the production `AddMcpModule` and `MapMcpEndpoints`, not the BFF `Program`; only test 5's second and third cases build the BFF host.

## 2026-11-14 — Task 025 fix round: `spaarke_get_decision_plan` result is bounded (FR-05, FR-11)

- **Finding (Fable review F2).** The tool returned the item's worklist row unbounded: `evidenceRefs` (about 350 result bytes per line) and the rule `sentence` had no cap, so about 100 evidence lines took the result past 64 KiB and the host dropped it. FR-05 and FR-11 are MUSTs.
- **Decision.** Bound the MCP result only, in the tool's own support class (`PlanAndLookupToolSupport.BoundRow`); `Services/Signals`, `SignalReadService` and the REST routes are untouched, so REST responses stay byte-for-byte as before (FR-09). Caps: evidence kept in stored order up to **100 lines and 20,000 bytes** (the escaped string as it appears in the result, whichever comes first); each evidence string member clipped to 400 JSON bytes, at most 16 members per line, nested values over 400 bytes dropped; row text clipped with `WorklistItemSummary.Clip` (title/subject 240, rule short name 120, sentence 4,000, status/workType/pastDueWording/dueDate 80). A row inside every bound is returned unchanged, so the REST-parity test still compares equal. `structuredContent` gains always-present `evidenceTotal` and `evidenceTruncated`; the `content` text mentions the omission only when it happened.
- **Why these numbers.** The result is the plan (28.7 KB at the catalog's maximum, measured) plus the row. At the caps the row is at most about 24 KB, so the worst case measured is 47,432 bytes (1,000 lines of 1,500-character quote-and-accent members, 400-character escape-heavy row text), 18 KB under the limit. Typical lines (240 bytes) stop at about 55 lines by the byte budget. `notes/nfr-measurements.md` has the table and the seeded-fault results.
- **Not bounded.** The plan's own option lists (resolved from live metadata: picklists, active currencies) are not capped by this change; the closed catalog bounds the actions.
- **Widget (for task 032).** The wizard (`worklistWizardItem.ts` `parseEvidenceRefs`, `FoundStep.tsx`) shows whatever lines come back and does not read `evidenceTotal`/`evidenceTruncated`, so a truncated item silently shows its first lines. 032 should read the two members and show "first N of M". The closed-item fact snapshot is built from the same list and is local only (not sent to the commit).
- **Latency measurement moved out of xUnit.** `McpToolMeasurementTests` (build-class on a KEEP path, no real assertions) is deleted; `Mcp.Conformance.Host` has a `--measure` mode (`MeasureMode.cs`) that fails on `isError`, a throw or a result of 64 KiB or more, and prints p50/p95/max and the largest result. The test assembly grants `InternalsVisibleTo Mcp.Conformance.Host` (a test csproj, nothing in `src/`) so the host reuses the size tests' doubles.
- **Conformance hygiene.** `run-conformance.sh` writes results and `host.log` to a temp directory by default (`$RUNNER_TEMP` when set), `conformance-results/` is in the root `.gitignore` as a backstop, and the host's test-token injector now applies to `/mcp` paths only. The baseline is 41 entries (38 failures and 3 warnings), not 38.

## 2026-11-14 — Task 032 fix round (adversarial review): deviations for owner sign-off

Everything below is in the widget unless it says "shared". Every shared change is an optional seam, off by default, so the Console behaves as it did, except the changes marked **bug fix**.

- **"Open in Spaarke" is offered for evidence lines, not for the matter in the heading. Owner to accept, or to ask for a BFF change.** An evidence line's `ref` is `{table}:{guid}` (`SignalEvaluator`), so the line carries its own table and id and the widget opens `main.aspx?etn={table}&id={guid}&pagetype=entityrecord` through the host (`openLink`; no Xrm). The matter in the heading is NOT a link: the paging tool's `cores` carry a name and a number but no table, and the lane's core type is the placeholder `core` (`decideLaneFetch.ts` `CORE_RECORD_TYPE`, never a logical name). A type is not invented, so the item loader blanks it and the subject stays plain text. To link the matter the BFF would have to return the core's table on the page (a `src/server` change, outside this fix round).
- **A record opens through the host, not in a modal above the wizard.** The Console opens the subject with `openRecordModal` (D-182), which needs Xrm. In a Copilot frame `openLink` hands the URL to the host, which decides where it opens; the wizard keeps its step and values either way. With no usable Console address (`consoleBaseUrl` absent or not https) the wizard is given no way to open a record, so no line shows a link that cannot work.
- **A host that declines `openLink` is logged, not shown.** `openRecord` rejects with "The host did not open the record" and the shared step logs a `console.warn`, exactly as a failed `openRecord` in the Console. The wizard stays where it is. The only visible fallback link is the last display fallback (the Console banner). Owner may want a visible message.
- **"Showing N of M evidence lines" (the task 025 hand-off, now done).** `spaarke_get_decision_plan` bounds a row (at most 100 lines and 20,000 bytes of evidence) and says so (`evidenceTotal`, `evidenceTruncated`). The loader maps them to the shared optional `DecisionWizardItem.evidenceTruncation`; What was found says "Showing N of M evidence lines." with "Open in Spaarke" to the Console page (the Console has no per-item link). A bounded row with no count says "Showing the first N evidence lines; more are not shown."; one that brought none says the evidence "is too large to show here" and never "No evidence was recorded". A closed item's stored snapshot is not bounded and carries no note.
- **Confirm cannot record until it has been showing about 500 ms (NFR-06), in the widget AND the Console. Bug fix.** A double click on Next at the last action step ran Next twice: the second click landed on Confirm's Record button, which sits where Next was, and recorded a decision the user had not seen. The same defect was reachable in the Console (the same shared step), so the guard is wired into both mounts (`CONFIRM_GUARD_MS`, the optional `confirmGuardMs` prop; the Console's `ThreePaneShell` passes it). Focus moves onto Confirm when it appears, so a held Enter repeats on nothing. It is opt-in per host because the existing shared tests click Record the instant Confirm appears. Owner to confirm 500 ms (the double-click interval plus margin): a faster user waits for a disabled button for at most that long.
- **Superseded and failed lookups (shared `LookupField`). Bug fix.** An answer that arrives after a newer search no longer wipes the newer results (only the newest search's answer is applied). A failed search ("Search could not be completed. Try again.") and a one-letter query ("Type at least 2 letters") are no longer shown as "No results found"; both are optional host seams (`searchErrorText`, `minSearchLength` with `shortQueryHint`), off for the Console.
- **Escape closes the decision (optional `closeOnEscape`; on in the widget, off in the Console).** It goes through the same discard check as Close, writes nothing, and a control with its own open list keeps its Escape. In the Console the shell's explicit dismissal is unchanged.
- **Narrow frames (under 790 px): the decision comes before the lane.** Stacked below the whole lane the wizard opened off screen with no focus. It now sits above the lane, takes the focus and is scrolled into view; the focus returns to the row it was opened from when it closes (the dialog too). 790 px is the lane's 320 px plus the decision's 420 px plus the gap (`SIDE_BY_SIDE_MIN_WIDTH`); at or above it the lane stays first with the decision beside it.
- **Closing always reads the lane again in place** (the `reloadToken` a recorded decision already used), so a decision closed without recording shows the lane as it is now. An item found gone says "This item is no longer on your list. Close this decision to see the list as it is now." (it used to ask the user to "read the list again", which no control offers); the notice beside the lane says the list has been read again.
- **Closing restores the display mode from before** (`hostContext.displayMode` when the wizard asked for fullscreen), not always inline: a frame that was picture-in-picture goes back to it, one that was already fullscreen is left alone, and a host that does not report its mode gets inline as before.
- **The wizard host survives React.StrictMode. Bug fix (shared `DecisionWizardHost`).** In the dev build the effect cleanup unregistered the opener and settled the open launch as closed, so the wizard never opened. The cleanup now settles only if the host is still unmounted after a microtask. Production builds do not double-run effects, so this was a dev and test defect.
- **Refusal codes.** The tests now use the server's own `ontology.decision.actions_do_not_match_plan` and `ontology.decision.core_changed`; `plan_stale` never existed. No behaviour change.
- **Known and accepted (dev only).** Under StrictMode the widget's item loader runs twice, so the plan tool is called twice for one open (the bridge's pending-answer map is per open). It is not de-duplicated: sharing one answer between the two runs risks a stale plan-read stamp, and production builds do not double-run effects.
- **jest and build without the shared lib's `node_modules` (coordinator item).** The widget jest config maps `lexical` and `@lexical/*` to the widget's own `node_modules`, and `@lexical/link` and `@lexical/utils` are declared in its `package.json` (they are reachable through the shared RichTextEditor). Verified with the shared lib's `node_modules` moved out of the tree: widget `npx jest` 18 suites loaded, 345 pass; `npm run build` passes (1,613,642 bytes).

## 2026-11-15 — Plan result bound: the unfinished review counts (merge review F2)

- **Finding.** The 2026-11-14 bound covered the row only. `plan.unfinished` (task 191: the caller's unfinished review, with the posted inquiry body, which has no length cap) is part of the plan member of `spaarke_get_decision_plan`, and non-ASCII text escapes to six bytes a character. Measured: 200 items, a budget plan and 12,000 Cyrillic characters gave 83,178 bytes, past the 64 KiB limit (FR-05, FR-11, NFR-02).
- **Rule (MCP tool only; REST unchanged, FR-09).** The result is budgeted as a whole. The tool measures the serialized plan (the unfinished review included, same JSON options as the result) and gives the row's evidence what is left: `evidence budget = min(20,000, 65,536 - 12,000 - plan bytes)`; 12,000 is the reserve for the row at its text caps (about 7.5 KB), the suppression, the summary line and the result's own members. A plan without an unfinished review (at most about 28.7 KB) leaves more than 20,000, so nothing changes for it.
- **The unfinished review is never cut.** The resume posts it back exactly as stored, so it is returned intact or not at all. When the plan alone leaves no room (budget below zero), there is no partial plan: the tool returns an `isError` result with the fixed reason code `mcp.plan_too_large` (status 413; MCP's own vocabulary, like `mcp.disabled`, not the decision slice's) and a fixed message that tells the user to open the item in Spaarke and finish it there. No text from the review or the item is in it (ADR-015). The worklist read is skipped.
- **Known limit.** The capability has already written the plan-read stamp when the tool refuses; the person never saw the plan in Copilot, and the stamp only records that a plan was read, so a later commit still needs everything else it needs. Not changed (the stamp is the capability's, and `DecisionCommitService` is out of scope).
- **Tests.** `PlanAndLookupToolTests`: a 40 KB ASCII and a 7,000-character Cyrillic review stay under 65,536 bytes, return the review byte for byte and give up evidence lines for it; a 12,000-character Cyrillic review returns the fixed error with no plan, no row and no review text.

## 2026-11-15 — Merge review F1: one `review_unfinished` message for both holders

- `ontology.decision.review_unfinished` is returned both when the caller holds the unfinished review and when another person does (REST names the holder in `detail`). The MCP message was "Read the item's decision plan and finish that review from it", which is shown to the person as is and is wrong for the second case. It is now one fixed text that is true in both: "Another review of this item is unfinished; nothing was done. If you started this decision, close this and open the item again to finish it; otherwise ask the person who started it to finish it first." The REST body is unchanged.

## 2026-11-15 — `spaarke_complete_decision` is not idempotent (ontology review F4)

- **Decision.** `idempotentHint` is `false` and the description says never to repeat a call. Design §7.1's "Idempotent on `reviewId`" holds for the review id's first outcome, but since ontology task 191 a retry with `sendChoice: "send-again"` whose send fails with an unknown outcome is accepted again and sends again (`DecisionCommitService` resume path). A host that auto-retries idempotent-annotated tools after a dropped response would send an inquiry email without the person asking.
- **Pinned by.** `CompleteDecisionToolTests.CompleteTool_IsListedAppOnly_NotReadOnly_NotIdempotent_…` and `CompleteDecisionToolWireTests.ToolsList_ShowsTheCompleteTool_AppOnly_NotReadOnly_NotIdempotent` (both fail with the hint set back to true).
- **Source.** ontology-r1 review of PR #2587, 2026-11-15.

## 2026-11-15 — PR #2587 merges after ontology's #2580 and #2579 (ontology review N1)

- The branch carries ontology task 174 (`DecisionCommitService.cs`, `EarlierInvoiceReadability.cs`, from #2580 head `9423f37004`) and task 175's client change (`decisionDisplay.ts`). Those PRs are held until ebilling's Invoice Review (task 112) is on dev. PR #2587 must not merge to master before both land; ontology tells mcp-r1 when they do. Same rule as the 2026-11-06 ontology condition 3, stated in the PR body.

## 2026-11-23 — Task 040 is a skills-only package; one tenant registration of the server (option (a))

- **Decision (owner, 2026-11-23).** The BFF MCP server is registered ONCE per tenant: the federated connector "Spaarke MCP" (task 002). The `spaarke` plugin package carries the `spaarke-decisions` skill only and has **no `agentConnectors` entry** for `/mcp/legal-operations`. This supersedes the 040 POML's original "manifest with agentConnectors" scope.
- **Why.** Phase 0 T2 (2026-11-23): with the package connector and "Spaarke MCP" both active for the same URL, Copilot saw two copies of each tool and one prompt ran `spike_echo` on both. T2/T13 also showed that in Chat a package connector fails before reaching the BFF, while "Spaarke MCP" works in Chat and Cowork.
- **Open, decided by T10 (run in 040 on the real skill once 041 has deployed the real tools).** Can a packaged skill call a tool from a connector registered outside the package? If not, the fallback still keeps one registration: one "core" package carries the single connector (and "Spaarke MCP" is retired), and every other package carries skills only. That needs the owner's go.
- **Coordination.** The tenant inventory and registration rules (R1 one registration per MCP URL; R2 packages carry skills, provisional until T10) are owned by copilot-platform-coordination (Issue #3006). 040's inventory row goes to it before any upload.

## 2026-11-24 — Widget review opens inline over the lane, not in the host side pane (owner, live test)

- **Decision (owner, 2026-11-24, after the first live run in Copilot).** **Start review** (or opening a row) opens the decision wizard as the in-frame dialog **inline in the conversation**, over the Decide lane cards, with ‹ › to browse the Work Items. **X / Cancel / Escape** closes it back to the lane cards. The widget no longer asks the host for `fullscreen`: in Copilot that opens a right-hand side pane, which the owner finds worse.
- **Answers** the open Wave 8 question "032 (1) display chain". It supersedes design §9.4 / O-5 step 1 ("ask for fullscreen as it opens"). The fallbacks stay: if the dialog fails to render → master-detail → the Console link.
- **Evidence.** Live run 2026-11-24 ~00:30Z, Copilot Chat (Work IQ): the widget rendered the lane (192 items). Start review opened the host side pane with the dialog over a dimmed lane. Closing the side pane returned the frame inline, with the dialog shown in the conversation, which is the wanted behaviour.
- **Delivery.** A separate PR from master (widget files only; the shared DecisionWizard is unchanged), then the next dev deploy through uac-r2 with the owner's go for the exact SHA.

## 2026-11-24 — NFR-01 is measured from live server timings, not 50 calls by hand (owner, task 042)

- **Decision (owner, 2026-11-24).** Task 042 measures NFR-01 from the BFF's own per-call duration (the `MCP tool … completed: … N ms` trace each tool writes) over all live Copilot traffic in the 042 run, and reports p50, p95, max and n per tool. Calls are not scripted, and App Insights sampling is left as it is.
- **Why.** The POML's "50 calls each" cannot be made by hand in Copilot, above all for lookup and complete. A scripted caller would need the test user's sign-in, which the agent never enters. Stopping sampling would be a dev setting change that needs a go through uac-r2.
- **Known limit.** Sampling keeps about a third of the traces, so n per tool is smaller than the number of calls made, and lookup and complete may stay well below 50. The results note states n for each p95.
- **Already seen (owner's own runs since 00:22Z).** Show p95 6.5 s (n=8) and plan p95 4.7 s (n=9) are over the 3 s target. Per the POML, the miss is recorded and escalated to the owner at the end of the run; no tool behaviour changes in 042.

## 042: FR-04 privileged spot-check not testable on dev (2026-11-25)

- **Decision (owner, 2026-11-25: "Not testable now").** Task 042's live FR-04 spot-check (no privileged marker in model text) is recorded as not testable on dev. No privileged item is created for it.
- **Why.** Dev has no privileged Decide item: the "No active budget" rule raised items only on business-unit-owned matters, and a privileged item comes only from a qualifying Secure matter or a privileged communication. Creating one is a dev Dataverse write.
- **Coverage instead.** The automated tests cover FR-04: task 018's derivation (`WorkItemPrivilege`, fail closed) and task 022's marker-string negative test with a seeding proof (`DecideLanePagingTests`, `ShowDecisionsToolTests`).
- **Reopen when.** A privileged Decide item exists on dev or another test environment; then run the spot-check and record it here.

## 2026-11-25 — Owner: the Assign Task email and the "What was found" heading

**1. The email (ISS-010).** Owner: "If the email is not sent the user needs to know no matter the surface; if send after save then still must surface an error message."
- Consequence for ISS-010: the send stays in the request, so a failed send still returns `assignee_email_not_sent` in the commit response on every surface. Only the work after a successful send (sent-items read, `.eml` archive to SPE, the analysis job) may move off the request; `CommunicationService.ArchiveExistingAsync` is the existing idempotent path a job can call.
- Gap the rule exposes (pre-existing): when the in-request send fails and the system-mailbox job is queued, the response carries no warning (`AssignTaskNotifier.cs:462`, `:532` return null), and when that job later gives up nobody tells the assigner (`AssignTaskEmailJobHandler` has no notice). Under the owner's rule the assigner must learn of a final failure, for example by a bell. Scoped with the email part of ISS-010; ontology-r1 and the email/communication owner review.

**2. The heading (042 run 3 feedback).** Owner: "Change should apply to all surfaces; these are shared components and therefore should be the same."
- The Decision wizard's first step drops the title-level "What was found" heading; the finding ("Matter has no active budget") is the top line (`DecisionWizard/steps/FoundStep.tsx:124-127`).
- The row card's first line is the finding; the second line is the record name and number (`Worklist/IssueLine.tsx`, `composeIssueLine.ts`; today the headline is the subject name).
- Both are ontology-owned shared components (`Spaarke.UI.Components`), and the row layout is ontology's binding v4 (HANDOFF §1.2), so ontology-r1 agrees the change and reviews it. It reaches the Console, the Copilot widget and every other host of the components. mcp-r2 is told before the widget tests change.

### ontology-r1's answers (2026-11-25)
- **Email:**
  - Agreed: a bell to the assigner when the system-mailbox job finally gives up, scoped with the ISS-010 email part after A+B. It links to the task or matter, names no internal mailbox, and goes once per decision, not once per retry.
  - The fallback never emails anyone the Q1 gate refused, and the job stays idempotent.
  - Task 043 fixes only the order (D-17). D-199 is the rule that applies: "the outcome records why no email was sent".
  - Optional: an informational "being sent from the shared mailbox" note while the job is pending. A new warning code needs the owner.
- **Heading:** mcp-r1 builds it on a branch from master; ontology reviews. **Hold the build until ontology's go (D-227, confirming with the owner).**
  - Finding for a row: `ruleShortName`, then `title`, then the subject name. Never `sprk_sentence`.
  - A Work Item has no number of its own. The name and number are on the core record in the MatterCard header (`WorklistCoreRecord`), so line 2 is `subjectName`. A per-item number needs a SignalReadService change plus a contract-baseline update; only if the owner asks.
  - Do not change `composeIssueLine().headline`. Its consumers are DecisionItemWizard.tsx:549, ConfirmStep.tsx:375, FoundStep.tsx:233 and templatedDrafts.ts:47 (email text). Change the rendering, or add a field to IssueLineView.
  - Wizard: drop the FoundStep h2. The finding becomes the top line, with the subject and record in the meta line. The stepper label stays.
  - Tests: Worklist, DecisionWizard and `node scripts/quality/client-lint/client-lint.mjs check`.
  - The PR lists the hosts needing their own deploys (LegalWorkspace, external SPA, Copilot widget).
- **mcp-r2:** no collision. r2 task 021 (Phase 1) changes the widget's transport files and build configs only, and requires every spaarke-decisions test to pass unchanged. So tell r2 before the heading branch opens and when it merges; r2 holds 021 until then.

## 2026-11-25 — r2's Phase 1 gate: delegated to mcp-r1 and mcp-r2 (owner)
Owner: "I can't judge. You have to coordinate and determine with mcp-r2 the correct approach and path."
**PROPOSED to mcp-r2: release the gate now, not after 042 closes.** All r1 code is on master. The rest of 042 is owner live testing plus notes.

Terms:
1. Ownership of `Api/Mcp/**`, `McpModule`, `McpToolCatalog`, the MCP ledger, the conformance host, and the widget's transport and build files moves to r2. r1 files an MCP defect found in 042 and agrees the fix with r2 before anyone edits.
2. r1 keeps two pieces of work:
   - ISS-010's BFF files: DecisionCommitService, DecisionActionExecutors, RecordCreationService, CallerWriteAuthorization, CallerRecordAccessProbe, CallerMetadataReadMemo, AssignTaskNotifier and the job handler. No `RecordCreationService.CreateAsync` signature change without telling r2, whose task 031 calls it.
   - The heading change: FoundStep and IssueLine, plus only the widget test lines that wait on the old text.
3. r2's 021 is not held for the heading change. Whichever lands first, the other adapts.
4. Deploys stay separate, each with the owner's per-SHA go.
5. 042 closes on its own timeline.

Status: **AGREED by mcp-r2 (2026-11-25), terms 1-5 as written.** r2 Phase 1 edits none of the ISS-010 files: task 031 only calls `RecordCreationService.CreateAsync`, and task 030 only reads `CallerRecordAccessProbe`. r2 is confirming the release with its starting session (its brief said "Phase 1 waits for 042"). It was sent the owner's words verbatim. **r2 Phase 1 STARTED 2026-11-25** (its D-r1-gate committed, master merged, build 0/0; wave 4 = 020 tool plumbing + ledger split, 021 widget transport). r2 tells us before any PR touching spaarke-decisions opens and when it merges.

## 2026-11-25 — Owner: where a SharePoint filing failure is reported (ISS-010 part E)
Owner: "For SharePoint fail it should be reported where the user can address it - whichever step that is most useful."

**Resolution.** The archive leaves the request and becomes a queued, idempotent job, retried automatically (one Document per communication). On FINAL failure, the job sends the decider a bell that links to the `sprk_communication` record.

**Why there.** That record is where the user can fix it: its form carries the CommunicationActions PCF "Save to SharePoint" action, which posts to `POST /api/communications/{id}/archive` (`CommunicationEndpoints.cs:346`) and calls `CommunicationService.ArchiveExistingAsync`, the idempotent on-demand archive. A warning in the commit response is less useful: the wizard has no retry for the archive, and the warning is gone once the wizard closes.

**What changes**
- This replaces D-216's in-response "sent, but .eml not archived" warning for the budget inquiry, and likewise for the Assign Task email.
- One bell per communication, not one per retry.
- D-217's Messages entry appears after a short lag; the PR says so.

### D-227 follow-ups (2026-11-25)
- The heading change is PR **#3199** (`ux/decision-finding-first`, head `6a0d7cc6e0`). ontology-r1's Opus review is running; auto-merge is off.
- ontology-r1 rules that the widget's DecideLane invoice-review (billing) rows also lead with the finding ("ALL surfaces"). ~~That is mcp-r2's file, so it is raised with r2.~~ Corrected: mcp-r2 says the handover gave r2 only the widget's transport and build files, not its UI, so DecideLane stays with r1. The change is on #3199 (commit `4491eab395`). mcp-r2 was told before it lands; ontology reviews it with #3199.
- Deploys after merge:
  - the Console redeploys from master automatically (deploy-spaarke-ai.yml watches Spaarke.UI.Components);
  - LegalWorkspace needs its own code-page deploy;
  - the BFF-embedded widget needs a BFF deploy (owner per-SHA go).

## 2026-12-01 — Owner: waive the 50-save run and close 042

- **Decision:** "Waive and close 042". 042 closes on the evidence of Runs 3–6 (`live-e2e-results.md` "Close").
- **Why:** driving the sandboxed widget by screenshot takes about 25 browser actions per save, so 50 saves are not practical that way. Small-sample server timings are recorded instead (Run 5), in line with the 2026-11-24 decision to measure NFR-01 from live server timings.
- **Left open:** NFR-01 has no real p95; show and plan were just over 3 s in the small samples. The runbook re-run by a second admin (success criterion 11) was not done and is not covered by this waiver.

## 2026-12-01 — Project close: deviations from the plan (task 090 step 10)

- **Two graduation criteria are not met and the project closes anyway** (owner: "Waive and close 042"; "we do need to test it - but I can't do it now"). NFR-01 has no 50-call live p95; small samples show show and plan just over 3 s. The runbook has not been followed from scratch; it was reviewed (#3508) and the test is DEF-002, #3509. README "Graduation Criteria" leaves both unchecked rather than ticking them.
- **The non-admin rule was waived for the Copilot Chat saves** (Run 5, owner's account). Non-admin access was covered in Runs 2 and 3.
- **Ownership moved mid-project:** since 2026-11-25 mcp-r2 owns the MCP host, tools, ledger, conformance host and widget transport. Its #3259 (merged 2026-12-01) added its tools to `/mcp/legal-operations`, so this project's "exactly five tools" check now lives on as r2's pinned-tool test.
- **090 step 3:** `notes/spikes/` and `notes/drafts/` were kept, because completed POMLs and this file cite them as evidence.
- **Project CLAUDE.md pruned by moving, not deleting:** build-time gates and fixed gotchas went to `notes/handoff-history/2026-12-01-claude-md-pruned.md`.
