# Project Plan: Spaarke Legal AI Accelerator for Claude (r2)

> **Created**: 2026-12-12 by project-pipeline · **Source**: `spec.md` (FR-01…FR-12)

## 1. Executive Summary

**Purpose.** Ship v1 of the Claude edition: one plugin zip, `spaarke-legal`, built from r1's `src/accelerators/` with
a Claude target, platform tokens, generated positions seeds and a README.

**Scope.** v1 only. v2 connected mode is out of scope (spec Out of Scope).

**Estimated effort.** 8–12 working days, plus the owner's time for live tests (about 2–3 hours across Phase 0 and
Phase 3).

## 2. Architecture Context

### Design Constraints
- Single source (D7): the standard, engines, schemas and topic ids, review rules and package rules come from
  `src/accelerators/`; the Claude target adds no second copy (NFR-03).
- Read the standard through `accelerator.yaml` `standard:` only.
- The Cowork package bytes don't change (NFR-04); a golden test proves it.
- Scripts: Python 3.11+, stdlib + lxml + python-docx, no network or LLM calls, no secrets (NFR-01, NFR-02).
- Shared skills name no Microsoft or Anthropic legal skill (D-A13 rule 4); no disclaimers (D7 amended).
- Every change to a shared item is preceded by a shared-change notice to accelerator-r1 (FR-02).

### Key Technical Decisions
- Extend the existing Claude output in `build_accelerator.py`; no new build script.
- Platform tokens extend the `{{version}}` mechanism (`gates.py` `VERSION_TOKEN`).
- The seed writer lives in `core/engines` with a CLI, like `render_word_playbook.py`.
- The `commercial-legal` seed is a section only, generated purely from the standard.

### Discovered Resources

**ADRs**
- ADR-038, testing strategy: behaviour tests, must-fire and must-not-fire controls, deletion safety.
- ADR-013, ADR-028, ADR-052: v2 only (AI in the BFF, auth, workload placement). Not applicable to v1.

**Constraints**
- `.claude/constraints/testing.md`: testing rules.
- `.claude/constraints/copilot-tenant.md` R3: skill naming regex; test artifacts carry `test`.
- `projects/spaarke-ai-platform-consolidation-r1/coordination/README.md`: the shared-change notice process.
- `research.md` §9–§10: D7, D7 amended, D-A13 rules 4–5.

