# Wave 3b adversarial review (tasks 005, 107, 108, 109, 111)

> 2026-12-08. One opus adversarial pass over `18eb44cfd9..270e510ddb` (core, migration tool, tests, content). Static trace, no test run. Gate before the review: Rules 1974/1974, Migration 172/172, ArchTests 3106/3106.

## Fix-now (F) — all fixed in scope

| # | Class | Finding | Fix owner |
|---|---|---|---|
| R3b-1 | F2 | An Action-activated remedy fires in every open block with one IntentId (no block id): `OutcomePlan.Validate` throws | core fix A |
| R3b-2 | F2 | Duplicate closingActions / blockClosingActions entries give duplicate close keys: evaluator throws; no RV uniqueness check | core fix A |
| R3b-3 | F1 latent | Cycle versions: no version in force on its own cycle date returns NotHit, dropped silently. SA204/SA201 miss it | core fix A (matcher), B (SA204) |
| R3b-4 | F1 latent | `linkDate` ignores undated links, so a priority deadline is computed from a later claim | core fix A |
| R3b-5 | F1 | Conflicting field writes both stay in the plan; SA231 skips same-rule pairs; test asserts 2 writes | core fix A (plan), B (SA231) |
| R3b-6 | F2 | `Evaluator.Evaluate` (public) skips overlays and derivations that `Reenter` applies; CLI golden suite calls `Evaluate` | core fix A: one public entry point (Q-108-1 working decision) |
| R3b-7 | F4 | Trigger-member `memberDate` to a later-declared member resolves null; bound silently skipped | core fix A |
| R3b-8 | F4 | SA201/SA211 treat list facts as single values: overlap missed | core fix B |
| R3b-9 | F3 | Re-entry test passes by arithmetic coincidence (registration + 20y = expiry + 10y) | core fix A |
| R3b-10 | F3 | Golden cycle runner passes on empty diagnostics when an in-scope rule plans nothing | core fix A |
| R3b-11 | F3 | Golden date corpus never runs through `FormulaEvaluator` (production path) | core fix A |
| R3b-12 | F4 | 2020-10-02 regression `Passed` never compares counts with the review's; explanation check near-circular | task 203 (owns migration tool) |
| — | — | Golden IP fact fixtures still contract 1.2.0 (no `renewal.*`, `parentChain`): renewal pairs report missing facts (from 109 and 400) | core fix B |

## Known limits (K)

- **K1** Re-entry depends on the host recording W5 (renewal state) before re-entry; otherwise period N is re-planned and N+1 never raised. Folded into 403 and 405.
- **K2** A self-referential derivation (`expiry := expiry + P10Y`) is not idempotent across re-evaluation after its write applied. Folded into 403 and 413 (claims never re-apply a changed payload); RV warning added in fix A if cheap.
- **K2** Remedy `param` steps read the value in force on the activating Action's date while the block pins the version. Recorded; revisit with remedy content.
- **K4** Closes reach every open block of a rule (a response to one communication can close a second block's groups). Owner question Q-R3b-1.
- **Fix A status (2026-12-08, 5257945539):** R3b-1..7, 9..11 and K2 fixed. Remedy keys `{blockId}/{memberKey}`; duplicate closes and conflicting field writes fail closed (no write) with RV065 / RV072; cycle version not in force reported; undated link = missing fact; memberDate dependency order (RV066); `Evaluator.Evaluate` is the one entry point and needs `EvaluationContext.Catalog` (CLI golden suite sets it; folded into 401, 403); golden date corpus parity through `FormulaEvaluator` (4 anniversary scenarios listed unmapped with reasons); RV073 warning for self-referential derivations. Rules.Tests 2171/2171, RulesPurity 13/13.
- **R3b-13 fixed (2026-12-08):** one cycle-date dimension per distinct parameter set (`Analysis/CycleDateParameters.cs`, shared with SA204). Two keys with different sets are undecided: SA209 for overlap, SA219 for the slot's gaps. Analysis 296/296. **K5 (known limit):** in such a slot the gap check does not also run on the non-cycle facts, so a real gap there shows only as the SA219 warning.
- **R3b-13 (from fix B, was open, F4):** two different rule keys in one slot that are both governed by `cycleDate` share one cycle-date dimension in the overlap and gap checks (SA201/SA211), so an overlap or gap between them can be missed. Fix: one dimension per distinct set of cycle parameters in `ConditionNormalForm.cs`. Scheduled after fix A lands.
- **Fix B status (2026-12-08):** R3b-8 fixed (list facts enumerated as code sets; new SA209 warning past 11 codes), SA204 for differing cycle parameters (R3b-3 static), SA231 same-version pairs (R3b-5 static), 11 fixtures on 1.3.0. Analysis 269/269, BFF fact tests 106/106, RulesPurity 13/13. Watch item: renewal state is per right, not per series (K1, Q-109-6). `ContractCodeListFacts` is a hard-coded list of the contract's `code[]` paths.
- **K3** `DraftValidation.cs:40` skips a file that the validator passes but `RuleJson.TryParse` fails. Made an error by task 203.
