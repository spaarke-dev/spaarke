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

## Parallel Execution / active step (checkpoint 2026-12-11, Phase 1 closed out)
Phase 1 done: 010 #4041, 011 #4095, 012 #4094, 013 #4092, 014 #4093 merged 2026-12-10. Hosts 268 -> 37 (notes/phase-results.md).
Task 019 (close-out): PR #4104 OPEN (host-budget rows, office-version-save cap 40 -> 13 min); marked ✅ in TASK-INDEX on that branch.
  Waits for merge OK (owner or coordinator). Known limit: 13-min cap from 2 samples — raise to 15 if a run is cancelled.
Next: Phase 2 Group D (020, 022, 023, 024, 025; dependency 019 merged), max 3 conversion agents at once, each in its own worktree
off master; 021 after 020. Task 023 must reset the virtual EmailFiling property (#3987) on the base Office factories.
Task 032 owns the OfficeAttachmentSaveNamingTests identity-route entry. Task 029 re-checks the nightly caps.
Quality alert #4046 (nightly host-budget Pester test on Linux) is the daily triage task's — fix PR #4048; don't take it over.

