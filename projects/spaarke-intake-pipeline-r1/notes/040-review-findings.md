# Task 040: independent review findings (2026-12-26, code at cfde7b5726)

Tests at that commit: Intake/Communication/Inbound 7,664 passed, 0 failed, 6 skipped (live only). The one full review pass is used; re-checks cover the fix diff and its callers. All findings below need the door ON. Status: 1-12 fixed in f8e7a05ab6 (limits chosen: 3 days, 20 files); 13 is older code, to be filed as an issue.

| # | Class | Finding | Fix |
|---|---|---|---|
| 1 | F1 security | A quoted request number files the email on that request (`IdentifierReverseLookupRung`), and `IntakeMailboxStep` takes that link as the thread's request, so a stranger's files join it | Never use the email's own request link; only links on real reply ancestors, only for replies |
| 2 | F1 | Old mail becomes requests: a new mailbox has no delta cursor, so the whole Inbox is enqueued. A repeat can also move the current run back (`IntakeRunStarter` ~219) | Skip mail older than a few days; `MakeCurrentAsync` only for a run awaiting its first send |
| 3 | F1 | Account list unreadable gives an empty list, account null, door returns, `finished` is written: silent loss | Door on and account null: strict account query, let it throw |
| 4 | F1 | Shared/default/master thread: a reply can land on another sender's request | Resolve by In-Reply-To/References ancestors, not the whole thread |
| 5 | F1 | Reply while the first email is still retried gets its own request (stage not written yet) | Also look for `MailRequestIdFor(email)` rows without a stage and throw to retry |
| 6 | F1 | Email filed on a non-intake service request, or a secure record: refused every delivery, dead-letters, alert says resubmit | Terminal outcome with its own alert text, no retries |
| 7 | F4 | Crash between filing and door with the Redis marker lost: skipped silently; unknown server-send answer too | Check the deterministic request/run ids there and run the step or alert |
| 8 | F1 low | Door throws before the storage check, so the alert says 0 missing files | Carry the count |
| 9 | F1 low | `IntakeStatusNotifier` ~347: deleted origin email stops status emails | Not found = no candidate |
| 10 | F3 | Attachment count unbounded; each file is an AI call | Above a limit: manual triage |
| 11 | F2 | Crash test vacuous (`Cache.Lose()` with no arguments removes nothing); missing tests: kill between filing and request, two mailboxes, null account, shared thread, reply to half-made request, quoted number, processor logs | Fix and add |
| 12 | F2 | `SpeWriteSinkContainerProvenanceGuardTests` ~728 names `MailContainerAsync` (now `RequestContainerAsync`) | Rename |
| 13 | F1 pre-existing | `IncomingCommunicationProcessor` ~336 logs subject and From for every inbound email | File an issue and tell the owner |

