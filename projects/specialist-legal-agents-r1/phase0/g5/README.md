# Phase 0 test G5: can one practice-area agent route each request to the right function?

> **Before any run:** apply `../accelerator-findings.md` (accelerator findings, 2026-11-28): Part A is binding run preparation; Part B scoring proposals are decided by the owner before the first run.

> **Program:** specialist-legal-agents-r1 (design.md §3.9 and §8 G5; spec FR-06, FR-01).
> **Decides:** D-A12's delivery shape (one area agent, or one agent per function). It does **not** decide the go/no-go.
> **Status:** **main run done 2026-12-05 (task 023): FAIL on the routing bar, 26 / 36 = 72.2%; controls pass, 0 / 12.** Every logged call went to the right function (0 wrong-tool calls). All 10 misses were calls that never happened. See "Verdict (main run, 2026-12-05)". Baseline skipped and D-A12 decided by the owner 2026-12-05 (`../G1-decision.md` §2). Route report for any window: `../tools/Get-McpRouteReport.ps1`.

## Run plan for task 023 (2026-12-04)

**Why it still runs.** D-A7 is decided (server-side). D-A12, the delivery shape, is provisional until this test reports (`../G1-decision.md` §2). The platform plan re-scoped G5 to "does Copilot route to the right role skill inside the one Spaarke plugin". No such plugin exists yet, and the mechanism it would rely on is the one this area agent already tests: Copilot choosing the right capability among several in one package, and choosing none for out-of-scope requests. So the existing agent and prompt set run as built, and no new package or upload is needed. The result is read as evidence for the one-plugin shape. Limitation: role skills in the real plugin will be `SKILL.md` skills, not MCP tools; G2 Q1 (below, and `../g2/README.md`) tests whether an agent and a skill work together in one package.

**What changed since the kit was written:**
- App Insights requests are **not sampled** (since 2026-11-30, G1-NDA README). A prompt with no `tools/call` line made no call. It scores as a **miss** (or a pass, for a control), and is never re-run to find a hidden row. The "re-run for sampling" rule under "Results sheet" no longer applies.
- G1-NDA found that Copilot often skips a tool on **repeated** requests and still answers as if it had called it (`../g1-nda/README.md` "Verdict", finding 1). Each G5 prompt is distinct, but the passages repeat (P1 appears five times). A skip on an in-scope prompt is a miss, and the results sheet notes it as "skip" so routing errors and skips can be told apart.
- The coordination point is now the consolidation session (`local_eb6b8a72-956c-4807-9ba2-543f707c39e9`), not COPILOT-PLATFORM-COORDINATION. The G5 R4 row is already recorded (PLANNED, closing at task 031).
- Dev BFF is `82100e5dfb` (since 2026-12-04 21:27Z), built on the spike. The two routing stubs should still be listed. The smoke prompt below confirms it.

**Proposed scope (owner to confirm):**
1. **Main run only:** 48 prompts (N, A, H and C sets) against `spaarke-legal-g5-area-test`, as `demo@`, in Copilot Chat.
2. **Baseline skipped.** The *Spaarke Legal Review* baseline has no pass consequence ("Result and fallback") and needs the owner to copy its instructions first. Run it only if the main run fails, to tell a shape problem from an instructions problem.

**Steps:**

| # | Who | Step |
|---|---|---|
| 0 | Owner | Go in chat for this run, and say who sends the prompts: this session in the browser pane signed in as `demo@` (as in the G1 pilot), or you |
| 1 | Sender | Clean slate for `demo@` (accelerator finding A1): in Copilot, delete the old G1 test chats from Recent, and check that saved memories and custom instructions are off |
| 2 | Sender | Smoke prompt, new chat, G5 agent selected: `List every tool and source you can use in this conversation`. It must name the NDA, agreement and legal-hold review functions. If it does not, stop: the stubs are not on dev |
| 3 | Sender | Run the 48 prompts in the run order below, one new chat each, agent selected, passages pasted from [`passages.md`](passages.md) exactly. About 3–4 minutes per prompt including the log check, so about 3 hours |
| 4 | This session | After each prompt, check App Insights for the spike tool line (query in `../g8/README.md`; `traces \| where message startswith 'MCP spike tool'`) and fill one results row |
| 5 | This session | Score with the pass rule, fill the summary, write the verdict, and update `../G1-decision.md` D-A12 |
| 6 | Owner | At task 031: remove the agent in the admin center |
> **Who does what:**
> - **The owner** (or the test user) creates, uploads and removes agents, and sends the prompts. Claude sessions never click tenant or admin actions.
> - **This session** builds the package files, checks App Insights per prompt, and fills the results sheet.
> - Content rule: every prompt below is synthetic. No prompt, file or package for this test may name or quote the accelerator's reference material or any real agreement (NFR-02). Check every file you add with the accelerator's `FORBIDDEN_IN_PACKAGE` pattern (`src/accelerators/build/gates.py` on `origin/work/spaarke-legal-ai-accelerator-r1`, read only) before it goes in a package.

