# Date edge-case golden corpus

> **Draft, not counsel-verified.** Every case and calendar here is `authored-draft` (written from the cited statutes, rules and office practice) or `migrated-draft` (case-051, from legacy rule data). Nothing is `verified` in R1, and the schema rejects that value.

Owner: task 002 of `spaarke-rules-engine-r1` (FR-02, FR-40). The cases are the contract for:
- **task 103**, the date library (`computed`): cases whose chain has no forward/backward roll;
- **task 104**, calendars, roll and notification fictions (`rolled`): every non-skipped case;
- **task 113**, the property, metamorphic and content-mutation suites;
- **task 005**, the 2020-10-02 migration regression (case-051);
- **task 109**, the CycleSchedule evaluator: the instalment table of legacy G10 (case-052).

Sources: `projects/spaarke-rules-engine-r1/notes/research-rules-ai-ipdata-2026-12.md` §3.3 (cases 1-38), spec FR-02 (extensions), `notes/review-legacy-rules-2026-12.md` §3 R5/R6 and §4 step 10.

## Layout

| Path | What |
|---|---|
| `../golden-case-v1.schema.json` | JSON Schema (draft 2020-12) for a case |
| `case-NNN.json` | One case per file, 52 files |
| `calendars/FIX-*.json` | Minimal fixture calendars, in task 001's `../../schema/calendar.schema.json` format (converted by task 104) |
| `validate_corpus.py` | Schema validation plus the cross-file acceptance checks |

## How a case reads

- `operatorChain` is a **flat step list** over the FR-01 operator set. `anchor` sets the current date (`from` an `inputs.dates` name, `firstNonEmpty` over an ordered list, or the reserved `actionFact`). Each later step transforms it. `as` saves the current value under a name, and `earliestOf` / `latestOf` / `cap` refer to saved names. Every tier starts from its own `anchor`; nothing is chained.
- **Month and year arithmetic** keeps the day number and clamps to the last day of a shorter month (NodaTime `PlusMonths`). Month end is never sticky; a rule that wants month end says `endOfMonth` (case-027, case-043).
- **`expected.computed`** is the value just before the chain's `roll` step. **`expected.rolled`** is the value after it. With no roll step, or `roll` mode `none`, they are equal (the validator enforces this).
- **`notificationFiction`**:
  - `EPO-10-DAY` goes after the anchor and adds 10 days. It applies to documents dated before 2023-11-01.
  - `EPO-7-DAY-EXCESS` goes after the period and adds the receipt delay beyond 7 days to the **end** of the period, before the roll (case-020 variant `excess-added-to-end` separates the two readings).
  - Both are the one `FIX-EPO` calendar fiction `EPO.R126` (task 001 format: `documentDatePlusDays` up to 2023-10-31, `documentDateWithExcessExtension` from 2023-11-01). The document date selects the entry; the golden fiction name is a check on which entry that is.
- **`inputs.calendarKnownAt`** is the bitemporal as-of for calendar entries: an entry whose `recordedAt` is later is invisible. Every case with a roll sets it, by default `2026-12-08T00:00:00Z`.
- **Variants** are sub-scenarios. A variant inherits any of `inputs`, `operatorChain` and `calendarRefs` it omits. A present `inputs` object **replaces** the case's inputs entirely; it is not merged. A variant may narrow its status to `reserved` or `unconfirmed`.
- **Extra expectations** for later tasks:
  - `ruleVersionApplied` (versioning, cases 035, 036 and 051);
  - `recalculation` before/after (cases 013, 022 and 045);
  - `submissions` and `sweeps`, with office-local dates and timeliness (cases 033 and 034);
  - `watch` (case-031);
  - `outcome` with `missingAttributes` (case-037 variant).

  In each of these cases the chain given is the chain the engine must end up applying, so a date-only runner can still check `computed` and `rolled`.
- **`source[].evidence`** uses the research tags: `V` checked against the primary text, `S` sourced from a notice or a secondary copy, `K` known but not re-checked in this task, `U` unverified, plus `legacy` and `spec`.

