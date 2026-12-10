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
Phase 0 tasks 001–007 ✅. Task 008: **PR #4034 OPEN** (https://github.com/spaarke-dev/spaarke/pull/4034), bound to this session, NOT to be merged
without owner OK. Head d15d605808 (master merged at e5ebecc324).
- Review: opus adversarial → fix round 1 (410259465e) → sonnet scoped re-check → one more F1 fixed (5fd876846f). Nightly job runs both Pester files.
- Master drift caught by the ratchet: RouteCallBudgetTests (bff-performance-r1 task 021) → baseline entry (owner task 034) + host-budget row 2.
- Local: build 0/0; controls 29/29; full ArchTests 3253/3253 (pre-master-merge); guards 105/105 after merge; Pester 5.7.1 30/30.
NEXT: read PR #4034 CI shard verdicts AND job annotations (Tier 2 advisory can hide failures) → if green mark 008 ✅ (POML + TASK-INDEX),
drift check (-Project bff-test-host-sharing-r1), /devops-project-sync. After owner merges #4034: task 010 pilot (OWNER REVIEW GATE).
Task 060 not before 2026-12-16.
