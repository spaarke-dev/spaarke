# Task 064g-1: changeable renewal decisions, IP side (notes)

Branch `ip-r1/task-064g`, cut from `work/spaarke-ip-module-r1` at 72b6de3d75 (064a merged). The build follows:
- owner decision D-21a (2026-12-21);
- uac-r2's ruling on 064g's shape and its confirmation of the 064g-1 split;
- the rules-engine answers on D-21a/b and design note #4414;
- the coordinator's answers on the split (2026-12-21).

064g was split in two after the first stop:
- **064g-1 (this task):** the rules, the stamp, the standing skip, W3 and the notes.
- **064g-2:** the Will-lapse stage move together with its restore.

## Before → after

| | Before (064a) | After (064g-1) |
|---|---|---|
| Order | Forward only: undecided < Hold < Pay < Abandon. Back or sideways was `ip_renewal.decision_order`; Abandon was final (`decision_closed`, outcome not open) | Any direction between Pay, Hold and Abandon (D-21a). `decision_order` is gone |
| Same decision again by a person | `decision_order` (other time), AlreadyWritten (same time) | No-op: AlreadyWritten `ip_renewal.decision_already_written`, nothing written (rules-engine: AlreadyRecorded) |
| Closed | Outcome not open (Paid, Paid other channel, Abandoned, Not payable, Cancelled) | `IpRenewalDecisionRules.IsDecisionClosed`: Paid or Paid other channel; dead (Not payable, Cancelled); the row's pipeline Lapsed; OR the right Closed with closed reason LAPSED (fail closed on either). Checked BEFORE any outcome write. Applies to closure, outcome and standing entries |
| Leaving Abandon | Impossible | Allowed until the lapse date: grace end, else due date, else (neither) closed. Both are office-local calendar dates (rules-engine), so the date has passed once its whole day has ended at local midnight in the office's IANA zone, DST days included (`IpOfficeLocalDate.HasPassed`, W5's clock; `LapseDatePassed`). After that: `decision_closed`. **No zone, or an invalid one: never closed on the lapse date**, coded and counted `ip_renewal.lapse_date_no_zone` (uac-r2 final ruling; see "Office-local lapse date") |
| Abandon → Pay | — | Outcome cleared (the period is open again), pipeline Instructed to pay |
| Abandon → Hold, Pay → Hold | Pay → Hold refused | Outcome On hold. Pipeline goes back to an undecided open period's value, which is **empty (null)**. W3 creates its row without `sprk_pipeline` (`IpRenewalPeriodWriter.CreateAsync`), and the column has no default (`Set-IpRenewalSchema.ps1`, `C 'sprk_pipeline' … ` with Default -1). Undecided/Hold → Hold leaves the pipeline untouched, as in 064a |
| Stamp | Closure: `ToStoredSecond(OccurredAt)`. Standing: `ToStoredSecond(clock)` | `IpRenewalDecisionKey.NextDecidedOn(nowUtc, priorDecidedOn)`: now to the second, or the prior + 1 s if that is not later. Closure: W5 recomputes it from `OccurredAt` and the row it re-reads under the lease (`IpRenewalDecisionRules.ClosureInstant`). It requires the engine record's `sprk_decidedon` to equal it; a mismatch is Unavailable `ip_renewal.changed`. Standing: W5 asks the record for it; the row takes the read-back record's, which must be strictly after the row's (else `decision_record_invalid`, counted) |
| Closure repeat | Row decided-on == payload's `OccurredAt` | Row decided-on == the payload record's `sprk_decidedon` (`IsClosureRepeat`) |
| Standing vs a person's decision | NothingToDecide `ip_renewal.no_standing_decision`, not counted; a person's Abandon was `decision_closed` | Coded skip `ip_renewal.standing_skip_user_decided`, Information log (ids and code) and counter `ip.renewal.standing_skip` (dimension `code`). In either direction, including a person's Abandon. Judged before the closed check |
| Standing leaving Abandon | `decision_closed` | Unchanged: the standing path never leaves Abandon (outcome Abandoned is `decision_closed` for it). Only a person does, through 410's route |
| Standing retries | Implicit (`attempt == 1`) | `IpRenewalDecisionRules.StandingMaxAttempts = 2`: one write plus one retry on a version mismatch, then Unavailable `changed` (W3 answers `standing_pending`) |
| W3 `after_abandon` | The prior period's outcome Abandoned | The prior period's CURRENT decision (`IpRenewalPeriodRules.IsCurrentlyAbandoned`): decision Abandon refuses; Pay or Hold does not, whatever the outcome; a row with no decision falls back to outcome Abandoned (fail closed). W3 now reads `sprk_decision` (read only) |
| Stage | Seam, adds nothing | Unchanged (see "No stage work") |

