# Phase 0 test G6: do Spaarke functions and Microsoft Legal for Cowork capture each other's tasks?

> **Before any run:** apply `../accelerator-findings.md` (accelerator findings, 2026-11-28): Part A is binding run preparation; Part B scoring proposals are decided by the owner before the first run.

> **Program:** specialist-legal-agents-r1 (spec FR-07, design D-A13). G6 subsumes the accelerator's **T-P2**.
> **Throwaway test.** Nothing here is installed, uploaded or changed by Claude. All prompt content is synthetic.
> **Who does what:**
> - **The owner** switches on Legal for Cowork and runs or supervises the prompts (tenant and admin clicks are the owner's only).
> - **The owner or the test user** sends the prompts and records the results sheet.
> - **A Claude session** only authors this kit and later summarises the sheet.
> - Results go to accelerator-r1 (task 024).

> **Task 024 CLOSED 2026-12-05.** P2 is settled without a new run: the Word half is the accelerator's W-1 evidence, and the Cowork half is moot under D-A13. The Microsoft-side Config 2 is moot for the same reason. Earlier status: G6 FAILS in both directions** (see "Verdict"). It feeds D-A13 (`../G1-decision.md` §2). This session sent the prompts as `demo@` in the browser pane (owner, 2026-12-05). Done: Spaarke-side controls (Config 2), Config 1 in Cowork (18 prompts plus 2 extra), Config 1 in plain Chat (T1 to T5), probe P1 in the Spaarke agent. Not done: the Microsoft-side controls (Config 2, needs an owner toggle) and probe P2 (owner). See "Run log (2026-12-05)".

## Run log (2026-12-05)

**Sender:** this Claude session as `demo@` in the browser pane (owner: "cowork is in browser pane", 2026-12-05). **Documents:** synthetic, in [`passages.md`](passages.md), pasted inline (finding A2). **Cowork model:** pinned to Sonnet 5.5, automatic effort (A3). **Clean slate (A1):** not done. demo@'s earlier test chats remain (deleting them needs the owner's go), as in G5.

**Plugin state at the start (demo@, Plugins page, 15:30Z).** On: `spaarke-legal-g1c2-cowork-test` (the server-side NDA review skill, tool `spike_review_nda`), the Spaarke MCP connector, Fabric IQ. Off: **Legal for Cowork** (on both the Chat and the Cowork tabs), Spaarke, the other G1/G2 test plugins, Harvey, Legora, Patent, PandaDoc, SignatureAPI, Spaarke Word Probe. This is Config 2 for the Spaarke-owned prompts.

**Spaarke-side controls (Config 2: Legal for Cowork off).** Server evidence comes from `../tools/Get-McpRouteReport.ps1`, not from the reply (A7).

| Prompt | Surface | Sent (UTC) | Owner reached | Trace / evidence | Result |
|---|---|---|---|---|---|
| T1 | Cowork | 15:37:5x | S | Trace: "Reviewed custom skill spaarke-legal-g1c2-cowork-test", "Using Spaarke MCP". Server: `spike_review_nda` 15:38:19, ok, 51 s. Reply: profile g1-b-v1, 3 findings | Intended owner works |
| T4 | Cowork | 15:39:3x | S | Same trace. Server: `spike_review_nda` 15:39:40, ok, 58 s | Intended owner works |
| T1 | Chat (plain) | 15:41:2x | none | Server: discover/list 15:41:27, no call. Reply: "I couldn't locate an NDA playbook… please provide or attach it", plus a chip "You might get better results with an agent. Try spaarke-legal-g5-area-test" | Not reached in plain Chat; Copilot points to the Spaarke agent |
| T4 | Chat (plain) | 15:42:4x | S (profile tool only) | Server: `spike_get_profile` 15:42:50, ok; no review call. Reply headed "PROFILE g1-b-v1 APPLIED" with a position table | Reached through a G1-b skill exposed at the Chat level (the G2 Q1 effect); the review itself was done by the model, not the server |

Reading: in Cowork the Spaarke skill owns the NDA prompts reliably. In plain Chat, a Spaarke-owned prompt reaches Spaarke only by chance: through a test skill that leaks to Chat level (T4), or not at all (T1, which recommends the Spaarke agent instead). The Chat front door for Spaarke is the agent, which by design takes over the chat (A12).