**Skills**
- `task-execute` (every task), `code-review` and `adr-check` (quality gates), `conflict-check` (open PRs #2528 and
  #3266 touch the same files), `push-to-github`.
- `researcher` agent: Claude platform behaviour questions.

**Knowledge docs**
- `docs/standards/TEST-ARCHITECTURE.md`, `docs/adr/ADR-038-testing-strategy.md`.
- `src/accelerators/README.md`.
- `notes/research/claude-install-and-runtime.md` (§1.4 zip rules, §9 recipe).
- `notes/research/claude-for-legal-synopsis.md` (profile and NDA triage positions).
- `notes/research/anthropic-legal-catalogue-and-m365-connector.md`.

**Canonical code to copy or extend**
- `src/accelerators/build/build_accelerator.py`: the existing Claude output (around lines 350–360).
- `src/accelerators/build/build_package.py`: package assembly and the `manifest.json` with SHA-256.
- `src/accelerators/build/gates.py`: `VERSION_TOKEN`, version stamping, `lint_skill`, `RESERVED_NAMES`,
  `lint_plugin`, `lint_package`.
- `src/accelerators/build/package_docs.py` and its `ReadMeTests`: README text checked step by step.
- `src/accelerators/core/engines/render_word_playbook.py` and `playbook_parse.py`: the CLI writer pattern for the
  seed writer.

**Scripts**
- `src/accelerators/build/Build-Package.ps1`, `Build-Accelerator.ps1`.

**Test commands (as CI runs them)**
- Install: `pip install lxml==6.1.3 python-docx==1.2.0 PyYAML==6.0.3 jsonschema==4.26.0`.
- `src/accelerators/build/tests`: `python -B -m unittest discover -s .`
- `src/accelerators/core/engines`: `python -B -m unittest discover -s tests`
- Baseline on 2026-12-12: 174 build tests pass (1 skipped), 283 engine tests pass.

**Dataverse:** none.

## 3. Implementation Approach

### Phase Structure
- Phase 0: spike and live tests L1–L3.
- Phase 1: coordination.
- Phase 2: build.
- Phase 3: live validation and hand-off.
- Wrap-up.

### Critical Path
001 spike (L1 decides `script_dir`) → 010 notice → 020 tokens → 021 Claude target → 022 gates → 030 L1 rerun on the
real zip → 031 L4–L8 → 040 shared PR → 090 wrap-up. The seed writer (024), the lint names (023), the README (025) and
3.11 CI (026) run in parallel after 010.

## 4. Phase Breakdown

### Phase 0: Spike (FR-01)
- **Objectives:** settle where the engines run on Claude, the scripts' working directory, Word behaviour and where
  Anthropic's plugins look for positions.
- **Deliverables:** a hand-built test zip (named with `test`); `notes/live-tests/L1.md`, `L2.md`, `L3.md`; a decision
  on `{{script_dir}}`.
- **Inputs:** today's Claude output from `build_accelerator.py`; the owner's account.
- **Dependencies:** the owner runs the uploads, sign-ins and checks in the Claude apps; the session writes the steps
  and records the evidence.

### Phase 1: Coordination (FR-02; FR-03 done 2026-12-12)
- **Deliverables:** a shared-change notice to accelerator-r1 listing each shared file and change, recorded in
  `research.md`.

### Phase 2: Build (FR-04 to FR-09, FR-12)
- **Deliverables:**
  - platform tokens with a byte-identical golden test;
  - the `spaarke-legal` zip target;
  - Claude zip gates with controls;
  - Anthropic names in `RESERVED_NAMES`;
  - the seed writer and its drift test;
  - the Claude README with tests;
  - a Python 3.11 CI run.
- **Dependencies:** Phase 0 (`script_dir`), Phase 1 (notice).

### Phase 3: Live validation and hand-off (FR-10, FR-11)
- **Deliverables:**
  - L1 rerun on the real zip, with a provenance check;
  - `notes/live-tests/L4.md` to `L8.md`;
  - the README updated from L5, L7 and L8;
  - the shared-file PR opened for accelerator-r1's review.

### Wrap-up (090)
- **Deliverables:** test-diet, lessons learned, the project CLAUDE.md pruned, research.md status updated.

## 5. Dependencies

### External Dependencies
- The owner's Claude account, with code execution, Claude Desktop, Claude for Microsoft 365, the M365 connector, and
  Anthropic's `legal` and `commercial-legal` plugins.
- The `claude` CLI for `claude plugin validate` (optional).

### Internal Dependencies
- accelerator-r1 reviews the shared files.
- specialist-legal-agents-r1 provides the G6 task set for L8.
- Open PRs #2528 and #3266 touch `gates.py`, `package_docs.py` and `ci-standalone-checks.yml`: rebase on whichever
  merges first.

## 6. Testing Strategy
- **Unit and behaviour tests** in the accelerator suites:
  - golden byte-identity for the Cowork package;
  - one must-fire test per zip rule, plus a must-not-fire test;
  - seed drift tests;
  - README step tests;
  - `description-handoff` must-fire and must-not-fire tests.
- **CI:** `accelerator-tests` runs on Python 3.13 and 3.11.
- **Acceptance:** live tests L1–L8 on the owner's account, recorded with evidence.

## 7. Acceptance Criteria

### Technical Acceptance
- spec Success Criteria 1–4 and 9: the build, golden, drift, lint and CI results.

### Business Acceptance
- spec Success Criteria 5–8: the live runs, provenance, README and live-test records.
- The owner accepts the zip for emailing.

## 8. Risk Register

| Risk | Mitigation |
|---|---|
| Chat runs scripts from another working directory | Phase 0 first; `{{script_dir}}` token |
| Word doesn't run scripts | Instruction-only Word steps |
| Anthropic's plugins take Spaarke's tasks | Hold the recommendation until L8; D-A13-style scoping |
| Conflicts with r1's open PRs | Notice first; small PR; rebase |
| `.py` zips quarantined | Download URL (an unresolved question for the owner) |
| Engines need a fix for 3.11 | Fix is a shared change: notice first, then r1 reviews |

## 9. Next Steps
1. Task 001: build the test zip and hand the owner the L1–L3 steps.
2. Task 010: send the shared-change notice.
3. Run the Phase 2 tasks in their parallel groups (`tasks/TASK-INDEX.md`).
