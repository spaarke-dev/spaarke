# Volume workload model (Phase 0, task 014)

> **Date**: 2026-12-08
> **Serves**: FR-40, NFR-03; design §8.4, §8.5, §15.1 (Steps 1 and 2). Input to tasks 015 (synthetic portfolio), 016 (M2, M3, M6, M8) and 017 (M1 benchmark, host decision). The decision note itself, `notes/volume-sizing.md`, is written after those tests; this note supplies the model and the targets they test against.
> **Status of every number**: nothing here is a test result. Each number carries one label:
> - **owner**: given by the owner (the reference firm, design §15.1).
> - **derived**: computed from Helios rule data or Helios source evidence, with the source id from §2 (H1 to H15).
> - **design**: a design-document parameter (design §8.3, §15.1) with no Helios evidence behind it.
> - **assumption**: a modelling choice made here, to be replaced by counts from design partners or by the synthetic portfolio (§15.1 Step 2, sources 1 to 3).
> **Rule data**: the decoded legacy rule tables (`tblRuleDefination`, `tblConditions`, `tblOutcomes`). Their counts were recomputed on 2026-12-08 as aggregate counts only; they agree with `review-helios-docketing-2026-12.md` §2.4 (3,355 active rules; Action 1,132, IPRight 1,123, Document 749, Task 228 triggers). No client data, no personal data and no credentials were read or copied.
> **Helios engine output is never an expected result** (spec A1): only counts of rules, outcomes and fixtures are used here.

---

## 1. Summary

1. **Mid profile at go-live: about 4.6 million `sprk_event` rows in the Base scenario and 10.8 million in the Stress scenario**, of which only **221,250 (Base) to 442,500 (Stress) are open Tasks** that the docket build writes. The rest is imported history (Actions, closed Tasks) and old-docket rows, owned by the onboarding import project (D-DK-26).
2. **Large (300,000 assets): 10.0 million (Base) to 23.4 million (Stress) rows.** The 60-million-row escalation trigger in task 014 is **not reached**. Stress reaches 60 million at about 770,000 assets; an extreme history case (every asset carries 21 Actions and 100 Tasks) reaches it at about 465,000 assets (§6).
3. **Docket build writes (Mid)**: 758,750 rows Base, 1,643,750 Stress (open Tasks, diff/staging rows, per-asset run records). It reads 1.27 to 2.75 million rows. Writes dominate engine time, as design §8.4 says.
4. **Required write rate**: if writing may use half of the build window, Mid Stress needs **114 rows/s sustained** and Large Stress needs 41 rows/s. M3 therefore targets **≥ 150 rows/s** (§7).
5. **Reminder-override rows stay small**: 4,425 (Base) to 44,250 (Stress) at Mid, against 885,000 to 2.2 million reminder rows that the not-materialized design avoids (design §8.3).
6. **A finding for task 017**: the legacy active rules expand to **71,720 (rule, matter type, jurisdiction) instances** over 1,520 (type, jurisdiction) keys, about 14 times the "~5,000 rules" in the M1 definition. The busiest keys carry 573 rules (patents, US) and 480 (designs, US). M1 should size the index at both numbers (§7, M1).

---

## 2. Helios sources for every multiplier

Source ids are cited in the tables below. "Review" is `notes/review-helios-docketing-2026-12.md`. Paths are relative to the Helios tree, as in the review. Rule-data rows say which tables and columns were counted so the counts can be reproduced.

