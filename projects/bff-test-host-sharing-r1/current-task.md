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

## Parallel Execution / active step (checkpoint 2026-12-10, Phase 1 PRs open)
Done: Phase 0 #4034, pilot 010 #4041 (owner-approved). Owner said 'Yes, start them' for 011–014; all four converted, reviewed, PRs open:
- 013: PR #4092 — CI 47/47 green, no hidden shard failures. Waiting for merge OK (owner, or coordinator's 'merge when green').
- 014: PR #4093 — review F2 fixed (identity-route host = deferral owned by task 032; 032 POML notes updated). CI running.
- 012: PR #4094 — new OfficeVersionSaveOptionalSwapsHost (consolidated single optional-swap fixture). Needs OWNER OK on optional
  override slots (FR-03 deviation) before merge. Overlaps #3987 on OfficeEmailSentDateTests.cs.
- 011: PR #4095 — stacked on #4094 (merges claude/ths-p1-012); merge #4094 first.
OWNER DECIDED 2026-12-10: optional override slots ALLOWED — rule in conversion-procedure §2 + decisions.md (commit 31a8268472 on #4094).
CI: #4092 #4093 #4095 green (no hidden shard failures); #4094 re-running after the docs push. Merges wait on the owner or coordinator.
This worktree is on branch claude/ths-bookkeeping (local commits only): TASK-INDEX 011–014 = PR numbers. After merges: mark ✅,
POML status completed, push bookkeeping, remove ths-p1-* worktrees via scripts/worktree/Remove-WorktreeSafe.ps1, run
pwsh scripts/check-task-status-drift.ps1 -Project bff-test-host-sharing-r1. word-add-in-r1 #3987 added the ChildAccessPermission budget row.
