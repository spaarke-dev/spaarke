# Current Task State - admin-monitoring-list-r1

> **Last Updated**: 2026-12-29 (by context-handoff)

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 023b, held e-mail: list, send again, remove (the owner said start on 2026-12-29). 20 of 30 done; PR 4688, PR 4838 and PR 4872 are on master |
| **Step** | 023, 031 and 024 merged on 2026-12-29 (merge commit 28fdba1338) |
| **Status** | on `work/admin-monitoring-list-r1-step2c`, 023b in work |
| **Next Action** | 023b: code, tests, guides and note `023b-held-email-commands.md` are written. Left: run tests, show they fail without the behaviour, one `adversarial-reviewer` pass (opus), ArchTests, publish size, task status, pull request, full SHA to uac-r2, then the owner decides on the merge |

## State

- Done: 001 to 005, 010 to 017, 020 to 024 (without 023b to 023d), 030, 031.
- 018 waits for the BFF of master on dev, then three owner decisions, each a separate yes: switch the alerts on for dev, name the administrator group, give the role to people.
- The owner chose the commands and a clickable list for held e-mail (2026-12-28): tasks 023, 023b, 023c, 023d.
- Later, each its own yes: reading Azure alerts on dev (032). A code on the list of shown rules codes needs spaarke-rules-engine-r1 and uac-r2.
- Fixed by messaging-communication-app-r4 in PR 4887, on master: #4824, #4825, #4834. 023b builds on it (see its task file).
- Filed and open: #4835 (Office queues without an alert).
- On a branch with another name than the project, run the drift check with `-Project admin-monitoring-list-r1`.
- Rights in `notes/002-role-rights.md`: reviewed by uac-r2, agreed with conditions on order and texts; the conditions are in tasks 004, 005, 013 and 017.
- For the uac-r2 code review: the entry for `SystemAlertService::WriteRowAsync` in `ExternalDocumentNarrowingGuardTests.cs`, and the one for `SystemAlertRecipients.cs` in `NoticeGroupGrantsNothingGuardTests.cs`.
- Known failure outside this project: `GetAgreementReviewToolKeyTermsTests` can hit a 100 ms pattern time-out under load (#4594).
- A new worktree needs `git lfs pull --include='*.docx'` before the full BFF tests; without it about 1,100 Compose tests fail.
- Builds and tests one after another: the PC can be short of memory.
- Dev has the table, screens, role and rights (task 004). No other environment changed. The setting is off everywhere; the BFF code of step 1 is on master and not yet deployed.
