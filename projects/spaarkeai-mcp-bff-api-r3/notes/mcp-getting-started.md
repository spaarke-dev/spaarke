# Getting started: the Spaarke MCP projects (r1, r2) — context for mcp-r3

> Written 2026-12-11 by the mcp-r2 session for the new project `spaarkeai-mcp-bff-api-r3` (mcp-r3). It points at the sources and does not replace them: where this file and the code disagree, the code wins (root `CLAUDE.md` §2).
> Paths are relative to the repo root unless they name a worktree.

## 1. What exists

Spaarke for Microsoft 365 Copilot (the Copilot connector "Spaarke MCP") is one MCP server inside the BFF:
- **Route:** `/mcp/legal-operations`. There is one route and one connector; that is the owner's decision Q2, so routing misses are fixed in tool descriptions, never by a second route.
- **Hosts:** Copilot Chat and Cowork call it as the signed-in user.

| Project | What it delivered | Where its record is |
|---|---|---|
| **spaarkeai-mcp-bff-api-r1** (mcp-r1) | The MCP host in the BFF; the Decide lane and Decision wizard (`spaarke_show_decisions` and the other decision tools, `ui://spaarke/decisions.html`); the shared widget transport; the conformance host | `projects/spaarkeai-mcp-bff-api-r1/` |
| **spaarkeai-mcp-bff-api-r2** (mcp-r2) | Retired the legacy "Spaarke AI" declarative agent and `/api/agent/*`. Added the Ask tools: search, documents, playbooks and runs, analysis, tasks, portfolio, Daily Briefing, matter AI summary, matter finance, email compose and send. Also durable playbook run records, four more widgets, the routing eval, and dev E2E | worktree `C:\code_files\spaarke-wt-spaarkeai-mcp-bff-api-r2`, `projects/spaarkeai-mcp-bff-api-r2/` (34 of 38 tasks done; 019, 029, 039 browser parts and 090 wrap-up open) |
| **spaarkeai-mcp-bff-api-r3** (mcp-r3, this project) | Create, read and update tools for Spaarke records (design stage) | `C:\code_files\spaarke-wt-spaarkeai-mcp-bff-api-r3`, branch `work/spaarkeai-mcp-bff-api-r3` |

r2 owns `Api/Mcp/**`, `McpModule`, `McpToolCatalog`, the MCP ledger, the conformance host and the widget build files **until its 090 wrap-up**. Until then, coordinate any r3 edit there with the mcp-r2 session.

## 2. Code map (master)

| Piece | Path |
|---|---|
| Host, endpoints, options, Origin check | `src/server/api/Sprk.Bff.Api/Api/Mcp/McpEndpoints.cs`, `McpOptions.cs`, `McpOriginCheckFilter.cs` |
| Tool discovery (attribute scan; the only way to register a tool) | `Api/Mcp/McpToolCatalog.cs` |
| Result and error helpers (`isError` + reason code) | `Api/Mcp/McpToolResults.cs`, `McpText.cs` |
| Idempotency keys for writes | `Api/Mcp/McpIdempotency.cs` |
| 30 s budget, then start + status (`{runId, status, consoleLink}`) | `Api/Mcp/McpLongRunning.cs` |
| MCP authorization rules: which tokens `/mcp/{area}` accepts, what every tool must declare (r1 FR-02/FR-07, ADR-028 A10). Tools read the caller from `HttpContext` via `IHttpContextAccessor` | `Api/Mcp/McpToolAuthorization.cs` |
| Tool area tag `[McpArea(McpEndpoints.LegalOperationsArea)]` | `Api/Mcp/McpToolCatalog.cs:16` |
| Tools, by area | `Api/Mcp/LegalOperations/{Analysis,Briefing,Decisions,Documents,Email,Finance,MatterSummary,Playbooks,Portfolio,Search,Tasks}/` |
| Reference write tools to copy | `LegalOperations/Tasks/CreateTaskTool.cs`, `Tasks/CompleteTaskTool.cs`, `Decisions/CompleteDecisionTool.cs` |
| MCP authorization ledger (ArchTests; updated in the same diff as a tool) | `tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.Mcp*.cs` (one file per area) |
| Conformance host (stays green with every tool registered, NFR-08) | `tests/integration/Mcp.Conformance.Host/` |
| Widgets (MCP Apps, Fluent v9, one Console component each, shared transport) | `src/client/widgets/{spaarke-decisions,spaarke-briefing,spaarke-search-results,spaarke-email-compose,spaarke-playbook-run,shared}/` |
| Widget bundle gate | each widget's `scripts/check-bundle-size.mjs` (target < 1 MB, 3 MB ceiling) |
| Copilot package (manifest + skills) | `src/solutions/CopilotPlugins/spaarke/` (skills: `spaarke-briefing`, `spaarke-decisions`, `spaarke-email`, `spaarke-tasks`; package 1.2.0 on dev) |

