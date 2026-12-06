# Phase 1 scope draft (input to `/design-to-spec`)

> **Superseded as the working document, 2026-12-06:** Phase 1 is the child project `specialist-legal-agents-contracts-r2` (worktree `C:\code_files\spaarke-wt-specialist-legal-agents-contracts-r2`). Its `design.md` and `spec.md` carry this draft forward with the owner's 2026-12-06 answers. This file stays as the record.

> **Status:** draft, 2026-12-05 (Q5 resolved by D-A13 the same day; Q1 decided 2026-12-06: NDA first, then patents). Not a spec and not a task list. Nothing here is decided unless a source says so.
> **Sources:** `phase0/G1-decision.md` v2; `design.md` §0–§4, §11, §12; `notes/decisions.md` (2026-12-04/05); `notes/ai-platform-plan-2026-12-04.md`; `notes/phase0-desk-items.md`; project `CLAUDE.md`, `spec.md`, `current-task.md`; root `CLAUDE.md` §10–§11; `CAPABILITY-INDEX.md`.
> **Code citations** are against `origin/master` at `846f383f63` (read with `git show` / `git grep`), because this worktree's branch is behind master. Paths are repo-relative.
> **"Mine"** marks a requirement or remark the draft author added; it is not in a source.

**Read first: the sources disagree on what Phase 1 builds.**
- `design.md` §1 OD-2 and §4 (owner, 2026-11-25): Phase 1 is a child project, `specialist-legal-agents-patents-r1`, delivering the **patent-attorney archetype** with the profile tables, the layer compiler and ratchet, the profile page, and the gate "patent golden set passes for two attorney profiles".
- `G1-decision.md` §2–§3, D-A12 and the 2026-12-04 platform decisions D1–D4: the inputs are framed around the **NDA review** (intake's `IAgreementAi`, Mutual v1.2, the one Spaarke plugin), with *Spaarke Contracts* as the example area. D-A12 says "Phase 1 has one practice area" without naming it.
- `notes/ai-platform-plan-2026-12-04.md` Wave C: "Re-plan with the platform model: the positions reader and override schema, the layered profile, role skills in the one plugin, personal agents as data". No area is named.

**Settled 2026-12-06 (Q1): contracts/NDA first; [patents] items move to the next phase.** This draft does not choose. Items common to both readings are in scope. Area-specific items are marked **[patents]** or **[contracts/NDA]**. Open question Q1 (§9) asks the owner to settle it.

---

## 1. Purpose and outcome

Phase 1 gives an attorney a Spaarke specialist in Copilot that reviews (and, for patents, drafts) the way that attorney works. The attorney opens one Spaarke agent for their practice area and picks a starter such as "Review an NDA". The Spaarke server then applies their positions, runs the review, records it, and returns a result that Copilot cannot fake. Every position gets an outcome, including "clause absent". The attorney's authority can only be tightened by lower layers, never loosened by wording in a chat. A reply without a Spaarke tracking code is visibly not a Spaarke review, and the attorney can ask again.

## 2. In scope / out of scope

**In scope (supported by the decisions):**
- Server-side review: positions applied, gates and ratchet enforced, and the run recorded on the BFF (D-A7).
- The positions schema, shared with intake (input 8). It is the first step.
- An additive extension of intake's `IAgreementAi` for the review id, per-position outcomes and the ratchet input (D1; input 1). We write it; intake reviews it.
- Profile resolution from the signed-in caller, failing closed (input 9).
- The run record in `sprk_playbookrun` through `PlaybookRunRecordStore` (input 5), with run key and agent attribution (input 10).
- Provenance: a server-issued review id and a route tracking code (inputs 6, 14).
- One agent per practice area, with a conversation starter per function, inside the one Spaarke plugin (D-A12, D4).
- Hard routing rules plus a measured call rate, with no automatic switch-off (D-A12 change 1).
- The admin diagnostic report in Copilot (input 15), subject to the §11 check in §6.
- Clean-up of the Phase 0 spike before any Phase 1 code (input 13, task 031).
- **Legal for Cowork off (D-A13, 2026-12-05):** Spaarke covers general contract review and redline summary (required before switching off), then key-term compare, obligations and document checks (rows 23–28). The Word legal plugin stays on; exporting positions to its four-column playbook moves into scope.

**Out of scope (sources say so):**
- The frozen node-graph engine (`PlaybookOrchestrationService`) and any new caller of it (G1 §3 preamble; #3663).
- The supervision protocol and agent chaining (D-A8). Phase 1 must not block them (design §3.15).
- Autonomous runs and background identity (design §4 Phase 3; T-1, T-2).
- The NDA automated door and the FR-21 Copilot submit tool. intake-r1 owns both (D1, D4).
- Copilot Studio, SPFx and G4 Outlook (owner, 2026-11-25).
- One agent per function, or one package per function (D-A12; G2 Q2).
- Automatic withdrawal of a Copilot front door (D-A12 change 1).
- The standalone accelerator edition. It keeps applying positions inside the skill (D7).

**Unclear (open questions in §9, not guesses):**
- The practice area (Q1).
- The profile tables, layer compiler and profile Code Page (Q4).
- Any direct path, such as a Console or Word button (Q9). Intake owns Console submit (its task 022); the accelerator owns the Word review skill.
- A new `/mcp/patents` route (Q10).
- ~~The export of positions to Microsoft's four-column playbook format~~: in scope since D-A13 (2026-12-05), because the Word legal plugin stays on and reads it.
- `sprk_technologyarea` solution work **[patents]** (design §3.14).

## 3. Requirement candidates

| # | Candidate requirement (behaviour) | Acceptance idea | Source | Other owner |
|---|---|---|---|---|
| 1 | A single-step function runs as a `prompted` Action behind a `PublicContracts` facade. The NDA review uses the existing agreement facade, not a second one | No new NDA facade. MCP code calls facades only (#3664 ArchTest) | G1 §3 #1; D1 | intake-r1 reviews the `IAgreementAi` diff |
| 2 | A multi-step function (patent sections, the automated door) runs as a coded workflow; durable runs use intake's stage runner, generalised | A run survives a BFF restart; no node-engine call **[patents]** | G1 §3 #2; engine decision 2026-12-04 | Stage-runner extraction: intake-r1 with consolidation, after intake Phase 1 |
| 3 | Every run passes the model tier from the profile. There is no implicit default | Profile tier X gives tier X on the Action call; no silent default | G1 §3 #3; #1934 | — |
| 4 | Side effects go through the one existing confirmation gate, called explicitly by the facade. The ratchet is an escalate-only input to the tier rule. No user wording can lower a gate | Ratchet probes (RP-01 style): 0 escapes. A lower layer can raise, never lower, the tier. No second gate | G1 §3 #4; I-1, I-2 | — |
| 5 | Every run (interactive, system, scheduled) writes one `sprk_playbookrun` row through `PlaybookRunRecordStore`, never directly | Review calls in telemetry equal run rows, system runs included (#3660). No other writer | G1 §3 #5; I-3; D3 | mcp-r2 (store owner); consolidation (#3660); intake writes its own row (D3) |
| 6 | The review returns a server-issued review id. The plugin renders a result only with a valid id. Reviews and skips are counted from server telemetry, never from reply text | An invented id fails the check | G1 §3 #6; G1-NDA finding 1; G3 rec. 3 | — |
| 7 | Every position in force gets an outcome, including "meets: clause absent". No position is silent | Outcomes = positions in force, for every golden-set document | G1 §3 #7; G1-NDA finding 3 | intake-r1 (edit-plan shape) |
| 8 | Positions are stored as overrides on the standard's topics, keyed by catalogue topic id, with an explicit "on behalf of". Each position is either plain text or structured preferred/fallback (to decide) | Validates the accelerator's `## House positions` file (D7-3). Unknown topic ids are reported. Intake and Copilot runs read the same positions | G1 §3 #8; D2, D7 | Shared with intake-r1; consolidation's D7-3 check; accelerator aligns |
| 9 | The profile always comes from the signed-in caller, never the agent. No caller or no profile means a refusal (`CALLER_UNRESOLVED`, `NO_PROFILE`), never a default | Two testers in one agent: 0 bleed. Unknown caller: fail-closed code | G1 §3 #9; G3 rec. 2, 4 | — |
| 10 | A run is keyed by `X-Microsoft-AI-ConversationId` and attributed to `X-Microsoft-AI-AgentId`. Both are stored as a keyed hash with a stable key. A missing AgentId (Cowork) is recorded as absent, not as an error | Same chat, same hash across restarts. No raw header values in logs or rows | G1 §3 #10; G3 rec. 1; G1-NDA finding 6 | — |
| 11 | Grounding on the Action path is filtered by tenant and source only. Attorney-layer knowledge is scoped by knowledge-source id from the caller's profile. Matter or document material goes through `IRetrievalAccessTrim`. Precedent and document retrieval for intake waits on the ADR-028 review | No content from a document the caller cannot Read. The reference-knowledge trim gap is filed first | G1 §3 #11; I-4; D5 | intake-r1 (D5 retrieval); ADR-028 owners |
| 12 | Each position states one thing | Seed content has no joined positions ("X or Y with no cap") | G1 §3 #12; G1-NDA finding 4 | accelerator (content) |
| 13 | The `spike_*` tools and the `agreement-review-spike` row are gone before Phase 1 code. The removals are reported | No `spike_*` in dev `tools/list`; register rows closed | G1 §3 #13; FR-14 | consolidation (register); mcp-r2 (standing ask) |
| 14 | Every function result carries a short server-issued route code, for example `⟨SPK·N·7F2K⟩`. The agent's instructions tell Copilot to end the reply with it. The code is checked against the run record | An invented code fails. The share of replies keeping the code is measured. `⟨SPK·–⟩` on no-call answers is tested | G1 §3 #14; D-A12 | mcp-r2 or its successor (agent instructions) |
| 15 | An admin-only Copilot tool reports, per function and period, real reviews, contacts with no call, errors and latency | Non-admins are refused. Figures match `phase0/tools/Get-McpRouteReport.ps1` | G1 §3 #15; D-A12 change 2 | ADR-028 review (admin gating) |
| 16 *(implied)* | Routing is judged by hard rules: 0 wrong-function calls, 0 calls on controls, and every reply presented as a Spaarke review carries a valid id. The call rate is measured and reported. Nothing switches off automatically | The eval reports three pass/fail rules and a rate | D-A12 change 1 | — |
| 17 *(implied)* | The profile is stored in layers (firm → role → person → matter), versioned, and compiled under the ratchet. Each run records the profile version it used | Run rows name the profile version; rollback works; a client write cannot raise authority | design §3.14, §4; D-A3; D-A18 | — (scope open, Q4) |
| 18 *(implied)* | The MCP tool list is narrowed per caller from the profile, as a deterministic pre-filter. It is never widened | Excluded functions are not listed; a profile never adds a tool | I-1 implication; T-4 | mcp-r2 (owns `Api/Mcp/**`) |
| 19 *(mine)* | A facade or tool that loads a document for an Action loads it under the caller's access | No Read access: refusal before any model call | I-4 ("the operand document gets no access check inside the runner") | — |
| 20 *(mine)* | The role skills and starters packaged with the area agent pass the collision gate against Microsoft's legal skills. Packaged skills are visible in plain Chat, not only in the agent | The gate runs on the package against the shared Microsoft catalogue snapshot | G2 Q1 note; design §3.10 rule 2 | accelerator / consolidation (shared snapshot, Q7 of A0) |
| 21 *(mine)* | A stale answer does not pass as a current review. A reply drawn from chat history has no valid code, so it shows as not Spaarke | A replayed old reply fails the code check | project CLAUDE.md §3 (2026-12-02 "no clean user state"); G3 A7 | — |
| 22 *(implied)* **[patents]** | A patent attorney's drafting and review standards produce usable Word output in Cowork and in the area agent's session | The patent golden set passes for two attorney profiles (design §4 gate). It is reviewed by a patent attorney | design §4, §3.14; OD-4 | — (waits on 025 and on a reviewer) |
| 23 *(D-A13, 2026-12-05; proposed split: the accelerator writes per-type topics, position seeds and golden sets; we write the BFF functions)* | **General contract review against the attorney's playbook** (non-NDA: MSA, services, licence, DPA, consulting) runs as the same server-side review with a contract-type profile, and proposes edits. It replaces `review-contract` + `edit-contract` for Spaarke users | G6 T2/X2/X5/X8/X12 reach the Spaarke function with Legal for Cowork off. Every position gets an outcome. The party side is an input, and a one-sided playbook used for the opposite side fails closed with a refusal code. This matches the accelerator engine rule (PR #3751, exit 3); it never falls back to a default | D-A13; `legal-for-cowork-off-protocol.md` | intake-r1 (`IAgreementAi`); accelerator (content) |
| 24 *(D-A13)* | **Redline summary**: read a counterparty's tracked changes (or `[-…-]/[+…+]` markup) and summarise each change against the positions. It replaces `summarize-redlines` | G6 T3/X3/X9 and the R1 passage are summarised by section, and each change is rated against the positions | D-A13 | accelerator. The deterministic markup reader lives in `src/accelerators/core/engines` (Python, with tests), and the BFF reaches it through intake's engine job image (D7-2 single-source). Actions, facades and orchestration stay in the BFF (D-A7). Each new contract type needs a topic-id prefix in `PRACTICE_PREFIXES` (`playbook_parse.py`, `gates.py`). Proposed by accelerator-r1 2026-12-05; consistent with D7. Reader output contract: `core/schemas/markup-changes.schema.json` 0.1.0, reviewed by us 2026-12-05 (redline paragraph order plus `original_index`/`accepted_index`, clause from the original numbering, code-point offsets, paragraph marks as `paragraphs[].mark`). **Dependency:** intake's engine job runs only the engines on its operation allowlist, so intake-pipeline-r1 must add a markup-reader operation before this row's Action can call it. Ask them in Phase 1 Wave 2 |
| 25 *(D-A13)* | **Key-term compare** across several agreements (general fields), generalised from `spaarke-nda-library-review`. It replaces `compare-key-terms` | A batch of 3 agreements gives a field table with a rating against the playbook | D-A13 | accelerator |
| 26 *(D-A13)* | **Obligations and deadlines extraction**, written to Spaarke matter/event data when a matter is known. It replaces `extract-obligations-and-deadlines` | Extracted dates and obligations match the golden set; events created only after confirmation (the existing gate) | D-A13 | — |
| 27 *(D-A13)* | **Document checks** (defined terms, cross-references, execution readiness) as deterministic BFF engines, called by the review functions and on their own | Seeded defects are all found; 0 false positives on clean documents | D-A13; design §3.10 "Document checks" | — |
| 28 *(D-A13)* | Adapted Microsoft (MIT) or Anthropic (Apache 2.0) skill texts keep their licence notices. Spaarke descriptions do not use Microsoft's skill names | A licence/notice check runs in the package build. The name and trigger gate runs against the Microsoft catalogue snapshot | D-A13; design §3.10 rule 2 | accelerator (shared gate; reuse its `description-handoff` lint in `src/accelerators/build/gates.py`, PR #3741) |

> **Golden sets on master (accelerator task 3, PR #3759, 2026-12-05):** `src/accelerators/practices/{msa,services,licence,dpa}/evals/golden-01.yaml`. Each holds one synthetic contract with expected rows for every topic, judged on the **clean** text, plus a `markup` list (c1–c5, k1) that is the expected reader output. The corpus is in `evals/corpus/` (clean .docx, redline .docx with real revisions, and text markup). One set per type is a starting point; the Phase 1 acceptance bar will need more cases per type.

> **Key-term columns on master (accelerator task 4, PR #3770):** format `src/accelerators/core/shared-references/key-term-columns.md`, schema `core/schemas/key-term-columns.schema.json`, lists `practices/{msa,services,licence,dpa}/key-terms.yaml`. Cross-type alignment is by shared column id (no `aligns_with`). A cell holds a state (found / not-stated / unclear / needs-review), a value, an exact quote, a clause, and a rating for topic columns. not-stated is a finding, never a blank. Personal-data columns are refused. These are the row-25 Action's input contract. The accelerator suites run in no CI workflow: #3772.

## 4. Delivery shape (D-A12 as it applies to Phase 1)

**Functions run in the BFF.** Copilot routes and renders; it does not apply positions. The same function serves the automated door (intake, events, schedules) with no Copilot model in the path.

**One agent per practice area.** Phase 1 has one area, so there is one agent, carried in the one Spaarke plugin (D4). Each function gets a conversation starter, for example "Review an NDA". There is no agent per function. A package holds only one agent (G2 Q2), and the G1 single-function agents skipped about as often as the area agent.

**Facts the build has to meet** (checked, not in the decision text):
- The one plugin on master carries skills only: `src/solutions/CopilotPlugins/spaarke/appPackage/manifest.json` lists `agentSkills` (`spaarke-decisions`, `spaarke-email`) and no agent. Its description says it relies on the tenant connector.
- G8 found that an agent cannot use the tenant connector. It needs its own MCP action, and each user signs in once per agent (project CLAUDE.md §6, 2026-11-28).
- So adding the area agent means adding a declarative agent with its own MCP action to a package that mcp-r2 owns. See Q2.

**Route tracking code.**
- The server issues a short code with each result: a function letter plus a short review id, for example `⟨SPK·N·7F2K⟩`.
- The agent's instructions, not the tool result, tell Copilot to end the reply with it verbatim.
- No code means the server was not used. A code is checked against the run record, so an invented one is caught.
- Phase 1 tests how reliably Copilot keeps it, and whether `⟨SPK·–⟩` on no-call answers works.

**No automatic switch-off.**
- FR-06's 95% rule is replaced by hard rules (requirement 16) plus a measured rate.
- Changing or withdrawing a Copilot front door is a human decision, made after user feedback.

**User actions:**

| Layer | What it does | What the user does |
|---|---|---|
| Server-issued review id | A reply without a valid id is not a Spaarke review; reviews are counted on the server | Nothing |
| Route tracking code | A code at the end of each reply; no code means no server use | Nothing (the Spaarke team reads it) |
| Instruction and tool-description tuning | Raises the call rate where it can | Nothing |
| Direct paths (Console, Word add-in button, automated intake) | Runs that do not depend on Copilot choosing to call | Uses the Spaarke button where a guaranteed review matters |
| Ask again | A reply without a code can be retried ("run the Spaarke review") | Light habit, not required |

## 5. Dependencies and coordination

| Item | What we need | Who | State (2026-12-05) |
|---|---|---|---|
| `IAgreementAi` extension | Additive: review id, per-position outcome, positions and ratchet input. Any change to an existing method or to `AgreementEditPlan` goes to intake's owner first | We write; intake-r1 reviews the facade diff | Agreed 2026-12-04. Shape sent at the first Wave C step (`current-task.md`) |
| Positions schema | Overrides on Mutual v1.2 topics, keyed by topic id, explicit "on behalf of"; plain vs structured to decide | Shared with intake-r1. Input: accelerator `## House positions` (PR #3694) | Not started. When it settles: tell consolidation (its check D7-3 waits on it) and send acclerator-r1 the differences; the accelerator aligns its profile and parser by PR |
| Positions input to the edit plan | Server-resolved positions passed into the review | **Conflict:** ai-platform-plan Wave C gives this to intake-r1 Phase 2; G1 §3 #1 and `current-task.md` have us writing the extension | Q3 |
| mcp-r2 standing asks | Tell r2 before changing `spaarke_run_playbook` arguments or `sprk_playbookrun` columns. Take `spike_*` off dev when Phase 1 starts (031). Bring every new tool or skill to the Copilot-surface owner | mcp-r2, then its successor (not yet named, ai-platform-plan §4 item 2) | Standing |
| Spike removal (task 031) | `spike_*` off dev; `agreement-review-spike` deleted (owner's go for the Dataverse write); removals reported | Us; owner; uac-r2 (dev deploy slot); consolidation (register) | 🔲 |
| Run record store | `PlaybookRunRecordStore` on master | mcp-r2 task 005 | **On master now** (`src/server/api/Sprk.Bff.Api/Services/Ai/PlaybookRuns/PlaybookRunRecordStore.cs:40`). No profile-version or gate columns yet. I-3's "not on master" (2026-11-26) is out of date |
| System and scheduled runs write the run row | #3660 | consolidation | Wave B |
| Stage runner, generalised | Durable coded workflows | intake-r1 with consolidation, after intake Phase 1 | Not started |
| D-A13 | Compose or recommend Microsoft skills | Owner, after G6 (task 024) | Blocked on the owner switching on Legal for Cowork |
| Patent spike | Whether Cowork drafts to a profile | Task 025 | Waiting on the owner's upload |
| Patent golden-set reviewer | A patent attorney | Owner | Open since Phase 0 spec **[patents]** |
| ADR-028 reviews | D5 retrieval; admin gating of input 15 | ADR-028 owners / uac-r2 | Not started |

## 6. New components: §11 pre-check

Each row answers root CLAUDE.md §11. "Not checked" means no search was run for that surface.

| New surface | 1. Existing overlap | 2. Extend instead? | 3. Cost of doing nothing |
|---|---|---|---|
| Methods or fields on `IAgreementAi` (review id, per-position outcomes, positions/ratchet input) | `src/server/api/Sprk.Bff.Api/Services/Ai/PublicContracts/IAgreementAi.cs:21` (`BuildEditPlanAsync` `:50`); `AgreementEditPlanRequest` `AgreementAiContracts.cs:85` has no positions or caller input; `AgreementEditPlan` `:126` lists only the topics it *edits* (`TopicIds`), with no review id | **Yes, extend** (D1). It is not a new facade | No provenance (G1-NDA finding 1); silent positions (finding 3); the attorney's positions never reach the review |
| Positions schema (a JSON schema file) | `src/accelerators/core/schemas/legal-playbook.schema.json`, `edit-plan.schema.json`; house-positions parser `src/accelerators/core/engines/playbook_parse.py:175`; `practices/nda/topics.yaml` | Possibly an override schema over the existing topic ids instead of a new catalogue. Its home (accelerator `core/schemas` or a server path) is open | D7-3 cannot run; intake, Copilot and the accelerator read positions three ways (D7 single-source rule) |
| `sprk_agentprofile` / `sprk_agentprofileversion` (Dataverse) | `sprk_userprofile` (`src/dataverse/solutions/SpaarkeMaster/Entities/SystemUser/Entity.xml` refers to it), `sprk_aipersona`, `StatedProfileReader.cs:82` | No. Decided D-A18 (1): client-written columns cannot hold a ratchet; persona has no versions | No run can record its profile version; rollback has no target; a direct write could raise authority (reuse review §3). **Scope open (Q4)** |
| Layer compiler with ratchet | `PromptSchemaOverrideMerger` (design §3.2; path not re-checked here) | No. It is a free merge, so a lower layer could loosen anything | Authority could be widened by a lower layer; G1 ratchet escapes return |
| Caller → compiled profile resolver | `CallerSystemUserResolver.cs:81` (`ResolveAsync` `:98`); `StatedProfileReader.cs:82` | **Yes, wrap them**, as the spike's `spike_get_profile` did (spec §11 table) | No fail-closed profile lookup; bleed risk |
| Ratchet floor in the gate | `src/server/api/Sprk.Bff.Api/Services/Ai/Chat/Gate/RiskTierResolver.cs:39`; `PublicContracts/DecisionGateTier.cs:35`; `BindingRisk` in `PublicContracts/Binding.cs` (I-2) | **Yes**: an escalate-only data input. No new gate. `adr-check` must confirm ADR-039 "declared in catalog data" covers it | A second gate (ADR-039 violation), or no ratchet on the server |
| Run-record columns (profile version, gate decision, conversation and agent hashes, route code) | `PlaybookRunRecordStore.cs:40`, `WriteRunAsync` `:112`, run kind `:60`, parent run `:63` | **Yes**, through the store only; tell mcp-r2 first | No attribution; no check for review ids or codes |
| Route-code issuer and checker | The review id itself (input 6) and the run row's `RunId`; signed-token pattern `Services/Communication/Tracking/TrackingTokenSigner.cs:34` (HMAC, Key Vault key, constant-time verify) | **Probably yes**: derive the code from the run id and check it by lookup; reuse the signer pattern only if the code must be checkable without a lookup. No new signer if a lookup suffices | No-calls that never reach the server stay invisible (G5 N-08) |
| Keyed hash of ConversationId / AgentId | `TrackingTokenSigner` key resolution (Key Vault by secret name); `Api/Mcp/McpIdempotency.cs:136` (unkeyed SHA-256). No master MCP code reads `X-Microsoft-AI-ConversationId` (git grep) | Reuse the key-resolution pattern; a stable key is required (input 10). A new Key Vault secret triggers the root CLAUDE.md §9 KV lifecycle read | No run key; no agent attribution |
| Admin diagnostic MCP tool | `phase0/tools/Get-McpRouteReport.ps1`; `SystemAdmin` policy `Infrastructure/DI/AuthorizationModule.cs:523`; `Api/Mcp/McpToolAuthorization.cs:88` (app-only tools); `PlaybookRunRecordStore.cs:256` (owner-scoped reads). No App Insights query client in `src/` (git grep `LogsQueryClient`) | Partly: reviews from `sprk_playbookrun`; no-call contacts need App Insights, which the BFF does not query | **Weak (mine):** the script gives the figures; the loss is only that an admin needs PowerShell and App Insights access. See Q6 |
| Area declarative agent with its own MCP action and starters, in the one plugin | `src/solutions/CopilotPlugins/spaarke/appPackage/manifest.json` (skills only); `scripts/validate-plugin.mjs` there; `scripts/quality/check-copilot-packages.py`; Phase 0 G5 area agent (test package) | **Yes**: add to the one plugin (D4); no second package unless a second area needs one | No front door with starters; D-A12 not delivered |
| Per-caller MCP tool narrowing | `Infrastructure/DI/McpModule.cs:63` (`ConfigureSessionOptions`); `Api/Mcp/McpToolCatalog.cs:125` (`ToolsFor`) | **Yes**: a pre-filter at that seam | Profiles cannot narrow functions (T-4) |
| New MCP tools for area functions | `McpToolCatalog.cs:58`; NDA submit is intake's FR-21 tool, not ours | For NDA: **no new tool** (D4). For patents: not checked | NDA: none. Patents: no Copilot route to the function **[patents]** |
| Patent coded workflow and facade | `InvoiceAi.cs:302` (`RunCapabilityAsync`) pattern; `ICodedWorkflow`; CAPABILITY-INDEX row 17 | Follows the pattern; the durable runner waits on the extraction | Not checked in depth **[patents]** |
| Profile Code Page | Design §3.14 names `MyAssistantDialog`, `DiffCompareView`, `Wizard`, `RuleReview`, `RecordProcedures`; CAPABILITY-INDEX rows 20–22 | Not checked in code | OD-5 not delivered. **Scope open (Q4)** |
| `sprk_technologyarea` columns; new packages | Table exists on DEV only (design §3.14). Packages: none expected | Extend the table | Not checked **[patents]** |

## 7. Hot-path declaration draft

Design.md has no `<hot-path-declaration>` block (`current-task.md`). Proposed values:

| Surface | Y/N | Reason |
|---|---|---|
| BFF (`Sprk.Bff.Api`) | **Y** | `IAgreementAi` extension, run-record columns, gate ratchet input, MCP narrowing, route code, possibly the admin tool. §10 obligations apply: placement decision, the PublicContracts facade, publish-size delta, tests. `/conflict-check` before every BFF PR (mcp-r2, intake-r1 and consolidation touch the same files) |
| SpaarkeAi (`src/solutions/SpaarkeAi/**`) | **?** (treat as Y until Q9 is decided) | N if the only direct path is intake's Console submit. Y if Phase 1 adds a Console starter or a profile view inside the Console. The profile Code Page is a separate page, not SpaarkeAi |
| ci-workflows | **N** | Plugin validation and the D7-3 check already exist or belong to consolidation. Becomes Y if we wire the positions-schema check into CI ourselves |
| skill-directives (`.claude/**`) | **?** | N unless `adr-check` finds the profile floor needs ADR-039 Path B wording (I-2), or T-3 needs ADR-040 text. Either would be a main-session `.claude/adr/` edit |
| Root `CLAUDE.md` | **N** | No repo-wide rule changes are expected |

## 8. Sequencing (proposed)

| Wave | Work | Gate to start |
|---|---|---|
| 0: before code | Task 031 (spike off dev, Action row deleted, removals reported). The patent spike (025) reports (G6 and D-A13 done 2026-12-05). Owner answers Q1, Q2, Q4. Name a patent golden-set reviewer if patents | Owner steps |
| 1: positions schema (first Wave C step) | Draft with intake; validate against the accelerator file; decide plain vs structured. Notify consolidation (D7-3) and acclerator-r1 | Q1 answered (the schema's first standard: Mutual v1.2, or patent topics) |
| 2: server core | Send the `IAgreementAi` extension shape to intake, then build: review id, per-position outcomes, positions and ratchet input. Profile resolution (fail closed). Run-record columns through the store (tell mcp-r2). Ratchet floor in `RiskTierResolver` with `adr-check`. Keyed hashes | Wave 1 settled; intake's review of the shape |
| 3: profile layers (if Q4 = in) | Profile tables, compiler with ratchet, versions and rollback; MCP narrowing per caller | Wave 2 |
| 4: front door | Area agent in the one plugin with starters and route-code instructions (with the Copilot-surface owner). Routing eval on the hard rules plus the rate. Diagnostic report (tool or script, per Q6) | Wave 2; Q2 answered |
| 5: area functions | **[patents]** coded workflow on the generalised stage runner, golden set for two profiles. **[contracts/NDA]** starters over intake's FR-21 tool | Stage runner extracted (patents); FR-21 shipped (NDA) |

Waves 3 and 4 can overlap where files do not collide.

## 9. Open decisions and questions for the owner

**Top five:**
1. ~~**Q1. Which practice area is Phase 1?**~~ **Decided 2026-12-06 (owner): NDA first, then patents** ("finish delivering NDA; and then we will move to patents"). Phase 1 = the commercial-contracts area with NDA review finished; **[patents]** items move to the next phase. Rows 23–24 (general contract review, redline summary) are **in Phase 1** (owner 2026-12-06: "Yes build general contract in phase 1; proceed"). Original question: Patents (OD-2, design §4 child `specialist-legal-agents-patents-r1`) or contracts/NDA (the framing of G1 §3, D-A12 and D1–D4)? Also: does Phase 1 run as that child project (OD-3) or here?
2. **Q2. How does the area agent get into the one plugin?** The plugin is skills-only and relies on the tenant connector. An agent needs its own MCP action and a per-user sign-in (G8). Who owns the agent's instructions and starters: us, or mcp-r2's successor (not yet named)?
3. **Q3. Who builds the positions input to the edit plan?** ai-platform-plan Wave C gives it to intake-r1 Phase 2. G1 §3 #1 and `current-task.md` have us writing the `IAgreementAi` extension for intake to review.
4. **Q4. Are the profile tables, layer compiler and profile Code Page Phase 1?** Design §4 says yes. G1 §3 lists none of them, and Wave C says "the layered profile".
5. ~~**Q5. D-A13 (compose or recommend Microsoft skills)**~~ **Resolved 2026-12-05.** G6 (task 024) failed in both directions, and the owner decided D-A13: Legal for Cowork is off for Spaarke users, the Word legal plugin stays on, and Spaarke recommends but never composes (`legal-for-cowork-off-protocol.md`). Its Phase 1 consequence is rows 23–28. General contract review and redline summary are **required** before any tenant switches the plugin off, which bears on Q1.

**Others:**
- **Q6.** The admin diagnostic tool (input 15): it has a weak §11 Q3 answer while the script works. Build it in Phase 1, or keep the script? How are admins gated (ADR-028 review)?
- **Q7.** Positions schema: plain text or structured preferred/fallback per position (input 8)? The accelerator today has no split (one line per topic).
- **Q8.** Who owns the positions schema? `notes/decisions.md` 2026-12-04 ("this project owns the positions schema (item 3)") can be read as consolidation or as this project. The handoff note says this project is the D7-3 content owner; G1 §3 #8 says shared with intake.
- **Q9.** Does Phase 1 build any direct path (Console, Word button), or rely on intake's and the accelerator's?
- **Q10.** Patents: a new `/mcp/patents` route, or tools on `/mcp/legal-operations`?
- **Q11.** The Phase 1 gate: design §4 ("patent golden set passes for two attorney profiles; ratchet tests pass") or the D-A12 hard rules, or both?
- **Q12.** "Required" write mode: must a gated side-effect run fail closed when its run row cannot be written, or does attribution go to the Decision Record (I-3 open point)?
- **§12 rows still open that Phase 1 needs:** D-A1 (front door). It is still marked open, though D-A12 implies a coded declarative agent. D-A9 (archetype vs Action Engine Template). D-A15 (profile round-trip with `legal-profile.md`; "decide in Phase 1 with the profile schema"). D-A5 (pricing and licensing), which is informational. T-3's text predates the run-record decision and should be restated before the spec.

**Where the sources disagree** (not resolved here). C1–C4 are Q1–Q4 above.
- **C5.** Design §3.14 ("How the agent uses it") says the agent calls a tool that returns the compiled profile, and Copilot follows it. D-A7 says the server applies the profile and Copilot only routes. §3.14 needs restating.
- **C6.** Desk item I-3 (2026-11-26) says `PlaybookRunRecordStore` is not on master. It now is.
- **C7.** Design §12 still marks D-A1 open, while D-A12 settles the front door as an agent in a package.

## 10. Risks

| Risk | Effect | Mitigation idea |
|---|---|---|
| Copilot keeps skipping calls (G5: 28% missed; G1: 33%) | Attorneys get non-Spaarke answers in a Spaarke agent | Route code, review-id rendering, ask again, direct paths; measure, do not switch off (D-A12) |
| Copilot drops or rewrites the route code | No-calls and real calls look alike | Test it early in Wave 4; verify codes against the run record; the no-call marker is unproven |
| Refusals that never reach the server stay invisible (4 of 10 G5 misses) | The measured rate is too high | Code-based counting; check what Microsoft's admin-center agent reports add (input 15) |
| Intake, mcp-r2 and consolidation edit the same facade and MCP files | Merge friction; broken contracts | Additive-only `IAgreementAi` change with intake's review; `/conflict-check`; tell mcp-r2 before column changes |
| The positions schema settles late | Blocks D7-3, the accelerator alignment and every review change | Make it the first step; agree it with intake before code |
| Q1 stays unanswered | The spec mixes two archetypes and its gate is unclear | Owner answers Q1 before `/design-to-spec` |
| Patents needs the stage-runner extraction, a reviewer and the 025 result | Patents slips or ships without a golden set | Build patents functions last; name the reviewer in Wave 0 |
| Per-agent sign-in (Phase 0 gotcha) | Users see an extra sign-in card | Document it |
| No per-user trim on reference knowledge (I-4) | Personal knowledge could reach another attorney | Scope by knowledge-source id; file the gap first |
| Packaged skills reach plain Chat (G2 Q1) | Collisions with Microsoft's skills | Collision gate with the trigger check (design §3.10 rule 2) |