| Id | Fact (label: derived) | Helios source |
|---|---|---|
| H1 | One patent fixture holds **21 Actions and 49 Tasks**, a lifetime count including completed and historical Tasks | `PluginsUnitTests\Runners\UpdateCreateActionsTasksRunnerTests.cs:21-22` (review §7) |
| H2 | One embedded engine response holds **more than 100 Tasks** | same fixture family (review §7); `PctLabelRepair\PluginTestHelper.cs:100-660` (review §9.1) |
| H3 | **3,355 active rules; 2,264 New Task outcomes; 2,262 rules create exactly one Task**; 1,093 rules create none. Triggers: Action 1,132, IPRight 1,123, Document 749, Task 228 | rule data: `tblRuleDefination.Active`, `.TriggerdBy`; `tblOutcomes.OutcomeType = 2` (review §2.4) |
| H4 | **Tasks per Action type.** For each (matter type, jurisdiction, Action Type) key reached by an Action-triggered rule with one "Action Type = value" condition (30,206 keys), the New Task outcomes of the matching rules were summed. Patents: mean 0.74, median 1, p90 1, max 9 (6,443 keys); **US patents mean 1.00** (83 keys). Trademarks: mean 0.90, median 1, max 15; **US trademarks mean 1.65**. Designs: mean 0.89, median 1, max 7; US designs 1.01 | `tblRuleDefination.TriggerdBy = 5`; `tblConditions.Field = 239` ("Action Type", `tblFieldMapping`), Operator EqualTo; `tblOutcomes.OutcomeType = 2` |
| H5 | **Tasks created when an asset itself is created or updated** (IPRight-triggered New Task outcomes, per jurisdiction, conditions not applied, so an upper bound). Patents: mean 9.73, median 9, p90 16, max 28 (US). Trademarks: mean 4.89, median 6, p90 8, max 13 (US 10). Designs: mean 4.00, median 4, p90 8, max 16 (US 13) | `tblRuleDefination.TriggerdBy = 1`; `tblOutcomes.OutcomeType = 2`; scope from `.MatterType`, `.Jurisdiction` |
| H6 | **Chained Actions.** Action-triggered rules carry 322 New Action outcomes over 1,132 rules (0.28 per rule). Document-triggered rules carry 594 over 749 (0.79 per rule); 109 New Task outcomes (0.15 per rule). The review counts 618 outcomes that set an Action date from a Document Date (§6.2) | `tblOutcomes.OutcomeType = 1`, by trigger |
| H7 | **Recurrence is a minority shape.** 124 of 2,264 New Task definitions take their dates from another Task's Base Date (recurring), 120 from its Due Date, 11 from its Completion Date; 139 rules are recurring-shaped; 512 rules concern renewals, annuities or maintenance fees (352 trademark, 98 design, 49 domain name, 10 patent) | review §4.1, §2.5, §5.1 |
| H8 | **Patent annuities recur every 12 months** in 69 of 75 complete patent annuity rules; the default maximum term is filing + 20 years (design §15.1 has about 20,000 annuities a year for 20,000 in-force patents: 1.0 per in-force patent) | `Solutions\Tables\Jurisdiction (hip_country).xlsx` (review §5.2); `Core\Utilities\Helpers.cs:5702-5953` (review §5.3) |
| H9 | **Write pattern.** One Create per row, in parallel at the recommended degree, plugins bypassed; the oldest path used `CreateMultipleRequest`. **Helios holds no throughput number** | `Enterprise.Jobs\Extensions\CrmServiceExtensions.cs:37-130`; `UpdateCreateActionsTasksRunner.cs:399-406` (review §7) |
| H10 | **Read pattern.** Every evaluation re-reads all Actions and Tasks of the matter and the field mappings; a US matter evaluates up to 703 rules per pass, up to 10 passes | `DocketEngineJobHandler.cs`; `FieldMappings.cs`; `Engine\RuleEngine.cs:30-58` (review §7) |
| H11 | **Bulk build was never solved.** The migration script slept 30 s per patent (commented out): 138,000 assets at 30 s is 48 days | `PluginsUnitTests\Scripts\MigrateAutoDocketingMatters.cs` (review §7) |
| H12 | **Reminders were ordinary Task rows**, so Helios has no reminder-override rate | `Reminders\CustomRules.cs` (review §2.3, §9.2) |
| H13 | **Rule scope expansion.** A rule's scope is a comma list of matter types and jurisdictions. Summing (matter types × jurisdictions) over the 3,355 active rules gives **71,720 instances over 1,520 (type, jurisdiction) keys**; rules per key: mean 47, median 61, max 573 (patents, US). Patents: 275 keys, mean 65, max 573. Trademarks: 325 keys, mean 69, max 170. Designs: 274 keys, mean 76, max 480 | `tblRuleDefination.MatterType`, `.Jurisdiction` (review §12 risk 7) |
| H14 | **One evaluation per matter at a time** (Service Bus session = matter id) | `DocketEngineJobHandler.cs:22` (review §7) |
| H15 | **Request and response stored per evaluation** in `hip_ideapimessage` (large at 100+ Tasks per response) | `ApiMessageLog` (review §7) |