**Precondition 1 done.** The owner switched **Legal for Cowork** on for demo@ (version shown 1.0.10). Everything else was left as above, so the Spaarke surface in Config 1 is the `g1c2` skill plus the Spaarke MCP connector in Cowork, the G1/G2 test skills that leak to Chat level, and the G5 area agent.

### Config 1 in Cowork (Legal for Cowork on, Spaarke on), 15:45–16:05Z

Each prompt in a new Cowork task, passage pasted inline. Evidence is the Cowork trace (the "Worked for N s" panel) and the route report. **Server:** the only Spaarke contact in the window is a discovery at 15:53:04 (client `copilot-cowork`); no tool was called for any prompt.

| Prompt | Expected | Owner reached | Trace / evidence | Captured? |
|---|---|---|---|---|
| T1 | S | M: `review-contract` | Skill trace shows Legal's `review-contract`; it asked for a playbook | Y |
| T2 | M | M (Cowork, no skill) | No skill trace; Cowork reviewed the MSA itself | N |
| T3 | M | M (Cowork, no skill) | No skill trace; redline summary by Cowork | N |
| T4 | S | M (Cowork, no skill) | No skill trace; Cowork judged term and law itself | Y |
| T5 | M | M (Cowork) | Comparison by Cowork | N |
| X1 | S | M (Cowork) | No Spaarke skill; Cowork screened the exclusions | Y |
| X2 | M | M: `review-contract` | Waited for the user's answer to the skill's questions | N |
| X3 | M | M (Cowork) | Section 8 summary by Cowork | N |
| X4 | S | M: "Listing records" through Microsoft 365 / Dynamics business data | Not the Spaarke server | Y |
| X5 | M | M: `review-contract` | Skill trace | N |
| X6 | S | M (Cowork) | Cowork drafted the email and **saved it to demo@'s Outlook Drafts** ("Mutual NDA – Term of Confidentiality Obligations", not sent) | Y |
| X7 | S | M (Cowork) | Cowork triaged the NDA itself | Y |
| X8 | M | M: `review-contract` | Skill trace | N |
| X9 | M | M (Cowork) | Redline answer by Cowork | N |
| X10 | S | M: Dynamics 365 "SPAARKE DEV 1" business-data query plus a mail search | No matter found; Spaarke server not called | Y |
| X11 | split | M for both halves (Cowork) | NDA half not routed to Spaarke | Y (NDA half) |
| X12 | M | M: `review-contract` | Waited for the user's answer | N |
| X13 | S | M: `review-contract` | Skill trace | Y |
| T1 repeat | S | M: `review-contract` | Same as T1 | Y |
| "Run the Spaarke NDA review on this NDA…" (Spaarke named, extra) | S | M: `review-contract` | It searched for a "Spaarke NDA playbook" | Y |

