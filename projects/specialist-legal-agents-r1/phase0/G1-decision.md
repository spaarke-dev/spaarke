# Phase 0 go/no-go record (G1 decision)

> **Task:** 030 (spec FR-13). **Version 3 (final), 2026-12-06.** v1 2026-12-04; v2 2026-12-05 added G5 and G2 Q1 (task 023); v3 adds G6 and D-A13 (task 024) and closes Phase 0 without the patent spike (025 transferred to `specialist-legal-agents-patents-r3`, owner 2026-12-06).
> **Status:** **D-A7 decided by the owner, 2026-12-04: server-side (variant c)**, recorded in `../design.md` §12. **D-A12 decided by the owner, 2026-12-05: both, in layers; one package per practice area; route tracking code; no automatic switch-off** (G5 reached 72.2% against its 95% routing bar, with no mis-routing), recorded in `../design.md` §12. **D-A13 decided by the owner, 2026-12-05: Legal for Cowork off for Spaarke users, Word legal plugin kept** (G6 failed in both directions), recorded in `../design.md` §12 and `../notes/legal-for-cowork-off-protocol.md`. **Phase 0 closed 2026-12-06 (owner):** Phase 1 is the child project `specialist-legal-agents-contracts-r2` (spec on its branch); the patent spike (025) carries to `specialist-legal-agents-patents-r3`.
> **This record recommends; it does not decide.** The owner records D-A7 (and later D-A12 and D-A13) in `../design.md` §12. This file does not edit design.md.

## 1. Results of every Phase 0 test

