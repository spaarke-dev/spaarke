# Task 604: the read-only MCP rules tools

> FR-38. Branch `work/spaarke-rules-engine-r1-t604` (worktree `spaarke-wt-rre-t604`), cut from master e0af18050e. Code commit c7f16ab343. Not pushed.

## What was built

Three model-visible, read-only tools on `/mcp/legal-operations`. None has a widget. All live in `src/server/api/Sprk.Bff.Api/Api/Mcp/LegalOperations/Rules/`:

| Tool | Arguments | Backed by | Decisions, in the REST route's order |
|---|---|---|---|
| `spaarke_compute_deadlines` | `actionId`, `rightId`, `familyId?`, `asOfDate?` | `InteractiveRulesService.PreviewAsync` (408), the same call `POST /api/rules/actions/{id}/preview` makes | Internal caller only. Then Write on `sprk_events(actionId)` as the caller. The right's facts are read as the caller. |
| `spaarke_list_applicable_rules` | same | the same preview, grouped by rule | same |
| `spaarke_explain_deadline` | `taskId` | `ProvenanceService.GetAsync` (419), the same call `GET /api/rules/tasks/{id}/provenance` makes | Internal caller only. Then Read on `sprk_events(taskId)` as the caller. |

`RulesToolSupport.cs` holds what the three share: the closed argument set, the id parsing, the decisions (`AuthorizeAsync`, `PreviewAsCallerAsync`), the refusal mapping, the bounds and the constant caveat.

- **Read-only.** Nothing writes. Tests show this for compute and list: no executor request, no run row, and no table call other than a retrieve. A tool has no commit, close or confirm argument. An invented argument such as `planHash` is refused before anything is read.
- **No second authorization path (uac-r2).** Each decision is the route's own code, reused:
  - `RulesEndpoints.DecideInternalCallerAsync` is the internal-caller filter's decision, extracted in `RulesFieldOutcomesEndpoints.cs`. The filter now calls it through `IsInternalCaller`. It behaves as before and still holds the pinned tokens.
  - `RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync` is the record decision, with the route's operation: `write` for the preview, `read` for provenance.
  - The refusals carry the route's codes and fixed text: uniform 404 `sdap.access.deny.record_unavailable`, 403 `sdap.access.deny.insufficient_rights`, 403 `internal_callers_only`, 403 `system_failure`, 503 `rules.interactive.not_configured`, and 503/500 for provenance.
- **No signal.** A right the caller cannot read gives the same uniform not-found as an Action they cannot read, or one that does not exist; the test compares the bodies byte for byte, without the correlation id. Every compute and list result carries the constant caveat `rules.preview.caller_scoped_facts` with its fixed message, whether the plan has items or not.
- **ISO dates.** `dueDate`, `finalDueDate`, `asOfDate`, `effectiveFrom` and `effectiveTo` are `yyyy-MM-dd`. The text content carries the same strings, for the 605 echo check.
- **Bounds.** Every result stays under 64 KiB:
  - Compute caps its rows at a 40 KiB budget (structured content and text together); the rows it drops are counted in `omitted`.
  - Diagnostics are capped at 40 rows and 12 KiB; `diagnosticCount` gives the full count.
  - List caps at 100 rules and a 40 KiB budget, with an `omitted` count.
  - Explain caps at 20 sources (each quote 800 bytes, each URL 400 bytes) and a 16,000-byte explanation; `sourceCount` gives the full count.
  - A worst-case test (500 intents, 500 diagnostics of 100 facts each, 200 sources) checks all three.
- **Logs** carry ids only: tool, outcome, row count, time and correlation id (`DecisionToolCall.LogAroundAsync`). A provenance fault logs the exception type only.
- **Descriptions** follow "Use for / Not for", are at most 1,024 characters and contain no record content.

## Placement justification (bff-extensions)

- **Placement:** in the BFF, under `Api/Mcp/LegalOperations/Rules/`. The MCP server is hosted in the BFF, and the tools call two existing BFF services as the REST routes do. There is no new service, package, DI registration or background work. Discovery is by attribute (`McpToolCatalog`).
- **AI facade:** no `Services.Ai` type is used. The ArchTest that bans MCP files from `Services/Ai/**` names passes. This is why the internal-caller decision was extracted into `Api/Rules`: the MCP files cannot name `CallerExternality`.

