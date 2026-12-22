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
8. **Recipients.** The reminder's role code through `NotifyRecipients` (assignee roles) or `NoticeGroups` (team roles), delivered through `RulesNoticeDelivery` (access check on the Task per person). Fallback as `MissNotifier`. New envelope outcome kind for a reminder.
9. **Rule lookup.** The Task's stamps give release, rule and member; the reminder set comes from the release's parameters. Pattern: `CompletionActionEnqueuer.ClassOfAsync` / `ReleaseRulesReader.ReadReleaseContentAsync`.
10. **Switches.** `Rules:ReminderSweep:Enabled` defaults OFF, and tenant `killSwitches.engine` and `killSwitches.reminderSweep` must both allow it. Pattern: `MissSweepSwitch`. `IScheduledJob` through `AddScheduledJob`; the delivery is an ADR-004 `IJobHandler` keyed (Task, offset, due date), or with person and snooze-until for a snooze.
11. **Out of this PR:** the person routes that write Snooze, Suppress and Override rows. They need their own auth tests (uac-r2 condition 3). Until they exist, nobody can snooze; the sweep honours rows that exist.

## Waiting on uac-r2 (asked 2026-12-22)

- (a) Proposed: every row is owned by the customer's memberless restricted-content owner team through a named context (the `ForRulesChangeSet` precedent), instead of child-of-Task with the secure-child census and reconciler. Reason: the table is not live, and the reconciler would query it.
- (b) Is splitting the person routes into their own PR fine?

**uac-r2 answered on 2026-12-22: (a) yes, (b) yes.** Conditions for this PR: a named context with a caller guard and no fallback owner; ids, codes and dates only; the Task link cascades on delete only (`-Verify` compares all six actions); writer-only refusal tested on every generic path; each recipient's access to the Task checked when the notice is sent, unknown = retried; the owner census records why the table is not in the lineage; a snooze honoured in either order and while a delivery runs. **Held until task 700:** the `restricted-content-owner-role.json` and `SecureBuRoleDepthAssertion` entries and their tests; until then nothing queries the table. Routes PR: suppress and override need Write on the Task; snooze stays at Write until the owner rules (uac-r2 supports Read). uac-r2 runs two passes on each PR.

## Build state (checkpoint, 2026-12-22)

Done: the table key gained `sprk_recipientkey` (script, 23 Pester tests, doc; commit 57b4da2564). In `Services/Rules/Sweeps/Reminder/`, written but **never compiled or tested**: `ReminderResolver.cs` (pure), `ReminderSweepOptions.cs` (options, settings, fail-closed switch), `ReminderPlanner.cs` (Task query, plan per Task), `ReminderNotifier.cs` (recipients and notices).

To write, in this order:

1. `RulesNoticeEnvelope.ReminderOutcomeKind = "reminder"` (`Services/Notifications/Envelopes/RulesNoticeEnvelope.cs`); the notifier already uses it.
2. `ReminderStore.cs`:
   - `ReadAsync(taskIds, app, ct)` returns `ReminderRow`s. Filter createdby = app; treat MoreRecords as a fault.
   - `LogDeliveredAsync`: create-only, recipient key `all`, channel In app; a duplicate (0x80040237) means already logged.
   - `MarkSnoozeDeliveredAsync`: sets the delivery columns on the person's row.
   - The owner question waits for uac-r2's answer (a). Copy `ChangeSetStore.CreateRowAsync` and `OwnerQuestionOf`.
3. `ReminderDeliveryJobHandler.cs` (`rules.reminder`):
   - Ids-only payload (task, offset, due date, person?, snooze-until?), deterministic idempotency key, services resolved lazily.
   - Re-check the switches and re-plan before sending. Not in the plan any more = Success, nothing sent.
   - Deliver, then log when at least one person was reached. A fault = Failure (retried); use `job.IsFinalDelivery`.
   - Nobody reached and no fault = no log row, and a 24-hour marker in `IDistributedCache` so the sweep does not queue it every run.
4. `ReminderSweepService.cs` and `ReminderSweepJob.cs`: copy the miss sweep (cursor, per-row fault isolation, counts); submit jobs through `JobSubmissionService`. Cron `*/15 * * * *`.
5. `RulesModule.ReminderSweep.cs`: copy `RulesModule.MissSweep.cs`, plus `AddScoped<IJobHandler, ReminderDeliveryJobHandler>()`.
6. `RecordTableRules` entry (`CreatedOnlyByItsWriter`), plus the guards that list `sprk_rulesimulation`: `RecordOwnerAssignmentCensusTests`, `ChildRowOwnershipBuilderGuardTests`, `RestrictedContentOwnerRoleGuardTests`, `WriterOnlyTables*GuardTests`, `RecordTableRulesTests`, `SecureBuRoleDepthAssertion`.
7. Tests: resolver (every acceptance criterion), planner, notifier, handler, sweep. Model the world on `Sweeps/Miss/MissWorld.cs`.

Decisions made while writing:

- A digest reminder is dropped before the nearest one is chosen, so a passed digest date never hides an unsent notice.
- A Mandatory rule keeps its own reminder when an Override names another recipient; the override is added beside it.
- One person's delivery fault never stops the others. A person who snoozed counts as reached, so no fallback is sent.
- The recipient role is read from the source Action's record, not the Task's assignee slots, so reassigning a Task does not move its reminders. State this in the PR.

Gotcha: never run `python -` with a heredoc here, even an empty one. It hung for two minutes.

## Content finding (2026-12-22)

No rule in `content/docketing/rules` names a reminder set, and no parameter file outside the schema examples defines one. Until content is authored, the sweep sends only the reminders a Task override adds. This is content work, not part of 412: report it and file it.