Write tools in Copilot today:
- `spaarke_create_task` and `spaarke_complete_task`;
- `spaarke_run_playbook` and `spaarke_start_analysis`;
- `spaarke_compose_email`, then `spaarke_send_email`, which is app-only (the user presses Send in the widget);
- through the Decision wizard, "create-budget" and "assign-task" (`Services/Signals/Actions/DecisionActionCatalog.cs`).

**No tool creates or updates a matter, project, contact or organization.**

## 3. Read these first

- `docs/guides/HOW-TO-ADD-AN-MCP-TOOL.md`, the recipe; and the `mcp-tool-handler` skill.
- `docs/architecture/SPAARKE-MCP-SERVER-ARCHITECTURE.md` and `docs/architecture/SPAARKE-AI-SURFACES-AND-PACKAGING.md`.
- `widget-design` skill, plus `fluent-v9-component` for widget work.
- `.claude/constraints/copilot-tenant.md`: rules R1–R8. Register the row before any upload; the owner makes every admin-portal change.
- `.claude/constraints/bff-extensions.md`, root `CLAUDE.md` §10 and §11: placement, publish size and CVE checks, component justification, hot-path declaration.
- `docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md` and ADR-002: no plugins; one server-side owner per invariant; wizards preview only; security fails closed.
- r2's operating manual, `C:\code_files\spaarke-wt-spaarkeai-mcp-bff-api-r2\projects\spaarkeai-mcp-bff-api-r2\CLAUDE.md` §2 and §6, has the binding rules and gotchas that r3 inherits.

## 4. Binding rules r3 inherits (r1/r2 spec; ADR-015, 019, 028 A10, 032)

1. **Thin adapter.** Each tool wraps the service or capability its REST route uses, run as the caller. A null or unauthenticated caller gets `isError UserContextRequired`; there is never an app-only fallback.
2. **No copied checks.** Never copy authorization checks into a tool; call the shared method the REST route uses.
3. **Tool metadata.** Every tool carries:
   - `[McpArea(McpEndpoints.LegalOperationsArea)]`;
   - explicit `readOnlyHint`, `destructiveHint` and `idempotentHint`;
   - a title;
   - a "Use for / not for" description of at most 1,024 characters.
4. **Errors.** Errors are `isError` results with the REST `reasonCode`, never transport errors (ADR-019).
5. **Time.** Every tool answers within 30 s; longer work starts, then reports status. The only exception is `send_email`, which may take 5 minutes (D-040-3).
6. **Writes.**
   - Reversible writes are model-callable, validated by the server, and take an idempotency key.
   - Irreversible actions are app-only and need a user action in a widget.
   - Nothing relies on the host's consent prompt (NFR-06). In practice, Chat shows "Allow once" and Cowork shows "Approve" before every write; the server checks anyway.
7. **Output.** Model-visible output is minimal: summaries and slim rows. Detail goes to widgets through app-only tools. Privileged or secured fields never appear (NFR-07). Every result stays under 64 KiB at realistic maxima (NFR-02).
8. **Logs.** Logs carry only the tool name, latency, row count, outcome or reason code and correlation id. Never tokens, names, emails, UPNs, query text, bodies or document content. `oid`/`tid` are allowed as opaque ids (NFR-05).
9. **Ledger.** The ledger entry lands in the same diff as the tool, and the conformance host stays green.
10. **Kill switch.** `Mcp:Enabled=false` still turns off every tool and widget (ADR-032, NFR-10).
11. **"Playbook".** Qualify "playbook" in user-facing text: JPS playbook versus a legal or contract-review playbook (D-209).

## 5. Routing eval: the gate for any new tool

- **Method:** `projects/spaarkeai-mcp-bff-api-r2/notes/routing-eval-summary.md` (runs C–H) and `routing-eval-C.md` (prompt rows).
  - Bar (FR-17): each tool picked in 7 of 8 prompts (≥ 80%); controls go elsewhere in at least 11 of 12 (≤ 10% false picks).
  - Run in Copilot Chat, a new chat per row, with Dataverse off and Spaarke on.
  - Read tools are scored from App Insights "MCP tool … completed" lines; write tools are scored from the consent prompt.
