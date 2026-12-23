# Task 405b: renewal completion and the IP writes switch

> State (2026-12-22): the **default-OFF switch** and **part 1** (the ClosureService close) are built (sections 10 to 14). **Part 2** (the IP completion intake,
> close by Action, paid by another channel) is built (section 15); IP adds the gateway method that calls the intake in its own task. uac-r2 has ruled on the three decisions in section 4: the POML's ruling constraints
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
| `ClosureService`, a renewal due or grace Task | no W5 call, no Abandoned refusal, no completion date asked; the completion Action recorded as today, under the period's key |
| `IpRenewalCompletion` intake | nothing written; Unavailable (retryable) with its own code, never Refused |
| `EngineRenewalTaskConfirmation` | NotKnown |
| `RaiseRenewalHandler`, a period paid by another channel | nothing to add: the handler never runs when it is off |

**The period in the completion Action's key: on in both states (built; ruled by uac-r2, 2026-12-22).** With one key in both states, a Task closed while the switch is off and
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
- **Production reach.** When this was written every production close answered 503 before any write. Since task 408b-1 a close whose Task, source Action and request name one right goes through, so this path is reachable wherever that build runs (the renewals switch still decides the IP step).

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
  engine's current date. Never the payload's `BaseDate`. (Changed the same day: the date is always that of the period's own row, section 15.)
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

## 10. Part 1 as built

> Section 12 changed parts of this after review. Where they differ, section 12 is right.

### The close

`Services/Rules/Closures/ClosureService.Renewal.cs` holds the renewal steps; `ClosureService.cs` calls them in four places. For a due or grace Task
(`period:{n}/due`, `period:{n}/grace`), after the caller's Write check and the origin, right and release checks:

1. Abandoned is refused, 400 `rules.closure.renewal_decision_required`.
2. The Task's engine right must be the close's right (422 `stamp_mismatch`). IP's facts are read, app-only, for one question: is period N already paid? Facts that
   cannot be read, or are not in the contract's shape, are 503 `rules.closure.renewal_state_unavailable`.
3. The closure record is opened: Task, member key, outcome, date and closer, under a key made from (Task, outcome).
4. The close is written.
5. The record is completed. Only a written close gets here.
6. W5's outcome entry, dated by the record. Skipped when IP already shows the period paid.
7. The completion Action, keyed on the period.

A fault in 5 or 6 keeps the close, records no Action and answers 503 `renewal_not_recorded`; IP's final refusal is 422 `renewal_refused`. The same close again resumes there.

| A repeat finds | Answer |
|---|---|
| An open record with the same closer, date and member key | It is completed, and the close goes on |
| An open record with another closer or date | 409 `rules.closure.record_mismatch`; the record stays open and unchanged |
| A Completed record | It goes on for anyone who may write the Task, on the record's date |
| No record | 409 `rules.closure.record_missing`, unless IP shows the period paid |
| A record a person created or changed | 422 `rules.closure.record_untrusted` |

Switch off: steps 1, 2, 3, 5 and 6 do not run, and the confirmation is NotKnown. The Action's key carries the period either way.

### Each engine write to IP refuses by itself when the switch is off (uac-r2, 2026-12-22)

There is one reader: `IOptions<IpRenewalsOptions>`, whose value is set once, in `RulesModule.IpIntegration.cs`, by `IpRenewalsOptions.IsOn`. The two tests per path are "held or refused, IP's writer
never called" and "called directly, refused".

| Path | Checks the switch in | Held or refused when off | Called directly when off |
|---|---|---|---|
| W3, `RaiseRenewalHandler.ApplyAsync` | the registry (`IsEnabled`) and `ApplyAsync` | `RaiseRenewalHandlerTests.SwitchedOff_IsExactlyAsWithNoHandler` | `RaiseRenewalHandlerTests.SwitchedOff_ApplyItselfRefuses` |
| W5 outcome, `ClosureService.RecordRenewalPaidAsync` (part 1's only write to IP) | `CheckRenewalAsync` and the write itself | `RenewalClosureTests.SwitchOff_ClosesAsBefore_WithThePeriodKey`; turned off during a close: `SwitchedOffDuringAClose_HoldsTheClose` | `RenewalClosureTests.SwitchOff_TheOutcomeWriteItselfRefuses` |
| The Task confirmation, `EngineRenewalTaskConfirmation.VerifyAsync` (an answer, not a write; W5 writes nothing without it) | `VerifyAsync` | `EngineRenewalTaskConfirmationTests.W5_CalledDirectly_NeedsTheSwitch`: W5 itself refuses and writes nothing | `EngineRenewalTaskConfirmationTests.AnotherQuestion_IsNotKnown("switch")` |
| Completion intake, `IpRenewalCompletionIntake.RaiseAsync` (the engine's own rows, not a write to IP) | `RaiseAsync`, before any read | `IpRenewalCompletionIntakeTests.SwitchedOff_AnswersUnavailable_AndDoesNothing` | the same test: `RaiseAsync` is the only entry |
| Paid by another channel, `RaiseRenewalHandler.ApplyAsync` (the engine's own rows) | the registry and `ApplyAsync`, as W3 | `RaiseRenewalHandlerTests.SwitchedOff_IsExactlyAsWithNoHandler` | `RaiseRenewalHandlerTests.SwitchedOff_ApplyItselfRefuses` |

**The W5 write answers Unavailable, not Refused, with `rules.exec.ip_renewals_off`.** The person's close is already written at that step, so a final refusal would strand it. Unavailable keeps the
close and answers 503; the same close again records its completion Action. In production the options are read once per process, so this happens only if a new path calls the write
without the check.

**No refusal loses a person's close, but IP is not told of one made while the switch is off:** known limit 2.

### The refusal outside the closure route

`Services/Rules/Execution/RenewalTaskCloseGuard.cs`, not behind the switch. A due or grace Task set to Completed is 409 `rules.close.use_closure_route`; a failed check is 503
`rules.close.use_closure_route.check_unavailable`. It covers the complete route and the MCP tool (`EventsCapability`), the External PATCH, `DataverseUpdateHandler`,
`UpdateRecordActionCore`, `OwnedChildWrite.RefileAsync` (the Assistant's update tool and the browser's child routes) and the field-mapping push.

- The first three ask after their own access check. A writer that leaves access to Dataverse reads the row as the person first: a row they cannot read is passed on, so Dataverse answers it as before.
- **Not covered, because they cannot complete an existing Task:** `RecordCreationService.Repair` (fill-only, and a status is never blank), `WorkProductRecordPersister` (text into a
  configured field), `CommunicationCreateTaskApplyService` (only the Task it just created).

### Merge with 409c

- `Period` is passed to `RecordedTaskOutcome` by name. `RecordCompletionAsync` takes `int? period` as its last parameter; the other parameters keep their order.
- `RecordCompletionAsync` is still the only caller of `CompletionActionEnqueuer.RecordAsync` here, so there is no second path without `ExpectedSourceAction`. It has two call sites, as before:
  the first close and the repeat. Both must pass the checked Action.
- The renewal steps run after the origin, right and release checks, so 409c's source-Action check comes before all of them.
- `RecordRenewalPaidAsync` is internal, for its direct-call test. It reaches W5 only, never the enqueuer, and `IpRenewalDecisionWriterCallerGuardTests` pins it by signature: rename it there too.

### Component justification (CLAUDE.md section 11)

| New | Overlaps with | Why not extended | Without it |
|---|---|---|---|
| `RunRecorder.Closure.cs` | 409b's `RunRecorder.Confirmation.cs` | It is an extension: another record kind on the same class and row, with no schema change | Nothing a person cannot set shows that a Task was closed here |
| `EngineRenewalTaskConfirmation` | IP's NoEngine stub, `EngineRunConfirmation` | The first always answers NotKnown; the second confirms a run, not a Task | W5 refuses every close |
| `RenewalTaskCloseGuard` | `EngineEventRegardingLock` | The lock sees column names, not values, so it would refuse every status change | #4428: a renewal Task shown Completed whose next period is never planned |
| `RenewalTaskMember` | The planner's member keys | Pure parser shared by the two above and the close | Three copies of the same parse |

**Placement:** the BFF, inside existing services. No endpoint, package, background work or schema. One registration replaces the stub, in `RulesModule.IpIntegration.cs`.
**Publish-size delta:** measured by the coordinator at landing.

### Known limits

1. **Resolved in section 12 (ruled 2026-12-22).** *As first built:* an open record can block a Task that is still open. The record is opened before the close, under (Task, outcome) alone. If the close is then not written (for example the row
   changed), only the same person with the same date can finish it. The default date is today, so even the same person is refused the next day unless they send the earlier date. The BFF has no way to clear the
   record. The same applies to a Task reopened and closed again on another date. This follows ruling 1 as written.
2. **Ruled 2026-12-22: such a Task needs confirming, and says so (section 12).** *As first built:* IP never learns from the Task of a close made while the switch was off. The close and its completion Action are kept, but there is no closure record. After turn-on a
   repeat close is 409 `rules.closure.record_missing` unless IP shows the period paid, so the payment must reach IP another way (IP's own record of it, or the turn-on plan in section 1). This follows
   the switch ruling as written ("OFF: no W5 call, no closure record").
3. A renewal Task can still be set to other statuses (Cancelled, On Hold) by the generic writers and the External PATCH: #4428.
4. A bulk close's per-Task result carries the closure code, not IP's own code.
5. Completing any event through these paths now needs one app-only read of its stamps, so if that read fails, an ordinary event's completion is 503 too.
6. Dataverse itself still lets a person complete a renewal Task natively. Nothing then counts it as paid.
7. `IpRenewalDecisionWriter.cs:21-22` (IP's file, not edited) still says the outcome pin is empty.

### Results

See section 11.

## 11. Part 1 results (2026-12-22)

| Check | Result |
|---|---|
| `-warnaserror` builds (BFF, unit tests, ArchTests) | 0 errors; the only warnings are NU1903 (YamlDotNet, fixed on master) |
| Rules, Ip, Events, FieldMapping, UpdateRecord, RecordOwnership, DataverseUpdate tests (seam, auth, contract and data-mutation included) | 12,176 passed, 0 failed |
| ExternalAccess and Mcp tests | 8,636 passed, 0 failed, 5 skipped. Run before the switch check in `RecordRenewalPaidAsync` was added; nothing they cover changed after |
| `Spaarke.Rules.Tests` | 2,662 passed, 0 failed |
| ArchTests, the 12 classes that cover this area | 131 passed, 0 failed. The full suite is the coordinator's |
| `dotnet format whitespace` on the changed files | clean (one test file reformatted) |
| `dotnet list package --vulnerable --include-transitive` (BFF) | no vulnerable packages |
| Publish-size delta | the coordinator's; no package added |

`ProvisionProjectIdempotencyTests.ProvisionProject_WhenRecordingTheContainerTimesOut_FailsLoudlyAndLogsTheContainerId` passes alone (11 s) and in the ExternalAccess run. It fails only when the
machine is overloaded, as in the first wide run (stopped partway), where 23 other tests that start a host also failed on HTTP client timeouts. All of them passed in the rerun with fewer threads.

Seeded defects, one at a time; each file was restored and compared byte for byte before the next. The count is of failing tests.

| Seed | Failed |
|---|---|
| (a) `ResumeRenewalAsync` accepts any open record of the Task | 2: another person, another date |
| (b) The confirmation ignores the closure record | 8: every untrusted record, and the natively completed Task |
| (c) Unreadable facts count as not paid | 8 |
| (d) Abandoned is not refused | 4 |
| (e) `Period: null` in `RecordCompletionAsync` | 8 |
| (f) IP told before `CompleteClosureAsync` | 31 |
| (g) `RenewalTaskCloseGuard` never refuses | 19, on every path that asks it |
| (h) `RecordRenewalPaidAsync` does not read the switch itself (added for uac-r2's rule) | 2 |

The (h) run was cut off once during its build, before its restore step. The file was restored by hand, its hash matched the one from before the seed, and (h) was run again in full.

**Left to part 2:** the IP raise itself (`IpRenewalCompletion`), so "Task close, then IP raise" is shown here only from the Task's side: the grace Task's close stands in for the second recorder, and a row
already on the period's key stands in for the raise. "One set of N+1 Tasks" is shown as one Action and one evaluation, not as planned Tasks.

## 12. Changes after review (uac-r2 rulings of 2026-12-22)

### The close now

For a due or grace Task, switch on, after the caller's Write check and the origin, right and release checks:

1. IP's own renewal row of exactly this right and period is read, app-only, at the id the engine's write gave it. It counts only when W5's own trust check accepts it
   (`IpRenewalDecisionRules.TrustedPeriod`). IP's facts are no longer read.
2. The closure record is opened, or the Task's existing one is read. A record's key is the Task alone, so a Task has one record whatever it is closed as.
3. **The Task, its siblings and the record are written in one Dataverse transaction**, the record Completed with this close's closer, date and outcome.
4. W5's outcome entry, then the completion Action.

| Before the write, IP's row is | Completed | Another outcome |
|---|---|---|
| unreadable | 503 `renewal_state_unavailable` | the same; Abandoned keeps `renewal_decision_required` |
| absent | 409 `renewal_missing` | closes; IP is not told; the answer has `renewalRecordNeedsCorrection: true` |
| there, but not the engine's own row of this right and period, or its outcome is a value this version does not know | 409 `renewal_untrusted` | as absent |
| unpaid | closes, and IP is told | closes; IP is not told |
| paid | closes: no record, no W5 call; the Action is recorded once; the answer has `renewalAlreadyPaid: true` | 409 `renewal_already_paid` |

| The Task | Its record | A close |
|---|---|---|
| open | open | may replace the closer, date and outcome, in step 3; both people's ids are logged |
| open | Completed | 409 `closed_task_reopened`, unless IP shows the period paid |
| Completed | open | finished only by the same outcome, date and closer (409 `record_mismatch`) |
| Completed | none | 409 `closed_without_renewal_record` or `record_missing` (below), unless IP shows the period paid |

**The one transaction.** `EngineEventWriter.CloseAsync` takes the record's update (`RunRecorder.ClosureCompletion`) as an optional last request beside the row updates and sends all of them with
`IGenericEntityService.ExecuteTransactionAsync`. Every request carries the row version its caller read, so a record another close has replaced since fails the whole transaction: 409 `row_changed`, nothing
written. A close with no record keeps the bulk write it had. Completing the record is therefore part of the close, not a step after it; only a repeat that finds an open record completes one separately.

**Closed without a record.** Every close on this route stamps its own run id (`ClosureRunId.For(task, outcome)`) with the status, and its record is in the same write unless the switch was off or IP showed the
period paid. So that run id with no record means one of those two: `closed_without_renewal_record`. Any other Task without a record is `record_missing`. The run id only chooses between two refusals; nothing is
granted on it.

**Cancellation.** From the write on, the close uses a token of its own (`ClosureService.AfterWriteLimit`, 60 seconds), never the request's. A step the limit stops is answered as not done, and the same close
again finishes it. A bulk close checks the request only before each Task, and each Task runs on its own token.

**The completion guard follows the switch.** `RenewalTaskCloseGuard` takes `IOptions<IpRenewalsOptions>` from each caller. Off: no read, no refusal. A caller that has no options checks as if it were on.
`IpRenewalsOptions` is public now, because two public constructors take it.

**Guards.** `ClosureService.cs`, `ClosureService.Renewal.cs` and `EngineRenewalTaskConfirmation.cs` no longer name the engine right column; they ask `EngineEventColumns.IsTrustedRowAbout`. That helper and its
read set have a caller pin (`EngineRightStampGuardTests`, 2c); `NamingFiles` is unchanged. `RulesBackgroundFactCallerTests.NamedCallers` is empty again. `IpRenewalW5ColumnGuardTests` has one new entry:
`ClosureService.Renewal.cs` may name `sprk_outcome`, which it reads and never writes. Section 13 holds it to reading.

**Client.** Every new code has a sentence in `docketClosingService.ts`.

### Results

| Suite | Result |
|---|---|
| BFF: Rules (with the closure auth tests), IP, Events, field mapping, update paths, record ownership, task tools | 12,839 passed |
| BFF: external to-do scope, external access, MCP (before the shape check moved to `RunRecorder`) | 8,793 passed, 5 skipped, 1 timed out (`ProvisionProjectIdempotencyTests`), which passes alone |
| `Spaarke.Rules.Tests` | 2,662 passed |
| `Spaarke.ArchTests`, the area's classes | 362 passed on the final code; the wider set of 691 ran once before it, with 2 census failures fixed since |
| Jest, DocketClosing | all pass (see "The two keyboard tests" in section 13); with the old service file 17 fail |

One seeded defect each, in the closure, guard and 405b tests (625), every file restored byte for byte:

| Item | Seed | Tests that fail |
|---|---|---|
| 2 | the record is written in a second transaction | 9 |
| 3 | any row at the renewal id counts as paid | 4 |
| 4 | the guard ignores the switch | 12 |
| 5 | a Task closed while off is `record_missing` | 1 |
| 6 | a missing renewal row does not stop the close | 6 |
| 7 | the steps after the write, and a bulk item, use the request's token | 3 |

## 13. With task 409c merged, and the second set of rulings (2026-12-22)

### With 409c

- The order in `ClosureService.CloseCoreAsync`: the caller's Read and Write on the source Action, then the engine-origin check, then everything about the renewal. It holds for every outcome, on a first close and on a
  repeat (`SourceActionNotWritable_ComesBeforeEveryRenewalStep`).
- `RecordedTaskOutcome.ExpectedSourceAction` is the checked Action on a first close and on a repeat (`MovedAfterTheCheck_RecordsNoAction`). The close's one transaction carries the same expectation, so a Task that
  was moved to another Action is 409 `row_changed`, and its closure record keeps its content and its version (`MovedBeforeTheWrite_LeavesTheRecordUntouched`).
- The close's own 60-second token covers 409c's steps too, on a first close and on a repeat (`CancelledAfterTheWrite_IsFinished`, `RepeatCancelledAtIp_IsFinished`).

### The rulings

- **IP's row is missing or not trusted.** Completed: 409, one code for each case, both saying that the renewal record needs correcting before this can be recorded as paid; nothing is written. Another outcome
  closes: the answer (and a repeat's) has `renewalRecordNeedsCorrection: true`, the client says that the record needs correcting and the period is still open, and the log has the stable code. Such a close opens no
  closure record: where none exists, the log line and the answer are what records the row's state (ruled 2026-12-22). When it replaces an open one, that record gets `RunClosure.RenewalRowProblem`, the same code. A
  repeat whose read of the row fails is not refused; it only leaves the note out.
- **The period is paid.** Another outcome is told that the fee for this period is already recorded as paid, so this Task can only be closed as Completed.
- **Closed without a record.** The code and the sentence are true for both ways of getting there, and the way back they name works
  (`ClosedWithoutARecord_ReopenedAndClosedAgain`): a person with Write on the event sets the status to Open in the event side pane, which writes the status pair as that person
  (`src/solutions/EventDetailSidePane/src/App.tsx`, `services/eventService.ts`). The next close on this route is then a first close: it reads IP's row, opens a record, writes both, tells IP, and meets the
  period's Action under the same key.
- **The W5 column guard.** `ClosureService.Renewal.cs` may name `sprk_outcome` only inside a `ColumnSet` or a `GetAttributeValue`. A write in any form, the name kept in a variable, or a second column fails the build.

### A close that stops after its write

The Task and its record are written together. The limit running out, or the host stopping, leaves one of the states below. The same close again finishes each of them exactly once: one payment on the
first close's date, one record, one Action, one evaluation key (`StoppedAfterTheWrite_IsFinishedOnce`).

| State | What the next close does |
|---|---|
| the write landed, its answer did not arrive | goes on from the completed record |
| record Completed, IP not told | tells IP on the record's date, then records the Action |
| IP told, no Action | finds the period paid, does not tell IP again, records the Action |
| Action recorded, evaluation not asked for | finds its own claim and asks under the same key |

**By whom.** Anyone who may write the Task and may read and write its source Action, not only the first closer. The record keeps the first closer and date. Only an *open* record of a Task that is already Completed
needs the same person, outcome and date.

**Who sees them.** The person who closed gets a 503 or 422 that names the step. **Required of the daily check:** it shows every one of these states, from a Completed record whose period has no outcome to a paid
period with no Action or an Action whose evaluation was not asked for.

### The identity of the steps after the write

Every check as the person comes before the write: the route's Write on the Task, Read and Write on the source Action, and Write on each sibling. After the write, W5, the closure record, the claim, the Action and the
queue all run as the application; the person is only a value (`ClosedBy`). Nothing had to move (`NoCheckAsThePersonAfterTheWrite`).

### The two keyboard tests

The keyboard tests of `QuickCloseButton` and `BulkQuickClose` press Tab and expect the Close button to have focus. Both pass, as does the rest of the DocketClosing suite (2026-12-23: 4 suites, 167 tests).

### Results

| Check | Result |
|---|---|
| `-warnaserror` builds (BFF, unit tests, ArchTests) | 0 warnings, 0 errors |
| BFF: Rules (with the closure auth tests), IP, Events, field mapping, update and create paths, record ownership | 13,804 passed |
| BFF: external access and MCP | 8,637 passed, 5 skipped, 1 timed out (`ProvisionProjectIdempotencyTests`), which passes alone |
| `Spaarke.Rules.Tests` | 2,662 passed |
| `Spaarke.ArchTests`, the area's classes | 445 passed |
| Jest, DocketClosing | all pass |
| TypeScript, shared UI package | 10 errors, none in DocketClosing, the same list as with master's files |

| Seed | Tests that fail |
|---|---|
| the caller's check on the source Action comes after the origin check | 12 |
| the completion is not told which Action was checked | 2 |
| the write does not expect the checked Action | 1 |
| a repeat records the Action with the request's token | 1 |
| the close logic from before the rulings | 17 (client: 8) |
| a check as the person after the write | 2 |
| a repeat does not tell IP | 8 |
| the column guard does not hold the file to reading | 6 |

## 14. After the review of part 1 (2026-12-22)

### What the close does

- **Two people close the period's due and grace Tasks at the same moment.** When W5 refuses the outcome, the close reads IP's row again. A paid row counts as already paid: the close goes on, says so, and the period
  has one payment and one Action, whichever dates they gave. A row that cannot be read is 503 `renewal_not_recorded`, so the same close again finishes it. Any other row is 422 `renewal_refused`.
- **Someone else changed the Task or its record in between.** A record that turns out Completed makes the close read the Task again; a Task that is no longer open is 409 `row_changed`. `closed_task_reopened` is only for a
  Task that is open now.
- **The date IP gets is the record's.** When this call is not the one that completed the record, the record is read again and its date is used; a record that is not a Completed one of this close is 409
  `finish_changed` (see "Two answers of their own").
- **IP's row has ended without a payment** (abandoned, not payable or cancelled): closing the Task as Completed is 409 `rules.closure.renewal_ended`, before anything is written. Another outcome closes. On hold is still open.
- **A repeat reads the Completed record first.** The Task's own completion date can be edited or cleared by a person; it does not block the repeat, and IP and the Action get the record's date. A date in the request must be
  the record's.

### Rulings

- **The completion Action is keyed on the period in both switch states.** "Exactly as before" for the switch off is amended by this one point: a per-Task key would give the period a second Action once the switch is on
  (`AnotherOutcomesAction_KeepsThePerTaskKey` holds the key of the other outcomes).
- **The completion date is the person's.** With the switch on, a first close of a renewal due or grace Task as Completed without a date is 400 `rules.closure.completed_date_required`; nothing is written. The server does not
  use today, because the date becomes IP's paid date. A repeat needs no date: the record has it. While the switch is off no date reaches IP, so today is used as for every Task.
- **The state of IP's row on a close as another outcome** is in the log line and the answer. A closure record carries it only when the close replaces an open record.

### Records that were deleted (uac-r2, 2026-12-23)

- **The next period is planned also when the source Action was deleted.** The evaluation of a completion Action asks for a renewal period's key before it requires a source Action. The source Action only says where the
  completed Task is looked for, and a period key regards no Task. The trust comes from the engine's stamp and creator (K3), the Action's own right, the key itself (it binds the right, the type code and a period IP can
  hold) and the base date. Every other key still needs its source Action (`completion_action_untrusted`).
- **A claim whose holder is gone is a claim fault.** When a create answers that the claim is held and no row is found when the holder is read, the completion Action and the TaskMissed Action both answer
  `rules.exec.claim_fault` and are retried: the close as 503 `completion_not_enqueued`, a missed Task on the next sweep. Only a holder that is there is `AlreadyRecorded`.

### Two answers of their own (coordinator review, 2026-12-23)

| Code | Status | It says | What was written |
|---|---|---|---|
| `rules.closure.source_action_deleted` | 422 | This task no longer names the Action it came from (deleted or removed). It can't be closed any more; someone who may delete records can delete it | Nothing |
| `rules.closure.no_source_action` | 422 | The Task names no source Action, and its row does not bear out a deletion | Nothing |
| `rules.closure.stamp_mismatch` | 422 | The Task's rules marking does not match the Action it names, or the Task is not about the Action's right | Nothing |
| `rules.closure.source_action_not_writable` | 403 | The caller may not change the Action. The same answer for an Action id the caller's check does not find (#4436) | Nothing |
| `rules.closure.row_changed` | 409 | The Task, a task of its group or its closure record changed while the close ran | Nothing by this close |
| `rules.closure.completed_date_mismatch` | 409 | The Task is already closed, with another completion date; this attempt changed nothing | Nothing by this call |
| `rules.closure.close_unconfirmed` | 503 | It could not be confirmed that the Task was closed; try again, it is not closed twice | The write ended without an answer, so the Task may be closed |
| `rules.closure.finish_changed` | 409 | The Task may be closed; its next steps are not confirmed; close it again with the same outcome | The Task may have been closed by an earlier call or another person; this call recorded nothing |

**A deleted source Action.** The close needs the Action for the caller's access check, so it refuses before anything is written, for a Task of any rule. Two places decide it, both in `ClosureService.CloseCoreAsync` and both
after the caller's check on the Task:

- *The Task's row names no source Action.* Deleting an Action empties the lookup (RemoveLink), so this is what a deletion leaves. `EngineTaskOrigin.LostItsAction` asks the rest of the row: the engine's stamps, a rule
  version, a member key and an intent key, created by this application for nobody. The intent key is a hash over the Action's id and cannot be checked without it, but it can disprove a deletion: a Task still filed
  (`sprk_regardingevent`) under the very Action its key binds has an Action that exists, and keeps `no_source_action`. No other row is read, so nothing is told about one.
- *The row names an Action that no longer exists.* Only when the caller's check has passed and the origin check then does not find the row (`EngineTaskOrigin.Reasons.ActionMissing`), so it was deleted in between. An id the
  caller's check does not find stays the 403: the answer must not say whether a row the caller cannot read exists.

A read that faults is 503 `rules.closure.unavailable`, never a deletion. A confirm keeps its codes.

**The text says what works (uac-r2, 2026-12-23).** The other completion paths refuse a renewal Task with `rules.close.use_closure_route` and name the docket task list. For a Task that names no source Action the list refuses it too, so
`RenewalTaskCloseGuard` reads that lookup with the stamps and words the same code differently: the Task can't be closed any more, and someone who may delete records can delete it. The complete route, the generic update writers and the
external PATCH show it. The MCP tool gives the same words (`CompleteTaskTool`).

**A close that ends after its write.** Only a repeat reaches `finish_changed` (`FinishRenewalAsync`): it has read the Task as closed with its record open, and the record has changed since. The same close again reads what is stored
then and either finishes it or says which other close stands (`already_closed`, `completed_date_mismatch`).

**A write that ends without an answer (uac-r2, 2026-12-23)** is 503 `rules.closure.close_unconfirmed` and never says that the Task was not closed. The same close again closes a Task that is still open, finishes one that was closed,
and records the completion Action once either way (`AWriteWithNoAnswer_IsUnconfirmed_AndTheRepeatFinishesOnce`).

### The client

`BulkQuickClose` says one of five things about each Task: Closed; Closed, not finished; Already closed (`completed_date_mismatch`, `already_closed`: no retry); Not confirmed (`close_unconfirmed`, `finish_changed`: the Task may be closed); Not closed. Each has its own count. Retry
sends the Tasks that a retry can finish (`renewal_not_recorded`, `completion_not_enqueued`, `finish_changed`, `close_unconfirmed`), with the outcome and the date they were sent with. The renewal Tasks that need a date get one date field and are sent again with that date. `QuickCloseButton` shows its date field on the same answer.

### Required before the switch is turned on: Spaarke's own clients

These clients set an event to Completed with the person's own Dataverse update and then report success. Each must send a renewal due or grace Task to the close route (or leave it to the docket task list and say so)
before the switch is turned on.

| Client | Where |
|---|---|
| The event ribbon's bulk complete commands | `src/solutions/EventCommands/sprk_event_ribbon_commands.js:1052,1110`, and the same file in `src/dataverse/solutions/SpaarkeMaster/WebResources/` |
| The Events page's bulk commands | `src/solutions/EventsPage/src/registerEventHandlers.ts:96,188,197` |
| The event side pane | `src/solutions/EventDetailSidePane/src/services/eventService.ts:194,374` |

**The slice:** one client task, "renewal Tasks close on the close route", placed before the switch-on row. The plan has no such task yet; the coordinator adds it. The daily check stays the net for a completion made in
Dataverse itself.

### Guards and test doubles

- `RenewalTaskCloseGuardCensusTests` (ArchTests): every method that sets an event's status through `UpdateEventStatusAsync` or `EventStateColumns`, or writes columns through `UpdateRecordFieldsAsync` or
  `UpdateExistingRecordFieldsAsync`, asks `RenewalTaskCloseGuard` before the write or is listed with its reason.
- The test doubles of the close, of IP's row, of the closure record and of the guard's stamp read answer only the columns that were asked for (`ColumnProjection`), as Dataverse does. A column missing from a read set now
  fails a test.
- `PATCH /api/v1/child-records/{table}/{id}` does not take `sprk_event`; events reach that core through the filing route (which takes no status) and the decision executors. The test of the switch goes through the
  executors' own call.

## 15. Part 2 as built (2026-12-22)

### The intake

`IpRenewalCompletionIntake.RaiseAsync` (`Services/Rules/Execution/Outcomes/Ip/`) takes `IpRenewalCompletion` (IP fact contract section 2.4). The payload is a claim: `OutcomeCode`, `BaseDate`, `ActorKind`,
`DecisionRecordId` and `OccurredAt` decide nothing. The checks run in this order, all before the first write, each with its own code (`IpRenewalCompletionCodes`):

| Check | Code when it fails (`rules.ip_completion.`) |
|---|---|
| the switch | `switched_off` (Unavailable) |
| ids present, period 1 to 200, a defined outcome kind | `invalid_request` |
| contract major version 1 | `contract_unsupported` |
| no design item | `design_item_unsupported` |
| the renewal id is IP's own id of (right, period) | `renewal_mismatch` |
| IP's own row of the period can be read, exists, and is this application's own row of this right and period | `renewal_unavailable` (Unavailable); `renewal_missing`; `renewal_untrusted` (also when its outcome is a value this version does not know) |
| that row holds an outcome other than On hold | `period_not_recorded` |
| Completed: the outcome is Paid or Paid by another channel | `period_not_paid` |
| LapseInstructed and Lapsed: the outcome is Abandoned | `period_paid` when it is paid; `period_not_abandoned` for any other |
| the row holds the date of its outcome (see "The date") | `paid_date_missing`; `due_date_missing`; `decision_date_missing` |
| Lapsed: the right is Closed | `right_not_closed`; `right_unavailable` (Unavailable) |
| the period's verified RaiseRenewal claim row (the latest of several) | `no_period_claim` |
| the right of the Action the claim was raised under is confirmed, and is the raise's right (uac-r2, 2026-12-23) | `claim_right_unconfirmed` (Unavailable); `claim_right_mismatch` |
| the claim's release names the completion Action | `rules.renewal_period.action_unresolved`; `release_unavailable` (Unavailable) |

The right of the claim's Action is asked as the close asks it (`CompletionActionEnqueuer.ConfirmedRightOfAsync`): an engine Action's own engine right, or the right a person's Action was evaluated under. A read that faults is `unavailable`.

Then the period's Tasks close, then the Action is recorded and its evaluation enqueued through `CompletionActionEnqueuer.RecordPeriodAsync`, under the same key as a Task close.

The refusals that end a raise for good while IP holds the period's outcome are logged at Error level, with the right, the period, ids and the code only (uac-r2, 2026-12-23): `period_not_recorded`, `no_period_claim`, `renewal_missing`,
`renewal_untrusted`, `paid_date_missing`, `due_date_missing`, `decision_date_missing`, `claim_right_mismatch` and `rules.renewal_period.action_unresolved`. Every other refusal is a Warning. Two of them have a known cause:

- `period_not_recorded`: IP raises after its own write, so this answer means the order was wrong.
- `no_period_claim`: a person who holds the Delete permission may delete a Task (owner decision, 2026-12-23), and then the period's claim row, or the Action it was raised under, can be gone while IP holds the completion.
  The answer stays a refusal; the daily check and a person find the period by the logged right and period.

**The date (fact contract section 2.4; uac-r2, 2026-12-22).** The completion Action takes its date from the period's trusted row, never from the clock and never from the raise, so a late raise does not move it:

| Outcome | Date |
|---|---|
| Paid | `sprk_paidon` |
| Paid by another channel | `sprk_duedate`, the rolled date W3 writes from `intent.DueDate`; `RaiseRenewalHandler` records the same date, so both routes agree in either order |
| Abandoned (LapseInstructed and Lapsed), `sprk_officetimezone` of the row is a valid zone | the calendar date of the moment `sprk_decidedon` at the office |
| Abandoned, the row holds no zone | the UTC calendar date of `sprk_decidedon`; one Warning per recorded raise, `office_zone_missing`, ids only |
| Abandoned, the row holds a zone id that is not valid | the same UTC date; one Error per recorded raise, `office_zone_invalid`, ids only (only the engine writes that column) |

The zone on the row is the answer of `PlanExecutor.OfficeZoneOf` for the period, the same as its `/due` Task's stamp; W3 stores it. It works for a period with no Task. The release and the rule alone do not decide it: that resolver uses
the calendars the period's dates rolled on, or those of the whole plan, and the claim row carries neither. Without the paid, due or decision date the raise is refused and nothing is written.

**Why UTC without a zone (uac-r2, 2026-12-22).** Many renewal rules name no calendar, and W3 then stores no zone on their periods, for good; their lapses must still be recorded. The UTC date is right for them: it is stored once and never
moves. It can differ from the office date by one day in either direction: one day later for an evening decision at an office west of UTC, one day earlier for a morning decision at an office east of UTC. No rule in our content starts from a lapse. Task 405v refuses a release where such a rule could be started by a renewal rule without a
calendar, and holds the dates of such an Action for confirmation. The two zone codes are log codes, listed apart (`IpRenewalCompletionCodes.LogOnly`): the raise is a success and carries no code.

IP writes the date of the outcome on every row it raises for. After Abandon, Pay, Abandon the row holds the later decision date; an Action already recorded keeps its first date (the same raise resumes it, the other kind answers AlreadyRecorded).
Without this application's own id the reader answers Unreadable before any read: the raise is Unavailable, and is made again. A close in that state is refused before that, by the check of the Task's origin.

**One period, one row (coordinator review, 2026-12-22).** A later period can be paid while this one was abandoned, so the right's `lastPaidPeriod` and `lastRecordedPeriod` do not say how a period ended. The intake
reads the period's row through `IpRenewalRowReader`, the read `ClosureService.Renewal.cs` had as a private method and now shares: same id, same trust rule (`TrustedPeriod`). The close uses the outcome only. Abandoned
is the one outcome IP records for a period that is not to be paid (fact contract section 2.4; the lapse sweep takes only such rows). The facts document is no longer read, so there is no background fact read; for Lapsed
alone, the right's lifecycle comes from `EvaluateActionJobHandler.SubjectStateOfAsync`, which reads that one column.

### The close by Action (R4)

`EngineEventWriter.CloseByActionAsync` closes one renewal Task (`period:{n}/instruction|due|grace`) as Completed or Abandoned, on the row version the intake read, with the application as the system closer. Completed and
LapseInstructed close the raised period's Tasks; Lapsed closes every open period Task of the right. A row that is not trusted, not bound by its intent key or held for confirmation is left as it is and counted in the
log (`row_untrusted`, `row_unbound`, `row_pending`). A Task that changed meanwhile answers `task_changed` (Unavailable) before anything is recorded, and the same raise finishes it.

### Paid by another channel (R3.3)

Ruling R3.3 as amended (uac-r2, 2026-12-23): when W3 has applied a period with `PaidOtherChannel` (written, updated or already written) **and IP's row of the period says paid by another channel**, `RaiseRenewalHandler.ApplyAsync` records the
period's Completed Action in the same step, with no raise from IP. W3 sets the outcome only when it creates the row, so the plan alone does not decide it: a period written open and planned again as paid by another channel stays open at
IP, nothing is recorded for it, and its own payment completes it. W3's answer stands then, unchanged, and the period stays an ordinary open one: a person's close or IP's raise completes it. The handler reads the row through `IpRenewalRowReader`, uses the outcome only and never changes the row.

| IP's row, read after W3 applied | Answer |
|---|---|
| paid by another channel | the Completed Action is recorded |
| any other outcome, or none | W3's answer; nothing recorded; `rules.renewal.not_paid_elsewhere` is logged |
| missing; not this application's own row of the right and period, or its outcome is a value this version does not know | W3's answer; nothing recorded; `rules.renewal.row_missing` or `rules.renewal.row_untrusted` is logged |
| cannot be read | retried, `rules.renewal.row_unavailable` |

The recorder is the intent's id, so a redelivery resumes its own claim. A fault is retried; on the final delivery, a queue fault included, the effect is still owed (`OutcomeApplyResult.StillOwed`): the rest of the plan runs, the intent's claim is released, the run
fails with the code, and its re-drive records the Action once.

**Which refusals are final (uac-r2, 2026-12-23).** One place decides it for every caller: `CompletionActionEnqueuer.ClaimAndEnqueueAsync`. A record's own refusal (`CompletionCodes`) and a claim holder that is not verified are Refused. A
create the server refused (a record number collision, an owner that is not resolved) is Unavailable with the create's code, so the handler and the intake retry it. The close takes that answer; it differs in one point, as before: a holder
that is not verified keeps its 503, because an administrator can correct that row while the Task stays closed. The chain is bounded by `IpRenewalRowId.MaxPeriod`, 200 (`PaidByAnotherChannel_TheChainIsBounded`).

### Choices the brief left open

- `RecordPeriodAsync` and `CloseByActionAsync` do not read the switch. Their only callers do, and ArchTests pin those callers.
- Lapsed closes the right's period Tasks whatever rule made them.
- A period whose Tasks were created while the switch was off has no claim row, so a raise for it answers `no_period_claim`.
- A held item of a completed period stays held and is counted; a person confirms or rejects it.
- Periods paid at once each take the date of their own row. IP keeps one row for a block of periods, at its first period, and raises once per row; a covered period's own row has no outcome, so a raise naming it
  answers `period_not_recorded`.
- The log property `TaskId` of the `[RULES-COMPLETION]` lines is now `Subject`, because a period has no Task. The text of a Task's line is unchanged.

### Guards

| Guard | Holds |
|---|---|
| `IpRenewalCompletionIntakeCallerGuardTests` | only `RulesEngineIpGateway` may call the intake; no interface, no subclass |
| `EngineEventWriterCallerGuardTests` | only the intake calls `CloseByActionAsync` |
| `EvaluateActionProducerGuardTests` | only the intake and `RaiseRenewalHandler` call `RecordPeriodAsync` |
| `EngineRightStampGuardTests` | the intake may name the engine right; the two classes above are the only origins of a period completion's right |
| `RulesBackgroundFactCallerTests` | no named caller: neither the intake nor the close reads the facts document |
| `IpRenewalW5ColumnGuardTests` | `IpRenewalRowReader.cs` may name `sprk_outcome`, `sprk_paidon` and `sprk_decidedon`, to read them; `ClosureService.Renewal.cs` names no W5 column any more. Only the close, the intake and `RaiseRenewalHandler` call the reader, and only the intake takes a date or the office zone from it |
| `IpRenewalOfficeZoneColumnGuardTests` | the reader may name the row's office zone, to read it; a write of it in that file fails (control) |
| `RecordOwnerAssignmentCensusTests` | the intake is listed as a person-less writer |

### Component justification (CLAUDE.md section 11)

Two new classes: `IpRenewalCompletionIntake`, scoped, no interface, and `IpRenewalRowReader`, static, the close's read moved out so that it is written once. No endpoint, no package. The three answers are in the
remarks of each. The other new members extend existing classes.

### What the merge with 405c must do

- `OutcomeApplyResult.StillOwed` and the executor's handling of it are on this branch too, with 405c's names and wording, because `RaiseRenewalHandler.RecordPaidElsewhereAsync` answers it on the final delivery. The merge keeps one copy.
- `RaiseRenewalHandler` takes the Dataverse service as its first argument, for the read of IP's row.

### When IP's rename is on the branch

- Done with the move onto the corrected part 1 (2026-12-23): the row id and the last period are `IpRenewalRowId` in `Spaarke.Dataverse.Ip`, in the intake, `IpRenewalRowReader`, `ClosureService.Renewal.cs`,
  `CompletionActionEnqueuer`, `RaiseRenewalHandler` and their tests.

### With the corrected part 1 (2026-12-23)

- An outcome on IP's row that is neither a payment nor open is an ended period. The close reads it as such through the shared reader (`StateOf`). For a raise, Abandoned bears out a lapse; any other ended outcome is refused for every kind.
- A completion claim that is held and whose holder is gone is `rules.exec.claim_fault`. The intake answers Unavailable and the same raise again records the Action; `RaiseRenewalHandler` retries, and on the final delivery it is still owed.
- The intake files the completion Action under the claim row's source Action, and the claim's intent key binds that Action. So a claim whose source Action was deleted is not verified, and the raise answers `no_period_claim`.
- The Notify seam tests (`tests/integration/seam/Rules/`) build the whole handler registry, so they supply the enqueuer that `RaiseRenewalHandler` takes.

### Results

| Check | Result |
|---|---|
| `-warnaserror` builds (BFF, unit tests, ArchTests) | 0 warnings, 0 errors |
| BFF unit project: Rules, IP, Events and closure tests, auth and seam included (2026-12-23, on the corrected part 1) | 8,049 passed |
| `Spaarke.Rules.Tests` | 2,662 passed |
| `Spaarke.ArchTests`, the classes about engine rows, rules and IP (2026-12-23) | 663 passed |
| BFF unit project after the changes of 2026-12-23: Rules, renewal, closure, event routes, external events, field-mapping push, task tools | 6,169 passed, 1 skipped |
| Jest, DocketClosing (2026-12-23) | 167 passed |
| Packages | none added; `dotnet list package --vulnerable --include-transitive` finds none |

The paid-by-another-channel tests were seen failing before the code existed (6 failed), the tests of the period's own row before the intake read it (19 failed), and the tests of the date and the log level before they were built (30 failed), and those of a lapse without a valid zone before that rule (8 failed). The rest is proven by these seeds, each restored:

| Seed: the change made | Test methods that fail |
|---|---|
| the intake's switch read removed | 2 |
| the "outcome is open" check removed | 2 |
| Completed: the "paid" check removed | 3 |
| a lapse: the "paid" check removed | 2 |
| a lapse: the "abandoned" check removed | 1 |
| Lapsed: the "right is Closed" check removed | 2 |
| the right read for every kind | 23 cases |
| a fault of the right read turned into a refusal | 1 |
| a fault of the row read turned into a refusal | 1 |
| the reader: the trust check removed | 4 |
| the reader: the next period's row read | 61 cases |
| the reader: a fault answered as "no row" | 4 |
| the reader: the caller's cancellation kept | 1 |
| the UTC date taken for every lapse | 2 |
| a lapse without a zone refused | 3 |
| the current date taken without a zone | 2 |
| the zone id check removed | 1 |
| an invalid zone id answered as none | 1 |
| no zone answered as an invalid one | 1 |
| an invalid zone id logged as a warning | 1 |
| a missing zone logged as an error | 1 |
| the zone logged for a paid period | 1 |
| the zone logged for an unanswered raise | 1 |
| the zone not logged for an Action already recorded | 1 |
| the reader's file writes the zone column | 1 ArchTest |
| the current date taken without a decision date | 1 |
| the due date taken without a paid date | 1 |
| the paid date taken for paid by another channel | 4 |
| the decision date taken for a paid period | 17 |
| the kind of the decision time ignored | 1 |
| the check for the application's own id removed | 1 |
| the original due date read | 3 |
| the error level removed | 2 |
| the error level of `no_period_claim` removed | 2 |
| the close: an ended period read as unpaid | 1 |
| a completion claim whose holder is gone read as already recorded | 3 |
| the error level for every refusal | 38 cases |
| the renewal id check removed | 1 |
| the trust check of the claim's right removed | 2 |
| the binding of the claim's intent key removed | 1 |
| the earliest claim taken | 1 |
| every period closed | 3 |
| an untrusted Task closed too | 1 |
| a changed Task passed over | 1 |
| the writer: the creator check removed | 1 |
| the writer: the version comparison removed | 1 |
| the writer: the member key binding removed | 1 |
| the writer: the close recorded as a person's | 2 |
| the period in the Action's key shifted by one | 3 |
| one probe class in the BFF that uses each pinned member | 8 ArchTests, one per pin |

For the changes of 2026-12-23 (IP's row decides a period paid by another channel, retried creates, the right of the claim's Action, the texts), each seed restored and compared by hash:

| Seed: the change made | Test cases that fail |
|---|---|
| the handler: the plan alone decides | 17 |
| the handler: any outcome of the row counts | 9 |
| the handler: another outcome refused instead of W3's answer | 12 |
| the handler: an unreadable row not retried | 5 |
| the handler: a missing row retried; an untrusted row under the missing code | 1; 2 |
| the handler: the final delivery refused; a queue fault there thrown | 7; 1 |
| the enqueuer: a refused create is final; an unverified holder is retried | 11; 3 |
| the executor: an owed run ends Executed; the owed claim is kept | 5; 4 |
| the intake: the right mismatch ignored; an unconfirmed right ignored | 2; 2 |
| the intake: the reading stops after page one | 2 |
| the intake: the new error levels removed | 15 |
| the intake: a refused Task close not counted; a deleted Task stops the raise | 1; 1 |
| the writer: an abandoned Task closed on another day | 2 |
| the close guard: the docket list for a deleted Action too; every renewal Task said to be stuck | 6; 3 |
| the close: a write fault gets the general answer; an unverified holder is final | 3; 1 |
| the close: the earlier texts | 1; 1 |
| the client: both files as before | 10 Jest tests |

One seed changed nothing: with the reader's own comparison of the right removed, `TrustedPeriod` still answers for it, because the row's id is computed from its right. The comparison stays, as the close had it.
