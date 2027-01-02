# Current Task State - admin-monitoring-list-r1

> **Last Updated**: 2027-01-02 (by context-handoff)

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 018 - Step 1 on dev. 24 of 30 done; last merge PR 5228. No uncommitted code |
| **Step** | The read-only checks are done (`notes/018-step-1-dev.md`, `notes/028-step-2-on-dev.md`) |
| **Status** | The release coordinator reports the owner's yes to both (2027-01-02, dev only) and has the instructions for the group, the role and the two settings. It carries them out with BFF build 130 or later; uac-r2 first confirms that the yes covers the role |
| **Next Action** | The build must hold the log line with the number of Azure alerts. After the restart: one source more in the sweep's heartbeat, unread 0; that number equals an administrator's read of the same minute (an empty answer or 403 goes to uac-r2 first); the owner closes the row `communications:held`, which opens again with one bell and one e-mail; then a test user without the role |

## State

- Done: 001 to 005, 010 to 017, 020 to 025 with 023b and 023c (without 023d), 028, 030, 031.
- 018: open, each a separate yes: name the administrator group, give the role to people.
- 023d: needs the group on dev and the two commands tried on own, marked test messages.
- 026 and 027: spaarke-rules-engine-r1 builds them with its tasks 405ah and 414e, as it did 025 (agreed 2027-01-02); this project starts nothing and agrees codes and texts before the merge. 032: uac-r2 agreed on 2027-01-02 to the one-action custom role on dev's one resource group (conditions by message); waits for the owner's yes. The call accepts a resource group as scope (checked read-only).
- The form with the note's warning and the full "what to do" text is on dev since 2026-12-31 and equals the solution source.
- The owner chose the commands and a clickable list for held e-mail (2026-12-28): tasks 023, 023b, 023c, 023d.
- Later, each its own yes: reading Azure alerts on dev (032). A code on the list of shown rules codes needs spaarke-rules-engine-r1 and uac-r2.
- Fixed by messaging-communication-app-r4 in PR 4887, on master: #4824, #4825, #4834. 023b builds on it.
- Filed and open: #4835 (Office queues without an alert).
- On a branch with another name than the project, run the drift check with `-Project admin-monitoring-list-r1`.
- Rights in `notes/002-role-rights.md`: reviewed by uac-r2, agreed with conditions on order and texts; the conditions are in tasks 004, 005, 013 and 017.
- For the uac-r2 code review: the entry for `SystemAlertService::WriteRowAsync` in `ExternalDocumentNarrowingGuardTests.cs`, and the one for `SystemAlertRecipients.cs` in `NoticeGroupGrantsNothingGuardTests.cs`.
- Known failure outside this project: `GetAgreementReviewToolKeyTermsTests` can hit a 100 ms pattern time-out under load (#4594).
- A new worktree needs `git lfs pull --include='*.docx'` before the full BFF tests; without it about 1,100 Compose tests fail.
- Builds and tests one after another: the PC can be short of memory.
- Dev has the table, screens, role and rights (task 004), the text formats and the view "Held e-mails" (023c). No other environment changed, and the setting is off there.