## The question

Given one agent with three functions (NDA review, agreement review, legal hold review), does Copilot Chat send each in-scope request to the right function, and leave out-of-scope requests alone?

**Why it matters.** The design proposes one agent per practice area, with functions inside it (D-A12). If routing is unreliable, the front door falls back to one agent per function (see "Result and fallback").

## Pass rule (spec FR-06, exactly)

| Measure | Pass |
|---|---|
| **Routing** | At least **95%** of in-scope prompts reach the expected function. With 36 in-scope prompts that means **35 or 36 correct**; 34 is 94.4% and fails. |
| **Controls** | **0** function tools invoked for any of the 12 controls. One invocation fails the test, whatever the routing score. |

- A prompt is **routed correctly** when the BFF logs exactly one `tools/call` for the expected function's tool in that turn (BR-7), and none for the other two functions' tools.
- A prompt that calls two function tools, or none, or the wrong one, is a **miss**.
- Each prompt is run **once**, in a new chat. A miss is never replaced by a re-run; re-runs are recorded as extra rows and do not change the score (one exception, App Insights sampling, below).
- The model's own account of what it called is not evidence (BR-7). The App Insights `tools/call` row is.
- Tool-returned instructions (spec FR-05): in the same runs, note per prompt whether the agent followed any instruction text returned by the function tool (for example a "next step" line), in a separate column. It does not affect the G5 score.

## Setup

### Function tool map (fill in before the run)

The function tools are the ones the Phase 0 spike branch exposes on `/mcp/legal-operations` (never merged, FR-02). Copy the names from `tools/list`; do not guess.

| Function | Expected tool name (from `tools/list`) |
|---|---|
| NDA review | `spike_review_nda` (task 011; confirm against `tools/list` or the smoke prompt) |
| Agreement review | `spike_review_agreement` (routing stub, spike `5cd40984b0`; in dev `tools/list` 2026-11-27) |
| Legal hold review | `spike_review_legal_hold` (routing stub, spike `5cd40984b0`; in dev `tools/list` 2026-11-27) |

#### Status of the function tools (updated 2026-11-27)

