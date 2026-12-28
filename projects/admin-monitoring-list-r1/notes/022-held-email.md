# 022 Held inbound e-mail: how to find it, how to know that none is held

Read in the code on 2026-12-28; nothing was run. Paths are under `src/server/api/Sprk.Bff.Api/`. Short names: **handler** = `Services/Jobs/Handlers/IncomingCommunicationJobHandler.cs`, **processor** = `Services/Communication/IncomingCommunicationProcessor.cs`, **queue job** = `Services/Communication/CommunicationJobProcessor.cs`, **DLQ service** = `Services/Jobs/DeadLetterQueueService.cs`.

## 1. Answer

- **Definition.** An inbound e-mail is *held* when its message lies in the failed-message part (dead-letter queue, DLQ) of the communication queue (`ServiceBus:CommunicationQueueName`). That queue carries one job type only (queue job :149-164), so every message there is about an inbound e-mail.
- **Finding all of them.** The row's "what to do" text names an admin route that lists that DLQ. No new store. The route is a new endpoint, which this project's scope excludes today: see the question in section 6.
- **Knowing that none is held.** The sweep reads that DLQ to its end and finds no held message. A DLQ message does not expire; it leaves only when it is sent again or removed ([Microsoft Learn](https://learn.microsoft.com/azure/service-bus-messaging/service-bus-dead-letter-queues)).
- **Three cases are not held** (table B): the e-mail is filed and its job is complete, so no queue can show them. Their bell stays.

## 2. Every path

**A. The message ends in the DLQ.** Before that it is retried, up to 5 deliveries (`Services/Jobs/JobContract.cs:65`, `:117`).

| Path | Where | E-mail filed? | Told today by | Solved by |
|---|---|---|---|---|
| Owner of the record not resolved, or filing not decided (`HoldAsync`) | processor :1097, :1108, :1127; handler :135, :225-246 | No | Bell, handler :245 | Correct the record, send again |
| Files not stored | processor :702 | Yes | Bell, handler :195 | Send again |
| Existing record could not be looked up | processor :912, :935, :976, :993 | Not known | Bell, :195 | Send again |
| Start not recorded | `InboundRun.cs:200`, `:212` | No | Bell, :195 | Send again |
| Failed before the record existed | handler :137-148 | No | Bell, :195 | Send again |
| State not readable | `InboundRun.cs:148` | Yes | Bell, :195 | Send again |
| Other failure after filing | processor :172, :470 | Yes | Bell, :195 | Send again |
| Intake request not complete | processor :2883 | Yes | Bell, :195 | Send again |
| Intake request refused by its container | processor :2875 | Yes | Bell, handler :189 | By hand, then remove |
| Message left the mailbox, after an earlier failure | processor :323; handler :163, :202 | No | Bell, :195 | By hand, then remove |
| Message left the mailbox, first delivery | processor :323; handler :173 | No | Log | Nothing to do |
| Another run held the lock to the last delivery | `InboundRun.cs` `AcquireAsync` :233; handler :182 | By the other run | Log | Send again (does nothing if done) |
| Payload without message id or mailbox | handler :66-100 | No | Log | By hand, then remove |
| Message not readable, or of another job type | queue job :131, :162 | No | Log | Remove |
| Unexpected error, or host stopped at the last delivery | queue job :211, :180; handler :119 | Not known | Log | Send again |
| Moved by the queue itself: 14 days old, or 10 deliveries | `infrastructure/bicep/modules/service-bus.bicep:45-47` | Not known | - | Send again |

**B. The job completes; nothing is in the queue.** The e-mail is filed and a person may have work to do.

| Path | Where | Told today by | Found by |
|---|---|---|---|
| Message left the mailbox before the end | processor :341 | Bell | Link in the bell |
| Not known whether this server sent it; files not stored | processor :1705 | Bell | Link in the bell |
| Intake needs a person | processor :2861 (via :2962) | Bell, once per sender and day; log each time | Bell; query in `docs/guides/COMMUNICATION-ADMIN-GUIDE.md` |
| A container permanently refuses a file | processor :2412 | Log | Log |

**C. Not held e-mail.** A message that no source has queued yet: three sources queue it (`Api/CommunicationEndpoints.cs:1609`, `InboundPollingBackupService.cs:549`, `MailboxDeltaReconciliationService.cs:248`); a failed poll is a failed job and has its row already. Intake runs on hold have their own list (`GET /api/admin/intake/runs`).

**Callers that alert administrators about an inbound e-mail:** handler :189, :195, :245; processor :341, :1705, :2861. All use `Communication:OwnershipHoldAlertUserIds`. Two methods share the name `AlertAdministratorsAsync`: handler :255 (only for `HoldAsync`) and processor :3155 (all others).

## 3. Rules that both ways need

1. **One row.** The queue joins `AllowedQueueNames` (DLQ service :85). The sweep uses the code `communications:held` for it *instead of* `queues:failed`. So a held e-mail gives one row; the other queues keep `queues:failed`. A separate code is needed because its instruction differs.
2. **Count e-mails, not messages.** Two sources can queue the same message; the number is the count of different `SubjectId` values (the mailbox message id). The same e-mail in two mailboxes counts as two.
3. **Zero must be certain.** Read pages until one comes back empty, up to 1,000 messages. A failed read, or the limit reached with nothing held found, changes nothing. From 100 on, the text says "100 or more".
4. **"Left the mailbox at the first delivery" is not counted**: it is often a person tidying the mailbox, and today it gives no bell. The queue job gives it its own dead-letter reason. If the message was sent again by an administrator, it *is* counted, until it is removed.
5. **Sent again = in process, not held.** The row may close and open again (with a bell) if the message fails again, about 15 minutes later.
6. **Age limit.** A filed e-mail can be continued for 14 days (`InboundRun.cs:22`). For an older one the route refuses "send again" and says: complete it by hand, then remove.

## 4. Two ways

Both start with the row and the sweep, which need no endpoint. Until a list exists, the messages can be seen in the Azure portal (Service Bus Explorer) by people with Azure access; the bell stays meanwhile.

**Way 1 (recommended): the queue and an admin route.** Under the existing `SystemAdmin` policy, `/api/admin/communications/held`: list, send again, remove. It uses the DLQ service, which can list (:167) and send again (:255); remove is new. The list shows sequence number, time, job id, correlation id, a reason code and, when filed, the communication id; never the stored error text. The queue job adds the reason code and the communication id to the message. *Cost:* about 2 to 3 days with tests; no table, column, package or new permission in Dataverse. `uac-r2` reviews the route. Tests that fix today's queue list change (`IntakeRunsAdminEndpointsContractTests.cs:921`, `:927`; `IntakeRunsAdminNoEngineContractTests.cs:92`, `:131`).

**Way 2: a clickable list in the app.** Way 1 plus one `sprk_processingjob` row per held e-mail, with a new job type, a view and a link in the alert row. *Cost:* about 3 more days, a schema change, a view, read rights for administrators, and a comparison with the queue in every sweep, because two places then hold the same fact.

Section 11 of the root CLAUDE.md, for Way 1:

| New | Existing | Can it be extended? | Without it |
|---|---|---|---|
| Admin route | `/api/admin/intake/dlq` | No: it lists and sends only messages with an intake run id (`Api/Admin/IntakeRunsAdminEndpoints.cs:572-596`, `:698`) | The row gives a number, but no list of the e-mails |
| "Remove" in the DLQ service | Send again | Yes, one method. It logs who removed which message | A message that can never succeed keeps the row open for ever |
| Code `communications:held` | `queues:failed` | No: the text and the count rule differ | The row cannot say how to find the e-mails |

## 5. When today's bell may go

- It goes only for handler :195 and :245, whose e-mails the row covers. **It stays** for handler :189 (it can name a request to correct) and for the cases in table B.
- **`Communication:OwnershipHoldAlertUserIds` stays**: the remaining bells use it, and the intake e-mail door requires it (processor :2836).
- First, on dev, one test e-mail per reason that can be produced: the row opens with the right number, the list shows each one, "send again" and "remove" close the row.
- On each environment that gets the removal: `SystemAlerts:Enabled` is on and the administrator group is set.
- Known change: the row rings once per opening. A further held e-mail raises the number without a bell. Severity **Critical** keeps today's high priority and adds the e-mail of FR-25.

## 6. Question for the owner

**May this project add one admin route that lists held e-mails, sends them again and removes them (Way 1), and is that route, named in the alert row, enough for "an administrator can find every held e-mail"?**
Recommendation: yes. Jobs and intake runs already work this way, and a clickable list (Way 2) can be added later without changing Way 1. With a no, today's bell stays beside the row. Until the answer, the row and the sweep can be built; the route and the removal of the bell wait.

## 7. Proposed new texts (if the answer is yes)

**FR-22**: An inbound e-mail is held while its message is in the failed-message part of the communication queue. The sweep shows this as one row, code `communications:held` (Critical), with the number of different e-mails; that queue gets no `queues:failed` row. The row's text names the admin route that lists them, sends them again or removes them. A message that left the mailbox before its first delivery is not counted. The row is resolved only when the queue was read to its end and none is held; if a person closes it earlier, the next sweep opens it again. - Acceptance: tests for some, none, closed by a person, unreadable, limit reached, the same e-mail twice, and one row only; every held message is in the list.

**FR-23**: The bells for e-mails that FR-22 covers (`IncomingCommunicationJobHandler`: `HoldAsync`, and `UnfinishedAsync` except "intake refused") stay until FR-22 is shown to work on dev, and are removed only where system alerts are switched on. The other bells about inbound e-mail and the setting `Communication:OwnershipHoldAlertUserIds` stay. - Acceptance: until that change, the existing behaviour and its tests are untouched; after it, the tests of the bells that stay are unchanged.

**Unresolved Questions**: remove the first entry. **Scope** (spec and project `CLAUDE.md`): "no new endpoints, except the admin route for held e-mail (FR-22)".

**Task 023**: *files to modify*, add `DeadLetterQueueService.cs`, `CommunicationJobProcessor.cs`, `JobOutcome.cs`, a new `Api/Admin/HeldEmailAdminEndpoints.cs` and the two contract test files of section 4. *Constraint FR-23*: replace "`AlertAdministratorsAsync` and its tests" with the text of FR-23 above. *Step 2*: add the queue, the code, the count rules of section 3 and the route. *Step 5*: "Remove the two bells of section 5; keep the setting; measure the publish size." *Criteria*: add those of FR-22, and "send again" refused after 14 days for a filed e-mail. *Estimate*: 2-3 days. *Review*: `uac-r2` for the route.
