# Spaarke AI Platform Model — one platform, several orchestrators

> **Status**: The binding reference for how Spaarke AI capabilities are structured. Owner-directed principles, 2026-12-04; §0 and §6 revised on the owner's direction and approved by the owner on 2026-12-23. Every AI project, current or future, follows this page; a project that needs to differ says so in its `design.md` ("ADR Tensions") and asks the owner. Companion to the canonical design, [`SPAARKE-AI-ARCHITECTURE-AND-COMPONENT-DESIGN.md`](SPAARKE-AI-ARCHITECTURE-AND-COMPONENT-DESIGN.md). That document defines the components; this one says how surfaces, orchestrators and projects must use them.
> **Source**: the owner's points in the specialist-legal-agents-r1 session, 2026-12-04, recorded in `projects/specialist-legal-agents-r1/notes/decisions.md`, and the four-part code review of origin/master `b222fcc4e3` in `projects/specialist-legal-agents-r1/notes/ai-component-assessment-2026-12-04/` (on branch `work/specialist-legal-agents-r1`).
> **Code wins.** Where this page and the code disagree, the code is right and this page is fixed (root `CLAUDE.md` §2). Terms are the ontology's (`projects/spaarke-ontology-platform-r1/notes/ontology-component-model.md` §3); this page adds none.

## 0. The architecture on one page (read this first)

**Copilot runs the conversation. Spaarke does the work.**

| Layer | Owns | Does not own | Built as |
|---|---|---|---|
| **1. Conversation** | Understanding the request, picking a tool, collecting inputs, showing results, refining text with the attorney | Rules, positions, prompts, steps that must happen, any claim that something ran | One Spaarke plugin: one agent, plus skills for Chat and Cowork (§6) |
| **2. Tools** | A thin, authorized door to each capability, run as the signed-in user | Business logic | MCP tools on the one Spaarke server. Work over 30 seconds starts a run and returns a run number. One exception: `spaarke_send_email` may take up to 5 minutes in one call, because a send cannot be undone and may carry many attachments (owner, 2026-12-02) |
| **3. Workflow** | The order of steps, waits, attorney decisions, resuming, the result | Prompts and standards | A coded workflow on one of the hosts in §0.2 |
| **4. AI steps** | One bounded task each: read, compare, draft, review | Deciding what happens next | A prompted Action, run by `ActionRunner`, with a declared output |
| **5. Shared services** | Search, profiles and positions, templates, engines, external sources, the run record | — | One implementation each, behind a facade |

**The test for any step.** If it must always happen, must follow the attorney's rules, or must be provable later, it belongs in layers 3 to 5. Evidence: in the 2026-12 pilot Copilot skipped the tool but presented the answer as Spaarke's in 42 of 127 sends (§2).

### 0.1 "Multi-agent" in Spaarke

The specialists are **server-side roles inside a workflow**, not separate Copilot agents. A patent draft, for example, uses a disclosure analyst, a prior-art analyst, a drafter and an independent reviewer. Each is one or more Actions with its own instructions, knowledge, model tier and output contract.
- The workflow, in code, decides the order. Specialists never call each other and never choose the next step.
- A reviewer step gets the draft and the standard, not the drafter's reasoning, so that its review is independent.
- Every step's result is stored by reference on the run, so a run can stop, wait and resume without repeating an AI step.

### 0.2 Where the work runs

| Shape of the work | Host | State on 2026-12-23 |
|---|---|---|
| Finishes inside the request | The BFF, in the request | Live |
| Steps one after another, with waits of any length (approval, engine job) | The **BFF durable runner** | Live for intake only; made general by consolidation-r1 task 063 |
| Many AI steps in parallel, then joined; durable timers; volume above the runner's cap | **Durable Task**, in its own host | Not built. Defined in `projects/spaarke-durable-workflow-host-r1/design.md` |
| One heavy, checkpointed batch, or a custom runtime such as the Python document engines | A **Container Apps Job** | Live for the redline engines on dev; chosen for the rules engine's docket build and impact preview (owner, 2026-12-23) |

ADR-052 states the placement rule in full. A new workflow starts on the BFF runner unless its shape rules that out.

### 0.3 What is configured in Dataverse

Spaarke's agents are configured as data. The Copilot agent's own file holds only its short instructions and conversation starters.

