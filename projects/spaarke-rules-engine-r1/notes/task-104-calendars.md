# Task 104: calendars, roll and notification fictions

> Completed 2026-12-08 (rigor FULL, opus high). Not committed (coordinator commits). Draft content, not counsel-verified.

## What was built

| Area | Files |
|---|---|
| Calendar model | `src/server/shared/Spaarke.Rules/Calendars/`: `OfficeCalendar.cs` (calendar, closed day, notification fiction, kinds), `CalendarLoader.cs` (task 001 `calendar.schema.json` reader), `CalendarSet.cs` (one release's calendars, cross-checked; `AsOf(id, instant)`), `CalendarView.cs` (bitemporal view, union resolution, `Roll`), `RollReason.cs` (structured roll reason) |
| Dates | `Dates/DateChain.cs` (`NotificationFiction`, `Roll`, roll is the last step), `Dates/DateResult.cs` (`Rolled`, `RollReason`, outcome `OutsideCalendarCoverage`, roll and fiction trace lines), `Dates/NotificationFictionTrace.cs` |
| Validator (105 hand-off) | `Validation/RuleValidationContext.cs` (`Calendars`; `CalendarIds` derives from it), `Validation/DiagnosticCodes.cs` (`RV058 UnknownNotificationFiction`), `Validation/RuleChecker.cs` + `RuleChecker.Formula.cs` (fiction-exists check) |
| Fixtures | `content/docketing/golden/date-edge-cases/calendars/FIX-*.json` converted to the task 001 format; `golden-case-v1.schema.json` `$defs/fixtureCalendar` removed; `validate_corpus.py` validates calendars against `calendar.schema.json` plus cross-references; corpus `README.md` updated |
| Tests | `tests/unit/Spaarke.Rules.Tests/Calendars/` (loader, roll/bitemporal/union, fictions, test data); `Dates/GoldenDateCorpus.cs` and `Dates/EdgeCaseCorpusTests.cs` (runner on computed and rolled); `Validation/ValidationFixtures.cs`, `ValidatorCases.cs`, `RuleValidatorTests.cs` (RV058 cases, calendar set fixture) |

## Decisions

1. **One calendar format, one reader.** The fixtures now use task 001's `calendar.schema.json`, read by `CalendarLoader` (ContentReader idiom, like the Model loaders). Office codes are ST.3 (`US`, `EP`, `EM`, `WO`); unions are `kind: union` + `members`; closed days carry `sourceRef` and `recordedAt`.
2. **Roll modes reuse `Model.RuleRollMode`** (forward, none, backward). No third enum. Backward is allowed (SV-01).
3. **Coverage is enforced.** A roll that has to judge a day outside the calendar's coverage (its own range and every member's) returns outcome `OutsideCalendarCoverage` with no rolled date, never a guess.
4. **Bitemporal lookup needs an explicit as-of instant** (`CalendarSet.AsOf(id, instant)`). A closed day counts when `recordedAt <= asOf` and it is not withdrawn by then.
5. **Union calendars (EPC R.134(1))**: closed if the union's weekend or any member's closure covers the day. Unions do not nest (set load error).
6. **`RollReason` is structured data** (mode, calendar id and version, office, time-zone id, as-of instant, each skipped day with its closures: calendar/office, weekend or closed day, label, sourceRef, provisional; outside-coverage date; `Moved`). No prose: task 112 / 107 render it.
7. **Roll trace line only when the roll moves the date or leaves coverage** (golden case-020 has `roll forward -> 2027-06-14`; case-019 and case-027 have no roll line). The roll step's `Argument` is the mode (`forward`), the golden format.
8. **Notification fictions are calendar data** (`FIX-EPO` code `EPO.R126`): `documentDatePlusDays` (10, to 2023-10-31) and `documentDateWithExcessExtension` (threshold 7, from 2023-11-01). The document date selects the entry. Both kinds act on the current value, so the step's position decides the reading (case-020 `excess-added-to-end`). Missing document or receipt date: cannot-evaluate naming the fact. No entry for the date or code: `InvalidOperationException` (content defect).
9. **Later cycles run from the unrolled date** (case-044): the chain exposes `Computed` and `Rolled` separately; the runner proves it.
10. **Golden `rollReason` text is not compared as text.** The runner checks that the skipped days are exactly the days between computed and rolled and that each ISO date the golden reason names is one of them.
11. **Validator (105 hand-off).** `RuleValidationContext.Calendars` (a `CalendarSet`) gives `CalendarIds` when supplied. New `RV058 UnknownNotificationFiction` when a fiction step names a fiction its known calendar does not define. Ids alone cannot check a fiction: at publish that is `RV057 ReferenceDataMissing` ("calendar set"), at load it is skipped. An unknown calendar is reported once, as `RV055`, not again as `RV058`. The test fixtures now generate a `CalendarSet` defining the fictions each rule names.

### Section 11 justification (new surface)

