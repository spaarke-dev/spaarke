# W3: the expected row state, and the "would create" read

2026-12-22. Agreed text: `defer-issues.md`, "W3 expected row state" and "W3 'would create' read". Based on engine task 405c.

## 1. What the write requires

`IpRenewalPeriodWriter.WriteAsync(period, expected, ct)`. `expected` is an `IpRenewalExpectedRow`: the period's computed row id, with the row's version or "no row".

- Only `IpRenewalExpectedRow.ReadAsync` makes one, and only `ReadRowStateAsync(rightId, designItemId, periodNumber, ct)` calls it. One application read of the version column. No lease and no log.
- A read that fails throws. So does a row that comes back without a version, because it can't be compared.
- The caller reads the state again for each delivery and never keeps it.

Order in the write: shape, the state is for this row, lease, right, scope, read the row, compare, `Decide`, write. `JudgeAsync` holds the checks. The write also asks the shape rule before the lease, so a period with a bad shape takes no lease and reads nothing.

W3 makes one attempt per call. A create that finds its id taken ends as `ip_renewal.changed`; the next delivery judges the row it met.

## 2. The answers

| Situation | Outcome | Code | Final? |
|---|---|---|---|
| Null state | `ArgumentNullException` | | |
| Bad shape | Refused | `design_item_unsupported`, `payload_invalid` | yes |
| State of another row | Refused | `ip_renewal.row_state_mismatch` (new); nothing read or written, no lease | yes |
| Lease held | Unavailable | `ip_renewal.busy` | no |
| Lease no longer held just before a transaction | Unavailable | `ip_renewal.lease_lost`; that transaction is not sent | no |
| Right unavailable or closed; scope off, or its value unknown (`ip_renewal.scope_unknown`) | Refused | as before, ahead of the comparison | yes |
| W3's own read gives a row without a version | Unavailable | `ip_renewal.unavailable` | no |
| The row appeared, went or moved since the state was read | Unavailable | `ip_renewal.changed`, whatever `Decide` would answer | no |
| Same state | what `Decide` answers | as before | |
| The create faults, and a row is at the id | Unavailable | `ip_renewal.changed`. W3 can't tell whether its own create landed: a create whose answer was lost may be stored, with the right's next renewal date. The next delivery judges it | no |
| The create faults, and no row is at the id (or that read faults) | Unavailable | `ip_renewal.unavailable` | no |
| The conditional update meets another version | Unavailable | `ip_renewal.changed` | no |
| The standing hand-off is not finished | Unavailable | `ip_renewal.standing_pending`; the next delivery reads a fresh state and gets AlreadyWritten | no |

## 3. The engine's handler

`RaiseRenewalHandler.ApplyAsync` reads the state after the switch check and `FromIntent`, then writes.

The executor treats a handler fault the same on every delivery: it stops the plan with `rules.exec.handler_fault`. It has no special case for the final one. A failed state read is therefore not thrown. The handler maps it to W3's Unavailable with `ip_renewal.unavailable`, and `ResultOf` does the rest: retried before the final delivery; `StillOwed` on it, so the rest of the plan runs and the run ends Failed with that code. Cancellation is rethrown.

## 4. The would-create read

`WouldCreateAsync(period, ct)` answers `IpRenewalWouldCreate`: `Yes`, `No(code)` or `Unavailable(code)`.

- It runs `JudgeAsync`, the same method the write runs, without a state to compare.
- Yes only when `Decide` says Create. A row that is there already is a No with `already_written` or `updated`.
- A failed read, or a row without a version, is Unavailable, as it is for the write.
- No lease, no write, no hand-off.
- A yes holds at the time of the read, and promises no owner. The owner is resolved only at the write.
- It has no caller. Rules task 405s adds itself to the guard's list under uac-r2 review.

## 5. Guards

`IpRenewalPeriodWriterCallerGuardTests`: `ReadRowStateAsync` has one caller, `RaiseRenewalHandler.ApplyAsync`; `WouldCreateAsync` has none; `IpRenewalExpectedRow` has one private constructor, used only in its own read, which only `ReadRowStateAsync` calls. The internal write path is pinned with the new signatures, so the would-create read cannot reach a write. Each pin has must-fire and must-not-fire controls.

## 6. Component questions (CLAUDE.md section 11)

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `IpRenewalExpectedRow`, `ReadRowStateAsync` | `IpRenewalRow.RowVersion`, read inside W3 | The caller needs the state before the call, and a bare version string could come from anywhere or belong to another row | A caller's decision, made from one state of the row, is written over another |
| `WouldCreateAsync`, `IpRenewalWouldCreate` | W3's checks | It is those checks, moved to one method the write uses too; the write's result type says what was written, so it can't say "would" | Rules task 405s must copy W3's checks to know whether a period can be planned again |

No new DI registration, package, column or endpoint.

## 7. Mutants

Each was one change to the source, built, run over the filtered tests (1,104) and undone.

| Mutant | Failing tests |
|---|---|
| Comparison removed | 20: every `ARowThatAppeared`, `ARowWhoseVersionMoved` and `ARowThatIsGone` case, both `ThePause_TheOtherWriterFirst` cases, both handler tests for a changed row |
| Comparison after `Decide` (only a Create or Update is compared) | 15: the cases above that would be AlreadyWritten or refused, and both handler tests for a changed row |
| "Row gone" accepted | 2: both `ARowThatIsGone` cases |
| "Row appeared" accepted | 10: every `ARowThatAppeared` case, `ThePause_TheOtherWriterFirst` with no row, both handler tests for a changed row |
| Second pass restored | 3: both `ACreateThatMeets` tests and `ARightThatClosesWhileACreateCollides` |
| State read before the switch check | 4: `SwitchedOff_ApplyItselfRefuses`, both failed-state-read tests, `EveryDelivery_ReadsTheStateBeforeItsWrite` |
| Would-create answers yes on a fault | 1: `AFaultAtAnyRead_IsUnavailable_NeverAYesOrANo` |
| Failed state read thrown out of the handler | 2: both failed-state-read tests |
| Shape left out of the shared checks | 1: `ARefusal_IsTheSameCode`, "payload, before an inactive right" |
| State of another row accepted | 2: both `AStateOfAnotherRow` cases |
| Row without a version accepted by the checks | 3: both `ARowW3ReadsWithoutAVersion` cases, `ARowWithoutAVersion_IsUnavailable_AsForTheWrite` |
| State carried between deliveries | 4, among them `EveryDelivery_ReadsTheStateBeforeItsWrite` |

## 8. Not verified

- No run against a real Dataverse. The tests use a scripted one that holds rows, versions and all-or-nothing transactions.
- `versionnumber` as the only column of the state read is asserted on the query, not on a live answer.
- The full test suites were not run, only the filtered ones.

## A create that commits but loses its answer

The row is found at its id, so the call answers `ip_renewal.changed`. On an earlier delivery the next one finds the period AlreadyWritten and goes on. On the final delivery the period row and the
right's next renewal date are stored, the run ends Failed with `ip_renewal.changed`, and the period's Tasks wait. The same run taken up again finds the period AlreadyWritten, adds the Tasks and ends
Executed, with no second row (`ACommittedCreate_WhoseAnswerIsLost_OnTheFinalDelivery_IsFinishedByTheNextRun`). Nothing takes the run up again until the engine's daily check is live (405k to 405o),
which is required before the switch goes on; its table of refusal codes must map `ip_renewal.changed` to "start again".
