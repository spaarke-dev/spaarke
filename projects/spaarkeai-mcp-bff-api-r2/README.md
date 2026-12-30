# Spaarke MCP r2: Ask tool parity and retiring the Spaarke AI agent (`spaarkeai-mcp-bff-api-r2`)

> **Portfolio**: [Project #3150](https://github.com/spaarke-dev/spaarke/issues/3150) · Epic: [#421](https://github.com/spaarke-dev/spaarke/issues/421) · [Portfolio board view](https://github.com/users/spaarke-dev/projects/2)
> **Status:** Complete (2026-12-30). Built 2026-11-25 to 2026-12-10; live checks and fixes to 2026-12-30. Live on dev; production is the owner's go.
> **Branch:** `work/spaarkeai-mcp-bff-api-r2` · **Worktree:** `C:/code_files/spaarke-wt-spaarkeai-mcp-bff-api-r2`
> **Builds on:** `spaarkeai-mcp-bff-api-r1` (the MCP server in the BFF).

## Quick Links

| File | Purpose |
|---|---|
| [plan.md](plan.md) | Implementation plan, discovered resources, risks |
| [tasks/TASK-INDEX.md](tasks/TASK-INDEX.md) | Task registry, dependencies, parallel waves |
| [spec.md](spec.md) | AI implementation specification (18 FRs, 10 NFRs) |
| [design.md](design.md) | Design v0.3: inventory, dispositions, decisions |
| [CLAUDE.md](CLAUDE.md) | Project operating manual |
| [current-task.md](current-task.md) | Current state and next action |
| [notes/legacy-agent-inventory-2026-11-25.md](notes/legacy-agent-inventory-2026-11-25.md) | Code inventory of the 28 legacy functions (file:line) |
| [notes/reuse-scan.md](notes/reuse-scan.md) | Reuse scan cited by every §11 justification |

## Overview

The legacy "Spaarke AI" Copilot agent exposes 28 functions through an OpenAPI plugin, usable only inside `@Spaarke AI`. This project removes it now and moves the functions that still earn their place to MCP tools on the Spaarke server (`/mcp/legal-operations`), so they work in plain Copilot Chat and Cowork: search, documents, playbooks and runs, analysis, tasks, portfolio, the Daily Briefing, matter summaries, matter finance and email, plus three widgets that reuse Console components.

## Problem Statement

Copilot users reach Spaarke today only through r1's five decision tools, or through the legacy declarative agent, which works only when the user invokes `@Spaarke AI`. Running both risks the same request being answered twice, and the agent's gateway duplicates routes the BFF already owns.

## Proposed Solution

- Delete the legacy agent's code, gateway, bot infrastructure, CI, tests and docs (tenant steps E1/E2 are the owner's).
- Add about 19 MCP tools as thin adapters over the services the REST routes use, run as the caller, with REST-equal results and refusals.
- Persist playbook run status in Dataverse, add a 30 s start-then-status pattern, and prove caller scope for events and record search.
- Add Daily Briefing, search results and email compose widgets, each one Console component behind a data seam on a shared widget MCP transport; send email is app-only.

## Scope

**In scope:** legacy agent removal; tools for search, documents, playbooks, playbook runs, analysis, tasks, portfolio, Daily Briefing, matter summary, matter finance, email; durable run status; long-running pattern; caller-scope proofs; three widgets; routing eval at ≈10, ≈15 and all tools; Dataverse MCP admin guidance and research re-check.

**Out of scope:** practice-area agents and the attorney profile; invoice review/approval in Copilot; intake by email/forms; a second MCP route, server or connector; summarising uploaded files; the agent's chat loop, duplicate playbook routes and identity functions; Dataverse's built-in MCP for end users; Outlook as a host; tenant and admin actions.

## Graduation Criteria

Checked at close, 2026-12-30.

- [x] The legacy agent's code, gateway, bot infrastructure, CI, tests and docs are gone. The remaining text matches are history notes and the control plane's own app id ([#3173](https://github.com/spaarke-dev/spaarke/issues/3173)). *Not as written:* the dev probe of `/api/agent/message` answers 401 without a token, because sign-in is checked before the route.
- [x] Each FR-02 to FR-12 tool returns REST-equal results and refuses what REST refuses (parity and must-not-leak tests). *Not as written:* the dev end-to-end run used the owner's account, not the test user (`notes/e2e-dev.md`).
- [x] A playbook run's status survives a BFF restart (dev restart check, `notes/deploy-dev-049.md`).
- [x] The model cannot send email; the user can from the widget, and the email is archived to the matter with its attachments.
- [x] The briefing, search results and email compose widgets, and the playbook run widget added later, render in Chat and Cowork, light and dark. The Console's own uses pass their tests.
- [x] Routing: no false call in 12 control prompts. Every tool reaches 80% or has an owner-recorded limit: `compose_email`, `get_briefing`, `list_tasks` and `search_documents` when the prompt does not say Spaarke, and `run_playbook` when it names no playbook. *Not as written:* the 10-tool and 15-tool runs were not done separately; the runs covered all tools (`notes/routing-eval-summary.md`).
- [ ] **Partly met:** latency and size. Every result is under 64 KiB. Latency was read from real dev calls, not 50 calls per tool, and four tools had no calls in that window. The owner set the briefing its own bound of 20 s. Document search was under 5 s in the last 12-call check (2026-12-06), but one later call with 46 hits took 7.2 s. One bound is still open: the first `spaarke_run_playbook` start after an idle period takes about 6.6 s against 5 s ([#3716](https://github.com/spaarke-dev/spaarke/issues/3716); 2.9 s warm).
- [x] The MCP conformance suite passes in CI with every tool registered.
- [x] The Dataverse MCP admin paragraph is merged and the platform facts are re-verified with dated sources.
