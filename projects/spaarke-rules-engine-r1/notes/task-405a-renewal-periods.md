# Task 405a: renewal periods to IP's W3 writer, and the Q-IP-4043 Closed skip

Branch `work/spaarke-rules-engine-r1-t405`, based on `work/spaarke-ip-module-r1` 832a536902. The POML is `tasks/405a-renewal-periods-to-ip.poml`, updated at a9a0aed59c with the coordinator's decisions 1–7 of 2026-12-21.

## What changed

| Area | Change |
|---|---|
| `Services/Rules/Execution/Outcomes/Ip/RaiseRenewalHandler.cs` (new) | An `IOutcomeHandler` for `IntentKind.RaiseRenewal`. It calls `IpRenewalPeriod.FromIntent(intent, request.RightId, request.ReleaseId, request.RunId)` and then `IpRenewalPeriodWriter.WriteAsync`. Every `IpRenewalWriteOutcome` is mapped explicitly, with no default branch. `CompensateAsync` does nothing, because IP owns undo. `OfficeZoneOf` is internal and is not passed yet. The claim name is `Renewal: period N[-M] (RuleKey)`. |
| `Infrastructure/DI/RulesModule.IpIntegration.cs` | `TryAddEnumerable(Scoped<IOutcomeHandler, RaiseRenewalHandler>)`, scoped like W3. This is the only registration. |
| `Services/Rules/Evaluation/EvaluateActionJobHandler.SubjectState.cs` (new) and `EvaluateActionJobHandler.cs` | The Q-IP-4043 Closed skip, at step 2a0 of `RunAsync`, with event ids 50518 and 50519. |
| `Services/Rules/Evaluation/RunDiagnostics.cs` | Adds the `SubjectInactive` run-level kind, at Info. |
| `Services/Rules/Evaluation/RunRecorder.cs` | `ExecutionBegan` excludes `Skipped`, the same as `NothingToExecute`. |
| `src/server/shared/Spaarke.Rules/Plans/PlanIntent.cs` | Comments only. The `RaiseRenewalIntent` summary no longer says "no W3 yet", and `ThroughPeriodNumber` now says W3 carries it (Q-109-4). |
| `tests/Spaarke.ArchTests/IpRenewalPeriodWriterCallerGuardTests.cs` | Both allow-lists are exactly `RaiseRenewalHandler.ApplyAsync(OutcomeContext, OutcomeApplyMode, CancellationToken)`. It adds a single-full-signature test and a must-fire lookalike control: an `ApplyAsync` on another type, checked against the real lists. |
| Tests | See "Tests" below. This includes three existing test files that build the rules module or count right reads. |

## How each decision was carried out

1. **The Closed skip (Q-IP-4043).**
   - **What the job reads.** It reads `sprk_ipright.sprk_lifecycle` app-only, through the job's `IGenericEntityService`, which runs as the BFF managed identity. The read is one column and happens at step 2a0. That is after the resume branch and the `rules.action.incomplete` check, and before the base-date check (2a), the facts, the release and evaluation.
   - **Closed (659490003).** The run is Completed with `Execution = Skipped / rules.subject.inactive` and the diagnostic `SubjectInactive` (Info). Nothing is planned or stored, and the executor is never called, so no W3 call happens.
   - **Other values.** Planned, Pending, In force and a null lifecycle evaluate as before. A missing row (NotFound) also evaluates as before; the facts read then decides.
   - **A faulted read** gives a retryable `rules.subject.unavailable`, and the final delivery writes the run as Failed.
   - **A resumed run (review F1).** A redelivery of a run whose earlier delivery began executing is also a rule job running, so `ResumeStoredPlanAsync` reads the lifecycle first. On Closed it completes the run without executing the stored plan again. It keeps the stored Execution, so `MayOverwriteBegunRun` still holds, and adds `SubjectInactive` to the stored diagnostics, keeping room for it under the 100 cap. A faulted read is retried, and the stored Execution is kept.
   - **statecode is never read.** A test shows that a right with Closed lifecycle and statecode Active is skipped, and that In force with statecode Inactive is evaluated.
