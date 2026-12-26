# Task 064a: W5 core (notes)

Branch `ip-r1/task-064`, from ce32fc3b29. Built against `task-064-notes.md` (shape, uac-r2 AGREE U1-U8, rules-engine R1-R9, owner decisions of 2026-12-19 and 2026-12-20, §10), `ip-will-lapse-sweep-design.md` (O-2) and `task-063-notes.md` (W3).

## The standing path (uac-r2 ruling on the 064a stop point: option (b), 2026-12-20)

Phase 1 stopped at the standing path: the single-transaction shape needed the ontology writer's role to update `sprk_iprenewal`. uac-r2 ruled **option (b)**: the writer's grant and its guards stay exactly as they are; the record is written first, alone, by the record writer, and the row afterwards by the application. Built from ad1061ebe8.

**Flow** (`IpRenewalDecisionWriter.WriteUnderLeaseAsync`, standing entry; all inside W5's one pinned Dataverse writer, under the right's lease):

1. Trusted row (as for every entry).
2. The decision is DERIVED from stored data read as the application (`StandingDecisionOf`): scope (right over family; Off refuses `ip_renewal.scope_off`, Monitor only decides nothing), then the instruction right, procedural parent, family, applied from its from-period. Only PAY_AUTO and DO_NOT_RENEW decide; ASK, PAID_OTHER_CHANNEL (O2), none, or below the from-period: `NotDecided` `ip_renewal.no_standing_decision`, nothing written.
3. The row is judged BEFORE any record (`DecideStanding`): its own decision again: AlreadyWritten; a user's decision stands: NotDecided; a closed period: NotDecided `decision_closed`; backwards: `decision_order`. So a period that needs nothing gets no record.
4. The keyed record FIRST, as the record writer (`DecisionRecordWriter.WriteIpRenewalDecisionAsync`, through a delegate wired in `IpModule`): id `DecisionRecordIdOf(KeyIdOf(StandingKeyOf(renewal, priorDecision, priorDecidedOn, decision)))` (the transition part since the fix round, F1). Idempotent: a repeat finds its record (same hash) or the taken id answers AlreadyRecorded; no second record.
5. **Condition 1.** The record is READ BACK at the id W5 recomputes and checked exactly as any record (`StandingRecordProblem`, the closure check's shared core): the id, created by the record writer, not on anyone's behalf, regarding the right, the code `StandingActionCodeOf(decision)`. The write's own answer is never trusted (a timed-out create that landed passes; a fault with no record is Unavailable). No shortcut: the standing path has no other route to the row.
6. The row update as the application, `IfRowVersionMatches`. A mismatch is re-read and judged once more (condition 3's "after a retry"); a second one is Unavailable `ip_renewal.changed`.

Columns: decision, actor Standing instruction, decided-by cleared, decided-on (W5's clock), reason cleared. PAY_AUTO: pipeline Instructed to pay, outcome untouched (O1: paid only on evidence). DO_NOT_RENEW: outcome Abandoned, pipeline Abandoned, the Will-lapse seam.

**"A confirmer" (condition 1) — interpretation, please confirm.** A standing record has no person (U3: nobody asked; `ConfirmedByUserId` Guid.Empty, no requester). So the standing check requires the record to name NO confirmer; a record naming a person fails. This is the strict counterpart of the closure check (which requires one). If uac-r2 meant an automated confirmer value, the check is one line in `RecordFactsProblem`.

### Condition 2: the resume mechanism

**W3's post-commit hand-off.** `IpRenewalPeriodWriter.WriteAsync` = `WritePeriodAsync` (W3's own write, under its lease) then `HandOffStandingAsync` (after the lease is released) for Written, Updated and AlreadyWritten. If the standing path is Unavailable, W3 answers **Unavailable `ip_renewal.standing_pending`**, so the engine retries the period (it retries every W3 Unavailable). The re-send is AlreadyWritten for W3; its hand-off re-runs the standing path, which finds the record at the keyed id and finishes the row. A process crash after the record is the same case: the engine never got a result and re-sends. W3 does not have to run again "naturally" (an instruction change triggers no engine recalculation): `standing_pending` is what makes it run again. No separate bounded resume was added.

Known limit: a W3 row written before this change, or a right whose instruction changes after its periods were written, gets no standing decision until the engine next sends that period (064c's instruction-change hand-off is the planned trigger).

Tests: `IpRenewalPeriodWriterTests.Standing.cs` (`ACrashAfterTheRecord_IsStandingPending_AndTheEnginesReSendFinishesIt_WithNoSecondRecord_ThenARepeatWritesNothing`), `IpRenewalDecisionWriterTests.Standing.cs` (`ACrashAfterTheRecord_FinishesOnTheNextTrigger_WithNoSecondRecord_AndARepeatIsIdempotent`), `DecisionRecordWriterIpRenewalTests.ASecondCall_FindsTheFirstRecord_EvenWithMovedDates_AndCreatesNothing`.

### Condition 3: a record whose row is refused

After the record exists, every refusal or Unavailable (`changed` after the retry, `decision_closed`, `scope_off`, a later re-derivation that differs, a fault) logs Warning **`ip_renewal.standing_record_unapplied`** with the record id, renewal id, outcome and code (ids and codes only, ADR-015), and increments **`ip.renewal.standing_record_unapplied`** (dimension `code`) on the ontology-writer meter. The record stays (append-only); the row's stored outcome is the only source of truth. Test: `ARefusedStandingWrite_LogsACodedCountedWarning_AndLeavesARecord064fIgnores` (three causes): the row is not Abandoned and undecided, so 064f's selection (trusted rows with outcome Abandoned, THEN the record at the recomputed id) never pairs them; `TheSweepRule_LapsesOnlyARowAndARecordTogether` is the control.

### Condition 4: no keyed record is reused

**Refuse, and (since the fix round, F1) a per-transition key.** The order rule below stays. The key also names the transition (the row's prior decision and decided-on), so a record of an attempt that never reached the row is not reused for a later transition (see "Fix round"). Every entry only moves a row's decision forward: undecided < Hold < Pay < Abandon (`Rank`). Backwards or sideways is Refused `ip_renewal.decision_order`.
- Pay → Abandon → Pay: `decision_closed` (Abandon closes the outcome).
- Pay → Hold, Hold → Hold (other content), Pay → Pay (other content): `decision_order`. HOLD sets outcome On hold, which is open, so without the rule Hold → Pay → Hold would reuse the first Hold's record with an out-of-date decider and time; the rule refuses it.
- Hold → Pay and Pay → Abandon stay allowed (O8).
- A standing Pay may become a user Abandon; a user Pay or Hold after it is `decision_order`. A standing decision never overrides a user's.
- Consequence for rules task 410: a user cannot go back from Pay to Hold on one period. If the owner wants that, the key needs an occurrence part instead (410 and IP together).

Tests: `PayThenAbandonThenPay_IsDecisionClosed`, `HoldThenPay_IsWritten_ButPayThenHoldAndHoldPayHold_AreRefused_SoNoRecordIsReused`, `ASecondPayWithOtherContent_IsRefused_NotRewrittenFromTheFirstPaysRecord`, `AStandingPay_MayBecomeAUserAbandon_ButNotAUserPayOrHold_*`, rules theory `AClosureDecision_OnlyMovesForward_SoNoKeyedRecordIsReused`.

### Naming deviation

The plan named `BuildIpRenewalDecisionAsync` / `CommitIpRenewalDecisionAsync` (the close path's build/commit pair). Under option (b) there is no shared transaction to commit, so it is ONE entry, `DecisionRecordWriter.WriteIpRenewalDecisionAsync(IpRenewalDecisionRecordRequest, ct)`, modelled on the family-wizard entry (record alone, keyed id, shared `CreateAsync`). `IpCloseWriterCallSiteGuardTests` is unchanged (still one `CreateRequest`, in `CommitIpCloseAsync`; no IP file names the writer client). Pinned: only `IpModule.AddIpModule` (the W5 factory) references it.

### Codes (proposal, to agree with rules-engine)

| Code | Where |
|---|---|
| `ip-renewal-pay` | catalog: a standing PAY_AUTO's record AND the engine's PAY record (the keys differ by prefix, so the ids never collide) |
| `ip-renewal-abandon` | catalog: the engine's ABANDON record only |
| `ip-renewal-hold` | catalog: the engine's HOLD record only (was a literal until the catalog commit) |
| `ip-renewal-do-not-renew` | catalog: a standing DO_NOT_RENEW's record only (was `ip-renewal-abandon` until the catalog commit) |
| `ip_renewal.scope_off`, `.no_standing_decision`, `.decision_order`, `.standing_record_unapplied` | W5 |
| `ip_renewal.standing_pending` | W3 (retryable) |

### Record content

Facts: renewal id, right id, period number, standing decision, instruction source (RIGHT, PARENT, FAMILY), due date, grace end (yyyy-MM-dd); outcome "Instructed to pay" / "Abandoned"; decider "automated: standing renewal instruction"; class Routine; subject the right, core the family. The hash covers code, renewal, right, period and decision, NOT the dates, so a resume after W3 moved a date finds the first record (the record states the dates as decided). Since the fix round the facts also state `priorDecision` (NONE, HOLD, PAY, ABANDON) and `priorDecidedOn` (UTC to the second, or null), which the key is made from; a resume reads the same unchanged row, so the same key. **Office zone: not included** (rules task 405 has not added it; neither the intent nor `sprk_iprenewal` carries one).

## Fix round (uac-r2 reviews 1 and 2 of the 064a head, 2026-12-21)

One fix head for both reviews.

**Review 1**
- **F4, instruction columns writer-only.** `sprk_renewalinstruction`, `sprk_renewalinstructionfromperiod` and `sprk_renewalscope` (`IpRenewalDecisionWriter.InstructionColumns`) are writer-only and mapping-protected on `sprk_ipfamily` and `sprk_ipright` (`RecordTableRules.Ip.cs`).
  - No BFF code path writes them today (`IpFactSource` only reads them), so nothing had to be widened.
  - The native model-driven main forms do expose them: family `{7aaa0003…}`, right `{b1f27f03…}`, placed by `scripts/Deploy-IpMatterManagementUi.ps1`. Those are native writes the registry cannot see; 064c's field security closes them.
  - `sprk_renewalinstructionsetby` / `sprk_renewalinstructionseton` were not made writer-only (not asked). Follow-up for 064c.
  - Pins: `IpRenewalInstructionColumnsWriterOnlyTests` (the playbook UpdateRecord node is refused with `ChangedOnlyByItsWriterColumnReasonCode`, set and cleared; a mapping push rule is refused; other columns and other tables are not) and ArchTest `IpRenewalW5ColumnGuardTests.TheInstructionColumnsAreWriterOnlyAndMappingProtected`.
- **K, construction pin.** `IpRenewalWriterConstructionGuardTests`: the only IL reference to `IpRenewalDecisionWriter::.ctor` and `IpRenewalPeriodWriter::.ctor` is a `newobj` in `IpModule.AddIpModule` (its DI factory lambdas). W3 is now registered through a factory for that reason. Must-fire: a forged W5 (direct and in a lambda) and a second W3; must-not-fire: the allowed site and a name-only lookalike. Not covered: reflection, `ActivatorUtilities`, type-based DI registration.

**Review 2**
- **F1, the key names the transition.** New key format (the one helper, `IpRenewalDecisionKey`):
  - engine (rules task 410): `rules-renewal-dr-sprk_iprenewal-{renewalId:D}-{PRIOR}-{STAMP}-{PAY|ABANDON|HOLD}`
  - standing: `ip-renewal-dr-sprk_iprenewal-{renewalId:D}-{PRIOR}-{STAMP}-{PAY_AUTO|DO_NOT_RENEW}`
  - `{PRIOR}` = the row's `sprk_decision` before this write: `NONE` (null or Undecided), `HOLD`, `PAY`, `ABANDON`, or `OPT{value}` for any other option value.
  - `{STAMP}` = the row's `sprk_decidedon` before this write, UTC, truncated to the second, `yyyyMMddTHHmmssZ`; `0` when empty.
  - Example: `rules-renewal-dr-sprk_iprenewal-06400000-0000-4000-8000-000000000041-PAY-20260503T081542Z-ABANDON`.
  - Id = `DecisionRecordWriter.DecisionRecordIdOf(KeyIdOf(key))`, unchanged.
  - `IpRenewalDecisionRecordRequest` gains `PriorDecision` / `PriorDecidedOn` (init); the record writer recomputes the same key, and the standing record's facts state `priorDecision` / `priorDecidedOn`.
  - Signatures: `EngineKeyOf/EngineRecordIdOf/StandingKeyOf/StandingRecordIdOf(Guid renewalId, long? priorDecision, DateTime? priorDecidedOn, string decision)`.
  - A closure retry that already landed is answered AlreadyWritten BEFORE the recomputed-id check (`IsClosureRepeat`: same decision, actor User, decided-on to the second, and the record at the payload's id is a valid engine record of this decision naming the row's decider); otherwise the normal check answers.
  - Probe kept as must-fire: `F1_AnAbortedDoNotRenewRecord_IsNotReused_WhenDoNotRenewComesBackAfterAPay_TheNewRecordCarriesTheCurrentDates` (three records, the last with the current dates).
- **F4, to the second.** `IpRenewalDecisionKey.ToStoredSecond` truncates decided-on before the compare and the write (closure and standing). The test double stores date-times the same way (`StoredAsDataverse`). Must-fire: `F4_ARetriedClosure_WithASubSecondTime_IsAlreadyWritten_NotDecisionOrder`, `F4_AStoredTruncatedValue_MatchesTheEnginesSubSecondTime`.
- **K, one mismatch detector.** `DataverseConcurrencyFault.IsVersionMismatch` delegates to `DataverseServiceClientImpl.IsRowVersionMismatch`. The W3 and W5 doubles throw `MapTransactionFailure` of an `ExecuteTransactionFault` whose inner fault carries the code (the production shape).
- **K, lease renewed before each write.** `WriteUnderLeaseAsync` takes the lease token and renews the lease (`IScheduledJobLease.RenewAsync`) before the record write and before the row write. Not held → Unavailable `ip_renewal.lease_lost` (counted as unapplied if the record exists). Every row write stays `IfRowVersionMatches`.
- **K, fault after the record counted.** The identity lookup and the read-back are inside the try. Any fault after the record write was attempted is Unavailable and goes through `Unapplied` (Warning + counter).

**Verification (fix round)**
- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 warnings, 0 errors.
- Ip unit (`FullyQualifiedName~Ip`): 10,967 passed, 0 failed, 10 skipped. The one failure on the first run was the exact-set registry pin in `RecordCreationServiceIpNumberSeamTests`; it now names the instruction columns.
- Decision Record + concurrency tests: 1,046 passed, 0 failed, 1 skipped.
- Full ArchTests: 3,854 passed, 0 failed.
- `dotnet format whitespace --verify-no-changes` on the changed files reports only ENDOFLINE (LF working copies on Windows), the same as for untouched files. Nothing else.
- Mutations (each applied alone, the suite run, the file restored), all killed:

| Mutant | Killed by |
|---|---|
| F1a: transition dropped from the key | 7 tests, incl. the F1 probe and the stale-closure test |
| F1b: stamp dropped | 3 key/rules tests |
| F4a: no truncation in the helper | 2 |
| F4b: closure compare not truncated | 1 (retried sub-second closure) |
| F4c: repeat check skipped | 2 |
| F4d: repeat ignores the decider | 1 |
| L1: lease never renewed | 3 lease tests |
| L2: no renew before the row | 2 |
| K5: fault after the record not counted | 2 |
| KF: mismatch detector broken | 7 |
| C1 / C2: instruction columns dropped from the family's writer-only set / the right's mapping-protected set | 9 / 3 |
| N1 / N2: a second W5 / W3 construction | the construction ArchTest |

**Catalog codes (rules-engine-r1 request, coordinator agreed, 2026-12-21)**
- One catalog entry per decision: `IpRenewalPayCode` (`ip-renewal-pay`, PAY and PAY_AUTO), `IpRenewalAbandonCode` (`ip-renewal-abandon`, a user's ABANDON), `IpRenewalHoldCode` (`ip-renewal-hold`, a user's HOLD; the literal is gone), `IpRenewalDoNotRenewCode` (`ip-renewal-do-not-renew`, a standing DO_NOT_RENEW).
- The engine key stays PAY|ABANDON|HOLD. The key's transition parts and the hash formula are unchanged; a DO_NOT_RENEW record's hash input now carries its new code.
- W5's record check expects each kind's own code: `W5AcceptsACode_OnlyForItsOwnDecisionAndActor` (5 kinds x 4 codes, both directions), `AnEngineAbandonRecord_CarryingTheStandingDoNotRenewCode_IsRefused`, and the standing rule's bad-record list (a DO_NOT_RENEW record with the abandon code).
- Pins: `TheRenewalCodes_AreInNoOtherCatalogSet`, `TheHash_IsTheCanonicalJsonOfCodeRenewalRightPeriodAndDecision`, ArchTest `IpRenewalActionCodeGuardTests` (only the catalog and `EngineActionCodeOf`/`StandingActionCodeOf` load a renewal code; must-fire direct and in a lambda, must-not-fire on the `ip-renewal-dr-` prefix).
- Mutants killed: the code check dropped from `RecordFactsProblem`; DO_NOT_RENEW mapped back to the abandon code; a renewal code loaded outside the allowed methods.
- Verification: build 0/0; Ip + Decision Record + catalog tests 11,916 passed, 0 failed, 10 skipped; full ArchTests 3,856 passed, 0 failed. Mutants: code check dropped (19 failures), DO_NOT_RENEW mapped to abandon (6), a code loaded elsewhere (the guard).

**uac-r2 scoped check of 5785d7d1fd and 815e5a1d1e (2026-12-21)**
- **F3:** the real writer's key and facts are now tested (`DecisionRecordWriterIpRenewalTests.ARecordAfterAPriorDecision_IsKeyedOnIt_AndItsFactsStateIt_AndRebuildItsId`, `ARecordWithNoPrior_StatesNone_AndRebuildsItsId`): id = `StandingRecordIdOf(R, Pay, t, DNR)` and not the no-prior id; facts `priorDecision`="PAY", `priorDecidedOn`="…T09:30:05Z".
- **F4 race:** a genuine engine record keyed before the row moved (facts check passes, its facts rebuild the payload id for this renewal, but it is not at the recomputed id) is Unavailable `ip_renewal.changed`, so the engine re-reads and re-keys. A record that fails the facts check, names another transition in its facts, belongs to another renewal, or has no transition facts stays `decision_record_invalid` (`F4_AClosureRace_…`, `F4_ARecordAtAStaleIdThatFailsTheFactsCheck_…`).
- **Repeat fixed:** `IsClosureRepeat` (via `IsThisRenewalsEngineRecord`) rebuilds `EngineRecordIdOfFacts(input.RenewalId, …)` and requires the payload id (`ARepeat_FromAnotherRenewalsRecord_IsNotAlreadyWritten`, uac-r2's probe).
- **One instant:** the standing path reads the clock once per attempt, stored to the second, and passes it to the record; the row's decided-on is then the READ-BACK record's (on a resume the existing record's). A standing record with no decided-on is refused and counted. 064f pairs on equal decided-on (sweep design amended).
- **One facts helper:** `IpRenewalDecisionKey.PriorDecidedOnFact` writes the fact stamp (`yyyy-MM-ddTHH:mm:ssZ`); `EngineRecordIdOfFacts` / `StandingRecordIdOfFacts` rebuild the id (key stamp `yyyyMMddTHHmmssZ`); W5 reads the facts with `IpRenewalDecisionRules.TransitionFactsOf`. Round-trip pinned for engine and standing records; unreadable facts rebuild no id.
- **Accepted limit:** a retry from the same prior state reuses its aborted record even if W3 moved the due date in between; 064f's date check skips it, counted.
- Verification: build 0/0; Ip + Decision Record + catalog tests 11,940 passed, 0 failed, 10 skipped; full ArchTests 3,856 passed, 0 failed. Mutants killed: F3a writer key ignores the prior (1), F3b prior left out of the facts (2), F4 race answered as forgery (2), row decided-on not the record's (1), record asked for a second clock reading (1), repeat ignores the record's facts (5).

**Known consequences (relayed)**
- Rules task 410 must read the row's decision and decided-on before deciding and pass them to `EngineKeyOf`.
- 064f can no longer recompute the id from the row alone (it holds the new decision); see `ip-will-lapse-sweep-design.md` §3 (amended).

## Files

| File | What |
|---|---|
| `Services/Dataverse/DataverseConcurrencyFault.cs` (new) | The one ConcurrencyVersionMismatch detector (U6), moved from `DecisionRecordWriter`'s private helper; `DecisionRecordWriter` now calls it |
| `Services/Ip/Renewals/IpRenewalPeriodWriter.cs`, `IpRenewalPeriodRules.cs` | W3: `versionnumber` read, update `IfRowVersionMatches` (mismatch: Unavailable `ip_renewal.changed`); `ip_renewal.after_abandon` (final) |
| `Services/Ip/Renewals/IpRenewalDecisionKey.cs` (new) | THE keyed-id helper: `rules-renewal-dr-sprk_iprenewal-{renewalId}-{PAY\|ABANDON\|HOLD}` (user decisions, the engine's keyed entry) and `ip-renewal-dr-sprk_iprenewal-{renewalId}-{PAY_AUTO\|DO_NOT_RENEW}` (standing); record id = `DecisionRecordWriter.DecisionRecordIdOf(SHA-256[..16] of the key)` |
| `Services/Ip/Renewals/IpRenewalDecisionInput.cs` (new) | The W5 payload: private constructor, `ForClosure`, `ForOutcome` |
| `Services/Ip/Renewals/IpRenewalDecisionRules.cs` (new) | Pure rules: trusted row, record check, reason, AlreadyWritten, closed row, the columns |
| `Services/Ip/Renewals/IpRenewalDecisionWriter.cs` (new) | W5: lease, trusted row, proof (record or Task confirmation), version-conditional update, the Will-lapse seam |
| `Services/Ip/Renewals/IpRenewalTaskConfirmation.cs` (new) | `IIpRenewalTaskConfirmation` (IP-side seam) and the stub `NoEngineRenewalTaskConfirmation` (confirms nothing) |
| `Infrastructure/DI/IpModule.cs` | W5 scoped (factory: the record writer's identity from `DecisionRecordWriter.WriterUserIdAsync`), the stub as `TryAddSingleton` |
| `Services/RecordCreation/RecordTableRules.Ip.cs` | `sprk_iprenewal`: all eight W5 columns in `WriterOnlyColumns` and `MappingProtectedColumns` (U5) |
| `Services/Signals/Actions/DecisionActionCatalog.cs` | Phase 2: the IP renewal set (`ip-renewal-pay`, `ip-renewal-abandon`), clash-checked against every other set |
| `Services/Signals/DecisionRecordWriter.cs` | Phase 2: `WriteIpRenewalDecisionAsync`, `IpRenewalDecisionRecordRequest`, refusal `decision_ip_renewal_lookup_failed` |
| `Services/Ip/IpFactReadModel.cs` | Phase 2: `IpFactCodes.ResolveRenewalScope` and the scope constants |
| `Telemetry/OntologyWriterTelemetry.cs` | Phase 2: counter `ip.renewal.standing_record_unapplied` |

## Entry points and pins

| Entry | Factory | Allowed callers | Proof W5 requires |
|---|---|---|---|
| `RecordClosureDecisionAsync` | `ForClosure(renewalId, decision, decisionRecordId, reason, occurredAt)` | EMPTY (rules task 410's engine decision route adds itself under uac-r2 review) | The engine's keyed record, at the id W5 recomputes |
| `RecordOutcomeAsync` | `ForOutcome(renewalId, paidOn, taskEventId, occurredAt)` | EMPTY (the engine's close path adds itself, with the real confirmation seam) | `IIpRenewalTaskConfirmation.VerifyAsync(task, right, period)` = Known |
| `RecordStandingDecisionAsync` | `ForStanding(renewalId)` | W3's `HandOffStandingAsync` only | Its own keyed record, at the id W5 recomputes, read back after the write |
| (record) `DecisionRecordWriter.WriteIpRenewalDecisionAsync` | — | `IpModule.AddIpModule` (the W5 factory's delegate) only | — |

- **ONE caller check, on the engine route, not in W5** (rules-engine reply 2026-12-19, uac-r2 U2 as moved). Rules task 410's route checks, as the caller, Write on the renewal and that the record's confirmed-by is that caller. W5 takes no principal, writes as the application, and reads the decider from the verified record's `sprk_confirmedby`; it does not repeat the caller check.
- Each entry accepts only a payload built by its own factory (else Refused `ip_renewal.payload_invalid`).
- `tests/Spaarke.ArchTests/IpRenewalDecisionWriterCallerGuardTests.cs`: seven pins (closure and outcome empty; standing entry and factory: W3's hand-off; the record entry: `AddIpModule`; `CommitAsync` never listed); `newobj` of the payload only inside its three factories; the internal path (only the three entries reach `WriteAsync`; only it reaches `WriteUnderLeaseAsync`; only that writes Dataverse or reaches `WillLapseStageMove`); shape (one private constructor, three factories, no clone; writer sealed, no interface, no subclass); the key format strings live only in `IpRenewalDecisionKey.cs`. Controls: must fire (a call, an await, a method group, a lambda, for the entries and the factories; a bypass member and a direct write on a lookalike; a second copy of the key format), must not fire (an allowed caller, a name only, the real shape).
- The exported W3 id function (R1) is `IpRenewalPeriodRules.RowIdOf(right, designItem, period)`, internal to the BFF assembly, which is where rules task 410 lives.

## Trust checks

1. **Lease.** W3's per-right lease (`ip-renewal-write:{right}`); held: Unavailable `ip_renewal.busy`. The row is read once to find its right, then re-read and judged under the lease.
2. **Trusted row** (condition 2). Created by the application on no one's behalf (`IpRenewalHistory.CreatedByApplication`), at a W3 id of the right it names (`IpRenewalPeriodRules.PeriodsById`), the right active. Otherwise Refused `ip_renewal.not_found` (one generic code): no row, a person's row, an on-behalf-of row, a W3 row re-pointed to another right, an inactive right.
3. **Decision Record (closure).** The payload's id must equal `IpRenewalDecisionKey.EngineRecordIdOf(renewalId, decision)` (binds the renewal row, so its period, and the decision: a Pay record of period 3 cannot pass for period 4). The record at that id must exist, be created by the Decision Record writer's identity with `createdonbehalfby` empty, regard the renewal's right (`sprk_regardingipright`, from the shared regarding map), carry `IpRenewalDecisionKey.EngineActionCodeOf(decision)`, and name a decider. Otherwise Refused `ip_renewal.decision_record_invalid`.
4. **Task confirmation (outcome).** The engine seam must answer Known for (task, right, the row's W3 period). Otherwise Refused `ip_renewal.task_unconfirmed` (new code). The stub registered in production answers NotKnown.
5. **Reason** (ABANDON): Refused `ip_renewal.reason_required`. A reason over 2000 characters: `payload_invalid`. The reason is stored, never logged.
6. **AlreadyWritten** when the stored decision, actor User, decided-by and decided-on equal the input (outcome: Paid with the same paid-on).
7. **Closed row**: outcome not open: Refused `ip_renewal.decision_closed`. Owner O8 falls out of this: a Pay leaves the period open, so an Abandon may follow as a new decision with its own record; an Abandon sets outcome Abandoned, so nothing follows it.
8. **Write**: one `ExecuteTransaction`, the row update `IfRowVersionMatches` on the version read in (2); a mismatch is Unavailable `ip_renewal.changed` (retryable, re-read and judged again). No version read: Unavailable, nothing written blind.

Columns: PAY (decision Pay, actor User, decided by/on, reason or cleared, On hold cleared, pipeline Instructed to pay); ABANDON (decision Abandon, …, outcome Abandoned, pipeline Abandoned); HOLD (decision Hold, …, outcome On hold); outcome entry (outcome Paid, pipeline Paid awaiting receipt, paid on). W5 never writes engine dates, money, payer, basis facts or the invoice. No completion raise from either entry (rules-engine R1).

## W3 changes

- `IfRowVersionMatches` on the Update case; a mismatch is Unavailable `ip_renewal.changed`; no version read is Unavailable (nothing written blind).
- `ip_renewal.after_abandon` (final): a period after a trusted row whose outcome is Abandoned (ABANDON or DO_NOT_RENEW).
- **Grace end: no schema change.** `RaiseRenewalIntent.GraceEnd` is already mapped by `IpRenewalPeriod.FromIntent` and written by W3 to the existing `sprk_graceperiodend` column (063a, `Set-IpRenewalSchema.ps1`). Nothing to add.
- The ArchTests W3 internal-path pin now names `UpdateTarget(period, Guid, String)`, and (phase 2) `WritePeriodAsync` and `HandOffStandingAsync` (each reached only from `WriteAsync`; `WriteUnderLeaseAsync` only from `WritePeriodAsync`).
- Phase 2: the post-commit standing hand-off and `ip_renewal.standing_pending` (condition 2 above). W3's constructor takes W5.

## Seams left for 064b-f

- **064f, Will lapse:** `IpRenewalDecisionWriter.WillLapseStageMove(rightId)` returns no requests (TODO 064f). No "Will lapse" stage is seeded (none in `scripts/seed-data`) and no `sprk_stagebeforelapse` column exists. Not seeded here, as briefed. The ABANDON path already composes it into the same transaction.
- **064f, the sweep:** uses `IpRenewalDecisionKey` (both formats are there).
- **064b, the raise:** no raise from any W5 entry yet (R1). The standing path's LAPSE_INSTRUCTED / instruction raise is 064b's.
- **064c, instruction changes:** a changed instruction does not re-run the standing path for periods already written (see the known limit under condition 2).
- **064d, the payment route:** will need its own factory and pin on W5 (U4); not added.
- **The engine:** `IIpRenewalTaskConfirmation` (replace the stub via DI), the two empty pins.

## Tests and counts

- Phase 1: `tests/unit/domain/Ip/IpRenewalDecisionKeyTests.cs`; `tests/integration/data-mutation/Ip/IpRenewalDecisionWriterTests.cs` (closure PAY/ABANDON/HOLD, O8, reason, repeat, bad records, untrusted rows, W3/W5 race, busy lease, entry binding, the outcome entry); W3 version and after-abandon tests.
- Phase 2:
  - `tests/unit/domain/Ip/IpRenewalStandingRulesTests.cs`: derivation (18 cases: levels, from-period, ASK, O2, O5, scope Off/unknown), the standing verdict (7 cases), the closure order (6 cases), the standing record check (every fact).
  - `IpRenewalDecisionWriterTests.Standing.cs`: PAY_AUTO and DO_NOT_RENEW end to end (record first, then the row), nothing-decided cases, scope Off, the parent level, 6 bad records at the keyed id, the write's answer not trusted, crash and resume, condition 3 (three causes, Warning, counter via MeterListener, the 064f rule), condition 4, entry binding.
  - `IpRenewalPeriodWriterTests.Standing.cs`: the hand-off after W3's commit, `standing_pending` and the re-send resume with no second record, idempotent repeat, no instruction, paid by another channel, a W3 refusal hands nothing off.
  - `tests/integration/data-mutation/Signals/DecisionRecordWriterIpRenewalTests.cs`: the record (id, subject, core, code, class, no person, facts), a repeat finds it with no create, two concurrent attempts (one create, the taken id answers AlreadyRecorded), invalid requests, the catalog set.
  - `IpStageChangeNonRoutineCloseTests.AfterTheRenewalsAbandon_ALapsedClose_IsRoutine_WithNoSecondDecisionRecord` (the lapse test).
  - ArchTests: the W5 guard's seven pins and controls, three factories, internal paths (W5 and W3); census text.

## Open points

- **O-a (rules task 410): the action codes.** Settled 2026-12-21 (see "Catalog codes").
- **O-b: closed by condition 4** (forward-only order; see above). Open only if the owner wants Pay → Hold.
- **O-c: the office zone.** Not in the standing record (405 has not added it; no column). 064f's sweep needs it from the record; when 405 lands, add it to `IpRenewalDecisionRecordRequest` and the facts.
- **O-e: "a confirmer" read as "no confirmer"** for the standing record (see above). uac-r2 to confirm.
- **O-f: intermediate commits** 24163f2f6b and 9e3b298872 were not built on their own; the tree at the final commit was.
- **O-d: `SignalWriter.IsConcurrencyVersionMismatch`** (typed fault only, used by `IpBaseDateChange` and others) is a second detector. Not merged here (out of scope); listed for whoever owns it.

## Verification (phase 2)

Run on ip-r1/task-064 at cebc14b5c0 plus the P7 test fix (2026-12-21).

| Check | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | 0 warnings, 0 errors |
| `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "~Ip\|~DecisionRecordWriter\|~OntologyWriter"` | 11,438 passed, 0 failed, 10 skipped (before the P7 test addition; `~IpRenewal\|~IpStageChangeNonRoutineClose` after it: 324/0) |
| `dotnet test tests/Spaarke.ArchTests` (full) | 3,846 passed, 0 failed |
| `dotnet format whitespace --folder --include <changed .cs>` | no findings (ENDOFLINE only) |
| Publish size | not re-measured in phase 2 (no package; source only, a few KB). Phase 1: +1.59 MiB vs origin/master |

### Phase 2 mutations (each applied alone, suite run, files restored; `git status` clean of source afterwards)

Suite: unit `~IpRenewal|~DecisionRecordWriterIpRenewal` (300 tests), P14 ArchTests `~IpRenewal` (46).

| # | Mutation | Result |
|---|---|---|
| P1 | trust: a standing record may name a person | killed, 3 failed |
| P2 | trust: W5 skips the read-back check | killed, 6 failed |
| P3 | trust: standing record id not recomputed | killed, 1 failed (`TheStandingRecord_IsTrustedOnlyWhenEveryFactHolds`) |
| P4 | trust: standing action code not checked | killed, 3 failed |
| P5 | resume: W3 swallows the standing Unavailable | killed, 1 failed (the crash/resume test) |
| P6 | resume: W3 hand-off not called | killed, 2 failed |
| P7 | resume: the record writer's keyed lookup removed | **survived** first (the taken-id backstop found the record); test added (`DuplicateRefusals == 0` on a repeat, plus a concurrent-attempt test); re-run killed, 1 failed |
| P8 | resume: no re-read after a version mismatch | killed, 2 failed |
| P9 | refusal: Warning downgraded | killed, 4 failed |
| P10 | refusal: not counted | killed, 3 failed |
| P11 | refusal: scope Off not refused | killed, 5 failed |
| P12 | condition 4: closure order rule removed | killed, 6 failed |
| P13 | a standing decision overrides a user's | killed, 3 failed |
| P14 | a second caller of the standing entry and of the record entry | killed, 3 of 46 ArchTests failed |

## Verification (phase 1)

Run on ip-r1/task-064 at 7547c81760 (2026-12-20).

| Check | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | 0 warnings, 0 errors |
| `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "FullyQualifiedName~Ip"` | 10,857 passed, 0 failed, 10 skipped (10,867) |
| `dotnet test tests/Spaarke.ArchTests` (full) | 3,838 passed, 0 failed |
| `dotnet format whitespace --folder --include <changed .cs>` | no whitespace findings (ENDOFLINE only, as in 063) |
| Publish size, Release | origin/master f40b78a1f6: 150,598,996 B; branch: 152,266,320 B; delta +1,667,324 B (+1.59 MiB). The base is origin/master, so the delta covers the whole unmerged IP work branch plus 064a, not 064a alone. It is under the +5 MB threshold either way. |

Fail-before evidence: the mutations below revert each W3 change and each W5 trust check one at a time; the matching tests fail with the behaviour removed and pass with it. The W5 writer tests cannot compile without the writer, so they have no separate before-run.

### Mutations (each applied alone, suite run, file restored; `git status` clean afterwards)

| # | Mutation | Suite | Result |
|---|---|---|---|
| M1 | W3 update not version-conditional | unit `~IpRenewal` (225) | killed: 2 failed (incl. `ARowChangedBetweenTheReadAndTheUpdate_IsUnavailableChanged_AndNothingIsOverwritten`) |
| M2 | W3 `after_abandon` check removed | same | killed: 2 failed (incl. `APeriodAfterAnAbandonedPeriod_IsRefusedAfterAbandon_AndAPaidPeriodDoesNotBlock`) |
| M3 | W5 trust: row creator ignored | same | killed: 2 failed (`ARowThatIsNotTrusted_IsRefusedNotFound_OneGenericCode`) |
| M4 | W5 trust: W3 row id ignored | same | killed: 1 failed (same theory) |
| M5 | W5 record: payload id trusted, id not recomputed | same | killed: 2 failed (incl. `W5sRecordCheck_AcceptsOnlyTheHelpersId`) |
| M6 | W5 record: creator not checked | same | killed: 3 failed (`ARecordThatIsNotThisDecisions_IsRefused_AndNothingIsWritten`) |
| M7 | W5 record: regarding right not checked | same | killed: 1 failed (same theory) |
| M8 | W5 record: action code not checked | same | killed: 1 failed (same theory) |
| M9 | W5 update not version-conditional | same | killed: 2 failed (incl. `APay_IsWritten_WithTheDeciderFromTheRecord_ConditionalOnTheVersionRead`) |
| M10 | W5 outcome: task confirmation ignored | same | killed: 1 failed (`AnUnconfirmedTask_IsRefused_AndTheProductionStubConfirmsNothing`) |
| M11 | caller-pin probe + W3 naming `sprk_pipeline` + U5 writer-only removal (one run) | ArchTests `~IpRenewal` (38) | killed: 3 failed of 38 (test names not captured by the script) |
