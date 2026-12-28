# Current Task State - admin-monitoring-list-r1

> **Last Updated**: 2026-12-28 (by context-handoff)

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | none active. 13 of 27 done; step 1 goes to master with PR 4688 |
| **Step** | - |
| **Status** | 018 waits for the owner: switch the alerts on for dev, name the administrator group, give the role to people. Each is a separate yes |
| **Next Action** | Wave 7 on a new branch from master: tasks 020, 021, 022, 030 |

## State

- Done: 001, 002, 003, 004, 005, 010, 011, 012, 013, 014, 015, 016, 017.
- Step 1: PR 4688 (owner yes to the merge 2026-12-28).
- Rights in `notes/002-role-rights.md`: reviewed by uac-r2, agreed with conditions on order and texts; the conditions are in tasks 004, 005, 013 and 017.
- For the uac-r2 code review: the entry for `SystemAlertService::WriteRowAsync` in `ExternalDocumentNarrowingGuardTests.cs`, and the one for `SystemAlertRecipients.cs` in `NoticeGroupGrantsNothingGuardTests.cs`.
- Known failure outside this project: `GetAgreementReviewToolKeyTermsTests` can hit a 100 ms pattern time-out under load (#4594).
- A new worktree needs `git lfs pull --include='*.docx'` before the full BFF tests; without it about 1,100 Compose tests fail.
- Builds and tests one after another: the PC can be short of memory.
- Dev has the table, screens, role and rights (task 004). No other environment changed. The setting is off everywhere; the BFF code is not on master.
