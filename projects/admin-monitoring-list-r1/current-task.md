# Current Task State - admin-monitoring-list-r1

> **Last Updated**: 2026-12-27 (by context-handoff)

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 004 - Create the parts on dev |
| **Step** | Prepared (`notes/004-dev-schema.md`): role script written, three dry runs clean at `c0c97731af`, sent to uac-r2 |
| **Status** | Owner's yes for A (table, views, form, menu entry) and B (role and rights), 2026-12-27, dev only, commit `c0c97731af`. A: request sent to the release coordinator. B: waits for the answer of uac-r2 |
| **Next Action** | When uac-r2 agrees: send the release coordinator the role commands (dry run, -Apply, -Verify, second -Apply) from the same export. When a run reports: check its -Verify output, record it in `notes/004-dev-schema.md`. Then 005 and 017 |

## State

- Done: 001, 002, 003, 010, 011, 012, 013, 014, 015, 016.
- Branch `work/admin-monitoring-list-r1`, draft PR 4688. Not merged; the merge is task 017, which waits for 005.
- Rights in `notes/002-role-rights.md`: reviewed by uac-r2, agreed with conditions on order and texts; the conditions are in tasks 004, 005, 013 and 017.
- For the uac-r2 code review: the entry for `SystemAlertService::WriteRowAsync` in `ExternalDocumentNarrowingGuardTests.cs`, and the one for `SystemAlertRecipients.cs` in `NoticeGroupGrantsNothingGuardTests.cs`.
- Known failure outside this project: `GetAgreementReviewToolKeyTermsTests` can hit a 100 ms pattern time-out under load (#4594).
- A new worktree needs `git lfs pull --include='*.docx'` before the full BFF tests; without it about 1,100 Compose tests fail.
- Builds and tests one after another: the PC can be short of memory.
- Nothing changed on any environment. Table, role, form and menu entry on dev are task 004: owner's yes for one exact script version, and the moment agreed with the Release coordinator.