---

## 3. Parameters

| Parameter | Base | Stress | Label and source |
|---|---|---|---|
| Reference firm, assets by type and state | trademarks 90,000 = 10,000 / 50,000 / 30,000; patents 40,000 = 10,000 / 20,000 / 10,000; designs 8,000 = 2,500 / 2,500 / 3,000 (Active / In force / Closed) | same | **owner** (design §15.1) |
| Small and Large mix | the reference firm's mix, scaled to 15,000 and 300,000 | same | **assumption**: the owner has not given a mix for them; Large is "300,000+, to be confirmed" |
| Imported history Actions per asset | 10 | 21 | Base **design** (§15.1: "~10 historical Actions"); Stress **derived**, H1 (patent lifetime) applied to every asset, which is an upper bound for trademarks and designs |
| Imported closed Tasks per asset | 20 | 49 | Base: low end of the review's "20 to 50 tasks per asset" (R15, from H1); Stress **derived**, H1 |
| Open Tasks per Active asset | 5 | 10 | Base **design** (§15.1 "~5 open family items"); Stress **derived**, H5 patent mean 9.73 rounded up, applied to all types (trademark and design means are 4.89 and 4.00) |
| Open Tasks per In-force asset | 1.5 | 3.0 | Base **design** (§15.1 "~1.5 next-cycle items"); Stress **assumption** (double) |
| Open Tasks per Closed asset | 0 | 0 | **design** (§8.4: closed matters are skipped) |
| Old-docket rows per open Task | 1.0 | 1.5 | **assumption**. The reconciliation compares them one to one (design §8.4 step 5); Stress adds legacy duplicates, unaccepted and custom rows, which the review names as diff classes (R8) without a count |
| Prosecution Actions per Active asset per year | 1.5 | 2.0 | **design** (§15.1 "~1 to 2 office events a year") |
| Cycle Actions per In-force asset per year | patents 1.0; trademarks 0.1; designs 0.2 | same | patents **derived**, H8; trademarks and designs **design** (§15.1: 5,000 and 500 a year for 50,000 and 2,500 in-force assets, which is 10-year and 5-year terms). Mid gives 25,500 a year, the design's figure |
| Tasks per prosecution Action | 1.0 | 2.33 | Base **derived**, H4 (median 1; US patents 1.00); Stress **derived**, H1 (49 Tasks ÷ 21 Actions) |
| Reminders per Task | 4 | 5 | **design** (§8.3 "3 to 5 reminders"); Base is the middle |
| Reminder-override rate (open Tasks with an override or snooze row) | 2% | 10% | **assumption**; H12 gives no rate |
| Working days per year | 250 | 250 | **assumption** |
| Share of a build or preview window available for writes (or reads) | 50% | 50% | **assumption**: the other half is for evaluation, the diff, throttling pauses and retries |
| Rows per page read | 5,000 | 5,000 | **assumption**: the page size of a paged query |
| Release-recalculation writes per affected open Task | 1 (date updated in place) | 2 (old superseded, new created) | **assumption**; design §8.2 reversal and Supersede |

---

## 4. Row counts per profile

### 4.1 Assets by profile (owner data, scaled)

