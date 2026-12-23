# Task 412 (reminder dispatch sweep): design decisions

> 2026-12-22. Branch `claude/rre-t412-reminder-sweep`, cut from master 4bddecfae8. Task 306 merged as PR #4434 (481aec134f).

## Owner rulings (2026-12-22)

- **R1, digest route:** the Daily Briefing's **existing due-soon list** is the digest. No new input seam.
- **R2, snooze scope:** a snooze is **per person**.

## Design

1. **Key gains a person: `sprk_recipientkey`** (text 36, SystemRequired). The key is (Task, offset, due date, recipient key). A lookup cannot serve, because a null would escape the unique key. Values:

   | Value | Rows |
   |---|---|
   | the person's systemuserid (D form) | Snooze |
   | `task` | Override and Suppress: the Task's own reminder settings. Matched on (Task, offset) whatever the due date; the latest modified wins |
   | `all` | Delivery log: this reminder is settled for every recipient |

   So the kinds never share a row. The 306 carry-over (moving an Override row to the new due date, clearing its delivery columns, resolving a taken key) is no longer needed: Override and Suppress rows never carry delivery columns.
2. **Delivery order: send, then log** (replaces 306's claim-before-send).
   - Each notice's outbox row id is deterministic over (Task, offset, due date, recipient), plus snooze-until for a snooze. That is what stops a second send.
   - The log row is created after every recipient has settled. A duplicate-key refusal means it is already logged.
   - Claiming first could lose a notice if the job crashed between the claim and the send.
3. **Which reminder is due.** Fire date = due date minus the offset, in the Task's office-local date (`EngineEventColumns.ReadOfficeTimeZone`, the K3 trust rule; a bad zone skips the row, never UTC). Due when fire date <= local today <= due date. When several have passed unsent, only the nearest to the due date is sent for each recipient role, so a new Task or a first turn-on does not send a burst.
4. **Digest.** A reminder is low urgency when its set says `digest` and the setting `digestLowUrgency` is true. It sends nothing and logs nothing: the briefing's due-soon list shows the Task by itself. It is counted. With `digestLowUrgency` false it is sent in the app.
   - Limit to report to the owner: that list shows only open Tasks inside the person's own window (default 5 days), so a 30-day digest reminder has no visible effect until then.
5. **Email** reminders go in the app in R1 (external email is draft only, D-DK-08); counted.
6. **Snooze.** Due when snooze-until has passed and delivered-on is empty or earlier. Delivered in the app to that person only, if still a recipient. A person with a live snooze is skipped by the main delivery. For a Mandatory rule, a snooze past the due date is not honoured, because it would suppress the minimum.
7. **Suppression.** `suppressedReminderSets` and Suppress rows never apply to a Mandatory member; the sweep checks this itself.
8. **Recipients.** An assigned Task reminds its current assignees (see the ruling below). Otherwise the reminder's role code goes through `NotifyRecipients` (assignee roles) or `NoticeGroups` (team roles), delivered through `RulesNoticeDelivery` (access check on the Task per person). Fallback as `MissNotifier`. New envelope outcome kind for a reminder.
9. **Rule lookup.** The Task's stamps give release, rule and member; the reminder set comes from the release's parameters. Pattern: `CompletionActionEnqueuer.ClassOfAsync` / `ReleaseRulesReader.ReadReleaseContentAsync`.
10. **Switches.** `Rules:ReminderSweep:Enabled` defaults OFF, and tenant `killSwitches.engine` and `killSwitches.reminderSweep` must both allow it. Pattern: `MissSweepSwitch`. `IScheduledJob` through `AddScheduledJob`; the delivery is an ADR-004 `IJobHandler` keyed (Task, offset, due date), or with person and snooze-until for a snooze.
11. **Out of this PR:** the person routes that write Snooze, Suppress and Override rows. They need their own auth tests (uac-r2 condition 3). Until they exist, nobody can snooze; the sweep honours rows that exist.

## Waiting on uac-r2 (asked 2026-12-22)

- (a) Proposed: every row is owned by the customer's memberless restricted-content owner team through a named context (the `ForRulesChangeSet` precedent), instead of child-of-Task with the secure-child census and reconciler. Reason: the table is not live, and the reconciler would query it.
- (b) Is splitting the person routes into their own PR fine?

**uac-r2 answered on 2026-12-22: (a) yes, (b) yes.** Conditions for this PR: a named context with a caller guard and no fallback owner; ids, codes and dates only; the Task link cascades on delete only (`-Verify` compares all six actions); writer-only refusal tested on every generic path; each recipient's access to the Task checked when the notice is sent, unknown = retried; the owner census records why the table is not in the lineage; a snooze honoured in either order and while a delivery runs. **Held until task 700:** the `restricted-content-owner-role.json` and `SecureBuRoleDepthAssertion` entries and their tests; until then nothing queries the table. Routes PR: suppress and override need Write on the Task; snooze stays at Write until the owner rules (uac-r2 supports Read). uac-r2 runs two passes on each PR.

## Content finding (2026-12-22)

No rule in `content/docketing/rules` names a reminder set, and no parameter file outside the schema examples defines one. Until content is authored, the sweep sends only the reminders a Task override adds. This is content work, not part of 412: report it and file it.

## Adversarial review (2026-12-22, one Opus pass) and what changed

| Finding | Class | Outcome |
|---|---|---|
| A lasting fault re-queued and dead-lettered the reminder every 15 minutes | F1 | After the job's last attempt the sweep waits two hours. |
| A snooze to late on the due date could never be sent | F1 | A snooze ending less than two hours before the office's due date ends is ignored and counted, for every rule class. |
| The 24-hour hold kept out someone who became reachable later | F1 | Two hours, and never past the end of the due date. 24 hours only for "sent but not logged". |
| A short `dispatchHorizon` silenced long reminders, Mandatory included | F4 | The sweep reads at least as far as the applied release's longest reminder. If the release cannot be read, the run is reported as failed. |
| A Task closed or moved during a delivery was still sent to the rest | F1 low | The Task is read again before each person. |
| "Within 15 minutes of midnight" is false above one run's budget (10,000 Tasks by default) | F3 | Comment corrected; task 016 measures it before a larger tenant is switched on. |
| Untested paths | F2 | Tests added for paging, hold expiry, the last attempt, clock changes, UTC+14 and a left-over job when off. |

**Known limits.**
- A Task stamped with an older release whose reminders start earlier than both the setting and the applied release is read late.
- A reminder a Task override adds further ahead than both the setting and the applied release is read late; the override route must refuse it (#4473).
- A snooze changed to a too-late time after the reminder went out is never sent; the snooze route must refuse it (#4473).
- A Mandatory reminder marked `digest` follows the digest ruling: it sends no notice, and the Daily Briefing shows the Task.
- Once one recipient has been told, someone added later at that offset is not told.
- No app displays rules notices yet (#4477).

A scoped re-check confirmed the fixes and found two small cases, both fixed: a snooze stopped by a change to the Task was recorded as delivered, and a hold could outlast the last sweep before midnight.

## uac-r2's review of `2a12e73c7d` (2026-12-22): changes, all in one head

**Ruling: a reassigned Task reminds its current assignees.** They are the contacts in the Task's three slots, read as the miss sweep reads them. How "role" and "assignee" combine:

| Task | Told |
|---|---|
| Somebody is in a slot | Every current assignee, once, at the reminder nearest the due date. Roles that filled a slot are replaced by them. |
| ...and the set names a role that filled no slot (a team, or another person's role) | That role as well |
| Nobody is in a slot | The set's roles, read from the source Action's record |

- "Filled a slot" means the rule's assignee map with the customer's override, plus `assignedToInternal` and `assignedAttorney1` when the map leaves Assigned To out (the default rule takes that slot from them).
- A set that names only a team therefore also reminds the assignees: this is the literal reading of the ruling.
- A Task reassigned while its delivery runs is not sent to the old assignee; the job is retried.

| Finding | Outcome |
|---|---|
| A snooze whose person lost access silenced the reminder for everyone | The snooze row is made inactive, not marked delivered; the reminder judges that person again and falls back, up to two hours later. |
| The log row's duplicate was looked for under the wrong fault code | The unique key's own code (0x80060892) is matched; tested with two overlapping jobs. |
| Unreadable settings looked like a switched-off, successful run | Warning, and the run is reported as failed. The miss sweep has the same defect (#4493). |
| A missing table was an unnamed fault | `reminder.table_missing`, in the run and in the job. |
| Texts still named the old three-column key | Corrected, including the description the script writes into Dataverse. |
| Test gaps | The scheduled job, recipients, log row, broken release and a clock change; the test table now returns only requested columns and active rows. |

**Accepted.** Weekends and holidays do not move a reminder: it is due a number of calendar days or months before the due date. A job is queued about every two hours while the only recipient has snoozed.

**Before switch-on:** #4494 lists the conditions. **Filed:** #4495 (no guard stops another class from updating reminder rows).

rework: fix-round-3 task 412

## The person routes (#4473, 2026-12-23)

- **Access (owner ruling):** Read on the Task to snooze, Write to suppress or override; internal users only.
- **An accepted request has an effect.** The route asks the same resolver the sweep uses and refuses what the sweep would ignore. Alternative: accept and let the sweep count it, which tells the person nothing.
- **An override naming a role that fills the Task's slots is refused (422)** while somebody is assigned. uac-r2's ruling of 2026-12-22 makes that role mean the current assignees, so it would tell nobody new. Alternative: honour the role literally, which could remind the person a Task was taken from.
- **An override or snooze of a digest reminder is refused (422)**, because a digest reminder is never sent. A tenant whose `defaultDelivery` is `digest` therefore cannot add reminders at new offsets. Alternative: always deliver a person's override in the app (a product choice for the owner).
- **No DELETE route.** A suppression is taken back by an override with no role; that is always accepted.
- **Known limits:** a due date that moves between the Task read and the row write leaves the snooze on the old date (the response shows the date used). An override that lands after the last recipient check of a running delivery and before its log row is not sent for that due date. Accepted by uac-r2 (2026-12-23): a role named on a Mandatory rule's own reminder cannot be withdrawn after it is sent, until the due date moves; restoring a suppressed added reminder brings it back for the default recipient; a key held by a row another identity wrote gives a lasting 409.
- **To prove on the first DEV run (task 700, owner's go):** the row version is returned and the conditional update works on `sprk_docketreminder`, and the `On` condition finds a row by its date-only due date.