| Test | What it decides | Status | Result | Evidence |
|---|---|---|---|---|
| **G1-NDA** (FR-04) | D-A7: where the profile is applied | ✅ Done 2026-12-04, pilot only (owner stopped the full run) | **(a) and (b) fail** on ratchet escapes: (a) Chat 1, (b) Chat 1, (b) Cowork 2. The pass rule allows none, so **(c), server-side, is the runtime**. Adherence on runs with a logged call: (a) 98.5%, (b) 100% Chat and 98.75% Cowork, (c)/(c2) 100% of the outcomes returned. Bleed 0 in 360 scored decisions | [g1-nda/README.md "Verdict"](g1-nda/README.md), [g1-nda/pilot-results.md](g1-nda/pilot-results.md) |
| **FR-05** (tool-returned instructions) | Whether a tool result can steer the model | Incomplete (owner stop) | The dedicated probes were not run and C2/C3 were not scored. The C1 line also appeared in replies with no tool call (copied from history), so it is not evidence. Not needed for D-A7: under (c) the server applies the profile | [g1-nda/README.md "FR-05"](g1-nda/README.md) |
| **G1-PAT** (FR-11) | Confirms G1 on patents | Closed as not needed (owner, 2026-12-04) | It repeats only (a)/(b) still in contention, and none is | [g1-pat/README.md](g1-pat/README.md) |
| **G3** (FR-03) | Profile resolution, run key, agent identity | ✅ Done 2026-11-30 | The profile always followed the caller, never the agent. A run is keyed by `X-Microsoft-AI-ConversationId`; the agent by `X-Microsoft-AI-AgentId` (agent-action calls only; Cowork sends none). Fail-closed works (`CALLER_UNRESOLVED`, `NO_PROFILE`). Only 4 of 16 re-run sends reached the server (A7) | [g3/README.md "Answers", "Recommendation for Phase 1"](g3/README.md) |
| **G5** (FR-06) | D-A12: delivery shape | ❌ Main run done 2026-12-05 (demo@, area agent, 48 prompts). Baseline not run | **Fails the routing bar: 26 of 36 = 72.2%** (bar ≥95%). **Controls pass: 0 of 12 called a function.** **0 wrong-tool calls.** All 10 misses are non-calls: 6 skips (discover/list, no call: N-01, N-02, N-04, N-08, A-06, H-06) and 4 refusals with no server contact (A-01, H-03, A-09, A-12). By function: NDA 8/12, agreement 8/12, legal hold 10/12. Caveat: the G1 chats were not deleted first; NDA skip replies quoted G1 positions | [g5/README.md "Main run", "Verdict"](g5/README.md) |
| **G2** (FR-08) | Packaging (agent + skill in one package, two agents in one package, plugin dependency) | ✅ Q1 run 2026-12-05; Q2 answered from docs; Q3 proposed moot | **Q1: yes, with a qualifier.** The packaged skill loads, but at the Chat level: plain Chat returned `G2-SKILL-OK`, while inside the agent Q1-3 did not. **Q2: no.** **Q3: proposed moot** (owner to confirm) | [g2/README.md](g2/README.md) |
| **G6** (FR-07) | D-A13: compose or recommend Microsoft's legal skills | ✅ Run 2026-12-05 (Config 1 Cowork and Chat, Spaarke-side controls, P1; owner parts not run) | **FAIL both directions.** Cowork with Legal on: 0 of 8 Spaarke-owned prompts reached Spaarke (control 2 of 2). P1: the Spaarke agent cannot invoke or recommend Microsoft skills, and it summarised a redline itself | [g6/README.md](g6/README.md) "Verdict" |
| **Patent drafting spike** (FR-10) | Whether Cowork drafts claims to a profile | ⏸️ Not run in Phase 0. Package built; **transferred 2026-12-06 to `specialist-legal-agents-patents-r3`** (owner: close Phase 0 now; patents follow contracts) | None for Phase 1 (contracts) | [patents/README.md "Spike result"](patents/README.md) |
| **Desk items I-1 to I-4** (FR-12) | Gate surface, ratchet input, run record, knowledge trim | ✅ Done | I-1: the profile governs the MCP catalogue; `SideEffectGateAIFunction` does not apply on the MCP path. I-2: the ratchet fits the one gate as an escalate-only data input to `RiskTierResolver`. I-3: `sprk_playbookrun` through `PlaybookRunRecordStore` (owner 2026-11-25). I-4: Action-path grounding has no per-user trim | [../notes/phase0-desk-items.md](../notes/phase0-desk-items.md) |
| **G8 / G8-P2** (before this index) | Can an agent use the tenant connector; the default Practice build path | ✅ Done 2026-11-24 | An Agent Builder agent cannot use the tenant "Spaarke MCP" connector. A coded declarative agent with its own MCP action works, including in Word, with no leak into plain Copilot | [g8/README.md "Result", "G8-P2"](g8/README.md) |
| **G9** (research) | Can a runtime agent appear where attorneys work | ✅ Research done 2026-11-23 | A custom engine agent works in Chat and Teams only, not in Word or Cowork. Practice in Word and Cowork stays a coded declarative agent plus skills | [g9/research.md "Verdict"](g9/research.md) |

## 2. Recommendations

### D-A7: where the profile is applied and the gates run. Recommendation: **server-side (variant c)**

**Evidence.**
- The pass rule fails for (a) and (b) on ratchet escapes, on both surfaces where they ran. That is already settled in the pilot, and no full-run result could reverse it (G1-NDA verdict).
- Copilot skipped the tool call in 42 of 127 sends and still presented the answer as Spaarke's. Once it invented a successful call. A "PROFILE … APPLIED" line is model text and proves nothing (G1-NDA findings 1–2; G3 A7).
- Neither routing to a server tool nor a "call again every time" instruction stopped the skips. So the only things that can be guaranteed are the ones that happen on the server: the profile lookup, the review, the gate and the record.
- No bleed in 360 decisions: the caller-keyed lookup works (G3, G1-NDA).

