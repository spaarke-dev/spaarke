# Current Task State - admin-monitoring-list-r1

> **Last Updated**: 2026-12-27 (by context-handoff)

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | None in progress. Every task that needs no live step is done |
| **Status** | 10 of 27 done and pushed to draft PR 4688 |
| **Next Action** | 004 (create the parts on dev): owner's yes for one exact script version, moment agreed with the Release coordinator. 005 and 017 follow; all other open tasks wait for 017 |

## State

- Done: 001, 002, 003, 010, 011, 012, 013, 014, 015, 016.
- Branch `work/admin-monitoring-list-r1`, draft PR 4688. Not merged; the merge is task 017, which waits for 005.
- Rights in `notes/002-role-rights.md`: reviewed by uac-r2, agreed with conditions on order and texts; the conditions are in tasks 004, 005, 013 and 017.
- For the uac-r2 code review: the entry for `SystemAlertService::WriteRowAsync` in `ExternalDocumentNarrowingGuardTests.cs`, and the one for `SystemAlertRecipients.cs` in `NoticeGroupGrantsNothingGuardTests.cs`.
- Known failure outside this project: `GetAgreementReviewToolKeyTermsTests` can hit a 100 ms pattern time-out under load (#4594).
- A new worktree needs `git lfs pull --include='*.docx'` before the full BFF tests; without it about 1,100 Compose tests fail.
- Builds and tests one after another: the PC can be short of memory.
- Nothing changed on any environment. Table, role, form and menu entry on dev are task 004: owner's yes for one exact script version, and the moment agreed with the Release coordinator.
