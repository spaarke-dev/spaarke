# How the engine learns whether a renewal period stands abandoned (405c with IP 064c)

Agreed between rules-engine-r1 and ip-module-r1 on 2026-12-22. uac-r2 has ruled on the test, the alternatives (see the 405c POML) and **Settled** (below). IP builds W5's answer; the engine reads it.

`IpRenewalWriteResult.PeriodStanding`: required, no default at the call site. W5 sets it under the right's lease, judged in this order:

| Value | When | Engine creates |
|---|---|---|
| Settled | The row is finished another way: a person's own Abandon, paid, paid by another channel, not payable, cancelled, or a lapse W5 positively read. Judged first, before scope and instruction | neither side; Tasks that exist are left alone; logged and counted as its own reason |
| StandingAbandoned | W5's standing entry answered Written or AlreadyWritten, derived DO_NOT_RENEW, its Decision Record is intact, and the row's outcome is Abandoned | the closed record, under uac-r2's table |
| Open | Everything else, and whenever in doubt: W5 refused or did not decide, a person's Pay or Hold, Monitor only, no intact record, an Abandon with no actor, an unreadable closed reason, an older standing Abandon whose instruction changed | the ordinary open due and grace Tasks |

Unavailable is not a value: W3 answers `standing_pending` and the engine retries. On an AlreadyWritten re-send W5 needs one more query, to find its record; a fault there is `standing_pending`.

## Settled: what it rests on (uac-r2, binding; revised 2026-12-22)

Settled leaves nobody with a Task. It holds only when the row is the engine's own renewal row for that right and period (its W3 id, verified as in 405a) and its stored state says it is finished. Anything in doubt is Open; a read fault is Unavailable.

W5 may trust the stored outcome, decision, actor, payment facts and closed reason, because those columns join the field-security list that must be live before `Rules:IpRenewals:Enabled` goes on in any environment. IP pins the columns the test reads against that list. This replaces the earlier rule that each outcome needs its own writer's evidence.

Across deliveries, on Settled: nothing created yet, create nothing; some open Tasks exist (due but not grace), create no more and leave them for 405g; only the record exists, create nothing.

## Turning the renewal switch on: the one list (uac-r2, 2026-12-22)

`Rules:IpRenewals:Enabled` is off by default. This list is **per environment**, and it is the only copy: other notes point here. uac-r2 checks against it and makes the settings change.

| # | Condition | State on 2026-12-22 |
|---|---|---|
| 1 | IP 064c-1 to 064c-4 reviewed and landed | 064c-1 built, in test |
| 2 | 405b and 405c reviewed and landed, including 405b's refusal of engine renewal Tasks on the event complete route | both in progress |
| 3 | IP's PeriodStanding commit reviewed (with 405c) and landed | in progress |
| 4 | Engine tasks 405d, 405e, 405f and 405g landed; 405d and 405e each with a test that a reopened period gets its open Tasks back | not started |
| 5 | The switch's own code: `RaiseRenewalHandler.ApplyAsync` refuses when off, and tests pin the accepted values | built (e13650f4dc), not landed |
| 6 | Field security live, the full list from 405a and 064c section 6.1: `sprk_officetimezone`, grace end, due date; the `sprk_iprenewal` outcome, decision, actor and payment facts, and every other column the Settled test reads; `sprk_ipright.sprk_lifecycle` and `sprk_closedreasonid` (after 6a). Every writer listed first, none writing as the user. `-Verify` passes on the target environment | not live |
| 6a | IP's DEF-40 item (c): the stage change checks the caller's access, then writes as the app. Two Opus passes. Order per environment: deploy the BFF that carries it and pass uac-r2's gate; secure the two `sprk_ipright` columns and run `-Verify` (owner's go); check that a permitted user can still change stage and that a direct edit is refused | not built |
| 6b | Task 405h: the field-secured copy of the intent key (uac-r2 ruling 2026-12-22; replaces securing `sprk_event.sprk_intentkey`, which is an alternate key). Read, Create and Update secured, the app profile granting all three. Order: add the column secured, `-Verify`, deploy the BFF that writes and requires it. Never backfill older rows | not built |
| 7 | Native Create and Delete on `sprk_iprenewal` removed from the IP roles, and verified on the target environment | not done |
| 8 | All of it in one deployed build that has passed uac-r2's gate with the switch still off | - |
| 9 | Then the setting, as its own step, by uac-r2 on the owner's go | - |

Renewals planned while the switch was off are not replayed: the affected rights need a re-plan (405g).

## What later tasks owe

Settled creates no Task, and two Settled cases can be reversed. The task that reverses one must create the period's ordinary open Tasks, with a test, because the stored plan will not. uac-r2 makes this a condition for turning the switch on in any environment:

- **405e (reconcile):** a person's Abandon changed to Pay or Hold.
- **405d (reinstatement):** a lapsed right reinstated.

## Known limits

- W5 trusts the stored outcome, decision and actor (#4395, DEF-40), so a wrong stored value could answer Settled and suppress Tasks. Field security on those columns closes this, and the switch stays off until it is live.
- The client reverses between W5's confirmation and the record's creation. 405f's cross-check must cover it (uac-r2).
