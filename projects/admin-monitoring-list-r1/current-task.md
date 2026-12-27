# Current Task State - admin-monitoring-list-r1

> **Last Updated**: 2026-12-27 (by context-handoff)

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 004 - Create the parts on dev |
| **Step** | Prepared (`notes/004-dev-schema.md`): role script written, three dry runs clean at `c0c97731af`, sent to uac-r2 |
| **Status** | A (table, views, form, menu entry): owner's yes 2026-12-27, dev only, commit `c0c97731af`; request sent to the release coordinator. B (role and rights): uac-r2 agreed with the script; uac-r2 asks the owner itself, so the yes given here is not enough for B |
| **Next Action** | When A has run: check its -Verify output, then a new dry run of `Set-SystemAlertRole.ps1` from a clean export of that commit (no "BLOCKS -Apply" line), full list and exit code to uac-r2. After uac-r2's go: role commands to the release coordinator. Results in short in `notes/004-dev-schema.md`; raw output stays out of git, issues and the PR. Then 005 and 017. Do not change the role script before B has run |

## State

- Done: 001, 002, 003, 010, 011, 012, 013, 014, 015, 016.
- Branch `work/admin-monitoring-list-r1`, draft PR 4688. Not merged; the merge is task 017, which waits for 005.
- Rights in `notes/002-role-rights.md`: reviewed by uac-r2, agreed with conditions on order and texts; the conditions are in tasks 004, 005, 013 and 017.
- For the uac-r2 code review: the entry for `SystemAlertService::WriteRowAsync` in `ExternalDocumentNarrowingGuardTests.cs`, and the one for `SystemAlertRecipients.cs` in `NoticeGroupGrantsNothingGuardTests.cs`.
- Known failure outside this project: `GetAgreementReviewToolKeyTermsTests` can hit a 100 ms pattern time-out under load (#4594).
- A new worktree needs `git lfs pull --include='*.docx'` before the full BFF tests; without it about 1,100 Compose tests fail.
- Builds and tests one after another: the PC can be short of memory.
- Nothing changed on any environment. Table, role, form and menu entry on dev are task 004: owner's yes for one exact script version, and the moment agreed with the Release coordinator.
