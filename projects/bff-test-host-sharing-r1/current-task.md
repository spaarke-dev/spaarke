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

## Parallel Execution / active step (checkpoint 2026-12-10, Phase 1 tasks 011–014 done)
Done: Phase 0 #4034; pilot 010 #4041; 013 #4092 (9e61cabcb1); 014 #4093 (592c1adb72); 012 #4094 (1be9e35eb9); 011 #4095 (91a29d2b33).
All merged on the owner's 'Yes, merge them' (2026-12-10). Phase 1 totals for 011–014: hosts 188 -> 33, same tests, leak checks IDENTICAL.
Owner decision 2026-12-10: optional override slots allowed (conversion-procedure §2, decisions.md); reference OfficeVersionSaveOptionalSwapsHost.
Follow-ups recorded: task 032 owns the OfficeAttachmentSaveNamingTests identity-route ratchet entry (convert, remove, budget 2 -> 1);
task 023 must reset the virtual EmailFiling property (added by #3987) on the base Office factories.
Next: the next 🔲 in TASK-INDEX (Phase 1 close-out / host-budget rows from notes/host-budget/010–014.md), task 060 not before 2026-12-16.

