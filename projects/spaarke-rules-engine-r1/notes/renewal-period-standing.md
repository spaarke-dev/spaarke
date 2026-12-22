# How the engine learns whether a renewal period stands abandoned (405c with IP 064c)

Agreed between rules-engine-r1 and ip-module-r1 on 2026-12-22. uac-r2 has ruled on the test and the alternatives (see the 405c POML); its answer on the **Settled** value is pending. IP builds the field; the engine reads it.

`IpRenewalWriteResult.PeriodStanding`: required, no default at the call site. W5 sets it under the right's lease, judged in this order:

| Value | When | Engine creates |
|---|---|---|
| Settled | The row is finished another way: a person's own Abandon, paid, paid by another channel, not payable, cancelled, or a lapse W5 positively read. Judged first, before scope and instruction | neither side; Tasks that exist are left alone; logged and counted as its own reason |
| StandingAbandoned | W5's standing entry answered Written or AlreadyWritten, derived DO_NOT_RENEW, its Decision Record is intact, and the row's outcome is Abandoned | the closed record, under uac-r2's table |
| Open | Everything else, and whenever in doubt: W5 refused or did not decide, a person's Pay or Hold, Monitor only, no intact record, an Abandon with no actor, an unreadable closed reason, an older standing Abandon whose instruction changed | the ordinary open due and grace Tasks |

Unavailable is not a value: W3 answers `standing_pending` and the engine retries. On an AlreadyWritten re-send W5 needs one more query, to find its record; a fault there is `standing_pending`.

## What later tasks owe

Settled creates no Task, and two Settled cases can be reversed. The task that reverses one must create the period's ordinary open Tasks:

- **405e (reconcile):** a person's Abandon changed to Pay or Hold.
- **405d (reinstatement):** a lapsed right reinstated.

## Known limits

- W5 trusts the stored outcome, decision and actor (#4395, DEF-40), so a wrong stored value could answer Settled and suppress Tasks. IP has raised this with uac-r2.
- The client reverses between W5's confirmation and the record's creation. 405f's cross-check must cover it (uac-r2).