2. **Scope "off".** The engine does not read `sprk_renewalscope`. W3 on this branch has no scope refusal yet; `ip_renewal.scope_off` exists only in W5's rules. The handler passes any W3 `Refused` code through unchanged, so scope off maps to Refused with IP's code once IP adds it to W3. A test proves the pass-through with IP's real refusals: `design_item_unsupported`, and `right_unavailable` for an inactive right.
3. **Monitor-only is not in this slice.** The instruction Task is a separate `CreateTask` intent (`period:N/instruction`) that the planner emits. Dropping it needs a scope fact (contract 1.5.0), which is task 405c. That must land before the IP module merges to master.
4. **Outcomes.**

   | Outcome | Result |
   |---|---|
   | Written, Updated, AlreadyWritten | Done |
   | Refused | `Refused(IP's code)` |
   | Unavailable | Throws `RaiseRenewalUnavailableException(code)`, so the executor treats it as a handler fault: it compensates, releases the claim, and the run is retried |
   | NotDecided | `Refused(rules.renewal.unexpected_outcome)` |

   The switch is exhaustive. `#pragma warning disable CS8524` covers only an unnamed enum value, so CS8509 still fires under `-warnaserror` if IP adds a named member.
5. **Office zone.** `PlanExecutor.OfficeZoneOf` now takes any `PlanIntent` (review F2); its `CreateTaskIntent` callers are unchanged. `RaiseRenewalHandler.OfficeZoneOf` is a one-line call to it, and the copy is gone. It resolves the zone from the period's trace, the same way as for the period's /due Task: the release calendar the due date rolled on, otherwise the plan's one zone. With no trusted calendar it gives no zone and a code; it never falls back to UTC. A test asserts it equals the executor's answer for the same trace.
   - **Passed to W3 (IP 064h merged).** `ApplyAsync` calls `FromIntent(..., officeZoneId: OfficeZoneOf(request, intent).ZoneId)`, the one source of the zone (never the payload). No zone reaches W3 as null and W3 still writes the period.
6. **Pins.** Both allow-lists are exactly the handler's `ApplyAsync` signature.
   - The existing must-fire controls still fire: the foreign direct call, awaited call, method group, lambda and build.
   - The must-not-fire controls still pass: the name only, and the real assembly.
   - New controls: a lookalike `ApplyAsync` or `CompensateAsync` on another type is reported against the real lists. A third test requires one full signature with no wildcard and not the interactive commit, and requires that the listed type exists.
   - The real-assembly scan (`callers: module`) also fails if the listed handler stops calling W3.
7. **ThroughPeriodNumber.** There is no gap. `FromIntent` carries it, and W3 stores `periodscovered = through − period + 1`. The executor test asserts `sprk_periodscovered = 2` for periods 4–5. The PlanIntent.cs comments are fixed.

## uac-r2 re-review (97fa697072): changes in this head

