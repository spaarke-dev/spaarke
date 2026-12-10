# Current Task State

> **Last Updated**: 2026-12-10 (after wave 7 and the DEF-27 fix)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Branch tip** | `work/spaarke-ip-module-r1` is at d06731497b and pushed. Master was merged in twice on 2026-12-10, so the branch includes onboarding's invariant types (#4078). |
| **Done this wave** | 023, 027, 028, 033, 035, 040 (owner app step done; UI hand check pending), 041 and 050. All are merged, and the master-merge fixes are pushed (FR-12 shared host for the lookup tests, the field-mapping filing table, `isIpFamily` in the split resolver). DEF-27 #4057 (office-canonical `IpNumberNormalizer.IdentityNumber`) is merged and onboarding has been told. |
| **Next wave** | Tasks 029 (opus/high), 042 and 044 (sonnet/high) run in parallel, each in its own worktree under `C:\wt\` cut from the work branch. Task 036 follows 029, because it consumes the moved cores. Then 051 and 054. Task 031 is BLOCKED by #4060 (the IP role team reaches the Secure Record BU); bring the design to uac-r2 before building it. |
| **Merge routine** | After a task reports: run full ArchTests in its worktree (only 3 known failures: ISS-039, the Core User ratchet, 022b = #3954). Merge into the work branch, keeping both sides on ledger and census conflicts. Then build, run the affected tests and the full ArchTests, and push. Mark it in TASK-INDEX, run `Remove-WorktreeSafe.ps1`, and delete the branch. Anything that touches access, secure lists or guards goes to uac-r2 for review before merge. |

## Live DEV (all with owner OK, recorded in `notes/decisions.md`)

- Task 040: IP areas, forms, views and web resource. The IP Right form now carries the two 050 date fields. The 11 IP tables are in Matter Management (owner, in the app designer), and the site map was restored to the four IP areas. `-Verify` PASS.
- Task 050: two tables, IP role privileges, the two date columns. Task 035: `sprk_localfields`. The batch column is on the four link and party tables. The Secure Record Owner role has Read at Basic on 7 IP tables (48/48).
- DEF-27: the re-key dry run found 0 rights in DEV, so nothing needs re-keying.

## Owner to-dos

- UI hand check in Matter Management: the four IP areas open, and the IP Right form shows its sections and the two date fields.
- #4055 (auditing on filing types and env-var values) and #4056 (gate the Console IP section where the IP tables don't exist).

## Open threads

- **uac-r2:**
  - tell it when IP work reaches master, so it can ride a dev candidate;
  - K4 of 023 (one real non-routine close) and 051's Secure Record Owners assignment probe are proven in DEV then.
- **Issues filed this wave:**
  - #4058: office-mail rung follow-ups;
  - #4060: blocks 031;
  - #4071, #4072, #4073 and #4076: task 035 follow-ups;
  - #4091: DEF-34, the remaining office-blind international numbers.
- **Onboarding:** its task 070 calls `IpReferenceNumberAllocator` (DEF-18). Tell it before changing those signatures.
- **Still open:** tasks 031, 036, 037, 042-048, 051-067 and 090.

## Commit notes

- Before each commit, run `$env:PATH = "C:\code_files\spaarke\node_modules\.bin;" + $env:PATH`.
- Merge commits may skip hooks (`git -c core.hooksPath=NUL commit --no-edit`).
- Never use `git stash`.
- A fresh restore may need `-p:NuGetAudit=false`.