Suspected, to check: document keys by attachment order; two replies processed together after a review ends; 0-byte attachment; status email reaching another intake mailbox loops up to the cap.
Owner decision before the door goes on: spoofed From (rotating addresses avoid the cap, no total cap; a forged address uses up the victim's cap and names them requester).

## Fix design (built in f8e7a05ab6)

- **1, 4, 5 (reply → request).** Replace `FindThreadRequestAsync`. `IntakeMail` carries the ancestor message ids (In-Reply-To, then References newest first; same order as the thread rung in `Engine/Rungs`) instead of `IsReply`. Read `sprk_communication` by `sprk_internetmessageid`; the nearest ancestor that resolves wins. Incoming ancestor: the request it started (`sprk_regardingcommunication`), else the request of the run whose `sprk_correlationid` is that email. Outgoing ancestor (our status or return email): its `sprk_regardingservicerequest`. The email's OWN request link and its thread are never used. A request row `MailRequestIdFor(ancestor)` without a stage: throw, retry. No known ancestor: a new request (changes the test `AReplyWhoseThreadIsUnknown_...`).
- **2.** `ReceivedAt` on `IntakeMail`; older than 3 days and no own request yet: filed only, Warning. `ResubmitAsync` must not move the current run back; it is shared with the other doors, which rely on it to repair a failed make-current, so read `MakeCurrentRunAsync` first.
- **3.** Door on and account null: strict account query, match by address; address still a GUID: throw (cannot tell).
- **6, 10.** Terminal outcomes `ContainerRefused` (secure, or `container_ancestor_unverifiable`; any other refusal such as stale still retries) and `TooManyFiles` (limit 20, counted before contents are fetched). No retry, no request; a new alert says it is filed, no request was made, make it by hand, resubmitting will not help.
- **7.** Marker state neither Started nor Finished and the door on: fetch the message, run ONLY the door, mark finished (all three duplicate places). Server-send answer lost on resume: ask `IsVerifiedServerSendAsync` again, as the copy path does.
- **8.** Carry the missing-file count into the door's exception. **9.** Read the origin email by query, no row = no candidate.
- Also: order attachments by name, size, id (Graph ids differ per mailbox); skip a file whose size is 0.
- **11** tests: `Cache.Lose("")` really clears; add those listed. **12** rename. **13** issue + tell the owner.
- **ArchTests (5 failures at cfde7b5726):** ingestion dedupe control text (the door call now sits before `return;`); `IntakeStatusNotifier` named by the submit service (use an own constant); two `Allowed` runner entries (`IncomingCommunicationJobHandler`, `IntakeRunStarter`; consolidation-r1 reviews); ownership question in `SubmitMailAsync` not built by `ForRow`; the text `IJobHandler<` in a comment.

## Scoped re-check of f8e7a05ab6 (2026-12-26): second fix round. ArchTests 4,923/4,923 at be948aa073

| # | Finding | Fix |
|---|---|---|
| N1 | Resubmitting a failed email after 3 days ends as `TooOld`, silently | A marker on the email once the door failed on it; the age rule skips such an email |
| N2 | Old finished mail without a marker is fetched again at every mailbox; a 404 raises a false alert | Owed-door path only for an intake mailbox; a gone message there: finish, Warning, no alert |
| N3, 6 | A transient read failure (`container_ancestor_unverifiable`) became final; other permanent refusals say "resubmit" | Refusals from the container rule or the submit retry, then dead-letter with the "by hand" alert (new reason `IntakeRefused`). Final at once: under a secure record, too many files |
| N4 | Final refusals log only Warnings | Error log |
| N5 | Unlimited alerts from one sender | One such alert per sender per day |
| 5 | Reply processed before the first email's request row exists gets its own request | A door-decided marker per email; a fresh answered email without it: retry |
| N6 | No test for a reply to an email we sent, resubmit after 3 days, message gone on the owed path | Add |
| N7 | Guard allows the two types for any runner | Only with runner `IntakeRunJobHandler` |

Known limits to tell the owner: anyone holding a message id of the request's mail (forwardees, third parties we emailed about it) can add files by replying; same name and size with other content across two mailboxes after a partial failure can lose one file.

**How round 2 is built** (scratchpad scripts `fix2.py`, `t3.py`): per-email markers in the idempotency store under `comm-intake:{id}` (`decided` after any door answer, `failed` after a door fault); `IntakeMail` gains `FailedBefore` (skips the age rule) and `IsDecidedAsync` (an answered incoming email under 1 hour old, no request, not decided: throw and retry; the job retries with back-off). `IntakeMailUnfinishedException.Outcome == ContainerRefused` maps to reason and alert `IntakeRefused`; `AlertIntakeRefusedAsync` tells once per sender per day. The owed path asks `IsIntakeMailboxAsync` before the Graph read.

## Scoped re-check of 764ce1ed7f (2026-12-26): third fix round (`fix3.py`)

| # | Finding | Fix |
|---|---|---|
| 1 | `failed` marker on an old email turns it into a request after one fault | Marker only for an email within the 3 days; an old reply never waits |
| 2 | One alert per sender could hide the only word about missing files | Missing files are always told |
| 3 | Sender counted as announced when no notification was created | `AlertAdministratorsAsync` returns whether anyone was told |
| 4, 5 | The `decided` marker ended the wait too early, or let a reply dead-letter | Marker removed. A reply waits only while the answered email was filed under 14 minutes ago (first 10; the re-check asked for 14), less than the job's 15-minute retry window, so the last delivery always goes on |
| N1 rest | Failure before filing, resubmitted after 3 days: filed only | Known limit, in the admin guide (create the request by hand) |
| Tests | Moved mail, old mail with a fault, missing files with a refusal, guard must-fire | Added |

Known limit: when the first email itself is still failing after those 15 minutes, its reply gets its own request.

## Scoped re-check of b38d2696ab (2026-12-26): converged

All earlier findings hold. Changed after it: the wait from 10 to 14 minutes, one test (answered email 13 minutes old), alert and guide wording. No behaviour finding is left.
