# Current Task State - admin-monitoring-list-r1

> **Last Updated**: 2026-12-27 (by context-handoff)

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 005 - Bring the created parts into the SpaarkeMaster source |
| **Step** | Not started. 004 is done: table, screens, role and rights are live on dev (`notes/004-dev-schema.md`); 11 of 27 tasks done |
| **Status** | Ready. Merge `origin/master` in first |
| **Next Action** | Task 005. Include: change tracking on, in the source and in `Set-SystemAlertSchema.ps1`; wait and repeat the read-back in `Deploy-SystemAlertUi.ps1`; the count of business-unit copies in `Set-SystemAlertRole.ps1`. uac-r2 still counts the copies on dev. Then 017 (uac-r2 reviews the code of step 1; the merge is the owner's decision). Giving the role to people is a separate yes |

## State

- Done: 001, 002, 003, 010, 011, 012, 013, 014, 015, 016.
- Branch `work/admin-monitoring-list-r1`, draft PR 4688. Not merged; the merge is task 017, which waits for 005.
- Rights in `notes/002-role-rights.md`: reviewed by uac-r2, agreed with conditions on order and texts; the conditions are in tasks 004, 005, 013 and 017.
- For the uac-r2 code review: the entry for `SystemAlertService::WriteRowAsync` in `ExternalDocumentNarrowingGuardTests.cs`, and the one for `SystemAlertRecipients.cs` in `NoticeGroupGrantsNothingGuardTests.cs`.
- Known failure outside this project: `GetAgreementReviewToolKeyTermsTests` can hit a 100 ms pattern time-out under load (#4594).
- A new worktree needs `git lfs pull --include='*.docx'` before the full BFF tests; without it about 1,100 Compose tests fail.
- Builds and tests one after another: the PC can be short of memory.
- Dev has the table, screens, role and rights (task 004). No other environment changed. The setting is off everywhere; the BFF code is not on master.
