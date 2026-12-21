# IpWillLapseSweep — design note (for uac-r2 review before build)

> Status: DRAFT 2026-12-19. Owner decision (relayed by rules-engine-r1): after do-not-pay or abandon, the right shows "Will lapse"; once the due date plus grace has passed, a Decision Record documenting the instruction is created automatically with no wizard, and the right lapses. Part of task 064 (slice 064f). Nothing is built yet.

## 1. What it does
Once a day, for each right whose renewal period was finally decided ABANDON or DO_NOT_RENEW and whose lapse date has passed, it:
- writes one keyed Decision Record documenting the lapse, with a system decider;
- moves the right to Closed with closed reason LAPSED;
- sets the renewal's pipeline to Lapsed;
- raises IpRenewalCompletion with outcome LAPSED. Rules 405 closes the period chain's remaining engine Tasks, K3 only.

## 2. Trigger
- An ADR-036 `IScheduledJob`, daily. It holds a per-run lease (the scheduled-job lease), plus the per-right lease the renewal writer uses while it handles that right.
- Idempotent per (right, period) by the keyed record id: `ip-lapse-dr-sprk_iprenewal-{renewalId}`.

## 3. Facts and trust (no user-editable column decides)
The stage "Will lapse" on the right is NOT a selection fact. It is person-writable through the stage route, and natively until DEF-40, so it is used only as a display.

**Selection.** It candidates on sprk_iprenewal rows with outcome Abandoned. That is a narrowing read only; every candidate is then verified as follows.

1. **The row is app-written at its W3 id:** IpRenewalHistory's trust (created by the app user; id == W3 id(right, design item, period)).
2. **The instruction is proven by an app-created Decision Record:**
   - Its id is RECOMPUTED, never read from a column: `rules-renewal-dr-sprk_iprenewal-{renewalId}-{PRIOR}-{STAMP}-ABANDON` for user and engine-route decisions, or `ip-renewal-dr-sprk_iprenewal-{renewalId}-{PRIOR}-{STAMP}-DO_NOT_RENEW` for standing instructions (`IpRenewalDecisionKey`; the transition part since uac-r2's review 2 of 064a, F1).
   - **Amended 2026-12-21 (064a review 2).** `{PRIOR}` and `{STAMP}` are the row's decision and decided-on BEFORE the Abandon, which the row no longer holds. So the sweep cannot recompute the id from the row alone. 064f finds the candidate record(s) regarding the right with the matching code for this renewal (below), then recomputes each one's id from the renewal, the prior decision and decided-on stated in the record's facts (`priorDecision`, `priorDecidedOn`) and the decision; it accepts only a record whose id equals that, whose checks pass, and which is the row's CURRENT decision: **the record's `sprk_decidedon` equals the row's `sprk_decidedon`** (W5 writes one instant to both, and on a resume copies the existing record's to the row; uac-r2 check of 5785d7d1fd, K). This replaces "not before the row's last prior". The rebuild uses the one helper (`IpRenewalDecisionKey.EngineRecordIdOfFacts` / `StandingRecordIdOfFacts`). To settle in 064f with uac-r2; rules task 410's engine record must state the same two facts.
   - It exists, was created by the app user, regards the right, and carries the matching decision code. **The codes (catalog entries, agreed with rules-engine-r1 2026-12-21):** a user's ABANDON (engine record, `rules-renewal-dr-…` key) carries `ip-renewal-abandon` (`DecisionActionCatalog.IpRenewalAbandonCode`); a standing DO_NOT_RENEW (IP's record, `ip-renewal-dr-…` key) carries `ip-renewal-do-not-renew` (`IpRenewalDoNotRenewCode`). The sweep treats each kind under its own code: a standing record with the abandon code, or an engine record with the do-not-renew code, is not an instruction record (skip, `ip_lapse.no_instruction_record`). The row's `sprk_decisionactor` says which kind to look for (User → engine record; Standing → IP's).
   - No record → skip (`ip_lapse.no_instruction_record`, counted).
3. **The lapse date comes from the instruction record's content, not the row:** the record names the period's due date and grace end as decided. Decision Records are append-only and app-created, so the date is as trusted as the decision.
   - The record's content therefore gains the due date and grace end (a W5 requirement, recorded for 064a, and for the engine route's keyed entry in 410).
   - The row's sprk_graceend (stored from RaiseRenewalIntent.GraceEnd via FromIntent) is a cross-check only. A mismatch → skip (`ip_lapse.grace_mismatch`, counted).
   - **Accepted limit (uac-r2 check of 5785d7d1fd):** a retry from the same prior state reuses its aborted record even if W3 moved the due date in between (same transition, same key). The record then states the old dates; this date check skips it, and the skip is counted.
   - GraceEnd null → the lapse date is the due date.
