# Task 207 — US trademark pack and Madrid designations into the US (draft - not counsel-verified)

Status: complete (2026-12-08), with one golden dependency open (D-206-2, below). All content is draft: 12 rules `migrated-draft`, 2 `authored-draft`, nothing `verified`.

## What shipped

| Area | Files |
|---|---|
| Rules | `content/docketing/rules/US/TM/*.json` — 14 rules (10 DeadlineFamily, 4 CycleSchedule) |
| Catalog | `content/docketing/catalog/US-TM.json` — 21 Action types (1 milestone, 6 Office events, 7 filings, 7 completion Actions), 12 Task types, stage mirror (REGISTERED, IN_GRACE_PERIOD, UNDER_CANCELLATION; release `ip-ref-2027.1`) |
| Parameters | `content/docketing/parameters/US-TM.json` — US.TM.OA.RESPONSE_PERIOD (P3M from 2022-12-03), US.TM.OA.EXTENDED_RESPONSE_PERIOD (P6M from 2022-12-03), US.TM.MADRID.OA.RESPONSE_PERIOD (P6M from 2003-11-02) |
| Golden cases | `content/docketing/golden/US/TM/{ruleKey}.json` — 14 files, 55 cases, format `rule-golden-v1` |

### Rules by origin

| Rule | Type | Origin |
|---|---|---|
| US-TM-OA-RESPONSE | DeadlineFamily | migrated L3670, L3682 (corrected: 3-month working date + extended 6-month terminal) |
| US-TM-OA-FINAL | DeadlineFamily | migrated L607 |
| US-TM-OA-RESPONSE-MADRID | DeadlineFamily | migrated L3791 (corrected: the draft mixed a Madrid route with national codes and could never match) |
| US-TM-OA-FINAL-MADRID | DeadlineFamily | authored |
| US-TM-OPPOSITION-PERIOD | DeadlineFamily | migrated L3179 |
| US-TM-SOU | DeadlineFamily | migrated L595, L596, L597, L3377 (tiered extensions, 36-month bar) |
| US-TM-REVIVAL-PETITION | DeadlineFamily | migrated L626 |
| US-TM-S8-SIXTH-YEAR | DeadlineFamily | migrated L1187, L4005 (Section 8 + optional Section 15) |
| US-TM-RENEWAL | CycleSchedule (RENEWAL_TERM) | migrated L1033, L1211 |
| US-TM-RENEWAL-NEXT | CycleSchedule | migrated L1033, L1211 (written by task 207 for the Q-109-9 completion re-entry; fires on US.TM.RENEWAL.FILED) |
| US-TM-S71-SIXTH-YEAR | DeadlineFamily | migrated L1234, L1869 (task 004 spike US-TM-MADRID-S71, corrected base, first period and grace) |
| US-TM-S71-TEN-YEAR | CycleSchedule (MAINTENANCE) | migrated L1234, L1869 |
| US-TM-S71-TEN-YEAR-NEXT | CycleSchedule | migrated L1234, L1869 (completion re-entry; fires on US.TM.S71.TENTH_YEAR.FILED) |
| US-TM-MADRID-TRANSFORMATION | DeadlineFamily | authored |

Pattern reuse: the renewal series follows task 206 (`rules/US/PAT-MAINT`): a milestone Action starts the series (here `ASSET.REGISTRATION.RECORDED`, `recordsFact asset.dates.registration`) and a `-NEXT` rule in the same slot fires on the completion Action. No `US.PAT.*` code is redefined; `ASSET.FILING.RECORDED` / `ASSET.NATIONAL_PHASE_ENTRY.RECORDED` (in `catalog/US-PAT.json`) are not used by TM. Trademark abandonment uses its own `US.TM.ABANDONED.NOTICE` (task 205: `ABANDONED.NOTICE` is patent/design only).

### Review backlog (not promoted)

| Reason | Legacy rows |
|---|---|
| Contentious TTAB trial / inter partes and default (U-14 unanswered: deferred) | L3184-L3200, L3310, L3311, L3197 |
| Firm-practice reminders / status checks | L3272 (suspension letter, no response due), L3667, L3969 |
| Regime ended (pre-2022-12-03 single 6-month OA period, all past) | L602 |
| Signal mapping, not a rule (task 209: map to US.TM.OA.ISSUED) | L3692 (priority action) |
| Post-registration Office action (G207-03) | L3792 |
| Other areas | drafts under `drafts/rules/ANY/TM` and `WO/TM` (IR renewal belongs to the WO pack) |

## CLI results (final run, 2026-12-08)

