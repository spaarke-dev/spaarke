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

## Turning the renewal switch on: the one list (uac-r2, revised 2026-12-22)

`Rules:IpRenewals:Enabled` is off by default. This list is **per environment**, and it is the only copy: other notes point here. uac-r2 checks against it and makes the settings change. This file says what is required; the evidence and reasons are in the shared session notes, not in the repository.

| # | Required before the switch goes on | State on 2026-12-22 |
|---|---|---|
| 1 | IP 064c-1 to 064c-4 reviewed and landed | 064c-1 built, in test |
| 2 | 405b and 405c reviewed and landed, including 405b's refusal of engine renewal Tasks on the event complete route | both in progress |
| 2a | 408b part B's close and confirm half is live, and a screen people use offers the renewal close; until then the event routes complete a renewal Task as before. Interactive commit stays off and is not a condition | can start (uac-r2 2026-12-22) |
| 3 | IP's PeriodStanding commit reviewed (with 405c) and landed | in progress |
| 4 | 405d and 405e landed. 405e: a test that a period reopened from Abandon gets its open Tasks back. 405d: a test that a reinstated right gets the Tasks of the first period above the reinstatement's limit that could still be paid on the day of the reinstatement, also when it is due and in grace, and never those of a period at or below the limit | 405d: slices 1 and 2 of 9 built (`task-405d-reinstated-rights.md`); the switch stays off until all nine are in |
| 4b | 405f and IP's 064c-1 live together, so the planner and W5 choose the same instruction level for every period; one shared test table proves it on both sides (uac-r2 2026-12-22) | 405f built, not yet reviewed or landed: the planner passes all 57 cases of the shared table (`task-405f-instruction-levels.md`); 064c-1 agreed by uac-r2 at dedc0288b9 |
| 4c | No renewal service start date is set on real data until IP's 064c-3, the job that judges recorded periods again, is live (uac-r2 2026-12-22) | not started |
| 4a | 405g, immediate re-planning. **Proposed to move** to after the switch; it stays required until the owner agrees (the owner named it a condition in IP's OQ-12) and the daily check covers what row 6 lists | not started |
| 5 | The switch's own code: `RaiseRenewalHandler.ApplyAsync` refuses when off, and tests pin the accepted values | landed on IP's branch, f6cb4619b8 |
| 6 | **Daily renewal check (405k to 405q):** every right in scope is planned from today's facts and compared with what is stored; a missing, different, changed or unplannable renewal is shown to a person on a screen they already use, and a missing evaluation is started. It also takes over from 405g: the first run finds and raises every period planned while the switch was off, at a limited rate, with a visible finish, before anyone relies on the switch; open Tasks of a settled period are shown; and a period reopened after it was settled gets its Tasks if 405d or 405e doesn't do it. The first run also lists renewal Tasks closed before switch-on whose period has no outcome in IP, and a person confirms each; a payment is never inferred from a closed Task. A close refused because IP has no row for the period is shown too | shape agreed by uac-r2, with conditions |
| 6a | Every path that writes a renewal holds the per-right lease and compares today's facts with the plan's before it writes, so an older plan never replaces newer dates (405n, 405o; uac-r2 2026-12-22) | not started |
| 6b | W3 takes a required expected row state (a version, or no row) from the engine's guard and answers "changed" when it differs; updates of the period's Tasks are conditional on the version read under the lease (uac-r2 2026-12-22) | asked of IP; with 405n |
| 6c | "Plan this period again" (405s): a checked, recorded administrator step for findings a person can't end otherwise; tests that a renewal IP refused after the close, and one that is paid but closed another way, can each be ended (405m) (uac-r2 2026-12-22) | shape agreed, brief written |
| 6f | No open engine due or grace Task of a period IP reads as finished stays unnoticed: the daily check shows it (`open_tasks_left`, 405k; shown to a person by 405m), and 405n's executor guard gives a finished period no new Task (uac-r2 2026-12-22) | 405k in review; 405m and 405n not started |
| 6d | Customer environments only, not DEV: IP's checked correction of its own renewal record, and a way to record "not payable" and "cancelled" for a period in IP (uac-r2 2026-12-22) | IP DEF-46 (#4474) and DEF-47 (#4475); not started |
| 6e | The Console shows the engine's notices (#4477), before any engine notice or the reminder sweep is switched on. Findings themselves are Tasks and do not depend on it | not started |
| 6x | Customer environments only, not DEV: an alert outside the service fires when no completed check has been logged for 26 hours. Creating it is a live step on the owner's go | not started |
| 7 | **Engine Task seal (405h):** one field-secured value over the key and every stamp that never changes after create; `Verified` recomputes it, and a mismatch or a missing seal is not verified and is shown to a person. Rows without a seal are never backfilled. W5 takes the right and period only from sealed values verified in the same request | in the session notes |
| 7a | **Correcting a date (405r):** a checked step changes an engine Action's base date and the dates computed from it, and ends on verified rows. The form's date field is read-only on engine rows and its refusal names the step | in the session notes |
| 8 | **Renewal rows:** the engine-written and decision columns of `sprk_iprenewal`, with periods covered, right and design item, are writer-only and then field-secured. The Settled test reads only columns on this row, and nothing infers a payment from the payer | in the session notes |
| 9 | **Stage, lifecycle and closed reason:** the typed stage change checks as the user and writes as the app (DEF-40 (c)), then the three columns are secured, Read kept | in the session notes |
| 10 | **The six instruction columns** on right and family: writer-only and deployed, then secured, Read kept, in one live step. If this runs before 064c's typed path ships, the owner's go says that nobody can set a renewal instruction there until it does | in the session notes |
| 11 | **Parent and family links:** the typed change checks as the user, shows which periods, instruction or scope would change, and writes as the app; then secured, Read kept, column audit on. No per-right exception | in the session notes |
| 12 | **Grant and registration dates:** the same typed change as the filing date, refused on the generic, chat, playbook and mapping paths | in the session notes |
| 13 | **Reference tables:** filing types change only through the admin route; the four reference tables are audited; the creating Action code is on the refused list | in the session notes |
| 14 | 405i: a rule that sets the service-start flag is refused at save, publish, import and planning | in the session notes |
| 15 | **Application identity:** changing it is forbidden without a migration, and engine rows another application created read as "history can't be read", never as no history | in the session notes |
| 16 | The planner and W3 read the same renewal history | in the session notes |
| 17 | 405j: the classified input list and its guard landed | in the session notes |
| 18 | The engine Task values that do change (run, confirmation, outcome, provenance) are field-secured, once the writer inventory shows no user writer | in the session notes |
| 19 | Create and Delete on `sprk_iprenewal` are held by no IP role, verified on the target environment | in the session notes |
| 20 | All of it in one deployed build that has passed uac-r2's gate with the switch still off, `-Verify` passing | - |
| 21 | Then the setting, as its own step, by uac-r2 on the owner's go | - |

uac-r2 (2026-12-22): immediate re-planning (405g) may follow the switch once row 4a is settled.

Renewals planned while the switch was off are not replayed by the switch itself: the first daily check raises them (row 6).

## What later tasks owe

Settled creates no Task, and two Settled cases can be reversed. The task that reverses one must create the period's ordinary open Tasks, with a test, because the stored plan will not. uac-r2 makes this a condition for turning the switch on in any environment:

- **405e (reconcile):** a person's Abandon changed to Pay or Hold.
- **405d (reinstatement):** a lapsed right reinstated: the periods after the lapsed one, never the lapsed period's own Tasks (uac-r2, D5 of the decision-change note).

## Known limits

- W5 reads the stored outcome, decision and actor; row 8 is required for them.
- The client reverses between W5's confirmation and the record's creation. 405f's cross-check must cover it (uac-r2).