### Knock-ons of a reopened period (checked)
- **W3's one-open-period rule** (`IpRenewalPeriodRules.Decide`) and the **read model's last recorded period** (`IpRenewalHistory.LastRecordedPeriod`, `OpenPeriod`, used by `IpFactReadModel`) judge on the outcome.
- A reopened period has its outcome cleared, so it is open and not recorded with no code change. Period 5 is `PeriodNotOpen` until period 4 is paid, then it is created.
- Tests:
  - `AReopenedPeriod_IsOpenToW3AndTheHistory_SoTheNextPeriodWaitsForIt_AndIsNotAfterAbandon` (W5's stored row fed to W3 and the history);
  - `IpFactReadModelTests.Renewal_APeriodReopenedByLeavingAbandon_IsOpen_AndNotRecorded`.

## No stage work in 064g-1 (coordinator, uac-r2)
- An Abandon moves no stage today (`WillLapseStageMove` is still the 064a seam and returns no requests), so leaving Abandon has nothing to restore.
- 064g-1 adds no interim refusal and no `ip_renewal.stage_moved`.
- The Abandon-side move (`sprk_stagebeforelapse`, the seeded Will-lapse stage) and its restore land TOGETHER in **064g-2, with 064f**, so neither can exist without the other.
- **Pin (uac-r2):** `NoStageMoves_TheWillLapseSeamAddsNothing_OnAnAbandonOrOnLeavingIt`. `WillLapseStageMove(right)` is empty, and Abandon → Pay → Abandon → Hold write four transactions, each holding only the renewal's UpdateRequest. 064g-2 must change this pin.
- **Wording note:** the coordinator's condition says the seam "has no caller". It has one: `WriteUnderLeaseAsync` composes it into the Abandon's transaction (064a, pinned by `IpRenewalDecisionWriterCallerGuardTests`'s internal path). That call is kept. The pin instead proves the seam returns nothing and no transaction touches the right.
- **Pin (uac-r2):** `LeavingAbandon_NeverClearsPaid_APaidRowIsDecisionClosedBeforeAnyOutcomeWrite`. A row with decision Abandon and outcome Paid answers `decision_closed` to Pay and Hold, writes nothing, and keeps Paid.

## Office-local lapse date (fix on efbf6ca849; rules-engine, uac-r2 final ruling)
- **One shared helper:** `IpOfficeLocalDate.HasPassed(DateOnly date, DateTime nowUtc, string? zoneId)`. A date has passed when the office-local date of `nowUtc` is later than it: the day ends at local midnight, whatever its length (23 or 25 hours on a DST day). The zone must be a valid IANA id; null, blank, unknown or a Windows id (`Tokyo Standard Time`) is no zone, and `HasPassed` returns false. 064f's sweep reuses this helper.
- **No zone: never closed on the lapse date.** A move away from Abandon is then judged as before the lapse date (accepted), the verdict carries `LapseDateNoZone`, and W5 logs `[IP-RENEWAL-DECISION] ip_renewal.lapse_date_no_zone | RightId | RenewalId` (ids and code only) and counts `ip.renewal.lapse_date_no_zone` (`OntologyWriterTelemetry.RecordIpRenewalLapseDateNoZone`). Paid and Lapsed (pipeline or right) still close. Only a move away from Abandon with a lapse date is judged, so only it is counted. A row with neither grace end nor due date stays fail-closed (`decision_closed`), unchanged.
- **The zone column does not exist yet.** `sprk_iprenewal` has no zone column (`scripts/Set-IpRenewalSchema.ps1` has none; nothing in the code reads one). `IpRenewalDecisionRow.OfficeZoneId` is new, and `RowAsync` supplies null. Until rules task 405 lands, every W5 lapse-date judgement takes the no-zone path, so a person can always reverse an Abandon until Paid or Lapsed. No schema in this task.
- **Tests:**
  - `IpOfficeLocalDateTests`: Asia/Tokyo (east: the day ends at 15:00 UTC), America/New_York and America/Los_Angeles (west), the New York spring-forward (2026-03-08, ends 04:00 UTC) and fall-back (2026-11-01, ends 05:00 UTC) days, each on both sides of local midnight; null, blank, unknown and Windows ids never pass.
  - `IpRenewalStandingRulesTests.LeavingAbandon_ClosesAtTheOfficesLocalMidnight_…` (uac-r2's pair, zone America/New_York, grace end 2026-12-20): a reversal at 23:30 local (04:30 UTC the next day, which a UTC reading would close) is accepted (must not fire); one at 00:00:30 local is refused (must fire). Grace end, else due date, else fail closed.
  - `IpRenewalStandingRulesTests.LeavingAbandon_WithNoUsableZone_IsNeverClosedOnTheLapseDate_AndSaysSo` (null, blank, unknown, Windows id): written a year after the grace end, `LapseDateNoZone` set; Paid still closes.
  - `IpRenewalDecisionWriterTests.LeavingAbandon_WithNoOfficeZone_NeverClosesOnTheLapseDate_AndIsCodedAndCounted`: through W5, half a year after the grace end, Pay is written; the counter goes up once and the log names the code and the renewal; a Hold (not leaving Abandon) is not counted; a Lapsed pipeline still closes.
- **Binding for rules task 405 (relay to rules-engine-r1):**
  - 405 stores the office's IANA zone id on the renewal row (through `FromIntent`), and W5 reads it here (`RowAsync` → `IpRenewalDecisionRow.OfficeZoneId`; the column joins `RowColumns`). When it lands, the no-zone path is taken only for rows still missing a zone.
  - The zone id must come from trusted app-only data: the office record, or the engine's own data, read app-only. Never from the caller, and never from a value a user can edit.
  - The column, when added to the row, is writer-only and mapping-protected (the same treatment as W5's columns: the generic update paths refuse it, field mapping cannot fill it, and `IpRenewalW5ColumnGuardTests` pins who may name it).

## Bindings for rules task 410 (relay to rules-engine-r1)
- **The stamp (contract change).** 410 reads the row's `sprk_decision` and `sprk_decidedon` (as already bound) and stamps its record's `sprk_decidedon` with `IpRenewalDecisionKey.NextDecidedOn(its now, row decided-on)`. It may pass either its raw now or that instant as `OccurredAt`. W5 recomputes `NextDecidedOn(OccurredAt, row decided-on)` from the row it re-reads under the lease, and requires the record's value to equal it. Otherwise it answers Unavailable `ip_renewal.changed` (the row moved; re-read and re-key).
- **`changed` → `decision_stale`.** On 410's user route, W5's Unavailable `ip_renewal.changed` maps to the final `ip_renewal.decision_stale`; the standing path retries instead. No IP route maps it: the mapping lives in engine code, so it is NOTED here only. W5 still answers `changed`.
- **Same decision again:** a no-op on the engine side (AlreadyRecorded, no record). If one reaches W5 anyway, W5 answers AlreadyWritten and writes nothing.
- **The caller's Write on the RIGHT** (#4414, agreed by uac-r2; coordinator 2026-12-21):
  - 410's route checks it, as the caller, on EVERY move away from Abandon (Abandon → Pay, Abandon → Hold), starting now, before 064g-2's restore exists.
  - Its refusal is the same NFR-01 answer as the renewal check: one coded answer that names no right.
  - It is ONE check, on the route. W5 keeps no principal; `ForClosure` and `RecordClosureDecisionAsync` keep their signatures.
  - The standing path can never reverse a person's Abandon (the standing skip above). 064c checks Write on every right it affects.
- **W5's closure factory stays IL-pinned to 410's route alone.** The existing pin still holds: `IpRenewalDecisionWriterCallerGuardTests` (allowed callers of `RecordClosureDecisionAsync` and `IpRenewalDecisionInput.ForClosure` are EMPTY until 410 adds its route under uac-r2 review). It is unchanged by this task and passes in the full ArchTests run below.
- **`decision_closed` grows.** It now also answers for pipeline Lapsed, a right Closed with reason LAPSED, and a move away from Abandon after the lapse date. All final.

## Bindings for 064f
Added to `ip-will-lapse-sweep-design.md`, section "Bindings from task 064g-1":
- the sweep race (same lease, re-read, current decision still Abandon at the paired decided-on, version-conditional write, `skip.reversed` test);
- the merge condition (064g-2 lands before or with 064f);
- why the grace-end close in W5 always precedes the sweep's lapse (both use `IpOfficeLocalDate.HasPassed`);
- no zone or an invalid one: the sweep never lapses, a coded, counted skip mirroring `lapse_date_no_zone`.

## Codes

| Code | Kind | Where |
|---|---|---|
| `ip_renewal.decision_closed` | final | widened (see above) |
| `ip_renewal.decision_already_written` | not an error | also the same-decision no-op |
| `ip_renewal.changed` | retryable | also a closure record not stamped at `NextDecidedOn` |
| `ip_renewal.standing_skip_user_decided` | not an error, counted | new: `IpRenewalDecisionRules.StandingSkipUserDecidedCode`, counter `ip.renewal.standing_skip` |
| `ip_renewal.lapse_date_no_zone` | not an error, counted | new: `IpRenewalDecisionRules.LapseDateNoZoneCode`, counter `ip.renewal.lapse_date_no_zone`, verdict flag `LapseDateNoZone` |
| `ip_renewal.decision_order` | removed | `IpRenewalDecisionRules.DecisionOrderCode` deleted |

## Changed W5 types and signatures (rules tasks 405 and 410 call these)
- **New:** `IpRenewalDecisionKey.NextDecidedOn(DateTime nowUtc, DateTime? priorDecidedOn) → DateTime` (UTC, to the second).
- **New:** `IpRenewalDecisionRules.ClosureInstant(IpRenewalDecisionInput, IpRenewalDecisionRow) → DateTime`; `IsDecisionClosed(IpRenewalDecisionRow)`; `IsAbandoned(IpRenewalDecisionRow)`; `LapseDatePassed(IpRenewalDecisionRow, DateTime nowUtc)`; constants `PipelineLapsed`, `StandingSkipUserDecidedCode`, `StandingMaxAttempts`.
- **Changed:** `IpRenewalDecisionRules.Decide(input, row, decider)` → `Decide(input, row, decider, DateTime nowUtc)` (first `DateOnly todayUtc` at a1cc000998; `DateTime nowUtc` from the office-local fix).
- **New (office-local fix):** `IpOfficeLocalDate` (`HasPassed(DateOnly, DateTime, string?)`, `HasZone(string?)`, `ZoneOf(string?)`); `IpRenewalDecisionRow.OfficeZoneId` (`string?`); `IpRenewalDecisionVerdict.LapseDateNoZone` (`bool`, init); `IpRenewalDecisionRules.LapseDateNoZoneCode`; `OntologyWriterTelemetry.RecordIpRenewalLapseDateNoZone(string)`.
- **Changed:** `IpRenewalDecisionRow` gains `Pipeline` (long?) and `RightLapsed` (bool).
- **Removed:** `IpRenewalDecisionRules.DecisionOrderCode`.
- **New:** `IpRenewalDecisionWriter.LapsedClosedReasonCode` ("LAPSED").
- W3: `IpRenewalRow` gains `Decision` (long?, read only); new `IpRenewalPeriodRules.IsCurrentlyAbandoned(IpRenewalRow)`.
- Telemetry: `OntologyWriterTelemetry.RecordIpRenewalStandingSkip(string code)`.
- **Unchanged:** `IpRenewalDecisionInput.ForClosure/ForOutcome/ForStanding`, `RecordClosureDecisionAsync`, `RecordOutcomeAsync`, `RecordStandingDecisionAsync`, the key formats, `EngineKeyOf/EngineRecordIdOf/StandingKeyOf/StandingRecordIdOf`, `*RecordIdOfFacts`, the action codes, `IpRenewalWriteResult`.

## Files
- `src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/IpRenewalDecisionKey.cs`: `NextDecidedOn`.
- `…/IpRenewalDecisionRules.cs`: the D-21a rules, the closed and lapse-date checks, the instant, the standing skip and cap; the Rank order removed.
- `…/IpRenewalDecisionWriter.cs`:
  - reads the pipeline, and the right's lifecycle and closed reason (closed-reason code `sprk_code` on `sprk_ipclosedreason_ref`);
  - the standing stamp via `NextDecidedOn`;
  - the closure record-instant check;
  - the skip log and counter;
  - the cap constant.
- `…/IpRenewalPeriodRules.cs`, `…/IpRenewalPeriodWriter.cs`: W3 reads `sprk_decision`; `after_abandon` on the current decision.
- `…/IpOfficeLocalDate.cs` (new, office-local fix): the one office-local date judgement.
- `src/server/api/Sprk.Bff.Api/Telemetry/OntologyWriterTelemetry.cs`: the `ip.renewal.standing_skip` and `ip.renewal.lapse_date_no_zone` counters.
- `tests/Spaarke.ArchTests/IpRenewalW5ColumnGuardTests.cs`: W3 may name `sprk_decision` (a read). What W3 writes stays pinned by `IpRenewalPeriodWriterCallerGuardTests`.
- Tests:
  - `tests/integration/data-mutation/Ip/IpRenewalDecisionWriterTests.Changes.cs` (new);
  - `IpRenewalDecisionWriterTests.cs` and `.Standing.cs` (the 064a order tests rewritten for D-21a; the engine record double stamps `NextDecidedOn`, as 410 will);
  - `tests/unit/domain/Ip/IpRenewalStandingRulesTests.cs`;
  - `tests/unit/domain/Ip/IpOfficeLocalDateTests.cs` (new, office-local fix);
  - `tests/unit/domain/Ip/IpFactReadModelTests.cs`.

## Verification
Run on `ip-r1/task-064g` (working tree before commit, 2026-12-21).

| Check | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | 0 warnings, 0 errors |
| `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "~Ip\|~DecisionRecordWriter\|~OntologyWriter"` | 11,556 passed, 0 failed, 10 skipped |
| `~IpRenewal\|~IpFactReadModel\|~IpFactSource` | 515 passed, 0 failed. The baseline at 72b6de3d75 was 479 |
| `dotnet test tests/Spaarke.ArchTests` (full) | 3,856 passed, 0 failed (includes the unchanged closure-factory pin) |
| `dotnet format whitespace --folder --verify-no-changes --include <changed .cs>` | no findings |
| Publish size | not re-measured: source only, no package, a few KB |

**Office-local fix** (on efbf6ca849, 2026-12-21): BFF build 0 warnings, 0 errors; the brief's filter 11,575 passed, 0 failed, 10 skipped; `~IpRenewal|~IpFactReadModel|~IpOfficeLocalDate` 483 passed; full ArchTests 3,856 passed, 0 failed; `dotnet format whitespace` on the changed files has no WHITESPACE findings (ENDOFLINE only, from the LF working copy under autocrlf, as on the untouched files). Fail-before: M17 (the UTC date, the old judgement) and M18 (no zone closes, the old fail-closed behaviour) are the pre-fix code; the new tests fail on both.

**Fail-before.** The 064a tests that pinned the forward-only order (`PayThenAbandonThenPay_IsDecisionClosed`, `HoldThenPay…_AreRefused`, `ASecondPayWithOtherContent_IsRefused…`, the `Orders` theory) were rewritten for D-21a. Each new behaviour is proven failing-before by the mutant that restores the old code (M1, M2, M3, M11, M13, M16 are the 064a behaviours).

### Mutants
Each mutant was applied alone, then the suite was run and the file restored; the script is `mutants.py` in the session scratchpad. Suite: unit `~IpRenewal|~IpFactReadModel`, 464 tests. All 16 were killed.

| # | Mutant | Failed | Killed by (among others) |
|---|---|---|---|
| M1 | order: an Abandoned outcome closes again (the 064a rule) | 10 | `EveryChange_IsWritten_WithItsOwnRecord`, `AClosureDecision_ChangesInAnyDirection_UntilPaid` |
| M2 | order: the same decision again is written | 4 | `TheSameDecisionAgain_IsANoOp_…` |
| M3 | stamp: no +1 s increment | 6 | `PayHoldPayHold_WithinOneSecond_…` (the uac-r2 must-fire) |
| M4 | the grace-end close removed | 4 | `LeavingAbandon_AfterTheGraceEnd_IsDecisionClosed`, `WithNoGraceEnd_…` |
| M5 | Paid not closed before the outcome write | 11 | `LeavingAbandon_NeverClearsPaid_…` (uac-r2 pin) |
| M6 | right Closed/LAPSED ignored | 3 | `APaidOrLapsedPeriod_IsDecisionClosed_…` |
| M7 | pipeline Lapsed ignored | 2 | same, and `TheVerdict(a lapsed pipeline)` |
| M8 | standing skip removed (re-decides a person's) | 4 | `AStandingPay_MayBecomeAnyUserDecision_…`, `TheVerdict` |
| M9 | standing skip not counted | 1 | `AStandingPay_MayBecomeAnyUserDecision_…` |
| M10 | standing retries cap raised to 3 | 1 | `TheStandingRetries_AreCapped_…` |
| M11 | W3 `after_abandon` on any past Abandon (outcome) | 1 | `W3sAfterAbandon_JudgesThePriorPeriodsCurrentDecision_…` |
| M12 | closure record instant not checked | 1 | `ARecordNotStampedAtTheInstantW5Recomputes_…` |
| M13 | repeat compares the payload's time (the 064a rule) | 1 | `ARetriedClosure_WhoseInstantWasBumped_…` |
| M14 | leaving Abandon keeps the outcome | 3 | `AReopenedPeriod_IsOpenToW3AndTheHistory_…` |
| M15 | Hold leaves the pipeline | 2 | `EveryChange_IsWritten_WithItsOwnRecord` |
| M16 | standing stamp not strictly later | 1 | `TheStandingPath_StampsStrictlyAfterTheRow_…` |

**Office-local fix** (suite now also `~IpOfficeLocalDate`, 483 tests). M4 was re-run on its new anchor. All 8 were killed.

| # | Mutant | Failed | Killed by (among others) |
|---|---|---|---|
| M4 | the lapse-date close removed (re-run) | 2 | `LeavingAbandon_ClosesAtTheOfficesLocalMidnight_…` (the must-fire half) |
| M17 | the zone conversion dropped (the UTC date decides) | 6 | `ADatePasses_AtTheOfficesLocalMidnight` (Tokyo, the New York 23:30 must-not-fire, DST), `LeavingAbandon_ClosesAtTheOfficesLocalMidnight_…` |
| M18 | no zone closes (`HasPassed` true without a zone) | 15 | `WithNoUsableZone_NoDateEverPasses`, `LeavingAbandon_WithNoUsableZone_…`, `LeavingAbandon_WithNoOfficeZone_…` |
| M19 | no zone not counted | 1 | `LeavingAbandon_WithNoOfficeZone_…_AndIsCodedAndCounted` |
| M20 | the no-zone flag never set | 5 | `LeavingAbandon_WithNoUsableZone_…`, `LeavingAbandon_WithNoOfficeZone_…` |
| M21 | a Windows id accepted as a zone | 2 | `WithNoUsableZone_NoDateEverPasses("Tokyo Standard Time")` |
| M22 | stage pin (a): `WillLapseStageMove` returns an operation (an update of the right) | 11 | `NoStageMoves_TheWillLapseSeamAddsNothing_…` (the pin) |
| M23 | stage pin (b): the Abandon transaction carries an operation on `sprk_ipright`, bypassing the seam | 11 | `NoStageMoves_TheWillLapseSeamAddsNothing_…` (the pin) |

**Stage pin, both cases confirmed (uac-r2).** The pin already failed on (a), via `WillLapseStageMove(Right).Should().BeEmpty()`. For (b) it now also asserts that no request in any transaction targets `sprk_ipright` (by its `Target`, Entity or EntityReference), as well as the single renewal UpdateRequest. `TheStagePin_Fires_WhenTheSeamReturnsAnOperation_OrTheTransactionTargetsTheRight` is its must-fire and must-not-fire control for the target detection.

**Not in 064g-1** (064g-2): the right-Write check (410's route, not W5) and `stage_moved` have no code here, so no mutant.

## Known limits and open points
- **No zone until 405.** The row has no office zone column yet, so W5 never closes a move away from Abandon on the lapse date today: every such judgement is counted `ip_renewal.lapse_date_no_zone`, and only Paid or Lapsed close. This is the ruled fail-safe side (uac-r2 final ruling), not a defect; it ends row by row as 405 stores zones.
- **A right Closed for another reason** (abandoned, withdrawn) does not close the decision here. Only LAPSED does, as briefed. If the right is inactive (statecode), the row is already `not_found`.
- **A standing DO_NOT_RENEW is never reversed by the standing path** (still `decision_closed` for it). A changed instruction is re-judged only by 064c's typed path, which checks Write on every right (uac-r2 064a review 2b).
- 064g-2: `sprk_stagebeforelapse` (writer-only, mapping-protected, pinned), the Will-lapse stage move, the restore under the right-Write check, `ip_renewal.stage_moved`, and the blank-column refusal.
