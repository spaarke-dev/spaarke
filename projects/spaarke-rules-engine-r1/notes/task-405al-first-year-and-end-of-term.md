# Task 405al: the first national year after a European grant, and the end of the term

Branch `work/spaarke-rules-engine-r1-405al`. Brief: `tasks/405al-renewal-first-year-and-end-of-term.poml`. No endpoint, registration, package or column. Drafts only: no release and no released rule changed.

## What was built

| Part | Where |
|---|---|
| `cycle.firstTermOnOrAfter` (an asset date fact): the series starts with the first term whose anniversary is on or after that date, never below `firstTermNumber` | `CycleSeries`, `CyclePlanner` |
| `cycle.until.period`: the end is a period after the asset date, not the date itself | `CyclePlanner` |
| RV080: `firstTermOnOrAfter` never beside `inheritPaidTermsFromParent` or `accumulatedAtGrant` | `RuleChecker.Blocks`, also in `rule.schema.json` |
| RV081: a date a field derivation writes (the update allow-list, `asset.dates.expiry`, `asset.dates.nextRenewal`) never bounds a cycle | `RuleChecker.Blocks` |
| Both members in the loader, the canonical writer, the schema, the release analysis and the plain-language text | `ParametersCycleScheduleLoader`, `RuleCycleConverter`, `CycleDateParameters`, `StructuralChecks.Walker`, `CycleText` |
| Eleven fixed cases of planner 5, after the existing ones | `RenewalPlannerPairTests` |
| DE, FR and GB validation drafts and the unitary draft: direct, from the PCT and divisional in one rule | `content/docketing/drafts/authored` |
| JP and KR: one draft per route (`-PCT`, `-DIVISIONAL`), ending 20 years after the first filing date | the same |

The planner number stays 5: planner 5 is in no release. Only its own line in the history changed; the plans of the cases before are the same text and give the hash they had.

## Decisions

1. **The anniversary is compared before the month-end move and before any roll.** Filed 15 March, granted 28 March: the patent year began on the 15th, so the first national year is the next one, although the fee of the earlier year would fall due on the 31st.
2. **Cutting early terms does not move the end.** `until` with a count counts from `firstTermNumber`, as without the date.
3. **A payment recorded for the right itself still decides the next term.** Only the payments of the parent are not read.
4. **RV081 is a validator rule.** The planner still plans a stored rule that ends at such a date; no released rule has one. An alternative was a refusal in the planner as well; not done, because it changes existing fixed cases.
5. **A third JP and KR route for divisionals.** The drafts before covered them. Split only in own filing and PCT entry, divisionals would have had no rule. They take the first application's date.
6. **The unitary draft tests the grant date** (on or after 2023-06-01), so a grant from before gets no plan.

## Dates that changed

EPO record = the last year recorded as paid at the EPO. Late end and earliest day follow from the due day and are in the golden files.

| Case | Before | Now |
|---|---|---|
| PCT 2018-09-20, granted 2022-10-05 (DE, FR, GB) | nothing | year 6, 2023-09-30 |
| PCT 2018-09-20, granted 2023-10-04 (DE, FR, GB, unitary) | nothing | year 7, 2024-09-30 |
| Divisional, first filing 2020-03-15, granted 2025-05-01 (all four) | nothing | year 7, 2026-03-31 |
| Filed 2018-03-15, granted 2023-03-28, EPO record 5 (DE, FR, GB) | year 6, 2023-03-31 | year 7, 2024-03-31 |
| Filed 2018-03-15, granted 2023-03-08, EPO record 6 (DE, FR, GB) | year 7, 2024-03-31 | year 6, 2023-03-31 |
| Filed 2020-03-15, granted 2023-06-10, EPO record 3 or empty (DE, FR; unitary) | year 4, 2023-03-31 | year 5, 2024-03-31 (unitary 2024-04-02) |
| Unitary, any grant before 2023-06-01 | a fee | nothing |
| JP, KR with a filing date and no expiry date | the expiry date missing | the fees, up to 20 years from filing |

Unchanged: filed 2020-03-15, granted 2023-06-10, EPO record 4; GB never before year 5; every JP and KR date confirmed before (registered 2023-06-10: year 4 on 2026-06-10, last fee year 17 on 2039-06-10; registered 2024-02-29: 2027-02-28).

All golden dates of the specification's section 4.1 came out as written. None was changed.

## Open questions

1. **Grant exactly on the anniversary.** The sources do not settle it. The drafts plan the year that begins on that day, the earlier date.
2. **The grant date must be the day of the mention in the European Patent Bulletin.** No fact says which day was entered.
3. **AN-16:** registered on the same day and month as the first filing, JP and KR plan one fee on the last day of the 20 years. The end is "on or before". Is a strict "before" wanted?
4. **JP and KR PCT entries whose PCT application is not recorded** are no longer planned. The plan and the daily check now say so (see the next section): the missing parent for a PCT entry, the type of the first application for a divisional. A PCT entry whose recorded parent is another application is still "not matched".
5. **UK divisionals** (`GB-PAT-ANNUITY-DIVISIONAL`, not part of this task) still read the parent only (AN-02). They could take the first application's date the same way.

## After the review: no fee is left out without a word

A fee that is or may be owed is named, whenever it is not planned. The dates above did not change, but for one case (filed on 29 February).

