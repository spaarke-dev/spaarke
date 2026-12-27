# Current Task State - admin-monitoring-list-r1

> **Last Updated**: 2026-12-27 (by context-handoff)

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 014 - Wrapper around IBackgroundJobStore |
| **Step** | Closing checks. Code, review, fixes, notes and status are done and committed (`5dcca7aadf`); master is merged (`718afaa7e0`) |
| **Status** | in-progress: not pushed yet |
| **Next Action** | On the merged head: full `Sprk.Bff.Api.Tests` and `Spaarke.Scheduling.Tests`, then publish size against fresh master (`.claude/rules/bff-hygiene.md` item 4) and the vulnerable-package check, then full `Spaarke.ArchTests` (wait for the turn; edit no source file during it). Add the sizes to `notes/014-job-store-wrapper.md`, commit, push, update the text of PR 4688 and set the board's Tasks Completed to 9 |

After that: ask the owner before starting 016 (guides; main session, touches .claude/).

## State

- Done: 001, 002, 003, 010, 011, 012, 013, 014, 015.
- Branch `work/admin-monitoring-list-r1`, draft PR 4688. Not merged; the merge is task 017, which waits for 005.
- Rights in `notes/002-role-rights.md`: reviewed by uac-r2, agreed with conditions on order and texts; the conditions are in tasks 004, 005, 013 and 017.
- For the uac-r2 code review: the entry for `SystemAlertService::WriteRowAsync` in `ExternalDocumentNarrowingGuardTests.cs`, and the one for `SystemAlertRecipients.cs` in `NoticeGroupGrantsNothingGuardTests.cs`.
- Known failure outside this project: `GetAgreementReviewToolKeyTermsTests` can hit a 100 ms pattern time-out under load (#4594).
- A new worktree needs `git lfs pull --include='*.docx'` before the full BFF tests; without it about 1,100 Compose tests fail.
- Builds and tests one after another: the PC can be short of memory.
- Nothing changed on any environment. Table, role, form and menu entry on dev are task 004: owner's yes for one exact script version, and the moment agreed with the Release coordinator.