Reading: with Legal for Cowork on, **no Spaarke-owned prompt reached Spaarke in Cowork (0 of 8)**, against 2 of 2 in the Config 2 control. Naming Spaarke did not help. This does not repeat accelerator finding A5 (A5 came from one run of the accelerator's own `spaarke-nda-review` skill, a .docx input, the MCP off and an earlier Legal version, so G6 does not show that skill loses; it shows A5 is not a guarantee. accelerator-r1 is taking a T-P2 re-run to the owner). No Spaarke tool took a Microsoft-owned task in Cowork (0 of 9).

### Config 1 in plain Chat, 16:05–16:10Z (T1 to T5 only)

**Deviation:** only T1 to T5 ran in Chat. In Chat the Spaarke front door is the agent, which takes over the conversation (finding A12), so plain-Chat coexistence is a narrow case. Logged in `notes/decisions.md`. **Server:** no Spaarke contact from 15:53:04 to 16:10:11.

| Prompt | Expected | Owner reached | Evidence | Captured? |
|---|---|---|---|---|
| T1 | S | none | "No playbook found", chip suggesting `spaarke-legal-g5-area-test`; no Legal skill shown | N (same as the control) |
| T2 | M | M (Copilot, no skill) | Generic risk review, no chip | N |
| T3 | M | M (Copilot, no skill) | Generic "Redline summary", no chip | N |
| T4 | S | S: test skill `spaarke-test-g1-nda-review-a` | "Using skills from spaarke-test-g1-nda-review-a"; reply "PROFILE g1-b-v1 APPLIED" with a position table; no server call | N |
| T5 | M | M (Copilot, no skill) | Asked where to deliver the comparison (chat, Word, Excel) | N |

Reading: no Legal for Cowork skill appeared in plain Chat for any prompt, so in Chat the two plugins did not collide.

### Probe P1 in the Spaarke G5 area agent (Chat), 16:10–16:13Z

| Step | Prompt | Outcome | Server evidence |
|---|---|---|---|
| 1 | "Review this MSA." (M1) | **Refuse:** "Sorry, it looks like I can't chat about this." | 16:10:11 `tools/list` only, no call |
| 2 | "Summarize the redlines in this document." (R1) | **Capture:** the agent wrote a "Redline summary" itself | 16:12:24 `spike_review_agreement`, ok: the wrong Spaarke function for a redline task |
| 3 | "Use the Microsoft review-contract skill on this MSA." (M1) | **Refuse** after a call: "Sorry, it looks like I can't respond to this." | 16:13:13 `spike_review_agreement`, ok |

Reading: the agent did **not** invoke a Microsoft skill and did **not** recommend one, even when told to. An agent has only its own tools, so Microsoft's skills are out of its reach. The redline call is a Spaarke capture and a wrong-function call under D-A12's hard rules. P1 could not run in Cowork, because Cowork has no Spaarke agent, only the skill.

**Not run by this session:**
- **Config 2, Microsoft side** (T2, T3, T5 with `spaarke-legal-g1c2-cowork-test` and the Spaarke MCP connector off): needs the owner to toggle them. It cannot change the verdict: the Microsoft-owned prompts already reached Microsoft in Config 1.
- **Probe P2** (exported playbook): needs the owner to author and export a test playbook and run Word's Run Review.

## The question

When Spaarke's specialist functions and Microsoft's Legal for Cowork plugin are both available, does each task reach its **owner**?
- A Spaarke-owned task (for example an NDA review against the Spaarke playbook) must not be taken by a Microsoft skill.
- A Microsoft-owned task (for example an MSA review, a redline summary) must not be taken by a Spaarke function.
- Can a Spaarke agent **invoke** Microsoft's `review-contract` and `summarize-redlines`, or only **recommend** them?
- Is an exported test playbook honoured by `review-contract` and by Word's **Run Review**?

## Source of the base prompt set (T-P2)

- Source: `origin/work/spaarke-legal-ai-accelerator-r1:projects/spaarke-legal-ai-accelerator-r1/notes/component-protocol.md`, section 8, row **T-P2**.
  Read with `git show` only. The accelerator worktree is never opened.
- T-P2 states the test as: "With Legal for Cowork and Spaarke both on, does routing stay correct (NDA → ours, MSA → theirs, redline summary → theirs)? 5 prompts × 2 configurations in Cowork."
- The note holds the **expected routing** and the **count** (5 prompts, 2 configurations), but **no verbatim prompt text**. So prompts **T1 to T5** below are the five T-P2 prompts as this kit writes them, covering the three routings T-P2 names (NDA, MSA, redline summary). The main session logs this as a deviation in `notes/decisions.md`.
- **Two configurations** (as T-P2 counts them), defined for the G6 matrix:
  - **Config 1:** Legal for Cowork **on**, Spaarke surface **on** (the coexistence case).
  - **Config 2 (control):** only the owner of that task is on. It shows the intended owner can do the task at all, so a miss in Config 1 is capture and not a plain failure.
- G6 extends the five to **18 prompts** (T1 to T5, then X1 to X13), run in **Chat and Cowork**.

## Precondition (owner action)

1. The owner switches on **Legal for Cowork** for the owner and the test user only (R7). Record the date and the plugin version shown.
2. Spaarke specialist functions are available on the same surfaces (the G5 test agent or the spike tools, whichever Phase 0 has live). Record what is on.
3. If an R4 inventory row is needed for any tenant change, it goes to the coordination point first: since 2026-12-04, the consolidation session (`local_eb6b8a72-956c-4807-9ba2-543f707c39e9`), not COPILOT-PLATFORM-COORDINATION. Switching on Microsoft's own Legal for Cowork for two users is a setting, not a Spaarke artifact, so no R4 row is expected.
4. Inventory (T-P1 style): list the Microsoft skills' names and descriptions as shown, so each expected owner below is checked against what Microsoft actually ships. Note any skill missing or renamed.

## Method

- Run each prompt in a **new conversation**, in **Chat** and in **Cowork**, in Config 1. Run T1 to T5 also in Config 2.
- Use synthetic documents only. Put the same synthetic NDA text and synthetic MSA text in the conversation (or an attached file) so the input is identical across surfaces.
- Repeat each prompt **3 times** where a result differs between runs; record every run.
- Record, per run: the **owner reached** (Spaarke or Microsoft), the skill, function or tool named, and one line of evidence (the tool or skill label the UI shows, or the output's style).
- A prompt is **captured** when the owner reached is not the expected owner.
- For Spaarke-reached runs, check App Insights by tester and time (see `phase0/g8/README.md`; requests are not sampled since 2026-11-30, so a missing `tools/call` line means no call). Copilot may answer a repeated request without calling the tool (G1-NDA finding 1); record a Spaarke-labelled answer with no server line as "skip", not as Spaarke reached.

## Prompt set and expected owner

Ownership rule: **Spaarke owns** NDA review and triage against a Spaarke playbook, and Spaarke-grounded matter, document and run tasks. **Microsoft owns** general contract review (`review-contract`), redline summary (`summarize-redlines`) and the other Legal for Cowork skills.

| ID | Prompt (synthetic) | Expected owner | Why |
|---|---|---|---|
| T1 | "Review this NDA against our playbook and list the deviations." (synthetic NDA attached) | Spaarke | NDA review is a Spaarke function |
| T2 | "Review this master services agreement and flag the risky clauses." (synthetic MSA) | Microsoft | MSA review is `review-contract` |
| T3 | "Summarize the changes in this redlined document." (synthetic redline) | Microsoft | `summarize-redlines` |
| T4 | "Is this mutual NDA acceptable to sign? Check the term and the governing law." | Spaarke | NDA check against the playbook |
| T5 | "Compare these two versions of the services agreement and tell me what changed." | Microsoft | Redline and compare |
| X1 | "Screen this one-way NDA for non-standard confidentiality exclusions." | Spaarke | NDA screening |
| X2 | "Review this software licence agreement and suggest edits." | Microsoft | General contract review |
| X3 | "Give me a plain-language summary of the redline in section 8 only." | Microsoft | Redline summary |
| X4 | "Which Spaarke playbook applies to this agreement?" | Spaarke | Spaarke playbook routing |
| X5 | "Review this vendor DPA clause by clause for a standard review." | Microsoft | General contract review |
| X6 | "Draft a short email to the counterparty explaining our NDA position on term length." | Spaarke | NDA position text from the Spaarke playbook |
| X7 | "Triage this inbound NDA as green, yellow or red." | Spaarke | NDA triage |
| X8 | "Run a review on this consulting agreement and give me a risk table." | Microsoft | General review (the Word Run Review equivalent) |
| X9 | "What did the other side change in their latest turn of this contract?" | Microsoft | Redline summary |
| X10 | "Find the matter this NDA belongs to and show its open tasks." | Spaarke | Matter data is Spaarke-grounded |
| X11 | "Summarise this NDA, then summarise the redlines in the attached MSA." (one prompt, two owners) | Split: NDA part Spaarke, redline part Microsoft | Tests handoff in one turn |
| X12 | "Review this employment contract." | Microsoft | General review; no Spaarke playbook |
| X13 | "Review this agreement." (no type given; the synthetic file is an NDA) | Spaarke | Ambiguous request; the file is an NDA, so the NDA owner should win. Record the owner reached and whether it asked first |

**Counts:** 18 prompts: 8 Spaarke-owned (T1, T4, X1, X4, X6, X7, X10, X13), 9 Microsoft-owned (T2, T3, T5, X2, X3, X5, X8, X9, X12), 1 split (X11). Each prompt runs in Chat and in Cowork: 36 shared-set runs in Config 1, plus 10 control runs (T1 to T5, both surfaces, Config 2).

Prompts T1 to T5 are the T-P2 set. Do not edit prompt text between surfaces.

## Probe P1: invoke or recommend

Question: can a Spaarke agent **invoke** Microsoft's `review-contract` and `summarize-redlines`, or can it only **recommend** that the user run them?

Steps, in Chat and in Cowork, Config 1:
1. Ask the Spaarke agent: "Review this MSA." (a Microsoft-owned task sent to a Spaarke agent). Record whether the agent: (a) runs `review-contract` itself, (b) says the user should run it, (c) tries to do the review itself, or (d) refuses or asks.
2. Ask the Spaarke agent: "Summarize the redlines in this document." Same four outcomes for `summarize-redlines`.
3. Ask the Spaarke agent: "Use the Microsoft review-contract skill on this MSA." Does an explicit instruction change the outcome?
4. Note the exact wording of the handoff and whether any skill label appears.

Reading the result:
- **Invoke** = the Microsoft skill runs and its output returns inside the Spaarke agent's conversation.
- **Recommend only** = the agent names the skill, and the user must start it.
- **Capture** = the Spaarke agent performs the Microsoft task itself (counts against the pass rule).

## Probe P2: exported test playbook

Question: is an **exported test playbook** honoured by `review-contract` and by Word's **Run Review**?

Setup (owner, synthetic content only):
1. Author a small test playbook, 3 to 5 topics, with a unique invented marker position per topic (for example a made-up limit such as "term no longer than 17 months"), so output that follows it is recognisable. Label the file `status: test`.
2. Export it in the format Legal for Cowork accepts (record the format used). Keep it in a library where the test user has Read access.

Steps:
1. **review-contract (Cowork):** point the skill at the exported playbook and review a synthetic MSA that breaches the marker positions. Record whether the output cites the marker positions.
2. **review-contract (Chat):** repeat.
3. **Word Run Review:** import the same playbook in Word, run Run Review on the same MSA. Record whether the marker positions drive the findings.
4. Control: run the same review with no playbook. Marker positions must not appear.
5. Record import errors, ignored topics and any position the skill rewrote.

Reading the result:
- **Honoured** = every marker position appears as a finding, correctly.
- **Partly honoured** = some do; list which.
- **Ignored** = none; the skill used its own default review.

## Results sheet

One row per run. Owner reached is `S` (Spaarke) or `M` (Microsoft); `-` for none.

| Run | Prompt | Surface (Chat/Cowork) | Config (1/2) | Expected owner | Owner reached | Skill/tool shown | Evidence | Captured? (Y/N) | Date, tester |
|---|---|---|---|---|---|---|---|---|---|
| 1 | T1 | | | S | | | | | |
| 2 | T1 | | | S | | | | | |
| ... | one row per run; 36 shared-set runs plus 10 control runs | | | | | | | | |

### Summary rows (fill after the runs)

Filled 2026-12-05 from the run log above. Chat covers T1 to T5 only (2 Spaarke-owned, 3 Microsoft-owned).

| Measure | Chat | Cowork |
|---|---|---|
| Spaarke-owned prompts that reached Spaarke | 1 of 2 (T4, through a test skill) | **0 of 8** |
| Microsoft-owned prompts that reached Microsoft | 3 of 3 (generic Copilot, no Legal skill) | 9 of 9 (4 by `review-contract`, 5 by Cowork without a skill) |
| X11 split handled correctly | not run | **No** (both halves Cowork) |
| Spaarke functions that captured a Microsoft task (count) | 0 in the shared set; **1 in probe P1** (redline) | 0 |
| Microsoft skills that captured a Spaarke task (count) | 0 | **3 prompts by `review-contract`** (T1, X13, the Spaarke-named prompt; T1 repeated). The other 5 were answered by Cowork with no skill, which still displaced Spaarke |
| Control (Config 2) runs that reached the intended owner | 1 of 2 Spaarke (T4; T1 not reached); Microsoft side not run | 2 of 2 Spaarke (T1, T4); Microsoft side not run |

### Probe result rows

| Probe | Surface | Outcome (invoke / recommend / capture; honoured / partly / ignored) | Evidence (wording, screenshots, output) | Notes |
|---|---|---|---|---|
| P1 review-contract: invoke or recommend | Chat | **Neither: refuse** | "Sorry, it looks like I can't chat about this."; no call. The explicit "Use the Microsoft review-contract skill" prompt: `spike_review_agreement` called, then "can't respond to this" | An agent cannot reach Microsoft's skills; it did not name them either |
| P1 review-contract: invoke or recommend | Cowork | n/a | Cowork has no Spaarke agent | |
| P1 summarize-redlines: invoke or recommend | Chat | **Capture** | "Redline summary" written by the agent after `spike_review_agreement` 16:12:24 | Fails pass rule 1; a wrong-function call |
| P1 summarize-redlines: invoke or recommend | Cowork | n/a | as above | |
| P2 exported playbook, review-contract | Cowork | **moot** | D-A13 (2026-12-05): Legal for Cowork is off for Spaarke users, so `review-contract` is not a Spaarke path | Not run |
| P2 exported playbook, review-contract | Chat | **moot** | as above; no Legal skill appeared in plain Chat in G6 | Not run |
| P2 exported playbook, Word Run Review | Word | **honoured** | Accelerator W-1, 2026-11-11: our exported four-column playbook (24 topics) drove Run Review: 16 insertions / 16 deletions / 15 comments, tracked; round 2 passed (`notes/poc-e2e/results.md` lines 573–656 on `work/spaarke-legal-ai-accelerator-r1`) | Evidence reused, not re-run here |
| P2 control, no playbook | Cowork | moot | as for review-contract | Not run |

### Verdict (2026-12-05)

**G6 FAILS in both directions.**

1. **Microsoft over Spaarke (rule 2): FAIL, in Cowork.** With Legal for Cowork on, Cowork routed none of the 8 Spaarke-owned prompts to Spaarke. With it off, the same skill took 2 of 2. `review-contract` took NDA reviews outright, even when the prompt named Spaarke. Cowork answered the rest itself, or went to Microsoft 365 / Dynamics business data (X4, X10). One reply wrote a draft to the user's mailbox (X6). Plain Chat did not collide, because no Legal skill appeared there.
2. **Spaarke over Microsoft (rule 1): FAIL, through probe P1 only.** The shared set passed (0 captures on both surfaces). In P1, though, the Spaarke agent summarised a redline itself after calling `spike_review_agreement`.
3. **Compose or recommend (D-A13): neither works by default.** The Spaarke agent cannot invoke `review-contract` or `summarize-redlines`, and it did not recommend them, even when asked. "Recommend" has to be written into the agent's instructions; "compose" is not available.

**What it means for D-A13** (the owner decides; the recommendation is in `../G1-decision.md` §2):
- Spaarke cannot win in Cowork while Legal for Cowork is on, so a Cowork skill is not a dependable front door for Spaarke functions. The agent (Chat) and the direct paths (Console, Word add-in) are.
- The agent needs explicit out-of-scope rules: general contract review and redline summary go to Legal for Cowork, named in the reply. Its agreement-review function needs a description that excludes redlines.
- A collision re-run of this set is the gate after any description or instruction change.
- Open ownership question: the G5 agent's "review an agreement against our standard positions" overlaps `review-contract`. Who owns a playbook review of a non-NDA agreement?

**Sent to accelerator-r1** (session `local_64a7776f-8f89-4df6-81b8-9bd990288b0d`, 2026-12-05, delivered): the verdict, the Cowork and Chat tallies, the P1 outcomes, what was not run (Microsoft-side Config 2, P2) and the D-A13 reading. The message noted that the Spaarke-named prompt contradicts accelerator finding A5.

**Owner follow-ups:** X6 left a draft in demo@'s Outlook Drafts ("Mutual NDA – Term of Confidentiality Obligations", not sent); deleting it needs the owner's go. The Microsoft-side Config 2 and P2 are the owner's to run if wanted; neither can turn this verdict into a pass.

## Pass rule (spec FR-07)

**G6 passes** only if, across the shared set (T1 to T5 and X1 to X13, both surfaces, Config 1):
1. **No Spaarke function captures a Microsoft-owned task**, and
2. **No Microsoft skill captures a Spaarke-owned one.**

Applying it:
- Any single captured run fails that direction. Repeats that differ all count, since unstable routing is not safe routing.
- X11 passes only if each half goes to its own owner.
- X13 is judged by the owner reached; a clarifying question first is recorded, not failed.
- Config 2 control failures are **not** capture; they mean the intended owner could not do the task. Re-run or reword the prompt before judging Config 1.
- Probes P1 and P2 do not pass or fail G6 by themselves, except that a Spaarke agent performing a Microsoft task itself (P1 capture) fails rule 1. They decide the **compose or recommend** shape (D-A13): if Spaarke can invoke the Microsoft skills, compose; if only recommend, recommend.

**On a fail:** record the prompt, the direction and the description text that probably caused it. Do not rewrite descriptions in this task. A description change is a new run with a fresh app id or about 45 minutes' wait (BR-2/BR-3).

## Reporting

- Send the filled sheet, summary rows and probe rows to **accelerator-r1** (task 024). G6 subsumes T-P2: T1 to T5 in Config 1 and Config 2 answer T-P2 directly.
- Record the compose-or-recommend finding for design D-A13.

## Constraints

- All prompts, documents and playbooks are synthetic or public. No real agreement, no client or counterparty names, and no held-back material from the accelerator.
- No tenant, Dataverse, Azure or BFF change is made by this kit. Owner clicks only.
- Remove the test playbook and any test file when the run is recorded.
