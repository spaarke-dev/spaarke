# Task 405d: one lasting Task on a right, made from code

`RightNotice` (`Services/Rules/Execution/Outcomes/Events`) makes one sealed engine Task on a right and ends it. The Task comes from code, not from a rule of a release. Each slice that needs one adds its kind and its caller. The first is the correction Task of task 405ad (`task-405ad-hand-close-and-correction.md`, slice 5).

## The parts

| Part | Where |
|---|---|
| The Task type `SYS.RIGHT_NOTICE` ("Notice on a right"; Completed and Not applicable; no completion Action) | `content/docketing/catalog/GENERIC.json` |
| The kinds: rule key, texts, close rule | `RightNoticeKinds`, `RightNoticeKind`, `RightNoticeCloseRule` |
| Make and end | `RightNotice.MakeAsync`, `RightNotice.EndAsync` (writes through `EngineEventWriter.EndNoticeAsync`, route `NoticeEnd`) |
| The close by a person | `ClosureService.Notice.cs` |
| Completion outside the close route | `RenewalTaskCloseGuard`, code `rules.close.use_closure_route.notice` |
| A passed date | `MissSweepService.TellRightNoticeAsync` |

## Decisions

- **The list of kinds is closed.** A kind needs its texts and its close rule, and those belong to the slice that makes its Tasks. The tests have three kinds of their own through an internal seam. A declared kind is never removed, because its Tasks stay in the docket.
- **Keys.** The rule key starts with `SYS.NOTICE.` and is exact per kind, at version 1 with the release in force. The member key is `notice:{kind}:{subject}`, at most 200 characters. The subject is an id or a number. No release can have either key: a release's rule key has no dot, and its member key has a colon only in `period:`.
- **Repeats.** The Task is looked up by right and subject, whatever Action it came from. An open one is the answer; so is a closed one of the asked attempt or a later one. The second attempt has `#2` after the subject. If the first was deleted, the first key is used again. A row of the subject that is not verified stops the create.
- **Two Actions at the same moment.** The claim keeps one Action to one Task. After its create the class reads again, and a Task that is not alone is taken back with the answer Retry (`rules.notice.made_twice`). From the create on, the caller's own token is not used: the look and the taking back each have a token of their own, so a caller that stops waiting leaves no two Tasks (task 405ad).
- **People.** The caller's, else the engine's normal order. Each must be one enabled person who can already read the right. When the caller names people and none of them can, the Task is unassigned and the answer says so; the normal order is not tried after that. A check that could not be made is a retry.
- **A passed date.** The people are told once for each due date. The mark is a run row (`sprk_processingjob`) with an id made from the Task and the date, so there is no new column. A Task whose date a person moves is told once more when the new date passes. While nobody can be told there is no mark, and it is tried again after an hour.
- **A closed notice that was opened again** is not closed a second time over its completed record (`rules.closure.closed_task_reopened`), the same as a renewal Task.
- **The guard with the renewal switch off** reads the row once a kind is declared. Since task 405ad there is one, so a completion outside the close route reads the row in both positions of the switch.

## Who looks a Task's rule or member up, and what each does with a notice

Paths are under `Services/Rules/` unless they say otherwise.

