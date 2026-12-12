> ⚠️ STUB — senior engineer review pending

# NOTES — `agent-framework`

Project-specific commentary on `agent-framework`. Annotate from real Spaarke project experience; don't fabricate. Section structure:

- **§1. How this fits Spaarke's architecture** — when to reach for this, role/composition with other surfaces, what it replaces or composes with, preview/cost/licensing implications, decision criteria
- **§2. How we build with it** — manifest/code shape, auth wiring, gotchas, Spaarke divergence from canonical samples, code review checklist

Both sections required for "done"; honest TODOs are fine for what isn't yet known. When annotating, remove the `⚠️ STUB` banner above only after both §1 and §2 have substantive content (or honest TODOs).

Stub headings only. Substance comes from the Phase 4 senior engineer annotation pass. Do not fabricate guidance in this file; replace each `TODO` with project-specific commentary backed by reading the curated samples and tracing them against Spaarke code (`src/server/api/Sprk.Bff.Api/Services/Ai/`, ADR-013).

---

## 1. How this fits Spaarke's architecture

## Agent Framework's place in the Spaarke architecture

_TODO: Where Agent Framework fits in the BFF — server-side single-agent loops for event-driven or scheduled agent work, contrasted with the AI Tool Framework (`AiToolService` / `IAiToolHandler`) that fronts the streaming endpoints. Reference `AnalysisOrchestrationService.cs` and ADR-013._

## When to use Agent Framework vs. Foundry Agent Service

_TODO: In-process / ephemeral agent loops vs. durable, multi-day, HITL workflows. Decision rule keyed to: lifetime, durability, HITL gates, A2A composition needs._

## Intersection with Spaarke's `IAiToolHandler` (ADR-013)

_TODO: ADR-013 mandates the AI Tool Framework (`IAiToolHandler`, `AiToolService`) as the in-BFF tool-orchestration seam. Agent Framework tool definitions are a parallel surface — when an agent loop is appropriate, do tool implementations get wrapped or duplicated? Resolve the seam clearly so engineers don't end up with two parallel tool registries._

## Hosting model notes

_TODO: In-process via `InProcessExecution` for stateless requests; durable hosting via the `04-hosting/` samples (Azure Functions, Durable Tasks) for long-running. Placement is decided per workload under [ADR-052](../../docs/adr/ADR-052-workload-placement.md), which permits Durable Task in its own host, never inside the BFF (§7) — confirm whether Agent Framework durable hosting is in scope at all, or always defer durability to Foundry Agent Service._

---

## 2. How we build with it

## Tool definition idioms

_TODO: `[Description]`-attributed methods + `AIFunctionFactory.Create(...)` for the simple case; the `tools:` parameter on `.AsAIAgent(...)`. Note the type-safe binding and how parameters surface in the LLM tool schema._

## Streaming response handling

_TODO: Agent-level streaming (`RunStreamingAsync` over `AIAgent`) vs. workflow-level streaming (`InProcessExecution.RunStreamingAsync` + `WatchStreamAsync` consuming `WorkflowEvent` subclasses). Map to Spaarke's BFF streaming endpoints._

## OpenTelemetry wiring and Application Insights flow

_TODO: `.AsBuilder().UseOpenTelemetry(sourceName: ...).Build()` integration, source-name conventions, exporter setup (`AddAzureMonitorTraceExporter` from `APPLICATIONINSIGHTS_CONNECTION_STRING`). Note how this lines up with the existing OTel pipeline in `Sprk.Bff.Api` and the customer-tenant Application Insights story._

## Multi-agent handoff patterns

> ⚠️ REVIEW (2026-12-11 refresh): the curated Handoff sample changed upstream - agents now need a stable `Id` (`ChatClientAgentOptions`) so executor identity and checkpoints survive workflow reconstruction, and the run must be kicked with an explicit `TurnToken` after sending user input. Env vars are now `FOUNDRY_PROJECT_ENDPOINT` / `FOUNDRY_MODEL`. The `01-get-started/02_add_tools` sample is now a single-file app (`02_add_tools.cs`). Also: `docs/agents.md` and `docs/workflows.md` now point to the `/concepts/...` pages because the old `/agents/` and `/workflows/` pages became capability indexes.

_TODO: `AgentWorkflowBuilder.CreateHandoffBuilderWith(...)`, `WithHandoffs`, `EnableReturnToPrevious`. When (if ever) Spaarke needs in-process handoff workflows vs. delegating multi-agent composition to Foundry Agent Service._

## Gotchas to capture from real implementation

_TODO: Fill from first production use — credential choice in production (`ManagedIdentityCredential` over `DefaultAzureCredential` per the upstream warnings), package versions/prereleases, telemetry cardinality, cost of tool descriptions in prompt._
