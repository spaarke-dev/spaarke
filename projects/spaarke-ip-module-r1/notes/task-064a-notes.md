# Task 064a: W5 core (notes)

Branch `ip-r1/task-064`, from ce32fc3b29. Built against `task-064-notes.md` (shape, uac-r2 AGREE U1-U8, rules-engine R1-R9, owner decisions of 2026-12-19 and 2026-12-20, §10), `ip-will-lapse-sweep-design.md` (O-2) and `task-063-notes.md` (W3).

## STOP POINT: the standing path is not built (decision missing)

The standing path (W3's post-commit hand-off → `BuildIpRenewalDecisionAsync` / `CommitIpRenewalDecisionAsync`, PAY_AUTO / DO_NOT_RENEW, the IP catalog set, the census text) needs a decision that the notes do not record.

- **What the code says.** The notes model the standing path on `BuildIpCloseDecisionAsync` / `CommitIpCloseAsync`: the record and the row update in ONE `ExecuteTransaction`. That transaction runs on the Decision Record writer's own connection (`OntologyWriterDataverseClient`, the "Spaarke Ontology Service" identity), because every `sprk_decisionrecord` is created by that identity, and the "already recorded" lookups trust only its rows (task 153).
  - So the standing path needs that identity to **update `sprk_iprenewal`** (and, once 064f lands, `sprk_ipright` for the Will lapse move).
  - Today the role holds exactly the six IP close privileges at Global and "no other IP table privilege". `scripts/Set-OntologyWriterIpCloseGrant.ps1 -Verify` fails on any other, and `IpCloseWriterRoleGuardTests` pins the six.
  - `IpCloseWriterCallSiteGuardTests.NoOtherWriterClientHolderNamesAnIpTable` fails any file that holds the writer client and names an IP table, other than the close path.
- **The decision needed (uac-r2 and the owner).** Either:
  - (a) widen the writer role's grant: `prvWritesprk_iprenewal` (+ `prvAppendTo…` as the lookups need), widen `IpCloseWriterRoleGuardTests`, the grant script and the call-site guard to a second, pinned IP transaction; or
  - (b) give up the single transaction: write the record first (keyed id, idempotent), then the row as the BFF identity (version-conditional), with a re-send resuming at the row. This is the closure path's order, and departs from notes §2 step 7 and from ADR-002 as the notes apply it.
- **Not built because of it:** the standing entry and factory, W3's post-commit hand-off, `IpRenewalDecisionKey` use on the standing side (the helper already holds the standing format), `BuildIpRenewalDecisionAsync` / `CommitIpRenewalDecisionAsync`, the IP catalog definitions `ip-renewal-pay` / `ip-renewal-abandon`, the instruction record content (due date, grace end, office zone), the census text for the person-less record (U3), and the O1 / O2 / O5 behaviour of the standing path.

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

## Entry points and pins

| Entry | Factory | Allowed callers | Proof W5 requires |
|---|---|---|---|
| `RecordClosureDecisionAsync` | `ForClosure(renewalId, decision, decisionRecordId, reason, occurredAt)` | EMPTY (rules task 410's engine decision route adds itself under uac-r2 review) | The engine's keyed record, at the id W5 recomputes |
| `RecordOutcomeAsync` | `ForOutcome(renewalId, paidOn, taskEventId, occurredAt)` | EMPTY (the engine's close path adds itself, with the real confirmation seam) | `IIpRenewalTaskConfirmation.VerifyAsync(task, right, period)` = Known |
| standing | — | not built (stop point) | — |

- **ONE caller check, on the engine route, not in W5** (rules-engine reply 2026-12-19, uac-r2 U2 as moved). Rules task 410's route checks, as the caller, Write on the renewal and that the record's confirmed-by is that caller. W5 takes no principal, writes as the application, and reads the decider from the verified record's `sprk_confirmedby`; it does not repeat the caller check.
- Each entry accepts only a payload built by its own factory (else Refused `ip_renewal.payload_invalid`).
- `tests/Spaarke.ArchTests/IpRenewalDecisionWriterCallerGuardTests.cs`: the four pins (empty, `CommitAsync` never listed); `newobj` of the payload only inside its two factories; the internal path (only the two entries reach `WriteAsync`; only it reaches `WriteUnderLeaseAsync`; only that writes Dataverse or reaches `WillLapseStageMove`); shape (one private constructor, two factories, no clone; writer sealed, no interface, no subclass); the key format strings live only in `IpRenewalDecisionKey.cs`. Controls: must fire (a call, an await, a method group, a lambda, for the entries and the factories; a bypass member and a direct write on a lookalike; a second copy of the key format), must not fire (an allowed caller, a name only, the real shape).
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
- The ArchTests W3 internal-path pin now names `UpdateTarget(period, Guid, String)`.

## Seams left for 064b-f

- **064f, Will lapse:** `IpRenewalDecisionWriter.WillLapseStageMove(rightId)` returns no requests (TODO 064f). No "Will lapse" stage is seeded (none in `scripts/seed-data`) and no `sprk_stagebeforelapse` column exists. Not seeded here, as briefed. The ABANDON path already composes it into the same transaction.
- **064f, the sweep:** uses `IpRenewalDecisionKey` (both formats are there).
- **064b, the raise:** no raise from the closure or outcome entries (R1). The standing path and the payment route raise; both are still to come.
- **064d, the payment route:** will need its own factory and pin on W5 (U4); not added.
- **The engine:** `IIpRenewalTaskConfirmation` (replace the stub via DI), the two empty pins.

## Tests and counts

- New: `tests/unit/domain/Ip/IpRenewalDecisionKeyTests.cs` (key formats, the derivation, uniqueness, decision sets, W5 accepts only the helper's id); `tests/integration/data-mutation/Ip/IpRenewalDecisionWriterTests.cs` (closure PAY/ABANDON/HOLD, O8, reason, repeat, 9 bad-record cases, 5 untrusted-row cases, W3/W5 race, busy lease, entry binding, the outcome entry with the stub and the production stub, outcome after abandon); W3: `APeriodAfterAnAbandonedPeriod_*` (rules and writer), `TheUpdate_IsConditionalOnTheVersionRead`, `ARowChangedBetweenTheReadAndTheUpdate_IsUnavailableChanged_AndNothingIsOverwritten`.
- ArchTests: `IpRenewalDecisionWriterCallerGuardTests`, `IpRenewalW5ColumnGuardTests` (the W5-only column scan incl. `@odata.bind` and `_x_value`, controls, U5 registry pin).
- Counts: see "Verification" below.

## Mutations

See "Verification" below.

## Open points

- **O-a (rules task 410): the action codes.** W5 requires the engine's record to carry `ip-renewal-pay` / `ip-renewal-abandon` / `ip-renewal-hold` (`IpRenewalDecisionKey.EngineActionCodeOf`). These names are IP's proposal; no catalog definition exists for them. 410 writes them, or changes them in the helper under uac-r2 review.
- **O-b: Pay → Hold → Pay.** The engine key is `{renewalId}-{decision}`, so a second Pay on one period reuses the first Pay's record (and its confirmed-by). W5 accepts it (the period is open). Whether a repeated decision needs its own record is for 410 / the owner.
- **O-c: the office zone.** The instruction record's content is to carry the office zone (sweep trust source), but `RaiseRenewalIntent` has no zone yet (rules 405 adds it) and `sprk_iprenewal` has no zone column. Part of the standing path (stop point) and of 405.
- **O-d: `SignalWriter.IsConcurrencyVersionMismatch`** (typed fault only, used by `IpBaseDateChange` and others) is a second detector. Not merged here (out of scope); listed for whoever owns it.

## Verification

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