| Question | Table | State |
|---|---|---|
| Whose rules apply (firm, role, person, matter), and which tools may this person see? | `sprk_agentprofile` + `sprk_agentprofileversion` (versioned, written only by the server) | On dev; in contracts-r2's PR, not on master |
| What does one AI step do? | `sprk_analysisaction` | Live |
| How is a capability invoked and gated? | `sprk_playbookconsumer` (a Binding) | Live |
| Which tools, skills and knowledge can a step use? | `sprk_analysistool`, `sprk_analysisskill`, `sprk_analysisknowledge` | Live |
| What voice does the Console assistant open with? | `sprk_aipersona` | Live |
| What ran, for whom, under which profile version? | `sprk_playbookrun` | Live; profile columns arrive with contracts-r2 |
| Where is a waiting workflow up to? | `sprk_processingjob` | Live for intake |
| Which technical specialty is this (for example semiconductors)? | `sprk_technologyarea` | On dev only: empty, not in source control |

**Not in Dataverse:** the order of a workflow's steps. That is code. Orchestration declared in data was tried and did not work (§4).

### 0.4 Adding a specialty (contracts first, patents second)

1. **Content first:** standards, positions, output contracts and test cases, reviewed by an attorney in that field.
2. **Profile:** a practice key and positions in the profile tables. No new tables.
3. **Steps:** Actions with Bindings. Reuse an existing one before adding one.
4. **Workflow:** a coded workflow under the durable contract, with its host declared.
5. **Tools:** a start tool where the shared start pattern does not fit, reusing the shared status and result pattern. Tell the MCP server's owner first.
6. **Conversation:** a conversation starter on the one Spaarke agent, and a skill for Cowork.
7. **Proof:** the test cases pass for two attorney profiles, and routing is measured with the new functions present.

A specialty never adds its own agent, plugin, connector, run table, workflow host or copy of a shared service.

**Example: a patent application.** The attorney asks in Copilot → a tool starts the run and returns its number → the server reads the disclosure and compares it with the firm's own documents → **the attorney approves the search terms** → prior-art search → analysis → drafting into the customer's template → independent review → **attorney decision** → saved to the matter → the attorney refines it in Word or Cowork. This replaces the 2026-11-25 rule that long drafting runs in Cowork: the server now produces the complete first draft, and Cowork and Word are where it is refined.

### 0.5 External sources (prior art, case law, registries)

- One facade per kind of source, with the provider behind it, so that a provider can be replaced without touching a workflow.
- The server calls the provider directly. An MCP server is for a model that picks its own tools; a fixed workflow step does not need one.
- **A query is a disclosure.** Search terms for an unfiled invention are confidential. The attorney approves them, they never carry client or matter names, and logs hold only their length and the result count (ADR-015).
- Use official sources and their terms. No scraping of search sites. Patent sources: `projects/spaarke-ai-platform-consolidation-r1/notes/patent-prior-art-integration.md`.
- Every result keeps its source, its identifier and the retrieval date. A source that is unavailable is reported as unavailable, never filled in by the model.

## 1. The rule in one paragraph

