# Task 413a-1: the engine's working due date (D1(a)) and the expected-current check (point 3)

> spaarke-rules-engine-r1 task 413, sub-slice 413a-1 (FULL rigor). Binding design: `notes/task-413-design-escalation.md` (D1(a); "413a second escalation: decisions", points 3 and 7). Branch `work/spaarke-rules-engine-r1-t413`, on top of 03350a92db (the K3 held-change fix, both parts). Out of scope: change sets, compute/apply/rollback, `sprk_rulesimulation`, jobs (413a-2 to 413a-4).

## 1. What was built

| Piece | Where | What |
|---|---|---|
| Engine-only lookup | `Outcomes/Fields/FieldAllowList.cs` | `EngineOnlyFields` = `sprk_duedate` (EngineEvent, Date, ladder Human > Engine > Default). `FindForWrite(field)` = `Find(field)` or an engine-only entry. `Find` is unchanged, so a rule still cannot name the due date. |
| Callers of the write lookup | `FieldTrustOrder.cs` (`TrustOrderManualValueGuard.DecideAsync`), `UpdateFieldHandler.WriteFieldAsync` | Both use `FindForWrite`. `UpdateFieldHandler.ApplyAsync` (the rule intent) and `ReleaseImporter.HeldChangeUnsafeRules` keep `Find`. |
| `DueDate` member | `EngineEventWriter.cs`, `EngineEventUpdate.DueDate` | Is one of the members `Fields()` lists, in the order final due date, base date, due date. When it is written, the writer calls `EventStateColumns.AddDueDate(body, due, rescheduledByContactId: null, UtcNow)` and translates that Web API payload into SDK values (private `AddDueDate`): `yyyy-MM-dd` becomes a calendar `DateTime` (Unspecified), and the reschedule text becomes a UTC `DateTime`. A column the owner adds and this method does not translate throws `engine_write.due_date_shape`, so it fails closed. The due date is written only when it changes, so an unchanged date gets no reschedule stamp. The row read now includes `sprk_duedate`. |
| Provenance | `EngineEventWriter.CreateProvenanceColumns` (create), update path (unchanged code) | At create, `sprk_duedate` is recorded as the Engine's, as the final due date and base date already were. On update, it is recorded as for any changed field: as the Engine, or on acceptance as Human with override, held change and accepted-by. |
| Expected-current | `ExpectedFieldValue(DateOnly? Value)`; `EngineEventUpdate.ExpectedCurrent`; `FieldWriteRequest.ExpectedCurrent` | This follows the `RaisedOver` pattern. A field that holds neither the expected value nor the proposal (a repeat) is held as `engine_write.changed_since`. It is held, not refused, so `WriteFieldAsync`'s existing hold path runs: the K3 secure check, then a held change over the current value. The check reads the same row that the conditional update is bound to. On the acceptance route an expectation is refused (`engine_write.expected_on_accept`) because the acceptance has `RaisedOver`. |
| #3933 baseline | `tests/Spaarke.ArchTests/EventStateWriteOwnerGuardTests.cs` | `EngineEventWriter.cs` = (1, "BUILT by the owner … only TRANSLATED …"). New control `EngineEventWriter_DueDateTranslation_IsSeen`: exactly one site, `fields[EventStateColumns.DueDate]`, and the file calls `EventStateColumns.AddDueDate(body`. The existing must-fire and must-not-fire controls are unchanged. |

`AcceptHeldChange.cs` is NOT edited. A due-date held change is accepted because the acceptance writes through `WriteFieldAsync`, which now uses `FindForWrite`.

## 2. Decisions taken within the brief (no new design point)

- **Expectation type.** `ExpectedFieldValue?` is a nullable wrapper, not `DateOnly?`, because "no expectation" and "expect empty" must be told apart: rollback expects the after-value, and apply may expect an empty before-value. One expectation applies to every field an update names, as `RaisedOver` does. `WriteFieldAsync` always names one field.
- **Repeat.** As with `RaisedOver`, a field already holding the proposal passes the check, so a repeated apply or rollback is Written and changes nothing.
- **Expectation on the acceptance route.** It is refused, not ignored, because it is a caller error and the safe answer is to fail closed. New code `engine_write.expected_on_accept`.
- **No reschedule contact.** The engine is not a contact. A person accepting a held change is a system user, and is recorded in the field provenance (`acceptedBy`), not in `sprk_rescheduledby`.
- **Time source.** The writer uses `DateTimeOffset.UtcNow`, as `FieldProvenanceEntry.For` does. No `TimeProvider` is injected, so there is no DI change.

