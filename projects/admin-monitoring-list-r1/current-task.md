# Current Task State - admin-monitoring-list-r1

> **Last Updated**: 2026-12-28 (by context-handoff)

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | none active. 17 of 30 done; step 1 is on master (PR 4688), the first part of step 2 is in its own pull request from `work/admin-monitoring-list-r1-step2` |
| **Step** | - |
| **Status** | uac-r2 reads task 021 (recipients, address rule); the owner decides on the merge |
| **Next Action** | After the merge: 023 (row for held e-mail), 024 (agree with rules-engine-r1 first), 031 (Azure alerts) on a new branch |

## State

- Done: 001 to 005, 010 to 017, 020, 021, 022, 030.
- 018 waits for the BFF of master on dev, then three owner decisions, each a separate yes: switch the alerts on for dev, name the administrator group, give the role to people.
- The owner chose the commands and a clickable list for held e-mail (2026-12-28): tasks 023, 023b, 023c, 023d.
- Filed: #4824, #4825 (inbound e-mail), #4834 (daily send count), #4835 (Office queues without an alert).
- On a branch with another name than the project, run the drift check with `-Project admin-monitoring-list-r1`.
- Rights in `notes/002-role-rights.md`: reviewed by uac-r2, agreed with conditions on order and texts; the conditions are in tasks 004, 005, 013 and 017.
- For the uac-r2 code review: the entry for `SystemAlertService::WriteRowAsync` in `ExternalDocumentNarrowingGuardTests.cs`, and the one for `SystemAlertRecipients.cs` in `NoticeGroupGrantsNothingGuardTests.cs`.
- Known failure outside this project: `GetAgreementReviewToolKeyTermsTests` can hit a 100 ms pattern time-out under load (#4594).
- A new worktree needs `git lfs pull --include='*.docx'` before the full BFF tests; without it about 1,100 Compose tests fail.
- Builds and tests one after another: the PC can be short of memory.
- Dev has the table, screens, role and rights (task 004). No other environment changed. The setting is off everywhere; the BFF code of step 1 is on master and not yet deployed.