- `validate content/docketing`: 41 rules, 4 catalogs, 2 parameter sets, 0 errors, 0 warnings, exit 0.
- `analyze content/docketing --with-validator --stage publish --ip-filing-types <ip-module-r1 sprk_ipfilingtype_ref.json>`: 0 errors, exit 0, 6 warnings, none in US/TM (SA131 x5 and SA211 belong to US/PAT and US/PAT-MAINT). First run had 9 errors in US/TM, fixed: SA141 (REGISTERED, UNDER_CANCELLATION not mirrored: stage mirror added to the catalog) and SA149 (route codes cannot be checked without an IP route list: the `asset.filingType.routeCode in [MADRID_DESIGNATION]` tests were removed from the 6 Madrid rules; filing type `XX-TM-MD` already implies the route, and the US office scope limits the designation to the US).
- `golden`: date 122 active / 0 failed; fact 11 fixtures / 0 failed; rule 41 files, 171 cases for 41 of 41 rules. US/TM: 50 of 55 cases pass; the 5 failing are the positive CycleSchedule cases (US-TM-RENEWAL x2, -RENEWAL-NEXT, -S71-TEN-YEAR, -S71-TEN-YEAR-NEXT), failing only with "unexpected intents of kind RaiseRenewal" — their Task dates match. Same cause as the 26 US/PAT-MAINT failures: the runner does not read `expect.renewals` yet (D-206-2, another agent is adding it to `RuleGoldenSuite.cs`). The `renewals` expectations are written in task 206's format and were computed by hand (windowOpen = unrolled due minus 1 year; graceEnd = unrolled due plus 6 months, rolled; nextRenewal = rolled due). Re-run golden after D-206-2 lands; exit 0 is expected then.
- `dotnet test tests/unit/Spaarke.Rules.Tests`: 2492 passed. `dotnet test tests/unit/Spaarke.Rules.Cli.Tests`: 134 passed (first attempt failed to compile on a concurrent `Timeline/ProjectionRun.cs` edit; passed on retry).

Golden coverage against the acceptance criteria: completed renewal producing the next renewal from the new expiry = `US-TM-RENEWAL-NEXT/completed-renewal-next-from-new-expiry` (registered 2017-03-14, renewed, period 2 due 2037-03-14 = new expiry, rolled 2037-03-16); "not applicable" producing nothing = `US-TM-OA-RESPONSE/neg-before-2022-regime`, `neg-madrid-extension`, `neg-patent` and the `neg-*` cases in every file, plus NotApplicable closes on abandonment; Section 71 Madrid designation = `US-TM-S71-SIXTH-YEAR/madrid-designation-s71`, `US-TM-S71-TEN-YEAR/madrid-designation-p1`, `US-TM-S71-TEN-YEAR-NEXT/p2-after-p1-filed`. Every date was checked with an independent script over `calendars/USPTO.json` (weekends + closed days), not with the engine. All golden dates are within the calendar coverage (to 2037-12-31).

## Gaps recorded in the rules (G207-xx)

| Id | Gap |
|---|---|
| G207-01 | The 6-month (extended) OA date is shown as a Task before any extension is filed; it is reachable only with an extension filed and paid within 3 months. |
| G207-02 | A request for reconsideration of a final action does not stay the time to appeal (TMEP 715.03); the group closes on a response only after a person confirms. |
| G207-03 | Post-registration Office actions (L3792) not covered; regime and effective date unclear. |
| G207-04 | Final actions on Section 66(a) extensions use the same 6-month period; confirm. |
| G207-05 | Extensions of time to oppose (37 CFR 2.102(c)) are not computed; the Task is a check at day 30. |
| G207-06 | Request to divide after the notice of allowance: the child inherits the parent's SOU dates; no anchor exists (`asset.parent.dates` has no allowance date). |
| G207-07 | 37 CFR 2.66(a)(2) (no notice of abandonment received) is not modelled. |
| G207-08 | Supplemental Register is not in the facts; Section 15 does not apply there. |
| G207-09 | The Section 8 / Section 71 window opening (5th anniversary) is shown in the description only. |
| G207-10 | Divided registration: confirm `asset.dates.registration` of a child divided after registration holds the original registration date (IP/onboarding). |
| G207-11 | Period numbering: period N = N x 10 years from registration; pre-1989 registrations had 20-year terms; imported renewal history must use this numbering (IP/onboarding). |
| G207-12 | Per-class / partial renewal (Q-109-6) and an instruction Task before the renewal are not modelled. |
| G207-13 | Section 15 for a registered Section 66(a) extension is not modelled. |
| G207-14 | Transformation counts from the IR cancellation date (the Action base date); confirm the source of that date. |
| G207-15 | Review R4c-2 (fixed 2026-12-09): the ten-year renewal (US-TM-RENEWAL, -NEXT) now also starts at ACCEPTED_AWAITING_REGISTRATION and AWAITING_STATEMENT_OF_USE, and the Section 71 ten-year declaration (US-TM-S71-TEN-YEAR, -NEXT) at ACCEPTED_AWAITING_REGISTRATION (no SOU stage for a 66(a) extension, 15 U.S.C. 1141h(a)(3)); the catalog stage mirror lists both stages. Residual: a registration milestone recorded while the stage lags further back (PUBLISHED_FOR_OPPOSITION, UNDER_OPPOSITION, EXAMINATION) still plans nothing, with no diagnostic and no re-trigger (`CyclePlanner` returns Nothing); kept as a negative golden case. |
| G207-16 | Review R4c-1: `XX-TM-CONV` (conversion of an EUTM) is valid only at EU member-state offices in IP's filing-type data (treaty group EU, "Any EU member state"; EUTMR Art. 139), so no US rule lists it; IP confirms the generic codes valid at US are only XX-DES-HD, XX-TM-TRANS and XX-TM-MD (IP task 022, d6a70624aa). Closed. |