- `Calendars/*`: existing: none (placeholder namespace from task 100). Extension: not possible; this is the planned module. Cost of doing nothing: no rolled date (FR-02), and the 10 deferred golden scenarios fail.
- `RuleValidationContext.Calendars` + `RV058`: existing: `CalendarIds` (ids only). Extension: ids cannot carry fictions; `CalendarIds` is kept and now derives from the set. Cost of doing nothing: a rule naming a fiction its calendar lacks publishes and then throws at evaluation.
- `DateOutcome.OutsideCalendarCoverage`: existing: `Date`, `CannotEvaluate`. Extension: cannot-evaluate means a missing fact, not missing calendar data. Cost of doing nothing: a roll past the coverage would treat unknown days as open (a silent guess).

## Deviations

- **Fixture coverage**: EPO union and members cover 2024-2027, but only 2027 closing days are listed. The corpus dates in 2024-2026 were chosen to avoid EPO closing days (corpus README); this is stated in each description. If that assumption is wrong, a 2024-2026 EPO scenario rolls over an unmodelled closure.
- **FIX-EUIPO**: the 5-hour outage of 2027-03-10 (`closed: false`, not a closed day) and the EX-26-17 regional extension (`appliesWhen`, reserved; case-018 stays reserved) are left out; the description says why.
- **Source URLs**: `EPC-R134` (`https://www.epo.org/en/legal/epc/2020/r134.html`) is built by analogy with the task 001 example's R126 URL and was not fetched. `WIPO-HAGUE` points at a declarations page as a placeholder.
- **Loader length bounds** for `office` (1..16) and timestamps (1..40) are wider than the schema so the pattern check reports `PATTERN`; the pattern is what rejects. The shared Model date reader still reports `LENGTH` before `PATTERN` for a bad date (`calendar.invalid.bad-date.json`).
- **The window open date is not rolled**; only the due date is.

## Hand-offs

| Task | What |
|---|---|
| 105 / owner | **Ordering conflict.** `RV033` requires `notificationFiction` directly after the anchor. The golden corpus places the R.126(2) excess fiction after the period (case-020, `excess-added-to-end`), because the excess extends the period's end. A rule written that way fails `RV033`. Either relax `RV033` for the excess kind or the evaluator (107) moves the excess to the end. **OQ-104-1.** |
| 107 (evaluator) | Map `RuleLeapDay` to `Dates.LeapDayPolicy`; call `DateChain.NotificationFiction(calendar, code, documentDate, receivedDate)` and `Roll(mode, set.AsOf(calendarId, calendarKnownAt))`; the next cycle starts from `Computed`, not `Rolled`; treat `InvalidOperationException` from a fiction as a content defect; handle `DateOutcome.OutsideCalendarCoverage` (no due date; surface for review). |
| 107 / 112 | Turn the structured `DateResult.RollReason` into `CreateTaskIntent.RollReason` (the clause after "because") and the roll step `Argument` (112 expects `forward USPTO 2027.1`; the date trace has `forward`). The 40-line helper described in task 112 notes decision 6 is still to build; `RollReason`'s constructor is internal, so a helper in the Rules assembly is the natural place. |
| 106 | `PlanIntent.RollReason` is still a string; consider carrying the structured reason. |
| 204 | Production calendars in the same format; real coverage ranges. |
| 201 | Calendar loading in the host (file I/O stays out of the core). |

## Open owner questions

- **OQ-104-1** The excess fiction's position (see 105 hand-off).
- **OQ-104-2** Missing receipt date for the excess kind: cannot-evaluate (current) or "no extension" (deemed received within 7 days)?
- **OQ-104-3** Confirm the EPC R.134 source URL and the WIPO source.

No golden expectation looked legally wrong; none was changed.

## Evidence

- `dotnet build src/server/shared/Spaarke.Rules`: 0 warnings, 0 errors.
- `dotnet test tests/unit/Spaarke.Rules.Tests`: 1496 passed, 0 failed (count includes other agents' tests).
- `dotnet test tests/Spaarke.ArchTests --filter RulesPurity`: 13/13.
- Golden corpus: 51 cases, 139 scenarios; 119 active run on computed and rolled (118 with a roll, 10 with a notification fiction); 20 skipped (6 reserved, 14 unconfirmed).
- `validate_corpus.py`: `cases=51 variants=88 active=40 reserved=6 unconfirmed=5 phase3=4 calendars=7 errors=0`; 8 must-fire controls failed as they should.
- Red to green: with the roll disabled and the fiction made to throw (task 103 behaviour) and `RuleChecker.Formula.cs` at HEAD, 110 tests failed (105 golden scenarios, the formerly-deferred, recalculation and next-cycle tests, the RV058 must-fire and the calendar-set publish test); restored, all pass.

## Known limits recorded by the wave 3a review (2026-12-08)

- Weekend days (weeklyClosedDays) are not bitemporal: a change to an office's weekly closure pattern cannot be dated by recorded-at.
- One closure entry per date: re-recording a closure on a date after it was withdrawn cannot be expressed.
- OQ-104-1 is not only a rejection question: a rule that obeys RV033 (excess fiction directly after the anchor) produces WRONG dates. Example: document 2024-08-28, received 2024-09-07, 6-month period: correct 2025-02-28 + 3 days = 2025-03-03; the RV033-compliant chain gives 2025-02-28 (3 days early). The golden case-020 shape (fiction after the period) fails RV033. Owner decision needed before tasks 107 and 205 rely on either form.