4. **The right is read, and must be:** app-readable, not Closed, and with no payment evidence for the period. Otherwise → skip with a code.
   - **Amended 2026-12-21 (uac-r2 review 2 of 064a, binding).** "Payment evidence" means the Paid outcome (or Paid by other channel) on the row, or a recorded payment. A superseded Pay decision is NOT evidence: Pay → Abandon is allowed (O8), so a Pay record for the period is normal history.
   - A reversal is detected FROM THE ROW (its current decision and outcome), never from whether some record exists. Records are append-only and an aborted attempt can leave one behind (064a condition 3).
5. **The lapse date has passed:** compared in the right's office time zone if the engine's dates are office-local; otherwise UTC date. To confirm with rules-engine.

## 4. The Decision Record
- App-created, at the keyed id, with an origin stamp (e.g. `origin=ip_will_lapse_sweep`).
- Decider: **system, recorded as system.** No person is invented; decided-by is empty, and the actor is System.
- Content names the right, the period number, the due date, the grace end and the basis: "the instruction {decision} recorded in {instruction record id} on {date}".
- Subject is the right (U-ruling from 064).
- A retry finds the record existing and resumes the remaining steps.

## 5. The write
Under the per-right lease, re-read the right and the renewal. Then make one ExecuteTransaction:
- the right → Closed with closed reason LAPSED, conditional on the right's row version, under IpStageChange's rules;
- the renewal → pipeline Lapsed, conditional on its row version.

A version mismatch means re-judge from §3, never write blind. After the commit, raise IpRenewalCompletion(LAPSED).

The order is: record, then transaction, then raise. Each step is idempotent, so a crash between steps resumes on the next run.

## 6. Safety
- **Kill switch:** `Ip:WillLapseSweep:Mode` = Off | Report | Apply, default Off in every environment.
  - **Report** runs §3 and logs what it WOULD do: counts per code, plus ids in the run log only.
  - **Turn-on** to Report, then Apply, needs the owner's go per environment, as for the engine's miss sweep.
- **Coded, counted outcomes:**
  - lapsed;
  - `skip.no_instruction_record`, `skip.grace_mismatch`, `skip.reversed`, `skip.already_closed`, `skip.not_due`;
  - `fault` (per-right catch with LogError(ex); the run continues).
- **Logs:** codes and ids only (ADR-015).
- **-Verify:** a script lists rights in Will lapse past their lapse date with no lapse record. The result is counts in the console, ids in the run log only.

## 7. Reversal after an automatic lapse (payment arrives late)
- The sweep never reverses.
- A person with Write on the right reinstates it through the typed stage route (PATCH /api/ip/rights/{id}/stage). The move is from Closed to the stage before lapse; this already requires the base date (dateless B3) and raises CONFIRMED (AlreadyRaised).
- Reinstatement after a lapse is legally a restoration, so it is a NON-ROUTINE stage change: it needs a Decision Record, as 023's non-routine close does. The decider is the checked caller.
- The renewal row keeps its Lapsed pipeline. A new period starts only when the engine replans after the reinstatement Action. Engine contract point to confirm with rules-engine.
- **Owner, 2026-12-21 (D-21b):** reactivating a lapsed right by restoration or reinstatement is a confirmed requirement, not an option. Before the lapse, decisions stay changeable (D-21a): a reversed Abandon has a newer row decision, so the sweep skips it (`skip.reversed`). See task-064-notes.md, "Owner decisions (2026-12-21)".

## 8. Open
- **O-1.** Is the date comparison in office-local or UTC? Rules-engine to say which its GraceEnd is.
- **O-2.** Do W5's standing-path records use the same keyed-id shape? To settle in 064a.
- **O-3.** Who can see the lapse record: the right's readers (as for other IP decision records)?

## uac-r2 ruling (2026-12-19): AGREE with conditions; two Opus passes when built
- **O-1 (time zone):** never lapse early. Lapse only after the grace end under the LATER of the office-local and UTC readings. An unreadable office zone is skipped with a code, never assumed to be UTC. The convention comes from rules-engine, with this rule as the guard.
- **O-2 (keyed id):** ONE keyed-id helper, shared by W5's user, engine and standing paths, 410 and the sweep. A test checks all of them compute the same id. No second copy of the format string.
- **O-3 (readers):** the lapse record is secure-if-any through RecordFamilyEdges / FiledAndOwnedAsync, so its readers are the right's readers.
- **C1, payment evidence:** under the lease, skip if the period shows ANY payment evidence: a PAY record, a W5 PAID or paid-other-channel outcome, or a linked invoice or payment from 064's routes.
- **C2, stage moved:** skip with `stage_diverged`, counted, if the right is no longer in Will lapse on re-read. The stage never selects a right, but a mismatch stops the write.
- **C3, the record:** the decider is System, with no systemuser. Reason text may be quoted in the record but is never logged. Logs and -Verify carry codes, counts and ids only, with ids in the run log only.
- **C4, resuming:** record → transaction → LAPSED raise, each idempotent; a test for each stop point. A resume never creates a second record.
- **C5, mode:** Off everywhere. On dev, Report runs first and uac-r2 checks the report. Apply needs the owner's go per environment, and uac-r2 confirms -Verify. uac-r2 changes the spaarke-bff-dev settings, with the owner's go given in this session.
- **C6, reinstatement:** built on DEF-40 (c)'s shape (check as the caller, write as the app).
- **R1/U2:** ONE check, on rules-engine's route; 064a says so.

