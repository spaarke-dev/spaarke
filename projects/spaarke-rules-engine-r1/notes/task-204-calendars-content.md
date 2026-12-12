# Task 204 - office calendars USPTO, EPO, WIPO (content): decisions, deviations, gaps

Status: content authored 2026-12-08, draft, not counsel-verified (`assurance: authored-draft`). Files: `content/docketing/calendars/{USPTO,EPO,WIPO}.json`, `EPO-offices/{EPO-MUNICH,EPO-THEHAGUE,EPO-BERLIN}.json`, `SOURCES.md`. Tests: `tests/unit/Spaarke.Rules.Tests/Calendars/ProductionCalendarTests.cs`; the golden runner `Dates/GoldenDateCorpus.cs` gained an optional `CalendarBinding` so the same scenarios run against the production calendars (FIX-X mapped to X).

## What exists

| Calendar | Zone | Coverage | Closed days | Provisional | Sources |
|---|---|---|---|---|---|
| USPTO | America/New_York | 2015-01-01 to 2037-12-31 | 278 | 123 (2027 onward) | 26 |
| EPO (union of the three) | Europe/Berlin | 2015-01-01 to 2028-12-31 | none of its own | via members | 4 (two fictions) |
| EPO-MUNICH | Europe/Berlin | 2015-2028 | 210 | 12 (2028) | 15 |
| EPO-THEHAGUE | Europe/Amsterdam | 2015-2028 | 177 | 8 (2028) | 15 |
| EPO-BERLIN | Europe/Berlin | 2015-2028 | 176 | 9 (2028) | 15 |
| WIPO | Europe/Zurich | 2015-2028 | 100 | 4 (2027-2028 Easter days) | 15 |

Every closed day cites a `sourceRef` that resolves to a `sources` entry on an official host (epo.org, uspto.gov, content.govdelivery.com, opm.gov, law.cornell.edu, wipo.int); a test fails on any other host. Every URL was fetched and read on 2026-12-08.

## Deviations from the brief and the fixtures

1. **USPTO coverage reaches 2037, not 2028.** Four active golden scenarios (case-006, case-006/p1y, case-044, case-003/feb29-plus-12m) compute dates in 2029 and 2037 and FIX-USPTO covers 2016-2037; with 2028 coverage they return `OutsideCalendarCoverage`. 2029-2037 are computed from 5 U.S.C. 6103 (sourced to `USC5-6103`) and marked provisional, as are 2027-2028 (sourced to OPM). Lowering coverage was not an option under the task's escalation rule; extending it is the owner decision below.
2. **recordedAt of the December 2025 closure (24 and 26 December).** The fixture records it at 2025-12-29 (the OG notice date). The production calendar records 2025-12-23T19:15:00Z, the USPTO bulletin that announced it (`USPTO-BULLETIN-20251223`), because that is when a user could first know. The OG notice (`USPTO-OG-1542-393`, 2025-12-29) is listed as corroboration. Golden case-013 (calendarKnownAt before the announcement) still passes against production.
3. **Corrected URLs.** The EPO A101 notice is at `2022/11/a101` (the `2022/12` URL in the fixture 404s); `uscode.house.gov` returned 404, so the Legal Information Institute copies are cited for 5 U.S.C. 6103 and 35 U.S.C. 21. The fixture WIPO placeholder is not used.
4. **The 2015-12 shutdown notice** (USPTO-CLOSING-20151222) is treated as a closure day like any other; its title was shortened to the 200-character limit.

## Provisional policy

- USPTO: nothing is published for 2027 onward. 2027-2028 follow OPM's list; 2029-2037 are computed.
- EPO filing offices: the 2027 notice (OJ EPO 2026, A30) is published; 2028 holds only the pattern-derived days (fixed holidays and Easter-based ones) sourced to A30 and marked provisional.
- WIPO: 2027-01-01 is published (PCT Newsletter 11/2026); the 2027 annual list is not. Only Good Friday and Easter Monday of 2027 and 2028 are carried (provisional, sourced to `PCT-NL-2025-12`, which shows the pattern).

## Gaps (not invented; listed instead)

- EPO 2028: bridging days and other discretionary closing days are unknown until the notice is issued.
- WIPO 2027-2028: the annual list is not published, so only the Easter-based days (Good Friday, Easter Monday) are carried. Other International Bureau non-working days of those years are absent, so **a roll inside 2027-2028 can land on an unlisted WIPO closure**. Intra-year amendments to the annual list were checked for 2015 only (`PCT-NL-2015-02`, 2015-09-23).
- USPTO: closures after 2026-02-05 and any closure without a notice found; the same-day announcement of an unscheduled closure precedes the signature date used as `recordedAt`.
- EPO: the 2021-01-06 closing detail per office; the DPMA closing day of 2019-03-08 is excluded (a German authority, not an EPO notice).
- WIPO: `recordedAt` is the newsletter month end, not the actual publication day.
- The `effectiveFrom` of 2008-01-01 on the `EPO.R126` ten-day fiction is unverified: the date was not confirmed against a source that states the entry into force.

## Open questions for the owner

1. **EPO.R126 after CA/D 2/26.** OJ EPO 2026, A27 deletes Rules 126-128 EPC from 2027-04-01. The fiction window in `EPO.json` has no `effectiveTo` on the excess-extension entry; confirm whether notifications from 2027-04-01 should stop using it (what replaces it is a legal-reading decision, not guessed here). The calendar description flags it.
2. **Provisional policy and the USPTO 2037 extension** (deviation 1): accept, or confine USPTO to 2028 and alter the four golden scenarios.
3. **Ship pattern-derived provisional days?** EPO 2028 and WIPO 2027-2028 hold derived days; a roll can still hit an unlisted closure (WIPO especially). Alternative: shorten WIPO coverage to the last published year (2026) and let later rolls return `OutsideCalendarCoverage`, which is the safer failure and the engine's defined outcome. This lowers a coverage target, so it was not done without an owner yes.
4. **recordedAt conventions** (notice signature vs first announcement; month end for PCT Newsletters).
5. **Golden case-013** recordedAt change (deviation 2) is a behaviour-neutral correction; confirm.
6. **No active golden scenario names FIX-WIPO** (case-031 is `unconfirmed` and skipped), so WIPO is covered by a direct roll test (`Wipo_RollsOverEasterAndWeekend`) only until case-031 is confirmed.

## Verification

`dotnet test tests/unit/Spaarke.Rules.Tests --filter ProductionCalendarTests`: 137 passed, 0 failed (loads all six calendars with `CalendarLoader`, source resolution and host check, no `verified` label, provisional years match policy, bitemporal views, EPO union, outside-coverage returns no date, every active golden scenario naming a fixture calendar run against production). Full suite result is in the task report.
