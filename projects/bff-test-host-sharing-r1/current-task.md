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

## Parallel Execution / active step (checkpoint 2026-12-11 evening, Phase 2 conversions merged)
All Phase 2 conversion PRs MERGED: #4134 (020), #4136 (022), #4135 (023), #4139 (024), #4141 (025), #4158 (023 follow-up), #4153 (021, 5193d8d8f9).
Owner exceptions recorded in notes/decisions.md (2026-12-11: #4139 unoffered-list rows; #4153 maker-identity 7 rows).
Issues: #4133 closed. #4138 open for 2 task-021 items (keyed-singleton default in OfficeQuickCreateMakersContactHost; 3 ResetSharedHost copies).
#4165 NEW: OfficeEmailReSaveAddsAttachmentsTests first save hung 100 s in CI on #4153 (shared host from task 012), retry passed - investigate.
OWNER 2026-12-11 'Yes, both': 029 and #4165 both running.
029: branch claude/ths-029 (this worktree), changes committed: host-budget 85->66 rows, api-office cap 40->21, phase-results Phase 2, statuses 020-025+029 done, notes/task-029-notes.md. Next: opus review, PR (POML says do not merge; ask owner).
#4165: opus agent in worktree ths-4165 (claude/ths-4165); writes notes/issue-4165-notes.md; no push. On return: review result, PR if a fix.
Worktrees ths-p2-020..025, 023b can be removed with Remove-WorktreeSafe once nothing is pending on them.
Quality alert #4046 belongs to the daily triage task.

