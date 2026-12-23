# Task 408b-1 (B1): the close and the confirm answer from the row's own right

Base: `work/spaarke-ip-module-r1` at 838ad402c7. Rulings: uac-r2, 2026-12-22. The interactive commit is 408b-2 and is not touched.

## What decides
| Step | Check | Answer when it fails |
|---|---|---|
| a | The right stamped on the Task or held item, read only through `EngineEventColumns.ReadEngineRight` (K3) | 503 `rules.closure.right_unavailable` (its own code: trying again does not help) |
| b | Its source Action's right (`EvaluateActionJobHandler.ActionRightOfAsync`) is the same one | 422 `rules.closure.right_link_mismatch`, the same whatever right the request names |
| c | The request names that right | the uniform 404 |
| write | The row is still trusted to be about that right, in the read the conditional write is bound to (`EngineEventWriter.IsStillAboutAsync`, one place; 405h replaces it) | 409 `rules.closure.row_changed`, nothing written |

The caller's checks (internal, Write on the Task, 409c's Read/Write on the source Action) and the origin check stay before step a.

## Decisions
- **A source of the closure service's own** (`ClosureRight`, `ClosureRightSource`). The interactive seam takes no row, and an Action's `sprk_regardingipright` can be written by a person, so it cannot decide alone.
- **A sibling that is not trusted to be about the Task's right is left open and reported** (`sibling_right_mismatch` in `siblingsNotClosedCode`); the Task still closes, as for a sibling the plan does not name.
- **A person's Action** (no engine mark at all) agrees through its link. An Action with any engine mark that fails K3 is the 422: three fixtures of the 409a "coordinator correction" test had half-marked rows and now use a real person's row; the half-marked ones are must-fire cases in `ClosureRightTests`.
- **`EngineEventConfirm.ExpectedRightId` is `required`**, so a new caller cannot leave the check out; a close without `ExpectedSourceActionId` and `ExpectedRightId` is malformed and refused by the writer.

## Guards changed
- `RightSourceWiringGuardTests`: exactly one setter (`RulesModule.AddClosures`, on `ClosureService`); a `ClosureRightSource` is built only inside `ClosureRight`; `ClosureRight.Over` has one caller. It still fires on any interactive setter.
- `EngineRightStampGuardTests`: `ClosureRightSource.cs` may name the stamp (reads only); `EngineEventWriter` joins the owner checkers (reads only).

## Known limits
- The seal (405h) is required before the renewals switch is turned on.
- The writer re-checks the row, not the Action: an Action whose right changes between the check and the write is not seen. The completion enqueuer and the evaluate job each check what they read again.
- A 409 at the write leaves the confirmation's or the renewal's own run row open, as before this task; no Task is changed.
- Rows made before the stamp existed answer 503 `right_unavailable`. DEV data was not checked.

- **An Action re-filed to another right blocks its open Tasks.** The regarding lock covers engine and system Actions only, so a person's Action, or one IP records, can be corrected from right R1 to R2. Its Tasks stay stamped R1, and every close of them, NotApplicable included, is then the 422. This follows the ruling (freeze, flag, void and re-docket), but nothing voids those Tasks yet. uac-r2, 2026-12-23: it does not block this task and the 422 stays, NotApplicable included. The engine voids them itself, in task 405ab, whose shape uac-r2 agrees first; 405ab is also required before the renewals switch is turned on.

## Evidence
- Two Opus reviews (authorization; behaviour on real data) of 7da4587a3b: no route to a write without an established right. Fixed after them: the writer refuses a close that does not name the expected Action and right; `right_unavailable` has its own code and sentence; the note about siblings left open is true for every cause; a refused bulk retry leaves a Task that is closed, or may be closed, as it was (the first fix missed "may be closed"; uac-r2 found it); stale text; tests for the registration, a confirm under a person's Action and a renewal close whose right changes before the write.
- Seeding proofs, each check removed in turn (red tests of `ClosureRightTests`' 28): the row's stamp 3, the Action's right 13, the request's right 3, the sibling's right 2, the write-time check of a close 2 and of a confirm 1, not passing the expected right 2, not reading the owner columns in the writer 5.
- CVE scan: no vulnerable package; no package file changed.
- At 7f8973a50a: full ArchTests 3,984 passed. Rules and IP tests (name filter, wider than both): 16,592 passed, 10 skipped, 374 failed, every one a Compose document test whose Git LFS sample is not downloaded in this worktree. Client closing tests 172 passed.
- Publish size (linux-x64, zipped): base 838ad402c7 45,124,797 bytes, 7f8973a50a 45,127,082 bytes (+2,285); 185 files in both.

rework: fix-round-1 task 408b-1

## Test rig changes (`ClosureTestRig.cs`; for whoever merges 405f, which edits it too)
- `Service(...)` takes a `ClosureRightSource` (five arguments: row, Action, right, app, token), not an `ActionRightSource`. Its default is production's `ClosureRight.Over(Dataverse.Object)`; `KnownRight` (the always-yes stub) is gone. Keep both when resolving, or the closure tests stop testing the right.
- The source Action row and `AddOtherAction()`'s row carry `EngineRight` = `Right`. An engine Action row added later needs it too, or a close under it is the 422.
- `PersonsAction(right)` is new: it turns the source Action into one a person recorded (no engine mark, the right in the link people set).
- `ProductionService()` is now `UnwiredService()`: a service without a right source. Production has one.
- Direct writer tests: a close names `ExpectedSourceActionId` and `ExpectedRightId`, or it is refused as malformed.

## uac-r2's rulings, 2026-12-23
Agreed: the writer as an owner checker and `ClosureRightSource.cs` as a naming file; an untrusted sibling stays open and is reported; `right_unavailable` as its own code, with no "try again" on the client (its sentence says trying again won't help); 503 then `source_action_deleted` for an Action deleted between the checks; the writer re-checks the row, not the Action. Its AGREE on the final head follows its own review pass.

## Placement (CLAUDE.md §10)
In the BFF, in the request that closes the Task: it reads Dataverse app-only after the caller's checks. No endpoint, package, table or column is added.
