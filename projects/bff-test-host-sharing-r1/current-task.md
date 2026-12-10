# current-task — bff-test-host-sharing-r1

**State (2026-12-09 late evening UTC):** design.md owner-approved ("Approve, start R1"). W-ARCH (design §13) DONE and
merged: R1 #4005, R4 #4011, R3 #4015, R5 #4014. Only W-ARCH leftover: spec FR-14, lower Tier 1 `arch-tests` cap
30 → 15 min after 7 days of measured green runs (from ~2026-12-16).

**Branch / worktree:** `claude/test-host-sharing-bfdc65` in worktree friendly-nash-415e28, merged with origin/master,
pushed (112ec6cd3e). No PR for this branch (it carries design, baseline, spec, ledger
`TestInfrastructure/TestHostStartLedger.cs`); Phase 0 lands the ledger on master.

**Active step:** `/design-to-spec` DONE — `spec.md` (FR-01..FR-16, NFR-01..05, ADR tensions all Path C, §11 table,
assumptions) and `notes/reuse-scan.md` committed. Plan Mode could not be toggled (session driven by the coordinating
session, bypass mode): analysis and assumptions are recorded in spec.md instead of an interactive interview.

**Next action:** report to the coordinator (local_7cd3e8bf-8e3d-4409-b2a8-ecf96c43230b; shared note
bff-test-host-sharing-r1.md), then `/project-pipeline projects/bff-test-host-sharing-r1` → Phase 0 tasks via
task-execute → Phase 1 pilot (OfficeVersionSave) PR, which the owner reviews before Phase 1 continues.

**Open owner questions:** none blocking. Assumptions in spec.md (FR-09 scope, LFS exclusions locally, DI registration
tests stay, runner cores, reverse-order leg replaces a flake-hunt repeat).

**Gotchas:** in Bash heredocs a `\\n` inside python source became a real newline — use chr(92) or the Edit tool;
fresh worktrees lack node_modules → pre-commit prettier fails: `export PATH=/c/code_files/spaarke/node_modules/.bin:$PATH`;
working-tree files are CRLF (eol=crlf) — normalise before `dotnet format --verify-no-changes`.

## Parallel Execution / active step (checkpoint 2026-12-10)
Phase 0 ✅ (#4034 merged a71011d7ea). Task 010 pilot: **PR #4041 OPEN — OWNER REVIEW GATE** (do not merge; coordinator puts it to owner).
Branch claude/test-host-sharing-p1-pilot in this worktree. Result: 4 classes 80 → 4 hosts, 197.7 → 23.3 s wall, 89/89 names identical,
leak checks IDENTICAL, 4 seeds identical lists; review (opus) fixes in e665c5401f. Notes: notes/task-010-notes.md, notes/host-budget/010.md.
Open: (1) when #3987 (word-add-in-r1 155) merges → merge origin/master into the pilot branch, resolve here (coordinator decision A);
(2) read #4041 CI shard verdicts + annotations; (3) on owner approval: record it in notes/decisions.md, mark 010 ✅, unblock 011–014.
Task 060 not before 2026-12-16.
