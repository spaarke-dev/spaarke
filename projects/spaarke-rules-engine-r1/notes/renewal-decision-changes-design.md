# Design note: changing renewal decisions and reinstatement (tasks 405, 410)

Date: 2026-12-21. Status: uac-r2 AGREE (2026-12-21), with five edits, all folded in below (no re-review needed). The shape was agreed with ip-module-r1, and uac-r2 conditions 1–5 are included. Nothing here is built.

## The owner's decision (2026-12-21, relayed by ip-module-r1)

> "users can switch instructions any time up to confirm paid or when record is lapsed; also relatedly a record that has lapsed can be re-activated because it can be restored or reinstated"

Effects:
- **On the decision order:** a period's decision may change between Pay, Hold and Abandon in any direction until the period is confirmed paid (outcome Paid) or the right has lapsed. This replaces IP's O8 ("Abandon is final") and 064a's forward-only order.
- **On lapsed rights:** a lapsed right can be reinstated.

It builds on the owner decisions of 2026-12-19 (`ip-064-answers.md`).

## D1. One model for every decision

- **Each decision, including a change, reaches the engine as its own keyed Action** through 410's engine route.
  - The key is IP's transition key: `rules-renewal-dr-sprk_iprenewal-{renewalId:D}-{PRIOR}-{STAMP}-{PAY|ABANDON|HOLD}`, using `EngineRecordIdOf`.
  - The action codes are `ip-renewal-pay`, `ip-renewal-abandon` and `ip-renewal-hold`, all catalog entries.
  - `ip-renewal-do-not-renew` is IP's own, for standing records only.
- **The engine evaluates the period for the latest decision,** then reconciles that period's engine Tasks (D3).
- **Intent keys of Tasks created on a decision include the decision record id** (uac-r2 condition 4: agreed). A later decision never collides with an earlier decision's Tasks.

## D2. What each decision does to the period's Tasks

| Change | Engine Tasks of that period |
|---|---|
| (first) Pay | Close the instruction Task with cause Action; create the pay Task |
| (first) Abandon | Close the instruction Task; create the closed do-not-pay record Task. IP's W5 sets Will Lapse. |
| (first) Hold | The instruction Task stays open |
| Pay → Hold | Cancel the open pay Task; create a new open instruction Task |
| Pay → Abandon | Cancel the open pay Task; create the closed do-not-pay record Task. W5 sets Will Lapse. |
| Hold → Pay | Close the open instruction Task; create the pay Task |
| Hold → Abandon | Close the open instruction Task; create the closed do-not-pay record Task |
| Abandon → Pay (before the grace end) | Leave the do-not-pay record Task closed, as history; create a new pay Task. Planning resumes, so the next period is planned again. W5 restores the stage Will Lapse left. |
| Abandon → Hold | Create a new open instruction Task. Planning resumes. W5 restores the stage Will Lapse left (IP to confirm in 064g). |
| Same decision repeated | No-op (AlreadyRecorded): no Task changes |

These rules apply to every row in the table:
- A closed Task is never reopened.
- The planner treats the period's latest decision as governing: it stops after a period whose current decision is Abandon, and plans again when that decision changes.
- IP's `ip_renewal.after_abandon` (W3) must likewise look at the period's current decision, not at any past Abandon.

## D3. Cancelling engine Tasks on a decision change (uac-r2 condition 2)

| Rule | What it requires |
|---|---|
| Source | Only the trusted decision record, K3-verified at its recomputed id. The period and the right come from the record and the renewal row, never from the payload (ruling 2b). |
| Scope | Only engine-origin rows that pass K3 (origin 5, the engine stamps, created by the app), on that right's chain, and that period only. A person-created Task, or a Task whose stamps fail, is left alone and counted under a code. |
| Cancel, never delete | The cause is Action plus the decision record id. The write is version-conditional and idempotent on repeat; a closed Task is never reopened. |
| Counted, and notices gated | Every cancellation is counted. Any notice it triggers goes through the normal recipient gates. |
| Serialized per right | The reconcile that cancels or creates a period's Tasks runs serialized per right: under the engine's per-right lease, or with version-conditional writes and a re-read. A planner run and a decision change can never both act on the same period's Tasks. A race test shows one of them winning cleanly. |
| Must-not-fire tests | A person's Task on the same period; an engine Task on another period of the same right; an engine Task on another right. |

## D4. The decision route's refusals (uac-r2 condition 1)

**Shared with the first decision:**
- The U2 caller check: Write on the renewal as the caller (CallerRecordAccessProbe), with the same answer for unknown and denied.
- confirmed-by equals the checked caller.
- The key is recomputed, never taken from the payload.
- W5's closure factory is pinned to this route.

