# Task 405b: renewal completion and the IP writes switch

> State (2026-12-22): only the **default-OFF switch** is built. Part 1 (the ClosureService close) and part 2 (the IP completion intake, close by Action,
> paid by another channel) are **not started**; fresh agents will build them. uac-r2 has ruled on the three decisions in section 4: the POML's ruling constraints
> (commit `4356d0cc93`) are binding and win over anything recommended here.
> Brief: `tasks/405b-renewal-completion-intake.poml`. Paths are under `src/server/api/Sprk.Bff.Api/` unless they start elsewhere. Line numbers are as of
> `eb19a32316`.

## 1. The switch: `Rules:IpRenewals:Enabled`

uac-r2 ruled that 405a's W3 caller must not run on DEV until later review and field-security steps are done, and DEV builds take master.

- **Setting.** `IpRenewalsOptions` (`Services/Rules/Execution/Outcomes/Ip/IpRenewalsOptions.cs`), section `Rules:IpRenewals`. On only for `true` (any case). Absent,
  empty or unparseable is OFF. It is read with `IpRenewalsOptions.IsOn`, not the configuration binder: the binder throws on a value it cannot parse,
  which would fail every run instead of leaving the writes off.
- **Shape.** `IOutcomeHandler.IsEnabled` (a default interface member, true) and one condition in `OutcomeHandlerRegistry.Resolve`. A handler that is off
  answers NotAvailable, exactly as an unregistered one, so the executor's existing no-handler path runs: `HeldNoHandler` / `HandlerNotAvailable`, no claim, no
  W3 call, and the refused-period cascade does not fire. `PlanExecutor.cs` (task 405c's file) is unchanged. The registration stays unconditional
  (ADR-032): the flag is not an `if` around it. Rejected: a refusal inside the handler (the executor would have taken the claim, and the cascade would
  take the period's Tasks), and conditional registration (an asymmetric registration).
- **Not behind it:** 405a's Closed-right skip and claim-holder checks.
- **It takes effect on restart.** `IOptions`, so a changed App Service setting applies when the app restarts, which App Service does on a settings change.

### Turning it on

Turning it on is **uac-r2's per-environment settings change, on the owner's go**. It is never a commit (guarded: `IpRenewalsSwitchDefaultOffGuardTests`).
Preconditions, all of them:

1. IP 064c-1 to 064c-4 reviewed.
2. DEF-40 field security live (the 405a list: `notes/task-405a-renewal-periods.md`, "DEF-40 field security before 405a's caller goes live").
3. Engine tasks 405e, 405f and 405g landed.

### Intents held while it was off

**They are not replayed.** A run that held its RaiseRenewal intent finished, and a finished run is never executed again
(`EvaluateActionJobHandler.cs:455`: "was already complete; nothing was done"). After turning the switch on, each right evaluated while it was off needs a **re-plan** (a new
evaluation) before its open period reaches IP. The re-plan must not make a second set of that period's Tasks: the Tasks made while it was off exist, under the
earlier Action's claims. That is for the turn-on plan (405e, the reconcile) to settle; it is not solved here.

### What parts 1 and 2 must do with it

Inject `IOptions<IpRenewalsOptions>`; no second flag. When it is OFF:

| Path | OFF |
|---|---|
| `ClosureService`, a renewal due or grace Task | no W5 call, no Abandoned refusal, the completion Action recorded as today |
| `IpRenewalCompletion` intake | nothing written; Unavailable (retryable) with its own code, never Refused |
| `EngineRenewalTaskConfirmation` | NotKnown |
| `RaiseRenewalHandler`, a period paid by another channel | nothing to add: the handler never runs when it is off |

**The period in the completion Action's key (recommended, not built): on in both states.** With one key in both states, a Task closed while the switch is off and
an IP raise for the same period after it is on meet the same key, so there is one completion Action. If OFF kept today's per-Task key, the later raise would
file a second Action for the period. The cost is the same as for held intents: that one Action was evaluated while no period was recorded at IP, and an
Action is evaluated once per run id, so the next period still needs the re-plan above.

## 2. Findings: the close path has no trusted link to its Task

uac-r2's condition 2 (a person must not be able to fake a close by editing the Task) cannot be met from what is recorded today.

- **What a close writes.** `ClosureService.CloseCoreAsync` step 7 (`Services/Rules/Closures/ClosureService.cs:387`) calls `EngineEventWriter.CloseAsync`, whose `CloseFields`
  (`Services/Rules/Execution/EngineEventWriter.cs:792`) writes only the Task: the status triple (with `sprk_completeddate`), `sprk_completionoutcome`, `sprk_runid` and the
  outcome's entry in `sprk_fieldprovenance`. **No run row is written.**
- **All of it can be faked.** None of the engine stamp columns is field-secured (`scripts/rules/Deploy-RulesEventSchema.ps1`). The run id is
  `ClosureRunId.For(task, outcome)` (`Services/Rules/Closures/ClosureModels.cs:329`), a plain SHA-256 of public values, and the provenance hash has no secret either.
- **`modifiedby` is not enough.** App-only writes a person can trigger replace it:
  - `POST /events/{id}/complete`: `EventsCapability.CompleteCoreAsync` (`Services/Events/EventsCapability.cs:1126`, the write at `:1172`) needs the caller's Write, then writes
    Completed and today's date app-only. So: natively set the outcome, run id and provenance, then complete the event. The row then looks like an engine close.
  - The External SPA event PATCH (`Infrastructure/ExternalAccess/ExternalDataService.cs:3926`).
  - `UndoService.cs` already records this as a known limit of `modifiedby`.
- **The pattern to copy exists.** 409b's confirmation record, `Services/Rules/Evaluation/RunRecorder.Confirmation.cs`: opened before the write, completed only when the
  write is `Written`, and trusted through `RunRecorder.IntegrityOf` (created and last modified by the application, on nobody's behalf). It is a `sprk_processingjob` row, so no schema change.
- **Where the W5 step goes.** Both the first close (`ClosureService.cs:412`) and a repeat close (`:292`) go through `RecordCompletionAsync` (`:420`). A repeat takes its date from
  `StoredCloseDate` (`:472`), which reads the editable `sprk_completeddate`: W5's `paidOn` must come from the trusted record instead.
- **The Abandoned refusal.** It belongs in the lone-member branch, before the Mandatory check (`:226`), so both classes give the renewal code. The access order is already right: the
  route filter answers for the Task before the service runs, on the single route (`Api/Rules/RulesClosuresEndpoints.cs:50`) and per bulk item (`CloseBulkItemAsync`), so an unreadable
  Task gets the uniform not-found. It still needs its test.
- **Production reach today.** `RightSource` is unset (`InteractiveRulesService.NoActionRightSource`), so every production close answers 503 before any write.

## 3. Findings: W5's outcome entry

`Services/Ip/Renewals/IpRenewalDecisionWriter.cs`, called with `IpRenewalDecisionInput.ForOutcome(renewalId, paidOn, taskEventId, occurredAt)`.

- **Order.** The Task confirmation is asked first (`:360`); NotKnown is Refused `ip_renewal.task_unconfirmed`. Only then does `DecideOutcome` (`IpRenewalDecisionRules.cs:611`) run.
- **AlreadyWritten is exact.** Only when the row is Paid **and** its `sprk_paidon` equals the given `paidOn`. Any other closed state is Refused `ip_renewal.decision_closed`.
- **Consequence.** A Task the intake closed has no person's close behind it, so a person's later close of it is refused as unconfirmed, not AlreadyRecorded (criterion 2, reverse
  order), unless decision 2 below is settled.
- **Renewal id.** `IpRenewalPeriodRules.RowIdOf(rightId, designItemId, period)` (`:217`) is IP's exported W3 id.
- **Registration.** `IpModule.cs:95` registers the stub confirmation with `TryAddSingleton`, before `AddRulesModule`: the engine's must `Replace` it.
- **Pins.** `IpRenewalDecisionWriterCallerGuardTests` has one empty allow-list for both the entry and its input factory, so one method must call both.
- **Facts.** The fact source supplies every part of check (a): `renewal.lastRecordedPeriod`, `lastPaidPeriod`, `lastPaidOn` (`Services/Ip/IpFactReadModel.cs:420`) and `status.lifecycle`.

## 4. The three decisions (ruled by uac-r2, 2026-12-22)

These are the questions and what was recommended. The rulings are in the POML; one is stricter than the recommendation: the closure record's key comes from (Task, outcome)
alone, so a repeat by a different closer is refused and the record stays open.

| # | Question | Recommended |
|---|---|---|
| 1 | The trusted link between a close and its Task | A closure record copied from 409b's confirmation record, for renewal due and grace Tasks only, holding Task, right, member key, outcome, date and closer. After a crash between the close and completing the record, a repeat close may complete it when Task, outcome, date and closer all match. |
| 2 | A person closes a Task after IP's raise closed its period | `ClosureService` first reads IP's facts; when period N is already paid, it skips W5 and goes straight to the enqueuer. |
| 3 | Who may read the facts app-only | `RulesBackgroundFactCallerTests` allows `FactCaller.ForBackgroundRun` only in job handlers and scheduled jobs, and neither the intake nor `ClosureService` is one. A named allowance for each, reviewed by uac-r2. |

## 5. Choices accepted by the coordinator (2026-12-22)

- **Chain depth (FR-17).** `spec.md:113` asks for a maximum chain depth; a search of `src/server` found none in the rules engine code. Part 2 tests one evaluation per period, bounded
  by `IpRenewalPeriodRules.MaxPeriod` = 200 (`:88`).
- **Dates.** The intake closes Tasks, and dates the completion Action, with IP's `lastPaidOn` when N is the last paid period. Otherwise, and for the lapse kinds, with the
  engine's current date. Never the payload's `BaseDate`.
- **The CompletionRegarding warning.** `CompletionRegarding.ResolveAsync` (`Services/Rules/Execution/Outcomes/Events/CompletionActionEnqueuer.cs:524`) finds the completed Task by comparing the Action's key
  with `CompletionActions.ActionId(task, outcome, code)` (`:564`). A period key (`CompletionActionKey.For`) never matches, so it answers `TaskNotFound` and the job logs the Warning
  `CompletionRegardingDropped` (`EvaluateActionJobHandler.cs:655`) for every renewal completion. The behaviour is right (a cycle Task has no block, so it is never regarded); the Warning is false.
  Part 1 or 2 recognises a period key and answers "nothing regarded" without it.

## 6. Other facts the next agents need

- `EngineTaskRow.CreatingVersionOf` (`Services/Rules/Execution/EngineTaskRow.cs:104`) knows CreateTask intents only. Verifying a RaiseRenewal claim row needs the same walk for
  `IntentKind.RaiseRenewal` with member key `period:N`.
- `EngineRunKind` ends at `Miss = 8` (`EngineEventWriter.cs:53`). The close by Action needs a new kind, which every other route method must refuse; copy `MarkMissedAsync`.
- `EngineEventWriterCallerGuardTests` allows outside callers one method each; the new writer method needs its own row and its own pin with must-fire controls.
- `EvaluateActionProducerGuardTests` allows `CompletionActionEnqueuer` and `IpActionEntry` only, so the intake must enqueue through the enqueuer.
- `RulesOutcomeHandlerCallerGuardTests` constructs a `RaiseRenewalHandler` in a probe: a constructor change there must be mirrored.
- uac-r2's condition 1 (person-less close): a row that fails K3 is left alone and **counted under a code**, never closed.

## 7. Defect found, not fixed by the switch commit

- `Services/Events/EventsCapability.cs:1126` (`POST /events/{id}/complete`) completes an engine renewal Task like any event. **Failure:** a user completes the "renewal due" Task there; the
  Task shows Completed, but no completion Action is recorded and IP is not told, so the next period is never planned. Filed as #4428. uac-r2 ruled that 405b refuses renewal due and grace Tasks on every such route (POML); the general case stays in #4428.

## 8. Placement and justification (the switch)

- **Placement:** the BFF, on the existing IpIntegration registration. No endpoint, package, background work or schema.
- **Component justification:** in the remarks of `IpRenewalsOptions`.
- **Publish-size delta:** measured by the coordinator at landing. One small class and one property; no package was added.

## 9. Results (the switch)

| Check | Result |
|---|---|
| `-warnaserror` builds (BFF, unit tests, ArchTests) | 0 warnings, 0 errors |
| Unit tests, `Services.Rules` and `Services.Ip` | 2,445 passed |
| Rules seam and auth suites (NotifyOutcome, NoticeGroup, FactResolver, InteractiveAuth, TimelineAuth) | 115 passed |
| Full ArchTests | 3,925 passed, 2 failed, both in this task's new guard class. Fixed; that class then passed 15/15. The full suite (28 minutes) was not run again after the fix |
| `dotnet format whitespace` on the changed files | clean |
| `dotnet list package --vulnerable --include-transitive` | no vulnerable packages |

The two ArchTests failures were real faults in the new guard: a `\b` that missed the `Rules__IpRenewals__Enabled` form (its own control caught it), and
`appsettings.template.json` not being valid JSON until its `#{TOKEN}#` placeholders are filled. A placeholder now reads as `true`, so a tokenised flag fails too.

Seeded checks (each file restored and compared byte for byte):

| Seed | Failed |
|---|---|
| The setting defaults to on when absent | `DefaultConfiguration_IsOff` (1 of 54) |
| The registry ignores `IsEnabled` | 12 of 54: the default, every non-true value, and `SwitchedOff_IsExactlyAsWithNoHandler` |
| `appsettings.template.json` turns it on | `NoAppSettingsFileTurnsItOn` (1 of 15) |

Known limits: the guard cannot see a setting made by hand on an App Service, or one assembled at run time.
