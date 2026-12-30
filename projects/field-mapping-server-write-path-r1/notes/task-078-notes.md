# Task 078 — external creates refuse on a failed root-name read (#1409)

Owner go: "Take #1409", 2026-12-03. Rigor FULL, sonnet/high (implementer agent), one opus adversarial pass.
Task branch `task/fm-078` (worktree `C:/wt078`), from master dbeb32b2be. Commits: 2db7492429 (fix and tests),
0757934437 (using order in the task 077 test file), c1db29e513 (review follow-ups: log line, doc comment, reason-code
assertion; the publish delta below was measured at 0757934437 and c1db29e513 changes one log template).

## What changed

- `ExternalDataService.GetRootDisplayNameAsync` reads through the existing `GetSingleOrThrowAsync` instead of
  `GetSingleAsync`, and takes a `(Code, Noun)` refusal.
  - A failed read (non-success status other than 404, transport error, token failure, unreadable body) logs once at
    Error (entity logical name, exception type, refusal code) and throws a 503 `SdapProblemException`.
  - The codes are `todo_root_unreadable` and `event_root_unreadable`. The title names the row being created, so an
    event refusal never says "to-do".
  - A 404, or a 200 whose name is missing or not a string, still gives an empty name, and the create goes on. The root
    passed the route's access check moments before; if it was deleted in between, the create's own root bind fails.
  - A cancelled request still surfaces `OperationCanceledException`.
- `CreateTodoAsync` and `CreateEventAsync` pass `TodoRootRefusal` and `EventRootRefusal`. Both read before any POST.
- Doc comments on `GetRootDisplayNameAsync` and above the to-do read now describe this.
- Test seam: `ExternalTodoScopeTestFixture.StubExternalDataService.CreateTransport` (reset in `Reset()`) runs the real
  service create over a scripted transport, copying the existing `UpdateEventTransport` pattern.

## Placement and §11

Modification of existing surface in `ExternalDataService.cs` (no new endpoint, service, DI registration or package).
Two new private constants:

1. **Existing**: `TodoRecordTypeRefusal` / `EventRecordTypeRefusal` (task 077) are the same shape for the record-type
   read.
2. **Extension**: they are extended by adding two more values of the same shape; one shared tuple cannot carry two codes
   without making every caller name both reads.
3. **Cost of doing nothing**: a transient Dataverse failure writes an external to-do or event with an empty
   `sprk_regardingrecordname`, which the MDA and the SPA show as no regarding name.

## The other `GetSingleAsync` callers (left alone)

`GetProjectByIdAsync`, `GetDocumentParentAndNameAsync` and `GetTodoRootAsync` are access pre-checks. There, a failed
read and a missing row both deny (ADR-003 fail-closed; NFR-01: an unknown id and a denied id get the same answer).
UAC-r2 asked on 2026-12-03 that they stay that way. They write nothing, so the conflation costs a misreported error
class, not data.

## Access review condition (UAC-r2, 2026-12-03)

The new 503 may fire only after the route's access gate has admitted the caller; a caller without access gets today's
refusal. Proved at route level by `ExternalTodoScopeTests`:
- `ChildCreate_ADeniedCaller_GetsTheUsual403_NotThe503_AndTheRootNameIsNeverRead` (todos, events): 403, zero
  Dataverse requests.
- `ChildCreate_AnAdmittedCaller_WhoseRootNameReadFails_Gets503WithItsCode_AndNothingIsPosted` (todos, events).

Log hygiene: the new log line carries the code and the exception type only, no record names.

## Evidence

| Criterion | Test |
|---|---|
| To-do, root GET 500 → 503 `todo_root_unreadable`, no POST | `Issue963_ExternalDataPagingTests.AnExternalTodoCreate_WhoseRootNameReadFails_IsRefused_AndNothingIsPosted` |
| Event, root GET 500 → 503 `event_root_unreadable`, title has no "to-do", no POST | `ExternalEventResolverFieldsWriteTests.CreateEvent_WhenTheRootNameReadFails_RefusesTheCreate_AndPostsNothing(Fault)` |
| Transport failure refuses the same way | same test, `(Transport)` |
| Root GET 404 → create proceeds, name "" | `CreateEvent_WhenTheRootIsNotFound_ProceedsWithAnEmptyRegardingName` |
| 200 with a name → POST carries it | existing task 077 and to-do tests, unedited |
| Record-type refusals keep their codes | existing tests, unedited |
| Denied caller → 403, root name never read | route test above |
| Admitted caller, faulted read → 503 with the code, no POST | route test above |

Before/after: on the old service the five must-fire tests fail; the 404 and denied-caller tests pass (they pin behaviour
that must not change).

## Gates

- Build: Sprk.Bff.Api and the solution, 0 errors, 0 warnings.
- `verify-suites.sh`: Sprk.Bff.Api.Tests 14466 passed, 0 failed, 10 skipped (37 min); ArchTests 2996/2996.
- ArchTests without `--no-build`: 2996/2996.
- Format: one IMPORTS finding in the task 077 test file, fixed in 0757934437.
- Publish delta: +630 bytes against a fresh master build (dbeb32b2be 43,944,541 → 0757934437 43,945,171 bytes; 186
  files each), 41.91 MB in total.
- CVE: `dotnet list package --vulnerable --include-transitive` reports no vulnerable packages.
- Adversarial review (opus, one pass): no fix-now. It confirmed the only callers are the two route handlers in
  `ExternalProjectDataEndpoints.cs`, both after their access gates, and that nothing is written before the read.
  Its K1 (log line said little), K3 (doc comment overstated the token case) and the denied-caller reason-code
  assertion were fixed in c1db29e513. The six affected test classes pass (323/323).

## Known limits

- A 200 with a malformed body, or a 403 because the BFF app user lacks a privilege, now refuses with a 503 "try
  again" on every create. That is a failed read, and failing closed is intended; the Error log makes it visible.
- When both the root-name read and the record-type read would fail, the code returned is now `*_root_unreadable`,
  because the root read comes first.
- Not pinned by a test (correct by reading the code): cancellation on the create path, the service-level "200
  without a string name" case, and a to-do transport fault (the event service test covers the transport case).
