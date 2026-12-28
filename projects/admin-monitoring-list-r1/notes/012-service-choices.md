# Task 012: choices and additions

Placement: in the BFF, for the reasons in `design.md` §9. No endpoint, no background work, no new package.

## Choices where the task left room

| Choice | Alternative | Why |
|---|---|---|
| The setting is read through `IOptionsMonitor` on every call | Once, in the constructor | "Read inside the service" (FR-20); the same as other jobs with a setting per environment |
| The work runs with `Task.Run` and the call waits with `WaitAsync` on one token (the 10 seconds and the caller together) | Only pass the token to Dataverse | The call also comes back when a Dataverse call ignores the token, or blocks before its first `await` |
| After the limit nothing more is written, also when the read answers later | Let the abandoned work finish | A late write could open a row after its cause is gone |
| A create that finds the id taken uses one of the 3 attempts | Count only version conflicts | FR-05 says at most 3 attempts in all |
| "Another server was first" is `OutboxService.IsDuplicateRow` | A new check | `DataverseServiceClientImpl.CreateAsync` wraps every fault in an `InvalidOperationException` with the Dataverse fault inside. The existing check looks for the typed code 0x80040237 in the whole chain. The row does not exist: `RecordContainerResolver.IsRecordNotFoundInChain`, as in `DurableRunRowStore` |
| The caller's cancellation ends the call early, with one log line and no exception | Ignore the caller's token | A host that stops does not wait up to 10 seconds; FR-07 allows no exception |
| `ValidateOnStart` without data annotations | An annotation on `Enabled` | A value that is not true or false already fails the binding and so stops the start. No setting is required |

## For task 013

`ApplyAsync` returns the problem and the change only after Dataverse has confirmed the write, and null otherwise. In `RaiseAsync` that is `written`: `change.BellDue` says whether the bell is due and `problem.RowId` is the row for the link. A write that Dataverse applied but confirmed after the limit gives null, so no bell in that opening (assumption "bell at most once" in the spec).

## Tests beyond the acceptance criteria

- Whole life of a row: the service passes the rules' columns on unchanged, and each call costs one read and one write (NFR-03).
- A refused subject writes nothing and logs the code only: a constraint of the project.
- A read that answers, or fails, after the limit: no late write and no unobserved exception.
- The caller's cancellation gives no exception (FR-07).
