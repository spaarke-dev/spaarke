# Spaarke MCP Server Architecture

> **Last Reviewed**: 2026-12-30
> **Last Updated**: 2026-12-30 (record tools `spaarkeai-mcp-bff-api-r3`; the full list of tool groups)
> **Purpose**: How the BFF hosts Spaarke's MCP server (`/mcp/{area}`), who may call it, and how the Decide lane and Decision wizard reach Microsoft 365 Copilot Chat and Cowork through it.

---

## Overview

Spaarke exposes one MCP server, and it lives inside the BFF (`Sprk.Bff.Api`). Microsoft 365 Copilot Chat and Cowork call it through a Copilot connector ("Spaarke MCP"). v1 serves one product area, **legal-operations**, at `POST /mcp/legal-operations`. It lets a user see the Work Items waiting for their decision (the Decide lane) and review and complete them in a widget that renders inside the host. A later area (billing review, Patents) is a new `/mcp/{area}` route on the same host, never a second MCP server or service (ADR-013 placement). Agents never get their own connector or server: a practice-area agent reaches its area's route through its own MCP action. Which surface gets which packaging is set in [SPAARKE-AI-SURFACES-AND-PACKAGING.md](SPAARKE-AI-SURFACES-AND-PACKAGING.md).

The key design decision is that a tool is a thin adapter. Every tool runs **as the signed-in caller** (on-behalf-of, the same as the Console) and calls the service the REST route already calls. It adds no second validation, billing refusal or write path. The route is **stateless**, which is what keeps `IHttpContextAccessor.HttpContext` populated for each tool call and so keeps the caller's identity intact.

The server accepts only ADR-028 Amendment A10 tokens: a delegated `user_impersonation` token for a user in the Spaarke tenant, issued for the BFF app. The connector signs the user in with OAuth 2.0 (not Entra SSO). Registering it is covered in [`SPAARKE-COPILOT-CONNECTOR-RUNBOOK.md`](../guides/SPAARKE-COPILOT-CONNECTOR-RUNBOOK.md).

## Component Structure

