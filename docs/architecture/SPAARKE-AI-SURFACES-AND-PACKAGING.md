# Spaarke AI Surfaces and Packaging Architecture

> **Last Updated**: 2026-12-23 (one Spaarke agent; server-side first drafts)
> **Read first**: [SPAARKE-AI-PLATFORM-MODEL.md](SPAARKE-AI-PLATFORM-MODEL.md) §0, the binding architecture. This page covers packaging per surface.
> **Purpose**: What Spaarke builds for each AI surface (Copilot Chat, Cowork, Word, declarative agents, Spaarke's own apps), and how one capability reaches all of them.

---

## Overview

Spaarke builds each AI capability **once**, in the BFF: a service, an engine, a JPS playbook, a profile. It then ships **thin packaging** for each place an attorney works. What decides the packaging is **who orchestrates the conversation**:
- **Microsoft Copilot** on its own (Chat, Cowork, Word);
- **Microsoft Copilot under Spaarke's instructions** (a declarative agent);
- **Spaarke itself** (the Console's chat, or a Spaarke runtime agent).

The user model **Ask / Do / Practice** says what the attorney wants. This document says what we build for each of the three.

| Intent | The attorney's words | Where it runs |
|---|---|---|
| **Ask** | "Help me understand" | Copilot Chat |
| **Do** | "Carry this out for me" | Copilot Cowork |
| **Practice** | "Do this the firm's way, correctly" | The Spaarke agent, or the Spaarke Console |

The key decision: **one MCP server in the BFF is the capability layer for every Microsoft host and every Spaarke agent.** Spaarke's own apps (Console, PCF, Office add-ins, External Access) keep calling BFF services over REST, or in process. They don't go through MCP.

This document replaces the April 2026 `M365-COPILOT-INTEGRATION-ARCHITECTURE.md`, which was removed on 2026-11-25. See [Legacy: the Spaarke AI agent](#legacy-the-spaarke-ai-agent-retired-2026-11-25) for what it described.

## What we build, by orchestrator

| Who orchestrates | Surfaces | What Spaarke ships | Intent | Billing |
|---|---|---|---|---|
| **Microsoft Copilot** | Chat, Cowork (incl. the Office-in-Copilot Word canvas), Word | **MCP connector tools** (tenant connector "Spaarke MCP") + **skills** in a **plugin package**. **No agent.** | Ask, Do | Chat: licence. Cowork: credits per step |
| **Microsoft Copilot, under Spaarke's instructions** | Chat, Word, Teams (`@Spaarke`) | **One coded declarative agent, "Spaarke"**, with its own MCP action. Practice areas are functions of it, filtered by the attorney's profile | Practice | Licence |
| **Spaarke** | Console chat (SprkChat); optionally a Spaarke runtime agent in Chat and Teams | Nothing new: the existing governed agent loop, JPS playbooks, confirmation gate and Decision Record | Practice, where the profile must be enforced in code | Spaarke's Azure OpenAI spend |

All three call the same BFF functions. An engine, its golden set and its output contract are written once; only the orchestrator and the packaging differ.

In **Cowork** a persona is its **skills + the attorney's profile**, because Cowork cannot run declarative agents yet. Home puts Chat and Cowork behind one composer, so the build generates both wrappers from one persona definition.

### Surface constraints that shape the packaging

The capability matrix was researched on 2026-11-23 and changes quickly; re-verify before relying on a cell. The full matrix, with sources, is on branch `work/specialist-legal-agents-r1`, in `projects/specialist-legal-agents-r1/notes/research/copilot-surfaces-post-ignite-2026-11-23.md`. The constraints that matter for packaging:

- **Declarative agents:** run in Chat, Word, Teams and classic Outlook, **not in Cowork** (Frontier preview only).
- **Skills (`SKILL.md`):** shared by Chat and Cowork. Word lists them but doesn't load them.
- **Python engine scripts:** run in Cowork (with `lxml`). Chat's sandbox lacks `lxml`. Word and Outlook can't run them. **So engines that must work everywhere live in the BFF, behind a tool.**
- **MCP Apps widgets:** render in Chat and Cowork, and in Word through a declarative agent.
- **Word:** a declarative agent can read and advise but can't edit. Tracked changes come from Microsoft's Word legal plugin, which Spaarke feeds with the attorney's exported positions as a Word playbook.

## Component Structure

| Component | Path | Responsibility |
|---|---|---|
| Capability (services, engines, playbooks) | `src/server/api/Sprk.Bff.Api/Services/` | The one implementation every surface reaches |
| MCP server | `src/server/api/Sprk.Bff.Api/Api/Mcp/` (`McpEndpoints.cs`, `McpToolAuthorization.cs`) | `/mcp/{area}` routes; tools are thin adapters over services, run as the caller. See [SPAARKE-MCP-SERVER-ARCHITECTURE.md](SPAARKE-MCP-SERVER-ARCHITECTURE.md) |
| MCP Apps widgets | `src/client/widgets/` (e.g. `spaarke-decisions/`) | In-conversation UI, served as MCP resources |
| Plugin package (skills) | `src/solutions/CopilotPlugins/spaarke/` | Skills-only Microsoft 365 app package. The connector is registered once per tenant, not inside the package |
| Spaarke runtime: agent loop | `Services/Ai/Chat/SprkChatAgentFactory.cs`, `Services/Ai/Chat/SideEffectGateAIFunction.cs`, `Services/Ai/Chat/Gate/ConfirmationPolicyEngine.cs`, `Api/Ai/ChatEndpoints.cs` | Governed multi-step tool loop with a confirmation gate; the Practice engine when Spaarke orchestrates |
| Spaarke runtime: playbooks | `Services/Ai/AnalysisOrchestrationService.cs`, `Services/Ai/Chat/SessionDispatchOrchestrator.cs` | JPS playbook execution and session dispatch |
| Work IQ seam | `Services/Ai/PublicContracts/IOrganizationalContextProvider.cs` | Where M365 organisational context plugs in for a runtime agent (no provider wired yet) |
| **Retired:** "Spaarke AI" agent | `src/solutions/CopilotAgent/` (deleted) | Retired 2026-11-25 (spaarkeai-mcp-bff-api-r2); Copilot reaches Spaarke through the Spaarke MCP connector (see Legacy below) |
| **Retired:** agent gateway | `src/server/api/Sprk.Bff.Api/Api/Agent/`, `infrastructure/bot-service/` | Removed 2026-11-25 with the agent |

## Data Flow

**Ask, in Copilot Chat (no agent):**
1. The attorney asks a question; Copilot picks a Spaarke tool from the connector's description and the tool descriptions.
2. Copilot calls `POST /mcp/{area}` with the attorney's token. The tool calls the BFF service on the attorney's behalf, under the same rules as the Console.
3. The tool returns text, structured content and, optionally, a widget; a write asks for approval on Copilot's card first.

**Practice, in the Spaarke agent:**
1. The attorney opens `@Spaarke`. The agent's instructions are the **same for every user** (one manifest).
2. The agent calls the function the attorney asked for. The **server** resolves that attorney's compiled profile (firm, role, person, matter) and applies it; the agent never fetches or applies it (D-A7, 2026-12-04).
3. The BFF applies the gates and records the run. Long work returns a run number, and the agent reports its status.

**Practice, in the Spaarke Console:**
1. SprkChat runs the governed loop in process. Tools are `AIFunction`s over the same services; there is no MCP hop.
2. A side effect suspends on the confirmation gate; the outcome is written to the Decision Record.

## Integration Points

| Direction | Subsystem | Interface | Notes |
|---|---|---|---|
| Depends on | MCP server | `/mcp/{area}` | Every Microsoft host and Spaarke agent reaches Spaarke here |
| Depends on | Auth | ADR-028 (A10 for MCP tokens) | Tools run as the caller; no app-only path from Copilot |
| Depends on | AI platform | [AI-ARCHITECTURE.md](AI-ARCHITECTURE.md), [chat-architecture.md](chat-architecture.md) | Playbooks, engines and the agent loop are the capability |
| Consumed by | Specialist legal agents | Functions on the one agent + skills | One archetype per practice area, held as profile data; the attorney profile tunes it |
| Consumed by | Intake pipeline | BFF services, not MCP | Email and form intake run server-side, with no Copilot in the loop |

## Design Decisions

| Decision | Choice | Rationale |
|---|---|---|
| How Copilot reaches Spaarke | **MCP**, not REST (OpenAPI plugins) | Copilot can call REST through an API plugin, but only inside a declarative agent. The no-agent routes (the tenant connector, Cowork plugin connectors) are MCP. Only MCP brings MCP Apps widgets, tool annotations that drive Copilot's approval cards, and a tool list served at run time (no app-package redeploy when a tool changes). The same server also serves any MCP client (Copilot Studio, Foundry, other vendors' agents) |
| Is MCP an extra layer? | No: an adapter, like a REST endpoint | Tools run inside the BFF and call the same services the REST routes call. No second HTTP hop, no second token exchange, one owner per business rule |
| Where REST stays | Spaarke's own apps, server-to-server work, webhooks, intake | No model in the loop, so MCP adds nothing |
| Connector granularity | **One server; one route and connector per product area** (`/mcp/legal-operations`, later `/mcp/patents`, …) | Copilot's tool choice degrades as one list grows; admins enable what was bought; one Connect per area |
| Per-agent connectors | **No** | An agent is configuration over shared functions; a per-agent connector would copy each function into every agent |
| When to create an agent | Only where Spaarke adds a **governed professional method** (playbook, profile, gates, verification). **There is one, "Spaarke"**; practice areas are functions of it (owner, 2026-12-23; platform model §6.1) | Data, search and CRUD are tools on the connector. A general "ask Spaarke" agent is an anti-pattern |
| Role (partner, associate) | A **profile setting**, not a separate agent | Avoids a catalogue of agents in the `@` picker |
| Personalisation | **Server-side profile**, applied by the server and versioned per run | A declarative agent's manifest is shared by all users and capped at 8,000 characters of instructions |
| Long-form drafting (e.g. patent applications) | **A server workflow produces the first complete draft**; the attorney starts it from Copilot and refines the result in Word or Cowork (owner, 2026-12-23; replaces the 2026-11-25 choice of Cowork or an agent session) | The steps, the attorney's rules, the prior-art record and the review must happen every time and be provable. Cowork and Word are good at editing with a person |
| Legacy "Spaarke AI" agent | **Removed now** (owner, 2026-11-25): tenant registration first, then code and bot infrastructure in mcp-r2 | It isn't needed in the interim, and running it beside the new MCP tools risks the same request being answered twice. Its 28 REST functions are the Ask tool checklist for MCP |
| Document grounding | Copilot **does not ground directly on SharePoint Embedded content**; documents reach Copilot only through BFF tools with per-record authorization | Carried forward from the April 2026 design; keeps Spaarke's access rules the only path to content. The April design relied on containers being non-discoverable; no code in the repo sets that, so confirm the container-type setting before relying on it |

### Decision order for a new AI capability

1. Does Microsoft own the function? Then feed it Spaarke content (positions, data); don't compete.
2. Is the outcome an answer? Make it a **tool** (and a skill if it needs a procedure). → Ask
3. Is it delegated multi-step work? Make it **skills + tools**. → Do
4. Must it follow a prescribed method? Make it a **function of the Spaarke agent**, backed by a server workflow. → Practice
5. Does it need control that Copilot's orchestrator can't give (profile enforced in code, state, gates)? Use the **Spaarke runtime**.
6. Is it only search or CRUD? It is **not an agent**.

## Constraints

- **MUST**: implement a capability once, in BFF services; MCP tools, `AIFunction`s and REST endpoints are adapters over it.
- **MUST**: expose Spaarke to Microsoft hosts and Spaarke agents through the one MCP server, as a tool on the right `/mcp/{area}` route.
- **MUST NOT**: add a second MCP server, a per-agent connector, or a new OpenAPI plugin action for Copilot.
- **MUST NOT**: create an agent to expose data, search or CRUD, or a second agent for a practice area, role or person.
- **MUST**: load per-user behaviour from the server-side profile, not from per-user agent manifests.
- **MUST**: put engines that must run on every surface in the BFF; a Cowork-only Python engine is acceptable only for the file-based accelerator tiers.
- **MUST NOT**: route Spaarke's own apps or server-side intake through MCP.

## Legacy: the Spaarke AI agent (retired 2026-11-25)

The first Copilot integration (project `ai-m365-copilot-integration`, April 2026) was documented in `M365-COPILOT-INTEGRATION-ARCHITECTURE.md`. That document was removed on 2026-11-25; its full text is in git history. In brief:

- **Agent.** "Spaarke AI" (`src/solutions/CopilotAgent/`) was a general declarative agent: a manifest with instructions and conversation starters, an API plugin with 28 functions, an OpenAPI spec over existing BFF REST routes, delegated OAuth, and 10 Adaptive Card templates.
- **Gateway.** `Api/Agent/` added `/api/agent/*` (message, playbooks, run-playbook, status) with these services:
  - an OBO token service (Graph and Dataverse);
  - conversation-session mapping and a card formatter;
  - playbook invocation and email drafting;
  - Analysis Workspace hand-off links;
  - an async job tracker.

  `infrastructure/bot-service/` provisioned an Azure Bot. Its `ActivityHandler` was never registered, so no live Bot channel existed.
- **What carried forward:**
  - tools are thin adapters over existing services;
  - Copilot never grounds directly on SPE (Design Decisions);
  - long-running work hands off to the Analysis Workspace by deep link;
  - Copilot serves general questions while the Console serves deep analysis (now the orchestrator table above).
- **What replaced it:** MCP tools on the Spaarke server, without a general agent. The function-by-function disposition is in `projects/spaarkeai-mcp-bff-api-r2/design.md` §3 (branch `work/spaarkeai-mcp-bff-api-r2`).

## Related

- [SPAARKE-MCP-SERVER-ARCHITECTURE.md](SPAARKE-MCP-SERVER-ARCHITECTURE.md): the server, auth and tools
- [chat-architecture.md](chat-architecture.md): SprkChat, the Spaarke runtime
- [ASSISTANT-SURFACE-LAUNCH-MECHANISM.md](ASSISTANT-SURFACE-LAUNCH-MECHANISM.md): surfaces inside Spaarke's own apps
- [ADR-028](../../.claude/adr/ADR-028-spaarke-auth-architecture.md): auth
- Program design (on branch `work/specialist-legal-agents-r1`): `projects/specialist-legal-agents-r1/design.md` §0.5, §3.9–§3.12
