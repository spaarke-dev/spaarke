# Wave 4c adversarial review (tasks 206, 207, 208 + fixes)

> 2026-12-09. One opus adversarial pass over 745723aff2 (206), 7de5bd402f (207), a7ae6e9b29 (projection recorded milestone; bitemporal tests), 7af3413f00 (R4a-8 MG-17), 8cb949e2c2 (D-206-1/-2), be7a105f2d (R4b-1), 27dddb0d6c (load-test csproj), 09d3fd55b2 (208). Golden on a scratch extract: 208 cases, 0 failed; ~25 golden dates hand-checked against `calendars/USPTO.json`.

## Fix-now (F)

| # | Class | Finding | Fix owner |
|---|---|---|---|
| R4c-1 | F2 | US rules match only `US-*` codes (plus `XX-TM-MD`, `XX-TM-TRANS`, `XX-DES-HD`). IP also accepts generic `XX-PAT-APP`, `XX-PAT-NP`, `XX-TM-APP`, `XX-DES-APP` at US (IP task-016 notes: "XX-PAT-NP and US-PAT-NS at US... the BFF accepts both"). A US right on a generic code gets no deadline and nothing reports it (e.g. a granted national-stage patent on `XX-PAT-NP`: no maintenance fee). Also the 205 US/PAT rules | IP (preferred: reject a generic code at an office with its own row - asked 2026-12-09); interim content: add the accepted generic codes to the US rules + golden cases |
| R4c-2 | F2 | `US-TM-RENEWAL(-NEXT)` and `US-TM-S71-TEN-YEAR(-NEXT)` start only at REGISTERED / IN_GRACE_PERIOD / UNDER_CANCELLATION. A registration milestone recorded while the stage still lags at ACCEPTED_AWAITING_REGISTRATION returns Nothing (`CyclePlanner.cs:210`), no diagnostic, never re-triggered: the ten-year renewal is never docketed. 206 guarded the same lag; 207 did not | content: accept ACCEPTED_AWAITING_REGISTRATION (the milestone is evidence of registration) + golden case |
| R4c-3 | F2 (conservative reading) | D-206-1 counts every cycle's grace end from the anchor. Right for maintenance fees (37 CFR 1.362(e), anniversary). Trademarks run grace 6 months after the end of the period (15 USC 1059(a), 37 CFR 2.182): registration 2000-02-29, period 3 due 2030-02-28, engine now 2030-08-29, conservative 2030-08-28. The Section 8 sixth-year grace member (+6Y6M in one step) has the same reading | core: per-cycle choice of grace origin (anchor or due), default unchanged; content: trademark cycles and the S8 member use the due-relative (earlier) reading; 29-Feb trademark golden cases; counsel to confirm (owner questions) |
| R4c-4 | F4 | The recorded-milestone branch in `ProjectionRun.Expected` (~177-196) builds its start with `OpenPeriod = null`, so `IsReal` (~422) never skips the right's open renewal period: a recorded grant with `renewal.openPeriodNumber` 1 and a lagging stage lists period 1 again as a Computed projected item beside the real Task | core |
| R4c-5 | F4 | `FromAnchor` doc comment claims equality with "unrolled due +/- period" where no month clamps; false when the due offset carries days (P1M10D, grace P1M, base 2020-01-25: old 2020-04-06, new 2020-04-04). No current rule combines them | core: fix the comment and add an analyzer/validator check rejecting day-carrying due offsets combined with a month grace or window on cycles |

## Known limits (K)

- **K-4c-1** MG-17 filing-type table has no treaty groups (`XX-TM-MD`, `XX-DES-HD` only at BX, EM, OA). No current false negative (all unflagged filing-date drafts are narrowed to no-parent codes). 10 divisional-only drafts unflagged as "Local Filing Date" (CN-PAT-L1398, DE-PAT-L3443, EP-PAT-L1744, EP-PAT-L1808, EP-PAT-L4025, JP-PAT-L2897, KR-PAT-L2012, ANY-PAT-L2873 and sibling, MULTI-PAT-L3482) need the legacy field checked at promotion.
- **K-4c-2** `IpFactDocument` earliest-ancestor date is the minimum over `parentChain` only; also take `parent.dates.filing` (cheap safeguard if a chain omits the immediate parent). Folded into the core fix.
- **K-4c-3** Benefit-claim golden cases set the derived fact directly; the reader is covered by `IpFactDocumentTests` / `IpFactMapperTests`.
- **K-4c-4** `effective.from` 1980-12-12 on the maintenance rules does not apply 1.362(a) (the cycle date governs); every affected patent long expired.

## Refuted

Maintenance-fee periods, grace, window and fee amounts (1.362(d)/(e)/(h)); trademark periods (S8, S9, S71, SOU, OA 3+3 from 2022-12-03, Madrid OA 6M, opposition 30 days, revival, transformation); design 15/14-year split, Hague IDS 3M, refusal 12M, CPA excluded for Hague; benefit claim later-of 4M/16M from earliest ancestor; ~25 golden dates incl. observed holidays; month-end cycles unchanged by the anchor fix; parent null -> NotApplicable, partial chain -> Unknown; `expect.renewals` (wrong/missing/extra renewal fails, absent optional field = must not carry); load-test csproj; catalog move to GENERIC.
