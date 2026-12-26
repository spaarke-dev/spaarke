# R-07 standing renewal instruction — adopted 2026-12-08

> Status: **adopted by the owner 2026-12-08** (design v0.4.3 §9.2, §9.4; spec FR-21, FR-22; tasks 012, 060; fact contract 1.2.0). Helios records review R-07 (rules engine `notes/review-helios-records-for-ip-module-2026-12.md`) plus the docketing review reconciliation from rules-engine-r1 (2026-12-08, its `notes/review-helios-docketing-2026-12.md`). Affects task 060 (`sprk_iprenewal`, Phase 3) and task 012 (family and right columns). Does not affect wave 2.

## The problem

The engine keeps only the **next** renewal period as a row; later periods are projected on read (design §9.3, rules engine §8.8). Helios generated the whole schedule up front, so an instruction could sit on a future term. Three Helios behaviours need a home here:

1. "Do Not Pay" acting on future terms.
2. "Paid by another channel" before a service start date (a provider takes over from term N).
3. EP and WO children inheriting paid terms from the parent.

## Proposed fields

On `sprk_ipfamily` (default) and `sprk_ipright` (override):

| Field | Type | Meaning |
|---|---|---|
| Standing renewal instruction | choice: Pay automatically / Ask each time / Do not renew / Paid by another channel | What happens when a period becomes the next row |
| Instruction applies from period | whole number, optional | The first period (annuity year or term number) the instruction governs; earlier periods use the next level up. Covers "Do not pay from year 8" |
| Service start date | date, optional | Periods due before this date are "Paid by another channel"; from it, the instruction applies. Covers a provider taking over |
| Instruction set by / on | user, date | Audit |

**Resolution order** when a period becomes the next row: the right's own instruction → its procedural parent's (EP → validation, WO → national phase) → the family default → Ask each time.

No per-term exception table. A one-off exception for a single future term is made when that term becomes the next row (it is then a decision on a real record). The projected forecast shows the instruction that would apply to each projected period, so the user sees it in advance.

**Inherited paid terms** (pre-grant EP years, PCT): a computation, so it stays in the engine's `CycleSchedule` rules. This module exposes the parent's renewal history (last period paid and its date) in the fact read; it stores nothing else.

On `sprk_iprenewal` (the rest of R-07): outcome list widened to paid / paid by another channel / not payable / abandoned / cancelled / on hold; periods covered; original due date; manually pinned; agent confirmation (value, by, date); "due with the grant fee" with no calendar date. "Pay automatically" records the decision with actor = standing instruction and creates no instruction task (FR-22).

## Unchanged

- The maximum-term date (PTA, PTE, terminal disclaimer) is already a fact (U-15); the engine recomputes the series tail from it.
- Forecast views list projected periods (R-17's UI point, FR-24).
- `hip_country` patent annuity rules and the 512 legacy renewal rules are engine seed content, not ours.

## Cost

About 8 columns on family and right, 8 on renewal; no new table (CLAUDE.md §11: each has a named Helios behaviour that fails without it).
