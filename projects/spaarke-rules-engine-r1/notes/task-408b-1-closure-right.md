# Task 408b-1 (B1): the close and the confirm answer from the row's own right

Base: `work/spaarke-ip-module-r1` at 838ad402c7. Rulings: uac-r2, 2026-12-22. The interactive commit is 408b-2 and is not touched.

## What decides
| Step | Check | Answer when it fails |
|---|---|---|
| a | The right stamped on the Task or held item, read only through `EngineEventColumns.ReadEngineRight` (K3) | 503 `rules.closure.unavailable` |
| b | Its source Action's right (`EvaluateActionJobHandler.ActionRightOfAsync`) is the same one | 422 `rules.closure.right_link_mismatch`, the same whatever right the request names |
| c | The request names that right | the uniform 404 |
| write | The row is still trusted to be about that right, in the read the conditional write is bound to (`EngineEventWriter.IsStillAboutAsync`, one place; 405h replaces it) | 409 `rules.closure.row_changed`, nothing written |

The caller's checks (internal, Write on the Task, 409c's Read/Write on the source Action) and the origin check stay before step a.

## Decisions
- **A source of the closure service's own** (`ClosureRight`, `ClosureRightSource`). The interactive seam takes no row, and an Action's `sprk_regardingipright` can be written by a person, so it cannot decide alone.
- **A sibling that is not trusted to be about the Task's right is left open and reported** (`sibling_right_mismatch` in `siblingsNotClosedCode`); the Task still closes, as for a sibling the plan does not name.
- **A person's Action** (no engine mark at all) agrees through its link. An Action with any engine mark that fails K3 is the 422: three fixtures of the 409a "coordinator correction" test had half-marked rows and now use a real person's row; the half-marked ones are must-fire cases in `ClosureRightTests`.
- **`EngineEventConfirm.ExpectedRightId` is `required`**, so a new caller cannot leave the check out.

## Guards changed
- `RightSourceWiringGuardTests`: exactly one setter (`RulesModule.AddClosures`, on `ClosureService`); a `ClosureRightSource` is built only inside `ClosureRight`; `ClosureRight.Over` has one caller. It still fires on any interactive setter.
- `EngineRightStampGuardTests`: `ClosureRightSource.cs` may name the stamp (reads only); `EngineEventWriter` joins the owner checkers (reads only).

## Known limits
- A person with Write on both rows who rewrites the Task's stamp and the Action's right to the same other right makes them agree. The stamp column is not field-secured yet (task 700 §8); 405h's seal closes it.
- The writer re-checks the row, not the Action: an Action whose right changes between the check and the write is not seen. The completion enqueuer and the evaluate job each check the right again.
- Rows made before the stamp existed answer 503. DEV data was not checked.

## Placement (CLAUDE.md §10)
In the BFF, in the request that closes the Task: it reads Dataverse app-only after the caller's checks. No endpoint, package, table or column is added.
