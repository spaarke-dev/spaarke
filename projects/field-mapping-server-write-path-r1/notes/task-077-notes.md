# Task 077 — External event create writes the ADR-024 regarding fields (#2686)

Branch `task/fm-077` (worktree `C:\wt077`), from master 33bf3d5c75. Commits 330aaac1e8, d26b20e13b, 24c9a853da.

## What changed

- `ExternalDataService.CreateEventAsync` reads the root's display name and its `sprk_recordtype_ref`, and `BuildEventCreatePayload` writes the four resolver fields in the same POST as the root bind. The fields name the route root's own table.
- One writer, `WriteRegardingResolverFields`, is shared by the to-do and event builders. The to-do payload is unchanged, key for key, value for value and in the same order.
- `AssertSingleRegardingLookup` now runs on the finished event body. Its message no longer says "to-do".
- No Dataverse call for an invalid request: the pure builder runs once with no resolver input to make every refusal, then the creator check runs, and only then the token fetch and the two reads.
- A failed record-type read refuses the event create with 503 `event_record_type_unreadable`, "The event could not be created". The to-do create keeps `todo_record_type_unreadable`.

## §11 placement answers

The change modifies existing surface: the builder signature and `CreateEventAsync`. It adds one internal static helper and two private constants.

1. **Existing:** the resolver-field block inside `BuildTodoCreatePayload`, which is CAPABILITY-INDEX row 5.
2. **Extension:** the helper is that block, moved so both builders call it. No second implementation.
3. **Cost of doing nothing:** an externally created event is missing from every read keyed on the resolver fields, for example `GET /api/v1/events?regardingRecordId=` (#2686).

## Evidence

| Gate | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | 0 errors, 0 warnings |
| Filtered Sprk.Bff.Api.Tests (ExternalEvent, ExternalTodo, ExternalDataService, Issue963, Issue2892, SecureChildOwnershipExternal, EventReadPath, EventDateOnly) | 613 passed, 0 failed (final state); the implementer's wider filter gave 7283 passed |
| ArchTests (no `--no-build`) | 2991 passed, 0 failed |
| Publish delta (master 33bf3d5c75 → d26b20e13b) | +990 bytes; total 41.85 MB |
| Vulnerable packages | none |
| New tests | 23. Contract: `tests/integration/contract/Api/ExternalAccess/ExternalEventResolverFieldsContractTests.cs` (15). Data-mutation: `tests/integration/data-mutation/ExternalAccess/ExternalEventResolverFieldsWriteTests.cs` (8). |
| Revert checks | Removing the helper call fails 18 of the 23. Removing the validation pre-run fails the 3 "no HTTP call" tests. Emptying the reads fails the one-POST and failed-read tests. |

## Review

Step 9.5 ran one adversarial pass (opus) and found no fix-now findings.

- **K-3, fixed in 24c9a853da:** the legacy-body test and its comment were stale.
- **K-2, filed as DI-058 / #3600:** the fifth resolver field, `sprk_regardingrecordnumber`.
- **K-1, filed as DI-059, comment on #1409:** a failed root-name read writes an empty name, as on the to-do path.
- **Wording defect, fixed in d26b20e13b:** the implementer found the to-do text and code on the event path's failed record-type read.

Rework: one fix round of the main session's own work. No re-review was needed, because neither fix changes the approach.

## Not done here

- No backfill of existing events: that is a live data write and needs its own owner go.
- No deploy: needs the owner's go in UAC-r2's session.
