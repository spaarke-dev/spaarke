# Spaarke Legal AI Accelerator for Claude (r2) — project operating manual

> Read with `current-task.md` (current state). Repo-wide rules are in root `CLAUDE.md`; this file holds only what is
> specific to this project. Guidance: `.claude/skills/project-setup/references/claudemd-template.md`.

## 1. Scope and status

This project ships v1 of the Claude edition of the Spaarke Legal AI Accelerator. v1 is one plugin zip,
`spaarke-legal-v<version>.zip`, built by extending r1's `src/accelerators/` build. It carries r1's four skills with
build-time platform tokens, positions seeds generated from the declared NDA standard, and a Claude README. Out of
scope:
- v2 connected mode (server, connector, OAuth, BFF);
- scheduled work, Foundry-mode Word, commands, agents and hooks;
- any copy of Anthropic's plugins or templates;
- new practices.

Tasks: phases 0 (spike, 001), 1 (notice, 010), 2 (build, 020–026), 3 (live validation and PR, 030–040), 9 (wrap-up,
090). Tasks 001, 010, 030, 031 and 040 involve the owner or outward actions, so they run in the main session.
Status: see `tasks/TASK-INDEX.md` and `current-task.md`. Spec: `spec.md`. Design: `design.md`. Plan: `plan.md`.
Research and coordination log: `research.md`.

## 2. Binding rules for this project

- MUST read the NDA standard through `src/accelerators/practices/nda/accelerator.yaml` `standard:`, never through a
  file name (FR-07; notice process).
- MUST send a shared-change notice to accelerator-r1 before changing anything under `src/accelerators/` or the
  `accelerator-tests` CI job; the shared changes go in a PR that accelerator-r1 reviews (FR-02; owner, 2026-12-12).
- MUST keep the Cowork package byte-identical apart from changes agreed with accelerator-r1 (FR-04, NFR-04).
- MUST ship every new gate with must-fire and must-not-fire controls (FR-04, FR-06, FR-08; ADR-038).
- MUST keep the single source: no second copy of the standard, engines, schemas or topic ids, review rules or package
  rules (NFR-03, D7).
- MUST keep scripts Python 3.11-safe, using only the stdlib, lxml and python-docx, with no network or LLM calls and
  no secrets (NFR-01, NFR-02).
- MUST NOT name a Microsoft or Anthropic legal skill in a shared skill (FR-08, D-A13 rule 4).
- MUST NOT add disclaimers to outputs. Only the `review_basis` provenance line appears (FR-10, D7 amended).
- MUST NOT copy Anthropic template text into the seeds (FR-07).
- MUST NOT recommend installing Anthropic's legal plugins in the README until L8 passes (FR-09; owner Q8).
- Test zips carry `test` in their name; the product zip never does (copilot-tenant R3 naming carried over).
- Deferred work and newly found issues: `/project-defer-issue-tracking` writes `notes/defer-issues.md` AND a GitHub
  issue, never one without the other.

ADR tensions approved for this project (root CLAUDE.md §6.5): none.

## 3. Owner directives and standing decisions

- 2026-11-07 — v1 is a basic get-started kit, "email a zip"; not an enterprise solution (research.md §7).
- 2026-12-04 — D7: v1 is the sanctioned standalone edition; single-source five items; no output disclaimers
  (research.md §9).
- 2026-12-04 — r2 stays a separate project, not folded into r1.
- 2026-12-05 — D-A13: Legal for Cowork is off; rules 4–5 apply to shared skills (research.md §10).
- 2026-12-12 — §8.6 answers:
  - start now against master;
  - positions first;
  - `commercial-legal` is the primary seed, `legal.local.md` the second;
  - Pro and up, with the consumer-terms notice;
  - Foundry Word mode in v2;
  - live tests on the owner's account;
  - hold the Anthropic-plugin recommendation until L8 (research.md §8.6).
- 2026-12-12 — Spec interview:
  - the plugin name is `spaarke-legal` (permanent);
  - r2 builds the shared changes and r1 reviews them;
  - the Phase 0 spike runs first;
  - the seed is the NDA triage positions section only (spec Owner Clarifications).

Full log: `notes/decisions.md`.

## 4. Coordination

- **accelerator-r1** (session `local_733112e7-19ce-4e32-bf88-fa257400f6a8`) owns `src/accelerators/`: the engines,
  the NDA standard, the shared skills, `gates.py`, `package_docs.py` and the build. r2 sends notices and opens the PR;
  r1 reviews.
- **Open PRs on the same files:** #2528 (`ci-standalone-checks.yml`, `package_docs.py`) and #3266 (`gates.py`, build
  tests). Run `conflict-check` before each shared-file commit; rebase on whichever merges first.
- **spaarke-ai-platform-consolidation-r1** runs the notice process
  (`projects/spaarke-ai-platform-consolidation-r1/coordination/README.md`). v1 needs no tenant register row. Tell it
  when v2 design starts.
- **specialist-legal-agents-r1** (`local_4b9e6f54-af11-4f41-854e-60f66968649b`): the G6 task set for L8; D-A13
  tracking issue #3737.
- **intake-pipeline-r1**: the server's `review_basis` and provenance wording, which v1 mirrors.

## 5. Environment and live actions

- **Live tests run in the owner's own Claude account.** The owner does every upload, sign-in, plugin install and
  connector connect; sessions write the steps and record the evidence the owner reports. Sessions never type
  passwords or sign in for the owner.
- **No Spaarke environment, tenant, Dataverse or BFF is used in v1.** The Microsoft dev-tenant rules (copilot-tenant
  R1, R2, R4–R8) don't apply to uploads to the owner's Claude account.
- **Local test setup:** create a venv with the pinned CI deps (`lxml==6.1.3 python-docx==1.2.0 PyYAML==6.0.3
  jsonschema==4.26.0`). The machine's global Python 3.13 has none of them.
- **Never commit real client NDAs.** Test documents come from the `evals/corpus` sample set.

## 6. Gotchas — do not re-learn

- 2026-12-12 — The branch predated `src/accelerators/` on master. Master is now merged in (4b79697793); keep it
  current before shared-file work.
- 2026-12-12 — `gh pr list --json files` is blocked by a hook (it truncates at 100 files). Use
  `gh api --paginate repos/spaarke-dev/spaarke/pulls/<n>/files`.
- 2026-12-12 — Run the suites the way CI does: from `build/tests` with `discover -s .`, and from `core/engines` with
  `discover -s tests`. Discovering from `src/accelerators` fails with "Start directory is not importable".
- 2026-12-06 — Edit issue #3737's body through a file (`gh issue view --json body -q .body > f`, edit, then
  `--body-file`), or PowerShell flattens the line breaks.

## 7. Key documents

- `spec.md` · `design.md` · `plan.md` · `research.md` · `notes/decisions.md` · `notes/defer-issues.md`
- `notes/research/` (the five research reports) · `notes/live-tests/` (L1–L8 records)
- Applicable ADRs: ADR-038 (testing). v2 only: ADR-013, ADR-028, ADR-052.
- Related projects: `spaarke-legal-ai-accelerator-r1`, `spaarke-ai-platform-consolidation-r1`,
  `specialist-legal-agents-r1`, `spaarke-intake-pipeline-r1`.