## Runner rules

Skip, and print the count of, every case or variant whose effective status is `reserved` or `unconfirmed`, and every case with `phase: 3` (task 103 brief). Current counts: 52 cases (90 variants); 41 active, 6 reserved, 5 unconfirmed; 4 in phase 3. One variant of an active case is unconfirmed (case-032 `us-designated`).

## Fixture calendars

| Calendar | Content |
|---|---|
| `FIX-USPTO` | Weekends, plus the regular Federal holidays 2016-2037 generated from 5 U.S.C. 6103. This includes the observed Friday and Monday days and Inauguration Days on weekdays. It also holds the 24 and 26 Dec 2025 ad hoc closures, recorded on 2025-12-29 (case-013). Other ad hoc closures, such as national days of mourning or earlier Christmas Eve orders, are **not** modelled. |
| `FIX-EPO-MUNICH`, `FIX-EPO-THEHAGUE`, `FIX-EPO-BERLIN` | 2027 closing days from OJ EPO 2026 A30, as cited by research §3.2 [V]. Which office each single-office day belongs to is **inferred**. Other years: weekends only. |
| `FIX-EPO` | The union of the three offices (`kind: union`, `members`, EPC R.134(1)), with the `EPO.R126` notification fictions. |
| `FIX-WIPO` | Weekends only. |
| `FIX-EUIPO` | Weekends and the synthetic 7-hour outage of 2027-03-17 (case-017). Left out by the conversion (its description says why): the 5-hour outage of 2027-03-10, which is not a closed day, and the EX-26-17 regional extension, which needs the reserved `appliesWhen` (case-018 stays reserved). |

The case dates were chosen to avoid days these fixtures do not model. Only case-012 lands on an observed Federal holiday; the oracle run below checks this. The fixtures are test data, not the production calendars of task 204. Since task 104 they use task 001's `calendar.schema.json`, the one calendar format with the one reader (`Spaarke.Rules.Calendars.CalendarLoader`); the former `$defs/fixtureCalendar` is gone. Each `coverage` states the range the corpus relies on; a roll that leaves it has no rolled date.

## Validation

Run from the repository root (needs `jsonschema` 4.18 or later):

```
python content/docketing/golden/date-edge-cases/validate_corpus.py
```

The script checks:
- every case against the schema, and every calendar against `../../schema/calendar.schema.json`;
- file name = id;
- at least 41 cases, with research cases 1-38 and cases 017, 018 and 038 present;
- a non-empty `source`;
- `computed` and `rolled` present unless the case is `reserved`;
- that every calendar referenced (by `calendarRefs`, roll steps and rule-version chains) exists, and that every calendar a step uses is listed in `calendarRefs`;
- that every union `members` entry exists and is an office calendar;
- that every `sourceRef` of a closed day or notification fiction is an id in the calendar's `sources`;
- that reserved constructs appear only in `reserved` scenarios;
- that every active date scenario, variants included, has both dates;
- that every `ref`/`refs` name is saved earlier with `as`;
- one entry per date in each calendar;
- `computed == rolled` when there is no roll.

Result on 2026-12-08:
- `cases=51 variants=88 active=40 reserved=6 unconfirmed=5 phase3=4 calendars=7 errors=0`, exit code 0.
- All 14 must-fire controls, planted on a scratch copy, failed as they should: empty source, missing calendar, step calendar missing from `calendarRefs`, deleted case-017, null `rolled` on an active case, null dates on an active variant, assurance `verified`, a reserved operator in an active case, an unknown property, a missing chain, a dangling `cap` ref, a duplicate calendar date, `computed != rolled` without a roll, and an unknown operator.
- An independent reference evaluator, kept outside the repo, recomputed all 136 date scenarios plus the sweep, submission and recalculation expectations: 0 mismatches.

