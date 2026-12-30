# Task 023: choices and deviations

Placement: in the BFF, for the reasons in `design.md` §9. One more check in the existing sweep. No endpoint, setting, package, table or registration.

## Choices

| Choice | Alternative | Why |
|---|---|---|
| The communication queue joins `DeadLetterQueueService.AllowedQueueNames` | A reader for the sweep only | The list has two readers: the sweep, and the check inside the service. No admin route reads it: the intake routes, the only callers beside the sweep, have their own closed list of three names (`IntakeRunsAdminEndpoints.AllQueues`) and still refuse this queue. So nobody can list or send again more than before. Task 023b needs the queue on the list |
| `CommunicationQueueName` of the service is null when the setting is empty or names another queue on the list | Count that queue as e-mail too | A shared queue also holds other jobs. It keeps its one `queues:failed` row |
| The number is counted up to 100, and reading stops there; "100 means 100 or more" is a fixed sentence in "what to do" | The number up to 1,000 | Note 022 section 3 rule 3, and the same wording as `queues:failed`: texts are fixed per code and written at the opening |
| 1,000 messages read and none held: the check throws, as for a failed read | Return quietly | The row stays as it is, and the failed run shows through `jobs:failed` that the queue was not read to its end |
| 1,000 messages read and some held (fewer than 100): the row gets the number found | Change nothing | That some are held is certain; the number can be low |
| A message without a readable subject id counts as one e-mail | Leave it out | Note 022 table A: it is held, and only a person can remove it |
| Reason `LeftMailbox`, set by the handler in `JobOutcome.DeadLetterReason`; the queue job uses it only when the message was not sent again | The queue job derives it from the error text | The handler already knows the case (`goneAtFirstSight`) |
| "Sent again" is the property `RedriveTimestamp`, which "send again" of the service already writes | A new property | It exists |
| "What to do" names the Azure portal (Service Bus Explorer) | An admin route | The routes come with task 023b, which changes this text. A copy sent from the portal leaves the original in the queue, so the text says to remove it |

## Time and memory

Pages of 100, at most 1,000 messages; every page has the run's cancellation token. Of a message only the mailbox message id is kept, and only during the count. Ids are not logged.

## Changes outside the task's file list

- `IncomingCommunicationJobHandler.cs`: sets the reason. Bells and logs are unchanged.
- `IntakeRunsAdminEndpointsContractTests`, `IntakeRunsAdminNoEngineContractTests`: the expected queue list, as note 022 section 4 foresaw. The test of a refused queue name now uses a name that is not on the list.
- `SystemAlertSweepJobTests`: one text, "1 of 3 sources" (was 2). `SystemAlertEmailTests`: one comment.
- `MONITORING-AND-ALERTING-GUIDE.md`; the list of dead-letter reasons in `INTEGRATION-CONTRACTS.md`.

## Known limits

- Messages that left the mailbox before this change have the reason `Poisoned` and count until they are removed.
- Messages with the reason `LeftMailbox` stay in the queue until somebody removes them. With 1,000 of them in front, a held e-mail behind them is not seen; the sweep then fails, as above.
- A copy sent again from the Azure portal has no `RedriveTimestamp`. If the e-mail has left the mailbox by then, the copy counts only when it kept its delivery count property from before.
- A webhook message without a message id carries the subscription id as its subject, so several of these count as one.

## Tests

- `HeldEmailAlertTests`. Beyond the acceptance criteria: a held e-mail behind the first page (the count must read on); the reason, through the real queue job and handler (FR-22); an empty or shared queue name (no second row); no content in row or log (ADR-015).

- Shown to fail without the behaviour: with the four rules turned off in one trial build (same e-mail once, read past the first page, sent again, close at zero), 5 of the 15 cases failed.
- Final code: `HeldEmailAlertTests` 15 passed. SystemAlert, DeadLetter, Communication, IncomingCommunication, DiGraphValidation, IntakeRunsAdmin and job processor tests together: 6,023 passed, 2 skipped (marked Skip in the code), 0 failed. The bell tests are unchanged.
- ArchTests (background jobs, DI, log content, mail, Service Bus): 416 passed, 0 failed (filtered run).
- Whitespace format check: clean. Publish size and package check: not measured in this step.