| Reader | With a notice | Test |
|---|---|---|
| `Closures/ClosureService.cs` `CloseAsync` | A listed kind goes to the notice's own close. Any other row goes on: `member_unknown`, or `block_mismatch` when the release has no such rule | `ClosureNoticeTests` |
| `Closures/ClosureService.Confirm.cs` `ConfirmCoreAsync` | It is Confirmed already: that is the answer, and nothing is written | `RightNoticeReadersTests` |
| `Closures/ClosureService.cs` `ReadBlockAsync` | A notice has no block, so it is in no block close | by the block filter |
| `Execution/RenewalTaskCloseGuard.cs` | Refused, in both positions of the switch | `RenewalTaskCloseGuardPathTests` and the route tests |
| `Sweeps/Miss/MissSweepService.cs` `AttemptAsync` | Tells its people once; never marks or closes it | `MissRightNoticeTests` |
| `Execution/EngineEventWriter.cs` `MarkMissedAsync` | Refused | `EngineEventWriterNoticeEndTests` |
| `Sweeps/Reminder/ReminderPlanner.cs` `BasisOfAsync` | No rule is found, so no reminder; counted, not a fault | `RightNoticeReadersTests` |
| `Recalculation/RecalculationService.cs` `Selected` | Neither the plan's nor counted as passed over | `RecalculationServiceTests` |
| `Recalculation/RollbackService.cs` | Only the items of a change set, which never holds one | by the recalculation |
| `Recalculation/RecalculationJobHandler.cs` | Reads source Actions only | none needed |
| `Execution/Outcomes/Events/UndoService.cs` | Neither listed nor a reason to refuse | `UndoServiceTests` |
| `Execution/Outcomes/Fields/AcceptHeldChange.cs` | It is no held change: refused | `RightNoticeReadersTests` |
| `Execution/EngineEventWriter.cs` `ReplaceHeldChangesAsync`, `PlanHeldItemAgainAsync`; `Execution/Core/PlanExecutor.HeldItem.cs` | Only held changes and Pending items | none needed |
| `Evaluation/EngineOpenBlockReader.cs`, `Timeline/TimelineService.cs` `OpenBlocksOf` | Only rows with a block | none needed |
| `Execution/Core/RenewalPeriodTaskGuard.cs`, `Execution/Outcomes/Ip/EngineRenewalCloseInProgress.cs`, `EngineRenewalTaskConfirmation.cs`, `IpRenewalCompletionIntake.cs` | Only a period's members, by `RenewalTaskMember` | `RightNoticeReadersTests` (the member of a notice is never a period's) |
| `Sweeps/RenewalCheck/RenewalComparison.cs`, `Evaluation/RenewalInputsReader.cs` | Compare plans and their inputs, not this row | none needed |
| `Execution/Outcomes/Events/CompletionActionEnqueuer.cs` (with `CompletionRegarding`) | Not reached: neither the close nor the end calls it | `ClosureNoticeTests`, `EngineEventWriterNoticeEndTests` |
| `Execution/EngineEventRegardingLock.cs` | The seal and the source, not the release: the row is locked as any engine Task | none needed |
| `Timeline/TimelineMerger.cs`, `ActualEventReader.cs` | Shown as a recorded Task; hides no planned item, because no plan has its key | display only |
| `Provenance/ProvenanceService.cs` | Display only. The rule is not found in the release, so the page says that the release lacks it | open point |
| `Provenance/ReportByVersionService.cs` | Leaves the engine's own rows out | display only |
| `Catalog/EventTypeCatalogSync.cs` | Makes the type's row, as for every catalog type | catalog tests |

## Open points

- The explanation of a notice (`ProvenanceService`) has no text of its own yet.
- The Task type is in the catalog source. It is in force only with the next release; until then `MakeAsync` answers Retry (`rules.notice.type_not_in_release`).

## Seeds

One production change at a time, restored byte for byte (sha256). Filter: the notice's own tests, undo, recalculation, the completion guard and its routes, the create seam (634 tests, all pass without a seed).

| Seed | Fail |
|---|---|
| The close route has no branch for a notice | 14 |
| The branch asks the member key only, not the exact rule key | 3 |
| The kind's close rule is not asked | 5 |
| The closure record is not in the Task's write | 7 |
| The completion guard does not know a notice | 9 |
| The completion guard asks nothing while the renewal switch is off | 8 |
| The miss sweep handles a notice as a rule's Task | 6 |
| The mark is not read | 2 |
| The mark is kept although nobody was told | 1 |
| The mark does not hold the date | 1 |
| The miss write takes a notice | 1 |
| Recalculation counts a notice as the plan's | 2 |
| Undo lists a notice | 2 |
| The create ignores the people that were decided | 2 |
| The access of the people is not asked | 3 |
| An access check that could not be made counts as a no | 1 |
| A repeat is not looked up | 7 |
| A repeat finds open Tasks only | 3 |
| A row of the subject that is not verified is passed over | 1 |
| No second read after the create | 1 |
| "Still wanted" is not asked | 1 |
| The Task type in the release is not asked | 1 |
| A claim holder that is not verified is taken | 1 |
| A claim holder of another right is taken | 1 |
| End: the row version is not compared | 1 |
| End: any kind | 2 |
| End: a closed Task | 2 |
| End: any outcome | 1 |
| The ordinary update takes the end's route | 1 |

## Checks

- Build with warnings as errors: 0 errors, 0 warnings.
- `Sprk.Bff.Api.Tests`, the rules and IP suites and the changed route tests: 13,176 pass.
- `Spaarke.Rules.Tests` 3,333, `Spaarke.Rules.Cli.Tests` 233, `Sprk.Rules.Job.Tests` 34, `Spaarke.Rules.Migration.Tests` 276: all pass.
- ArchTests by class filter (engine, rules, renewal, notice, close, right source, owner and provenance guards): 646 pass. `RightNoticeGuardTests` pins the kinds, the callers and who may end one, with its controls.