**D207-1 (decision, owner question):** the next-renewal rules anchor on `asset.dates.registration` (period N due registration + N x 10 years), not on `asset.dates.expiry`. Reasons: the cycle planner selects period numbers from one fixed base and cannot use an expiry that moves; for every US renewal after the first the two give the same date (registration + N x 10 years is the expiry after N-1 renewals); task 109's tests read the base fact; and an until-expiry guard would silently drop the next renewal if no one advances the expiry (OQ-3, who writes `dates.expiry`, is open, so no expiry FieldDerivation is authored — task 108 notes). This deviates from the brief's "reads the expiry" wording.

**Filing-date clarification (coordinator):** no TM rule anchors on `asset.dates.filing`. Prosecution rules count from the Office event (Action base date); maintenance counts from `asset.dates.registration`. Divided (US-TM-DIV) and transformed (XX-TM-TRANS) rights are therefore unaffected by the own-filing-date rule, except the two recorded gaps G207-06 (SOU dates of a child divided after allowance) and G207-10 (registration date of a child divided after registration).

## Owner / counsel questions

1. D207-1: accept the registration-date anchor for the next renewal (with OQ-3 open), or require an expiry-based anchor once OQ-3 names the writer?
2. G207-01: show the extended 6-month OA Task from the start (current), or only after an extension is filed?
3. G207-05: compute opposition extensions (30 days, then 60/90 days) as Tasks for the opposer side, or keep the single day-30 check?
4. G207-12: per-class renewals and a renewal-instruction Task (firm practice) — needed for R1?
5. G207-13 / G207-08: model Section 15 for Section 66(a) extensions and exclude the Supplemental Register (needs a register fact from IP)?

## Hand-offs

- **Main session:** move `ASSET.REGISTRATION.RECORDED` (milestone, `recordsFact asset.dates.registration`) to `catalog/GENERIC.json` — every registered-right area needs it. Risk: if 208 (US designs) defines its own copy, the catalog would hold a duplicate code.
- **209 (US signal map):** map the priority action (L3692) to `US.TM.OA.ISSUED`; post-registration OAs stay unmapped until G207-03; the IR cancellation signal to `US.TM.MADRID.IR.CANCELLED`.
- **IP / onboarding:** G207-10 (registration date of a divided registration) and G207-11 (renewal period numbering for imported history).
- **WO pack:** IR renewal at WIPO (10 years from the IR date) is not in US/TM.
- **212 (counts):** 14 rules (12 migrated-draft, 2 authored-draft), 55 golden cases, 21 Action types, 12 Task types, 3 parameters.
- **405:** S71 ten-year uses `periodKind MAINTENANCE`, US renewal `RENEWAL_TERM`; both `basisDateKind REGISTRATION`.
- **D-206-2 owner:** the 5 TM cycle cases need `expect.renewals` support; no TM change is needed when it lands.

## Wave 4c content, R4c-3 (grace origin for trademarks)

- The four trademark cycles (`US-TM-RENEWAL`, `-NEXT`, `US-TM-S71-TEN-YEAR`, `-NEXT`) set `graceAndWindowFrom: due`: the 6-month grace runs after the end of the period (15 USC 1059(a), 1141k(a)(2), (c); 37 CFR 2.182, 7.36), and the window opens one year before that end. Patents keep the default `anchor` (37 CFR 1.362(e)).
- The Section 8 and Section 71 sixth-year grace members are `plus P6Y`, `graceAfter P6M`, roll, so a 29-February registration gives sixth year 2026-02-28 (2020 registration) and grace 2026-08-28, not 2026-08-29. The 5-year window opening is shown in the description only (G207-09), so there is no member to change.
- Golden (8 cases, all with a 29-February registration or certificate): period 3 of a 2000-02-29 registration is due 2030-02-28, grace end 2030-08-28, window 2029-02-28 (renewal and next); period 3 of a 2004-02-29 certificate is due 2034-02-28, grace end 2034-08-28, window 2033-02-28 (ten-year and next); sixth year of 2024-02-29 is 2030-02-28 with grace 2030-08-28; sixth year of 2020-02-29 is Saturday 2026-02-28, rolled to Monday 2026-03-02, grace Friday 2026-08-28 (S8 and S71). Dates were checked with a separate script against `calendars/USPTO.json`.
- Open for counsel (owner question): whether the grace period runs from the clamped last day of February (the reading here, earlier by one day) or from the registration anniversary; the earlier date is the conservative docket.
rework: none — task 207
