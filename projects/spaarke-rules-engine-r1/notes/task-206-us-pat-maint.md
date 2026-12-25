# Task 206 — US patent maintenance fees, term and entity size

> Draft - not counsel-verified. Authored new: the legacy rule set has no maintenance-fee rule. No Helios or legacy content was copied.

## Delivered

| File | What |
|---|---|
| `content/docketing/catalog/US-PAT-MAINT.json` | Action types `US.PAT.GRANTED` (milestone, **recordsFact `asset.dates.grant`**), `US.PAT.MAINT.FEE.PAID`, `US.PAT.MAINT.FEE.LAPSE_INSTRUCTED`; Task types `PAT.MAINT.FEE`, `PAT.MAINT.FEE.DISCOUNTED` (Completed → PAID, Abandoned → LAPSE_INSTRUCTED, NotApplicable); stage mirror ALLOWED, GRANT_FEE_DUE, GRANTED, IN_GRACE_PERIOD, UNDER_OPPOSITION_OR_REVIEW |
| `content/docketing/parameters/US-PAT-MAINT.json` | 12 fee amounts (3 fees + surcharge × undiscounted/small/micro), fee schedule from 2025-01-19. Reference only: no rule reads them, no fee is computed |
| `content/docketing/rules/US/PAT-MAINT/US-PAT-MAINT-FEE{,-NEXT,-DISCOUNTED,-DISCOUNTED-NEXT}.json` | CycleSchedule, slot `US-PAT-MAINT-FEE`, base `asset.dates.grant`; utility/CON/CIP/DIV/NS/BYP |
| `content/docketing/rules/US/PAT-MAINT/US-PAT-MAINT-FEE-REISSUE{,-NEXT,-DISCOUNTED,-DISCOUNTED-NEXT}.json` | Same cycle for `US-PAT-RE`, slot `US-PAT-MAINT-FEE-REISSUE`, base `asset.parent.dates.grant` (1.362(h)), `inheritPaidTermsFromParent`, parent plant excluded |
| `content/docketing/golden/US/PAT-MAINT/*.json` (8 files, 49 cases) | rule-golden-v1 plus the proposed `expect.renewals`; expected dates computed from 37 CFR 1.362 by an independent script, not from the engine |

## Readings and decisions

- Periods count from the grant (1.362(d)): window opens at 3/7/11 years (not rolled, Q-109-2), due at 3.5/7.5/11.5 years, grace with surcharge ends at 4/8/12 years (1.362(e)). The due date and the grace end roll past Saturday, Sunday and USPTO closed days (1.362(f), 35 U.S.C. 21(b)).
- Coordinator clarification (filing-date contract): it does not change the anchor. The fee periods count from the grant of the right itself. The earliest non-provisional filing date governs only the 20-year term. Continuation, divisional and CIP golden cases prove that the parent filing date is ignored. A reissue is the one case where a parent date governs (the original grant), and it has its own rules.
- `grace.asTier: false`: one Task whose finalDue is the rolled grace end. A separate grace Task would be orphaned, because no closure closes it.
- Entity size: separate rules in one slot with exclusive tests. A null entity size goes to the undiscounted variant (the safe default). The discounted Task label tells the user to confirm entitlement (1.27(g), 1.29(i)).
- Stages: the series starts at ALLOWED, GRANT_FEE_DUE, GRANTED, IN_GRACE_PERIOD or UNDER_OPPOSITION_OR_REVIEW. The grant milestone is itself the evidence of grant, so a stage that lags behind it must not drop the fee silently. The series stops at CLOSED.
- `effective.from` 1980-12-12 (1.362(a)). Every covered cycle date is later; pre-1980 filings are not tested.
- **The grant date is recorded by the milestone Action `US.PAT.GRANTED`** (catalog `recordsFact: asset.dates.grant`). The wave 4b Timeline fix (projection sets the recordsFact date as Estimated) therefore covers the non-reissue rules. The reissue base `asset.parent.dates.grant` is recorded by no Action. It is the original patent's grant, so it is known before the reissue grants.

## CLI results (2026-12-08)