## Component justification (root CLAUDE.md §11)

1. **Existing:** the 408 preview route, the 419 provenance route, the MCP tool catalog and its tool pattern (`GetMatterFinanceTool`, `TaskToolSupport`).
2. **Extension:** these are three tool classes and one support file over the existing services and the existing decisions. The only additions to existing surface are `DecideInternalCallerAsync`/`IsInternalCaller` and two optional ISO date fields on the preview view (below).
3. **Cost of doing nothing:** an agent cannot ask what deadlines an Action produces, which rules apply, or where a Task's date came from (FR-38). Task 605's date echo check has no ISO dates to compare.

## Deviations from the POML

1. **No edit to `McpToolCatalog.cs`.** The catalog finds tools by `[McpArea]` and needs no registration lines. Registration is the per-area ledger partial `tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.Mcp.Rules.cs`, plus one concatenation line in `RouteAuthorizationGuardTests.Mcp.cs`, as every other area does it. So the escalation trigger (a registration conflict) cannot fire.
2. **The REST preview response gained fields.** `InteractiveIntentView` gained `dueDate` and `finalDueDate` (ISO, optional, additive). The preview carried dates only inside the English explanation ("28 Feb 2027"), so there was nothing structured to return. The REST body of `POST .../preview` now carries the two fields too. Existing clients ignore them.
3. **Meaning of `spaarke_list_applicable_rules`.** It lists the rules the Action's evaluation reached: the rules that planned items, and the rules that could not decide, with the reason kinds and missing fact names. It comes from the same preview, so it is exactly as visible as the plan, under the same decisions. The alternative was to list the release's rules for a trigger without a record. That would be a new exposure, because `/api/rules/releases/current` is admin-only, so it needs an owner decision. Question Q1 below.
4. **`InteractiveRulesCallerGuardTests` (408 K2) allow-list.** `RulesToolSupport.PreviewAsCallerAsync` is now an allowed caller of the service. A new guard test pins that the tool path never calls `CommitAsync`, that it calls `AuthorizeAsync` with `"write"`, and that `AuthorizeAsync` calls both `DecideInternalCallerAsync` and `DecideRouteRecordAsync`.
5. **Copilot plugin and skill not changed.** Nothing under `src/solutions/CopilotPlugins/**` was touched and nothing was uploaded. Packaging and the tenant are task 706 and the owner's (copilot-tenant R1–R8).
6. **`current-task.md` not edited** in this task worktree. It is shared project state that the main session owns.

## Tests

- `tests/integration/auth/Mcp/Rules/RulesToolsAuthTests.cs` (28 tests). These are the real internal-caller decision, the real `InteractiveRulesService` over the committed release, the golden facts (`EvaluationRig`) and the real `ProvenanceService` (`ProvenanceWorld`); the probe is a rights table. They cover:
  - the answers: plan, ISO dates, caveat and rule grouping; engine and manual provenance;
  - "nothing is written";
  - every refusal, in order: contact, external, lookup fault, no Read, Read without Write, unreadable right, probe fault, not configured, bad as-of date, no caller, bad arguments;
  - the constant caveat on an empty plan;
  - the worst-case bound.
- `tests/integration/contract/Api/Mcp/Rules/RulesToolsContractTests.cs` (6 tests). On the real Program host, `tools/list` publishes each tool with read-only, idempotent and closed-world annotations, a closed schema and a use-for/not-for description. `tools/call` binds each handler from the production container.
- Pinned lists: `McpHostContractTests` (the tool names) and `McpCallerPathTests` Test5 (the arguments).
- ArchTests: the ledger partial, and the extended 408 K2 caller guard.

### Seeding (must-fire)

| Mutation | What failed |
|---|---|
| `PreviewAsCallerAsync` skips `AuthorizeAsync`, explain skips `AuthorizeAsync`, preview view `DueDate` set to null (one build) | 17 of 28 `RulesToolsAuthTests` (every refusal case, both answer cases and the explain cases), and the new caller-guard test |
| `PreviewAsCallerAsync` also calls `CommitAsync` | the new caller-guard test. The old allow-list test does not tell preview from commit, which is why the new test exists. |
| Before the bounding fix (found by the worst-case test) | the worst-case test: 137,542 bytes against 65,536. The diagnostics and the list's rows were bounded by count, not by bytes. |

