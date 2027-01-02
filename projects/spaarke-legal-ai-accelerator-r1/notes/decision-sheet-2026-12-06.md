# Decision sheet: R1 scope and open owner decisions (2026-12-06)

> Action items A1 and A2 of `notes/status-report-2026-12-06.md`.
> Each row gives where the decision stands today (checked against the code and notes on 2026-12-06), a recommendation, and what answer is needed.
> Answer each row by its number. "Accept all recommendations, except …" is enough.
> Answers go into design v0.7 (B1).

## A1. R1 scope

Design OD-21 proposed "Core + NDA to release quality". Since then the project has added:
- four tiers (2026-11-19);
- a Word edition skill (2026-11-30);
- Legal Hold as a shipped non-contract practice;
- MSA, services, licence and DPA catalogues and seeds (D-A13, for the specialist's server Actions).

| Option | R1 contains | Adds before release | Risk |
|---|---|---|---|
| **1. Individual NDA (recommended)** | Core + NDA at release quality, individual base and advanced tiers, Cowork review/library review, Word playbook for Microsoft's legal plugin | The release-quality work: attorney, model language, evals, guides, admin-deploy test, dry run | Lowest. The critical path is the attorney and evals, which every option needs anyway |
| 2. Option 1 + Word edition | + `nda-review-word` (our Word skill with the fixed applier) | WP-7 to WP-10, AD-1, app-id scheme, the applier, Word evals | Word's skill-supplied Office.js is undocumented and may change. Each probe needs an owner run in Word desktop |
| 3. Option 1 + team tiers | + shared Agent Builder agents and the SharePoint `Legal Knowledge` library (team base), + admin-deployed package (team with IT) | Team packages, coordination rows, app-id scheme, T-14 admin deploy, team setup mode | Medium. Admin deploy is untested (AD-1) |
| 4. Option 1 + new contract types | + Cowork review skills for MSA, services, licence, DPA | Positions for each type, attorney per type, golden-set evals per type | High. Content is TEST today; the specialist's server Actions already use these catalogues |

**Recommendation: option 1.** Defer to R1.1 or R2:
- the Word edition (keep running the probes, they are cheap);
- the team tiers;
- the four new contract types as Cowork skills.

Sub-decision **A1-b: Legal Hold.**
- **(a, recommended)** It ships in R1 only if the NDA attorney (or another) approves its playbook in the same pass.
- **(b)** Otherwise it moves to R2, and the package carries NDA only.

The owner's ruling against output disclaimers (2026-12-04) means a "test content" practice should not ship as a release.

## A2. Open decisions

| # | Decision | Where it stands (2026-12-06) | Recommendation | Answer needed |
|---|---|---|---|---|
| 1 | **OD-22** Approving attorney for NDA content (OD-5) | **Open, on the critical path.** The baseline has model language for 5 of 24 topics; there are no receiving or disclosing baselines; no approval is recorded | Name the attorney now. First job: model language for the other 19 topics and the two side baselines; we draft, they approve | A name and their availability |
| 2 | **OD-20** Plugin structure | Partly overtaken. The Word edition decision (2026-11-30) puts the Word skill in the same practice plugin. `spaarke-nda-library-review` is still outside the plugin (a personal skill folder, `in_plugin: false`) | Close as **one plugin per practice**, holding all its Cowork and Word skills. Move library review into the plugin (also fixes backlog 6-3); individual base keeps the skill-folder route | Confirm |
| 3 | **OD-23** Where the Python tests run | **Done:** Path A, CI job `accelerator-tests` (#3782, 2026-12-06), advisory | Close. Make it a required check after one clean week (D7 in the status report) | Required after a week, or keep advisory |
| 4 | **OD-24** Expert-demo additions | **Mixed:**<ul><li>the Excel audit pack is built;</li><li>the plan-preview card is not built (backlog 3-3);</li><li>the "use approved model language verbatim" rule (§5.7-14, SC-21) is **not** in the skill text;</li><li>the privilege header waits for attorney wording.</li></ul> | Adopt the verbatim rule in R1 (with item 1's model language); plan-preview card to R2; privilege header with the attorney | Confirm |
| 5 | **OD-25** What the clean copy contains | Today: every change accepted, including the counterparty's, and the skill says so when the source had tracked changes | Keep as is for R1; no second "only our changes" copy | Confirm |
| 6 | **OD-39** Playbook template | Built: four-column Word copy (X2/X2b), Markdown master as superset. The build still also emits the transitional `(headings).docx` (X3) | Close. Drop the headings copy now: the Word tests imported the four-column copy directly (results.md, Act 2 R1 = A), and the agents use the table-free `(agent knowledge)` copy, which stays | Confirm |
| 7 | **OD-40** Library and setup modes | Overtaken for individuals by the 2026-11-10 layout (`Documents/Cowork/Skills`, `Cowork/Playbooks/<type>`). The `Legal Knowledge/` library name stays for teams | Close: personal = `Documents/Cowork/`; team `Legal Knowledge/` arrives with the team tiers (A1) | Confirm |
| 8 | **OD-41** Quick cards | Not built (components note lists them for v1.1) | In R1 as one page per surface and task inside the user guide (D4); build-generated cards later | Confirm |
| 9 | **OD-42** Naming | **Done** by #3592: `spaarke-` skill names, `name-prefix` lint | Close | None (for the record) |
| 10 | **OD-43** Owner of `spaarke-patents` | Open, R2 | Keep the agreed rule: whichever project starts patents first | Confirm |
| 11 | **OD-11** Read-only Spaarke matter context | Overtaken by the Spaarke MCP connector work (mcp-r1/r2). Here it lives on as #3257 (document into the sandbox; matter email) | Drop the separate R1 skill. Keep #3257 part A as a probe (no deploy needed); part B and gap 2 move to the connector track | Confirm |
| 12 | **D7-1** One NDA standard file for both editions | The BFF embeds a byte-identical copy, guarded by a contract test | Accept copy + byte-identity test for R1 (a BFF change is out of R1 scope; the consolidation session owns the D7 checks) | Confirm |
| 13 | **App-id scheme** (Word edition §6/§7.3) | Open. The admin center refuses an app id already used by a Cowork upload | Adopt the proposal: Cowork keeps the fixed id; admin builds derive a second id (`uuid5(.../<pkg>/admin)`) by a build flag. Needed only if A1 takes option 2 or 3, or for T-14 | Confirm, or defer with A1 |
| 14 | **OD-33 to OD-38** Library and grounding | Folded into v0.6 except OD-36 (superseded) and OD-37 (overtaken). Whether gate G4 (OD-38) was built is unchecked | Close as folded in; the B2 success-criteria audit checks G4 | None |

## Answers (owner, 2026-12-06)

"Proceed as recommended":
- A1: option 1, and A1-b (a).
- Rows 2 to 14: as recommended. For row 3, the CI job becomes required after one clean week, which means on or after 2026-12-13, and the owner sets branch protection.
- **Row 1 is still open:** the attorney's name.

Recorded in design v0.7 (Changes in v0.7 and §18).

## How the gaps are closed

The owner asked how the gaps found here are fixed. Each one has action items in `status-report-2026-12-06.md` §5:

| Gap | Fix | Actions | Done when |
|---|---|---|---|
| Model language for only 5 of 24 NDA topics; no receiving or disclosing baselines | Claude drafts the 19 missing topics and both side baselines now, from sources that allow it (§8.5, SC-18). Drafts are marked as drafts until approved. The attorney reviews and approves, and approval and as-of date are recorded in the playbook. A release-build gate fails if any baseline topic lacks model language | C1a (draft, starts now), C1b (approve), C1c (gate) | 24/24 topics with approved model language; the gate passes on the release and fails on a seeded fixture (SC-13, SC-21) |
| The "approved wording verbatim" rule (§5.7-14) is not in the skills | Add the rule to the `spaarke-nda-review` and `spaarke-nda-library-review` texts. A deterministic check (in `check_outputs`) confirms that an edit on a topic with model language uses it word for word. The internal redline comment says when wording was drafted; the external redline has no comments, so nothing reaches the counterparty. If the check needs a new edit-plan field, agree it with intake-pipeline-r1 and specialist-legal-agents-r1 first (standing rule) | C8 (rule + check), D1 (eval case) | The check fails on a seeded paraphrase, passes on verbatim use; the eval case passes on GPT and Claude |
| Plan-preview card not built | R2. First S7: do Adaptive Card buttons in Cowork send anything back? | E4 (idea issue) | Issue filed |

Smaller items from the decisions, all in the action list:
- **C2:** drop the `(headings).docx` copy, and move library review into the plugin.
- **D4:** quick cards go inside the user guide.
- **D7:** the CI job becomes required from 2026-12-13.
- **C5:** #3257 part A only.

## After the answers

1. **B1:** design v0.7, with the scope line and these answers.
2. **B2/B3:** the success-criteria audit and the backlog reconcile.
3. **B4:** `/design-to-spec` and `/project-pipeline`.
4. **Calendar items in parallel:**
   - the attorney (row 1) can start on model language as soon as they are named;
   - WP-7 (A4) and T-P2 (A5) are owner runs.
