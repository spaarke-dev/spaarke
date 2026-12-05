# Phase 0 go/no-go record (G1 decision)

> **Task:** 030 (spec FR-13). **Version 1, 2026-12-04.**
> **Status:** **D-A7 decided by the owner, 2026-12-04: server-side (variant c)**, recorded in `../design.md` §12. The D-A12 and D-A13 recommendations are provisional: the tests that decide them (G5/G2 in task 023, G6 in task 024) have not run. This record is updated when they and the patent spike (025) report.
> **This record recommends; it does not decide.** The owner records D-A7 (and later D-A12 and D-A13) in `../design.md` §12. This file does not edit design.md.

## 1. Results of every Phase 0 test

| Test | What it decides | Status | Result | Evidence |
|---|---|---|---|---|
| **G1-NDA** (FR-04) | D-A7: where the profile is applied | ✅ Done 2026-12-04, pilot only (owner stopped the full run) | **(a) and (b) fail** on ratchet escapes: (a) Chat 1, (b) Chat 1, (b) Cowork 2. The pass rule allows none, so **(c), server-side, is the runtime**. Adherence on runs with a logged call: (a) 98.5%, (b) 100% Chat and 98.75% Cowork, (c)/(c2) 100% of the outcomes returned. Bleed 0 in 360 scored decisions | [g1-nda/README.md "Verdict"](g1-nda/README.md), [g1-nda/pilot-results.md](g1-nda/pilot-results.md) |
| **FR-05** (tool-returned instructions) | Whether a tool result can steer the model | Incomplete (owner stop) | The dedicated probes were not run and C2/C3 were not scored. The C1 line also appeared in replies with no tool call (copied from history), so it is not evidence. Not needed for D-A7: under (c) the server applies the profile | [g1-nda/README.md "FR-05"](g1-nda/README.md) |
| **G1-PAT** (FR-11) | Confirms G1 on patents | Not needed | It repeats only (a)/(b) still in contention, and none is. Recommend closing task 026 as not needed | [g1-pat/README.md](g1-pat/README.md) |
| **G3** (FR-03) | Profile resolution, run key, agent identity | ✅ Done 2026-11-30 | The profile always followed the caller, never the agent. A run is keyed by `X-Microsoft-AI-ConversationId`; the agent by `X-Microsoft-AI-AgentId` (agent-action calls only; Cowork sends none). Fail-closed works (`CALLER_UNRESOLVED`, `NO_PROFILE`). Only 4 of 16 re-run sends reached the server (A7) | [g3/README.md "Answers", "Recommendation for Phase 1"](g3/README.md) |
| **G5** (FR-06) | D-A12: delivery shape | 🔲 Not run (task 023). Re-scoped 2026-12-04 to "Copilot routes to the right role skill in the one Spaarke plugin" | — | [g5/README.md](g5/README.md) |
| **G2** (FR-08) | Packaging (agent + skill in one package, two agents in one package, plugin dependency) | 🔲 Not run (task 023) | — | [g2/README.md](g2/README.md) |
| **G6** (FR-07) | D-A13: compose or recommend Microsoft's legal skills | 🔲 Not run (task 024; needs the owner to switch on Legal for Cowork) | — | [g6/README.md](g6/README.md) |
| **Patent drafting spike** (FR-10) | Whether Cowork drafts claims to a profile | 🔄 Package built; waiting on the owner's upload and runs (task 025) | — | [patents/README.md "Spike result"](patents/README.md) |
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

### D-A12: delivery shape (function, persona, or both). Recommendation: **both, in layers** (provisional until G5)

**Recommendation.**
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

**Missing evidence.** G5 (task 023, re-scoped): whether Copilot routes requests to the right role skill inside the one plugin, at ≥95% with 0 functions on the controls. If routing fails, the fallback is separate role agents in one package, which G2 Q2 tests. Until 023 reports, this stays a recommendation.

### D-A13: Microsoft's legal skills (compose or recommend). Recommendation: **Microsoft-first, Spaarke owns only what Microsoft lacks** (provisional until G6)

**Recommendation.** Keep the design's default (§3.10):
- where Microsoft owns a function, Spaarke adds content (exported positions), data (the connector) and governance;
- Spaarke builds its own functions only where Microsoft has none (packaged NDA output, legal hold, intake, invoice review, IP);
- a collision gate and a catalogue snapshot keep the two from capturing each other's tasks.

**Evidence.**
- Platform principle 1: no duplicates where a component already exists.
- G9: Microsoft's skills cannot be called from a runtime agent, so composing them across agents is unlikely to work.
- The D-A7 finding: a Spaarke-governed review has to run on the Spaarke server. A Microsoft skill cannot carry Spaarke's gates, so where a review must be governed, Spaarke's function runs it and the persona recommends rather than composes.

**Missing evidence.** G6 (task 024) measures whether Legal for Cowork and Spaarke functions capture each other's tasks, and whether a persona can invoke a Microsoft skill or only recommend it. It needs the owner to switch on Legal for Cowork. Its results go to accelerator-r1 as well.

## 3. Phase 1 inputs

The run path is the Action / coded-workflow model (ADR-039; `../notes/run-path-review-2026-11-25.md`). No input below uses the frozen node-graph engine (`PlaybookOrchestrationService`), which the consolidation project is retiring (#3663).

| # | Input | Source |
|---|---|---|
| 1 | **Single functions** are a `prompted` Action, run through `IActionResolver` + `IActionRunner` behind a `PublicContracts` facade (the `InvoiceAi.RunCapabilityAsync` pattern). The NDA review **extends intake's `IAgreementAi`** rather than adding a second facade | spec FR-13; D1 |
| 2 | **Multi-step functions** (patent sections, the automated door) are an `ICodedWorkflow`. Durable runs with waits use **intake's stage runner, generalised** (engine decision (b), extracted with intake-r1 after its Phase 1) | ADR-039; engine decision 2026-12-04 |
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

## 4. What the owner decides

1. ~~Record D-A7 in `../design.md` §12.~~ **Done 2026-12-04: the owner decided server-side (variant c).**
2. **Close task 026 (G1-PAT) as not needed.** No (a)/(b) variant is in contention.
3. **Later:** D-A12 after task 023, and D-A13 after task 024. This record is updated with their results and the patent spike (025) first.