## 3. Tests

`tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Execution/Outcomes/Fields/UpdateFieldHandlerTests.DueDate.cs` (new; the class became `partial` to reuse its in-memory world):

- A manual due date (a person's entry, or a stale stamp) is held as `manual_value`. Nothing is written, and the held change key names `sprk_duedate`.
- The engine moves its own due date, from an earlier value of its own or from empty. The write carries the due date as a calendar `DateTime`, the reschedule time as a UTC `DateTime`, no contact or bind, and the provenance stays the Engine's.
- An unchanged due date gets no due-date column, no reschedule and no provenance change.
- A due-date held change can be accepted through `FindForWrite`. The written columns are due date, reschedule, provenance and run id; the provenance is Human with override, and the next recalculation is held.
- The due date is engine-only. `Find` returns null and `Fields` lacks it. `FindForWrite` returns the entry with the ladder Human > Engine > Default, and the lookup is ordinal.
- An engine create records the due date as the Engine's, and a later person's edit reads as Human (stale).
- Expected-current: when it matches, the write is Written. When it does not (moved since; expected empty but a value is there; expected a value but the field is empty), the result is Held `changed_since` with a held change over the current value. A repeat is Written with no change. A mismatch on a Restricted target goes through the K3 check (`held_secure_waiting`, no Task). An expectation on the acceptance route is refused.

Existing tests changed:
- `AFieldNotOnTheAllowList_…` loses its `sprk_duedate` row, because the write path now takes the due date.
- `AnUpdateFieldIntent_IsRefused_…` gains `sprk_duedate` → `not_allow_listed`: a rule naming the due date is still refused.
- `TheEngineEventEntriesOfTheAllowList_AreExactlyTheWritersFieldMembers` now compares `Fields` plus `EngineOnlyFields` with the writer's members, including `DueDate`.
- The code-length check now includes the two new codes.

At validation and build time, a rule naming `sprk_duedate` is still refused by `Spaarke.Rules`'s field-path pattern (`^asset(\.…)+`) and its `--updatable-field` list. Neither was touched.

## 4. Fail-before and seeding proof

The new members do not compile against the old code, so each behaviour was broken by mutation and then restored byte-exact (`cmp` equal, `grep SEEDING` = 0). Suite: `~Outcomes.Fields`, 77 tests.

| Mutation | Result |
|---|---|
| **Seeding: expected-current check disabled** | **4 failed / 73 passed**: the 3 mismatch cases and the Restricted-target mismatch |
| `FindForWrite` = `Find` (no engine-only field) | 13 failed / 64 passed: every due-date write, hold, accept and expected-current case, plus the structure tests |
| Reschedule translation replaced by a plain date write | 3 failed / 74 passed: both engine-move cases and the accept case |
| Due date left out of create provenance | 1 failed / 76 passed: `AnEngineCreate_RecordsItsWorkingDueDate_AsTheEngines` |
| `Find` also returns engine-only fields (a rule could name the due date) | 2 failed / 75 passed: the `sprk_duedate` intent refusal and `TheDueDate_IsEngineOnly_RulesCannotNameIt` |
| Restored | 77 / 77 |

## 5. Verification

- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 warnings, 0 errors.
- `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Rules`: **2420 passed, 16 failed out of 2436**. All 16 failures are `tests/integration/auth/Rules/InteractiveAuthTests` (task 408's endpoints). The host fails at startup with `InvalidOperationException: Body was inferred but the method does not allow inferred body parameters` (endpoint mapping, `InitializeCoreAsync` line 104). This slice changes no endpoint, DI registration or host code, and that area belongs to the parallel 408 review fix, so it was not touched here. It is reported to the main session and was not re-run on a clean HEAD. Every other Rules test passes, including `~Outcomes.Fields` 77 / 77.
- Full `tests/Spaarke.ArchTests`: **3386 / 3386** (the #3933 guard with the new baseline row and control included).
- `dotnet format whitespace . --folder --include <7 changed .cs> --verify-no-changes`: exit 0. The first run found LF line endings left by scripted edits in three files; `.gitattributes` sets `eol=crlf`. The formatter fixed them.
- No DI change, no package and no endpoint, so there is no publish-size or CVE delta to measure for this slice (the main session measures per task).

## 6. Outside scope (found, not fixed)

- The 16 `InteractiveAuthTests` startup failures (section 5): task 408 endpoints, in the parallel review-fix area.
- `UpdateFieldHandler.FieldList` is now used only by `ApplyAsync` (the rule lookup). It was kept as it is.
