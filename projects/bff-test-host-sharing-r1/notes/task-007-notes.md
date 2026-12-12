# Task 007 notes — template and capability index in .claude files

- `.claude/constraints/testing.md`: "Integration-first AAA" example replaced by the two blocks from `tests/CLAUDE.md`
  (fixture + `SharedHostTest<T>` test class) with a pointer to the canonical copy; Last Reviewed 2026-12-09. No MUST/MUST NOT
  line changed (checked with `git diff | grep MUST` → none).
- `.claude/patterns/CAPABILITY-INDEX.md`: rows 68 (SharedHost building blocks) and 69 (leak-check runner). ADR cited by its
  docs path (`docs/adr/ADR-038-testing-strategy.md`): there is no `.claude/adr/ADR-038-*` concise file.
- `.claude/patterns/testing/integration-tests.md`: one Key Rule bullet pointing at rows 68–69, the template, the leak check and the ratchet.
- `scripts/quality/Test-InstructionPaths.ps1`: 0 new missing paths (baseline 18).
- Conflict check: open PR #3213 also edits CAPABILITY-INDEX.md (soft warn; we only append rows 68–69 after row 67 — if #3213 adds
  rows with the same numbers first, renumber ours at merge).
- Quality gates: docs-only `.claude/` change, no `tests/**` file → Step 9.5 skip allowed; the Phase 0 PR (task 008) review covers it.
- Portfolio sync (9.6) batched into task 008.

rework: none task 007