- **Pass 2 F1, a refused period refuses its own Tasks.** `PlanExecutor.ExecuteAsync`'s loop records each RaiseRenewal intent that ends Refused, keyed by its rule and member key. A later intent of the same rule whose member key starts with `{period}/` (the period's /instruction, /due and /grace Tasks) is refused with the same code and never claimed or created. It covers any final W3 refusal (owner_unresolved, right_unavailable, after_abandon, and IP 064h's scope_off and right_closed), a refusal of the claim, and F2's final-delivery refusal. It adds no new type.
- **Pass 2 F2, a persistent Unavailable.** On the final delivery, `RaiseRenewalHandler.ResultOf` maps Unavailable to `Refused(IP's code)`, as the Notify handlers do. The run records IP's code, F1 refuses the period's Tasks, and the rest of the plan runs. Earlier deliveries still throw and retry.
- **Pass 2 F3, standing_pending.** IP's own W5 stand-in (`StandingRecords`) is used with a W5 update that faults once. Delivery 1 fails with the claim released and the W3 row present. Delivery 2 is Applied, with one row, the standing decision finished, one standing record and one claim.
- **Pass 1 F4, the hop before W3 is pinned.** `RulesOutcomeHandlerCallerGuardTests` (ArchTests, new, owned by 405a) pins all of the following in the BFF, by full signature:
  - `IOutcomeHandler.ApplyAsync` is called only by `PlanExecutor.ApplyAsync`.
  - `RaiseRenewalHandler.ApplyAsync` is called directly by no method, and `RaiseRenewalHandler` is constructed by no method (DI activates it).
  - `OutcomeContext` is constructed, cloned and its setters called only by `PlanExecutor.RunIntentAsync`, which may set only `ClaimEventId`.

  Must-fire controls: a forged intent through the interface (`with { Intent = ... }`), through the concrete class resolved from DI, and through a constructed handler. A sibling-method control fails if the shared matcher is ever widened to a whole class. Must-not-fire: the executor in the real assembly.
- **Pass 1, claim holders are verified like run rows.** `EngineEventCreator.FindClaimAsync` reads the origin and the creator columns. It marks a holder verified only when the origin is Engine and `RunRecorder.IntegrityOf` against the app identity is Intact (the existing K3 helper, reused). `PlanExecutor` refuses an unverified holder with `rules.exec.claim_holder_unverified`, logs it at Warning with ids and code only under event id 50530, and never treats it as applied.
  - 50530 opens the rules execution range, 50530–50539, because the evaluation range is full.
  - `EngineClaimHolder.Verified` is a `required` init member with no default (fail closed), so the compiler makes every construction state it. `FindClaimAsync` is the one production constructor and sets it from the check.
  - **Superseded by the creator-only ruling below** (uac-r2 re-check of a223f8f2e4): Verified now reads the creator only.
  - The other callers of `FindClaimAsync` (`CreateAsync`, `ReleaseClaimAsync`, `CompletionActionEnqueuer`) are unchanged; this check is on the executor's claim-held path only.

### Re-review checks

Seeded checks (each file restored byte-identical, checked with `cmp`):
- **F1:** the cascade's record of a refused period was disabled. 5 of the 32 handler tests failed: both F1 must-fire codes, the real-W3 refusal, F2's final delivery, and the unverified-holder test's Task.
- **Claim holder:** `FindClaimAsync` was forced to verified and the executor's check disabled. 7 tests failed: every must-fire holder shape and the executor's must-fire test.
- **F4:** a forged hand-off (`handler.ApplyAsync(genuine with { Intent = forged }, ...)`) was added in the BFF. The real-assembly guard reported the `callvirt`, the `<Clone>$` and the `set_Intent`.

| Run | Result |
|---|---|
| BFF and unit-test builds, `-warnaserror` | 0 warnings, 0 errors |
| Filtered unit tests (`Services.Rules\|Services.Ip`) | 2416 passed, 0 failed |
| Rules seam and auth (NotifyOutcome, NoticeGroup, FactResolver, InteractiveAuth, TimelineAuth) | 115 passed, 0 failed |
| ArchTests | 3907 passed, 0 failed (8 new in `RulesOutcomeHandlerCallerGuardTests`) |
| `dotnet format whitespace` on the changed files | clean |

## uac-r2 re-check of a223f8f2e4 (CHANGES): changes in this head

- **Ruling on modifiedby: the creator only.** People legitimately edit engine Tasks (a moved due date). `EngineEventCreator.HolderOf(row, app)` (pure; `FindClaimAsync` is its production caller) sets:
  - `Verified` = origin Engine and `RunRecorder.CreatedByApp` (createdby = the app, createdonbehalfby empty). modifiedby is not read.
  - `Resumable` (a new `required` member, fail closed) = Verified and `RunRecorder.IntegrityOf` Intact (nobody else modified it).
  - `RunRecorder.IntegrityOf` is unchanged, so run rows keep the full check. `CreatedByApp` sits beside it.
  - A verified holder that is not resumable is AlreadyApplied: never resumed, its id never reused for a write, its content never read as input.
- **Every ClaimHeld / FindClaimAsync consumer, and how it now handles Verified and Resumable:**

  | Consumer | Unverified holder | Verified, not resumable (a person changed it) |
  |---|---|---|
  | `PlanExecutor.RunIntentAsync` | Refused `rules.exec.claim_holder_unverified`, Warning (50530), ids and code only | This run's holder: AlreadyApplied, never applied again. Another run's: AlreadyApplied, as before |
  | `CompletionActionEnqueuer.RecordAsync` (completion Action) | Refused with the code, Warning (50530); its id is never reused and nothing is enqueued (item 1, was AlreadyRecorded or a reused id) | AlreadyRecorded, never enqueued again |
  | `CompletionActionEnqueuer.RecordMissAsync` (TaskMissed) | Treated as a squatter, as E-1 already handles one (coded `claim_untrusted`, counted, the miss's own Action found by its run or recorded beside). Refusing would let a person's row at the key suppress the miss, which E-1 forbids | After the identity check (run, source Action, type): AlreadyRecorded, never enqueued again, and its right is not used. A re-keyed row of another kind fails the identity check and is a squatter |
  | `HeldFieldChange.RaiseAsync` | Now calls `FindClaimAsync` on ClaimHeld (item 2: it used the create result's id). Refused with the code, Warning (50530); the id is never reported | AlreadyRaised with the holder's id (reported only; the acceptance re-reads and verifies the held change itself) |
  | `RecalculationService.ClaimAsync` | Now calls `FindClaimAsync` on ClaimHeld. Refused with the code, Warning (50530), no id | ClaimHeld, as before. The matched Task itself holds the key when the version did not change, and a person may have moved its due date |
  | `EngineEventCreator.CreateAsync` | Exempt: the producer passes the holder's id on and decides nothing | Same |
  | `EngineEventCreator.ReleaseClaimAsync` | Exempt: it deletes only the row this delivery's own Created answer returned, of this run | Same |

- **Item 2, the shape.** The consumers call `FindClaimAsync` (the review's second option) rather than a new member on `EngineEventCreateResult`. That keeps the create result, its 33 construction sites and the creator's contract unchanged, and every consumer reads one verdict from one place.
- **Guard for reads: `EngineClaimHolderVerifiedGuardTests` (ArchTests, IL).** Every BFF method that calls the creator's `CreateAsync` or `FindClaimAsync` must read `EngineClaimHolder.Verified` in the same method (async state machines count as their method). The two exemptions above are listed by full signature, and each must still exist and still reach a holder.
  - Must fire: probes that take a FindClaimAsync holder's id, or a ClaimHeld id, without reading Verified.
  - Must not fire: a probe that reads it, and the real assembly. The scan must also see the executor, HeldFieldChange and Recalculation consumers.
  - Not covered: `dynamic`, reflection, and a consumer that reads Verified but then ignores it.
- **402 C1 guard widened (for uac-r2 to review).** `EngineEventWriterCallerGuardTests` pinned RecalculationService's use of the engine routes to the claim create alone (413a-3). Recalculation now also calls `FindClaimAsync`, an app-only read, so the pin lists exactly CreateAsync and FindClaimAsync. ReleaseClaimAsync (a delete) and the writer's update routes stay excluded. The guard's own text says uac-r2 reviews this entry.
- **Item 4, mutant M6.** `ARefusedPeriod_NeverTakesAPeriodWhoseKeyMerelyStartsWithIts` refuses Intent(1) and asserts that TaskOf(Intent(10), "due") is Applied.
- **Hardening (`RulesOutcomeHandlerCallerGuardTests`).**
  - `PlanExecutor.RunIntentAsync` is pinned to `ExecuteAsync` as its one caller, and `PlanExecutor.ApplyAsync` to `RunIntentAsync`.
  - Inside `OutcomeContext`, only its compiler-generated members (read from the BFF) may build or set one. A hand-written factory there is reported (must-fire control), while the generated clone is not.
  - The summary now says: not covered: `dynamic`, reflection.
- **Test doubles.**
  - The fakes that hold real rows use the creator's own `HolderOf` instead of a hard-coded verdict: HeldStore (UpdateFieldHandlerTests), the recalculation ClaimTable and MissWorld. Where verification is under test, the stores take per-key `Unverified` and `Changed` sets (RaiseRenewalHandlerTests, CompletionActionEnqueuerTests).
  - Other test data was brought in line with what Dataverse stores. HeldStore now keeps choices as `OptionSetValue`. MissWorld rows and the forged-holder rows now carry `modifiedby`, as a create sets it.
- **Seeded checks** (each file restored and compared with `cmp`):
  - Item 1 and item 2: the Verified refusal was removed from the enqueuer's completion path and from HeldFieldChange. The two must-fire tests failed, and the guard reported both methods.
  - Creator-only: Verified was put back on `IntegrityOf` Intact. 4 must-not-fire tests failed: the creator, Recalculation, HeldFieldChange and the TaskMissed path.
  - M6: the "/" was dropped from the cascade prefix, and the new control failed.

## Placement justification (bff-extensions)

The handler and the skip are in the BFF. Execution needs the Dataverse write path (IP's W3, which is scoped and app-only) and the job infrastructure (`rules.evaluate`, an ADR-004 `IJobHandler`). Both live only in the BFF, so a separate service would have to re-host them. There is no new endpoint, package, interface, identity or background service. The publish-size delta is left to the caller. No `PackageReference` changed (`git diff a9a0aed59c -- '*.csproj' Directory.Packages.props` is empty), so the CVE surface is unchanged. `dotnet list package --vulnerable` was not run here.

## Component justification (CLAUDE.md §11)

- **RaiseRenewalHandler.**
  1. *Existing:* IP's W3, the renewal row's one owner, and the executor's closed `OutcomeHandlerRegistry`.
  2. *Extension:* this is the per-kind handler the registry leaves to a task. It calls W3 unchanged; there is no new service.
  3. *Cost of doing nothing:* every RaiseRenewal intent ends `HeldNoHandler`, so no renewal period reaches the IP record (FR-04, FR-18).
- **The Closed skip.**
  1. *Existing:* the job's own pre-evaluation checks (`rules.action.incomplete` and the 2a base date).
  2. *Extension:* it is added to that job as one more step; it reads through the same service. The 2a read could not take it: 2a runs only for IP's app-created Actions and belongs to IpActionEntry.
  3. *Cost of doing nothing:* a Closed right keeps raising Tasks, signals and W3 renewal rows. W3 checked statecode, not lifecycle, and an IP close leaves statecode Active (closed since by IP 064h `right_closed`; the skip still keeps the Tasks and signals from being planned). This breaks owner decision Q-IP-4043.
- **`SubjectInactive` diagnostic and the `Skipped` execution state.**
  1. *Existing:* `RunDiagnostics` kinds and `RunExecution` states.
  2. *Extension:* each is one more value in its existing set.
  3. *Cost of doing nothing:* a skipped run would look the same as one that evaluated and planned nothing, so an operator could not tell that the right was closed.

## Tests

Seeded checks, with each file restored byte-identical afterwards (checked with `cmp`):

- **W3 write disabled.** `_writer.WriteAsync` was replaced with a fake Written result. 9 of the 24 `RaiseRenewalHandlerTests` failed: every test that observes the write, the refusal, Unavailable, idempotency or compensation. The 15 that passed are the mapping, zone and gate tests, which do not depend on the write.
- **Skip disabled.** The 2a0 call was short-circuited. 3 of the 10 `EvaluateActionJobHandlerSubjectStateTests` failed: Closed is skipped, lifecycle rather than statecode decides, and the unreadable lifecycle is retried. The 7 must-not-fire and unit tests passed, as expected.
- **Resume skip disabled (review F1).** The `ResumeStoredPlanAsync` call was short-circuited. 2 of the then 14 skip tests failed: a resumed Closed run is not executed again, and a resumed unreadable lifecycle is retried. The resumed must-not-fire test and the cap test passed.
- **Wrong run id to FromIntent (review K3).** `request.ActionEventId` was passed instead of `request.RunId`. The must-fire write test failed on the run id W3 logged.

Results:

| Run | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/ -warnaserror` | 0 warnings, 0 errors |
| `dotnet build tests/unit/Sprk.Bff.Api.Tests -warnaserror` | 0 errors |
| `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "FullyQualifiedName~Services.Rules\|FullyQualifiedName~Services.Ip"` | 2397 passed, 0 failed |
| The four rules seam and auth classes (outside that filter: NotifyOutcomeSeam, NoticeGroupSeam, InteractiveAuth, TimelineAuth) | 75 passed, 0 failed |
| The whole `Sprk.Bff.Api.Tests` assembly | 70336 passed, 5 failed, 47 skipped. None of the 5 is this task's; see "Failures not from this task" |
| `dotnet test tests/Spaarke.ArchTests` | 3899 passed, 0 failed, including the updated W3 pin tests |
| Review-fix re-run: filtered unit tests | 2401 passed, 0 failed (`-warnaserror` builds clean) |
| Review-fix re-run: Rules seam and auth classes | 75 passed, plus FactResolverSeamTests 40 passed, 0 failed |
| Review-fix re-run: ArchTests | 3899 passed, 0 failed |
| `dotnet format whitespace . --folder --include <changed .cs> --verify-no-changes` | clean |

Existing tests changed, with reasons:

- **`IpActionEntryTests`, three F2 job tests.** Their fault setups matched every `sprk_ipright` read, so they now fault only the base-date read (`columns` without `sprk_lifecycle`). The read-count test counts the two base-date reads apart from the job's one lifecycle read, and asserts that read separately. What they prove is unchanged.
- **`NotifyHandlerStandIns`, plus the 407a and 407c seam containers.** These build a bare `AddRulesModule()` and resolve the registry, which now builds the RaiseRenewal handler. They get an uninitialized, never-called `IpRenewalPeriodWriter` stand-in, the same idiom as the 407b `RecordCreationService` stand-in. Being uninitialized, it is not a `newobj`, so it adds no W3 construction site. In the host, `Program.cs:111` registers `AddIpModule()` unconditionally, before `AddRulesModule()`.

### Failures not from this task (whole assembly)

- **Two timing failures under load.** `ProvisionProjectIdempotencyTests.ProvisionProject_WhenRecordingTheContainerTimesOut...` (1 m 14 s) and `ChatMessageStreamingContractTests.SendMessage_ModelThrowsAfterTwoTokens...` (2 m 11 s) both pass when re-run in isolation.
- **`RecordProcedureDecisionJobTests.K1_EveryWriterRefusalReason_IsClassified...` and `K1_Control_...`.** `DecisionRecordWriter` gained the refusal `decision_ip_renewal_lookup_failed` in IP commit 9e3b298872 (064a). The Signals job's retryable/permanent classification table does not list it. This is the IP branch's defect, and this diff does not touch either file. *Scenario:* a Decision Record write refused for that reason is reported unclassified, retried at run time, and never classified. **Fix-now for IP:** add it to the job's table. **Resolved:** IP fixed the classification; both K1 tests pass on the 064h-merged tree.
- **`RefuseAppOnlyWriteCharacterizationTests.EveryAnswer_IsByteIdentical_ToTheGoldenFile`.** The golden file has 898 lines and the run produced 1117. The new lines are `sprk_document` access-permission refusals (`sdap.access.document_access_server_only`), which came in with the master merge 832a536902. This diff touches neither RefuseAppOnlyWrite nor its golden file. Whoever owns that change regenerates the golden after review. **Resolved:** IP regenerated the golden; it passes on the 064h-merged tree.

These are classified from the files involved, not by running the base commit. None was re-run on 832a536902.

## Known limits (K-class, not defects on a reachable path)

- **K1, an intent already being applied when the right closes completes.** The lifecycle is checked once per delivery, before execution (both the evaluation and the resume path), not before each intent.
- **K2, the interactive commit has no lifecycle check.** `InteractiveRulesService.CommitAsync` executes plans without the job's skip. It is unreachable while RightSource is unset (uac-r2 condition e, `RightSourceWiringGuardTests`). If RightSource is ever wired, the skip has to be added there too (W3 and 405 go back to uac-r2 first anyway).
- **K3, a right with no lifecycle evaluates.** This covers a right with no stage yet. Only 659490003 is "inactive", per the owner's wording "closed and no further work".
- **K3, the release id passed to FromIntent is not asserted.** The run id is asserted through W3's own structured log (review K3). W3 neither writes nor logs `ReleaseId`, so asserting it needs a production seam; per the review it was skipped. Two things cover it instead: the handler passes `request.ReleaseId`, and the executor's request carries the job's stored release (`EvaluateActionJobHandlerResumeTests`).
- **K5, `sprk_lifecycle` is natively editable.** It is not field-secured, and IP User holds Write, so a person can set a right Closed (skipping its rules) or un-Close it. The engine depends on it for Q-IP-4043. It goes on the DEF-40 field-security list (#4405) together with `sprk_intentkey` (the claim key), which is natively updatable too. Claim holders are now verified like run rows, but field security is still the fix.
- **K6, an orphaned claim when a resumed plan meets a now-Closed right.** The resume completes without executing, so a claim that an earlier delivery took for an intent it had not finished (an Applied claim row with no effect, or a Task row) stays as it is. Nothing releases it, because the run is complete. It is visible on the run (stored Execution plus the SubjectInactive diagnostic).
- **K7, the resume via M1a is equivalent.** The 1b path forces the right, so it meets the same check. No action.
- **K8, the claim key rests on field security.** A verified holder is one the engine created. Its key (`sprk_event.sprk_intentkey`) is natively updatable today, so a person could re-key an engine row onto another intent's key. That row would pass as verified, and the intent would be AlreadyApplied (never resumed, its id never reused), so the effect is suppressed. Nothing is written from it. The safety rests on DEF-40 field security on `sprk_intentkey` (#4405; the live-step condition below).
- **K9, `CompensateAsync` callers are not pinned.** It is a no-op for RaiseRenewal (IP owns undoing its rows), and the executor is its one caller today.
- **K10, a null holder after a collision reports AlreadyApplied.** The claim row was deleted between the create's collision and the read, so there is nothing to verify, resume or reuse.
- **K4, the event-id range is now full.** 50519 is the last id of the documented rules-evaluation range (50500–50519). The executor's first id opens 50530–50539 (`RulesExecutionEvents`).

## Live-step condition

- **DEF-40 field security before 405a's caller goes live.** Field security on `sprk_ipright.sprk_lifecycle`, the renewal row's office zone (`sprk_officetimezone`), grace end (`sprk_graceperiodend`), due date (`sprk_duedate`), and `sprk_event.sprk_intentkey` is applied on DEV before 405a's caller goes live (#4405; K5). Verifying a claim holder on its creator only (the modifiedby ruling) depends on `sprk_intentkey` being field-secured (K8).

## IP 064h merge (origin/work/spaarke-ip-module-r1 at e74be0444e)

- **Merge.** No textual conflicts. One semantic conflict in our file: the 405a probe `RaiseRenewalForgedIntentProbes` in `IpRenewalPeriodWriterCallerGuardTests.cs` called the 4-parameter `FromIntent`; it now passes `null` for the zone, as IP's own probes do. IP's pinned `FromIntent` signature (now with `System.String` zone) is reused by `RulesOutcomeHandlerCallerGuardTests` through `using static`.
- **Zone.** `ApplyAsync` passes `OfficeZoneOf(request, intent).ZoneId`. `TheZone_IsNotWrittenYet` is replaced by `TheZoneReachingW3_IsTheDueTasksZone` (two release calendars of two zones, so only the period's own roll can name it; the row's zone equals the /due Task's stamp) and `ABadOrMissingZone_ReachesW3AsNull_AndThePeriodIsWritten` (a zone that fails `EngineEventColumns.ZoneIdProblem`, and no calendars: the period is written with a null zone, the /due Task has none, and IP's `FromIntent` gives null for the same zone). Seeded: passing `null` instead of the resolver's zone fails the must-fire test.
- **`IpRenewalWriteOutcome`** gained no member (still six); the exhaustive switch is unchanged. `right_closed` and `scope_off` are W3 `Refused` codes, so both map to a final Refused with IP's code.
- **Real-W3 refusals.** `AClosedRight_IsRefusedByTheRealW3_AndTakesThePeriodsTasks` and `ScopeOff_IsRefusedByTheRealW3_AndTakesThePeriodsTasks` drive IP's own refusals; the stand-in F1 theory now uses IP's constants (`ScopeOffCode`, `RightClosedCode`) instead of a literal.
- **Checks on the merged tree.** BFF, unit-test and ArchTests builds with `-warnaserror`: 0 warnings, 0 errors. Unit tests filtered to Services.Rules, Services.Ip, RecordProcedureDecisionJobTests and RefuseAppOnlyWriteCharacterizationTests: 2493 passed. Rules seam and auth classes (NotifyOutcome, NoticeGroup, FactResolver, InteractiveAuth, TimelineAuth): 169 passed. Full ArchTests: 3910 passed. `dotnet format whitespace . --folder` on the changed files: clean.

## Out-of-scope findings, with failure scenarios

1. **Closed by IP `right_closed` (064h).** W3 now refuses a Closed lifecycle, final, `ip_renewal.right_closed`, on every path; the handler maps it to Refused and the F1 cascade refuses the period's Tasks (`AClosedRight_IsRefusedByTheRealW3_AndTakesThePeriodsTasks`). Original finding: *W3 checks the right's statecode, not its lifecycle (IP's code, `IpRenewalPeriodWriter`).* An IP close never changes statecode, so W3 would write a renewal row for a Closed right if any caller reached it. Today the only caller, this handler, is reached only through the job, which now skips Closed rights (with K1 and K2 as the remaining holes). *Scenario:* a future caller, or the interactive commit if RightSource is wired, reaches W3 for a Closed right and W3 writes the period. *Proposed owner:* IP adds a lifecycle refusal to W3, which matches one owner per invariant. Filed here for the coordinator to raise with IP.
2. **Task 401 was marked done without its Q-IP-4043 skip.** 401's constraint deferred the skip, but `rules.subject.inactive` existed on no branch, including origin/master, until this task. *Scenario:* before this task, every Action on a Closed right was evaluated and executed. Recommendation: correct 401's completion note in TASK-INDEX and current-task.md. I did not edit these, because the coordinator owns them.
3. **Closed by IP `scope_off` (064h).** W3 refuses a resolved provider scope of Off, final; covered through the real W3 (`ScopeOff_IsRefusedByTheRealW3_AndTakesThePeriodsTasks`). Original finding: *W3 has no scope-off refusal yet* (IP was asked on 2026-12-21). *Scenario:* until IP adds it, a scope-off right's renewal periods are written by W3. The handler needs no change; the refusal maps to Refused when it lands.

## Publish size and CVE scan (review F4)

- **Publish size,** measured by the caller (git archive, then a Release linux-x64 publish, zipped): the IP base 832a536902 is 45,047,774 bytes and 405a 60249e6956 is 45,050,416 bytes, a change of +2,642 bytes. That is far below the +5 MB justification threshold, and the total is below 55 MB.
- **`dotnet list src/server/api/Sprk.Bff.Api package --vulnerable --include-transitive`:** "The given project `Sprk.Bff.Api` has no vulnerable packages given the current sources" (nuget.org, 2026-12-21). No package reference changed.

## Not done here

- `current-task.md` and `notes/task-405-split.md`: modified by the coordinator, not committed here.

## Scoped re-check of the fix diff (2026-12-21, Sonnet, 60249e6956..6cd2c970be)

No F-class findings. Known limits:
- **K2 (resolved by the 064h merge):** `RaiseRenewalHandler.OfficeZoneOf` had no production caller until IP 064h added the `FromIntent` zone parameter. `ApplyAsync` now calls it.
- **K2:** if a run's serialized result exceeds `MaxLength`, `Serialize` halves the diagnostics, and the trailing SubjectInactive entry would be dropped first. The stored plan is dropped before that, so this is unlikely.
- **K3:** a Closed right's resumed half-run plan completes as Completed (or CompletedWithDiagnostics), while its stored Execution may read Started or Failed. This is by design under Q-IP-4043, and an Info diagnostic explains it. A reader must look at `Execution.State`, not only `Status`.
- **K4:** when two deliveries run at once and B finds the right Closed, B completes the run and A's final write is Superseded. That is no worse than before, and the row-version guard holds.

rework: fix-round-1 task 405a