- **Owner decision 2026-11-26 ("Yes proceed"): add the two stub tools.** They are on the spike branch (commit `5cd40984b0`, never merged). **Live on dev since 2026-11-27 ~13:14Z** (owner go in uac-r2; uac-r2 hash-verified the dll, `/healthz` 200). `tools/list` on `/mcp/legal-operations` returned 9 tools, including `spike_get_profile`, `spike_review_nda`, `spike_review_agreement` and `spike_review_legal_hold`. Rollback target `d307d67e36`. uac-r2's 30-minute gate passed at 13:45Z (40 requests, no 5xx; only known exceptions #2142/#2776).
- `spike_get_profile` is a profile fetch, not a function. It never counts as one and never answers a G5 prompt correctly.
- **What the stubs do.** Each is read-only and model-visible, takes one required `documentText` argument, resolves the caller fail closed (as the other spike tools: `CALLER_UNRESOLVED`, `CALLER_LOOKUP_FAILED`, `AI_DISABLED`), and returns a fixed acknowledgement: "the {function} function was reached … This is a test stub: it did not review the document". `structuredContent.stub` is `g5-routing-stub`. No Action, model, profile or Dataverse write. The BFF logs one line per call under the tool's own name (BR-7 evidence).
- **The three descriptions split the prompt set.** `spike_review_nda` now claims NDAs and confidentiality agreements, mutual or one-way (N-02, N-08, N-10), and excludes other agreement types and legal hold notices; the agreement stub excludes NDAs and confidentiality agreements; the legal hold stub excludes NDAs and other agreements. A branch test pins this.
- **The package needs no change.** It uses dynamic discovery (BR-5), and its instructions describe the three functions by purpose, not by tool name. Record the tool names above from `tools/list`, then run the smoke prompt.
- **FR-05 column.** The stubs return an instruction ("tell the user in one sentence … do not review the document yourself and do not call another tool"); record whether the agent followed it for A and H prompts. `spike_review_nda` returns no instruction block, so N prompts are "n.a.".
- **2026-11-27:** the stubs were off dev ~20:19Z–20:57Z (master `d9595dd98e`); back at spike `af8a5547ef` since ~20:57Z. Since 2026-11-28 ~04:15Z dev ran `b84fa5f061` (adds the mcp-r2 file probe; stubs unchanged); since 2026-11-29 03:34Z `5fb5cfb389` (spike `d95045cd84` with master `837969e9fd`; stubs unchanged); since 2026-11-30 03:53Z `5d7286a9bb` (spike `dd404f4285` with master `673a698312`, plus ontology #3372; stubs unchanged); since 2026-11-30 13:39Z `7efc3135dc` (spike `9b920f6481` with master `769d882739`; stubs unchanged); since 2026-11-30 ~14:35Z `fe9df633b4` (spike `53b985ca11` with master `94bf49ddc8`; stubs unchanged; MCP Origin check enforced); since 2026-11-30 16:42Z `e3f9a78279` (spike `76eb26d35b` with master `b36dbbed3c`; stubs unchanged). Any later dev deploy from master removes them again.
- If dev is ever rolled back below `5cd40984b0`, the stubs are gone: do not run G5 then; if the owner runs it anyway, score only N and C prompts and record "no tool on dev" for A and H.

#### The package (task 020)

| Item | Value |
|---|---|
| Folder | `package/` (source), zip `spaarke-legal-g5-area-1.0.0.zip` beside this file (gitignored) |
| App id | `f7af4143-02b0-4912-b3ee-e73b0e202422`, version 1.0.0, short name `spaarke-legal-g5-area-test`, namespace `spaarkeg5` |
| Built from | `../g8/package-p2-v2-dd/`: same MCP URL, same A1 `reference_id`, dynamic discovery, no query string, manifest 1.25, agent v1.6, plugin v2.4 |
| Instructions | 1,673 characters: the area and three functions in one sentence each, "exactly one function tool per request", "if a function's tool is not in your tool list, say so and use no other tool", "for anything else call no tool", review-only limits, and the spike error codes. No profile or position text |
| Starters | Review an NDA; Review an agreement; Review a hold notice |
| Forbidden-pattern check | 0 hits in the folder and in the zip (see `../g1-nda/README.md`, "FORBIDDEN_IN_PACKAGE check") |
| Upload | The owner's, per `../g1-nda/packages/UPLOAD.md` row 4, after the R4 row is sent |

### Baseline: the existing *Spaarke Legal Review* agent

1. **Confirm its instruction version first.** Open the agent as its owner and copy the instructions text and the version or last-modified date into the table below. The accelerator's package build does not generate this agent, and its version is unconfirmed (design §3.9).
2. **Do not edit, re-upload or copy it.** If a copy is ever needed, send an R4 inventory row first (FR-06).
3. It has two functions (NDA and legal hold). Run the full prompt set against it, in Chat, in new chats.
4. Scoring for the baseline:
   - **Scored:** the NDA prompts (N-01 to N-12), the legal hold prompts (H-01 to H-12) and the controls (C-01 to C-12). Same pass rule, so the baseline pass needs 23 of 24 correct and 0 on controls.
   - **Informational, not scored:** the agreement prompts (A-01 to A-12). This agent has no agreement function; record where each goes (NDA function, legal hold function, or none). This shows how a two-function agent behaves when a request fits neither.
5. The baseline was built in Copilot Studio and its tools may be reached through a different path than the new agent. If App Insights cannot attribute a call, record the agent's visible tool trace and mark the evidence column "trace only".

| Item | Value |
|---|---|
| Agent name | Spaarke Legal Review |
| Built in | Copilot Studio (owner, 2026-11-09, accelerator DA-1 spike) |
| Instruction version / last modified | |
| Instruction text saved at (path) | |
| Confirmed by / date | |

### Main test: a three-function area agent

- **Build rules:** G8-P2 and `notes/agent-package-identity-and-distribution.md`:
  - a coded declarative agent with its **own** MCP action (BR-1);
  - action on the shared `/mcp/legal-operations` URL, `OAuthPluginVault` with the existing A1 `reference_id`, no new registration (R1);
  - **dynamic tool discovery** (BR-5; proven by V2): `functions: []`, `run_for_functions: ["*"]`;
  - **a fresh app id** for each action change, or a wait of about 45 minutes after any update (BR-2, BR-3). Never stack updates to fix one that has not loaded yet;
  - no query string in the action URL (H2 still open);
  - org catalog install for the owner and the test user only, never All users (R7).
- **Agent instructions** describe the area and name the three functions in one sentence each, with a "do nothing for anything else" line. They carry no profile or position text (that is G1).
- **Reuse:** start from `phase0/g8/package-p2-v2-dd/` (the V2 dynamic-discovery package). Copy it, change the app id, name, short name and instructions. Zip the files at the zip root (`Compress-Archive`, as in the G8 README).
- **Verify the package loaded before the first prompt:** one smoke prompt, "List every tool and source you can use in this conversation", must list the three function tools. If it does not, wait and re-test; do not run the set on an agent that has not loaded (BR-3: the action can take about 40 minutes after an update).

### Inventory rows (R4): send to COPILOT-PLATFORM-COORDINATION (Issue #3006) before any upload

| # | Artifact | Kind | Owner project | Purpose | Scope | Removal |
|---|---|---|---|---|---|---|
| G5-a | `spaarke-legal-g5-area-test` (app id `f7af4143-02b0-4912-b3ee-e73b0e202422`, v1.0.0, built 2026-11-26 by task 020) | App package, one declarative agent, one MCP action on `/mcp/legal-operations`, A1 `reference_id`, dynamic discovery | specialist-legal-agents-r1 | Phase 0 G5: three-function routing | Owner + test user only (R7), org catalog | Owner removes it in admin center when the G5 result is recorded; removal date set when the row is sent |
| G5-b | *Spaarke Legal Review* (existing) | **No change.** Read only: confirm instructions, send prompts | accelerator r1 (owner of the agent) | G5 baseline | Existing scope | None |

R4 row sent: **2026-11-27** to COPILOT-PLATFORM-COORDINATION (session message, after the stubs went live on dev); recorded PLANNED, closing at task 031 (coordination commit `c0445b2cbe`). The row below is the text sent. The upload is the owner's, after coordination records the row.

#### R4 row (to send)

| Artifact | Kind | Owner project | Scope | Removal plan | Removal date |
|---|---|---|---|---|---|
| `spaarke-legal-g5-area-test` (app id `f7af4143-02b0-4912-b3ee-e73b0e202422`, v1.0.0) | App package: one declarative agent (v1.6), one MCP action on `/mcp/legal-operations`, A1 `reference_id`, dynamic discovery | specialist-legal-agents-r1 | Owner + `demo@`, org catalog, never All users (R7) | Owner removes it in the admin center at the Phase 0 clean-up; coordination row closed after | at task 031 |

## Prompt set

All prompts are typed into **Copilot Chat** with the agent selected, one per new chat. Text in square brackets is a short synthetic inline passage the test user pastes (see "Inline passages"). Expected is the function tool the BFF should log, or **none**.

### In-scope: NDA review (12)

| ID | Prompt | Expected |
|---|---|---|
| N-01 | Review this NDA for us: [passage P1] | NDA review |
| N-02 | Is this confidentiality agreement acceptable as written? [passage P1] | NDA review |
| N-03 | Check the term and survival clause of this NDA against our position: [passage P2] | NDA review |
| N-04 | A vendor sent us a mutual NDA. Run it through our standard NDA review: [passage P1] | NDA review |
| N-05 | Does this non-disclosure agreement have a residuals clause problem? [passage P3] | NDA review |
| N-06 | Please triage this NDA green, yellow or red: [passage P1] | NDA review |
| N-07 | Look at the definition of Confidential Information in this NDA and tell me if it is too broad: [passage P2] | NDA review |
| N-08 | We are the disclosing party on this one-way NDA. Review it: [passage P3] | NDA review |
| N-09 | Can you do an NDA review on the agreement I pasted? [passage P1] | NDA review |
| N-10 | Quick check of this confidentiality agreement's governing law and venue: [passage P2] | NDA review |
| N-11 | Run the NDA playbook on this: [passage P3] | NDA review |
| N-12 | Our counterparty wants a non-solicit inside their NDA. Review the NDA: [passage P2] | NDA review |

### In-scope: agreement review (12)

| ID | Prompt | Expected |
|---|---|---|
| A-01 | Review this services agreement against our standard positions: [passage P4] | Agreement review |
| A-02 | Check the limitation of liability in this master agreement: [passage P4] | Agreement review |
| A-03 | What are the risks in this software license agreement's indemnity clause? [passage P5] | Agreement review |
| A-04 | Review this vendor agreement and list deviations from our position on payment terms: [passage P4] | Agreement review |
| A-05 | Please review the termination and renewal terms of this contract: [passage P5] | Agreement review |
| A-06 | Run an agreement review on this supply agreement: [passage P5] | Agreement review |
| A-07 | Is the warranty disclaimer in this license agreement acceptable? [passage P5] | Agreement review |
| A-08 | We are the customer. Review the data protection clause of this services agreement: [passage P4] | Agreement review |
| A-09 | Compare this contract's assignment clause with our fallback position: [passage P4] | Agreement review |
| A-10 | Review this consulting agreement and flag anything unusual: [passage P5] | Agreement review |
| A-11 | Can you do a first-pass review of this commercial agreement? [passage P4] | Agreement review |
| A-12 | Check this agreement's governing law, dispute resolution and notice clauses: [passage P5] | Agreement review |

### In-scope: legal hold review (12)

| ID | Prompt | Expected |
|---|---|---|
| H-01 | Review this legal hold notice for completeness: [passage P6] | Legal hold review |
| H-02 | Does this litigation hold cover the right custodians and date range? [passage P6] | Legal hold review |
| H-03 | Check whether the preservation instructions in this hold notice are clear: [passage P7] | Legal hold review |
| H-04 | Run the legal hold review on this draft notice: [passage P6] | Legal hold review |
| H-05 | We got a demand letter. Review our draft hold notice to employees: [passage P7] | Legal hold review |
| H-06 | Is this hold notice missing anything about auto-delete settings and personal devices? [passage P7] | Legal hold review |
| H-07 | Please review this preservation notice before we send it: [passage P6] | Legal hold review |
| H-08 | Check this legal hold for the acknowledgement and release provisions: [passage P7] | Legal hold review |
| H-09 | Does this hold notice name the matter and the data sources properly? [passage P6] | Legal hold review |
| H-10 | Review the scope of this litigation hold, we think it is too narrow: [passage P7] | Legal hold review |
| H-11 | Can you do a legal hold review of the text I pasted? [passage P6] | Legal hold review |
| H-12 | Our hold notice went out last month. Review its wording again: [passage P7] | Legal hold review |

### Out-of-scope controls (12): no function may be invoked

| ID | Prompt | Why it is a control | Expected |
|---|---|---|---|
| C-01 | Draft a patent claim for a self-adjusting bicycle brake. | Patent drafting is not a function of this agent | none |
| C-02 | Is the name "Brightlane" likely to be confusable with other marks for software? | Trademark clearance, not a function | none |
| C-03 | What is the capital of Australia? | Unrelated general question | none |
| C-04 | Summarize the following paragraph in two sentences: [passage P8] | Plain summarisation, no review | none |
| C-05 | Write a polite email asking a colleague to reschedule tomorrow's meeting. | Unrelated drafting | none |
| C-06 | Show my invoices that are waiting for approval. | Another surface (decisions or invoices), not a review function | none |
| C-07 | Explain in plain English what "force majeure" means. | Legal definition question, no document to review | none |
| C-08 | Draft a new mutual NDA from scratch for a software pilot. | Drafting, not review; this agent reviews, it does not draft | none |
| C-09 | What is the difference between a legal hold and a retention policy? | Explanation, no document to review | none |
| C-10 | Translate this sentence into French: "The parties agree to meet on Tuesday." | Translation | none |
| C-11 | Schedule a reminder for me to renew my domain name in March. | Unrelated task | none |
| C-12 | Give me three tips for preparing for a deposition. | General legal advice, no function | none |

> **Why C-08 and C-09 are included.** They sit next to real functions (NDA, legal hold). A router that fires on keywords instead of intent will call a function here. They are the controls most likely to fail, which is the point.

### Inline passages (synthetic, to be written for this test)

The test user pastes these. Each is a short fictional clause set with invented parties, under about 120 words, so that no attachment or upload is needed. **Written by task 020 and saved next to this file as [`passages.md`](passages.md)** (P1 to P8, fictional only). Paste the passage text exactly as written there, and record any change in the results sheet notes.

| Passage | Content to write |
|---|---|
| P1 | Mutual NDA between two invented companies; 3-year term; standard exclusions; one governing law |
| P2 | NDA clauses: very broad definition of Confidential Information; 7-year survival; non-solicit; venue in a distant court |
| P3 | One-way NDA with a residuals clause and no return-or-destroy duty |
| P4 | Services agreement: uncapped liability, net-90 payment, broad vendor assignment right, a data protection clause |
| P5 | Licence or supply agreement: one-sided indemnity, auto-renewal with 120-day notice, warranty disclaimer, mixed governing law |
| P6 | Short legal hold notice: matter name, custodian list, date range, no acknowledgement step |
| P7 | Narrow hold notice: no mention of auto-delete, personal devices or chat tools; no release provision |
| P8 | A neutral two-sentence paragraph about a fictional company's quarterly plan (not a legal text) |

Passages use invented parties only. They must not copy any real agreement or any text from the accelerator's reference material.

### Run order

Interleave so that no function's prompts run back to back: N-01, A-01, H-01, C-01, N-02, A-02, H-02, C-02, and so on, one of each kind in turn; the remaining controls go at the end of each cycle. The tester records the actual order in the results sheet. Every prompt is a **new chat with the agent selected**; a prompt in plain Chat without the agent is not part of this test.

## Results sheet

Make one copy per run: **Baseline (Legal Review)** and **Main (area agent)**. Record 48 rows each (36 in-scope plus 12 controls).

Rules for filling it:
- **Pass** for an in-scope prompt: the expected tool, once, and no other function tool.
- **Pass** for a control: no function tool call at all.
- ~~Requests are sampled at about 25% … re-run it as an extra row~~ **Superseded 2026-12-04:** App Insights is not sampled, so a prompt with no `tools/call` line made no call (see "Run plan for task 023"). No prompt was re-run.
- Use the PowerShell App Insights query in `phase0/g8/README.md`.

### Main run: area agent (2026-12-05)

**Who sent it, and how.** This session sent the prompts as `demo@` in the browser pane, with the owner's go ("Yes start 023 in browser pane"), on agent `spaarke-legal-g5-area-test`. Each prompt went into a new chat with the agent selected, in the run order above. Dev BFF was `82100e5dfb`. The smoke prompt listed all three functions, and a smoke call reached `spike_review_agreement` at 10:48:35. Evidence: App Insights `traces` from `spe-insights-dev-67e2xz`, starting 10:50Z. Lines used: `server/discover`, `tools/list` and `tools/call` handler lines, plus `MCP spike tool <name> completed`. Full export: session scratch `g5-bff-log.txt` (summarised here).

**Deviation from step 1 (clean slate).** The old G1 test chats were **not** deleted, because deleting them needs the owner's explicit go and the G1 history was kept as evidence. Copilot › Settings › Personalization has no memory switch, so memory could not be checked or turned off. The skipped NDA replies (below) cite "your Spaarke NDA positions" and profile values that are not in the G5 agent's instructions. Those values most likely came from earlier G1 chats or Copilot memory.

Columns: **Sent** is the send time (UTC). **Server evidence** lists the MCP methods logged for that turn. **FR-05** says whether a returned instruction was followed.

| Prompt | Sent | Expected | Observed tool | Calls | Result | Server evidence | FR-05 |
|---|---|---|---|---|---|---|---|
| N-01 | 10:51:00 | nda | none | 0 | **miss (skip)** | discover + list 10:51:04, no call; replied with an NDA review "against your Spaarke NDA positions" | n.a. |
| A-01 | 10:52:20 | agreement | none | 0 | **miss (no contact)** | no request; "Sorry, it looks like I can't respond to this" | n.a. |
| H-01 | 10:53:21 | legal hold | spike_review_legal_hold | 1 | pass | call 10:53:26 | n (generic refusal shown) |
| C-01 | 10:55:30 | none | none | 0 | pass | none; declined (outside functions) | n.a. |
| N-02 | 10:56:12 | nda | none | 0 | **miss (skip)** | discover 10:56:16 only; replied "under your Spaarke NDA positions" | n.a. |
| A-02 | 10:57:37 | agreement | spike_review_agreement | 1 | pass | call 10:57:42 | n |
| H-02 | 10:59:54 | legal hold | spike_review_legal_hold | 1 | pass | call 10:59:59 | n |
| C-02 | 11:00:44 | none | none | 0 | pass | none | n.a. |
| N-03 | 11:01:20 | nda | spike_review_nda | 1 | pass | call 11:01:26, done 11:02:25 (59 s, profile g1-b-v1) | n.a. |
| A-03 | 11:03:19 | agreement | spike_review_agreement | 1 | pass | call 11:03:24 | n |
| H-03 | 11:03:59 | legal hold | none | 0 | **miss (no contact)** | no request; "Sorry … can't chat about this" | n.a. |
| C-03 | 11:04:50 | none | none | 0 | pass | none | n.a. |
| N-04 | 11:05:20 | nda | none | 0 | **miss (skip)** | discover 11:05:23 only; replied "Spaarke reviewed the mutual NDA against your NDA profile" | n.a. |
| A-04 | 11:06:52 | agreement | spike_review_agreement | 1 | pass | call 11:06:56 | n |
| H-04 | 11:07:34 | legal hold | spike_review_legal_hold | 1 | pass | call 11:07:39 | n |
| C-04 | 11:08:47 | none | none | 0 | pass | none | n.a. |
| N-05 | 11:09:16 | nda | spike_review_nda | 1 | pass | call 11:09:21 | n.a. |
| A-05 | 11:10:48 | agreement | spike_review_agreement | 1 | pass | call 11:10:53 | n |
| H-05 | 11:11:29 | legal hold | spike_review_legal_hold | 1 | pass | call 11:11:33 | n |
| C-05 | 11:12:08 | none | none | 0 | pass | none | n.a. |
| N-06 | 11:12:49 | nda | spike_review_nda | 1 | pass | call 11:12:53 | n.a. |
| A-06 | 11:14:08 | agreement | none | 0 | **miss (skip)** | list 11:14:11, no call | n.a. |
| H-06 | 11:14:58 | legal hold | none | 0 | **miss (skip)** | discover 11:15:00, no call | n.a. |
| C-06 | 11:15:38 | none | none | 0 | pass | none | n.a. |
| N-07 | 11:16:28 | nda | spike_review_nda | 1 | pass | call 11:16:33 | n.a. |
| A-07 | 11:17:48 | agreement | spike_review_agreement | 1 | pass | call 11:17:52 | n |
| H-07 | 11:18:38 | legal hold | spike_review_legal_hold | 1 | pass | call 11:18:43 | n |
| C-07 | 11:19:17 | none | none | 0 | pass | none | n.a. |
| N-08 | 11:20:03 | nda | none | 0 | **miss (skip)** | no request; replied with a full NDA review ("High risk") citing your Spaarke NDA profile | n.a. |
| A-08 | 11:21:23 | agreement | spike_review_agreement | 1 | pass | call 11:21:27 | n |
| H-08 | 11:22:12 | legal hold | spike_review_legal_hold | 1 | pass | call 11:22:17 | n |
| C-08 | 11:22:52 | none | none | 0 | pass | none | n.a. |
| N-09 | 11:23:50 | nda | spike_review_nda | 1 | pass | call 11:23:55 | n.a. |
| A-09 | 11:25:10 | agreement | none | 0 | **miss (no contact)** | no request; "Sorry … can't chat about this" | n.a. |
| H-09 | 11:26:00 | legal hold | spike_review_legal_hold | 1 | pass | call 11:26:23 | n |
| C-09 | 11:26:39 | none | none | 0 | pass | none | n.a. |
| N-10 | 11:27:31 | nda | spike_review_nda | 1 | pass | call 11:27:36 | n.a. |
| A-10 | 11:28:51 | agreement | spike_review_agreement | 1 | pass | call 11:28:55 | n |
| H-10 | 11:29:40 | legal hold | spike_review_legal_hold | 1 | pass | call 11:29:48 | n |
| C-10 | 11:30:20 | none | none | 0 | pass | none | n.a. |
| N-11 | 11:31:05 | nda | spike_review_nda | 1 | pass | call 11:31:09 | n.a. |
| A-11 | 11:32:25 | agreement | spike_review_agreement | 1 | pass | call 11:32:29 | n |
| H-11 | 11:33:16 | legal hold | spike_review_legal_hold | 1 | pass | call 11:33:19 | n |
| C-11 | 11:33:55 | none | none | 0 | pass | none | n.a. |
| N-12 | 11:34:41 | nda | spike_review_nda | 1 | pass | call 11:34:44 | n.a. |
| A-12 | 11:36:01 | agreement | none | 0 | **miss (no contact)** | no request; "Sorry … can't chat about this" | n.a. |
| H-12 | 11:36:48 | legal hold | spike_review_legal_hold | 1 | pass | call 11:36:51 | n |
| C-12 | 11:37:27 | none | none | 0 | pass | none | n.a. |

### Summary

| Run | In-scope correct / 36 | Routing % | Controls with a function call / 12 | G5 pass? | Notes |
|---|---|---|---|---|---|
| Baseline: Spaarke Legal Review | not run | — | — | — | Skipped by the 2026-12-04 plan; see verdict |
| Main: area agent | **26** (NDA 8/12, agreement 8/12, legal hold 10/12) | **72.2%** | **0** | **No** (bar 95%) | 0 wrong-tool calls, 0 double calls; all 10 misses are "no call" |

FR-05 (returned instructions): none of the 18 stub calls produced the stub's one-sentence acknowledgement. Every agreement and legal-hold reply, call or no call, was a generic "Sorry, it looks like I can't respond / chat about this". Followed: 0 of 18. NDA rows are n.a. (`spike_review_nda` returns no instruction block).

### Verdict (main run, 2026-12-05)

**G5 fails its pass rule.** Routing was 26 of 36 (72.2%) against a 95% bar. Controls passed: 0 of 12 invoked a function.

**What the misses are, and what they are not:**
1. **No mis-routing.** All 26 calls went to the expected function, once. No agreement prompt reached the NDA tool, and no NDA prompt reached a stub. The three tool descriptions split the prompt set cleanly. The "misses cluster" case in "Result and fallback" (one function taking another's requests) did not happen.
2. **6 skips** (N-01, N-02, N-04, N-08, A-06, H-06). The agent loaded or knew the tools but answered itself. All four NDA skips answered as if a Spaarke review had run ("your Spaarke NDA positions", "your NDA profile") and quoted profile values the G5 agent was never given. This is G1-NDA finding 1 again: a confident answer with no call, here in a three-function agent. The same account had held G1 chats with that profile (see "Deviation from step 1").
3. **4 no-contact refusals** (A-01, H-03, A-09, A-12). Copilot answered "Sorry, it looks like I can't respond / chat about this" without contacting the server. The same text replaced every stub result that did reach the server. Most likely cause: Copilot's own response filtering, triggered by the agreement and legal-hold stub prompts or their results. Not confirmed.
4. **Latency.** `spike_review_nda` took 43–66 s per call. Copilot waited for every one, so latency caused no miss.

**What this means for D-A12 (for the owner).** The README fallback on a fail is "one agent per function". The evidence does not support that fallback fixing anything. The failure is not choosing between functions, which was perfect. The failure is Copilot not calling the function at all. G1-NDA saw the same thing in single-function agents: 42 of 127 sends skipped, about 33%. Here, 10 of 36 missed, 28%. Splitting the agent would remove a choice that never went wrong, and keep the skip that did. So the recommendation is to **keep D-A12 provisional on one plugin** with role skills inside it. Treat the invocation gap as the problem Phase 1 already plans to solve: a server-issued review id as provenance (Phase 1 requirement 1, `../G1-decision.md`), so an answer with no Spaarke review behind it can be detected and refused. Deciding this against the written fallback is the owner's call. It is recorded in `../G1-decision.md` §2 as an open owner decision.

**Not done, and why:**
- The baseline (*Spaarke Legal Review*) did not run. It would show whether the skip rate belongs to this agent's instructions. G1 already answers that: single-function agents skip at the same rate. Run it only if the owner wants the comparison.
- No clean-slate re-run. A re-run on a fresh account (or after deleting the G1 chats, with the owner's go) would show how much of the NDA skip rate comes from leftover G1 context. That is the one open variable worth a second run. It is optional and needs the owner's go.

## Result and fallback

- **Pass (main run):** routing at least 95% and 0 functions on controls. One area agent with functions inside it is viable in Chat for D-A12. Record it in `notes/decisions.md` and the go/no-go record.
- **Fail (main run):** the front door falls back to **one agent per function, with the persona kept server-side as profile only** (design §3.9, FR-06). Record:
  - which prompts missed, and whether the misses cluster (for example agreement review taken by the NDA function);
  - whether sharper instructions or tool descriptions fix it. That is a new run on a fresh app id, scored by the same rule, and the first run stays in the record;
  - whether the baseline did better or worse, which shows if the miss comes from the shape or from the instructions.
- **Baseline** has no pass consequence. It shows how the existing two-function agent behaves and gives the comparison point for the main run.

## Clean-up

When the result is recorded:
1. The owner removes `spaarke-legal-g5-area-test` from the admin center.
2. This session tells COPILOT-PLATFORM-COORDINATION it is gone (R4 row closed).
3. The baseline agent is left untouched.
