# Review of the legacy IP rule set against the rules engine design (2026-12)

> **Scope**: vet design v0.5.2 and spec FR-01..FR-12, FR-29, FR-40 against the legacy rule data, before the engine is built.
> **Inputs**: the decoded legacy tables (`tblRuleDefination` 3,415 rows, `tblConditions` 5,699, `tblOutcomes` 9,485, `tblFieldMapping` 346, lookups, six snapshot tables), the legacy authoring app source, `design.md`, `spec.md`, `notes/legacy-ip-rules-inventory.md`, and the IP fact contract v1.0.0. `tblAppToken`, `tblUserInfo` and `Sessions` were not opened.
> **Method**: every rule was decoded (trigger, conditions with `ConditionFormat`, `CalcCode`, outcome rows) and classified by script; about 75 rules were also read in full by hand (their IDs appear as evidence below). The stratified sample of §Q1 is 178 rules. Scripts and raw outputs: `C:\Users\RALPHS~1\AppData\Local\Temp\claude\s\606224639865\scratchpad\review-legacy\` (`model.py` is the classifier; `s8`–`s16` produce the counts).
> **Conventions**: numbers are counts from the data unless marked. `[Judgment]` marks an assessment. `[Counsel]` marks legal content, which this note treats as data and does not assert to be correct. `[to verify]` marks something that could not be checked offline. "Rule 88" means `tblRuleDefination.ID = 88`.
> **Pattern codes** (assigned to all 3,415 rules, defined in §Q1.1): `ACT-TASK`, `IP-TASK`, `DOC-ACTION`, `IP-CYCLE1`, `MANUAL-ACTION`, `T-MISS`, `DOC-TASK`, `T-RECUR`, `IP-DERIVE`, `CLOSE`, `T-EXT`, `T-DONE-*`, `T-CREATED`, `IP-ACTION`, `ACT-ACTION`.

---

## 1. Summary

Findings that change the design or the spec come first.

1. **The outcome rows are the offset source, not `CalcCode`.** All 2,200 rules that create a dated task carry structured offsets in `tblOutcomes` (base field, number, unit). `CalcCode` is empty on 1,058 rules, is never parsed by the legacy app (`HomeController.cs:578`, `:2041`, `:2181` only copy it), was largely back-filled after 2022 (887 `CalcCode` changes between the 2022 snapshot and today), and disagrees with the outcome rows on the number in 40 rules and on the unit in 9. The caret syntax is `days^months^years`, not `y^m^d` as the inventory says (rules 1251, 1139, 3984). FR-11 should parse outcome rows and use `CalcCode` only as a cross-check.
2. **There are no "Close Task" outcomes.** Outcome type 4 has zero rows. Closing is done by 78 rules that set another task's `Status` to `Completed` or `Closed - No Action Required`; 49 of the 70 pure closing rules fire on a document. Design §6.2 and §12 say the legacy set has "Close Task" outcomes; that sentence should be corrected. These map to `closedByAction`. Nothing in the legacy data expresses `firstCompletes`; those groups have to be inferred or authored.
3. **The trigger model has a gap for asset dates that arrive after creation.** 1,275 rules are triggered by the IPRight record "every time the record is created or updated", and 684 rules depend on a date that is not known at creation (issue, allowance, publication, local filing, regulatory approval). The fact contract raises an Action only on `CREATED` and `CONFIRMED` (contract §2.1). The design needs milestone Actions for these dates and a defined re-evaluation when an anchor date is corrected.
4. **One deadline family is spread over many legacy rules, linked by subject text.** The US non-final rejection block is at least six rules (88, 67, 68, 69, 544, 633) plus the document rule that records the Action. The 111 US tier rules collapse into 32 families. Migration is an assembly step keyed on `Task.Subject`: 288 of 297 subject references resolve to a creating rule, 111 of them to more than one, 6 are dangling.
5. **925 of the 3,415 rules (27%) are not rules in the new design.** 602 are "document code → new Action" (signal-map entries) and 323 are "Action Type = Null → new Action" (Action type catalog entries). Another 98 rules create a task that is already completed; those are outgoing-filing Actions recorded from the file wrapper.
6. **The signal-map seed is 792 distinct document codes and titles, not 16.** `tblDocCodeMaster` (16 rows) is a leftover; conditions test 792 distinct `Document Code` values: US 436, EPO 208, WIPO 110, EUIPO 35, three others. The US trademark values are TSDR document titles (text), not codes.
7. **The 267 rules listed for ≥ 100 jurisdictions are not treaty rules.** 123 are catalog entries, 108 are generic "Office Action Response – N Due Date" deadlines, and 244 of the 267 jurisdiction lists match no treaty group (Jaccard < 0.7). Treaty periods appear instead as paired rules with different country lists (2902/2903 PCT 31/30 months; 1578/1595 Madrid 18/12; 2072/2073 Hague 12/6) `[Counsel]`. That supports the design's parameter tables; FR-11's "≥ 100 jurisdictions become shared rules with national exceptions" should be reworded.
8. **Patent annuities and US maintenance fees are not in the legacy set.** Only 39 of the 638 Maintenance-stage rules are for patents; no rule that lists the US contains "maintenance" in its name, and no patent annuity rule was found for EP, DE, FR, GB, JP or IN. `CycleSchedule` content for patents has to come from Helios `hip_country` and new authoring, not migration.
9. **Schema v1 cannot express 194 rules (5.7%) as written.** The patterns: a computed date written to the right (94), "day before" adjustments (33), offsets before the anchor (24), a regime test on the cycle's own date (20), business days (8), an anchor on a date carried by another task or Action (8), a cycle end bound (7), "asset date reached" as a trigger (5), fixed calendar dates (4). Each has a small proposed change in §Q1.3.
10. **`CycleSchedule` needs more than one period.** In 24 of 102 recurrence pairs the first period differs from the later ones (rule 1671 → 1540: 7 years, then 14 `[Counsel]`); 182 "first cycle" rules have no recurrence rule at all (numbered instalments such as "Pay 5th Year Renewal"); recurrence is anchored on the previous task's due date in 104 of 107 rules, which the design replaces with an asset-date anchor.
11. **Identity by label is more pervasive than the design says, and null handling needs a decision.** 1,296 conditions match the Action Type name, 297 the task subject, 393 the task status, 64 the document description. 212 rules use "not equal" on a nullable picklist (`Relationship to Parent != 'International Design'`), which must stay true when the fact is empty; FR-03's "missing attribute yields cannot evaluate" would break them unless "not applicable" is distinguished from "unknown".
12. **The snapshots are not a regression oracle.** Only the 2020-10-02 snapshot has rules, conditions and outcomes; the other four are rule headers. They hold rule definitions, not computed dates. They are usable as a change history (which rule changed when), not as expected outcomes. Design §12 item 4 should say so.
13. **The fact contract misses facts the rules use.** Local (national-entry) filing date (66 conditions, 176 outcome bases), allowance date (141 / 419), maximum term date, SPC/PTE eligibility and regulatory approval date, applicant residency (38 rules), and contentious proceedings (55 rules). "Priority else filing" (489 bases) needs a named derived function.
14. **US pack size.** 771 legacy rules name the US (excluding domain names), plus up to 374 WIPO rules for the treaty routes. By the script's verdict: 457 convert automatically (59%), 304 need a structural transformation the tool can propose and a person reviews (39%), 10 need a schema change (1%). 342 of the 771 have no `Reference` text at all.
15. **The small `rule_*` tables are placeholders** (3/3/3/2/2 rows created 2024-10-28). Only the idea is reusable: a "rule family" with a reference number, which is the design's family.

---

## Q1. Expressibility

### Q1.1 Census: every rule classified against the design's rule types

| Pattern | Rules | What the legacy rule does | Design equivalent | Evidence |
|---|---|---|---|---|
| `ACT-TASK` | 857 | An Action of a named type creates a task with due / final-due offsets from the Action date | `DeadlineFamily` on the Action base date | 88, 86, 171, 3786 |
| `IP-TASK` | 621 | An IPRight date being set creates a task | `DeadlineFamily` on an asset-date anchor | 104, 823, 2499 |
| `DOC-ACTION` | 602 | A document code creates an Action dated the document date | **Signal-map entry** (not a rule) | 3783, 868, 879 |
| `IP-CYCLE1` | 451 | A registration or filing date creates the first renewal / annuity / use declaration | `CycleSchedule` (269 have a recurrence rule) or `DeadlineFamily` on an asset date (182 one-shot) | 926, 1033, 2058 |
| `MANUAL-ACTION` | 323 | "Action Type = Null" creates a named Action (a user-recorded Action) | **Action type catalog entry** (not a rule) | 154, 448 |
| `T-MISS` | 110 | Daily: task overdue and not completed → create the next extension tier, mark the previous one Missed | `DeadlineFamily` tier, activation on Missed | 67, 68, 69, 170 |
| `DOC-TASK` | 109 | A document code creates a task; 98 rules overall create a task already Completed | Signal-map entry + Action (outgoing filing); the rest are real deadlines | 632, 634, 758 |
| `T-RECUR` | 107 | Task with subject X is Completed or Historical → create the next one | `CycleSchedule`, next period on the completion Action | 1355, 1211, 2061 |
| `IP-DERIVE` | 77 | Only updates an IPRight field (62 set Standard Expiration Date) | `FieldDerivation` | 2638, 3224 |
| `CLOSE` | 70 | Only sets other tasks to Completed / Closed | `closedByAction` | 633, 52, 206, 207 |
| `T-EXT` | 49 | Task status = "Extension Filed" → create the extended tier | Tier, activation on Outcome(Extended) | 203, 2468 |
| `T-DONE-TASK` | 13 | Task completed → create a new task | Completion Action + `DeadlineFamily` | 94, 112 |
| `T-CREATED` | 8 | A task with subject X exists → create tasks relative to its due date | Gap G7 | 3919–3922, 4036, 4037, 4041, 4042 |
| `IP-ACTION` | 6 | IPRight filing date → "Application Filed" Action | The creating Action (contract §2) | 7, 137, 594, 3380–3382 |
| `T-DONE-CLOSE` | 6 | Task completed → close another task | Completion Action + `closedByAction` | 158, 817, 3171–3174 |
| `ACT-ACTION` | 4 | Action → Action | System Action or alias | 332, 847, 2118, 3687 |
| `T-DONE-ACTION` | 1 | Task completed → Action | Completion Action declared on the Task type | 151 |
| (empty) | 1 | No outcomes | Drop | 3004 |

Two design rule types have **no legacy source**:
- `Watch`: no legacy construct closes silently and records why. Candidates exist by name only: the label "End of Opposition Period" is created by 75 rules `[Judgment]`.
- `Notice`: the legacy set has no notify or email outcome type (`tblOutcomeTypesMaster`: New Action, New Task, Update Task, Close Task, Update IPRight).

### Q1.2 Stratified sample (178 rules)

Verdicts: **A** = expressible in schema v1 once names are mapped to codes; **B** = expressible after a structural transformation in migration (no schema change); **C** = needs a schema or design change (§Q1.3). The verdict is computed by `s14.py` from the decoded rule; the reason column of Appendix A says why. The sample is drawn per stratum, spread across patterns, with a fixed seed.

| Stratum | Pool | Sampled | A as-is | B transform | C schema change | Patterns in sample |
|---|---|---|---|---|---|---|
| US patent prosecution | 543 | 30 | 12 | 17 | 1 | CLOSE 4, ACT-TASK 4, DOC-ACTION 4, IP-TASK 3, T-DONE-TASK 3, T-MISS 3, DOC-TASK 3, ACT-ACTION 2, IP-DERIVE 2, IP-ACTION 1, MANUAL-ACTION 1 |
| US trademarks | 162 | 22 | 8 | 14 | 0 | ACT-TASK 4, IP-TASK 3, T-EXT 3, IP-CYCLE1 3, MANUAL-ACTION 3, DOC-ACTION 3, T-RECUR 2, CLOSE 1 |
| US designs | 465 | 10 | 5 | 4 | 1 | CLOSE 2, ACT-TASK 2, DOC-ACTION 2, IP-TASK 1, DOC-TASK 1, T-MISS 1, IP-DERIVE 1 |
| PCT national phase into US | 24 | 12 | 8 | 4 | 0 | ACT-TASK 4, DOC-ACTION 3, T-MISS 3, CLOSE 1, IP-TASK 1 |
| EP (EPO) | 349 | 24 | 7 | 13 | 4 | DOC-ACTION 3, IP-TASK 3, ACT-TASK 3, MANUAL-ACTION 3, T-DONE-TASK 2, CLOSE 2, T-EXT 2, IP-DERIVE 2, T-CREATED 2, T-MISS 1, IP-CYCLE1 1 |
| Madrid | 83 | 14 | 6 | 7 | 1 | IP-CYCLE1 2, IP-TASK 2, ACT-TASK 2, DOC-ACTION 2, IP-ACTION 1, T-DONE-CLOSE 1, T-RECUR 1, CLOSE 1, IP-DERIVE 1, MANUAL-ACTION 1 |
| Hague | 74 | 12 | 6 | 4 | 2 | IP-TASK 2, ACT-TASK 2, IP-CYCLE1 2, MANUAL-ACTION 2, DOC-TASK 1, ACT-ACTION 1, IP-DERIVE 1, EMPTY 1 |
| Renewal/annuity Japan | 3 | 3 | 0 | 2 | 1 | IP-CYCLE1 2, T-RECUR 1 |
| Renewal/annuity China | 7 | 6 | 3 | 2 | 1 | IP-CYCLE1 3, MANUAL-ACTION 2, ACT-TASK 1 |
| Renewal/annuity Korea - South | 8 | 6 | 1 | 5 | 0 | IP-CYCLE1 3, T-EXT 2, ACT-TASK 1 |
| Renewal/annuity Germany | 0 | 0 | 0 | 0 | 0 |  |
| Renewal/annuity United Kingdom | 11 | 6 | 0 | 3 | 3 | IP-CYCLE1 3, T-RECUR 3 |
| Renewal/annuity Canada | 10 | 6 | 2 | 2 | 2 | IP-CYCLE1 2, ACT-TASK 2, T-RECUR 2 |
| Renewal/annuity Brazil | 2 | 2 | 0 | 2 | 0 | IP-CYCLE1 2 |
| Renewal/annuity Australia | 1 | 1 | 0 | 1 | 0 | IP-CYCLE1 1 |
| Shared >=100 jurisdictions | 267 | 24 | 11 | 9 | 4 | IP-TASK 4, ACT-TASK 4, CLOSE 4, IP-DERIVE 4, MANUAL-ACTION 3, IP-ACTION 3, T-DONE-TASK 1, T-RECUR 1 |
| **Total** | | 178 | 69 | 89 | 20 | |

Notes on the sample:
- "US designs" are mostly rules tagged Patent + Design: 459 US rules carry both matter types, 24 are design-only.
- The renewal strata cover seven jurisdictions (JP, CN, KR, GB, CA, BR, AU). Germany has no single-jurisdiction Maintenance rule; its 11 Maintenance rules sit in multi-country lists.
- Across **all 3,415 rules** the same verdict logic gives A 1,807 (52.9%), B 1,414 (41.4%), C 194 (5.7%).

The full per-rule table is Appendix A.

### Q1.3 What schema v1 cannot express, and the smallest change for each

| # | Pattern | Rules | Evidence (rule IDs) | Why v1 cannot express it | Smallest change |
|---|---|---|---|---|---|
| G1 | Offset **before** the anchor | 24 | 3984 (day before grant), 2483, 2484, 2489; 3919–3922 (1–2 months before oral proceedings); 1908–1915 (36–60 months before an Action: a look-back period) | FR-01 lists `plus(period)` and does not say a period may be negative | Allow a signed period in `plus`, or add `minus(period)`. State that the result may precede the anchor and that `roll` then needs a `backward` option `[Judgment]` |
| G2 | **Day-before** adjustment after a whole period | 33 | 935, 937, 954, 963, 969, 1004, 1023, 1183 ("Ren Due Date is -1 day" in the comment); 6 rules encode it as a −1 day offset | "`plus` is always from the anchor" forbids anchor + 10 years − 1 day as two `plus` steps; today it lives mostly in a free-text comment | Add one adjustment step `shiftDays(n)` applied after `plus` / `anniversary` and before `roll`, limited to small integers. Counsel decides per office whether a term ends on the anniversary or the day before `[Counsel]` |
| G3 | **Business days** | 8 | 3640 and 934 ("30 working days", stored as 30 calendar days), 1991, 1992, 2696, 2784, 2838, 3449 | No business-day operator in the closed set | Add `plusBusinessDays(n, calendarId)`. The legacy data under-states these: the unit exists only in notes |
| G4 | **Fixed calendar date** | 4 in data; 26 notes mention calendar-year dates | 3125 (literal 12/14/2019), 3319 (literal 09/30/2021 for a yearly statement), 2222, 2226 | No operator for "next 30 September" or "first three months of each calendar year" | Add `nextFixedDate(month, day)` (with an optional `window` for a calendar-year window). Literal one-off dates become rule versions with effective dates |
| G5 | **Asset date reached** as a trigger | 5 | 3207 (expiry passed → status Expired), 3227, 3244, 3245 (domain redemption after expiry), 3659 | Rules fire on Actions; nothing fires when an asset date passes | Have the daily sweep emit a system Action `RightDateReached(fact)` for a closed list of asset dates (expiry, maximum term), exactly as `TaskMissed` is emitted for tasks |
| G6 | **Cycle end bound** | 7 | 2061, 2209, 2210, 2218, 2226, 2229, 2292 (`Maximum Term > Today`) | `cap(max)` moves a date; it does not stop a schedule | `CycleSchedule.until`: an asset date (maximum term / expiry) or a cycle count after which no period is created |
| G7 | Anchor on a **date or period carried by the Action**, other than its base date | 8 rules + 39 Action names | 3919–3922, 4036, 4037, 4041, 4042 (hearing date held as another task's due date); 39 Action names encode a period ("Office Action Received - 30 Day Due Date", rule 187 across 249 countries) | Anchors are the Action base date, a member date, an asset date; `plus` takes a literal period | (a) Anchor kind `actionFactDate(name)` for dates the signal map already extracts (hearing date). (b) `plus` may take a typed Action fact (`statedPeriod`) from the signal map's "facts to extract", with an in-set test that limits its values |
| G8 | **Regime test on the cycle's own date** | 20 | 1449 (`Due Date < 02/15/2024`), 1365, 1367, 1371, 1372, 1669, 3092, 3093, 3101 | Tests are over the Action and the asset; the cycle's date is neither | `CycleSchedule` periods carry an optional `appliesWhenCycleDate` range; or express as rule versions whose governing date is the cycle date. Either way the governing date must be declared per rule (it is not always the Action date) |
| G9 | **Computed date written to the right** | 94 | 2635–2643, 2638 (Standard Expiration = filing + 180 months), 3224 (Maximum Term), 3213 (expiry + renewal task in one rule) | `FieldDerivation` is described as allow-listed values (stage); no date formula | `FieldDerivation` value may be a date formula (same step list). Settle contract OQ-3: the engine writes `dates.expiry` and a new maximum-term date |
| G10 | **First period differs from later periods**; numbered instalments | 24 of 102 pairs; 182 one-shot | 1671 → 1540 (84 then 168 months), 1234 → 1869 (108 then 120), 2060 → 2061; 2058, 2059, 2173–2177 (5th, 10th, 15th-year payments) | FR-04 describes one recurring period | `CycleSchedule` holds `firstPeriod`, `period`, and optionally an explicit instalment table (year → due offset) |
| G11 | **"Not equal" over a nullable fact** | 212 | 624, 1071 (`Relationship to Parent != 'International Design'`), 2483 (`Parent Country Code != 'EP'`) | FR-03: a missing attribute means "cannot evaluate"; here empty means "has no parent" and the rule must fire | Tests get explicit null handling: `notIn` with `matchesNull: true/false`, and the contract distinguishes "not applicable" from "unknown" for parent facts |
| G12 | **Relative window against today** | 4 | 146, 613, 153, 403 (`Priority Else Filing Date` within the last 14 / 19 months when the Action arrives) | A comparison of two dates is not a unary test | No schema change: rewrite as `latestOf(actionDate + 2M, priority + 16M)` `[Counsel]`. Listed so the migration tool flags, not converts, them |
| G13 | **OR across different attributes** | 56 | 868, 879 (document code OR description, 51 rules); 51, 183 (`Relationship …` OR `Provisional`); 161 (`Filing Date` OR `Local Filing Date`) | Match is a conjunction of unary tests | No schema change: the 52 document rules become several signal-map entries for one Action type; the 4 others become one derived attribute each |

`[Judgment]` G1, G2, G9, G10 and G11 are needed for the US pack and the top-10 list and should be decided in Phase 0. G3–G8 can wait for the jurisdictions that need them, but the operator set is closed (FR-01), so deciding late means a schema version bump.

### Q1.4 What "expressible after transformation" (B) means in practice

| Transformation | Rules | Can the tool do it? `[Judgment]` |
|---|---|---|
| Replace the IPRight-date trigger by a milestone Action (§Q2.3) | 684 | Yes, once the milestone Action catalog exists |
| Pair a first-cycle rule with its recurrence rule into one `CycleSchedule` | 451 + 107 | Proposes; a person confirms each pair (24 pairs differ in period) |
| Null-tolerant not-in test | 212 | Yes |
| Enumerate a text match (`Contains`, `StartsWith`) as a code list | 166 | Proposes the list; review needed |
| Merge tier rules into one family | 159 | Proposes from the subject chain; review needed (111 ambiguous references) |
| Document → Action type → rule | 109 | Yes |
| Map status-setting rules to closure groups | 79 | Proposes `closedByAction`; `firstCompletes` must be authored |
| Split OR across attributes | 56 | Yes for document rules |
| Declare a completion Action | 20 | Yes |

---

## Q2. Triggers against the design's trigger model

### Q2.1 Counts

`TriggerdBy` (comma list) over 3,415 rules:

| Value | Meaning | Rules |
|---|---|---|
| `1` | IPRight | 1,147 |
| `5` | Action | 1,142 |
| `2` | Document | 760 |
| `4` | Task | 231 |
| `1,5` | IPRight + Action | 65 |
| `1,4` | IPRight + Task | 63 |
| `3,5` | Checklist + Action | 5 |
| `2,5` | Document + Action | 2 |

`TriggerCriteria`: 3,301 "every time the record is created or updated" (2), 111 "daily" (3), 3 "once when all conditions match" (1: rules 3783, 3785, 3786, three of the newest). So the legacy consumer re-evaluated nearly every rule on every save and relied on its own de-duplication. The new engine's idempotency key per intent (design §8.2) replaces that; nothing else is needed for criteria 1 vs 2.

Checklist (`3`): 5 rules (1374, 3991, 4050, 4051, 4052, all EPO) list it beside Action and none tests a checklist field; one outcome row has a `Checklist` value (rule 55). **No checklist trigger kind is needed.**

### Q2.2 Task-triggered rules (294 rules: 231 + 63)

| Chain pattern | Rules | Fires on | Conditions | New task's dates come from | Completion Action (§8.8, FR-07)? |
|---|---|---|---|---|---|
| `T-MISS` | 110 | **Daily sweep** (109 daily; rule 170 on save) | Subject = X, Due Date < Today, Completion Date is null, Status ≠ "Closed - No Action Required" | The **original** base date (91 rules), so tiers are not chained | No, and none is needed: this is the design's `TaskMissed` system Action (§8.3). 107 of them also set the previous tier to "Missed" |
| `T-RECUR` | 107 | Task **update** | Subject = X and Status = Completed **or Historical** | Previous task's **due date** (104) | Yes: completion outcome Completed → e.g. `TM.RENEWAL.FILED`. "Historical" has no equivalent (see below) |
| `T-EXT` | 49 | Task **update** | Subject = X and Status = "Extension Filed" | Original base date (33), previous due date (14) | Inside one block: `onOutcome(member, Extended)`; no Action needed. FR-07 already lists the outcome "Extended" |
| `T-DONE-TASK` | 13 | Task **update** | Subject = X and Status = Completed | Completion date (11) | Yes (94, 112, 814, 877, 1568, 1571, 2420, 2421, 2461, 2569, 2720, 2872, 3247) |
| `T-CREATED` | 8 | Task **creation** | Subject = X only | The other task's due date, minus 1–2 months | **No.** The "task" is the hearing date. Model as an Action with a hearing-date fact (G7) |
| `T-DONE-CLOSE` | 6 | Task **update** | Subject = X and Status = Completed | — (closes another task) | Yes, feeding `closedByAction` (158, 817, 3171–3174) |
| `T-DONE-ACTION` | 1 | Task **update** | Subject contains X and Status = Completed | — (creates an Action) | Yes; this is exactly a declared completion Action (151) |

Answers to the questions asked:
- **Can every chain be a completion Action on the Task type?** 127 of 294 can (T-RECUR, T-DONE-*). 159 should not be: they are tiers of one block (T-MISS, T-EXT), which the design creates up front and activates in place. 8 (T-CREATED) need G7.
- **Chains on creation, update or closure rather than completion?**
  - *Creation*: 8 rules (T-CREATED).
  - *Status change other than completion*: 49 on "Extension Filed".
  - *Time*: 110 on the overdue test (109 daily).
  - *Closure as irrelevant*: none start a chain. On the contrary, 109 miss rules exclude `Status = "Closed - No Action Required"`, which matches the design's "closed as not applicable starts nothing" (§8.8).
- **"Historical".** 107 recurrence rules accept `Status = Historical` as well as Completed (format `1 AND (2 OR 3)`, e.g. 1355, 1183). `[Judgment]` It is the status given to renewals imported as history, so that the chain can continue from an imported task. The design's docket build (§8.4) needs the same ability: `CycleSchedule` must compute the **current period from the asset anchor as of a date**, without needing a chain of earlier completion Actions. The legacy chain-from-previous-due-date also carries forward any manual adjustment of the previous due date; anchoring on the asset date (design §8.8) removes that `[Judgment]`.
- **Status vocabulary to map** (written 350 times, tested 393 times): Completed (220 writes), Missed (107), Closed - No Action Required (23), Extension Filed (tested 49), Historical (tested 107). Map to FR-07's Completed, Missed, Not applicable, Extended; "Historical" becomes "completed, imported".

### Q2.3 IPRight-triggered and daily rules: what they really are

1,275 rules list IPRight as a trigger (1,147 + 65 + 63). The 1,147 pure ones, by pattern:

| What it is | Rules | Typical condition | Evidence |
|---|---|---|---|
| Deadline from an asset date (`IP-TASK`) | 621 | `Filing Date != Null` (430 conditions overall), `Allowance Date != Null` (139), `Publication Date != Null` (47), `Local Filing Date != Null` (60) | 104, 823, 1848 |
| First renewal / annuity / use declaration (`IP-CYCLE1`) | 450 | `Issue Date != Null` (384 conditions overall) + `Procedure = National` (336) | 926, 1033, 1671 |
| Field derivation (`IP-DERIVE`) | 64 | `Issue Date != Null` → Standard Expiration Date | 2638 |
| "Application Filed" Action from the filing date (`IP-ACTION`) | 6 | Filing date set | 7, 137 |
| Closures | 5 | — | 2899 |
| Status sweep (daily) | 1 | `Standard Expiration Date > Today` → status Expired | 3207 |

So the IPRight trigger means **"a date on the right has become known"**. It is the legacy stand-in for milestones (filed, published, allowed, granted, registered, entered national phase). The 111 daily rules are 110 task rules (109 overdue sweeps and rule 1388, an extension rule marked daily) plus rule 3207; there is no daily asset-date schedule beyond that one.

**Gap against the design.** Contract §2.1 raises an Action on `CREATED` and `CONFIRMED` only and says other updates are "not this raise". For the 684 rules whose date arrives later, the design relies on an Action from intake (a grant notice, a notice of allowance). That works when the office signal exists. It does not cover:
- a date typed or corrected on the record directly;
- offices with no signal in the map (the long tail: the `Issue Date` rules are almost all outside the US and EPO);
- bulk imports, where the docket build must evaluate asset-date rules from the dates alone.

Smallest change `[Judgment]`:
1. Define a small catalog of **milestone Action types** per IP type (published, allowed, granted / registered, national phase entered, regulatory approval received) and state in §5.3 that the milestone date fields are written **only** by recording that Action (a `FieldDerivation` writes the date), including from the record form.
2. Add to FR-03 / FR-04: when an anchor asset date is **changed**, the rules anchored on it are re-evaluated as a recalculation (design §8.2 change set), not as a new Action.
3. Docket build evaluates asset-anchored rules from the stored dates by synthesising the milestone Actions (design §8.4).

**Does anything need a trigger kind the design lacks?** Two small ones: the date-reached system Action (G5, 5 rules) and the Action-fact-date anchor (G7, 8 rules). Document triggers map to the signal map; Checklist needs nothing.

---

## Q3. Conditions

### Q3.1 Operators and value types in use (5,699 conditions)

| Operator | Count | Maps to |
|---|---|---|
| EqualTo | 3,797 | `in` set of one, or `isNull` when the value is `Null` |
| NotEqualTo | 1,441 | `isNull: false` when the value is `Null`; the other 352 need null-tolerant `notIn` (G11) |
| Contains | 180 | Enumerate as a code list (Q3.3) |
| LessThan / GreaterThanOrEqualTo / LessThanOrEqualTo / GreaterThan | 170 / 77 / 15 / 14 | `range` on a date attribute, or the overdue sweep |
| StartsWith | 3 | Enumerate |
| DoesNotContains | 2 | Enumerate, negated |
| EndsWith, Between, NotBetween | 0 | — |

The literal null is spelled three ways: `Null` 1,546, `NULL` 47, `null` 3.

| Value type | Count | Use |
|---|---|---|
| Exact Value | 5,521 | Including 98 date literals typed as text (`11/1/2012`) |
| Today | 122 | See Q3.2 |
| Exact Date | 52 | Regime dates |
| LAST_N_Months | 4 | Rules 146, 153, 403, 613 |
| LAST_N_Days, NEXT_N_Days, NEXT_N_Months, Exact Field | 0 | — |

`ParentConditionID` is never set. `ConditionFormat` is present on 1,351 rules and parses on all of them; 3 have a number count that does not match the conditions (1206, 3417, 4043). 2,064 rules have one condition and no format.

### Q3.2 Time-relative conditions and the as-of input

| Condition | Conditions | What it is | Deterministic mapping |
|---|---|---|---|
| `Task.Due Date < Today` (+ completion null) | 109 | Overdue sweep | The miss sweep with as-of = office-local date (§8.3); the result is a `TaskMissed` Action, so the rule itself has no clock |
| `Task.Base Date < Today` | 1 (rule 1077) | Same, on the wrong field `[Judgment]` | Same; flag as a defect |
| `IPRight.Maximum Term > Today` | 7 | Stop recurrence at maximum term | `CycleSchedule.until` (G6): compare the **cycle date** with the maximum term, not today |
| `IPRight.Standard Expiration Date < / > Today` | 4 | Expired / redemption | `RightDateReached` system Action (G5). Rule 3207 tests `>` where `<` is meant `[Judgment]` |
| `IPRight.Issue Date > Today` | 1 (rule 3659) | "Not yet granted" | `isNull` on the grant date as of the Action date |
| `Priority Else Filing Date` within LAST 14 / 19 months | 4 | Which of two periods governs | `latestOf` (G12) |

`[Judgment]` None of these needs "now" inside a rule. Every one becomes either a sweep-produced Action or a comparison between two facts as of the Action's date. That confirms FR-03's as-of input and the ban on `Now` / `Today`.

### Q3.3 Text operators

| Field | Rules | Example | Mapping |
|---|---|---|---|
| `Action.Action Type` Contains | 64 | 244, 267 | A list of Action type codes |
| `Document.Document Code` Contains | 56 | 57, 205, 885 | Signal-map entries with a prefix pattern, or an enumerated list |
| `IPRight.Procedure` Contains / DoesNotContain "Madrid" | 30 | 1057, 1344 | Route code `MADRID_DESIGNATION` on the filing-type row |
| `Document.Description` Contains | 9 | 2530 | Signal kind "standard title phrase" |
| `Task.Subject` Contains / StartsWith | 5 | 94, 112, 151, 817, 2569 | Task type code list |
| `SPC/PTE Eligible` Contains "Yes" | 5 | 3660 | In-set over two codes |

### Q3.4 Conditions that test labels or free text (conflict with design §6.7)

| What is tested | Conditions | Rules | Distinct values | Consequence |
|---|---|---|---|---|
| Action Type **name** | 1,296 | 888 (excluding `= Null`) | 769 names created by rules; 24 names tested but created by no rule | The name is the identity. Each needs one catalog code. 917 references resolve, 34 dangle, 20 resolve only in another jurisdiction |
| Task **Subject** | 297 | 294 | 932 task labels created; 52 labels differ only by whitespace or case | Task type code + member key. 288 resolve, 6 dangle, 3 cross-jurisdiction |
| Task **Status** | 393 | 286 | 5 values | Becomes activation / completion outcome, never a test (§13.3 "Actions, not statuses") |
| Document **Description** | 64 | 52 | 50 phrases | Signal-map title phrases |
| `Relationship to Parent`, `Procedure` | 547 + 457 | — | 16 + 15 picklist labels | Filing-type kind and route codes (§Q6.2) |

Label reuse runs the other way too: the label "Pay Renewal Fee" is created by 277 rules, "End of Opposition Period" by 75, "File Power of Attorney" by 64. `[Judgment]` That is good news for the catalog: a few hundred generic Task types will cover most of the 932 labels. The rule's own `Activity` name equals the label it creates in only 758 of 3,243 rules, so migration must key on the outcome label, not the rule name.

---

## Q4. Date logic

### Q4.1 `CalcCode` coverage (3,415 rules)

| Syntax | Rules | Share | Example |
|---|---|---|---|
| Empty | 1,058 | 31.0% | |
| Caret `[Base] d^m^y | d^m^y` (due, then final due) | 1,257 | 36.8% | `[Issue Date] 0^120^0 | 0^126^0`; `[Publication Date] 30^0^0` = 30 **days** (rule 1251); `[Issue Date] -1^0^0` = one day before (3984) |
| Slash `[B]N/U/`, `N/U`, `N/U/+N/U/`, `[B]/N/Y+N/M/` | 1,055 | 30.9% | `[PD]30/M/`, `3/M`, `[FD]10/Y/+6/M/`, `[FD]/10/Y+6/M/` |
| Unparsed | 45 | 1.3% | `[191]/D/`, `[FD]`, `+6/M`, `Task Date [0^12^0] | [0^12^0]` |

- Parse coverage: 2,312 of the 2,357 non-empty values (98.1%); 67.7% of all rules.
- The inventory's "three syntaxes" are really two (the `[FD]`-style is the slash syntax with a base prefix) plus a suffix: `^99` (12 rules, a "recurs" marker, e.g. 1540) and `^<date>` (3 rules, a regime date: 1366, 1367, 3101).
- Base abbreviations are ambiguous: `[PD]` is used for both priority and publication date (rules 159 and 1248), `[AD]` for Action and allowance date, `[RD]` for registration date while the outcome row says filing date (939, 958). 35 other spellings occur a few times (`[Fiing Date]`, `[ID]`, `[PED]`, `[MD]`).
- Against the outcome rows: of 2,014 rules where both exist, the numbers conflict in **40** (2187: 180 vs 60 months; 1344: 15 years vs 120 months; 2030: `9/M` vs 90 days) and the unit conflicts in **9** (152: `16/D` vs 16 months; 1249: `28/D` vs 28 months).
- The `USPTOCode` and `ActivityCode` columns also contain stray `CalcCode` strings (`[GD]10/Y/+6/M/^>10/31/1994`, `[FD]6/M/`, `[RD]10/Y/+6/M/`).

**Conclusion `[Judgment]`:** `CalcCode` is a hand-typed display mirror. The migration tool should build offsets from `tblOutcomes` and report the conflicts for a person to resolve.

### Q4.2 The date logic in the outcome rows (authoritative)

A deadline is three rows on one label: `Base Date = <field> + 0`, `Due Date = <field> + N`, `Final Due Date = <field> + M`, with the unit in `BaseFieldValueType` (8 next months, 6 next days, 7 last months, 5 last days).

| Category | Rules (of 2,200 with a due date) | Notes |
|---|---|---|
| Months after the base | 1,820 | 593 are multiples of 12; years are always written as months |
| Days after the base | 323 | 30 (80 rules), 60 (69), 90 (33), 14 (31), 21 (18) |
| Zero offset (due on the base date) | 34 | "File with the application" (1848, 2499) |
| Before the base | 23 (17 months, 6 days) | G1 |
| Due = final due | 1,444 | One-member family |
| Final due after due | 656 | Due + bar; 575 rules also set `Extendable = True` |
| Final due **before** due | 3 | 1908, 3256, 4020: data errors |
| Due in months, final in days (or the reverse) | 20 | 1781, 3213 (12 months, then 370 days); fine in v1 because each member has its own formula |
| Years, weeks, business days, end of month | 0 | Not representable in the legacy schema at all |

Base field of the due date:

| Base | Rules | Design anchor |
|---|---|---|
| Action date | 794 | Action base date |
| Filing date | 515 | Asset date |
| Issue date | 197 | Asset date (grant / registration) |
| Priority else filing date | 162 | Derived asset date |
| Allowance date | 141 | Asset date missing from the contract (§Q6) or the allowance Action's base date |
| Previous task's due date | 128 | Member due date (recurrence); replaced by an asset anchor |
| Previous task's base date | 126 | The same anchor as the first tier: **no chaining** |
| Local filing date | 57 | Asset date missing from the contract |
| Publication date | 48 | Asset date |
| Task completion date | 11 | Completion Action's base date |
| Others (search-report publication, standard expiration, divisional filing, priority, regulatory approval, order, annuity base, maximum term, document date) | 21 | See §Q6 |

**Chaining check.** The design forbids chaining (every tier from the same anchor). The legacy tiers agree in 124 of 159 tier rules (base = the original task's base date: rule 67 is base + 4 months, rule 68 base + 5, rule 69 base + 6). 14 extension rules use the previous tier's **due date** as base (3736: "previous due + 1 month"), which is chaining; they must be rewritten from the original anchor and checked `[Counsel]`.

**Extension tiers are mostly not enumerated.** Of 158 Action- or asset-triggered deadlines whose final due is later than the due date, 66 have tier rules; 92 have only "due", "final due" and `Extendable`. Those migrate as a two-member family (due, bar); intermediate fee tiers are unknown.

### Q4.3 The 1,058 rules with an empty `CalcCode`

| What they are | Rules | Needs a date? |
|---|---|---|
| Action definitions (`DOC-ACTION` 434, `MANUAL-ACTION` 242, `IP-ACTION` 4, `ACT-ACTION` 3) | 683 | No: the Action date is the document or Action date |
| Deadlines whose offsets are in the outcome rows | 186 | Yes, and they have one |
| Tasks created already completed (outgoing filings logged from the file wrapper) | 106 | No |
| Closing rules (`CLOSE` 60, `T-DONE-CLOSE` 6) | 66 | No |
| Other (field derivations, one completion Action, a few with literal dates) | 17 | Mixed |

**So the 1,058 are not missing data.** `[Judgment]` No pattern was found in which a rule needs an offset and has none in either place; the gap report should still list the 17.

### Q4.4 Logic the date step list cannot represent

Listed in §Q1.3: G1 (before the anchor), G2 (day before), G3 (business days), G4 (fixed calendar dates), G7 (period or date carried by the Action). Also noted in rule notes but **absent from the structured data**, so the migration cannot recover it and counsel must supply it:

| Logic in notes only | Rules whose notes mention it | Example |
|---|---|---|
| "whichever is later / earlier" | 15 | 45, 890, 2337, 3112 → `latestOf` / `earliestOf` |
| Anniversary | 22 | 1184, 1187, 1216 → `anniversary` |
| End or last day of month | 8 | 939, 943, 952, 953 → `endOfMonth` |
| Calendar-year or fixed dates | 26 | 937, 942, 949 → G4 |
| Weeks | 20 | 2125 ("three weeks before": stored as 191 days from another date) |
| Holiday or weekend roll | 0 | The legacy set has no roll at all; every `roll` in the new rules is new content `[Counsel]` |
| A window that **opens** (renewal may be filed from …) | not quantified; visible in the 326 "grace / late payment" comments and renewal notes | US Section 8 & 9 (1033): due at 120 months, final at 126; the opening of the window is not stored → `window(open, close)` has no legacy source |

---

## Q5. Outcomes

### Q5.1 The five outcome types against the outcome catalog (design §8.1)

| Legacy type | Rows | Target field | Design outcome |
|---|---|---|---|
| 2 New Task | 2,309 | Base Date (2,262), Due Date (41) | `CreateEvent` (Task) |
| 3 Update Task | 6,134 | Due Date 2,157 · Final Due Date 2,123 · Comments 621 · Extendable 575 · Status 350 · Completion Date 259 · Base Date 42 | On the task the rule creates: fields of the same `CreateEvent` (a second member for the final due date). On another task: `CloseEvent` / closure group |
| 1 New Action | 941 | Action Date | Signal-map entry, catalog entry, or `CreateEvent` (system Action) |
| 5 Update IPRight | 101 | Standard Expiration Date 80 · Maximum Term 6 · Allowance Date 5 · Publication Date 3 · Status 2 · others 5 | `UpdateField` via `FieldDerivation` (G9 for the computed dates) |
| 4 Close Task | **0** | — | — |

No legacy outcome creates a related record, sends a notice or an email, or propagates a change across a family. `CreateRecord`, `CreateFamilyMembers`, `UpdateRecordFamily`, `Notify` and `Email` have **no legacy seed**; the PCT national-phase decision exists only as deadline tasks (159, 2902, 2903).

One legacy rule creates at most one task (0 rules have more than one New Task label). "Related work" in a block (report to client, consider an IDS: design §6.2) is therefore absent or sits in separate rules on the same Action type. The 7 active groups with the same trigger value, the same created label and overlapping scope (153/403, 602/3791, 3109/3110, 3116/3117 and three others) are regime splits, not block members.

### Q5.2 Free-text outcome values

There are 1,564 exact-value outcome rows. Excluding the 577 boolean `Extendable` rows leaves 987 (the inventory's 1,008 could not be reproduced exactly).

| Kind | Rows | Treatment |
|---|---|---|
| Task comments | 627 (231 distinct texts) | Below |
| Task status | 350 | Completed 220, Missed 107, Closed - No Action Required 23 → closure / activation, not a field write |
| Literal dates | 6 (rules 3125, 3319) | G4 |
| IPRight status | 2 (3207 Expired, 3247 In Force) | `FieldDerivation` on stage |
| Other IPRight fields | 2 | Review |

Task comments by content (keyword classification, `s11.py`; approximate by nature):

| Category | Rows | Example | Where it goes |
|---|---|---|---|
| Grace or late-payment note | 326 | "Late payment within 6 mo. grace period allowed" | Redundant with the final-due member; becomes the member's label / `graceAfter`. Check the text against the offset |
| Extension availability | 132 | "A three month extension of time to respond can be requested twice." | Tier definitions that were never encoded → candidate members `[Counsel]` |
| Procedural instruction | 72 | "The actual date of the Oral Proceedings should be entered as the Action Date" | Task type guidance text (display only) |
| Other | 43 | "Maintenance fees are due annually, payable the first three months of each calendar year." | Review; some hide G4 |
| **Date logic** | 31 | "Ren Due Date is -1 day…" (21 rows), "30 working days" (2), "day preceding each anniversary" (6) | G2, G3: must become formula steps |
| Whichever / alternative basis | 11 | "the later of 31 m of the priority date, or 6 m after…" | `latestOf` / `earliestOf` `[Counsel]` |
| Non-extendable note | 8 | "Deadline may not be extended" | `terminal: true` |
| Closure reason | 4 | "Chapter II Demand for Preliminary Examination Filed" | The "closed because" link (design §6.2) |

### Q5.3 "Close Task" and closure groups

- Rules that set **another** task's status to Completed or Closed: **78** (`CLOSE` 69, `T-DONE-CLOSE` 6, `ACT-TASK` 2, `DOC-TASK` 1).
- The 70 `CLOSE` rules are triggered by a document (49), an Action (16) or the IPRight (5). 54 of the 70 are US.
- Targets per closing rule: one task 58, two 3, four 8, five 5, six 4. So 17 rules close a whole tier set at once: rule 633 (document "response filed") sets "File Non-Final Rejection Response" and its 1-, 2- and 3-month extension tasks to Completed.
- Target labels resolve to a creating rule in 141 of 145 cases.
- 98 further rules create a task that is Completed at birth with completion date = document date (632, 634): a log of what was filed.

Mapping `[Judgment]`:

| Legacy | Design | Gap |
|---|---|---|
| Document or Action sets tasks Completed (65 rules) | `closedByAction`, with the Action coming from the signal map | The legacy result is **Completed with a completion date = the document date**, not "Closed by block". `closedByAction` needs a declared close outcome (Completed vs Not applicable) and takes the Action's base date as the completion date. Otherwise an auto-docketed "response filed" would not record the response as done |
| The same closing rule lists all tiers (17 rules) | The members named are one closure group | The tool can propose the group; `firstCompletes` semantics (a manual completion of one tier closes the rest) is **new behaviour** not present in the legacy data |
| Miss rule marks the previous tier Missed (107 rules) | Member state change inside the block on `TaskMissed` | None |
| "Closed - No Action Required" (23 writes; e.g. 3377) | `closedByAction` with outcome Not applicable | None |
| Completion closes another task (6 rules) | Completion Action + `closedByAction` | None |

---

## Q6. Facts

### Q6.1 Every attribute the rules reference

`tblFieldMapping` has 346 rows (all `PlatformName = sfdc`): 273 IPRight fields, 25 Document, 21 Action, 13 Task/Action, 12 CheckLists, 2 others. The rules use 45 of them. Asset attributes (condition uses / outcome-base uses / outcome-target uses):

| Legacy field | Cond | Base | Target | Contract v1.0.0 | Status |
|---|---|---|---|---|---|
| Filing Date | 480 | 1,583 | — | `dates.filing` | Present |
| Issue Date | 444 | 629 | — | `dates.grant` / `dates.registration` | Present; one legacy field, two contract facts: map by IP type |
| Priority Else Filing Date | 8 | 489 | — | `dates.earliestPriority` (null when no claim) | **Derived function needed**: `priorityElseFiling` |
| Allowance Date | 141 | 419 | 5 | — | **Missing.** Add `dates.allowance`, or anchor on the allowance Action's base date and drop the asset fact `[Judgment]` |
| Local Filing Date | 66 | 176 | — | — | **Missing.** For a national phase the legacy "Filing Date" appears to be the international filing date and "Local Filing Date" the national entry date (rules 1781, 1394) `[Judgment]`. The contract has `dates.filing` and `parent.dates.filing`; say which is which, or add `dates.nationalPhaseEntry` |
| Publication Date | 47 | 130 | 3 | `dates.publication` | Present |
| Standard Expiration Date | 4 | 9 | 80 | `dates.expiry` | Present; OQ-3 (who writes it) has a legacy precedent: rules write it (80 rows) |
| Maximum Term | 8 | 3 | 6 | — | **Missing**: the last date to which the right can be renewed (designs, domain names) |
| Relationship to Parent | 547 | — | — | `filingType.filingKindCode`, `links[].linkTypeCode`, `parent` | Present as codes; 16 **labels** to map (§Q6.2) |
| Procedure | 457 | — | — | `filingType.routeCode` | Present as codes; 15 **labels** to map |
| Parent Country Code | 164 | — | — | `parent.officeSt3Code` | Present (WO, EP, EM, EA, GB, CN) |
| SPC/PTE Eligible | 48 | — | — | — | **Missing** (Yes / No / Yes with Paediatric Extension / null) |
| IP Right Status | 40 | — | 2 | `status.lifecycle` | Present ("In Force" → `IN_FORCE`); a label |
| TLD Subtype | 41 | — | — | — | Domain names: out of scope (decision needed, §Q6.3) |
| Provisional | 22 | — | — | `filingKindCode = PROVISIONAL` | Present |
| First Priority Number | 14 | — | — | `links` | Derived: `hasPriorityClaim` |
| Search Report Publication Date | 4 | 12 | — | — | **Missing**; better as an Action's base date |
| Divisional Filing Date | 2 | 6 | — | — | Missing; probably `dates.filing` of a divisional vs `parent.dates.filing` `[Judgment]` |
| Regulatory Approval Date | 3 | 3 | — | — | **Missing** (SPC / PTE) |
| Priority Date | 1 | 6 | — | `dates.earliestPriority` | Present |
| Annuity Base Date | — | 3 | — | — | Missing; a per-office parameter (which date annuities count from), not a fact `[Judgment]` |
| Order Date, Renewal Year, Expedited Examination Program, Non-Publication Request, Notice of Allowance Date, Calculated Expiration | few | 3 | 4 | — | Minor; review per rule |

Applicability columns on the rule (not conditions):

| Column | Values | Contract | Note |
|---|---|---|---|
| `MatterType` | Patent 1,923 · Design 900 · Trademark 811 · Utility Model 282 · Domain Names 59 · Special Proceeding 38 | `ipType` | Domain Names and Special Proceeding have no `ipType` |
| `SubType` (32 values, every rule lists several) | Priority 3,027 · Divisional 2,932 · Original 2,217 · National/Regional Phase 1,726 · SPC/PTE 1,086 · … | `filingKindCode`, `routeCode`, `ipType = SPC` | A mixed list of kinds, routes and proceedings. It was bulk re-tagged twice (1,033 rules in 2020, 2,735 in 2022), so it is a broad applicability tag, not a careful one `[Judgment]` |
| `Jurisdiction` | 328 country rows, including 12 that are offices or groups (WIPO, EPO, EUIPO, Benelux, OAPI, ARIPO, Eurasian Patent Office, GCC, European Union, UPC Agreement, **Worldwide** with 46 rules) | `office.st3Code` | "Worldwide" must become "any office" |
| `Treaties` | Set on 16 rules only | `office.treaties` | Effectively unused; treaty scope is expressed by country lists |

Action and task attributes:

| Attribute | Use | Design |
|---|---|---|
| Action Type (name) | 1,296 conditions | Action type code |
| Action Date | 2,668 bases, 934 targets, 10 conditions | Action base date |
| Document Code / Description / Date | 854 / 64 conditions; 953 bases | Signal map: value, title phrase, base-date rule |
| Task Subject, Status, Due / Base / Completion / Final Due Date, Extendable, Comments | §Q2, §Q5 | Task type code, member key, activation, member dates, `terminal`, guidance text |

Facts the legacy rules do **not** use, although the contract carries them: entity size (2 rules mention it in text only: 674, 675), claims count, language, mark form, kind of mark, Nice classes, filing basis, design items, ownership. `[Judgment]` Their absence means fee tiers, per-class and per-design logic are missing from the legacy content, not that the contract is wrong.

### Q6.2 Attributes that are labels (must become codes)

| Legacy picklist | Values in conditions | Maps to |
|---|---|---|
| Relationship to Parent | National/Regional Phase (146) · Claims Priority (113) · International Design (90) · Divisional (64) · Null (56) · Claims Priority with New Subject Matter (36) · From Provisional (34) · Continuation-in-part (4) · Inter Parties Reexamination · Ex Parte Reexamination · Confirmation of a Foreign Registration · Industrial Design | `filingKindCode` (`DIVISIONAL`, `CIP`), `routeCode` (`PCT_NATIONAL_PHASE`, `HAGUE_DESIGNATION`), link types (`PRIORITY`, `US_PROVISIONAL_BENEFIT`). "Claims Priority with New Subject Matter" and the two re-examination values have no code in the contract's illustrative lists |
| Procedure | National (336) · Divisional (39) · Madrid (30, by Contains) · Base Extension (Extension of Marks) (27) · EAEU (13) · GCC · OAPI · European Community Trademark · EUIPO · Common Law · Cautionary Notice · Re-Registration of a Foreign Trademark | `routeCode` (`NATIONAL`, `MADRID_DESIGNATION`, `REGIONAL`), `filingKindCode` (`RE_REGISTRATION`). "Base Extension", "Common Law" and "Cautionary Notice" need filing types |
| IP Right Status | In Force · Ordered · Transferred · Expired | `status.lifecycle` / stage codes |
| Task Status | Completed · Missed · Closed - No Action Required · Extension Filed · Historical | Completion outcomes (FR-07) |

### Q6.3 Facts or scope the contract lacks and the rules need

1. **Applicant residency.** 38 rules encode it in their names instead of a condition ("- Non Resident", "(Non-TW Applicant)": Japan 17, Taiwan 10, France 3; e.g. 1069, 1388, 2913). The user chose the right Action type by hand. The contract excludes party names and addresses and exposes only party ids. A derived, code-only fact is needed: `parties.applicantResidentAtOffice` (boolean) or the applicants' country codes.
2. **Contentious proceedings.** 38 rules have matter type "Special Proceeding" and 17 apply only to proceeding sub-types (IPR, interference, opposition, appeal per IP type). The contract has no proceeding record. Decide whether oppositions and appeals are rights, child records or out of R1.
3. **Domain names.** 59 rules. Not an `ipType`. Recommend out of scope for R1 `[Judgment]`.
4. **Accelerated-examination state.** 17 rules (Track One, PPH, accelerated exam; e.g. 81, 569). One fact (`Expedited Examination Program`) is written by a rule. Optional for the US pack.

---

## Q7. Signal-map seed

### Q7.1 The 16 document codes in `tblDocCodeMaster`

`PA, DRW, OATH, ADS, WFEE, IDS, CTNF, TRACK1.GRANT, TRACK1.DENY, A..., NTC.PUB, NOA, IFFE, ISSUE.NTF, MFEE, ABN`

12 are used by conditions. Four are not: `IFFE` (conditions use `IFEE`), `MFEE` (no maintenance-fee rule exists), `PA` (conditions use `PA..`), `TRACK1.DENY`. The table is a prototype list, like `tblLabelMaster`, `tblExecutionMaster` and `tblDateTypeMaster` ("PAIR Date") `[Judgment]`.

### Q7.2 What the rules actually test: 792 distinct document-code values

| Office (by the rule's jurisdiction) | Distinct values | Kind | Examples |
|---|---|---|---|
| United States | 436 | USPTO patent file-wrapper document codes, **plus TSDR trademark document titles** | Codes: `CTNF`, `CTFR`, `CTRS`, `CTAV`, `CTEQ`, `CTMS`, `NOA`, `ABN`, `EXIN`, `N271`, `NTC.PUB`, `ISSUE.NTF`, `IFEE`, `APP.FILE.REC`, `NT.CR.APP.PA`, `NTC.MISS.PRT`, `RCEX`, `A...`, `A.NE`, `AP.B`, `N/AP`, `APEA`, `APDA`, `BD.A`, `PET.DEC`, `SRNT`, `SRFW`, `M327`, `371.NT.C.APN`, `TRACK1.GRANT`, `DIST.E.FILE`, `OA.EMAIL`. Titles: "Abandonment Notice", "Final Action", "Notice of Acceptance Acknowledgement", "PR-Section 8 and 9", "IR-Renewal", "Courtesy E-Reminder of Sec. 8 (6-yr)" |
| European Patent Office | 208 | EPO form numbers | `1081`, `2001`, `2004`, `2004C`, `2004CB`, `2006A`, `2008`, `2310`, `2911O` |
| WIPO | 110 | PCT form codes as named in the USPTO file wrapper | `P.210`, `P.220`, `P.237.OUT`, `P2.401`, `P2.409`, `RO/108`, `PET.PCT` |
| EUIPO | 35 | EUIPO letter codes | `L103`, `L110`, `B201A`, `B211` |
| China, Australia, UPC | 1 each | | `PCT/CN 503`, `ADV`, `7095` |

- Matching: by equality on 792 conditions, `Contains` on 58, `StartsWith` on 2, `NotEqualTo` on 2. One rule can list several codes (868: three form numbers **or** two title phrases → one Action).
- 50 distinct document **descriptions** are also matched (64 conditions): "Communication from the Examining Division" (6), "Summons to attend oral proceedings" (4).
- Every document rule dates its Action at **document date + 0** (all 602 `DOC-ACTION` rules that have a base). No legacy rule models a mail-date vs notification-date distinction or a notification fiction: the signal map's "base date rule" column is new content `[Counsel]`.

### Q7.3 `USPTOCode` and `ActivityCode` columns

- `USPTOCode`: set on 471 rules, 447 distinct values. It repeats the document-code condition (equal on 430 rules, overlapping on 15, different on 12, no document condition on 14). 138 of the 471 are **not US rules**: the column also holds EPO form numbers (`2061, 2007, 2048-2`, `1070`) and stray `CalcCode` strings. Treat it as a cross-check only.
- `ActivityCode`: set on 97 rules, 78 distinct values. Mostly internal `<ruleId>_<n>` keys (`2207_13`), `TM-OPP` on 16 rules, `3542` (an FDA form) on 4. Not an office signal list. `[Judgment]` The `<ruleId>_<n>` values look like a late attempt at stable member keys, which supports design §6.7.

### Q7.4 The 22 labels in `tblLabelMaster`

`Application Filed · File Oath & Declaration · File Drawings · File POA · File ADS · File Fee · Track 1 Request · Look for Track 1 decision · Foreign Priority Claim Deadline · File IDS · Review Filing Receipt · File Assignment · Track 1 Appeal Deadline · Non-Final Office Action · Non-Final Office Action Response Deadline · Non-Final Office Action Extension 1 / 2 / 3 · Non-Final Office Action Track 1 Response Deadline · Maintenance Fee 1 / 2 / 3 Deadline`

**None of the 22 is used as an outcome label** (0 of 22 match any outcome label). They are not event types in the live rule set; design §6.7's "22 labels" should not be described as part of how rules are linked. None maps to an office signal; they are Task type name candidates at best. The three "Maintenance Fee" labels suggest maintenance fees were planned and never built `[Judgment]`.

### Q7.5 Mapping to design §9.0 signal kinds

| Legacy source | Entries | Signal kind (§9.0) | Trust tier it can earn |
|---|---|---|---|
| USPTO patent document codes | most of the 436 | IFW document code | Green from the authenticated feed |
| TSDR document titles | the rest of the 436 (not counted separately) | Standard title phrase (there is no code) | Yellow by the design's rule. `[Judgment]` For trademarks this caps US auto-docketing at yellow unless TSDR status or prosecution-history codes are mapped instead `[to verify]` |
| EPO form numbers | 208 | Form number | Green from an authenticated feed, yellow from PDFs |
| PCT form codes | 110 | Form number | As above. The values are USPTO-style aliases (`P.210`), not WIPO's `PCT/ISA/210`; both spellings are needed |
| EUIPO letter codes | 35 | Form number / notification type | — |
| Document descriptions | 50 | Standard title phrase | Yellow |
| Madrid / Hague | 0 codes | Notification type | **No legacy seed.** Madrid and Hague rules trigger on user-recorded Action names ("Statement of Grant of Protection Received", rule 1057) |

### Q7.6 What a US patent pack obviously needs and the legacy set lacks `[to verify]`

Checked by probing the 436 US values for code names recalled from memory; the names below may not be the exact USPTO spellings, and the USPTO document-code list could not be consulted offline.

| Need | Legacy state |
|---|---|
| **Maintenance fee events** (reminder, payment recorded, expiry for non-payment, petition to reinstate) | Nothing: no rule, `MFEE` unused |
| Electronic acknowledgement receipt (`N417`) | Not found |
| Certificate of correction issued | `COCIN`, `COCOUT`, `COCX` present; no issued-certificate code found |
| Patent term adjustment determinations and requests for reconsideration | Not found |
| Track One **denial** | `TRACK1.DENY` in the master list, used by no rule |
| PTAB trial documents (institution decisions, final written decisions) | Appeal codes present (`APEA`, `APDA`, `BD.A`); trial codes not found |
| The patent **grant** as a signal | `ISSUE.NTF` present; the grant itself is an `Issue Date` field trigger |
| Transaction-history (event) codes as a second signal kind | None: the legacy set uses document codes only |
| Design-specific documents (Hague designations of the US) | Not found |

---

## Q8. History

### Q8.1 What the snapshots contain

| Snapshot | Rule rows | Conditions | Outcomes | US rules |
|---|---|---|---|---|
| 2019-11-22 | 2,619 | — | — | 600 |
| 2020-01-13 | 2,618 | — | — | 599 |
| 2020-07-03 | — | — | 7,626 | — |
| 2020-10-02 | 2,824 | 4,598 | 7,752 | 685 |
| 2021-04-26 | 2,836 | — | — | 682 |
| 2022-04-18 | 3,019 | — | — | 681 |
| Current (last edit 2025-07-31) | 3,415 | 5,699 | 9,485 | 794 |

Only **2020-10-02** is complete (every one of its 2,824 rules has conditions and outcomes).

### Q8.2 Changes between snapshots (rule header columns)

| Interval | Added | Removed | Changed (logic columns) | Most-changed columns | Where |
|---|---|---|---|---|---|
| 2019-11 → 2020-01 | 0 | 1 | 33 | `CalcCode` 23, `TriggerCriteria` 10 | US 12, Taiwan 6 |
| 2020-01 → 2020-10 | 222 | 16 | 1,190 | `SubType` 1,033, `TriggerdBy` 147, `Jurisdiction` 117, `CalcCode` 99 | Added: US 93, Worldwide 42, UK 25, Brazil 24, Canada 24. Changed: US 475 |
| 2020-10 → 2021-04 | 17 | 5 | 81 | `Jurisdiction` 67 | Added: Ukraine 5, Iceland 4. Changed: shared rules 59 |
| 2021-04 → 2022-04 | 194 | 11 | 2,737 | `SubType` 2,735, `IsStatutory` 1,259 | Added: **EPO 133**, EUIPO 14, Kazakhstan 13. Changed: US 623, WIPO 204, EPO 151 |
| 2022-04 → current | 405 | 9 | 1,069 | `CalcCode` 887, `ConditionFormat` 349, `Reference` 234, `Activity` 231 | Added: **US 110, EPO 87**, Denmark 20, Israel 17. Changed: US 168, EPO 135, UK 59 |

"Logic columns" are `RuleType`, `MatterType`, `Jurisdiction`, `Active`, `SubType`, `TriggerdBy`, `ConditionFormat`, `TriggerCriteria`, `CalcCode`. Jurisdiction counts exclude rules listed for ≥ 100 jurisdictions.

Reading the table:
- Total removed in six years: 42 rules. Rules are almost never deleted; they are deactivated (60 inactive) or renamed "[Deprecated]".
- The two huge "changed" counts (2020, 2022) are **bulk re-tagging** of `SubType` and `IsStatutory`, not legal changes `[Judgment]`.
- `ID` is stable: 2,586 IDs exist in both 2019 and today. 241 of them were renamed (7: "Application Filed - All Countries" → "Application Filed - US"), which is exactly the label-as-identity problem.
- Between the complete 2020-10-02 snapshot and today, on the rules present in both: conditions changed on 448 of 2,803, outcomes on 563 of 2,804, and **date offsets or base fields changed on 280** (e.g. 143, 155, 170, 203, 514).
- `versionNotes` is filled on 2,070 rules ("Modified condition format to launch for continuation and provisional applications; changed name to …"). It is a usable free-text change log.

### Q8.3 Is it a regression oracle (design §12 item 4)?

**No, not as written.** `[Judgment]`
- An oracle needs inputs and expected outputs. The snapshots hold rule **definitions** only. There are no cases, no computed dates and no historical dockets in this data.
- The evaluator's semantics were in the Salesforce consumer (inventory §A). The new engine cannot be compared with "the legacy outcome" unless that outcome is recomputed by a re-implementation of assumed semantics, which tests the assumption, not the engine.
- What the snapshots do give:
  1. a **change history**: the 280 rules whose offsets changed since 2020-10 are the best list of places where the law changed or an error was corrected `[Counsel]`; each is a ready-made version-boundary test idea;
  2. a **migration regression test**: run the migration tool on 2020-10-02 and on today's data and check that the diff of generated rules matches the diff of source rows;
  3. evidence for the catch-up review (§12 item 6): 467 of the 771 US rules were last edited before 2021.
- `LastDataTested` is set on 21 rules (2025-02 to 2025-05), several of them now deprecated; `RuleStatus = Released` on 18. There is no test data behind either flag.

A real differential oracle needs **historical dockets** from a customer or from the owner's own data (design §13.2 "replayed historical dockets"), which are not part of this data set.

---

## Q9. The small `rule_*` tables

| Table | Rows | Content |
|---|---|---|
| `rule_definition` | 3 | "Rule 1 / First rule", "Rule 2", "Rule 3" |
| `rule_condition` | 3 | "Type A / Value 1", "Type B / Value 2", "Type A / Value 3" |
| `rule_outcome` | 3 | "Type A / Value 2", … |
| `rule_family_reference` | 2 | `RF-20241028-0001`, `RF-20241028-0002`, created 2024-10-28 21:23 and 21:24 |
| `rule_family_membership` | 2 | Family 2 contains rules 1 and 3 |

- They are an **abandoned 2024 prototype** with placeholder rows, created within two minutes. No columns beyond name / type / value, no dates, no jurisdiction.
- Whether any legacy app code reads them was not checked `[to verify]`.
- **Worth keeping: only the concept.** Someone had concluded that rules need to be grouped into a referenced "family". That is the design's family / block, and the `ActivityCode` values of the form `<ruleId>_<n>` (§Q7.3) are the same idea from the other side. Nothing else is reusable.

---

## Q10. US pack sizing

### Q10.1 Legacy input

| Set | Rules | Notes |
|---|---|---|
| Rules that list the United States | 794 | 710 US-only; 84 shared (50 with 2–99 jurisdictions, 34 with ≥ 100) |
| minus domain-name-only | −23 | |
| **US candidates** | **771** | 9 inactive or marked deprecated |
| of which Patent (most also tagged Design) | 577 | 459 tagged Patent + Design; 114 patent-only |
| of which Trademark | 174 | 132 list Madrid sub-types too |
| of which Design-only | 24 | |
| Treaty routes: WIPO rules | 374 | Patent (PCT) 187, Design (Hague) 69, Trademark (Madrid) 58, Utility Model 55 |
| Treaty routes: rules about Madrid designations of the US | 5 | 1057, 1184, 1234, 1869, 3791 `[Counsel]` |

So the US pack reads **about 770 legacy rules, plus about 190 PCT rules and about 130 Madrid / Hague rules** if the international phases are in scope: roughly 1,100.

### Q10.2 What they turn into

| Legacy pattern (US candidates) | Rules | New artifact | After assembly `[Judgment]` |
|---|---|---|---|
| `DOC-ACTION` | 305 | Signal-map entries | about 305 entries, mapping to fewer Action types |
| `MANUAL-ACTION` | 17 | Action type catalog entries | 17 |
| `DOC-TASK` | 93 (89 with no due date) | Signal-map entries for outgoing filings | about 89 entries; 4 deadline rules |
| `ACT-TASK`, `IP-TASK`, `IP-CYCLE1` | 129 + 37 + 5 | `DeadlineFamily` / `CycleSchedule` rules | about 170 |
| `T-MISS`, `T-EXT` | 103 + 8 | Members of the families above | **111 rules fold into 32 families** (1 to 9 tiers each) |
| `CLOSE` | 54 | Closure groups on those families | 0 new rules |
| `IP-DERIVE`, `IP-ACTION`, `ACT-ACTION`, `T-DONE-TASK`, `T-RECUR` | 10 + 3 + 2 + 3 + 2 | Field derivations, completion Actions, cycle periods | about 15 |

`[Judgment]` The US pack is therefore about **175–190 rules and about 400 signal-map entries**, plus the Action and Task type codes they name, not 771 rules.

### Q10.3 Conversion effort

| Class | US rules | Share | What it means | Main reasons |
|---|---|---|---|---|
| Converts automatically | 457 | 59% | The tool emits the artifact; a person spot-checks | 305 signal entries, 17 catalog entries, simple Action-anchored deadlines |
| Light correction (tool proposes, person confirms) | 304 | 39% | A structural transformation with a review list | Merge tiers into families 111 · document → Action 93 · closure groups 55 · milestone-Action trigger 26 · text match → code list 17 · null-tolerant test 6 · cycle pairing 7 |
| Rewrite (schema change or new logic) | 10 | 1% | Needs the §Q1.3 changes | Computed date written to the right 9 · date-reached trigger 1 |
| **Not in the legacy set at all** (new authoring) | — | — | See the list below | |

By IP type: Patent 301 automatic / 270 light / 6 rewrite; Trademark 144 / 28 / 2; Design-only 12 / 8 / 4.

Work the percentages hide:
1. **Every migrated rule is a draft** (design §12.2). 342 of the 771 have no `Reference` text; 115 of the 274 US rules with a due date have none; only 32 of the 794 have a link. Every rule needs a structured source with a quote.
2. **No roll, no calendar, no notification rule** exists in the legacy data (§Q4.4, §Q7.2). Each of the roughly 180 deadline rules needs its `roll` and base-date decision `[Counsel]`.
3. **Content missing for the US** `[Counsel]`:
   - patent maintenance fees (3.5 / 7.5 / 11.5 years with their windows and grace): no rule;
   - the **opening** date of trademark Section 8 / 9 / 71 windows (rules 1033, 1187, 4005, 1057 store only due and final due);
   - fee tiers by entity size; per-class trademark logic (statement-of-use extensions exist only as tier chains: 598 and 599 have dangling subject references);
   - design-specific rules: 24 design-only rules, 7 of them catalog entries; US design rights largely ride on patent rules through the Patent + Design tag;
   - related work in a block (report to client, consider an IDS): none.
4. **Staleness.** 467 of the 771 were last edited before 2021; 252 since 2024.
5. `IsStatutory = 0` on 130 US rules: `[Judgment]` these are the legacy "not statutory" tasks and are candidates for class `Recommended`.

---

## 3. Recommended changes to `design.md` and `spec.md`

Each row names the section or FR and the change. All are `[Judgment]`.

| # | Where | Change |
|---|---|---|
| R1 | **spec FR-11**; design §12 item 1 and the §12 table row "Not usable as-is" | Replace "parses the three offset syntaxes and outcome rows" with: "builds offsets, base fields and units from `tblOutcomes` (the only complete source); parses `CalcCode` (caret `days^months^years`, slash, suffixes `^99` and `^<date>`) **only as a cross-check** and reports every disagreement". Remove "empty on 1,058 rules" as a gap: those rules need no offset or have one in the outcome rows |
| R2 | **spec FR-11** acceptance; design §12 item 1 | Add an **assembly** stage and its report: (a) group tier, extension, miss and closing rules into one family by the subject chain, listing ambiguous (111) and dangling (6 subject, 34 Action-name) references; (b) pair first-cycle and recurrence rules; (c) emit three kinds of artifact, not one: signal-map entries, Action / Task type catalog entries, and rules. Acceptance: the coverage report counts artifacts by kind and the legacy rules consumed per artifact |
| R3 | design §6.2 last bullet; §12 table "Shape"; §8.1 `CloseEvent` row | Correct "The legacy set already expresses parts of this as 'Close Task' outcomes": outcome type 4 has no rows. Closing is 78 rules that set another task's status, 49 of them on a document. State that `firstCompletes` has no legacy source |
| R4 | design §6.2 closure table; **spec FR-05** | `closedByAction` declares the **close outcome** it records (Completed, with completion date = the Action's base date, or Not applicable). An office "response filed" signal must complete the response tiers as done, not as "Closed by block". Add to FR-05 acceptance: a "response filed" Action from the signal map completes all open response tiers with the document date |
| R5 | design §5.3, §8.8; **spec FR-04**; fact contract §2.1 | Add milestone Actions: a catalog of Action types for published, allowed, granted / registered, national phase entered, regulatory approval; the milestone date fields are written only by recording those Actions. Add: a change to an anchor asset date re-evaluates the rules anchored on it as a recalculation. Add to the contract an open question on whether the BFF raises these or the engine's `FieldDerivation` writes them |
| R6 | **spec FR-01** operator set; design §6.1 item 3 | (a) `plus` accepts a signed period, or add `minus`; `roll` gains `backward`. (b) Add `shiftDays(n)` as a post-step (day before). (c) Add `plusBusinessDays(n, calendarId)`. (d) Add `nextFixedDate(month, day)`. (e) `plus` may take a typed Action fact (`statedPeriod`) declared in the signal map. (f) Add anchor kind `actionFactDate(name)`. Decide (a), (b) and (e) in Phase 0; (c), (d), (f) may ship later but should be reserved in schema v1 so they do not force a major version |
| R7 | **spec FR-04** `CycleSchedule`; design §6.5 | Add: `firstPeriod` distinct from `period`; an optional instalment table (year → offset) for numbered payments; `until` (asset date or cycle count); a per-period `appliesWhenCycleDate` range; and the requirement that the **current period is computable from the asset anchor as of a date** with no prior completion history (docket build; replaces the legacy "Historical" status). Acceptance: a right imported mid-life gets the correct next period |
| R8 | **spec FR-04** `FieldDerivation`; design §6.5, §14.1; contract OQ-3 | A derivation's value may be a **date formula** (expiry = filing + N), not only a code. Propose the answer to OQ-3: the engine writes `dates.expiry` (and a new maximum-term date) through the BFF |
| R9 | design §8.3; **spec FR-04** | Add a system Action `RightDateReached(fact)` produced by the same sweep as `TaskMissed`, for a closed list of asset dates. Use: expiry → stage, redemption or restoration periods |
| R10 | **spec FR-01** match, **FR-03** | Tests declare null handling: `isNull`, and `notIn … matchesNull`. Distinguish "fact does not apply" (no parent) from "fact unknown" so "cannot evaluate" fires only for the second. Contract §0.1 "Nulls" currently merges the two |
| R11 | **spec FR-03**; design §7.1 | Each rule declares its **governing date** for version selection. It is the Action date for prosecution rules, but an asset date (filing or registration) for the 137 regime rules and the cycle date for 20 recurrence rules |
| R12 | design §9.0 "Seed content"; **spec FR-29** | Replace "16 USPTO document codes" with the measured seed: 792 distinct values (US 436, EPO 208, WIPO 110, EUIPO 35) plus 50 title phrases. Add: several signals may map to one Action type; prefix patterns exist (58 `Contains` conditions); both USPTO-alias and office spellings of PCT forms are needed; TSDR entries are titles and so earn yellow at most; Madrid and Hague have no seed; the base-date rule column has no legacy source |
| R13 | design §6.7 first paragraph and "Migration" bullet; **spec FR-06** | Replace "22 labels" (unused) with the measured vocabulary: 769 Action names, 932 task labels (52 differing only by whitespace or case), 5 status values, 16 + 15 picklist labels. Add the status mapping (Extension Filed → Extended; Closed - No Action Required → Not applicable; Historical → completed, imported). State that Task types are generic ("Pay Renewal Fee" is created by 277 rules) and members carry the specifics |
| R14 | design §12 item 2; **spec FR-11** last sentence | Replace "Rules repeated across ≥ 100 jurisdictions become shared rules with national exceptions" with: "the 267 rules listed for ≥ 100 jurisdictions are generic defaults (123 catalog entries, 108 stated-period response deadlines) and become office-independent catalog entries and parameterised rules; treaty periods come from the paired country-list rules (PCT 30 / 31, Madrid 12 / 18, Hague 6 / 12) and become **per-office parameters**; the 733 `tblTreatyGroup` links seed office treaty flags" |
| R15 | design §12 item 4; §13.2 "Differential testing" | Reword: the snapshots are rule definitions (one complete, 2020-10-02), usable as change history and as a migration regression test, **not** as expected outcomes. A differential oracle requires historical dockets, which the owner or a design partner must supply. Add the 280 rules whose offsets changed since 2020-10 as a seed list for version-boundary tests |
| R16 | **spec FR-12**; design §12 item 3 | Add to the US pack: "patent maintenance fees, trademark window opening dates, entity-size tiers and block-related tasks are **not** in the legacy set and are authored new"; and the sizing: about 770 legacy rules → about 180 rules + about 400 signal entries. Add "every US deadline rule gets an explicit `roll` and base-date rule, none of which exists in the legacy data" |
| R17 | fact contract v1 (IP module) §1.5, §1.6, §1.11; design §5.3 | Request: national-phase entry (local filing) date; allowance date or a decision to anchor on the Action; maximum term date; SPC / PTE eligibility and regulatory approval date; an applicant-residency fact (code only); a named derived function `priorityElseFiling`. Record scope decisions: contentious proceedings (55 rules) and domain names (59 rules) |
| R18 | design §13.3; **spec FR-08** | Add checks that the legacy data shows are needed: final due before due (1908, 3256, 4020); a rule whose outcome rows refer to a task label it does not create (3659); a condition format that omits a condition (1206, 3417, 4043); tiers computed from a sibling's due date (14 rules); two active rules with the same trigger, label and overlapping scope (7 groups) |
| R19 | design §6.3, §6.5 | Note that `Watch` and `Notice` have no legacy seed; `Watch` candidates are tasks named "End of …" and "Look for …" |
| R20 | design §8.1 | Note that `CreateFamilyMembers`, `UpdateRecordFamily`, `CreateRecord`, `Notify` and `Email` have no legacy seed; PCT national phase exists only as deadline tasks |
| R21 | `notes/legacy-ip-rules-inventory.md` | Correct three statements: caret order (`d^m^y`); "16 document codes … and 22 labels act as event types" (792 values are tested; the 22 labels are unused); and "Close Task" listed as an outcome type in use (0 rows) |

---

## 4. Phase 0 migration spike plan (refined)

Goal: prove the many-to-one assembly on one office before Phase 1 commits to the schema. Deliverable: `notes/migration-spike.md` (FR-40).

| Step | What | Done when |
|---|---|---|
| 0 | **Freeze the input.** Use the decoded JSON of this review; record table row counts and a hash. Exclude `tblAppToken`, `tblUserInfo`, `Sessions` | Counts match §Q8.1 |
| 1 | **Normalise.** One record per legacy rule from `tblOutcomes` + `tblConditions` + `ConditionFormat`: trigger, tests, created label, base field, due / final offsets with units, status writes, comments. `CalcCode` parsed separately | 3,415 records; the `CalcCode` conflicts listed |
| 2 | **Classify.** Assign the patterns of §Q1.1 and the gap flags of §Q1.3. `model.py` is a reference implementation | Counts equal §Q1.1 |
| 3 | **Vocabulary.** Extract and de-duplicate Action names (769), task labels (932), document values (792), descriptions (50), picklist labels; propose codes; list collisions and near-duplicates | A name → code table with a review column |
| 4 | **Assemble US families.** Start with five blocks: non-final rejection (88, 67, 68, 69, 544, 633), final rejection, notice to file missing parts (86 and its tiers), notice of allowance / issue fee (104, 206, 207), 371 formalities (3370, 3366–3369, 3371, 546). Emit schema v1 JSON | Each block is one rule with members, closure groups and activations; a person can trace it back to the legacy rules |
| 5 | **Assemble one cycle.** US trademark Section 8 / 9: 1033 + 1211; and Section 71: 1234 + 1869 (first period ≠ later period) | One `CycleSchedule` each; the R7 fields exercised |
| 6 | **Signal map.** Convert the 305 US `DOC-ACTION` rules and the 89 completed-task rules into signal-map entries; mark the kind (code vs title) | Entry count, codes per Action type, entries with no code |
| 7 | **EP and PCT slice.** The 367 EPO rules and the 187 WIPO patent rules: run steps 1–3 and 6; assemble the Art. 94(3) block (203 and its parents) and the oral-proceedings rules (3919–3922) to test G1 and G7 | Coverage by verdict A / B / C for EP and PCT |
| 8 | **Gap decisions.** For G1, G2, G9, G10, G11 and R4, R5: write the chosen schema text and one golden case each | Owner accepts or rejects each change (the schema v1 gate of design §15) |
| 9 | **Coverage report.** Per office: legacy rules read, artifacts emitted by kind, rules needing review by reason, rules with no source, rules last edited before 2021 | Matches §Q10 for the US within ± 5% |
| 10 | **Migration regression.** Run steps 1–3 on the 2020-10-02 snapshot; diff against today | The generated diff is explained by the 448 condition and 563 outcome changes |
| 11 | **Excel reconciliation** (design §12 item 5), when the report is supplied | Counts per jurisdiction and IP type agree, or differences are listed |

Out of the spike: legal verification, sources, calendars, `roll` decisions (Phase 1 content work).

---

## 5. Risks

| Risk | Evidence | Mitigation |
|---|---|---|
| The spec's migration assumptions are off in three places (offset source, close outcomes, treaty-shared rules), so task estimates built on FR-11 are wrong | §1 items 1, 2, 7 | Apply R1–R3 and R14 before tasks are created for the migration work |
| The engine silently misses deadlines anchored on dates that are edited on the record rather than recorded as Actions | 684 rules; contract §2.1 | R5; a static check that every asset-date anchor has a milestone Action |
| Family assembly by subject text produces wrong groupings | 111 ambiguous and 6 dangling subject references; 52 labels differing by whitespace or case | A human review list per family; migrate US blocks one by one in the spike (step 4) |
| Month-end, weekend and holiday behaviour is entirely new content | No roll, calendar or notification logic anywhere in the data (§Q4.4) | Counsel sign-off per rule; the 38 edge cases; never label migrated dates as verified |
| Date logic hidden in comments is lost | 31 date-logic comments, 15 "whichever" notes, 8 business-day notes | The tool flags any rule whose notes or comments match these patterns as "manual" |
| "Not equal" tests invert when a fact is empty | 212 rules | R10, with a golden case for a right with no parent |
| US trademark auto-docketing stays yellow | TSDR values are titles (§Q7.5) | Investigate TSDR status / prosecution codes in the Phase 0 extraction probe `[to verify]` |
| The US pack looks 59% automatic but lacks whole subjects | No maintenance fees, no window openings, no entity-size tiers (§Q10.3) | R16; plan authoring time, not only migration time |
| Stale content | 467 of 771 US rules last edited before 2021; last edit of any rule 2025-07-31 | The catch-up review of design §12 item 6, driven by the "changed since 2020-10" list |
| No oracle | §Q8.3 | Obtain historical dockets; until then the acceptance bar rests on official worked examples |
| The operator set closes too early | G3, G4, G7, G8 appear outside the US | Reserve the operators in schema v1 (R6) even if their evaluators ship later |
| Legacy defects are migrated as content | 3207 (inverted test), 3256 (final 6 vs due 60), 3659 (label mismatch), 1077 (wrong field), 3 format mismatches | R18 checks run on the migrated drafts; defects go to the gap report |
| This review's verdicts are computed | The A / B / C split comes from a classifier with keyword rules for notes and comments; about 75 rules were read by hand | Step 2 of the spike re-derives the counts independently; treat percentages as ± a few points |

---

## Appendix A. The stratified sample, rule by rule (178 rules)

| Stratum | Rule | Activity (truncated) | Trigger | Pattern | Verdict | Reason |
|---|---|---|---|---|---|---|
| US patent prosecution | 7 | Application Filed - US | IPRight | IP-ACTION | B | null-tolerant not-in test |
| US patent prosecution | 45 | Application - Claim to Foreign Priority under 37 CFR 1.55 | IPRight | IP-TASK | B | whichever in text only; null-tolerant not-in test |
| US patent prosecution | 52 | Inventor Oath or Declaration Filed - Complete Task (PAIR) | Document | CLOSE | B | closure group / closedByAction |
| US patent prosecution | 94 | Notice of Advisory Action - Look for Notice | Task | T-DONE-TASK | B | completion Action; enumerate text match as codes |
| US patent prosecution | 104 | Issue Fees Due [PTOL-85 Part B] | IPRight | IP-TASK | B | needs milestone Action as trigger |
| US patent prosecution | 106 | Power of Attorney - Complete Task | Document | CLOSE | B | closure group / closedByAction |
| US patent prosecution | 112 | Appeals - File Appeal Brief | Task | T-DONE-TASK | B | completion Action; enumerate text match as codes |
| US patent prosecution | 123 | Appeals - File Notice of Appeal with Conference Request | Action | ACT-TASK | A | name-to-code mapping only |
| US patent prosecution | 171 | Formal Objections After Allowance Response (Quayle Action) | Action | ACT-TASK | A | name-to-code mapping only |
| US patent prosecution | 232 | Decision on Reconsideration Denied | Document | DOC-ACTION | A | name-to-code mapping only |
| US patent prosecution | 252 | Notice of Patent Board Appeal Dismissal or Withdrawal | Document | DOC-ACTION | A | name-to-code mapping only |
| US patent prosecution | 256 | Notice Denying Appeal Hearing Postponement | Document | DOC-ACTION | A | name-to-code mapping only |
| US patent prosecution | 298 | Notice of Additional Fees Due Response | Action | ACT-TASK | A | name-to-code mapping only |
| US patent prosecution | 332 | Supplemental Examination - Notice of Non-Compliant Request | Action | ACT-ACTION | A | name-to-code mapping only |
| US patent prosecution | 501 | File Request for Continued Examination (RCE) - - Complete  | Document | CLOSE | B | closure group / closedByAction |
| US patent prosecution | 516 | [Deprecate] Notice to File Corrected Application Papers Re | Task daily | T-MISS | B | merge tier rules into one family |
| US patent prosecution | 635 | Applicant Arguments / Remarks Made in an Amendment (PAIR) | Document | DOC-TASK | B | document -> Action type, then rule |
| US patent prosecution | 638 | Office of Petitions Decision | Document | DOC-ACTION | A | name-to-code mapping only |
| US patent prosecution | 672 | File Continuation or Divisional - Complete Task (PAIR) | Document | CLOSE | B | closure group / closedByAction |
| US patent prosecution | 674 | Application - Micro Entity Certification (PAIR) | Document | DOC-TASK | B | document -> Action type, then rule |
| US patent prosecution | 750 | Requirements for Sequence Disclosure Notice Reply - 5 Mo.  | Task daily | T-MISS | B | merge tier rules into one family |
| US patent prosecution | 760 | Request for USPTO to Retrieve Priority Documents (PAIR) | Document | DOC-TASK | B | document -> Action type, then rule |
| US patent prosecution | 777 | Reexam - Non-Final Rejection Response - 2 Mo. Ext. | Task daily | T-MISS | B | merge tier rules into one family |
| US patent prosecution | 844 | Prioritized Examination (Track 1) Granted - Program Checkl | Document | IP-DERIVE | A | name-to-code mapping only |
| US patent prosecution | 847 | Notice Reopening Prosecution | Action | ACT-ACTION | A | name-to-code mapping only |
| US patent prosecution | 2872 | Look for Issue/Registration Notification | Task | T-DONE-TASK | B | completion Action |
| US patent prosecution | 3178 | Initiate Derivation Proceedings | IPRight | IP-TASK | B | needs milestone Action as trigger |
| US patent prosecution | 3419 | Request for Covid-19 Patent Application Program Filed [For | IPRight+Action | MANUAL-ACTION | A | name-to-code mapping only |
| US patent prosecution | 3664 | PTE with Pediatric Exclusivity - Standard Expiration Date  | Action | IP-DERIVE | C | G9 computed date written to right |
| US patent prosecution | 3749 | Respond to Letter Restarting Period for Response | Action | ACT-TASK | A | name-to-code mapping only |
| US trademarks | 299 | Notice of Allowance Review [PTOL-85] | IPRight | IP-TASK | B | needs milestone Action as trigger |
| US trademarks | 595 | Statement of Use - 6 Mo. Due Date | IPRight | IP-TASK | B | needs milestone Action as trigger |
| US trademarks | 596 | Statement of Use - 12 Mo. Due Date | Task | T-EXT | B | merge tier rules into one family |
| US trademarks | 597 | Statement of Use - 18 Mo. Due Date | Task | T-EXT | B | merge tier rules into one family |
| US trademarks | 599 | Statement of Intent to Use - 24 Mo. Due Date | IPRight+Task | T-EXT | B | merge tier rules into one family |
| US trademarks | 1033 | Renewals - US - Trademark Renewal and Declaration of Use ( | IPRight | IP-CYCLE1 | B | needs milestone Action as trigger; pair with recurrence rule |
| US trademarks | 1187 | Declarations of Use and Incontestability (Section 8 & 15) | IPRight | IP-CYCLE1 | B | needs milestone Action as trigger; pair with recurrence rule |
| US trademarks | 1211 | Renewals - US - Trademark Renewal Fee (Section 8 & 9) (Rec | IPRight+Task | T-RECUR | B | merge into CycleSchedule |
| US trademarks | 1514 | Madrid - Time Limit To File Opposition | IPRight | IP-TASK | B | enumerate text match as codes; needs milestone Action as trigger |
| US trademarks | 1578 | Madrid Provisional Refusal Time Limit - 18 Mo. | Action | ACT-TASK | B | enumerate text match as codes |
| US trademarks | 1869 | Declaration of Use and/or Excusable Nonuse (Section 71) (M | IPRight+Task | T-RECUR | B | merge into CycleSchedule; enumerate text match as codes |
| US trademarks | 3183 | Request for Extension of Time to Oppose | Action | MANUAL-ACTION | A | name-to-code mapping only |
| US trademarks | 3187 | TTAB - Expert Disclosures Due | Action | ACT-TASK | A | name-to-code mapping only |
| US trademarks | 3196 | TTAB - Notice of Default | Action | MANUAL-ACTION | A | name-to-code mapping only |
| US trademarks | 3199 | TTAB - Defendant Trial Brief Due | Action | ACT-TASK | A | name-to-code mapping only |
| US trademarks | 3377 | Statement of Use - Failure to File SOU (Close Task) | Action | CLOSE | B | closure group / closedByAction |
| US trademarks | 3666 | Opposition Period Closes | Action | MANUAL-ACTION | A | name-to-code mapping only |
| US trademarks | 3791 | Office Action Response (Madrid Protocol) | IPRight+Action | ACT-TASK | B | enumerate text match as codes |
| US trademarks | 3804 | Amendment to Allege Use (TSDR) | Document | DOC-ACTION | A | name-to-code mapping only |
| US trademarks | 3845 | IR-Rep Change (TSDR) | Document | DOC-ACTION | A | name-to-code mapping only |
| US trademarks | 3891 | TEAS Petition to Revive SOU (TSDR) | Document | DOC-ACTION | A | name-to-code mapping only |
| US trademarks | 4005 | Declaration of Use and/or Excusable Nonuse (Section 8) | IPRight | IP-CYCLE1 | B | needs milestone Action as trigger; pair with recurrence rule |
| US designs | 206 | Issue Fees Paid - Complete Task (PAIR) | Document | CLOSE | B | closure group / closedByAction |
| US designs | 229 | Appeals - Notice of Defective Pre-Brief Appeal Response | Action | ACT-TASK | A | name-to-code mapping only |
| US designs | 234 | 2nd or Subsequent Examiner's Answer to Appeal Brief | Document | DOC-ACTION | A | name-to-code mapping only |
| US designs | 480 | Miscellaneous Informational Letter to Applicant - Review | Action | ACT-TASK | A | name-to-code mapping only |
| US designs | 488 | Reexam - File Statement in Support of Reexamination | IPRight | IP-TASK | A | name-to-code mapping only |
| US designs | 690 | Request under Rule 129 to Reopen Prosecution (PAIR) | Document | DOC-TASK | B | document -> Action type, then rule |
| US designs | 743 | Notice to File Missing Parts - Complete Task (PAIR) | Document | CLOSE | B | closure group / closedByAction |
| US designs | 779 | Reexam - Final Rejection Response - 1 Mo. Ext. | Task daily | T-MISS | B | merge tier rules into one family |
| US designs | 802 | Notification of Informal or Nonresponsive Amendment | Document | DOC-ACTION | A | name-to-code mapping only |
| US designs | 3086 | Standard Expiration Date - 15 Yrs (On or After May 13 2015 | IPRight | IP-DERIVE | C | G9 computed date written to right; needs milestone Action as trigger |
| PCT national phase into US | 220 | Notice of 371 Conversion to Regular | Document | DOC-ACTION | A | name-to-code mapping only |
| PCT national phase into US | 221 | Notice of 371 Conversion to Regular Review | Action | ACT-TASK | A | name-to-code mapping only |
| PCT national phase into US | 222 | Notice of 371 Canceled Application Number | Document | DOC-ACTION | A | name-to-code mapping only |
| PCT national phase into US | 223 | Notice of 371 Canceled Application Number Review | Action | ACT-TASK | A | name-to-code mapping only |
| PCT national phase into US | 583 | Notice of DO/EO Missing Requirements under 35 USC 371 | Document | DOC-ACTION | A | name-to-code mapping only |
| PCT national phase into US | 2899 | File National Stage Application (Final - Deadline) - Compl | IPRight | CLOSE | B | closure group / closedByAction |
| PCT national phase into US | 2903 | File National Stage Application (Final Deadline) -30 Mo. | IPRight | IP-TASK | A | name-to-code mapping only |
| PCT national phase into US | 3368 | Notice to File 371 Formalities Response - 2 Mo. Ext. | Task daily | T-MISS | B | merge tier rules into one family |
| PCT national phase into US | 3369 | Notice to File 371 Formalities Response - 1 Mo. Ext. | Task daily | T-MISS | B | merge tier rules into one family |
| PCT national phase into US | 3370 | Notice to File 371 Formalities Response | Action | ACT-TASK | A | name-to-code mapping only |
| PCT national phase into US | 3371 | Notice to File 371 Formalities Response - 5 Mo. Ext. (Fina | Task daily | T-MISS | B | merge tier rules into one family |
| PCT national phase into US | 3409 | Notice of DO/EO Missing Requirements under 35 USC 371 Resp | Action | ACT-TASK | A | name-to-code mapping only |
| EP (EPO) | 868 | Notice of Intention to Grant - Rule 71(3) [EPO Form 2004/2 | Document | DOC-ACTION | B | split OR across fields |
| EP (EPO) | 877 | Look for Publication of Mention of the Grant | Task | T-DONE-TASK | B | completion Action |
| EP (EPO) | 880 | Look for Publication of Mention of the Grant - Complete Ta | IPRight | CLOSE | B | closure group / closedByAction |
| EP (EPO) | 883 | File Divisional Application after Notice of Intention to G | IPRight | IP-TASK | B | needs milestone Action as trigger |
| EP (EPO) | 900 | Communication Regarding the European Search Report - Rule  | Document | DOC-ACTION | A | name-to-code mapping only |
| EP (EPO) | 919 | File Response to Communication Pursuant to Art. 94(3) [2 M | Task daily | T-MISS | B | merge tier rules into one family |
| EP (EPO) | 1805 | EP - Confirm Payment of Claim Fees | IPRight | IP-TASK | B | null-tolerant not-in test |
| EP (EPO) | 1807 | Confirm Payment of Application Filing and Search Fees | IPRight | IP-TASK | B | null-tolerant not-in test |
| EP (EPO) | 1808 | Parent Renewal Fees Due - DIV | IPRight | IP-CYCLE1 | B | needs milestone Action as trigger; pair with recurrence rule |
| EP (EPO) | 2460 | EP - File Divisional Application after Refusal | Action | ACT-TASK | B | enumerate text match as codes |
| EP (EPO) | 2461 | EP - File Statement of Grounds | Task | T-DONE-TASK | B | completion Action |
| EP (EPO) | 2473 | EP - Reply to Filed Observations and Amendments - 2 Mo. Ex | Task | T-EXT | B | merge tier rules into one family |
| EP (EPO) | 2528 | EP - End of Opposition Period - Closed | Action | CLOSE | B | closure group / closedByAction |
| EP (EPO) | 3340 | EP - Standard Expiration Date | IPRight | IP-DERIVE | C | G9 computed date written to right; needs milestone Action as trigger |
| EP (EPO) | 3388 | Set Allowance Date - Notice of Intention to Grant Received | Action | IP-DERIVE | C | G9 computed date written to right |
| EP (EPO) | 3509 | Communication to file a translation of the earlier applica | Document | DOC-ACTION | A | name-to-code mapping only |
| EP (EPO) | 3558 | Invitation to remedy deficiencies pursuant to Rule 58 EPC  | Action | MANUAL-ACTION | A | name-to-code mapping only |
| EP (EPO) | 3586 | Request to File Authorisation R.152(1) to (3)EPC [EPO Form | Action | MANUAL-ACTION | A | name-to-code mapping only |
| EP (EPO) | 3601 | EP - File Response to Deficiencies Concerning Designation  | Action | ACT-TASK | A | name-to-code mapping only |
| EP (EPO) | 3765 | File Response to Communication Pursuant to Art. 94(3) [3 M | Task | T-EXT | B | merge tier rules into one family |
| EP (EPO) | 3982 | Communication pursuant to Rules 161(1) and 162 [EPO Form 1 | Action | MANUAL-ACTION | A | name-to-code mapping only |
| EP (EPO) | 3992 | File Response to Extended European Search Report. | Action | ACT-TASK | A | name-to-code mapping only |
| EP (EPO) | 4041 | EP - File Voluntary Written Submissions/Amendments? [EPO F | Task | T-CREATED | C | G1 before-date offset; G7 anchor on Action fact date |
| EP (EPO) | 4042 | EP - File Information needed for video conferencing [EPO F | Task | T-CREATED | C | G1 before-date offset; G7 anchor on Action fact date |
| Madrid | 594 | Application Filed - Trademark Application Filed | IPRight | IP-ACTION | A | name-to-code mapping only |
| Madrid | 817 | Office Action - Request for Extension of Time to Response  | Task | T-DONE-CLOSE | B | completion Action; closure group / closedByAction; enumerate text match as codes |
| Madrid | 1186 | Renewals - WO - Trademark Renewal Fee (Madrid) | IPRight | IP-CYCLE1 | B | needs milestone Action as trigger; pair with recurrence rule |
| Madrid | 1430 | Renewals - Madrid - Trademark Renewal Fee (Recurrence) | Task | T-RECUR | B | merge into CycleSchedule |
| Madrid | 1539 | Madrid - Time Limit To File Opposition | IPRight | IP-TASK | B | enumerate text match as codes; needs milestone Action as trigger |
| Madrid | 1660 | MZ - Declaration of Intent to Use (Madrid) | IPRight | IP-CYCLE1 | B | enumerate text match as codes; needs milestone Action as trigger; pair with recurrence rule |
| Madrid | 1741 | Madrid - Time Limit To File Opposition | IPRight | IP-TASK | B | enumerate text match as codes; needs milestone Action as trigger |
| Madrid | 2068 | Confirmation of Total Provisional Refusal Received - WO -  | Action | CLOSE | B | closure group / closedByAction |
| Madrid | 2664 | Publication Date Update | Action | IP-DERIVE | C | G9 computed date written to right |
| Madrid | 2984 | Office Action Response - 5 Mo. Due Date (Extendable) | Action | ACT-TASK | A | name-to-code mapping only |
| Madrid | 2995 | Office Action Received - 30 Day Due Date (Extendable) | Action | MANUAL-ACTION | A | name-to-code mapping only |
| Madrid | 3167 | Office Action Response - 60 Day Due Date | Action | ACT-TASK | A | name-to-code mapping only |
| Madrid | 3275 | SOU Extension Request Filed (TSDR) | Document | DOC-ACTION | A | name-to-code mapping only |
| Madrid | 3277 | Response to ITU Unit Action Filed (TSDR) | Document | DOC-ACTION | A | name-to-code mapping only |
| Hague | 712 | Deposited Microorganisms/Bio Material (RO/134) (PAIR) | Document | DOC-TASK | B | document -> Action type, then rule |
| Hague | 1474 | [Removed] Application - File Priority Applications (Paris  | IPRight | IP-TASK | B | null-tolerant not-in test |
| Hague | 2072 | Hague Provisional Refusal Time Limit | Action | ACT-TASK | A | name-to-code mapping only |
| Hague | 2118 | Notice of Irregularities Received | Action | ACT-ACTION | A | name-to-code mapping only |
| Hague | 2126 | Submit Reproductions - Deferment of Publication Requested  | Action | ACT-TASK | A | name-to-code mapping only |
| Hague | 2259 | Design Pay 15th Year Renewal - WO - 20 Yr. Term | IPRight | IP-CYCLE1 | B | needs milestone Action as trigger; pair with recurrence rule |
| Hague | 2271 | Design Pay 35th Renewal - WO - 40 Yr. Term | IPRight | IP-CYCLE1 | B | needs milestone Action as trigger; pair with recurrence rule |
| Hague | 2544 | Application - File Related Application(s) Claiming Priorit | IPRight | IP-TASK | A | name-to-code mapping only |
| Hague | 2665 | Publication Date Update | Action | IP-DERIVE | C | G9 computed date written to right |
| Hague | 3004 | Office Action Response - 30 Day Due Date | Action | EMPTY | C | G0 broken rule |
| Hague | 3007 | Office Action Received - 2 Mo. Due Date (Extendable) | Action | MANUAL-ACTION | A | name-to-code mapping only |
| Hague | 3040 | Office Action Received - 5 Mo. Due Date | Action | MANUAL-ACTION | A | name-to-code mapping only |
| Renewal/annuity Japan | 938 | Renewals - JP - Trademark Renewal Fee | IPRight | IP-CYCLE1 | B | needs milestone Action as trigger; pair with recurrence rule |
| Renewal/annuity Japan | 2060 | Annuity - JP- Annual Maintenance Fee | IPRight | IP-CYCLE1 | B | needs milestone Action as trigger; pair with recurrence rule; null-tolerant not-in test |
| Renewal/annuity Japan | 2061 | Annuity - JP- Annual Maintenance Fee - Recurrence | IPRight+Task | T-RECUR | C | G6 cycle end bound; merge into CycleSchedule |
| Renewal/annuity China | 935 | Renewals - CN - Trademark Renewal Fee | IPRight | IP-CYCLE1 | C | G2 day-before adjustment; needs milestone Action as trigger; pair with recurrence rule |
| Renewal/annuity China | 2398 | Notification of Termination of Patent Right | Action | MANUAL-ACTION | A | name-to-code mapping only |
| Renewal/annuity China | 2399 | CN - File Request for Reconsideration | Action | ACT-TASK | A | name-to-code mapping only |
| Renewal/annuity China | 2400 | Prioritized Examination Requested | Action | MANUAL-ACTION | A | name-to-code mapping only |
| Renewal/annuity China | 3316 | CN - Pay Grant Fees with Accrued Annuities | IPRight | IP-CYCLE1 | B | needs milestone Action as trigger; pair with recurrence rule |
| Renewal/annuity China | 3356 | Annuity - CN - Annual Maintenance Fee | IPRight | IP-CYCLE1 | B | needs milestone Action as trigger; pair with recurrence rule |
| Renewal/annuity Korea - South | 1030 | Renewals - KR - Trademark Renewal Fee | IPRight | IP-CYCLE1 | B | needs milestone Action as trigger; pair with recurrence rule |
| Renewal/annuity Korea - South | 2216 | Pay Grant and Accrued Annuity Fees - KR | IPRight | IP-CYCLE1 | B | needs milestone Action as trigger; pair with recurrence rule; null-tolerant not-in test |
| Renewal/annuity Korea - South | 2217 | Annuity - Annual Maintenance Fee | IPRight | IP-CYCLE1 | B | needs milestone Action as trigger; pair with recurrence rule; null-tolerant not-in test |
| Renewal/annuity Korea - South | 2433 | KR - File Request for Reconsideration | Action | ACT-TASK | A | name-to-code mapping only |
| Renewal/annuity Korea - South | 3695 | KR - File Request for Reconsideration - Additional 30 Day  | Task | T-EXT | B | merge tier rules into one family |
| Renewal/annuity Korea - South | 3704 | KR - File Request for Reconsideration - 30 Day Extension | Task | T-EXT | B | merge tier rules into one family |
| Renewal/annuity United Kingdom | 1008 | Renewals - GB - Trademark Renewal Fee (After Oct 31 1994) | IPRight | IP-CYCLE1 | B | needs milestone Action as trigger; pair with recurrence rule |
| Renewal/annuity United Kingdom | 1371 | Renewals - GB - Trademark Renewal Fee (After Oct 31 1994)  | IPRight+Task | T-RECUR | C | G8 per-cycle regime test; merge into CycleSchedule |
| Renewal/annuity United Kingdom | 1372 | Renewals - GB - Trademark Renewal Fee (Prior to Oct 31 199 | IPRight+Task | T-RECUR | C | G8 per-cycle regime test; merge into CycleSchedule |
| Renewal/annuity United Kingdom | 1428 | Renewals - GB - Trademark Renewal Fee (Prior to Oct 31 199 | IPRight | IP-CYCLE1 | B | needs milestone Action as trigger; pair with recurrence rule |
| Renewal/annuity United Kingdom | 1429 | Renewals - GB - Trademark Renewal Fee (Prior to Jul 2 1938 | IPRight | IP-CYCLE1 | B | needs milestone Action as trigger; pair with recurrence rule |
| Renewal/annuity United Kingdom | 2594 | Renewals - GB - EUIPO Trademark Renewal Fee (After Oct 31  | IPRight+Task | T-RECUR | C | G8 per-cycle regime test; merge into CycleSchedule |
| Renewal/annuity Canada | 1366 | Renewals - CA - Pay Trademark Renewal Fee (Prior to Sep 1  | IPRight | IP-CYCLE1 | B | needs milestone Action as trigger; pair with recurrence rule |
| Renewal/annuity Canada | 2333 | File Request for Certificate of Supplementary Protection ( | Action | ACT-TASK | A | name-to-code mapping only |
| Renewal/annuity Canada | 2870 | Renewals - CA - Pay Trademark Renewal Fee (After June 17 2 | IPRight | IP-CYCLE1 | B | needs milestone Action as trigger; pair with recurrence rule |
| Renewal/annuity Canada | 2957 | Renewals - CA - Pay Trademark Renewal Fee (After June 17 2 | IPRight+Task | T-RECUR | C | G8 per-cycle regime test; merge into CycleSchedule |
| Renewal/annuity Canada | 3101 | Renewals - CA - Pay Trademark Renewal Fee (Prior to Sep 1  | IPRight+Task | T-RECUR | C | G8 per-cycle regime test; merge into CycleSchedule |
| Renewal/annuity Canada | 3109 | CA- File Response to Notification of Non-Compliance (prior | Action | ACT-TASK | A | name-to-code mapping only |
| Renewal/annuity Brazil | 926 | Renewals - BR - Trademark Renewal Fee | IPRight | IP-CYCLE1 | B | needs milestone Action as trigger; pair with recurrence rule |
| Renewal/annuity Brazil | 3798 | Pay Grant Fees 60 Days | IPRight | IP-CYCLE1 | B | needs milestone Action as trigger; pair with recurrence rule |
| Renewal/annuity Australia | 942 | Renewals - AU - Trademark Renewal Fee | IPRight | IP-CYCLE1 | B | whichever in text only; needs milestone Action as trigger; pair with recurrence rule |
| Shared >=100 jurisdictions | 51 | Application - Check For Filing Receipt | IPRight | IP-TASK | B | split OR across fields |
| Shared >=100 jurisdictions | 185 | Office Action Response - 3 Mo. Due Date | Action | ACT-TASK | A | name-to-code mapping only |
| Shared >=100 jurisdictions | 1266 | Non-Use Grace Period | IPRight | IP-TASK | B | needs milestone Action as trigger |
| Shared >=100 jurisdictions | 1376 | Check for Receipt of Patent Certificate | IPRight | IP-TASK | B | needs milestone Action as trigger; null-tolerant not-in test |
| Shared >=100 jurisdictions | 1530 | Notice to Comply with Formal Requirements Response - 2 Mo. | Action | ACT-TASK | A | name-to-code mapping only |
| Shared >=100 jurisdictions | 1550 | Notice of Refusal - 3 Mo. Due Date | Action | MANUAL-ACTION | A | name-to-code mapping only |
| Shared >=100 jurisdictions | 1554 | Notice of Refusal - 30 Day Due Date | Action | MANUAL-ACTION | A | name-to-code mapping only |
| Shared >=100 jurisdictions | 2069 | Statement of Grant of Protection Received - Complete Task | Action | CLOSE | B | closure group / closedByAction |
| Shared >=100 jurisdictions | 2079 | Application - Check For Filing Receipt | IPRight | IP-TASK | A | name-to-code mapping only |
| Shared >=100 jurisdictions | 2109 | Request for Reconsideration - 6 Mo. Due Date | Action | ACT-TASK | A | name-to-code mapping only |
| Shared >=100 jurisdictions | 2114 | Request for Reconsideration - 2 Mo. Due Date | Action | ACT-TASK | A | name-to-code mapping only |
| Shared >=100 jurisdictions | 2516 | Application - Check for Publication Notice - 18 Mo. - Clos | IPRight | CLOSE | B | closure group / closedByAction |
| Shared >=100 jurisdictions | 2517 | Application - Check for Publication Notice - 18 Mo. - Clos | Action | CLOSE | B | closure group / closedByAction |
| Shared >=100 jurisdictions | 2523 | Check for Receipt of Patent Certificate - Closed | Action | CLOSE | B | closure group / closedByAction |
| Shared >=100 jurisdictions | 2635 | Standard Expiration Date - 20 Yrs | IPRight | IP-DERIVE | C | G9 computed date written to right; needs milestone Action as trigger |
| Shared >=100 jurisdictions | 2663 | Publication Date Update | Document+Action | IP-DERIVE | C | G9 computed date written to right |
| Shared >=100 jurisdictions | 2804 | Publication of Utility Model Application | Action | MANUAL-ACTION | A | name-to-code mapping only |
| Shared >=100 jurisdictions | 3247 | Add Renewal Term | Task | T-DONE-TASK | B | completion Action |
| Shared >=100 jurisdictions | 3324 | Set Allowance Date - Notice of Allowance Received | Action | IP-DERIVE | C | G9 computed date written to right |
| Shared >=100 jurisdictions | 3331 | Set Allowance Date - Publication of Notice of Acceptance R | Action | IP-DERIVE | C | G9 computed date written to right |
| Shared >=100 jurisdictions | 3380 | Application Filed - PCT National Phase | IPRight | IP-ACTION | A | name-to-code mapping only |
| Shared >=100 jurisdictions | 3381 | Application Filed - Non-US - Divisional | IPRight | IP-ACTION | A | name-to-code mapping only |
| Shared >=100 jurisdictions | 3382 | Application Filed - Non-U.S. | IPRight | IP-ACTION | A | name-to-code mapping only |
| Shared >=100 jurisdictions | 3731 | Renewals - Trademark Renewal Fee (Recurrence) | IPRight+Task | T-RECUR | B | merge into CycleSchedule |
