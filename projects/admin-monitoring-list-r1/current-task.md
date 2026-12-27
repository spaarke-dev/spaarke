# Current Task State - admin-monitoring-list-r1

> **Last Updated**: 2026-12-27 (by context-handoff)

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 004 - Create the parts on dev |
| **Step** | Prepared (`notes/004-dev-schema.md`): role script written, three dry runs clean at `c0c97731af`, sent to uac-r2 |
| **Status** | A (table, views, form, menu entry) is live on dev and verified. B (role and rights): dry run clean at `c0c97731af`, sent to uac-r2, which asks the owner itself |
| **Next Action** | When uac-r2 confirms the owner's yes: send the release coordinator the role commands (new full export of that commit; -Apply, -Verify, second -Apply), then -Verify again here and record it. Then 005 (change tracking on; wait and retry in the screens script) and 017. Raw output stays out of git, issues and the PR. Do not change the role script before B has run |

## State

- Done: 001, 002, 003, 010, 011, 012, 013, 014, 015, 016.
- Branch `work/admin-monitoring-list-r1`, draft PR 4688. Not merged; the merge is task 017, which waits for 005.
- Rights in `notes/002-role-rights.md`: reviewed by uac-r2, agreed with conditions on order and texts; the conditions are in tasks 004, 005, 013 and 017.
- For the uac-r2 code review: the entry for `SystemAlertService::WriteRowAsync` in `ExternalDocumentNarrowingGuardTests.cs`, and the one for `SystemAlertRecipients.cs` in `NoticeGroupGrantsNothingGuardTests.cs`.
- Known failure outside this project: `GetAgreementReviewToolKeyTermsTests` can hit a 100 ms pattern time-out under load (#4594).
- A new worktree needs `git lfs pull --include='*.docx'` before the full BFF tests; without it about 1,100 Compose tests fail.
- Builds and tests one after another: the PC can be short of memory.
- Dev has the table and screens (task 004 A). No other environment changed. The setting is off everywhere; the BFF code is not on master.