## O-1 answered by rules-engine-r1 (2026-12-20)
- GraceEnd and DueDate are office-local calendar dates (NodaTime LocalDate), rolled on the office's calendar.
- **When a date counts as passed:** only once that whole day has ended in the office's IANA zone. That is the engine's miss-sweep rule (sprk_officetimezone; RulesCalendarZones).
- **Where the zone comes from:** 405 adds the office zone id to RaiseRenewalIntent (contract MINOR). IP stores it on the renewal row via FromIntent, and the sweep never derives it.
- **A row with no zone** is not yet due: skip and count it as `skip.no_zone`, never fall back to UTC. This satisfies uac-r2's "never lapse early" guard.
- **Implemented as one shared helper (task 064g-1 fix, 2026-12-21):** `IpOfficeLocalDate.HasPassed(DateOnly date, DateTime nowUtc, string? zoneId)` (`src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/IpOfficeLocalDate.cs`). It is true once the date's day has ended at local midnight in the zone (DST days included); with no zone, or one that is not a valid IANA id, it is false. W5 uses it for the lapse-date close; the sweep uses the same helper for criterion 5 (§3), so the two never disagree. This supersedes the "LATER of the office-local and UTC readings" wording in the uac-r2 conditions above: the office-local reading alone decides, and no zone never passes.

## Bindings from task 064g-1 (2026-12-21; uac-r2 ruling on 064g's shape and its confirmation of the 064g-1 split)
Not built in 064g-1, because the sweep is not built yet. 064f must satisfy each of these:
- **The race with a reversal.** The sweep takes the same per-right lease as W5 (`IpRenewalPeriodWriter.LeaseIdOf(right)`). Under that lease it re-reads the right and the renewal, and lapses only if the row's CURRENT decision is still Abandon (or DO_NOT_RENEW) at the decided-on paired with the instruction record (§3, one instant). It writes version-conditionally. Must-fire test: a reversal (Abandon → Pay or Hold through W5) that lands between the sweep's read and its write gives `skip.reversed`, counted, with nothing written.
- **A reversed Abandon is open.** W5 now clears the outcome when a decision leaves Abandon, so a reversed period has outcome empty, decision Pay or Hold, and a later decided-on than its Abandon record. Selection by outcome Abandoned never picks it up. The row re-read under the lease is still the guard.
- **Merge order (uac-r2 condition).** 064g-2 (the Will-lapse stage move on Abandon, `sprk_stagebeforelapse`, and the restore when a decision leaves Abandon) lands BEFORE or TOGETHER WITH 064f. So the sweep never lapses a right while the restore is missing.
- **Pairing the row with its record (uac-r2 review 2 of 064g-1, binding).** Equal decided-on alone is ambiguous: an engine Abandon record that lost a race (its row write never landed) can share its decided-on with the one that landed. The sweep must:
  - match on the renewal, the decided-on AND the action code (§3 item 2's codes);
  - when several match, take the one whose `priorDecidedOn` fact is latest. That is unique: each record is keyed on its prior state, and only the landed one was keyed on the row's latest prior;
  - check the record's decider (`sprk_confirmedby`) against the row's decided-by (`sprk_decidedbyid`); a mismatch is a skip, counted. W5 now writes another person's same decision as its own change (uac-r2 review 1, F1), so the row always names the person of its record.
  - **Considered and not chosen:** storing the record id on the row. The tie-break needs no new column (no schema, no new writer-only column to protect).
- **Lapsed closes the decision.** Once the sweep sets the row's pipeline to Lapsed, or the right to Closed with reason LAPSED, W5 answers `ip_renewal.decision_closed` to every decision. It fails closed on either signal (`IpRenewalDecisionRules.IsDecisionClosed`). W5 refuses a move away from Abandon once the grace end (else the due date) has passed by `IpOfficeLocalDate.HasPassed`, the helper the sweep also uses for criterion 5, so a reversal is closed by the same judgement that lets the sweep lapse. The race at that instant is settled by the shared lease and the re-read (first binding).
- **No zone, or an invalid one (uac-r2 final ruling): the sweep never lapses.** It is a coded, counted skip (`skip.no_zone`), mirroring W5's `ip_renewal.lapse_date_no_zone`, where a person can still reverse the Abandon. Once rules task 405 stores the zone on the row (from trusted app-only data; writer-only and mapping-protected), the skip applies only to rows still missing a zone.