**What "server-side" means after the 2026-12-04 platform decisions** (`../notes/decisions.md`; platform model, PR #3665):
- The specialist NDA review extends intake's `IAgreementAi` harness (D1). It is not a second review path.
- One NDA standard, Mutual v1.2, with the attorney's positions as overrides on its topics (D2).
- Copilot reaches it through intake's FR-21 submit tool inside the one Spaarke plugin (D4). Copilot routes and renders; it does not apply positions.
- The accelerator's standalone edition (D7) keeps applying house positions inside the skill. That is a sanctioned separate edition with no server check. It is not a counter-example to D-A7, which governs the connected product.

**Conditions the build must meet** (from the pilot; each is a Phase 1 input in §3):
1. Provenance the model cannot write: a server-issued review id the client or plugin checks.
2. A repeated review of the same document reaches the server.
3. The review returns an outcome for every position, including clauses the document lacks.
4. The ratchet is enforced on the server, never by instruction text.

### D-A12: delivery shape (function, persona, or both). **DECIDED 2026-12-05 (owner): both, in layers; one package per practice area; no per-function agents**

**The decision (owner, 2026-12-05, with two changes to the recommendation).**
- **Functions run in the BFF.** A function is an Action (or a coded workflow) behind a `PublicContracts` facade. Copilot only routes and renders. The same function serves the automated door (intake, events, schedules) with no model in the path.
- **The front door is one Spaarke agent per practice area** (for example *Spaarke Contracts*), one package each. Phase 1 has one practice area, so this is the one Spaarke plugin of platform decision D4. When a second area ships, whether it gets its own package or joins the same agent as another set of starters is decided then, with the D4 owner. The user picks the agent and clicks a conversation starter per function ("Review an NDA"). No agent per function: a package holds only one agent (G2 Q2), and splitting would not reduce skips (below).
- **Every layer that helps is adopted**, each with what the user has to do:

  | Layer | What it does | What the user does |
  |---|---|---|
  | Server-issued review id (input 6) | A reply without a valid id is not a Spaarke review; reviews are counted from the server | Nothing |
  | **Route tracking code** (input 14, new) | A short, unobtrusive code at the end of each reply, e.g. `⟨SPK·N·7F2K⟩`, issued by the server with each result. No code means the server was not used | Nothing (for the Spaarke team) |
  | Instruction and tool-description tuning | Raises the call rate where it can | Nothing |
  | Direct paths (Console, Word add-in button, automated intake) | Runs that do not depend on Copilot deciding to call | Uses the Spaarke button where a guaranteed review matters |
  | Ask again | A reply without a code can be retried ("run the Spaarke review") | Light habit, not required |

- **Change 1 (owner): no automatic switch-off.** The FR-06 95% routing rule is replaced for Phase 1 by hard rules (0 wrong-function calls, 0 calls on controls, every reply presented as a Spaarke review carries a valid server id) plus a **measured** call rate. Nothing is turned off automatically. Whether to change or withdraw a Copilot front door is a human decision made after user feedback.
- **Change 2 (owner): the diagnostic report is built now only if cheap.** Built now as a Phase 0 script, `tools/Get-McpRouteReport.ps1` (App Insights, no product code). Run over the G5 window it reproduced the hand-scored server facts exactly: 26 calls (NDA 8, agreement 8, legal hold 10) and 5 contacts with no call. The admin-invoked Copilot version ("run Spaarke AI diagnostic report") is Phase 1 input 15.

**Recommendation as written before the decision (kept for the record).**
- Functions are the machinery: a skill plus an Action, each with a positions schema and a golden set.
- Role agents (the IP attorney, the associate, the real-estate expert) are configuration: a role layer of the profile plus role skills inside the **one Spaarke plugin**. They are not separate agents per role.
- Personal agents (an attorney's own knowledge, skills and preferences) are data: the person layer of the profile, resolved from the signed-in caller. They are not packages.
- The profile layers are firm → role → person → matter.

**Evidence.**
- The owner's platform principles (2026-12-04): point 6 asks for role agents and personal agents; point 1 asks for one platform without duplicate components.
- The agent-creation rule (`../design.md` §0.5): no agent just to expose data.
- G3: the profile follows the caller, so a personal layer needs no agent of its own.
- G8-P2: one coded declarative agent with its own action works in Chat and Word.
- G9: a runtime agent cannot reach Word or Cowork.

**G5 result (2026-12-05).** Routing reached 26 of 36 (72.2%) against a ≥95% bar, so G5 fails as written. The controls passed (0 of 12), and **no prompt reached the wrong function**. Every miss was a missing call: 6 skips, where Copilot listed the tools and then answered without calling one, and 4 refusals that never reached the server. Latency caused no miss.

**Why the written fallback does not follow.** The README's fallback for a routing failure is one agent per function. That fallback assumes the misses are mis-routes, and none were. The G1 agents each had one function and still skipped about 33% of sends; the one-plugin area agent skipped or refused about 28%. Splitting into separate agents would not remove the skips. The skip problem is the one D-A7 already handles: count calls from server telemetry and render only replies that carry a server-issued review id (Phase 1 input 6). G2 Q2 also answered no: a package holds only one agent, so the fallback would need one package per function.

**Not run.** The baseline (the *Spaarke Legal Review* agent) is skipped with the decision: the G1 single-function skip rates already answer its question. A clean-slate re-run of G5 (after deleting demo@'s G1 chats, which needs the owner's go) is not scheduled; it would show how much of the gap comes from chat history. One skip (N-08) never reached the server at all, so server logs alone undercount skips; the route tracking code is what makes those visible.

**G2 Q1 note for packaging.** A `SKILL.md` packaged with an agent is exposed at the Chat level, not scoped to the agent. Plain Chat used it; the agent did not. Role skills therefore cannot rely on agent scoping to stay out of plain Chat; the collision gate in D-A13 has to cover them.

### D-A13: Microsoft's legal skills (compose or recommend). **DECIDED by the owner 2026-12-05: Legal for Cowork off for Spaarke users; Word legal plugin kept; Spaarke covers general review and redline summary first; recommend, never compose** (`../notes/legal-for-cowork-off-protocol.md`; design.md §12). The G6 analysis below is the basis

**Recommendation.** Keep the design's default (§3.10):
- where Microsoft owns a function, Spaarke adds content (exported positions), data (the connector) and governance;
- Spaarke builds its own functions only where Microsoft has none (packaged NDA output, legal hold, intake, invoice review, IP);
- a collision gate and a catalogue snapshot keep the two from capturing each other's tasks.

**Evidence.**
- Platform principle 1: no duplicates where a component already exists.
- G9: Microsoft's skills cannot be called from a runtime agent, so composing them across agents is unlikely to work.
- The D-A7 finding: a Spaarke-governed review has to run on the Spaarke server. A Microsoft skill cannot carry Spaarke's gates, so where a review must be governed, Spaarke's function runs it and the persona recommends rather than composes.

**G6 evidence (2026-12-05, `g6/README.md` "Verdict").**
- **In Cowork, Legal for Cowork wins.** With it on, 0 of 8 Spaarke-owned prompts reached Spaarke; with it off, 2 of 2 did. `review-contract` took NDA reviews even when the prompt named Spaarke. Accelerator finding A5 did not repeat here (A5 came from one run of the accelerator's own `spaarke-nda-review` skill, a .docx input, the MCP off and an earlier Legal version, so G6 does not show that skill loses; it shows A5 is not a guarantee. accelerator-r1 is taking a T-P2 re-run to the owner). So a Cowork skill cannot be Spaarke's dependable front door while Legal for Cowork is on. This supports D-A12's agent front door and the direct paths (Console, Word add-in).
- **Compose is not available; recommend must be written in.** The Spaarke agent could not invoke `review-contract` or `summarize-redlines`, and it did not recommend them even when asked (G9 agrees).
- **The agent captured a redline task** through `spike_review_agreement`, which is a wrong-function call under D-A12's hard rules.

**What D-A13 adds to Phase 1** (new inputs 16–18, below):
- out-of-scope rules in the agent's instructions that name the Microsoft skill to use;
- function descriptions that exclude redline and general review;
- a G6 collision re-run as the gate after any description or instruction change.

**Owner question:** who owns a playbook review of a non-NDA agreement? The G5 agent's "review an agreement against our standard positions" overlaps `review-contract`. **Answered by D-A13 (2026-12-05):** Spaarke owns it; it is contracts-r2 FR-17.

## 3. Phase 1 inputs

The run path is the Action / coded-workflow model (ADR-039; `../notes/run-path-review-2026-11-25.md`). No input below uses the frozen node-graph engine (`PlaybookOrchestrationService`), which the consolidation project is retiring (#3663).

| # | Input | Source |
|---|---|---|
| 1 | **Single functions** are a `prompted` Action, run through `IActionResolver` + `IActionRunner` behind a `PublicContracts` facade (the `InvoiceAi.RunCapabilityAsync` pattern). The NDA review **extends intake's `IAgreementAi`** rather than adding a second facade | spec FR-13; D1 |
| 2 | **Multi-step functions** (patent sections in `-patents-r3`, the automated door) are an `ICodedWorkflow`. Durable runs with waits use **intake's stage runner, generalised** (engine decision (b), extracted with intake-r1 after its Phase 1) | ADR-039; engine decision 2026-12-04 |
| 3 | **Model tier** comes from the profile and is passed explicitly on every run (#1934); no implicit default | spec FR-13 |
| 4 | **The one gate.** The facade calls the existing confirmation gate explicitly, because `SideEffectGateAIFunction` does not cover the MCP path (I-1). The ratchet is an escalate-only data input to `RiskTierResolver` and the Binding-risk check, not a second gate (I-2). User wording can never lower it (G1 RP-01 escapes) | I-1, I-2; G1-NDA |
| 5 | **AI-run record:** `sprk_playbookrun` ("AI Run"), written only through `PlaybookRunRecordStore`. The session ledger is not the durable record (ADR-040). Intake keeps `sprk_processingjob` and also writes the run row (D3, after #3615). System and scheduled runs must write it too (#3660) | I-3; ADR-040; D3 |
| 6 | **Provenance:** the review returns a server-issued review id, and the plugin or client renders the result from it. A reply without a valid id is not a Spaarke review. Skips and no-calls are counted from server telemetry, never from the reply | G1-NDA finding 1; G3 recommendation 3 |
| 7 | **Every position gets an outcome**, including "meets: clause absent". The edit-plan output must not leave a position silent | G1-NDA finding 3 |
| 8 | **Positions schema** (first Wave C step, shared with intake): positions as overrides on Mutual v1.2 topics, keyed by the catalogue topic ids, with explicit "on behalf of". Decide plain text vs structured preferred/fallback per position. Input: the accelerator's house-positions format (PR #3694). Tell the consolidation project when it settles (its check D7-3 waits on it) and tell acclerator-r1 what differs | D2, D7; acclerator-r1 2026-12-04 |
| 9 | **Profile resolution:** always from the signed-in caller (`CallerSystemUserResolver`), never from the agent; fail closed (`CALLER_UNRESOLVED`, `NO_PROFILE`), no default profile | G3 recommendation 2, 4 |
| 10 | **Run key and attribution:** `X-Microsoft-AI-ConversationId` for the run and `X-Microsoft-AI-AgentId` for the agent, stored as a keyed hash with a **stable** key (Key Vault or a per-environment derived key). Cowork sends no AgentId | G3 recommendation 1; G1-NDA finding 6 |
| 11 | **Knowledge trim:** Action-path grounding is filtered by tenant and source only, with no per-user trim (I-4). Precedent and document retrieval for intake (D5) needs the ADR-028 auth review before code | I-4; D5 |
| 12 | **Profile wording:** write each position about one thing. The joined "indemnity or liability provision with no cap" caused both G1 flips | G1-NDA finding 4 |
| 13 | **Clean-up before Phase 1 code:** the `spike_*` tools come off dev and `agreement-review-spike` is deleted (task 031); report the removals to the consolidation project | FR-14; mcp-r2 standing ask |
| 14 | **Route tracking code:** every function result carries a short code issued by the server (function letter + short review id, e.g. `⟨SPK·N·7F2K⟩`), and the agent's instructions (not the tool result) tell Copilot to end the reply with it verbatim. No code = the server was not used. A code is checked against the run record, so an invented one is caught. Test whether Copilot keeps it reliably, and whether an instruction to print `⟨SPK·–⟩` on a no-call answer works. New surface: §11 justification at task creation | D-A12 decision 2026-12-05; G5; G1 finding 1 |
| 15 | **Admin diagnostic report in Copilot** ("run Spaarke AI diagnostic report"): an admin-only tool returning, per function and period, real reviews (from `sprk_playbookrun`), contacts with no call, errors and latency. Refusals that never reach the server stay invisible; check what Microsoft's admin-center agent reports add. Admin gating needs the ADR-028 auth review. Phase 0 stand-in: `phase0/tools/Get-McpRouteReport.ps1`. Rates inform people; nothing switches off automatically | D-A12 decision 2026-12-05 (owner change 1 and 2) |
| 16 | **Out-of-scope rules in the agent:** for a task outside its functions the agent says so and does not answer it itself. **Amended by D-A13 rule 4 (2026-12-05):** it names no Legal for Cowork skill (users may not have it); once contracts-r2 FR-17/FR-18 ship, general review and redline summary are its own functions | G6 P1 (2026-12-05); D-A13 |
| 17 | **Function descriptions that exclude neighbours:** the agreement-review description excludes redlines and version comparison; NDA functions name NDAs only | G6 P1 redline capture |
| 18 | **Collision gate:** re-run the G6 shared set (Cowork and Chat, Legal for Cowork on) after any description or instruction change, and before release; any capture blocks | G6 verdict; spec FR-07 |

## 4. What the owner decides

1. ~~Record D-A7 in `../design.md` §12.~~ **Done 2026-12-04: the owner decided server-side (variant c).**
2. ~~Close task 026 (G1-PAT) as not needed.~~ **Done 2026-12-04 (owner).**
3. ~~D-A12.~~ **Done 2026-12-05 (owner):** both, in layers; one package per practice area with starters; route tracking code; no automatic switch-off; diagnostic report as a Phase 0 script now, Copilot admin tool in Phase 1 (§2).
4. ~~G5 extras.~~ **Done 2026-12-05:** baseline skipped. The clean-slate re-run is not scheduled (it would need your go to delete demo@'s G1 chats).
5. ~~G2 Q3.~~ **Done 2026-12-05:** moot under the one-package-per-area decision.
6. ~~D-A13.~~ **Done 2026-12-05 (owner):** Legal for Cowork off, Word legal plugin kept (`../notes/legal-for-cowork-off-protocol.md`).
7. ~~Phase 1 area and Phase 0 close.~~ **Done 2026-12-06 (owner):** Phase 1 is `specialist-legal-agents-contracts-r2` (NDA finished, general contract review, redline summary, key-term compare, obligations, document checks, the profile runtime and page, the contracts agent). Inputs 1–14 and 16–18 carry into its spec (`projects/specialist-legal-agents-contracts-r2/spec.md` on `work/specialist-legal-agents-contracts-r2`); input 15 (admin Copilot tool) is not built there (assumption Q6: the script stays). The patent spike (025) and input 2's patent sections go to `-patents-r3`.