| Profile | Type | Total | Active | In force | Closed |
|---|---|---|---|---|---|
| Small | Trademarks | 9,783 | 1,087 | 5,435 | 3,261 |
| Small | Patents | 4,348 | 1,087 | 2,174 | 1,087 |
| Small | Designs | 870 | 272 | 272 | 326 |
| **Small** | **All** | **15,001** | **2,446** | **7,881** | **4,674** |
| Mid (owner reference firm) | Trademarks | 90,000 | 10,000 | 50,000 | 30,000 |
| Mid | Patents | 40,000 | 10,000 | 20,000 | 10,000 |
| Mid | Designs | 8,000 | 2,500 | 2,500 | 3,000 |
| **Mid** | **All** | **138,000** | **22,500** | **72,500** | **43,000** |
| Large | Trademarks | 195,652 | 21,739 | 108,696 | 65,217 |
| Large | Patents | 86,956 | 21,739 | 43,478 | 21,739 |
| Large | Designs | 17,392 | 5,435 | 5,435 | 6,522 |
| **Large** | **All** | **300,000** | **48,913** | **157,609** | **93,478** |

Small rounds to 15,001 assets because each cell is rounded; task 015's ±2% check is satisfied. Docket build evaluates Active and In-force assets only: **10,327 (Small), 95,000 (Mid), 206,522 (Large)**. Mid matches the design's "~95,000".

### 4.2 Assets, Actions, open Tasks, closed Tasks and reminder-override rows

Rows are `sprk_event` unless stated. "Actions" and "closed Tasks" are imported history (owned by the onboarding import project, D-DK-26, and counted here for storage and sweep sizing). "Open Tasks" are what the docket build writes. Each row group follows from §3; every multiplier traces to H1, H4, H5 and H8.

**Base scenario**

| Row group | Small | Mid | Large |
|---|---|---|---|
| Assets | 15,001 | 138,000 | 300,000 |
| Assets evaluated at build | 10,327 | 95,000 | 206,522 |
| Actions (imported history) | 150,010 | 1,380,000 | 3,000,000 |
| Closed Tasks (imported history) | 300,020 | 2,760,000 | 6,000,000 |
| Open Tasks (engine output at build) | 24,052 | 221,250 | 480,978 |
| Old-docket rows (imported, for the diff) | 24,052 | 221,250 | 480,978 |
| **`sprk_event` rows at go-live** | **498,133** | **4,582,500** | **9,961,957** |
| Reminder-override rows (`sprk_eventreminder`) | 481 | 4,425 | 9,620 |
| Reminder rows if materialized (not built; design §8.3) | 96,206 | 885,000 | 1,923,914 |

**Stress scenario**

| Row group | Small | Mid | Large |
|---|---|---|---|
| Assets | 15,001 | 138,000 | 300,000 |
| Assets evaluated at build | 10,327 | 95,000 | 206,522 |
| Actions (imported history) | 315,021 | 2,898,000 | 6,300,000 |
| Closed Tasks (imported history) | 735,049 | 6,762,000 | 14,700,000 |
| Open Tasks (engine output at build) | 48,103 | 442,500 | 961,957 |
| Old-docket rows (imported, for the diff) | 72,154 | 663,750 | 1,442,936 |
| **`sprk_event` rows at go-live** | **1,170,328** | **10,766,250** | **23,404,892** |
| Reminder-override rows (`sprk_eventreminder`) | 4,810 | 44,250 | 96,196 |
| Reminder rows if materialized (not built) | 240,515 | 2,212,500 | 4,809,785 |

Notes:
- The Base Mid open-Task figure, 221,250, reproduces the design's "≈ 220,000 tasks". **It is a count of open Tasks.** The review (R15) asked that this be stated: the history is sized separately (here 2.8 million to 6.8 million closed Tasks at Mid, which matches the review's 2.8 to 6.9 million).
- Helios kept completed and historical Tasks (49 per patent, H1), so a firm arriving from Helios has history at the Stress end.
- Per-asset average: 33 rows (Base) and 78 rows (Stress) at go-live.

---

## 5. Docket build and release-recalculation write counts

### 5.1 Docket build (design §8.4)

