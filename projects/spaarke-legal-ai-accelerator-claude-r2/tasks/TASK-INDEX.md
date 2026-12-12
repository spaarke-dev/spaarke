# Task Index — spaarke-legal-ai-accelerator-claude-r2

> Created 2026-12-12 by project-pipeline (task-create). Spec: `../spec.md`. Plan: `../plan.md`.
> Status tokens: `[open]` `[wip]` `[done]` `[escalated]` `[blocked]` `[cancelled]` `[deferred]` (task-create Step 5).

| ID | Title | Phase | Status | Dependencies | Parallel | Rigor | Model / effort |
|----|-------|-------|--------|--------------|----------|-------|----------------|
| 001 | Phase 0 spike: test zip and live tests L1-L3 | 0 | 🔲 [open] | none | — (owner in the loop) | STANDARD | opus / high |
| 010 | Send the shared-change notice to accelerator-r1 | 1 | 🔲 [open] | 001 | — (outward message) | MINIMAL | sonnet / medium |
| 020 | Platform tokens in shared skills with a byte-identical Cowork golden test | 2 | 🔲 [open] | 010 | Group A | FULL | opus / high |
| 024 | Positions seed writer in core/engines with drift test | 2 | 🔲 [open] | 010 | Group A | FULL | sonnet / high |
| 025 | Claude README variant in package_docs.py | 2 | 🔲 [open] | 010 | Group A | FULL | sonnet / high |
| 026 | Python 3.11 run of the accelerator suites in CI | 2 | 🔲 [open] | 010 | Group A | STANDARD | sonnet / medium |
| 023 | Add Anthropic legal skill names to description-handoff | 2 | 🔲 [open] | 020 | Group B | STANDARD | sonnet / medium |
| 021 | Claude zip target spaarke-legal-v<version>.zip | 2 | 🔲 [open] | 020, 024, 025 | Group B | FULL | sonnet / xhigh |
| 022 | Claude zip-rule gates with controls | 2 | 🔲 [open] | 021, 023 | — (file overlap with 021, 023) | FULL | sonnet / high |
| 030 | L1 rerun on the real zip and provenance check | 3 | 🔲 [open] | 022, 026 | — (owner in the loop) | STANDARD | sonnet / high |
| 040 | Open the PR for accelerator-r1 review | 3 | 🔲 [open] | 030 | — (outward action) | STANDARD | sonnet / medium |
| 031 | Live tests L4-L8 and README updates | 3 | 🔲 [open] | 030 | — (owner in the loop) | STANDARD | sonnet / high |
| 090 | Project wrap-up | 9 | 🔲 [open] | 031, 040 | — | FULL | sonnet / high |

## Critical path

001 → 010 → 020 → 021 → 022 → 030 → 031 → 090. Task 020 is the riskiest, because it touches four shared skills and
promises byte-identical Cowork output.

## High-risk items

- **020:** the byte-identical Cowork golden test. Zip timestamps may differ, so compare file bytes, not the zip
  container, unless the build is already reproducible.
- **001 and 030:** these depend on the owner's time and on Claude's behaviour, which may have changed since the
  research (the Chat + Cowork Desktop rollout).
- **Open PRs #2528 and #3266** touch `gates.py`, `package_docs.py` and the CI file. Run conflict-check before each
  shared-file commit.

## Parallel Execution Plan

Phase 0 to 1:
- Wave 0 (sequential, main session): 001, then 010. Owner in the loop and outward message — goal-eligible: NO (live
  tests and an outward message; 1-task waves)

Phase 2:
- Wave 1 (parallel, 4 agents): 020, 024, 025, 026. Prerequisite: 010. — goal-eligible: NO (020 is a cross-cutting
  change with a judgment boundary on byte identity)
- Wave 2 (parallel, 2 agents): 023, 021. Prerequisite: Wave 1. — goal-eligible: NO (2-task wave)
- Wave 3 (sequential): 022. File overlap with 021 and 023. — goal-eligible: NO (1-task wave)

Phase 3:
- Wave 4 (sequential, main session): 030, then 040, then 031. Owner in the loop and outward actions — goal-eligible:
  NO (live tests, push and PR)

Wrap-up:
- Wave 5 (sequential): 090 — goal-eligible: NO (1-task wave)

## Parallel Execution Groups

Tasks in the same group can run at the same time once their prerequisites are met.

| Group | Tasks | Prerequisite | Files Touched | Safe to Parallelize |
|-------|-------|--------------|---------------|---------------------|
| A | 020, 024, 025, 026 | 010 ✅ | 020: four shared SKILL.md files, `gates.py`, `build_accelerator.py`, `test_platform_tokens.py` · 024: `core/engines/positions_seed.py` and its test · 025: `package_docs.py`, `test_claude_readme.py` · 026: `ci-standalone-checks.yml` | ✅ Yes (disjoint) |
| B | 023, 021 | Group A ✅ | 023: `gates.py`, `test_gates.py` · 021: `build_accelerator.py`, `build_package.py`, `test_claude_package.py` | ✅ Yes (disjoint) |

**How to run a group:** confirm every prerequisite is complete, then call the Agent tool with one task-execute sub-agent
per task, all in ONE message. Wait for all of them to finish before starting the next group. Tasks 001, 010, 030, 031
and 040 involve the owner or outward actions, so they run only in the main session.
