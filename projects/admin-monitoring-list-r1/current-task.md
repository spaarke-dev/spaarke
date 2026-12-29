# Current Task State - admin-monitoring-list-r1

> **Last Updated**: 2026-12-29 (by context-handoff)

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 023c, held e-mail: clickable list. 21 of 30 done; PR 4688, 4838, 4872 and 4889 are on master |
| **Step** | 023c: server code, both scripts and C# tests written; next Pester tests, docs, review, full tests, pull request |
| **Status** | in progress on `work/admin-monitoring-list-r1-step2d`; uac-r2 agreed to the shape on 2026-12-29, with conditions (private notes folder, `uac-r2-answer-023c-shape-2026-12-29.md`) |
| **Next Action** | Finish the tests of 023c (Pester: view id equals `SystemAlertLinks.HeldEmailsViewId`; form link class). Then docs (FR-06, NFR-04, FR-27, design section 5, data model, guide, notes 023c), one Opus review, full tests, size, PR. Send uac-r2: full SHA, list of fixed texts, and the change they have not seen (column `sprk_link` gets the format URL and holds the full address, because a plain text field cannot be clicked). Scripts on dev: the owner's yes; schema script first, then the screen script, then the build |

## State

- Done: 001 to 005, 010 to 017, 020 to 024 with 023b (without 023c and 023d), 030, 031.
- 018 waits for the BFF of master on dev, then three owner decisions, each a separate yes: switch the alerts on for dev, name the administrator group, give the role to people.
- The owner chose the commands and a clickable list for held e-mail (2026-12-28): tasks 023, 023b, 023c, 023d.
- Later, each its own yes: reading Azure alerts on dev (032). A code on the list of shown rules codes needs spaarke-rules-engine-r1 and uac-r2.
- Fixed by messaging-communication-app-r4 in PR 4887, on master: #4824, #4825, #4834. 023b builds on it.
- After 023b is on dev: try send again and remove only on own, marked test messages.
- Filed and open: #4835 (Office queues without an alert).
- On a branch with another name than the project, run the drift check with `-Project admin-monitoring-list-r1`.
- Rights in `notes/002-role-rights.md`: reviewed by uac-r2, agreed with conditions on order and texts; the conditions are in tasks 004, 005, 013 and 017.
- For the uac-r2 code review: the entry for `SystemAlertService::WriteRowAsync` in `ExternalDocumentNarrowingGuardTests.cs`, and the one for `SystemAlertRecipients.cs` in `NoticeGroupGrantsNothingGuardTests.cs`.
- Known failure outside this project: `GetAgreementReviewToolKeyTermsTests` can hit a 100 ms pattern time-out under load (#4594).
- A new worktree needs `git lfs pull --include='*.docx'` before the full BFF tests; without it about 1,100 Compose tests fail.
- Builds and tests one after another: the PC can be short of memory.
- Dev has the table, screens, role and rights (task 004). No other environment changed. The setting is off everywhere; the BFF code of step 1 is on master and not yet deployed.