What the build writes: one `sprk_event` row per open Task (stamps are columns, not rows); one diff or staging row per compared item (at most open Tasks plus old-docket rows, since each item appears at most once); one run record per evaluated asset (NFR-07, and the per-asset idempotency key of §8.4 step 7). One change set and one Decision Record entry for the approval are negligible and not counted. Past-due-at-cutover items are flags on Task rows, not extra rows. If the diff or staging rows are held in an elastic table (M8), they are not `sprk_event` rows.

**Base scenario**

| Docket build | Small | Mid | Large |
|---|---|---|---|
| Open Task rows written to `sprk_event` | 24,052 | 221,250 | 480,978 |
| Diff / staging rows written | 48,103 | 442,500 | 961,957 |
| Per-asset run records written | 10,327 | 95,000 | 206,522 |
| **Total rows written** | **82,482** | **758,750** | **1,649,458** |
| Rows read (evaluated assets × (1 + history Actions) + old docket) | 137,648 | 1,266,250 | 2,752,720 |
| Pages read at 5,000 rows | 28 | 253 | 551 |

**Stress scenario**

| Docket build | Small | Mid | Large |
|---|---|---|---|
| Open Task rows written to `sprk_event` | 48,103 | 442,500 | 961,957 |
| Diff / staging rows written | 120,258 | 1,106,250 | 2,404,892 |
| Per-asset run records written | 10,327 | 95,000 | 206,522 |
| **Total rows written** | **178,688** | **1,643,750** | **3,573,372** |
| Rows read | 299,348 | 2,753,750 | 5,986,420 |
| Pages read at 5,000 rows | 60 | 551 | 1,197 |

For comparison, Helios evaluation would have read every Action and Task of every matter on every evaluation (70 rows per patent lifetime, H1 and H10): 95,000 assets × 30 Base history rows is 2.85 million rows before any old-docket row. The design's per-Action, per-asset reads avoid the repeat, but this is a comparison of designs, not a test.

### 5.2 Release recalculation

A release recalculation is the impact preview (reads, no `sprk_event` writes; it writes one `sprk_rulesimulation` row and a report, task 303) followed, on apply, by a change set. Helios had no recalculation and no preview (review §8), so **there is no Helios multiplier for how many Tasks a release touches**. The tables bound it: 5%, 25% and 100% of evaluated assets affected, where 100% is the worst case and is what M7 uses as its bound. The share for "all US patent rules" depends on the jurisdiction mix, which the owner has not given (open question 2).

"Total writes on apply" is affected open Tasks × writes per Task (1 Base, 2 Stress) plus one run record per affected asset. "Rows read" is affected assets × (1 + history Actions) + affected open Tasks.

| Profile | Scenario | Affected share | Assets affected | Open Tasks affected | Total writes on apply | Rows read (preview and apply) |
|---|---|---|---|---|---|---|
| Small | Base | 5% | 516 | 1,203 | 1,719 | 6,882 |
| Small | Base | 25% | 2,582 | 6,013 | 8,595 | 34,412 |
| Small | Base | 100% | 10,327 | 24,052 | 34,378 | 137,648 |
| Small | Stress | 100% | 10,327 | 48,103 | 106,533 | 275,297 |
| Mid | Base | 5% | 4,750 | 11,062 | 15,812 | 63,312 |
| Mid | Base | 25% | 23,750 | 55,312 | 79,062 | 316,562 |
| Mid | Base | 100% | 95,000 | 221,250 | 316,250 | 1,266,250 |
| Mid | Stress | 5% | 4,750 | 22,125 | 49,000 | 126,625 |
| Mid | Stress | 25% | 23,750 | 110,625 | 245,000 | 633,125 |
| Mid | Stress | 100% | 95,000 | 442,500 | 980,000 | 2,532,500 |
| Large | Base | 5% | 10,326 | 24,049 | 34,375 | 137,636 |
| Large | Base | 25% | 51,630 | 120,245 | 171,875 | 688,180 |
| Large | Base | 100% | 206,522 | 480,978 | 687,500 | 2,752,720 |
| Large | Stress | 5% | 10,326 | 48,098 | 106,522 | 275,272 |
| Large | Stress | 25% | 51,630 | 240,489 | 532,609 | 1,376,360 |
| Large | Stress | 100% | 206,522 | 961,957 | 2,130,436 | 5,505,441 |