- **Owner-accepted known limits (D-041-close):**
  - Prompts that name neither Spaarke nor a matter go to Copilot's own Microsoft 365 features (email drafts, briefing, task lists, file search).
  - `run_playbook` asks which playbook to use when the prompt names none.
  - User guidance: say "in Spaarke" or "from Spaarke".
- **Lesson:** every new model-visible tool can change picks for the existing 19. Budget a routing re-run in every phase that adds or renames a tool, or changes a description.

## 6. Dev environment and live actions

| Action | Rule |
|---|---|
| Dev BFF deploy | Only through the **uac-r2** session, with the owner's go for that exact SHA, using `bff-deploy` / `scripts/Deploy-BffApi.ps1`. Never raw `az webapp deploy`. Dev on 2026-12-11 is candidate 78, plain master `a8eaba0ae6` |
| Dataverse schema or seed on dev | Owner's explicit go at that step |
| App Service setting or restart | Owner's go |
| Tenant, Registry, Entra, Key Vault | The owner's own actions (root §9) |
| Copilot package upload | `copilot-tenant.md` R1–R8 |
| Copilot browser tests | The built-in browser pane, tab "seed". Use viewport 1280×900, or the sidebar collapses. Find the consent button by text ("Allow once" in Chat, "Approve" in Cowork) and click it by ref. Press it only with the owner's go, and only on the test matter **MCP-R2-049-TEST** |
| App Insights | PowerShell, `az monitor app-insights query --app 6a76b012-46d9-412f-b4ab-4905658a9559 --offset …`, single-quoted KQL literals (Git Bash breaks the query) |

## 7. Gotchas worth knowing before design

- Copilot follow-up turns can stall host-side for minutes with no BFF request (F-043-3). If App Insights shows no call, it isn't a Spaarke fault.
- Chat has no address for the user ("email to me" leaves To empty, F-043-1); Cowork fills it.
- The run tools now carry consolidation-r1's rules, from #4074, #4086, #4096 and #4124:
  - typed run arguments; wrong ones get a 400 `playbook.arguments.invalid`;
  - FR-15 readers of run rows;
  - `sprk_onbehalfofuser` with `onBehalfOfScope`;
  - six writer-only `sprk_playbookrun` columns in `RecordTableRules`.
  - mcp-r2 agreed the answers recorded as D-063-consolidation. Any PR that touches `RunPlaybookTool`, its tests or the MCP ledger is announced to the run-tool owner first.
- `RecordTableRules` (`Services/RecordCreation/RecordTableRules.cs`) is the one registry for create, writer-only and fixed-after-create rules. The Console assistant's generic record handlers (`Services/Ai/Handlers/Dataverse*Handler.cs`) already consult it. r3 should extend it, not fork it.
- Keep the shared files and processes aligned: before changing an engine, schema or shared rule, notify every consumer and consolidation-r1, and land changes in an agreed order.

## 8. Who to coordinate with

| Session or project | About |
|---|---|
| **uac-r2** (unified-access-control-r2) | Reviews every caller-path diff; runs the dev deploy gate |
| **mcp-r2** (spaarkeai-mcp-bff-api-r2) | Owns `Api/Mcp/**` and the ledger until its wrap-up; the routing-eval method |
| **consolidation-r1** (spaarke-ai-platform-consolidation-r1) | One write path for AI runs, run records, `RecordTableRules` columns it made writer-only |
| Field-mapping owners | `RecordTableRules`, field mapping on create (`docs/architecture/SPAARKE-FIELD-MAPPING-FRAMEWORK.md`) |
| **ontology-platform-r1** | Product terms; terminology changes start only in `projects/spaarke-ontology-platform-r1/notes/ontology-component-model.md` §3 |
| **specialist-legal-agents-r1** | Future routes (`/mcp/patents`) on the same host |
| **ebilling-r1** | No invoice review or approval in Copilot (EB-D-194) |

## 9. Project process

The owner reviews `design.md`, then this project goes through:
1. `/design-to-spec`;
2. `/project-pipeline`, which creates the tasks and registers the project on Board #2;
3. task execution through `task-execute`.

Per-task gates: rigor level, code review and adr-check, publish-size delta against a fresh master build, CVE check, the ledger, and the routing eval where tools change.
