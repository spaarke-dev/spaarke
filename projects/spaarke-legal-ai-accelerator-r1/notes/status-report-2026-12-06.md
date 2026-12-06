# Project status report: spaarke-legal-ai-accelerator-r1

> **Date:** 2026-12-06
> **Author:** Claude Code (session `acclerator-r1`), for Ralph Schroeder
> **Branch:** `work/spaarke-legal-ai-accelerator-r1` (umbrella PR #2528, draft); accelerator code reaches master by its own PRs
> **Sources:** `design.md` (draft v0.6), `current-task.md`, `notes/poc-e2e/results.md`, `notes/poc-e2e/package-backlog.md`, GitHub

## 1. Summary

| Area | Status |
|---|---|
| Overall | **Working NDA accelerator, not yet a release.** The engines, skills, package and build are on master and tested in the tenant. The project has not passed `/design-to-spec`: the design is draft v0.6, and there is no spec, task index or release gate. |
| This week | D-A13 Phase 1 rows 23–25 (tasks 1–5) are all merged, plus accelerator tests in CI (#3772) and the paragraph-mark fix (#3783). Work branch synced; no open PRs of ours except the Word probe (#3266) and the umbrella draft (#2528). |
| Blockers | Owner tenant runs (Word probe WP-7, T-P2 re-run); owner decisions (R1 scope, approving attorney, the open OD-20 to OD-43); a deploy go for the #3257 file probe part B. |
| Health | Engines 201 tests, build 111 tests, all passing locally and now in CI (advisory job `accelerator-tests`). |

## 2. What was supposed to be built

From `design.md` v0.6 and the owner decisions made after it:

1. **Foundation (Core):**
   - one content model: topic catalogues, Markdown playbooks with a Word copy, a shared review-result schema;
   - Python engines shipped inside the skills;
   - a build with gates, run in CI;
   - the onboarding skill;
   - Word playbook rendering.
2. **NDA accelerator to release quality (OD-21, proposed):**
   - review → internal redline, external redline and clean copy;
   - library review across many NDAs;
   - model language for every topic, signed off by a named attorney;
   - evals on GPT and Claude;
   - guides, IT one-pager, automation recipes.
3. **Four-tier package** (owner, 2026-11-19): individual base, individual advanced, team without IT, team with IT. Declarative agents in the advanced tiers only.
4. **Success criteria SC-1 to SC-21** (design §17) and phases 0–3 (design §16): close the spike → foundation hardening → NDA to release quality → pilot dry run.
5. **Release 2 and later:** Legal Intake, Invoice Review; then commercial real estate and Employment; then U.S. Patent Applications.
6. **Out of scope:**
   - the Spaarke Cowork connector (its own next project);
   - server, Dataverse or Console changes;
   - an Office add-in for redlining;
   - Copilot Tuning;
   - jurisdictions outside the U.S.

## 3. What was built

### 3.1 On master (20 PRs, 2026-11-26 to 2026-12-06)

| Date | PR | What |
|---|---|---|
| 11-26 | #3163 | `src/accelerators` on master: engines, schemas, NDA standard, build |
| 11-26 | #3237 | Skip-and-report mode for the redline engine; reproducible .docx |
| 12-02 | #3263 | NDA review leaves acceptable fallbacks unchanged unless Aggressive |
| 12-02 | #3536 | Library review ships the redline engine it needs |
| 12-02 | #3547 | Outputs to the Cowork output folder, file cards, colour tables |
| 12-02 | #3559 | Standards line names the playbook version once |
| 12-03 | #3592 | `spaarke-` skill names (rule R3) and the Copilot registration guard |
| 12-04 | #3676, #3678, #3683, #3687 | Coordination records: third NDA review path, D7 (standalone edition, all four tiers), accelerator-claude-r2 separate |
| 12-05 | #3694 | House positions in the profile override the playbook |
| 12-05 | #3741 | No skill names a Legal for Cowork skill (D-A13) |
| 12-05 | #3746 | Topic catalogues: MSA, services, licence, DPA (task 1) |
| 12-05 | #3751 | Position seeds for the four types; sides from the catalogue (task 2) |
| 12-06 | #3759 | Synthetic golden sets + redlined variants (task 3) |
| 12-06 | #3770 | Key-term compare columns (task 4) |
| 12-06 | #3781 | Deterministic markup reader, schema `markup-changes` 0.1.0 (task 5) |
| 12-06 | #3782 | Accelerator test suites in CI (#3772) |
| 12-06 | #3790 | Move and inserted paragraph marks in accept/reject; reader 0.1.1 (#3783) |

### 3.2 Components

- **Engines:** `ooxml_redline`, `check_outputs`, `segment_clauses`, `playbook_parse`, `playbook_import`, `summary_table`, `library_grid`, `review_visuals`, `xlsx_lite`, `markup_reader`, `probe`.
- **Skills:** `spaarke-nda-review`, `spaarke-nda-library-review`, `spaarke-legal-hold-review`, `spaarke-accelerator-setup`.
- **Packages:**
  - individual base package v0.3 (live on OneDrive under `Documents/Cowork/`);
  - Agent Builder recipes for the individual advanced tier.
- **Practices:**
  - NDA (reference);
  - Legal Hold (non-contract, no sides);
  - MSA, services, licence and DPA catalogues and seeds. These are TEST content, not attorney-approved.

### 3.3 Evidence (tenant tests, `notes/poc-e2e/results.md`)

- End-to-end POC Acts 0–7.
  - The 16-NDA library review scored 375 of 384 topic cells (380 of 384 after kit corrections), for 185 credits. Microsoft's `compare-key-terms` used 259 credits and `review-contract` 449.
- Declarative-agent spike DA-1.
- Word tier tests, rounds 1 and 2.
- Three-way NDA comparison: Word, Claude, Cowork.
- Re-runs after each fix: C-2, L-1, D-1 to D-3.

## 4. What remains open

### 4.1 Active, waiting on the owner

| Item | State |
|---|---|
| Word probe WP-7 (#3266) | v0.8 uploaded 2026-11-29; owner runs 7a–7d. Then WP-8, WP-9, WP-10 and AD-1 (each needs a coordination row first; AD-1 also needs the app-id scheme) |
| Word edition `nda-review-word` | Decided 2026-11-30; not built; follows the probes |
| T-P2 re-run | Does Legal 1.0.10 capture Spaarke prompts in Cowork? Informative since D-A13 |
| Cowork housekeeping | Turn off old-name skills; re-paste the D2/D3 Agent Builder instructions; then tell the consolidation session (register row X14) |
| User guide draft | `notes/user-guide-draft.md` awaits owner review |
| Umbrella PR #2528 | Draft, unmerged |

### 4.2 Open issues and cross-project items

- **#3257:** Cowork review over the Spaarke MCP connector.
  - Gap 1 (document into the sandbox): part A can run now; part B waits on a deploy go.
  - Gap 2 (matter email): not started.
- **#3737:** D-A13 adoption. Our row is done; the issue stays open for other projects.
- **D7 single-sourcing** with the connected edition:
  - engines and package rules: in place;
  - D7-1 (NDA standard): a copy guarded by a test. Is that acceptable? Undecided;
  - D7-3 (positions schema) and D7-4 (review rules vs the server Action): each needs a task;
  - the consolidation session builds the drift checks, not this project.
- **Intake fixtures (#3592 follow-up):** owned by intake-pipeline-r1.

### 4.3 Release-quality work not started (design phases 1–3)

| Item | Success criteria |
|---|---|
| `/design-to-spec` → `/project-pipeline` (spec, tasks) | all |
| Named approving attorney; model language for every NDA topic; receiving and disclosing baselines | SC-13, SC-21, OD-22 |
| Evals: ≥ 3 cases per skill incl. a negative, on GPT and Claude, recorded | SC-9, SC-20 |
| Spaarke content comparison and generated JPS files (validated, not deployed) | SC-8, SC-17 |
| Sources and licences per practice | SC-12, SC-18 |
| Guides, IT one-pager, automation recipes, quick cards | SC-11, SC-14, SC-19 |
| Admin deploy T-14 with T-P2, T-P7, T-P8 | SC-2, SC-4 |
| Onboarding timing (Quick ≤ 5 min, Full ≤ 20 min) | SC-16 |
| Pilot dry-run sprint in a customer-like tenant | SC-14, phase 3 |
| Knowledge folders and skill (Workstream K) | SC-1 |

### 4.4 Deferred (P2/P3 backlog, team tiers, release 2)

- **Team tiers:** packages for team without IT (shared agents) and team with IT (admin deploy) are not built.
- **Package backlog** (`notes/poc-e2e/package-backlog.md`). The file has not been updated since about 2026-11-08: it marks only X2 done, although X7 (naming) and X12 (package zip, in a different shape) shipped later. It needs a reconcile pass (action B3). Open P2/P3 items include:
  - a counterparty-markup response skill (4-1; the markup reader is its input);
  - incremental and large library grids (6-6, 6-7);
  - ad hoc columns (6-8);
  - reviewer columns in Excel (6-10);
  - policy as review input (3-2, 4-2);
  - PDF input (4-3);
  - playbook lint in setup (6-2);
  - the "absence is the position" flag (X9).
- **Setup polish:** record the installed playbook; fewer approval cards per library save (gap #24); `[file_N]` placeholders (D-2c); loose `.review.json` files; card order.
- **Release 2 and later:**
  - Legal Intake, Invoice Review, commercial real estate, Employment, Patents (owner of `spaarke-patents`: OD-43);
  - the Spaarke Cowork connector project (OD-14);
  - T2/T3 platform work.

### 4.5 Owner decisions still open (design §18)

- **R1 scope:** OD-21.
- **Approving attorney:** OD-22 (OD-5).
- **Plugin structure:** OD-20.
- **Expert-demo additions:** OD-24.
- **Clean-copy content:** OD-25.
- **Confirm the detail of owner directions given 2026-11-06:** OD-39, OD-40, OD-41.
- **Naming:** OD-42 (largely settled by #3592).
- **Patents owner:** OD-43.
- **Optional matter-context skill:** OD-11.
- **D7-1:** keep the NDA standard as a copy guarded by a test, or have one embedded file?
- **Word edition:** the app-id scheme.

## 5. Action items to completion

"Complete" here means R1 as the design proposes it: **Core + NDA at release quality**, the base and advanced individual tiers, Legal Hold as the shipped non-contract example. A1 confirms or changes that. Owner = who acts; "Claude" = this session.

### Phase A — decide and unblock (owner-led)

| # | Action | Owner | Depends on | Done when |
|---|---|---|---|---|
| A1 | Confirm R1 scope: Core + NDA release quality, individual tiers; team tiers, Word edition and the four new contract types to R2 or in? | Owner | — | Scope line written into design v0.7 |
| A2 | Decision sheet: list OD-20 to OD-25, OD-39 to OD-43, OD-11, D7-1, app-id scheme, with what later decisions already settled and a recommendation each | Claude | — | Sheet in `notes/`, owner answers each |
| A3 | Name the approving attorney for NDA content (OD-22) | Owner | — | Name recorded; attorney available for C1 |
| A4 | Run Word probe WP-7 (7a–7d) | Owner | — | Results in `results.md`; Claude sends findings to specialist |
| A5 | Re-run T-P2 with the current skill and Legal 1.0.10 (MCP off) | Owner (Claude can drive Cowork in Chrome) | — | Result recorded; skill descriptions changed if capture holds |
| A6 | Cowork housekeeping: old-name skills off, re-paste D2/D3 recipes | Owner | — | Claude tells consolidation (row X14) |
| A7 | Review the user guide draft | Owner | — | Comments back; Claude revises |

### Phase B — specify (Claude-led)

| # | Action | Owner | Depends on | Done when |
|---|---|---|---|---|
| B1 | Design v0.7: fold in the post-v0.6 decisions (four tiers, skills first, D7, D-A13, house positions, Word edition, Phase 1 contract types), the A1 scope and A2 answers; refresh §16 phases and §17 criteria | Claude | A1, A2 | Owner approves v0.7 |
| B2 | Success-criteria audit: each SC-1 to SC-21 marked met / partly / not met with evidence | Claude | — | Table in v0.7 |
| B3 | Reconcile `package-backlog.md` with what shipped; close or re-rank each item | Claude | — | Backlog current |
| B4 | `/design-to-spec` → `spec.md`; `/project-pipeline` → tasks and `TASK-INDEX.md` | Claude | B1–B3 | Tasks ready to execute |

### Phase C — build what R1 still lacks (tasks from B4; expected content)

| # | Action | Owner | Depends on | Done when |
|---|---|---|---|---|
| C1a | Draft model language for the 19 NDA topics that lack it, plus the receiving and disclosing baselines, from sources that allow it; marked as drafts | Claude | none (starts now) | 24/24 drafted |
| C1b | Attorney approves (or edits) the drafts; record approval and as-of date | Attorney | A3, C1a | SC-13 |
| C1c | Release-build gate: every baseline topic has model language (must-fire and must-not-fire fixtures) | Claude | C1a | SC-21 (content half) |
| C2 | Remaining P1 package items from B3 (e.g. terminology gate, quick cards, version stamp, Archive/ handling, primary-topic rating) | Claude | B3 | Gates pass and fail on fixtures (SC-3) |
| C3 | Setup polish: record the installed playbook, fewer approval cards, placeholders, output clutter | Claude | B4 | Re-run in Cowork clean |
| C4 | D7-3 positions schema alignment and D7-4 review-rule alignment (with specialist and intake) | Claude + other sessions | specialist's Phase 1 schema | Drift checks (consolidation) pass |
| C5 | #3257 gap 1 part A now; part B after the deploy go; gap 2 if in scope | Claude, owner go | owner deploy go | Results in the spe-file-probe README |
| C6 | Word edition deferred to R1.1/R2 (A1). The probes WP-7 to WP-10 keep running as cheap evidence; `nda-review-word` is not built in R1 | Claude + owner runs | A4 | Probe results recorded |
| C7 | ~~Team-tier packages~~ deferred to R1.1/R2 (A1, 2026-12-06) | — | — | — |
| C8 | Verbatim-wording rule (§5.7-14) in the NDA review and library-review skills, plus a deterministic check in `check_outputs` (any new edit-plan field agreed with intake and specialist first) | Claude | C1a | Check fires on a seeded paraphrase and passes verbatim use; eval case in D1 (SC-21) |

### Phase D — prove release quality

| # | Action | Owner | Depends on | Done when |
|---|---|---|---|---|
| D1 | Evals: ≥ 3 cases per skill incl. negatives, on GPT and Claude; Cowork acceptance runs | Claude (owner for tenant runs) | C1 | SC-9, SC-10, SC-20 recorded |
| D2 | Spaarke content comparison for NDA; generate JPS files, validate, file Spaarke gaps as issues | Claude | C1 | SC-8, SC-17 |
| D3 | `sources.md` and licence check per shipped practice | Claude | — | SC-12, SC-18 |
| D4 | Guides, IT one-pager, automation recipes, quick cards; wire the user guide into `package_docs.py` (own PR to master) | Claude | A7 | SC-11, SC-14, SC-19 |
| D5 | Admin deploy T-14 with T-P2, T-P7, T-P8; second-user sharing | Owner + Claude | coordination rows | SC-2, SC-4 |
| D6 | Onboarding timing on a fresh account | Owner + Claude | C3 | SC-16 |
| D7 | Make `accelerator-tests` a required CI check from 2026-12-13 (decided: after one clean week) | Owner sets branch protection | a clean week | Required check on |

### Phase E — pilot and close

| # | Action | Owner | Depends on | Done when |
|---|---|---|---|---|
| E1 | Sprint runbook; dry run with a practice lead in a customer-like tenant (OD-3) | Owner + Claude | D-phase | Dry run ≤ 5 days, before/after timed |
| E2 | Land the remaining work-branch content on master; close or merge #2528 | Claude, owner go | — | No unique content left on the branch |
| E3 | Wrap-up: `/test-diet`, doc-drift audit, archive the project | Claude | E1, E2 | Project archived |
| E4 | Capture R2 as idea issues: Legal Intake, Invoice Review, CRE, Employment, Patents, the connector project, deferred P2/P3 items | Claude | A1 | Issues filed |

**Decisions taken 2026-12-06** (`decision-sheet-2026-12-06.md`): A1 = option 1, and A2 rows 2–14 as recommended. Only the attorney's name (A3) is still open. A1 and A2 are done.

**Suggested order to start:** A1 and A2 together (they drive everything else), A3 and A4 in parallel because they take calendar time, then B1–B4.