---

## 6. Steady state and the 60-million-row check

### 6.1 Steady state per year

Prosecution Actions use the Active asset count; cycle Actions use the In-force counts by type (§3). Tasks created per year are prosecution Actions × tasks per Action plus one Task per cycle.

**Base**

| Steady state, per year | Small | Mid | Large |
|---|---|---|---|
| Cycle Actions (renewals, annuities) | 2,772 | 25,500 | 55,435 |
| Prosecution Actions | 3,669 | 33,750 | 73,370 |
| Inbound Actions per year | 6,441 | 59,250 | 128,804 |
| Actions per working day | 26 | 237 | 515 |
| Tasks created per year | 6,441 | 59,250 | 128,804 |
| Reminder deliveries per year | 25,764 | 237,000 | 515,216 |
| Open Tasks the sweeps scan | 24,052 | 221,250 | 480,978 |

**Stress**

| Steady state, per year | Small | Mid | Large |
|---|---|---|---|
| Cycle Actions (renewals, annuities) | 2,772 | 25,500 | 55,435 |
| Prosecution Actions | 4,892 | 45,000 | 97,826 |
| Inbound Actions per year | 7,664 | 70,500 | 153,261 |
| Actions per working day | 31 | 282 | 613 |
| Tasks created per year | 14,170 | 130,350 | 283,369 |
| Reminder deliveries per year | 70,851 | 651,750 | 1,416,846 |
| Open Tasks the sweeps scan | 48,103 | 442,500 | 961,957 |

Mid is 237 (Base) to 282 (Stress) Actions per working day, inside the design's "200 to 300". Reminder deliveries per working day at Mid: 948 (Base) to 2,607 (Stress); at Large Stress 5,667. Steady-state growth is small against the go-live load: Mid Stress adds about 200,000 rows a year (Actions plus Tasks), so five years add about 1.0 million to 10.8 million.

### 6.2 Escalation check (task 014: more than 60 million `sprk_event` rows)

| Case | Rows per asset at go-live | Rows at 300,000 assets | Assets that reach 60 million |
|---|---|---|---|
| Base | 33 | 9.96 million | about 1.8 million |
| Stress | 78 | 23.4 million | about 770,000 |
| Extreme history: 21 Actions and 100 Tasks per asset (H1 Actions, H2 Task count) plus Stress open and old-docket rows | 129 | 38.7 million | about 465,000 |

**The escalation trigger is not fired** for Small, Mid or Large as defined. It would fire if Large is above roughly 465,000 assets with Helios-style history depth, or above roughly 770,000 at Stress depth. Large is "300,000+, to be confirmed" (design §15.1), so the owner is asked to confirm its upper size (open question 1). Note that 60 million is a per-environment figure; one environment per customer is assumed.

---

## 7. Targets for M1 to M9

"Source" is the NFR or design line the target comes from. Where a target is derived from the profile numbers above, the arithmetic is shown. Each target is a pass or fail line to be fixed before testing (design §15.1 Step 1). Targets marked **owner to confirm** have no NFR behind them.

