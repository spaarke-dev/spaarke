# Task 405ak: the first application's filing date, and rights without a start Action

Branch `work/spaarke-rules-engine-r1-405ak`. Brief: `tasks/405ak-renewal-first-filing-date.poml`. No endpoint, registration, package or column, and no change to the fact contract. The European rules that use the new facts come later, after the research.

## What was built

| Part | Where |
|---|---|
| `asset.parentChain.firstApplication.filingTypeCode` and `.filingDate`, derived by the reader from the last entry of `parentChain` | `IpFactDocument` |
| RV044: a rule that reads that date needs an `in` test on that filing type | `RuleChecker.Match`, `DiagnosticCodes` |
| Planner number 5: the parent's filing date, the national phase entry date and the two new facts count | `RenewalInputsFingerprint` |
| Stand-ins for a recorded filing, national phase entry and grant (beside registration and the US grant) | `ExpectedRenewal` |
| `GB-PAT-ANNUITY-PARENT-DATE` split in `-PCT` (entry, PCT parent) and `-DIVISIONAL` (divisional, national parent) | `content/docketing/drafts/authored` |

## Decisions

1. **The last entry must also be the earliest date** of the chain and the parent. If it is not, the order or a date is wrong and both facts are null. Alternative: take the last entry as it stands; rejected, because the date could then come out too late.
2. **The chain ends with the topmost application that is recorded.** The reader cannot see that a PCT application is missing above it. The filing type is the only sign, so the test on it is enforced (RV044) and not left to the author. A `notIn` test does not do.
3. **The new inputs have a line only when they are not null.** The fingerprint of a right without them stays what it was and `TextFormat` stays 2. Compared with a plan of planner 4 they have no line; such a plan is told apart by its number. A document that leaves one out still gives no fingerprint.
4. **The entry date counts** although no period is counted from it: the Action that starts the series records it, and a series started by a date that does not count has no fingerprint.
5. **A pending right has been filed** (or has entered the national phase). An empty filing or entry date is then a missing fact, not "not started". For grant and registration nothing changed.
6. **A slot that several milestones start gives one answer.** That a milestone's rule does not match is the last of the reasons.
7. **Two GB rules, not one with a condition**: the tests of a rule are all required together, so "entry with a PCT parent, or divisional with a national parent" cannot be said in one.

## Open: the JP and KR drafts

`EveryFactACycleRuleOfAnyReleaseReads_IsAnInput` still names the four JP and KR drafts, which stop at `asset.dates.expiry`. That fact cannot count: a field derivation writes it, and the same test forbids counting such a field. For a patent it is also not the end of the term. Proposal: let `until` take a period after an asset date (first filing date plus 20 years), and split the JP and KR rules by route, as a task of its own.

## When the PCT application is not recorded

The rule does not match, so the engine plans nothing and says why (`rule_not_matched`). Showing such rights to a person is the work of the daily check.
