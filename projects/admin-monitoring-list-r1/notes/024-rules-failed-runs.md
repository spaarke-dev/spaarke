# Task 024: choices and deviations

Placement: in the BFF, for the reasons in `design.md` §9. One call at the end of an existing job handler. No endpoint, setting, package, table or registration.

## Choices

| Choice | Alternative | Why |
|---|---|---|
| Only listed codes are shown under their own name (`rules:run-failed`, one row per code). Every other code, also a new, empty or unknown one, shares `rules:run-stopped-other` | A row for every code | The list in `SystemAlertReason` is closed (FR-06). Its 31 rules codes are agreed with spaarke-rules-engine-r1 and uac-r2, and so is each later one |
| `ProcessAsync` calls the former method, now `ProcessDeliveryAsync`, and looks at its outcome: Poisoned, or Failed on the final delivery | A call at each place where a run ends | One place, and the condition is the one `ServiceBusJobProcessor` uses to dead-letter |
| The new code is in `EvaluateActionJobHandler.RunEnded.cs` | In the main file | The diff of the main file stays at three places |
| The code comes from `JobOutcome.ErrorMessage` | A new property on `JobOutcome` | Every `Failure` and `Poisoned` of this handler carries a code there and nothing else, and the processor logs it already. It is only compared with the list, so another text gives the general row |
| The line "run ... failed (code); no retry will be made" (event 50503) moved from `FailAsync` to `ProcessAsync` | A second line beside it; a line at each place that had none | Now every run that ends has it once, with run id and job id, before the alert. |
| `rules.action.not_found` raises nothing | A row | There is nothing to do for a deleted Action. The log has the line |
| 20 seconds for the whole alert | The 40 seconds of the service | The queue message stays locked meanwhile. Row work has 10 of them; a bell not sent by then is not sent again |
| No correlation id and no number on the row | The correlation id of the run | FR-24: the reason code only |

## Known limits

- `rules.evaluate` only. `rules.recalculate` and `rules.reminder` have handlers of their own and are not covered. Messages that Service Bus dead-letters itself, and a job whose handler could not be built, are not seen here; `queues:failed` counts them.
- A run that is started again from the dead-letter queue and fails again counts once more, and so does one that Service Bus delivers again because its message could not be settled.
- A run whose payload cannot be read, or whose pass key belongs to another caller, has no run id. Its line has the job id.
- The two endings whose own line already had code and run id (a refused run record; an Action whose source was deleted) now have two lines, with different event ids.

## Follow-up

- A view of failed rules runs on `sprk_processingjob` (status Failed, job type "Rules evaluation"). The seven views in the SpaarkeMaster solution do not select by job type, so the code has no link. With the view, the link is one line in `SystemAlertLinks` and one argument of `RulesRunFailed`.

## Tests

- `RulesFailedRunAlertTests`: the real handler over the evaluation rig (one new property, `MoreServices`), with the real alert service, table and bell. `SystemAlertCodesTests`: which codes may be on the shown list, with a control in both directions.
- Beyond the acceptance criteria: the log line with code and run id before the alert, the codes that are not on the list, the count, last seen and second bell of the general code, alerts off, and the time limit. Each is a choice above or a condition agreed with the owners.
- Shown to fail without the rules: with seven turned off in one trial build (final delivery only, log before alert, 20 seconds, the general code, a cancellation caught, the shown list, a deleted Action raises none), 15 of 65 cases failed. The last rule was hidden by another one there, so it had a trial build of its own: its case failed.
- Final code: SystemAlert, `Services.Rules`, DiGraphValidation, record creation pipeline and job processor tests 8,224 passed, 0 failed.
- ArchTests (rules, engine, DI, log content, censuses, alert table, narrowing, placement, job guards): 923 passed, 0 failed (filtered run); no baseline changed. Whitespace format check: clean. Publish size and package check: not measured in this step.