| # | What is tested | Target | Source and derivation | Test sizes |
|---|---|---|---|---|
| **M1** | Engine compute: evaluations per second; memory of the compiled index | (a) **≥ 1,000 single-asset evaluations per second per core** against the busiest key (573 candidate rules). (b) Preview compute p95 **≤ 10 ms**, which keeps it a small part of the 300 ms preview budget. (c) Memory is recorded for 5,000 rules and for 71,720 expanded instances; proposed ceiling **≤ 200 MB per index** (**owner to confirm**; no NFR names a memory ceiling) | (a): Mid build must evaluate 95,000 assets and Large 206,522; allowing compute 10% of the window (8 h and 48 h) needs only 33 and 12 per second, so 1,000 is about 30× headroom (derived). (b): NFR-02 (preview ≤ 300 ms), design §8.5 ("microseconds to milliseconds per Action"). (c): H13 | Index of 5,000 rules (design M1) and 71,720 expanded instances; candidate sets of 65 (mean) and 573 (max) rules per asset |
| **M2** | Fact reads: assets + Actions per second | **≥ 3,000 rows/s sustained** at the best parallelism between 1 and 16; stretch **≥ 6,000 rows/s**. Record pages and rows per request | NFR-03 (preview Mid ≤ 15 min, Large ≤ 1 h). A full-portfolio preview reads 1,266,250 rows (Mid Base) and 2,532,500 (Mid Stress); inside half of 900 s that is 2,814 and 5,628 rows/s. Large needs 1,529 (Base) and 3,059 (Stress) in half of 3,600 s. So 3,000 covers every Base case and Large Stress; 6,000 covers Mid Stress | Small, Mid and Large read sets (§5.1); parallelism 1, 2, 4, 8, 16 |
| **M3** | Write throughput into `sprk_event` | **≥ 150 rows/s sustained** on the best path of (a) single create, (b) `ExecuteMultiple` / `$batch`, (c) `CreateMultiple` / `UpsertMultiple`; floor **115 rows/s** (the Mid Stress requirement). Report 429 count and Retry-After; no 429 may reach a user-facing call (NFR-04) | NFR-03 (Mid build ≤ 8 h, Large ≤ 48 h). Rows written are 758,750 (Mid Base), 1,643,750 (Mid Stress), 3,573,372 (Large Stress). In half of the window: 53, 114 and 41 rows/s. 150 is the Mid Stress figure plus about 30%. The design §15.1 sensitivity table (20, 100, 300 rows/s) is the comparison | Batch sizes 100 to 1,000; parallelism 1 to 32; row counts 24,052 (Small Base) to 442,500 (Mid Stress open Tasks) |
| **M4** | End-to-end docket build, with a forced kill and resume | Small **≤ 1 h**; Mid **≤ 8 h**; Large **≤ 48 h** (once, or extrapolated from Mid). After a forced kill: **no duplicate rows and at most one chunk re-done**. Records the host-decision inputs (D-DK-19) | Mid and Large: NFR-03, design §15.1 Step 1. Small is proportional to Mid (8 h × 15 ÷ 138 = 52 min, rounded to 1 h; **derived**). Resume: NFR-06 and design §8.4 step 7 (key = asset, release, cutover date) | Small Base and Mid Base and Stress datasets from task 015; Large extrapolated |
| **M5** | Interference while M4 runs | BFF interactive **p95 rises ≤ 10%**; **no 429 on user-facing calls**; the bulk job yields | NFR-04 | The M4 Mid run with a load test on the same application user |
| **M6** | Sweep queries: due date and status over 100,000 to 500,000 events | **Miss and reminder sweeps ≤ 5 min per run** over 220,000+ open Tasks; the reminder-horizon query is indexed on due date and status | NFR-03; design §8.3 | 100,000; 221,250 (Mid Base); 442,500 (Mid Stress); 500,000 (design upper end, also Large Base 480,978); **961,957 (Large Stress) added**, since the design's range stops at 500,000. At 961,957 record the time and extrapolate |
| **M7** | Impact preview of a release | Mid **≤ 15 min**; Large **≤ 1 h**; preview writes no `sprk_event` rows | NFR-03; design §15.1 Step 1, §8.2. The release is "all US patent rules" (design M7); run it at its real affected share and at the 100% bound of §5.2 | Mid Base and Stress; Large when data exists. Reads are in §5.2 |
| **M8** | Table type for the reminder delivery log and the import staging table: elastic or standard | Choose by test, with these lines: the table type must sustain **≥ 150 rows/s** bulk writes (as M3); a build's diff or staging rows (up to **1,106,250 at Mid Stress, 2,404,892 at Large Stress**) must be loadable inside the build budget and removable after promote without hurting M9 latency; the delivery log must expire old rows at least as fast as it grows (**948 to 2,607 rows per working day at Mid, 5,667 at Large Stress**) | Design §8.3 (delivery log, elastic table, time to live), §15.1 M8, §15.1 Step 5 (staging into an elastic table as an option) | Staging table: 442,500 and 1,106,250 rows. Delivery log: 237,000 and 651,750 rows a year |
| **M9** | Interactive latency: Action preview and commit; a 30-member PCT national-entry family; p50 and p95 while M4 runs. Confirms the identity of the events write path | Single Action: preview **≤ 300 ms**, confirm to visible **≤ 1 s**. Family of up to about 30 members: **≤ 5 s**. All at p95 with M4 running | NFR-02; design §8.5; D-DK-21. Rows to write: a single Action creates about 1 Task (H4 median) up to 15 (H4 max), and the design says 3 to 10 rows (§8.5). A 30-member family writes 30 asset records plus 30 × 9.73 = about 292 Tasks (H5 patent mean), about 480 at the p90 (16 per member) and 840 at the maximum (28 per member): **330, 510 and 870 rows**, each fitting one batch of 1,000. In 5 s that is 66, 102 and 174 rows/s of interactive write rate | Fixtures: one Action with 1 and 15 Tasks; families with 10, 16 and 28 Tasks per member |