Spaarke has **one AI platform**. Different **orchestrators** may drive it: Microsoft Copilot (chat, Word review and drafting, Cowork), the Spaarke engine (intake and the specialist agents' automated processes), and the Spaarke Assistant (the Console, mainly Compose). Orchestrators may differ. **Everything below them is one set**: Actions, Bindings, coded workflows, facades, the NDA and other standards, retrieval, document profiling, the profile and positions, and the run record. An orchestrator owns sequencing, state, waits and identity. It never owns a prompt, a standard, an output schema or a retrieval call.

```
 SURFACES        Copilot / Teams · Cowork · Word · Console (Assistant, Compose) · model-driven app ·
                 code pages · PCF controls · SPA (partners) · inbound email
                         │
 ORCHESTRATORS   Copilot (picks a tool) · Assistant agent turn · Binding dispatch (click/event) ·
                 coded workflows · intake stage runner · (legacy: node-graph engine, §4)
                         │   may differ — sequencing, state, waits, identity
 ─────────────────────── ▼ ──────────────────────────────── ONE SET BELOW THIS LINE ──────────
 CAPABILITIES    Actions (`sprk_analysisaction`, run by ActionRunner) · Bindings (`sprk_playbookconsumer`) ·
                 coded workflows (`ICodedWorkflow`) · the PublicContracts facades (I*Ai)
 SHARED SERVICES semantic search · record matching · similar documents · document profiling ·
                 standards (one per agreement type) · profile and positions · the run record ·
                 the confirmation gate
```

## 2. Rules a chat orchestrator cannot be trusted to apply

The G1 pilot (specialist-legal-agents-r1, 2026-12) showed Copilot skipping tool calls on repeated requests, ignoring a skill that told it to call every time, and claiming it had applied a profile it never fetched. So:

- **Copilot chooses which tool to call; Spaarke decides what the tool does.** Anything that must hold is enforced inside the Spaarke capability, never in a skill or instruction text. That covers attorney positions, the firm standard, the floor a personal override may not go below, access trimming and approval gates.
- The capability resolves the caller's profile and positions **on the server** from the caller's identity (or from the explicit "on behalf of" input for automated runs, §5). It never accepts them as model-supplied arguments.
- A result that depends on rules carries provenance the server writes: which standard and profile version ran, and the run record id. A model's own claim of provenance is never evidence.

## 3. Surfaces by persona

| Persona | Primary surface | Notes |
|---|---|---|
| Workforce users who don't use the model-driven app | **Copilot and Teams** | Spaarke data and components arrive as MCP tools and MCP visuals (Worklist, decision wizard, search results). This pattern is extended as these personas need it |
| Model-driven app users | The app, its code pages and PCF controls, plus Copilot | A component rendered in both places is one React component over one BFF endpoint |
| Chat where Copilot cannot reach Spaarke | **The Assistant** | Limited to the Console, mainly Compose. New Assistant use cases need a stated reason Copilot can't serve them |
| Partners and external contacts | **The SPA** | Not targeted through Copilot |
| No person (email, schedule, event) | The Spaarke engine (intake, scheduler) | Same capabilities as the interactive doors |

Whatever the surface, a capability is reached through the same component. Today several are not (issue #3664): document search (`ISemanticSearchService` vs `IRagService`), record lookup (records index vs Dataverse search) and briefing (`DailyBriefingCompositeService` vs `BriefingService`).

## 4. "Playbook": what it is, and what it is not

This is the most repeated confusion in the project history, so it gets its own section.

**The playbook concept is current.** A playbook is "the artifact that describes how a legal procedure or protocol is carried out" (ontology D-209, owner 2026-11-06). It is how Spaarke organises AI work. It is carried out with the **Action model**:

| You mean… | It is built as | Where |
|---|---|---|
| The method: positions, steps, model wording, fallbacks, escalation | **Playbook content** (D-209). The firm master is an Internal Standard (D-175) | Dataverse and the playbook formats the ontology lists |
| One AI step | A **prompted Action** (`sprk_analysisaction`), run by `ActionRunner` | canonical doc §4.2, §6.1 |
| Several steps | A **coded workflow** (`ICodedWorkflow`) whose steps read their prompts from Action rows. This is the "playbook" of product language | canonical doc §4.2 |
| How a capability is invoked and gated | A **Binding** (`sprk_playbookconsumer`, legacy table name) | canonical doc §6.2 |
| What ran | The run record, `sprk_playbookrun` (legacy table name, meaning "AI run") | decision D3 below |

**The node-graph engine is not the playbook model.** `PlaybookOrchestrationService` and its node executors ran playbooks as JSON graphs of `sprk_playbooknode` rows. Spaarke stopped building on it because orchestration declared in data did not work. It is **frozen, not removed**: on origin/master it still serves document profile on upload and email analysis (`AppOnlyAnalysisService` → `ExecuteAppOnlyAsync`), the playbook run and analysis endpoints, the scheduler, workspace prefill, the Insights pipelines, and `spaarke_run_playbook` through `DetachedPlaybookRunner`. The canonical doc's §4.2 row ("ONLY the existing Insights pipelines") understated that.

Rules:
1. **No new work targets the node engine.** New capabilities are prompted Actions or coded workflows behind Bindings.
2. In design documents, write "node engine" or "node-graph engine" for the legacy runtime; never call it "the playbook engine" or "playbooks".
3. The engine is retired caller by caller, each behind a parity test, profile-on-upload last (issue #3663). Nothing is switched off before its replacement is proven.
4. Until #3663's ArchTest lands, rule 1 is prose. It becomes a ratchet: a new caller of the engine fails the build.

## 5. Specialist capabilities: built once, two doors

Every specialist capability (NDA review first) is one server-side service: an Action or coded workflow, the standard, the positions, and any deterministic engines. It has two doors:

| Door | Who starts it | Orchestrator | Example |
|---|---|---|---|
| **Interactive** | A user in Copilot, Cowork or Word | Copilot picks the tool; Spaarke runs it | An attorney reviews an NDA in Cowork |
| **Automated** | An event (email, upload, schedule) | The Spaarke engine (intake stage runner) | NDA intake from email: classify → edit plan → redline → approval |

Consequences:
- **"Whose positions" is an explicit input**, not inferred from the caller. An automated run acts for an attorney with no one signed in, so the input names that attorney, and the service checks the run may act for them (ADR-028 review required, decision D5).
- Inside Spaarke, a client-only implementation (a skill that calls no Spaarke service) does not satisfy this. The one sanctioned exception is the standalone edition (§5.1).
- Both doors write the same run record.

### 5.1 The standalone edition (owner, 2026-12-04)

The Legal AI Accelerator (spaarke-legal-ai-accelerator-r1 for Copilot and Word; the v1 kit of spaarke-legal-ai-accelerator-claude-r2 for Claude) is a **sanctioned standalone edition** of the same capabilities. It covers **all four accelerator tiers** (owner, 2026-12-04: "Yes, all tiers"): an individual's base and advanced tiers, installed from a zip file plus instructions with a Cowork (or Claude) licence; a team without IT, sharing Agent Builder agents; and a team with IT, where an admin deploys the packaged agents. In every tier there is no Spaarke tenant, server, connector or sign-in, and the review runs inside the skill. Tenant uploads in Spaarke's own dev tenant still follow the registration rules R1–R8. It is not a duplicate to converge, and it does not become a thin client, because that would break its purpose.

| | Standalone edition | Connected edition (Spaarke) |
|---|---|---|
| Install | One user: a zip and instructions. A team: shared Agent Builder agents, or packaged agents an admin deploys | Tenant, the one Spaarke plugin and connector |
| Runs the review | Copilot, Cowork or Claude, inside the skill | The Spaarke server (intake's `IAgreementAi` service, D1) |
| Positions | The user's own profile file | The server profile: firm → role → person → matter |
| Firm floor | **Not enforced.** That is a property of the edition, not an on-output disclaimer (owner, 2026-12-04: the user knows they are using an AI tool) | Enforced on the server (§2) |
| Results | Files in the user's folder | Spaarke records and the run record |
| Automated door | None | Intake |

**What it may own:** its orchestration, its storage and its packaging.
**What it must not own a copy of.** These are single-sourced with the connected edition:

1. **The standard.** One NDA standard (D2, Mutual v1.2), from one file both editions build from.
2. **The deterministic engines** (redline, clean and external copies, clause table). `src/accelerators` is the one source, and intake's engine job is built from it.
3. **The positions schema.** The profile file uses the same schema and topic ids as the server positions, so a user who moves to Spaarke imports it. This is the upgrade path.
4. **The review rules.** The skill's review instructions and the server Action prompt (`agreement-edit-plan`) come from one source, or a check fails when they drift.
5. **Package rules.** The same skill names, with `scripts/quality/check-copilot-packages.py` on every build (already enforced since #3592).

The G1 evidence (§2) applies: in this edition the assistant applies positions with no server check, so positions can slip. The deterministic engines limit the damage. Outputs carry no disclaimer; the accelerator's existing provenance line, which names the playbook applied, is enough. An optional **connected mode** may follow: when the Spaarke connector is present, the same skill calls the server capability.

## 6. Specialist agents: role agents and personal agents

A specialist agent is **the same capability layer with a layered profile**, not a separate code path:

| Layer | Holds | Example |
|---|---|---|
| Firm | The standard and the floor no one may go below | Mutual NDA standard v1.2 |
| Role (archetype) | Positions, skills (which Actions and playbooks), knowledge sources for a function | IP attorney, associate, real estate expert |
| Person | The user's own positions, preferences, style and knowledge | One attorney's "AI version of themselves" |
| Matter | Overrides for one matter | A client-specific concession |

- A personal override may not weaken a firm floor (the G1 "ratchet"). The server enforces it (§2).
- Role and personal agents are **data chosen by identity**, never separate Copilot agents.
- *Stated* knowledge (positions the person writes down) comes first. *Learned* knowledge (inferred from their edits) comes later, behind the person's approval, on the memory layer.

### 6.1 One Spaarke agent, one plugin (owner direction, 2026-12-23)

Copilot is the conversation layer and the specialists run on the server, so users get **one agent, named "Spaarke"**, in the one Spaarke plugin. Contracts, patents and later specialties are functions of that agent.
- The person's profile decides which functions they see. Tools they are not entitled to are not listed, so one agent still looks different to a contracts attorney and a patent attorney.
- This replaces "one agent per practice area" (2026-11-23, and D-A12 of 2026-12-05). It also fits a platform limit: a package can hold only one declarative agent.
- The agent's instructions stay short (the limit is 8,000 characters). They say how to choose a function and how to report results, never how to do the legal work.
- **A second agent needs the owner's decision and one of these reasons:** measured routing misses its target because of the number of functions, and grouping tools did not fix it; or a separately sold product must be installed without the rest of Spaarke.
- **Limits stay with their function.** For example, "never draft contract text" applies to contract review only, not to the whole agent, because patents need drafting. Rules for every function, such as showing the server's review id and route code, are stated once.
- **Instruction space is shared.** The contracts instructions alone use 4,888 of the 8,000 characters, so they are shortened before other functions are added. Detail moves into tool descriptions and the server.
- **Not yet proven: routing.** The only measurement (G5, 2026-12-05) covered three functions (NDA, agreement, legal hold) on an earlier test agent. It called the right tool in 26 of 36 prompts (72%, against a 95% target); every miss was a skipped call, never a wrong tool. Two measurements are required:
  1. before contracts-r2's agent becomes the general "Spaarke" agent: the contracts functions again, with the briefing, task, email and decision functions present;
  2. before patents is released: contracts and patents functions together.

## 7. Decisions in force

| # | Decision |
|---|---|
| D1 | The specialist NDA review extends intake's `IAgreementAi` harness |
| D2 | One NDA standard: Mutual v1.2 as the base; positions are overrides on its topics. The Console `agreement-review` path and its KNW-011 standard are re-pointed or retired |
| D3 | Intake keeps `sprk_processingjob` as its state machine and also writes a `sprk_playbookrun` row; fix #3615 first |
| D4 | Copilot reaches the review through intake's submit tool (FR-21) inside the one Spaarke plugin |
| D5 | Email-triggered work may retrieve precedent and documents without a signed-in user; the design needs an ADR-028 review before code |
| D6 | One owner builds the similar-documents seam, party data on the files index and a filled records index (now the consolidation project) |
| D7 | The Legal AI Accelerator is a sanctioned standalone edition that single-sources the standard, engines, positions schema, review rules and package rules with the connected edition (§5.1) |
| D8 (2026-12-23) | One Spaarke agent in one plugin; specialties are functions of it, filtered by the profile (§6.1) |
| D9 (2026-12-23) | Long drafting: the server produces the first complete draft as a workflow; Word and Cowork refine it (§0.4) |
| D10 (2026-12-23) | Patents is the second specialty and follows §0.4 |

## 8. Known divergences

The 2026-12-04 review found these gaps between this model and the code. Each is filed:

| Area | Issues |
|---|---|
| Below-the-line duplicates | #3664 |
| Node engine still live | #3663 |
| Run record coverage | #3660, #3615 |
| Playbook runs | #3658, #3659, #3661, #3614 |
| Retrieval and indexing | #3655, #3656, #3657, #3215 |
| Profiling | #3651, #3652, #3653, #3654 |
| Console | #3650 |
| Docs | #3662, #2740 |
| The live agent is named "Spaarke Contracts" and covers contracts only | To change with contracts-r2 (§6.1) |
| The web search tool works only in chat, and calls the Bing service that Microsoft retired on 2025-08-11 | Patents project (§0.5) |

## 9. Enforcement

| Rule | Mechanism | State |
|---|---|---|
| No new node-engine caller | ArchTest with a ratchet baseline | Planned (#3663) |
| MCP tools and Assistant handlers call facades, not low-level services | ArchTest | Planned (#3664) |
| Rules applied server-side, not by the orchestrator (§2) | Code review; the capability's own tests | Prose until a capability-level guard exists |

## Revision log

| Date | Change |
|---|---|
| 2026-12-04 | Created from the owner's platform principles and the four-part review |
| 2026-12-04 | §5.1 added: the accelerator is a sanctioned standalone edition (owner "Yes, sanction it"); D7 |
| 2026-12-04 | §5.1: no on-output disclaimer in the standalone edition (owner, relayed by the acclerator-r1 session) |
| 2026-12-04 | §5.1: the standalone edition covers all four accelerator tiers, including team and IT installs (owner "Yes, all tiers", relayed by the acclerator-r1 session) |
| 2026-12-23 | §0 added (layers, server-side specialists, hosts, Dataverse configuration, adding a specialty, external sources); §6.1 one Spaarke agent; D8–D10. Owner direction of 2026-12-23 |