| Component | Path | Responsibility |
|---|---|---|
| Route mapping | `src/server/api/Sprk.Bff.Api/Api/Mcp/McpEndpoints.cs` | One `MapMcp` per area; the endpoint filter chain; the 48 MiB request limit (`MaxRequestBodyBytes`) (an over-limit body is answered 413 by the global exception handler); `McpEnabledFilter` (kill switch) |
| Options | `src/server/api/Sprk.Bff.Api/Api/Mcp/McpOptions.cs` | `Mcp:Enabled`, default `false` |
| DI module | `src/server/api/Sprk.Bff.Api/Infrastructure/DI/McpModule.cs` | Stateless transport; kill-switch swap; per-request tool and resource sets |
| Tool catalog | `src/server/api/Sprk.Bff.Api/Api/Mcp/McpToolCatalog.cs` | `McpAreaAttribute`, `McpToolDefinition`, `McpAreaMetadata`; finds tools by attribute and partitions them by area; `NullMcpToolCatalog` |
| Authorization | `src/server/api/Sprk.Bff.Api/Api/Mcp/McpToolAuthorization.cs` | The A10 token rule (`McpConnectorTokenFilter`); the per-tool rule (`ValidateTool`) |
| Host/Origin check | `src/server/api/Sprk.Bff.Api/Api/Mcp/McpOriginCheckFilter.cs` | The MCP transport's DNS-rebinding guard (`Mcp:OriginCheck`); the startup misconfiguration warnings |
| Error results | `src/server/api/Sprk.Bff.Api/Api/Mcp/McpToolResults.cs` | Turns a decision failure into an `isError` tool result |
| Result mapper | `src/server/api/Sprk.Bff.Api/Api/Signals/DecisionResultMapper.cs` (and `DecisionResultMapper.Lookup.cs`) | The one place decision-slice results map to a tool error, with the REST route's `reasonCode` |
| Decision capability | `src/server/api/Sprk.Bff.Api/Services/Signals/IDecisionCapability.cs`, `DecisionCapability.cs`, `DecisionCapability.Commit.cs` | List the lane, page it, read a plan and suppression, commit a decision, all as the caller |
| Lookup search | `src/server/api/Sprk.Bff.Api/Services/Signals/IDecisionLookupSearch.cs`, `DecisionLookupSearch.cs` | The wizard's person, budget and firm search |
| Tools | `src/server/api/Sprk.Bff.Api/Api/Mcp/LegalOperations/Decisions/` | `ShowDecisionsTool.cs`, `ListDecisionPageTool.cs`, `GetDecisionPlanTool.cs`, `SearchDecisionLookupTool.cs`, `CompleteDecisionTool.cs` |
| Ask tools | `src/server/api/Sprk.Bff.Api/Api/Mcp/LegalOperations/{Search,Documents,Playbooks,Analysis,Tasks,Portfolio,Briefing,MatterSummary,Finance,Email}/` | [The Ask tools](#the-ask-tools-search-documents-playbooks-analysis-tasks-portfolio-briefing-matters-email) |
| Tool helpers | the `Decisions` folder | `DecisionToolCall.cs` (closed-argument check, telemetry line), `PlanAndLookupToolSupport.cs` (row bounds), `DecideLaneCategories.cs`, `DecisionsTextSummary.cs` |
| Record tools | `src/server/api/Sprk.Bff.Api/Api/Mcp/LegalOperations/Records/` | Create, view and update a matter or project ([The record tools](#the-record-tools-create-view-and-update-a-matter-or-project)); staged state in `Services/Records/` |
| Rules tools | `src/server/api/Sprk.Bff.Api/Api/Mcp/LegalOperations/Rules/` | Read-only: `spaarke_compute_deadlines`, `spaarke_list_applicable_rules`, `spaarke_explain_deadline` |
| Agreement tools | `src/server/api/Sprk.Bff.Api/Api/Mcp/LegalOperations/Agreements/` | `spaarke_review_agreement` and `spaarke_summarize_redline` start a detached run (`ModelCallableWrites`); `spaarke_get_agreement_review` reads it |
| Intake tools | `src/server/api/Sprk.Bff.Api/Api/Mcp/LegalOperations/Intake/` | Submit a request from Copilot; the submit itself is app-only |
| Widget resource | `src/server/api/Sprk.Bff.Api/Api/Mcp/LegalOperations/DecisionsWidgetResource.cs` | Serves `ui://spaarke/decisions.html` through `resources/read` |
| Widget source | `src/client/widgets/spaarke-decisions/` | The single-file React widget (lane and wizard) |
| Rate limit | `src/server/api/Sprk.Bff.Api/Infrastructure/DI/RateLimitingModule.cs` | The `mcp` policy |
| Plugin package | `src/solutions/CopilotPlugins/spaarke/` | Skills only: `spaarke-briefing`, `spaarke-decisions`, `spaarke-email`, `spaarke-search`, `spaarke-tasks` |
| Route and tool guard | `tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.Mcp.cs`, tool rows in `RouteAuthorizationGuardTests.Mcp.{Area}.cs` | The `McpRoutes` ledger and the rules; `McpTools` is the concatenation of one partial per area |
| Long-running results | `src/server/api/Sprk.Bff.Api/Api/Mcp/McpLongRunning.cs` | FR-14 start `{ runId, status, consoleLink }` and status `{ runId, status, progress?, result? }` builders; the 30 s budget |

## The route and area model

- **One route per area.** `McpEndpoints.MapMcpEndpoints` maps `/mcp/legal-operations` (constants `LegalOperationsRoute` and `LegalOperationsArea`). The area is stamped on the endpoint as `McpAreaMetadata`. "core" is not used as an area name because it already means core record (matter, project, work assignment).
- **A tool names its area by attribute.** Each tool is one `McpToolDefinition` subclass tagged `[McpArea(McpEndpoints.LegalOperationsArea)]`. `McpToolCatalog` scans the BFF assembly for tagged classes, so adding a tool edits no shared registration file. A route lists only its own area's tools; an area with none lists none, and never falls back to another area's. Tool names are unique across areas.
- **The tool set is chosen per request.** The transport is stateless, so the SDK runs `ConfigureSessionOptions` on every request. `McpModule` reads the area from the matched endpoint and sets the tool collection (and, for `legal-operations`, the widget resource) there.
- **Why not the SDK's own scan.** `WithToolsFromAssembly` registers one flat set and cannot partition by area, and picking a method by reflection is banned in the BFF.
- **Stateless, no affinity.** No session store, no `Mcp-Session-Id`, no SSE stream (a `GET` answers 405). That fits ADR-001 and ADR-052 (no background work).
- **Unknown area.** An authenticated call to `/mcp/<unmapped>` is 404.

## Data Flow

A chat turn through the connector:

1. Copilot (Chat or Cowork) posts a JSON-RPC call to `/mcp/legal-operations` with a bearer token the connector obtained by OAuth. A turn is two to four stateless requests (`initialize`, `tools/list`, `tools/call`, plus the widget's own calls).
2. `.RequireAuthorization()` runs the default workforce JwtBearer scheme: signature, lifetime, Spaarke-tenant issuer, BFF audience. No token gives `401` with `WWW-Authenticate: Bearer`.
3. `McpConnectorTokenFilter` applies the A10 rule (next section). A refused token gives `401` with `invalid_token` and `errorCode` `mcp.token_not_accepted`; no tool, list or handshake runs.
4. `McpOriginCheckFilter` checks `Host` and `Origin` ([Host/Origin check](#hostorigin-check)). In Enforce mode a refused request gives `403` with `errorCode` `mcp.origin_not_allowed` or `mcp.host_not_allowed`.
5. The `mcp` rate-limit policy, the 48 MiB body limit (`McpEndpoints.MaxRequestBodyBytes`) and response-buffering-off apply. Over the rate limit gives `429`; a body over 4 MiB that gets no place in time gives `429` `mcp.large_requests_busy`; over the body limit gives `413` (ProblemDetails code `request_rejected`) before any tool runs.
6. `McpEnabledFilter` checks the kill switch. Off gives `503` `mcp.disabled`.
7. The SDK transport dispatches. Its authorization filters check each tool's `[Authorize]` on `tools/list` (hides the tool) and `tools/call` (refuses it).
8. The tool reads `IHttpContextAccessor.HttpContext` and passes exactly that to the capability. A null context or an unauthenticated caller is `UserContextRequired` before any read; nothing falls back to app-only.
9. The capability acts as the caller (OBO to Dataverse). A domain failure comes back as an `isError` tool result, never a transport error.
10. The tool writes one telemetry line and returns `content` (short text) and `structuredContent`.

Route-guard order, outermost first, as built in `McpEndpoints.cs`: authorization, A10 token filter, Host/Origin check, rate limit, large-body limit, request-size limit, area metadata, buffering off, kill switch. The kill switch runs after authorization, so a switched-off server still answers an anonymous caller `401`.

## Host/Origin check

The MCP Streamable HTTP transport requires a server to validate `Origin` so that a web page cannot use DNS rebinding to reach it through a user's browser. `McpOriginCheckFilter` (ISS-007, #2835) does this on every `/mcp/{area}` route.

- **The rule.** An `Origin` header that is present and not in `Mcp:OriginCheck:AllowedOrigins` is refused. A request with no `Origin` passes: Copilot and Cowork call the server from Microsoft's service, not from a browser, and a browser always sends `Origin` on a cross-origin request. `Host` must match `Mcp:OriginCheck:AllowedHosts`. That list allows `host`, `host:port` and `*.domain`. When it is empty, the check falls back to the top-level `AllowedHosts` (ignored when it is `*`), then to the host of `Insights:CitationHref:BffBaseUrl`. When none of those is set, `Host` is not checked at all.
- **Modes.** `Mcp:OriginCheck:Mode` is `LogOnly` (the code default) or `Enforce`. A value that is neither is treated as `Enforce` and logged.
  - `LogOnly` refuses nothing and logs one Information line per request with what Enforce would decide.
  - `Enforce` answers `403` ProblemDetails and logs a Warning for each refusal.
- **After authentication, on purpose.** An unauthenticated request gets the same `401` whatever its `Origin`. The filter can only turn a request that would have been served into a `403`. A rebinding page has no bearer token for the BFF, so `401` already stops it; the check is defence in depth, and the spec requires it. Answering `403` before `401` would also let an unauthenticated probe tell an allowed `Origin` from a refused one.
- **What Copilot sends** (observed on dev, 2026-11-30, in Chat and in Cowork, including the widget's app-only calls): no `Origin`, and `Host` equal to the App Service host name. So `AllowedOrigins` stays empty, and `AllowedHosts` lists the BFF's public host names, including any custom domain.
- **Per environment.** Every environment that turns the server on sets `Mcp__OriginCheck__AllowedHosts__0..n` and `Mcp__OriginCheck__Mode=Enforce`. The App Service form of a list needs an index on every entry; a value with no index is ignored, and startup warns. The runbook has the steps and checks ([`SPAARKE-COPILOT-CONNECTOR-RUNBOOK.md`](../guides/SPAARKE-COPILOT-CONNECTOR-RUNBOOK.md)). Dev has run in Enforce since 2026-11-30.
- **Startup warnings** (`WarnIfMisconfigured`, only when `Mcp:Enabled` is true), each naming the setting and never its value:
  - a `Mode` that is neither `LogOnly` nor `Enforce`;
  - `Enforce` with no allowed host resolved, so only `Origin` is checked;
  - a list set without an index.

## A10 auth flow and refusals

The rule is `McpToolAuthorization.A10DenyReason`. The shared workforce scheme also serves other planes, so it accepts more than A10 allows; A10 is enforced explicitly here and the shared scheme is not changed. A call is refused (`401`) unless all of these hold, each read in its short and mapped claim form, and a multi-valued claim passes only when every value passes:

| Check | Refusal reason (logged, never sent to the caller) |
|---|---|
| An authenticated identity | `not_authenticated` |
| Not an A9 home-directory identity | `ciam_or_home_directory_scheme` |
| `AzureAd:TenantId` and `AzureAd:ClientId` are non-zero GUIDs | `spaarke_tenant_or_bff_app_not_configured` (fail closed) |
| `tid` is the Spaarke tenant (this also refuses CIAM tokens) | `tid_not_spaarke_tenant` |
| `iss` is exactly `https://login.microsoftonline.com/{tenant}/v2.0` | `iss_not_exact_v2_for_spaarke_tenant` |
| `aud` is the BFF app (the Copilot audience is refused) | `aud_not_bff_app` |
| `idtyp`, if present, is `user` | `app_token` |
| `scp` contains `user_impersonation` | `user_impersonation_scope_missing` |
| `oid` is a non-zero GUID | `oid_missing_or_malformed` |

A token that passes but resolves to no Dataverse `systemuser` reaches the tool, and the capability refuses it with `UserContextRequired`. The filter logs the reason and nothing from the token. No tool passes the caller's token downstream; each exchanges it on-behalf-of through the existing workforce paths.

**Per-tool rule** (`McpToolAuthorization.ValidateTool`, run on every tool when the catalog is built). The app does not start if a tool breaks it, so a mistake cannot ship:

- `[Authorize]` is on the tool class, and the metadata the SDK enforces equals it (the tool is built from a static method of its own class).
- The policy is in `McpToolAuthorization.AllowedToolPolicies`: bare `[Authorize]` or `SystemAdmin`. No authentication scheme is named and no anonymity metadata is present. A named policy must be registered.
- `ReadOnly` is set explicitly, and a title is set.
- A tool that is not read-only is app-only (`_meta.ui.visibility` is exactly `["app"]`), unless it is a reversible write with a retry key named in `ModelCallableWrites`. A tool named in `AppOnlyTools` is always app-only.

`RouteAuthorizationGuardTests.Mcp.cs` checks the same rules in source and by reflection. **Stated limit:** the SDK's per-tool filter evaluates policy requirements on the user the A10 filter admitted; it does not re-run a policy's own authentication schemes.

## The decision capability, lookup search and result mapper

- **`IDecisionCapability`** is the decision slice's host-neutral seam. The tools call `ListDecideAsync` (the whole lane, for counts), `ListDecidePageAsync` (one page, cursor-continued), `GetPlanAsync`, `GetSuppressionAsync` and `CommitAsync`. The REST Signals routes call the same capability, so the two hosts share one rule set.
- **`IDecisionLookupSearch.SearchAsync`** finds the person, budget or firm for a plan parameter, read as the caller. The decision plan, not the caller, names the table and scope. At most 25 candidates (`DecisionLookupSearch.MaxResults`).
- **`DecisionResultMapper`** is the one mapping from a decision result to a `DecisionToolError` (reason code, fix-the-call message, HTTP status, and for a failed commit the `partial` facts). The vocabulary equals the REST route's `reasonCode`. Messages never carry record text (ADR-015).
- **`McpToolResults.FromError`** wraps it (or any tool's `McpToolError`, the general record a `DecisionToolError` maps onto field for field) as an `isError: true` tool result, with `structuredContent` `{ reasonCode, message, status, correlationId?, partial? }`. A domain failure is a successful JSON-RPC answer carrying a failed tool result (ADR-019), so Copilot reads it and can correct the call.
- **`DecideLaneCategories`** is the server-side partition of the lane into the Console's category cards. It mirrors `laneCountFilters.ts`; both are asserted against one shared corpus, `tests/fixtures/decide-lane-category-parity/cases.json`, so they cannot drift.

## The decision tools

All five are in area `legal-operations`, bare `[Authorize]`, and named `spaarke_{verb}_{object}`. Copilot shows them prefixed with the connector name (`SpaarkeMCP_`).

| Tool | Class (in `Api/Mcp/LegalOperations/Decisions/`) | Visibility | `readOnlyHint` | Purpose |
|---|---|---|---|---|
| `spaarke_show_decisions` | `ShowDecisionsTool` | model and app (`_meta.ui.resourceUri` = the widget) | true (idempotent, not destructive, closed-world) | The Decide lane: counts per category and top items; one optional closed `category` argument |
| `spaarke_list_decision_page` | `ListDecisionPageTool` | app only | true | One page (up to 50) of full lane rows by cursor, for the widget |
| `spaarke_get_decision_plan` | `GetDecisionPlanTool` | app only | true | The item's decision plan, suppression and bounded full row; records that the user has read the plan |
| `spaarke_search_decision_lookup` | `SearchDecisionLookupTool` | app only | true (so typing raises no consent prompt) | Wizard type-ahead for a person, budget or firm; at most 25 candidates |
| `spaarke_complete_decision` | `CompleteDecisionTool` | app only | **false** (not idempotent, not destructive) | Records one decision after the person pressed Confirm; writes one Decision Record and closes the Work Item |

Conventions common to the tools:

- **Explicit schema, closed arguments.** `ShowDecisionsTool` states `additionalProperties: false` and a closed `category` enum; `DecisionToolCall.TryReadSingleArgument` makes that true at run time, so an invented argument is refused with a fix, never ignored.
- **Model-visible output is reduced.** `spaarke_show_decisions` returns counts and slim rows. A privileged Work Item is only counted ("N privileged items — open to review"), via `DecisionsTextSummary`. Detail reaches the widget only through the app-only tools, as the caller.
- **Writes are enforced on the server.** `CompleteDecisionTool` calls `CommitAsync`. `DecisionCommitService` stays the single owner of Confirm, idempotency, the invoice-review refusal and the caller's rights. The tool is app-only and not idempotent (a retry that carries a send choice can send an inquiry email again). No behaviour depends on a host consent prompt: the host shows none for widget-initiated writes (Phase 0 T3).
- **Descriptions** are "use for / not for", at most 1,024 characters. The server's own MCP `instructions` field is not relied on: Copilot ignored it in testing (Phase 0 T7).

## The Ask tools (search, documents, playbooks, analysis, tasks, portfolio, briefing, matters, email)

Added by `spaarkeai-mcp-bff-api-r2`. All 20 are in area `legal-operations` with bare `[Authorize]`, in the folder under `Api/Mcp/LegalOperations/` that the table names. Each calls the service or shared method its REST route uses, as the caller, so it answers and refuses what the route does.

| Tool | Folder | Visibility | `readOnlyHint` | `destructiveHint` | `idempotentHint` | `openWorldHint` | Purpose |
|---|---|---|---|---|---|---|---|
| `spaarke_search_documents` | `Search` | model and app; search results widget | true | false | true | false | Semantic document search |
| `spaarke_find_records` | `Search` | model and app; search results widget | true | false | true | false | Finds matters, projects and invoices |
| `spaarke_list_documents` | `Documents` | model | true | false | true | false | Lists a matter's documents |
| `spaarke_get_document` | `Documents` | model | true | false | true | false | One document's details and open links |
| `spaarke_list_playbooks` | `Playbooks` | model | true | false | true | false | The caller's own and the public JPS playbooks |
| `spaarke_run_playbook` | `Playbooks` | model and app; playbook run widget | false (`ModelCallableWrites`) | false | true | false | Starts a playbook run on 1 to 20 documents |
| `spaarke_get_playbook_run` | `Playbooks` | model and app; playbook run widget | true | false | true | false | The run's state, node counts and failure category, in fixed text |
| `spaarke_get_playbook_run_results` | `Playbooks` | **app only** (`AppOnlyTools`) | true | false | true | false | The run's results, for the widget |
| `spaarke_start_analysis` | `Analysis` | model | false (`ModelCallableWrites`) | false | true | false | Creates an analysis record; the user runs it in the Analysis Workspace |
| `spaarke_get_analysis` | `Analysis` | model | true | false | true | false | One analysis, its short summary and its link |
| `spaarke_list_tasks` | `Tasks` | model | true | false | true | false | The caller's tasks and to-dos, filtered and paged |
| `spaarke_get_task` | `Tasks` | model | true | false | true | false | One task |
| `spaarke_create_task` | `Tasks` | model | false (`ModelCallableWrites`) | false | true | false | Creates a task, to-do or reminder |
| `spaarke_complete_task` | `Tasks` | model | false (`ModelCallableWrites`) | false | true | false | Completes a task |
| `spaarke_get_portfolio` | `Portfolio` | model | true | false | true | false | Portfolio totals: spend, budget, at-risk matters, overdue tasks |
| `spaarke_get_briefing` | `Briefing` | model and app; briefing widget | true | false | true | false | The AI Daily Briefing |
| `spaarke_get_matter_summary` | `MatterSummary` | model | false (`ModelCallableWrites`) | false | true | false | The matter's AI summary; may start a run when it is missing or stale |
| `spaarke_get_matter_finance` | `Finance` | model | true | false | true | false | One matter's spend, budget, velocity and alerts |
| `spaarke_compose_email` | `Email` | model and app; email compose widget | true | false | true | false | Drafts an email about a matter; sends nothing |
| `spaarke_send_email` | `Email` | **app only** | false | **true** | true | **true** | Sends the email after the user presses Send, and archives it to the matter |

"Model" means the tool opens no widget. "App only" means the tool sets `_meta.ui.visibility` to `["app"]`, so the model never sees it.

**Playbook results reach only the card.** `spaarke_get_playbook_run` gives the model the state, counts and fixed sentences. The output goes to the widget through `spaarke_get_playbook_run_results` (ADR-015). A completed run's text also states, as a fact, that results are displayed in the card. Keep that sentence factual: when it was written as an instruction, Copilot refused to answer ([#4894](https://github.com/spaarke-dev/spaarke/issues/4894)).

**Writes.** Every write takes a required `idempotencyKey` and runs through `McpIdempotency.RunOnceAsync`, whose lock is atomic (`ITenantCache.TrySetIfAbsentAsync`). `spaarke_send_email` fails closed when the key store does not answer. Its checks are the send route's own (`CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync`). Before them it limits an HTML body to text formatting (`DraftedEmailHtml.Reduce`) and uses only that output. When something was left out, or a link's words are not its address, it sends nothing and returns what the person must check in `structuredContent.review`, for the widget.

### Work longer than 30 seconds

A tool answers within 30 seconds (`McpLongRunning.Budget`). Longer work starts, answers at once with `{ runId, status, consoleLink }`, and is followed with a status tool. `McpLongRunning` only builds the two result shapes; the run belongs to the service.

- **`spaarke_run_playbook`** and **`spaarke_get_matter_summary`** start a detached run as the caller through the public contract `IPlaybookRunAi` (ADR-052, amendment of 2026-11-26). `spaarke_get_playbook_run` follows either.
- **Limits** (`PlaybookRunLimits`): the engine must accept the run within 5 seconds; a run ends after 50 minutes; a caller has at most 3 runs at once per BFF instance.
- **`spaarke_get_briefing`** does not start a run. It has a 27-second budget (`GetBriefingTool.GenerationBudget`).
- **`spaarke_send_email`** is the one exception to the rule: a send with many attachments may take up to 5 minutes (owner decision D-040-3).

### Durable playbook runs

Run state is stored in Dataverse, so it survives a BFF restart. `PlaybookRunRecordStore` (`Services/Ai/PlaybookRuns/`) writes one `sprk_playbookrun` row per run and one `sprk_playbooknoderun` row per step, on the run's own execution path, with no background worker. A failed write is logged and never fails the run. Reads follow one rule: the results go to the user who started the run, the person it acts on behalf of, and administrators; the state of a run that no person started is also shown to a user who can open the document or record it worked on. Anyone else gets the same not-found answer as for an unknown run. A run that a restart cut off never writes its end state; a read reports a run still marked Running with no update for 60 minutes as failed, timed out (`StaleRunningAfter`).

## The record tools (create, view and update a matter or project)

Added by `spaarkeai-mcp-bff-api-r3`. All eight are in area `legal-operations`, bare `[Authorize]`, closed-world and not destructive, in `Api/Mcp/LegalOperations/Records/`. They cover two record types, `matter` and `project`. User guidance: [`SPAARKE-COPILOT-RECORDS-USER-GUIDE.md`](../guides/SPAARKE-COPILOT-RECORDS-USER-GUIDE.md).

| Tool | Visibility | `readOnlyHint` | `idempotentHint` | Purpose |
|---|---|---|---|---|
| `spaarke_show_record` | model and app; opens the record card | true | true | Finds one record by id, number or exact title and shows its summary card |
| `spaarke_create_record` | model and app; opens the create window | false (`ModelCallableWrites`) | true | Stages a create draft from the user's words and files. Writes nothing to Dataverse or SPE |
| `spaarke_update_record` | model and app; opens the record card | false (`ModelCallableWrites`) | true | Stages a proposed change. Writes nothing to Dataverse or SPE |
| `spaarke_get_record_card` | app only | true | true | The card's field values, the row version and the Console link |
| `spaarke_get_record_draft` | app only | true | true | The draft or proposal, its files' names and sizes, and the pre-fill stage and result; the widgets poll it |
| `spaarke_search_record_lookup` | app only | true | true | Type-ahead for a lookup field of the create form |
| `spaarke_commit_record_create` | app only | false | true | Creates the record when the user presses Finish, then saves the staged files; or discards the draft |
| `spaarke_save_record_changes` | app only | false | true | Saves the ticked changes when the user presses Save, and the files if the user said so; or discards the proposal |

**Stage, review, commit.** The model can only stage. The create, the update and the file save happen in an app-only tool, after the user's own press, as the caller.

- **Create** goes through `RecordCreationService`, the Console's create pipeline. The files are saved one by one after the record exists; a file that is not saved is a warning, and the record stands.
- **Update** goes through `RecordUpdateService` with `If-Match` on the row version read at staging. A record that changed since is `record.changed`, and nothing is written.
- **Once per draft.** Both saves are keyed by the draft id, not by `idempotencyKey`, so a double press writes once. A write whose outcome is unknown is never repeated.
- **Files that share a name** are both kept: the document keeps the user's name and the stored file gets a free one (`StagedDocumentPersistService`).

**While a widget waits for a file.** The create form and the record card poll `spaarke_get_record_draft` with one shared helper, `src/client/widgets/shared/mcp/boundedPoll.ts`: every 2 seconds, 8 seconds for one read, 55 seconds in all. All of a user's open windows share the `mcp` policy's 60 calls a minute, so about four forms opened together reach it. While reads get no answer the poll goes on for up to 90 seconds, so that the limit can clear (#4961). Use the helper for any new widget that waits on a job.

**Finding the record.** An id is decided by the caller's own Read right. A number or exact title is looked up in the caller record search and, when that has no exact match or one by title only, in Dataverse as the caller, because the search index lags behind new records. The Dataverse lookup checks at most 5 matches within 10 seconds. No fuzzy match is taken. A record the caller cannot read gives the same answer as one that does not exist.

| `reasonCode` | Meaning |
|---|---|
| `record.not_found` | No such record, or the caller may not read it |
| `record.ambiguous` | More than one match; at most 5 are listed by number and title |
| `ACCESS_CHECK_UNAVAILABLE`, `record.unavailable` | The check or the read did not answer; never reported as "not found" |
| `record.field_not_editable` | The field is outside the Copilot allow-list |
| `record.files_too_many`, `record.files_too_large`, `record.file_type_not_allowed`, `record.file_invalid` | A file limit or rule (below) |
| `record.draft_not_found`, `record.draft_store_unavailable` | The draft expired or is not this caller's; the store did not answer |
| `record.changed` | Another change landed first; nothing written |
| `record.file_question_unanswered`, `record.lookup_pick_invalid` | The card's answer or pick is missing or not valid; nothing written |
| `record.create_outcome_unknown`, `record.save_outcome_unknown` | The write may have happened; check the record |
| `record.already_created`, `record.already_saved` | A cancel came after the save |
| `record.commit_cancelled`, `record.save_cancelled` | The caller ended the call before the write started. Nothing was written; the draft is kept |
| `record.file_not_saved` | A Save with only a file, and the file was not saved. The proposal is kept, so Save can be pressed again |
| `record.proposal_too_large` | The proposed change is over the result limit. Stage it again with shorter values or fewer files |
| `record.field_not_lookup` | A lookup search on a field that is not a lookup; no query was run |
| `record.versioned_update_unsupported` | The change cannot be written with the row-version check, so nothing was written |

**Fields.** `RecordFieldSets` is the closed list. Editable: Title, Description, Type, Practice Area, Assigned To. Shown only: Number. Refused by name: Assigned To External, Assigned Attorney 1 and 2, Assigned Paralegal 1 and 2, Assigned Law Firm 1 and 2.

**Draft store.** `RecordDraftStore` over `ITenantCache` (Redis). The key is tenant, caller `oid` and draft id, so another caller's draft id finds nothing. A draft lives 4 hours. It holds the hints, the files (one entry each), the pre-fill stage and result, or the update proposal. It never stores an authorization decision.

**Pre-fill job.** Files are read outside the tool call by `RecordPrefillJobHandler` (job type `RecordPrefill`, the BFF's Service Bus job queue). The message carries ids only, never file bytes, names or values. Stages: queued, reading, extracting, then one of done, nothing found, not configured or failed. The draft stays usable in every case. For an update, the job only proposes Title, Description, Type and Practice Area, and a typed change wins over a proposal from the file.

**Files.**

| Limit | Value | Constant |
|---|---|---|
| Files per draft | 5 | `RecordDraftStore.MaxFiles` |
| Size of one file | 10 MB | `RecordDraftStore.MaxFileBytes` |
| Size of all files | 30 MB | `RecordDraftStore.MaxTotalBytes` |
| Types | `.pdf`, `.docx`, `.xlsx`, `.eml` | `PreFillStagedFile.ValidateStagedFiles` (the Console's rule) |
| Draft lifetime | 4 hours | `RecordDraftStore.DraftLifetime` |
| Whole request | 48 MiB, then `413` before the tool runs | `McpEndpoints.MaxRequestBodyBytes` |
| Requests over 4 MiB at one time | 2 per instance; 6 more wait up to 15 s, then `429` | `McpLargeBodyGate` |

Files arrive as base64 in the `files` argument. Cowork passes the attached file's bytes; Copilot Chat has no documented way to pass a file to a tool and sent none when tested (2026-12-30): it read the attached document itself and passed the details as text in `fields`. The file is then not saved with the record.

**Widgets.** `ui://spaarke/record-create.html` (`src/client/widgets/spaarke-record-create/`) hosts the shared Create Matter and Create Project wizards. `ui://spaarke/record-card.html` (`src/client/widgets/spaarke-record-card/`) shows the summary, or the old and new values of a proposed change. Both are embedded and served like the decisions widget, with an empty CSP, and reach the server only through the app-only tools.

**Slow commits.** The create and the save run on their own 4-minute deadline (`CommitRecordCreateTool.CommitDeadline`, `SaveRecordChangesTool.SaveDeadline`), not the caller's, because Copilot stops waiting at about 30 s and a create with about 30 MB of files can take that long. The create runs once per draft: the form asks again and gets the same result, so there is one record.

**Kill switch.** `Mcp:Enabled=false` turns off the route, so all eight tools and both widgets go with it.

## The intake request tools

Added by `spaarke-intake-pipeline-r1` task 044, in `Api/Mcp/LegalOperations/Intake/`, bare `[Authorize]`, closed-world and not destructive.

| Tool | Visibility | `readOnlyHint` | Purpose |
|---|---|---|---|
| `spaarke_get_request_status` | model and app | true | One intake request's status, by number or id |
| `spaarke_submit_request` | model and app; opens the submit card | true | Opens the card for one stored document the caller may read. Sends nothing |
| `spaarke_commit_request_submit` | app only | **false** (idempotent) | The card's Submit: makes the request, once per card key and document. Everything is asked again when the person presses Submit |

`ui://spaarke/submit-request.html` (`src/client/widgets/spaarke-submit-request/`) is the submit card. It is embedded and served like the decisions widget, with an empty CSP. Submitting is off unless the Copilot door is on (`IntakeDocumentSubmit.DoorName`); both tools then answer `INTAKE_DISABLED`.

## The widgets and their embedding

| Widget | Source (`src/client/widgets/`) | Resource class (`Api/Mcp/LegalOperations/`) | Shared component |
|---|---|---|---|
| `ui://spaarke/decisions.html` | `spaarke-decisions/` | `DecisionsWidgetResource.cs` | Worklist, Decision wizard |
| `ui://spaarke/briefing.html` | `spaarke-briefing/` | `Briefing/BriefingWidgetResource.cs` | `DailyBriefingApp` |
| `ui://spaarke/search-results.html` | `spaarke-search-results/` | `Search/SearchResultsWidgetResource.cs` | `SearchResultsWidget` |
| `ui://spaarke/playbook-run.html` | `spaarke-playbook-run/` | `Playbooks/PlaybookRunWidgetResource.cs` | none (the run card) |
| `ui://spaarke/email-compose.html` | `spaarke-email-compose/` | `Email/EmailComposeWidgetResource.cs` | `EmailComposer` |

The two record widgets are described [above](#the-record-tools-create-view-and-update-a-matter-or-project), and so is [the submit card](#the-intake-request-tools). Widgets share one MCP transport and host-theme module, `src/client/widgets/shared/mcp/`. The points below describe the decisions widget; the others are built, embedded and served the same way.


- **Source.** `src/client/widgets/spaarke-decisions/` (React, Fluent v9 semantic tokens, host light and dark themes). `src/App.tsx` is the shell; `src/lane/` is the Decide lane; `src/wizard/` is the Decision wizard dialog; `src/client/widgets/shared/mcp/mcpHost.ts` is the connection to the MCP Apps host (built on `@modelcontextprotocol/ext-apps`).
- **It holds no token and opens no connection.** Every read and write is `callServerTool` through the host's `postMessage` bridge, mapped to the app-only tools. The lane reads pages through `spaarke_list_decision_page`, not from `spaarke_show_decisions`, because the latter is reduced for the model.
- **One file.** `npm run build` produces `dist/index.html` and fails above 3 MB, on any sibling file in `dist/`, or on any external load (`scripts/check-bundle-size.mjs`). The aim is under 1 MB.
- **Embedded in the BFF.** `Sprk.Bff.Api.csproj` embeds the file as resource `Sprk.Bff.Api.Widgets.decisions.html`, with `Condition=Exists` so a local `dotnet build` without the widget still succeeds. `DecisionsWidgetResource` serves it through `resources/read` as `ui://spaarke/decisions.html` with MIME `text/html;profile=mcp-app`. Without the widget `resources/read` answers a JSON-RPC error, never a stale page, and startup logs one warning if the server is on. `.github/workflows/publish-bff-artifact.yml` builds the widget first and verifies the published DLL embeds it, so a published artifact always carries it.
- **Empty CSP.** The resource declares `_meta.ui.csp` as `{}` (no network origins), so the widget can talk to nothing but its host. The page is static and carries no data; `McpModule` is the only place a widget resource is sanctioned (the route-guard ledger enforces it).
- **Where it renders.** Chat and Cowork. Word runs the tool without the widget; Outlook does not offer the connector (Phase 0 T1).

## Kill switch, rate and size limits

| Control | Value | Where |
|---|---|---|
| Kill switch | `Mcp:Enabled` (environment variable `Mcp__Enabled`), default `false`. Off: the route stays mapped and answers `503` `mcp.disabled` before any tool runs. Read once at startup; a change needs a restart. | `McpOptions.cs`, `McpModule.cs`, `McpToolCatalog.cs` (`NullMcpToolCatalog`), `McpEndpoints.cs` (`McpEnabledFilter`) |
| Host/Origin check | `Mcp:OriginCheck:Mode` (`LogOnly` default, `Enforce` in every environment that turns the server on), `AllowedHosts` (the BFF's public host names), `AllowedOrigins` (empty). Read per request; an App Service setting change restarts the app anyway. | `McpOriginCheckFilter.cs`; [Host/Origin check](#hostorigin-check) |
| Rate limit | Policy `mcp`: 60 requests per minute per caller, sliding window of 6 segments, no queue. Keyed on the caller (`oid`, else `sub`). | `RateLimitingModule.cs` |
| Request size | 48 MiB per request (`McpEndpoints.MaxRequestBodyBytes`; sized for a 30 MiB file set base64-encoded in one call, r3 FR-17), enforced by Kestrel; over it gives `413` before any tool runs (the MCP SDK does not catch Kestrel's `BadHttpRequestException`; the global exception handler in `MiddlewarePipelineExtensions` maps it to its status with code `request_rejected` and logs a Warning). Authentication, the connector-token check, the Origin check and the rate limit answer first. | `McpEndpoints.cs` |
| Large requests at one time | A body over 4 MiB needs one of 2 places in the process, held until the request ends. Up to 6 more wait, each at most 15 s; then `429` with `Retry-After` and `errorCode` `mcp.large_requests_busy`. With a place, the rest of the body must arrive within 15 s, or `408` `mcp.upload_too_slow`. Both answer before any tool runs. The bytes are counted as they are read, so a body without `Content-Length` counts too. Smaller calls never wait. The place is kept while the tool runs because the parsed body is still in memory; the pre-fill job runs after the call and holds none. Per instance (scaling out multiplies it), because it protects the process's memory: a 30 MB create took about 560 MB on DEV (#4242). Known limits: these are transport errors, not `isError` results, and what Copilot shows for them has not been seen; a caller that hangs up while waiting usually keeps its turn until the wait ends; a chunked body over 48 MiB gets `429` instead of `413` when no place is free. | `McpLargeBodyLimit.cs`; tests `tests/integration/contract/Api/Mcp/McpLargeBodyLimitTests.cs` |
| Result size | Every tool result under 64 KiB (Cowork's inline cap). The plan row is bounded: at most 100 evidence lines and 20,000 bytes of them, clipped text; a plan too large to leave room is the fixed error `mcp.plan_too_large`. | `PlanAndLookupToolSupport.cs`; test `tests/integration/regression/Mcp/McpResultSizeTests.cs` |
| Widget size | Fail above 3 MB | `scripts/check-bundle-size.mjs` |
| Latency targets | p95 3 s for show, page and plan; 1.5 s for lookup; 15 s for complete; all under the host's 30 s ceiling | measured in `projects/spaarkeai-mcp-bff-api-r1/notes/nfr-measurements.md` |

The kill switch follows ADR-032: the SDK services and the route are registered and mapped in both states, so flipping the flag cannot leave a dependency missing. With the flag on, the catalog is built at startup, which is when the per-tool rule runs.

## Telemetry

- **One line per tool call** (`DecisionToolCall.LogCompleted`): tool name, outcome (`ok` or the error's `reasonCode`, or `exception`), row count, elapsed milliseconds and correlation id (the request's `TraceIdentifier`, the same value REST ProblemDetails carry as `correlationId`). It carries no argument, token, claim or record text (ADR-015). This line is the latency source for the NFR measurements.
- **A10 refusals** log `sdap.auth.deny.mcp_connector_token` with the deny reason only (`McpConnectorTokenFilter`).
- **Host/Origin check** lines start `[MCP-ORIGIN]`. Each holds whether `Origin` was present, its value (capped at 200 characters), the `Host`, and the decision; never a token, the caller or any other header. In LogOnly there is one Information line per request (`wouldReject`, `wouldReason`). In Enforce there is a Warning per refusal (`refused (mcp.origin_not_allowed)` or `refused (mcp.host_not_allowed)`). Query: `traces | where message startswith '[MCP-ORIGIN]'`.
- **Not logged** on `/mcp/*`: the bearer token or its claim values, beyond the audit enrichment ADR-028 already requires.
- **Application Insights samples** some request rows (25 to 33 percent seen on dev), so a missing row is not proof a call did not happen.

## Integration Points

| Direction | Subsystem | Interface | Notes |
|---|---|---|---|
| Depends on | Decision slice | `IDecisionCapability`, `IDecisionLookupSearch`, `DecisionResultMapper` | Owned by the ontology project; the REST Signals routes call the same seam |
| Depends on | Auth | `AuthorizationModule` default workforce scheme; ADR-028 A10 | The A10 filter narrows the shared scheme without changing it |
| Depends on | Dataverse | `IDataverseUserClient` (OBO) through the capability | Tools never hold an app-only fallback |
| Consumed by | Microsoft 365 Copilot Chat and Cowork | The connector "Spaarke MCP" → `/mcp/legal-operations` | Registered once per tenant |
| Consumed by | Plugin package `spaarke` | Each skill calls the connector's tools, for example `spaarke-decisions` calls `spaarke_show_decisions` | Skills only; no connector in the package |

## Design Decisions

| Decision | Choice | Rationale | ADR |
|---|---|---|---|
| Where the server lives | Inside the BFF, one route per area | One backend for every client surface; no second service to deploy or secure | ADR-013, ADR-010 |
| Session mode | Stateless Streamable HTTP | Keeps `HttpContext` populated per call; no affinity or background work | ADR-001, ADR-052 |
| Token rule | Explicit A10 filter, not library defaults | The shared scheme accepts more than A10 allows | ADR-028 A10 |
| Connector sign-in | OAuth 2.0, Spaarke-tenant authority, confidential client | Entra SSO issues home-directory tokens that match no `systemuser`; the Developer Portal needs a secret | ADR-028 A10 |
| 401 challenge | Plain `Bearer` (and `invalid_token` on A10 refusals), no RFC 9728 metadata route | The federated connector works without discovery (Phase 0); a metadata route would be a second anonymous route | ADR-028 |
| DNS-rebinding guard | Host/Origin endpoint filter after authentication; no `Origin` passes; Enforce per environment after a LogOnly observation | The MCP transport requires `Origin` validation; Copilot calls server to server and sends no `Origin`; running after auth keeps `401` the answer to anonymous probes | ADR-028 A10 |
| Disabled state | Null-object catalog, 503 | A feature kill switch that cannot leave a dependency missing | ADR-032, ADR-018 |
| Errors | `isError` tool result with REST `reasonCode` | The model and widget can read and correct; a transport error shows as "connector failed" | ADR-019 |
| Writes | App-only, or a reversible write with a retry key from a closed list; server-enforced | The host's confirmation cannot be relied on | ADR-028 A10 |
| Model-visible output | Counts and slim rows; privileged items counted only | Record text must not reach the model | ADR-015 |
| AI-internal types | No tool injects a type from `Services/Ai/**` outside its public contracts; the route guard enforces it | Keeps the AI pipeline behind its facade | ADR-013 |

## Constraints

- **MUST** add a new product area as a new `/mcp/{area}` route on this host. **MUST NOT** build a second MCP server.
- **MUST** pass exactly `IHttpContextAccessor.HttpContext` to the capability and fail closed on a missing or unauthenticated caller. **MUST NOT** fall back to an app-only client.
- **MUST** keep the route stateless. **MUST NOT** add session state, background work or an SSE stream.
- **MUST** put `[Authorize]` (an allowed policy), an explicit `ReadOnly` and a title on every tool. **MUST** make any non-read-only tool app-only, unless it is a reversible write with a retry key that is named in `McpToolAuthorization.ModelCallableWrites`.
- **MUST NOT** register tools, prompts or resources by any route other than the catalog and the sanctioned widget collection in `McpModule`.
- **MUST NOT** log a token, claim value, argument or record text on `/mcp/*`.
- **MUST** keep every tool result under 64 KiB and every request under `McpEndpoints.MaxRequestBodyBytes` (48 MiB); a larger body gets `413` before any tool runs.
- **MUST** register the server once per tenant. **MUST NOT** also add an `agentConnectors` entry for the same URL in a plugin package.
- **MUST NOT** use the connector's Entra SSO option.
- **MUST** set `Mcp__OriginCheck__AllowedHosts__0..n` (every public host name of the BFF) and `Mcp__OriginCheck__Mode=Enforce` in every environment where `Mcp__Enabled` is true. **MUST NOT** put `*` in `AllowedHosts` or any browser origin in `AllowedOrigins` without a recorded reason.

## Related

- [`.claude/adr/ADR-028-spaarke-auth-architecture.md`](../../.claude/adr/ADR-028-spaarke-auth-architecture.md), Amendment A10: the connector auth plane.
- [`.claude/adr/ADR-013-ai-architecture.md`](../../.claude/adr/ADR-013-ai-architecture.md): placement and the AI facade.
- [`.claude/adr/ADR-015-ai-data-governance.md`](../../.claude/adr/ADR-015-ai-data-governance.md): no record text in logs or messages.
- [`.claude/adr/ADR-032-bff-nullobject-kill-switch.md`](../../.claude/adr/ADR-032-bff-nullobject-kill-switch.md): the kill switch.
- [`.claude/adr/ADR-016-ai-rate-limits.md`](../../.claude/adr/ADR-016-ai-rate-limits.md) and [`.claude/adr/ADR-019-problemdetails.md`](../../.claude/adr/ADR-019-problemdetails.md): rate limits and error shape.
- [`HOW-TO-ADD-AN-MCP-TOOL.md`](../guides/HOW-TO-ADD-AN-MCP-TOOL.md): add a tool or an area.
- [`SPAARKE-COPILOT-RECORDS-USER-GUIDE.md`](../guides/SPAARKE-COPILOT-RECORDS-USER-GUIDE.md): what users can do with matters and projects.
- [`SPAARKE-COPILOT-ASK-USER-GUIDE.md`](../guides/SPAARKE-COPILOT-ASK-USER-GUIDE.md): what users can ask for, and the limits.
- [`SPAARKE-COPILOT-CONNECTOR-RUNBOOK.md`](../guides/SPAARKE-COPILOT-CONNECTOR-RUNBOOK.md): register, verify, rotate, roll back.
- [`.claude/skills/mcp-tool-handler/SKILL.md`](../../.claude/skills/mcp-tool-handler/SKILL.md): the agent-facing rules.
- Project record: `projects/spaarkeai-mcp-bff-api-r1/` (`spec.md`, `notes/decisions.md`, `notes/phase0-results.md`).