---

## 8. What tasks 015, 016 and 017 need from this note

- **015 (synthetic portfolio)**: Small asset counts are in §4.1 (15,001; within ±2% of 15,000). Mid is the owner reference firm exactly. Plant the old docket at 1.0 (Base) and 1.5 (Stress) rows per open Task. Open Tasks per Active and In-force asset are the Base and Stress values in §3.
- **016 (M2, M3, M6, M8)**: use the targets in §7 and the test sizes in §7 and §5.
- **017 (M1 and D-DK-19 host decision)**: build the M1 index at 5,000 rules and at 71,720 expanded instances; benchmark candidate sets of 65 and 573 rules; the host decision uses the M3 and M4 targets above.
- **The deliverable `notes/volume-sizing.md`** (design §15.1, FR-40) is written after those tests and replaces the derived multipliers with test results where it has them.

## 9. Open questions for the owner

1. **Large profile size.** "300,000+, to be confirmed": the 60-million-row line is crossed at about 465,000 assets (Helios-depth history) or 770,000 (Stress). Confirm the upper size.
2. **Jurisdiction mix of the reference firm** (US share of patents, trademarks, designs). Without it, M7's "all US patent rules" and the recalculation shares in §5.2 are bounded, not sized.
3. **History depth.** Counts only (no content) of Actions and Tasks per asset from the reference firm or a design partner would replace the Base/Stress pair (10 and 20 against 21 and 49).
4. **Memory ceiling for the compiled index** (M1): 200 MB is a proposal. No NFR states one.
5. **Share of the build window available for writes**: 50% is assumed. If the owner wants more room for the diff and throttling, the M3 floor rises.
6. **Mix for Small and Large**: assumed to be the reference firm's mix.

## 10. Known limits of this model

- Task counts per Action (H4) come from rule counts, not from how often each Action type occurs, so they are a per-key average and not a per-event expectation. The Stress value (49 ÷ 21) comes from one patent fixture (H1).
- H5 is an upper bound: rule conditions (filing type, dates present) were not applied.
- H8 and the 10-year and 5-year terms for trademarks and designs: Helios has no trademark or design renewal columns in its country export (review §5.2); those two terms come from the design's own figures.
- All legal content behind these rules is `[Counsel]` and unreviewed; only counts of rules and outcomes are used here.
- Helios holds no throughput number (H9, H11), so the rows-per-second targets rest on the NFR windows and the arithmetic in §7, not on Helios timings.
