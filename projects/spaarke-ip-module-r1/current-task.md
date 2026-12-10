# Current Task State

> **Last Updated**: 2026-12-10 (checkpoint at 85% context, wave 7 merging)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Wave** | 7. Merged and pushed to `work/spaarke-ip-module-r1`: 023 (criterion 4 included; uac-r2 accepted round 3), 027, 028 (inventor-matches moved to POST), 033, 040 (partial), 041. |
| **Open branches** | `ip-r1/task-035` (`C:\wt\ip035`, tip ad14d24155) and `ip-r1/task-050` (`C:\wt\ip050`, tip 939638b593). Both are done and wait on uac-r2 review before merge. |
| **Next action** | 1. When uac-r2 accepts 035 and 050, merge each: resolve the ledger/census conflicts by keeping both sides (Python re-sub), build, run the IP tests and the full ArchTests (only 3 known failures: ISS-039, Core User ratchet, 022b = #3954), push, mark TASK-INDEX, then remove the worktree with `scripts/worktree/Remove-WorktreeSafe.ps1` and delete the branch. 2. After 050 is accepted, run `Set-SecureRecordOwnerRolePrivileges.ps1 -Apply` then `-Verify` in DEV from `C:\wt\ip050` (owner OK given). 3. After 050 merges, re-run `scripts/Deploy-IpMatterManagementUi.ps1 -Apply` in DEV to add the Allowance Date and National Phase Entry Date fields to the IP Right form (owner OK for 040's DEV changes). |
| **Live DEV today** | Applied: 040's areas, forms, views and web resource; 050's two tables, the IP role privileges and the two date columns; 035's `sprk_localfields`; the batch column on the four link/party tables (just applied, `-Verify` PASS for both). Owner OK for each is in `notes/decisions.md`. |

## Owner to-dos (told; pending)

- Add the 11 IP and reference tables to the Matter Management app in the app designer (`AddAppComponents` has no effect), then save and publish. Then do a UI hand check (040 notes).
- #4055: auditing on `sprk_ipfilingtype_ref` and `environmentvariablevalue`.
- #4056: gate the Console IP section in stamps that have no IP tables.

## Open threads

- **#4043 / task 029 (shared IP rule cores):** the design is settled (`notes/design-4043-onboarding-import.md` §7-§10). Gate: onboarding's types-only PR on master (the first step of its task 015, waiting on its owner's OK).
- **#4057 (office-blind identity key):** fix before 029. Onboarding's task 034 waits on it; give it the function name and form once done.
- **Rules engine:** closed rights trigger no rules (Q-IP-4043, recorded).
- **K4 (023):** prove the close needs no Read with one real non-routine close in DEV. This rides on the phase-1 BFF deploy (task 047) through the uac-r2 gate.
- **Deferred from 035:** D1 party-row propagation executor; D3 the purpose-aware push is unassigned. File both with `/project-defer-issue-tracking` after the merge. **Deferred from 050:** D3-D5 go to task 051.
- **Still open:** tasks 031, 036, 037, 042-048, 051-067, 090. The next wave after 035 and 050 is 031, 036, 042, 044, 051, 054.

## Commit notes

Before each commit, run `$env:PATH = "C:\code_files\spaarke\node_modules\.bin;" + $env:PATH`. Merge commits may skip hooks (`git -c core.hooksPath=NUL commit --no-edit`). Never use `git stash`.