Result after the task 104 calendar conversion (2026-12-08): the same counts, `errors=0`. Must-fire controls on a scratch copy each failed with one error: missing `timeZone`, dangling closed-day `sourceRef`, dangling fiction `sourceRef`, duplicate closed day, missing union member, a union member that is a union, an office code that is not ST.3, and an old-format property. The C# runner (`tests/unit/Spaarke.Rules.Tests/Dates/EdgeCaseCorpusTests.cs`) now checks every active scenario on both `computed` and `rolled`.

Result after task 109 added case-052 (2026-12-08): `cases=52 variants=90 active=41 reserved=6 unconfirmed=5 phase3=4 calendars=7 errors=0`, exit code 0. The CycleSchedule evaluator test `InstalmentTable_GoldenCase052` plans the same three dates from an instalment rule.

## Case index

| Case | Origin | Title | Jur. | Status | Phase | Variants |
|---|---|---|---|---|---|---|
| case-001 | #1 | Event on the 31st; period ends in a 30-day month | US | active | 1 | 1 |
| case-002 | #2 | Events on 29, 30, 31 January and 30 November with periods ending in February, leap and non-leap | US | active | 1 | 6 |
| case-003 | #3 | Event on 28 February (non-leap) + N months keeps the 28th; 29 February + 12 months | US | active | 1 | 2 |
| case-004 | #4 | Tiers from one anchor, never chained: US SSP 3 months, extension tiers, 6-month bar from 30 November | US | active | 1 | 6 |
| case-005 | #5 | EPO extension computed from the start of the original period | EP | active | 1 | 1 |
| case-006 | #6 | Year periods across a leap day: 12-month priority period from 29 February | WO | active | 1 | 3 |
| case-007 | #7 | Week and day periods crossing a DST change | US | active | 1 | 3 |
| case-008 | #8 | Composite periods: EP regional phase at 31 months, then 6 months from the R.161/162 communication | EP | active | 1 | 1 |
| case-009 | #9 | Due date on Saturday, Sunday, a holiday, and a holiday next to a weekend | US | active | 1 | 3 |
| case-010 | #10 | EPO: closure at one filing office only still extends the period | EP | active | 1 | 3 |
| case-011 | #11 | EPO year-end bridging days and a period ending on 24 December | EP | unconfirmed | 1 | 2 |
| case-012 | #12 | USPTO: holiday on a Saturday observed Friday; on a Sunday observed Monday | US | unconfirmed | 1 | 2 |
| case-013 | #13 | USPTO ad hoc closure announced late (24 and 26 Dec 2025) | US | active | 1 | 4 |
| case-014 | #14 | The statutory maximum lands on a closed day | US | active | 1 | 0 |
| case-015 | #15 | Dates that do not roll (roll none) vs a fee on the same date | US | active | 1 | 1 |
| case-016 | #16 | Different calendars for the same matter: receiving vs designated Office | WO | active | 1 | 3 |
| case-017 | #17 | EUIPO outage under 6 hours vs 6 hours or more | EM | unconfirmed | 3 | 1 |
| case-018 | #18 | Regional ad hoc extension for parties in one country (EX-26-17) | EM | reserved | 3 | 0 |
| case-019 | #19 | EPO communication dated before 1 Nov 2023 vs on or after | EP | active | 1 | 1 |
| case-020 | #20 | EPO document received 8+ days after its date | EP | active | 1 | 3 |
| case-021 | #21 | US mail date vs electronic notification date | US | active | 1 | 0 |
| case-022 | #22 | Base date corrected after tasks exist (re-mailed action) | US | active | 1 | 1 |
| case-023 | #23 | Event date vs the day after as the first day of the period | EP | active | 1 | 2 |
| case-024 | #24 | US extensions capped at the 6-month statutory period; SSP 2 vs 3 months | US | active | 1 | 5 |
| case-025 | #25 | EPO further processing from the loss-of-rights communication | EP | active | 1 | 0 |
| case-026 | #26 | Re-establishment: two limits, earliest wins | EP | active | 1 | 1 |
| case-027 | #27 | EP renewal fee due date and month-end surcharge period | EP | active | 1 | 2 |
| case-028 | #28 | US maintenance fee window, due date and grace | US | active | 1 | 5 |
| case-029 | #29 | US trademark Section 8 window and 10-year renewal cycles | US | active | 1 | 5 |
| case-030 | #30 | EU design renewal, grace and restitutio | EM | unconfirmed | 3 | 2 |
| case-031 | #31 | Hague refusal window 6 vs 12 months; silent close | WO | unconfirmed | 1 | 1 |
| case-032 | #32 | Hague deferment 30 months; shorter by declaration; US designated | WO | active; variant `us-designated` unconfirmed | 1 | 2 |
| case-033 | #33 | Filing around midnight office time vs firm time | US | active | 1 | 0 |
| case-034 | #34 | Office-local "today" at the miss sweep on a DST-change day | US | active | 1 | 1 |
| case-035 | #35 | Rule version boundary | GENERIC | active | 1 | 1 |
| case-036 | #36 | Rule changed retroactively (bitemporal) | GENERIC | active | 1 | 1 |
| case-037 | #37 | Missing attribute: cannot evaluate | US | active | 1 | 1 |
| case-038 | #38 | Two org rules matching the same scope (R2) | GENERIC | reserved | 3 | 0 |
| case-039 | R6(a) | Backward offset (minus) | GENERIC | active | 1 | 2 |
| case-040 | R6(a) | Roll backward | US | active | 1 | 1 |
| case-041 | FR-02; R6(b) | Anchor minus one day (shiftDays) | GENERIC | active | 1 | 2 |
| case-042 | FR-02 | First-non-empty anchor (priority else international filing date) | US | active | 1 | 1 |
| case-043 | FR-02 | Per-rule end-of-month | US | active | 1 | 2 |
| case-044 | FR-02 | Next cycle from the unrolled date | US | active | 1 | 1 |
| case-045 | R5 | Anchor asset date corrected: recalculation | US | active | 1 | 1 |
| case-046 | R5 | Milestone Action anchor: EP opposition period | EP | active | 1 | 0 |
| case-047 | R6(c) | Reserved: plusBusinessDays | US | reserved | 1 | 0 |
| case-048 | R6(d) | Reserved: nextFixedDate | GENERIC | reserved | 1 | 0 |
| case-049 | R6(e) | Reserved: statedPeriod Action fact | US | reserved | 1 | 0 |
| case-050 | R6(f) | Reserved: actionFactDate anchor | GENERIC | reserved | 1 | 0 |
| case-051 | step 10; R15 | 2020-10-02 regression: legacy rule 176 final due 6 → 4 months | US | active (`migrated-draft`) | 1 | 2 |
| case-052 | FR-02; G10 | Instalment table: term offsets from the base, not the previous term | GENERIC | active | 1 | 2 |

## Open questions for the owner (unconfirmed cases)

| Case | What must be confirmed |
|---|---|
| case-011 | That 3 January 2028 is open at all EPO offices. The 2028 closing-day notice is not yet published. |
| case-012 | That the USPTO treats a holiday observed on the preceding Friday or the following Monday as a "Federal holiday within the District of Columbia" for 35 U.S.C. 21(b). MPEP 505 was checked and does not say. No other case depends on an observed day. |
| case-017 | The EUIPO outage threshold (6 hours) and the end of the extension (next working day). Phase 3. |
| case-030 | The EU design expiry convention and when the restitutio year starts after the 2024/2822 reform. Phase 3. |
| case-031 | That the US made the Hague Rule 18(1)(b) 12-month declaration, and whether a Watch lapse date rolls. |
| case-032 `us-designated` | The exact consequence under Rule 16 of requesting deferment while designating the US. |

Other open questions, attached to active cases without changing their expected dates:
- case-015: whether patent term expiry is the 20-year anniversary or the day before; that is a rule-content decision.
- case-051: the legal period for a Notice to File Corrected Application Papers; the case reproduces legacy data, not law.