**When decisions close:**
- Once the period's outcome is Paid or the right is Lapsed, the route refuses with the final code `ip_renewal.decision_closed`.
- Once the grace end has passed, a move away from Abandon is also refused `ip_renewal.decision_closed`. After that only reinstatement (D5) applies, so a late decision can never undo a lapse.

**Leaving Abandon (to Pay or Hold) writes the right too:**
- It restores the right's stage from Will Lapse, so besides Write on the renewal the route checks the caller's Write on the right, as the user (CallerRecordAccessProbe).
- An unknown or denied right gives one coded refusal, and the decision is not applied.
- W5 restores the stage only when the right is in Will Lapse because of this period's Abandon. Otherwise it answers `ip_renewal.stage_moved`, and the decision is not applied.

**Decided-on stamp (IP 064g-1):**
- 410 sets the record's decided-on with `IpRenewalDecisionKey.NextDecidedOn(nowUtc, priorDecidedOn)`, using the PRIOR and STAMP it read from the row. The stamp is strictly increasing: now truncated to the second, or prior + 1 s.
- Under its lease, W5 recomputes the stamp from the re-read row. A mismatch is Unavailable `changed`, which maps to `decision_stale` on this route.
- The Write check on the right when leaving Abandon stays on 410's route: W5 holds no principal.
- uac-r2's conditions on that Write check (relayed by IP, 2026-12-21):
  - it runs on every decision that moves away from Abandon, from 410's first version, even before the stage restore exists;
  - a refusal gives the same NFR-01 answer as the renewal Write check;
  - W5's closure factory stays IL-pinned to this route alone.

**Standing instructions never override a person:**
- A standing instruction or a re-send never re-decides a period whose current decision a person made. That is a coded, counted skip, not a retry (064g).
- Standing and re-send retries are capped. At the cap the answer is final, coded and counted, so a row that keeps moving cannot loop forever.

**Stale decisions:** the route re-reads the row and compares PRIOR and STAMP with the stored values. One meaning per origin:

| Origin | When PRIOR or STAMP differ from the row | W5's `ip_renewal.changed` (Unavailable) is mapped to |
|---|---|---|
| User decision (410's route) | Final `ip_renewal.decision_stale`. The user is told "the renewal changed — review and decide again". It is never retried, and never re-keyed against a state the user did not see. | Final `ip_renewal.decision_stale`, the same answer |
| Standing instruction or engine re-send (IP's standing path, the re-raise sweep) | Retry: re-read, re-key, re-judge | Retry |

The two never disagree for the same case: the origin is fixed by the route, and each route maps W5's answer one way.

## D5. Reinstatement (uac-r2 condition 3)

- **The trigger:** `ASSET.REINSTATEMENT.RECORDED`, a creating Action raised through the 062 raise seam.
  - Its base date is the reinstatement date.
  - Its key is (right, lapse record id), so a second reinstatement after a second lapse is distinct, and a repeat is a no-op.
- **Caller pin:** only IP's typed reinstatement route may raise it, pinned in IL with must-fire and must-not-fire controls. That route runs only after:
  - checking Write on the right as the user;
  - writing a Decision Record that names that caller.
- **The engine checks for itself before re-planning,** refusing under a code on any failure:
  - the reinstatement record is trusted (K3, as for other records);
  - the lapse record it is keyed on is trusted;
  - the right is no longer Lapsed.
- **Re-planning** creates only Tasks for future periods: the period after the lapsed one onwards, plus any reinstatement rules the office's content adds later. It never touches closed history.
- **Old records:** the lapsed period's decision records stay as history. After reinstatement, a new decision for that old period is not possible, because the reinstatement starts a new plan. IP has been asked to confirm with its owner.
- **IP owns the reinstatement write:** who may reinstate, under whose check, and the right's return to an active stage (IP sweep design §7).

## D6. Review (uac-r2 condition 5)

405 and 410 change what the engine writes on a user's decision, so each gets two Opus passes by uac-r2 when built.

## Task impact

- **405:** the planner follows the latest decision (D2); cancellation by reconcile (D3); `ASSET.REINSTATEMENT.RECORDED` re-planning (D5).
- **410:**
  - the route's refusals and the stale mapping (D4);
  - intent keys carrying the decision record id;
  - reading PRIOR and STAMP app-only and stating them in the record's facts.
- **Both:** branch from `work/spaarke-ip-module-r1` (owner, 2026-12-20) and land on master after IP does.