- `validate`: exit 0, 0 errors, 0 warnings.
- `analyze --with-validator --stage publish --ip-filing-types <IP sprk_ipfilingtype_ref.json>`: no PAT-MAINT error. Accepted warnings: SA131 × 4 on the reissue rules (`asset.parent.dates.grant` has no milestone; it is the original patent's grant, fixed before the reissue exists, so a later change is a data correction rather than an event). The run exits 1 only because of other agents' in-progress US/TM rules: SA149 (route codes from `asset.filingType.routeCode`) and SA141 (REGISTERED, UNDER_CANCELLATION not mirrored).
- `golden` (live CLI): exit 1. All PAT-MAINT failures are "unexpected intents of kind RaiseRenewal" (**D-206-2**).
- `golden` with the patched suite (scratch copy, core source identical to the live core): every PAT-MAINT case passes. The only failures are 14 US/TM rules with no golden file yet (another agent).
- `dotnet test tests/unit/Spaarke.Rules.Tests`: 2479/2479 passed.
- `tests/unit/Spaarke.Rules.Cli.Tests`: 133/134. The failure is `analyze: the committed seed exits 0`, caused by the in-progress US/TM SA141 errors. It passed 134/134 before those files appeared.
- Mutation checks on a scratch content copy: grace, window, roll, offsets, matchesNull, entity values, task type, filing-type list, stage list, base fact and firstPeriod were all caught. Count 3→4 is an equivalent mutant, because the instalment table bounds the series.

## Defects found (not fixed here: core/CLI owned by others)

- **D-206-1 (F1, core):** for a grant on the 29th–31st, the grace end and window opening are counted from the clamped due date, not from the grant.
  - Code: `src/server/shared/Spaarke.Rules/Evaluation/Cycles/CyclePlanner.cs:271` (`GraceAfter(selected.Due, …)`), `:280` (`Minus(selected.Due, …)`), and `Current()` at `:322`.
  - Example: grant 2019-12-31, period 2 → engine grace 2027-12-30. Legal: 2027-12-31, a closed day, which rolls to 2028-01-03.
  - Fix: count the grace end and window from the base in one step (sibling of Q-109-1).
  - The golden cases avoid month-end grants until this is fixed.
- **D-206-2 (F4, CLI):** `src/server/tools/Spaarke.Rules.Cli/Golden/RuleGoldenSuite.cs:238` treats every RaiseRenewal as unexpected, so no CycleSchedule rule can pass rule-golden-v1.
  - Patch (adds `expect.renewals`; windowOpen from trace fact `cycle.windowOpen`): `C:\Users\RALPHS~1\AppData\Local\Temp\claude\s\606224639865\scratchpad\task206-RuleGoldenSuite-renewals.patch`.
  - It also needs a CLI test with must-fire and must-not-fire controls.
- **D-206-3 (question, core):** `CycleScheduleEvaluator.BasisDateKind` maps only the right's own dates. A reissue's RaiseRenewal therefore carries no basisDateKind, where GRANT (of the original) is arguably right. W3 contract question for 405.

## Owner and counsel questions

1. 11.5-year fee when the term ends earlier (terminal disclaimer, or an earliest filing date more than 20 years back): count 3 vs `until: assetDate asset.dates.expiry`. The writer of `dates.expiry` is IP OQ-3.
2. Patent term (20 years from the earliest non-provisional US filing, PTA, PTE, terminal disclaimer): **not authored**. The IP contract has no PTA, PTE or disclaimer facts. Escalation trigger.
3. Grace modelling: one Task with finalDue = grace end (chosen) vs a grace tier (Q-109-7).
4. LAPSE_INSTRUCTED: a restoration watch (37 CFR 1.378 petition) is in the backlog, not authored.
5. Fee amounts change with future fee rules; parameters are reference only.
6. Reissue: confirm that the original patent's paid periods count (`asset.parent.lastPaidPeriod`) and that the reissue's own renewal state continues the count.

## Hand-offs

- 205/208 and the main session: new codes `US.PAT.GRANTED`, `US.PAT.MAINT.FEE.PAID`, `US.PAT.MAINT.FEE.LAPSE_INSTRUCTED`, `PAT.MAINT.FEE`, `PAT.MAINT.FEE.DISCOUNTED`. Avoid duplicates. Designs (208) owe no maintenance fee.
- 207: same re-entry pattern (GRANTED/REGISTERED milestone + PAID-trigger NEXT rule) for TM renewals. Its stage codes need the catalog stage mirror (SA141).
- 405: RaiseRenewal mapping, including D-206-3.
- 114/420: O-114-3 (windowOpen on the intent, not only in the trace).
- 212: include `golden/US/PAT-MAINT` once D-206-2 lands.
- 418: none.

## Review

The adversarial-reviewer launch was refused (concurrent subagent limit), so this got a self-review only. The main session should include PAT-MAINT in its wave review.

Rework line: none yet.