| Case | What a person sees now |
|---|---|
| In force, a fact that a renewal rule tests is empty (the grant date of a unitary patent; the first application of a national part) | "could not plan", with the name of the fact, from the daily check; `MissingFact` for review in the evaluation. Before: nothing due |
| The first application is known and is of a type the rule does not count from (the PCT application or the earlier one is not recorded) | "could not plan", `first_application_type_not_counted`; `FirstApplicationTypeNotCounted` for review |
| The first national year could no longer be paid when the right was planned, and has no record | the later year is planned as before; the earlier one is `period_passed_over` in the daily check and `RenewalPeriodPassedOver` for review, with its last payable day |
| A later year is open and an earlier one has no record | the same, whether or not the earlier year can still be paid |

**Decisions**

1. **`in` and `range` mean the same in every rule.** Only for a rule with a cycle the matcher keeps apart what made it false: a value the right has, a null fact, or the type of the first application. With a value of the right against it, the rule is not about the right: "not matched", as before.
2. **One slot, one answer.** A rule that only a null fact rules out says nothing while another rule of its slot applies. So a large entity, whose entity size is empty, gets the undiscounted fee and no diagnostic. No planned period of a released rule changed; one that nothing but an empty fact rules out now names the fact.
3. **Every null fact counts,** also one that is tested with `isNull`: a PCT entry in Germany or at the EPO without a priority date is now "could not plan" with that date, not "nothing due" (since task 405am, slice S6, these rules ask for the statement about the priority claim instead of the date: `task-405am-s6.md`). So is a JP or KR PCT entry without a parent, with `asset.parent.filingTypeCode`.
   **The state of the right goes first.** With the renewal scope off, outside the start stages (a lapsed right, one that is not filed) or after an abandoned period the answer is the one the right gets when the fact is there (`scope_off`, `not_started`, `abandoned`): information, no review entry. The planner's own checks decide it (`CyclePlanner.DecidedByState`), also when the date the cycle counts from is missing. A scope that is missing or not known, or a missing stage or renewal history, decides nothing: the fact is named as before.
4. **The planned year stays.** The years before it are only named. A right that is reinstated under such a rule names them too. For a rule without `firstTermOnOrAfter` nothing changed.
5. **The first application must be no later than the right itself.** With an own filing date before it, or one that cannot be read, the first application is not known.
6. **RV044 accepts only types that are a first filing.** The list is `IpFactDocument.FirstFilingTypes`, held against IP's reference rows by a test: `BX-TM-APP`, `EM-DES-RCD`, `EM-TM-EUTM`, `EP-PAT-APP`, `US-DES-APP`, `US-PAT-PLANT`, `US-PAT-UTIL`, `US-TM-APP`, `WO-DES-IR`, `WO-PAT-PCT`, `XX-DES-APP`, `XX-PAT-APP`, `XX-PAT-REG`, `XX-TM-APP`, `XX-TM-SERIES`, `XX-UM-APP`, `XX-UM-REG`.
7. **Filed on 29 February** (AN-28): compared with the grant as 1 March in a year without that day, which keeps the earlier year. Filed 2016-02-29, granted 2023-03-01: year 8, due 2023-02-28, before year 9.

**Where a person reads the two kinds**

- The timeline has a kind and a title for each: "First application of a type the rule does not count from" and "Renewal period without a record". `TimelineProjector.DiagnosticKinds` names every kind of plan diagnostic, and tests hold it, and the widget's titles, against the enums. A client that does not know a kind yet shows the title "Note" with the server's text.
- The text of a plan lists the passed-over periods under "Renewal periods without a record, for review", not under "Reasons nothing was decided". `PlanDiagnostic.IsAboutTheOutcome` tells them apart, for the daily check, that text and the held items: an earlier period without a record does not make a held item "not updated".
- The daily check says `period_passed_over` until a row covers the period. Since task 405am it names consecutive years as one range, also below the last recorded one (`task-405am-s8.md`).

Planner 5: its own line, hash and pin changed again. Two of its earlier cases say more (the PCT application not recorded; the reinstated part); the plans of all other cases are the same text, and lines 1 to 4 are as they were. Three cases were added after that (the first application not known, with the scope off, the right lapsed, or its last period abandoned), so line 5 has the hash `cf6b4d2a...` and the pin `c58e795c...`; without them the hash is the one before. The two kinds have stored-plan fixtures. Only draft rules can give them, so the build that reads them ships before any release that writes them.

An Action that records the grant brings the grant date itself, so an empty one is seen by the daily check and by the Action that closes a paid year.

**Known limits**

1. Once a later year is recorded for the right itself, the earlier ones are not named any more, also when the grant date is corrected afterwards: the facts hold only the highest recorded year. This is so for the plan and the timeline; the daily check reads the rows and names those years since task 405am.
2. A PCT entry that claims no priority asked for the missing priority date, because no fact said "no priority claimed". Settled by task 405am, slice S6 (`task-405am-s6.md`): the fact `asset.priorityClaim.code` says it.
3. A right that was granted long ago and is imported without its renewal history names one entry for each year since the grant. The daily check gives one range since task 405am.
4. A right dated before the drafts are in force, with every test met and the filing date missing: the evaluation says "not matched" and the daily check names the date, as before.