All files restored and re-run green.

## Gates

- `dotnet format whitespace . --folder --include <the 14 changed .cs files>`: clean (`--verify-no-changes` exit 0).
- Build: `Sprk.Bff.Api`, `tests/unit/Sprk.Bff.Api.Tests` and `tests/Spaarke.ArchTests` each have 0 warnings and 0 errors.
- New tests: `RulesToolsAuthTests` 28/28 and `RulesToolsContractTests` 6/6. The pinned lists (`McpHostContractTests`, `McpCallerPathTests`) pass.
- Filtered unit tests (`Rules|Mcp|Interactive|FieldOutcome|Closure`): 5004 passed, 5 skipped, 0 failed.
- ArchTests, full suite: 3463 passed, 0 failed.
- Unit tests, full suite (includes the seam, auth, contract and regression folders): 65396 passed, 47 skipped, 1 failed. The failure was `ProvisionProjectIdempotencyTests`, the known load flake; re-run alone it passed (55/55).
- Publish size, measured each side from a fresh worktree at `C:\tmp\pubsize\604\{m,b}` (master e0af18050e against branch c7f16ab343). Command: `dotnet publish -c Release`, zipped with `Compress-Archive -CompressionLevel Optimal`. Both sides have 185 files. Master is 43.239 MB, the branch 43.261 MB: **+0.022 MB**. That is under the +5 MB, 55 MB and 60 MB gates. Both worktrees were removed afterwards with `Remove-WorktreeSafe.ps1`.
- CVE: no `*.csproj` or `*.props` change. `dotnet list package --vulnerable --include-transitive` reports no vulnerable packages.
- Step 9.5: a self-review of the change set against ADR-008, ADR-015, ADR-028 A10 and the uac-r2 rules. It found one F1, unbounded diagnostics and list rows, fixed by byte budgets with a must-fire worst-case test. No ADR conflict. The independent adversarial review (uac-r2 asks for two passes on auth work) is left to the main session.
- Out of scope, reported: `scripts/check-task-status-drift.ps1 -Project spaarke-rules-engine-r1` reports 6 pre-existing drifts (418, 420, 421, 500 and others: the INDEX says merged, the POML says `not-started`). Task 604 is not one of them. They are left for the main session, which owns the project state.

## uac-r2 pass 1 (on 3bad872f9b): ACCEPT, no F. Known-limit items folded in

- **K1: one internal-caller decision.** `RulesEndpoints.ClassifyInternalCallerAsync` (`RulesFieldOutcomesEndpoints.cs`) is now the ONE classification. It resolves the two resolvers, calls `CallerExternality.ClassifyCallerAsync`, reduces the verdict with `IsInternalCaller`, and returns the access, the `systemuserid` and the fault's exception type. It logs nothing. Two callers use it:
  - The route filter `RequireInternalCallerAsync` calls it with `rethrowCallerCancellation: false`. Every fault, a cancellation included, is still the 403 `system_failure`. The filter keeps its two log lines word for word and the `http.Items[InternalCallerItemKey] = systemUserId` publication.
  - `DecideInternalCallerAsync` (the tools) calls it with `rethrowCallerCancellation: true`. Only the caller's own cancellation propagates.

  The Task 167 pin in `RouteAuthorizationGuardTests.cs` now follows the classification into the shared method: the filter body calls `ClassifyInternalCallerAsync(` and `next`; the shared body asks `CallerExternality.ClassifyCallerAsync(`; neither has a record token. New IL test `RulesMcpToolDecisionGuardTests.TheFilterAndTheTools_ReachOneClassification`: the filter and the tools' decision both call it, and nothing else in `RulesEndpoints` asks `ClassifyCallerAsync`. The existing filter tests pass unchanged.
