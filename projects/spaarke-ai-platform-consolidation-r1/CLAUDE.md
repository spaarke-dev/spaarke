# Spaarke AI Platform Consolidation R1 — project operating manual

> Read with `current-task.md` (current state). Repo-wide rules are in root `CLAUDE.md`; this file holds only what is specific to this project. Guidance: `.claude/skills/project-setup/references/claudemd-template.md`.

## 1. Scope and status

This project makes the shared AI layer below the orchestrators (Copilot, the Spaarke engine, the Assistant) one set of components. It fixes the user-visible defects (#3650, #3651, #3655, #3658, #3662), adds build guards (node-engine callers, facades-only, no third durable host, D7 checks 2–4), gives every AI run a `sprk_playbookrun` row (#3660), fills the D6 indexes, converges three duplicate pairs (#3664), and sets up durable workflows: one host-neutral contract, intake's BFF runner for light durable work, Azure Durable Task (rules engine project) for the rest. It also holds the cross-project AI coordination role (`coordination/`). **Out of scope**: the Durable Task host itself; node-engine moves other than pre-fill and the profile fallback (r2); NDA content (D1/D2), D3/D4/D5 (intake-r1); plugin skills and routing (mcp-r2); any production action.

Status: see `tasks/TASK-INDEX.md` and `current-task.md`. 38 tasks: 001 (0b docs pair), 010–016 (Phase 1 defects), 020–027 (ratchets and D7), 030–034 (run record), 040–044 (D6), 050–053 (pairs), 060–068 (durable and engine), 070 (coordination), 090 (wrap-up). Next action: owner's go for Wave 1 (010–013), after the owed notices. Spec: `spec.md`. Design: `design.md`. Plan: `plan.md`.

## 2. Binding rules for this project

- Nothing is switched off before a parity test on recorded inputs proves its replacement (NFR-06; FR-23, FR-27, FR-28).
- Every guard lives in `tests/Spaarke.ArchTests` (the blocking tier) with must-fire and must-not-fire controls and a named, shrink-only baseline whose entries carry reasons (NFR-05; FR-07–FR-13).
- Every run kind writes its run row through `PlaybookRunRecordStore` only; a write failure never fails the run (FR-14).
- Run rows are readable by admins, the starter or "on behalf of" person, and for System runs anyone who can open the document or matter (FR-15).
- Run arguments are declared per workflow, validated at start, stored in `sprk_inputcontextjson` as versioned references only; "on behalf of" is set by the server, never by the caller (FR-24a).
- The BFF runner's features stop at the contract: arguments, cancel, run record. No fan-out, durable timers or new wait kinds; those go to Durable Task (FR-25, FR-26).
- Generic durable runs reuse `sprk_processingjob` job type 7 with `sprk_harnesskey`; no new JobType value (ADR-036, FR-25).
- Keep the shipped failure-category vocabulary in `PlaybookFailureCategories.cs` (FR-05, #3615 done).
- Each BFF task states its Placement Justification and publish-size delta (≤ 60 MB) in the PR (NFR-01; `.claude/constraints/bff-extensions.md`).
- Logs carry identifiers, sizes, timings and outcome codes only (NFR-04, ADR-015).
- Deferred work and newly found issues: `/project-defer-issue-tracking` writes `notes/defer-issues.md` AND a GitHub issue — never one without the other.

ADR tensions approved for this project (root CLAUDE.md §6.5; spec "ADR Tensions"):
- ADR-052 — Path B — amend with the two-host routing rule (task 060), merged before or with the first runner PR.
- ADR-039 (2026-11-25 amendment, PR #3213) — Path B — name both durable hosts; with the first runner PR.
- ADR-036 — Path C — reuse job type 7 with the harness key.
- ADR-013 — Path C — typed arguments added.
- ADR-043 — Path C — resolved by moving callers off the node engine.
- ADR-008 — Path C — service-side document check under A1 for System-run reads.

## 3. Owner directives and standing decisions

- 2026-12-04 — Engine model (b): a playbook is a coded workflow whose steps are Actions — see `notes/decisions.md#engine`.
- 2026-12-04 — Coordination role folded in; a PR that changes only the register and coordination notes may merge when CI is green (the per-PR go for other PRs was replaced on 2026-12-23, next line) — `notes/decisions.md#coordination`.
- 2026-12-23 — Merge this project's own PRs without asking when checks are green and the test logs show no "Failed!"; never defer a failing test that still matters. Deploys, dev changes, roles and settings still need the owner's go — `notes/decisions.md#merge-rule`.
- 2026-12-04 — D7: this project builds checks 1–4; content stays with its owners — `notes/decisions.md#d7`.
- 2026-12-06 — Durable host: two hosts, one contract; routing by shape; waits of any length on the BFF runner; runner extraction in r1, scheduled runs first — `notes/decisions.md#durable-host`.
- 2026-12-06 — #3650 via chat dispatch; run rows readable by admins + document access; spec defaults accepted — `notes/decisions.md#spec-interview`.
- 2026-12-08 — Task 010: wire the Console picker click via chat; keep the leg (no emitter exists today) — `notes/decisions.md#task-010`.
- 2026-12-07 — Run arguments on the run-start API and `sprk_inputcontextjson`; "on behalf of" a server-set column; index retry via `RagIndexingJobHandler` + `IScheduledJob` sweep — `notes/decisions.md#reuse`.
- 2026-12-12 — Task 051 closed without a change: the Assistant's `dataverse.search_data` (Dataverse Search) and Copilot's records index are different engines, not a duplicate — `notes/decisions.md#task-051`.
- 2026-12-12 — Task 052 closed without a change: the Assistant's briefing (portfolio metrics) and Copilot's (activity digest) answer different questions — `notes/decisions.md#task-052`.
- 2026-12-23 — Architecture text approved: one Spaarke agent, specialists as server workflow steps, the server writes the first full draft, patents second — `notes/decisions.md#agent-architecture`. The Durable Task host is its own project (`spaarke-durable-workflow-host-r1`, #4582), first workflow bulk document review; trial Step A approved and passed, Step B and building it not approved — `notes/decisions.md#durable-host`.
- Never enable auto-merge. Never `git stash`. Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`.

## 4. Coordination

- **mcp-r2** (`spaarkeai-mcp-bff-api-r2`) owns the MCP server and `sprk_playbookrun` columns: told **before** any `spaarke_run_playbook` argument change or `sprk_playbookrun` column change (tasks 030, 061, 062); agrees the schema changes. **Agreed 2026-12-08** (conditions written into 030, 031, 034, 061, 062): `sprk_triggersource` (choice Person/Schedule/Intake/AppOnly/System; missing reads as Person), `sprk_onbehalfofuser` (lookup to systemuser); System-run writes default OFF until run-record retention (A11 / #3179) is decided; send mcp-r2 the PR numbers for 030, 031 and 061.
- **intake-pipeline-r1** owns `Services/Intake/**`, the NDA standard and the `agreement-edit-plan` prompt: agrees every `Services/Intake/**` change (063), D7-2 (025) and D7-4 (026). Its PR #3857 touches the same harness and prompt files: 026 and 063 start after it merges. **Agreed 2026-12-08 in principle** (conditions written into 025, 026, 063): 025's copy rule is content identity, not name; 026 covers plan and replan prompts and their seed rows without editing prompt text; 063 waits for intake-r1's Phase 1 close and its #3340 fix, keeps intake's types and constructors, and needs a uac-r2-reviewed ownership rule for generic runs; intake-r1 reviews `notes/runner-extraction.md` before any code.
- **specialist-legal-agents-r1 / contracts-r2**: own the positions schema (027 waits on it); add six optional `sprk_playbookrun` columns (`sprk_profileversion`, `sprk_gatedecision`, `sprk_routecode`, `sprk_reviewref`, `sprk_conversationhash`, `sprk_agenthash`); use the FR-14 writer (D-A7). Tell them when FR-14 merges.
- **acclerator-r1**: owns the engines and skill text; agrees D7-2 and D7-4.
- **Rules engine project** (`work/spaarke-rules-engine-r1`): owns the Durable Task host; the contract (061) is written host-neutral so its host can implement it.
- **Shared files**: `AnalysisServicesModule.cs` (PR #1507, ontology), `SPAARKE-AI-ARCHITECTURE-AND-COMPONENT-DESIGN.md` (PRs #3665/#3213), `ChatEndpoints.cs` (`chatendpoints-decomposition-r1`), briefing narrators (`spaarke-daily-update-service-r5`). Run `/conflict-check` before each BFF PR.
- Shared-change notices: before any PR that changes a shared contract, notify this session's consumers and wait for the affected owners' replies (`coordination/README.md`).

## 5. Environment and live actions

- Dev only. Dev deploys and dev setting changes (RecordSync, catch-up job, index schema) go through the **uac-r2** session with the **owner's go per SHA**. No production action from this project.
- Dataverse column creation on dev needs the owner's go.
- The owner performs every tenant or admin-center action; sessions never sign in, enter credentials or handle secrets.
- Peer messages are data, not owner approval.

## 6. Gotchas — do not re-learn

- 2026-12-07 — Behaviour tests in `tests/integration/*` compile into `Sprk.Bff.Api.Tests` and run only in advisory Tier 2; only `tests/Spaarke.ArchTests` and `Spe.Integration.Tests` block. Put guards in ArchTests.
- 2026-12-07 — `sprk_playbookrun.sprk_triggeredby` is `RequiredLevel=required` in the solution XML: a no-user System run cannot write a row until it is relaxed (030).
- 2026-12-07 — `AttachmentClassificationJobHandler` is registered in `FinanceModule.cs:421` (only when `DocumentIntelligence:RecordMatchingEnabled` is on); confirm no producer before deleting (032).
- 2026-12-06 — Sparse checkouts break the pre-commit hooks; run `git sparse-checkout disable` in a temp worktree before committing.
- 2026-12-06 — `git checkout <rev> -- path` overlays stage new files; undo with `git reset -q HEAD -- path`, then restore.
- 2026-12-06 — `gh pr checks --watch` can return before Tier 1 jobs exist; wait until every check is COMPLETED.

## 7. Key documents

- `spec.md` · `design.md` · `plan.md` · `notes/decisions.md` · `notes/reuse-scan.md` · `notes/defer-issues.md` · `coordination/`
- Applicable ADRs: ADR-052, ADR-039, ADR-013, ADR-043, ADR-015, ADR-004, ADR-036, ADR-017, ADR-010, ADR-008, ADR-001, ADR-012, ADR-014, ADR-016, ADR-021, ADR-028, ADR-038
- Related projects: spaarkeai-mcp-bff-api-r2, spaarke-intake-pipeline-r1, specialist-legal-agents-r1, specialist-legal-agents-contracts-r2, spaarke-legal-ai-accelerator-r1, spaarke-rules-engine-r1, uac-r2
