# Task 023b: choices and deviations

Placement: in the BFF, for the reasons in `design.md` §9. Three admin routes over the existing queue service. No setting, package, table, registration or background work.

## Choices

| Choice | Alternative | Why |
|---|---|---|
| The queue job writes `HeldReason` and `HeldCommunicationId` on the dead-lettered message | Read them from the error text | The text must never be shown; a code and an id are safe to show |
| Reason codes are a closed list (`HeldEmail`); anything else reads `Unknown` | Show the reason as it is | A reason set by hand in the Azure portal is free text |
| The list also has the `LeftMailbox` messages, with `held` false | Leave them out | They stay in the queue until somebody removes them, and 1,000 of them stop the sweep (note 023) |
| The 14 days count from the message's time on the queue, for an e-mail known to be filed | `JobContract.CreatedAt` | Each failed run writes the markers again, so an e-mail sent again on day 10 can still be completed on day 15 |
| An e-mail not known to be filed can always be sent again | Refuse when the job is old | It may not be filed at all. If it is, the run itself refuses it (`TooOldToResume`, #4825) |
| `TooOldToResume` is always refused | Only by age | Its message is new on the queue, but no run can complete the e-mail |
| Send and remove do not stop when the caller goes away | Use the request's token | A stop between "sent" and "taken out" leaves both |
| Removing needs the caller's object id | Log "(unknown)" | FR-22: the log says who |
| "What to do" of `communications:held` names the list command | The Azure portal | The commands exist now |

## Changes outside the task's file list

`HeldEmail.cs` (new), `JobOutcome`, `CommunicationJobProcessor`, `IncomingCommunicationJobHandler` (code and id only; bells, logs and retries unchanged), `SystemAlertCodes` (one text), `SystemAlertState.TechnicalIdOrNull` and three helpers of `IntakeRunsAdminEndpoints` (now internal, for reuse), route ledger, guides, `FakeDlqServiceBus`. The guide's step 1 for a new reason now names `unified-access-control-r2` too.

## Known limits

- A message held before this change has no code or communication id: it shows `Poisoned`.
- Send again and remove reach the first 1,000 messages of the queue (`DeadLetterQueueService.MaxScanMessages`).
- If Service Bus takes the new message and then fails to remove the old one, the answer is an error and both exist. A second run of the same e-mail does nothing twice.

## Tests

Beyond the acceptance criteria: a Service Bus failure (it must not read as success), a caller without an object id, and the code and id through the real queue job and handler.