- **K2: the explain seam is pinned.** The ledger row of `ExplainDeadlineTool` now names `AuthorizeAsync` as its seam, where before it named `ProvenanceService`, an app-only read. New IL test `ExplainDeadline_AuthorizesRead_BeforeTheProvenanceRead` checks three things in `ExplainDeadlineTool.RunAsync` (its async state machine is attributed to the outer type): it calls `RulesToolSupport.AuthorizeAsync`, it does so before `ProvenanceService.GetAsync`, and it loads `"read"`.
- **K4: neutral 503.** A fault while reading the Task or the store now answers with the constant `ExplainDeadlineTool.Unavailable`: `rules.provenance.unavailable`, text "This is temporarily unavailable. Try again shortly." Before, it used the release-unavailable code and text, which was misleading. The service's own `Unavailable` outcome (a release read fault) keeps the route's text. New test `Explain_ReadFault_IsTheNeutralUnavailable`.
- **K3: accepted, no change.** The explain stamp shows `SourceActionId` without a Read check on that Action, the same as the REST 419 provenance route.
- **Seeding (one build, three mutations):**
  - The filter got its own inline `ClassifyCallerAsync` copy. The K1 IL test and the Task 167 pin failed. The `InteractiveAuthTests` fault cases also failed, because the inline copy had no catch.
  - The explain `AuthorizeAsync` block was removed. The K2 IL test, the ledger text guard (r2 task 020 must-not-fire and must-fire, Rule A) and the explain auth tests failed.
  - The old release text was restored. The K4 test failed.

  All files restored and green.
- **Gates:**
  - `dotnet format whitespace --include <6 changed files>`: clean.
  - Builds: the BFF, the unit tests and the ArchTests each had 0 warnings and 0 errors.
  - Filtered unit tests (`Rules|Mcp|InternalCaller|Authorization`): 7244 passed, 5 skipped, 0 failed.
  - ArchTests, full suite: 3465 passed, 0 failed.

## uac-r2 pass 2 (on ceaa6ce966): FIX, one F2 (correctness, not access)

- **F2.** `spaarke_list_applicable_rules` dropped, without counting them, the "could not decide" reasons that name no rule: a mixed hit policy in one slot, or an unknown hit policy. These are reachable because `SlotPolicyMismatch` can be downgraded in the analysis settings. Example: two rules in one slot declare Unique and Collect. The list answered "No rule applies…" with count 0 and omitted 0, while compute reported `diagnosticCount` 1.
- **Fix** (`ListApplicableRulesTool.ResultOf`):
  - A new field, `unattributedCount`, counts the reasons with no rule key. It is a fixed-size integer outside the row budget, so the 64 KiB accounting is unchanged.
  - A new text line: "N reason(s) the engine could not decide that are not tied to one rule."
  - When no rule row exists but such a reason does, the header says "The rules engine could not decide which rules apply…". It never says "No rule applies" in that case.
- **Tests** (`RulesToolsAuthTests`, three new):
  - Only an unattributed reason: `unattributedCount` 1, no "No rule applies", and compute's `diagnosticCount` agrees.
  - A mixed case, one attributed reason and one not: both are counted.
  - A must-not-fire control: with no reason at all, the text is "No rule applies" and `unattributedCount` is 0.
- **Seeding:**
  - Restoring the pass 1 file failed all 3 new tests.
  - The narrow seed (the field kept, the count forced to 0) failed the 2 must-fire tests and left the control passing.

  Restored.
- **Gates:**
  - `dotnet format whitespace` on the 2 files: clean.
  - Builds: the BFF, the unit tests and the ArchTests each had 0 warnings and 0 errors.
  - Filtered unit tests (`Rules|Mcp`): 4836 passed, 5 skipped, 0 failed.
  - ArchTests, full suite: 3465 passed, 0 failed.

## Questions for the owner

- **Q1:** Is `spaarke_list_applicable_rules` meant to be "the rules this Action's evaluation reached" (built) or "the release's rules for a trigger" (would need an exposure decision)?
- **Q2:** The preview REST body gained `dueDate` and `finalDueDate` (additive). Is that acceptable for the 408 contract, or should the dates be tool-only?
- **Q3:** The Copilot skill and instructions for the three tools, and the tenant upload, are left to task 706.

rework: fix-round-3 task 604
