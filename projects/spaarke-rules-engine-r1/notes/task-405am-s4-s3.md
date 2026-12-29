# Task 405am, slices S4 and S3: national parts and filing rules, and a named result where no renewal rule applies

Brief: `tasks/405am-annuity-open-cases.poml`. The other slices have their own notes. No rule, golden file, release, planner number or fingerprint changed. No endpoint, service, registration, package, job, table or column.

## S4: a rule started by a filing leaves national parts out

`NationalPartTriggerTests` reads the start Action of a national part (`XX-PAT-VAL`) from the IP reference data. It checks every rule in `rules`, `drafts/rules` and `drafts/authored/rules`, and in each committed release. The Action (`ASSET.FILING.RECORDED` today) starts:

| Source | Rules it starts | Of |
|---|---|---|
| `rules` | 5 | 48 |
| `drafts/rules` | 239 | 1532 |
| `drafts/authored/rules` | 5 | 44 |
| `2027.Q1-draft`, `2027.Q1-draft2` | 5 each | 46 |
| `2027.Q1-full-draft`, `2027.Q1-full-draft2` | 275 each | 1491 |

None takes a national part, so the closed list is empty. The numbers are written to the test output and are not pinned, because other slices add rules; a source with none fails.

## S3: what each reader says

"No rule applies" is one function, `ExpectedRenewal.NoRuleApplies`: every result of the right is `no_rule` or `rule_not_matched`. The codes, their texts and `Status` are unchanged.

| Right | Last payable day (`EngineLapseDate`) | Timeline | Daily comparison, per slot |
|---|---|---|---|
| No rule covers it (Italian part, Chinese patent) | `no_rule`, as before | before: nothing; now `NoRenewalRule` | before: `nothing_due`; now `no_renewal_rule` (reason `no_rule`) |
| Its country has rules and none matches (German divisional) | `no_rule`, as before | before: nothing; now `NoRenewalRule` | `nothing_due` (reason `rule_not_matched`), as before |
| One slot plans, another does not match (US utility patent) | the day, as before | the periods, no `NoRenewalRule` | the planned slot is compared, the other is `nothing_due`, as before |
| One slot has another reason (ended, abandoned, not started, a missing fact), another does not match | as before | no `NoRenewalRule` | as before |

`no_renewal_rule` has the next step None and is in `RenewalCheckCodes.NextOf`, the only map of the codes.

## Choices

1. **The comparison says `no_renewal_rule` only for a right without a slot.** `ExpectedRenewal.For` gives `no_rule` as the only result of a right, with no slot. The note of 405k also lets the caller ask about a slot the right's rules no longer cover, with that slot and `no_rule`. Another slot may then plan the right, so that answer stays `nothing_due`; otherwise the count per office would hold rights that have a rule.
2. **`rule_not_matched` stays `nothing_due` in the comparison.** The task names `NoRule` alone and keeps every other reason. One slot cannot tell whether another one applies. 405l has all results of a right and can ask `NoRuleApplies` when it counts.
3. **The closed list of filing types is not read by the comparison.** The task states the new code for the expected result `NoRule` without an exception, the list belongs to what a person sees, and the comparison has no facts. So a PCT application gives `no_renewal_rule`; US plant patents and provisional applications give `nothing_due` (`rule_not_matched`), because US rules exist. 405l can leave the listed types out of its count: the list is public.
4. **The timeline asks the right's own facts for the office and the filing type.** With no rule for a country, an unknown filing type would otherwise be "no rule".
5. **An unknown lifecycle says it; a known one other than `PENDING` or `IN_FORCE` does not.** As the task states.
6. **Not said beside a projected renewal period.** The text says that no renewal dates are projected.
7. **The kind is not a plan diagnostic.** No plan, stored plan or executor code knows it, so `PlanDiagnosticKind` and its tables did not change.

## Known limits

- **A reissue of a US plant patent** (`US-PAT-RE` with a plant parent) shows the text, although no fee is owed: the list holds filing types, not parents.
- **A UK divisional whose parent is of a type the rule does not take** shows the text while other UK divisionals have dates. Slice S2a makes this case smaller.

## Filing types that owe no renewal fee

`ExpectedRenewal.FilingTypesWithoutRenewalFee`. Codes from `scripts/seed-data/reference/sprk_ipfilingtype_ref.json`, patents only.

| Code | Reason | Source |
|---|---|---|
| `US-PAT-PLANT` | No maintenance fee for a plant patent | 35 U.S.C. 41(b)(3), read 2026-12-28 |
| `US-PAT-PROV` | Regarded as abandoned 12 months after filing; maintenance fees are for patents | 35 U.S.C. 111(b)(5) and 41(b)(1), read 2026-12-28 |
| `WO-PAT-PCT` | No yearly fee for the international application; a yearly fee is owed for the national or regional right | PCT Regulations, Rule 96 (read 2026-12-28) and its Schedule of Fees (named in the task; the schedule itself was not opened) |

Left out: the US design types (`US-DES-APP`, `US-DES-CON`, `US-DES-DIV`) are designs in the reference data, not patents, so the text is never shown for them. `XX-PAT-PROV` (Australia, India) has no source in the task, so it shows the text.

## For the owner's table

| Item | To confirm |
|---|---|
| The text on the timeline | Title "No renewal rule found". Text "No renewal rule was found for this right (IT, XX-PAT-VAL), so no renewal dates are projected. Please check with the office whether a renewal fee is due." The note speaks of what was found for the reader. It is information: it blocks nothing and creates no Task |
| Who sees it | Every patent right, pending or in force, that no rule of the release in use applies to. The annuity rules of AU, CA, DE, EP, FR, GB, JP and KR are drafts, so patents of those states show it until a release has their rules; every other state except US has no rule at all |
| Who does not | US plant patents, US provisional applications and PCT applications, which owe no renewal fee |

## Condition for a release

A build that can read the new kind `NoRenewalRule` runs in an environment before anything there can produce it. In practice:

- The timeline widget with the new title is deployed before, or together with, the BFF that sends the kind. The BFF sends it as soon as it runs with a release that has no rule for a right; no new rules release is needed. A widget without the title shows "Note" and the same text.
- The same holds for the code `no_renewal_rule`: every reader of the daily check's results knows it before the check has a caller that stores results.

## Tests

`NationalPartTriggerTests`, `ExpectedRenewalTests`, `TimelineProjectionTests`, `TimelineContractTests`, `RenewalComparisonTests`, `DocketTimelineWidget.test.tsx`. `EngineLapseDateTests` is unchanged: its cases hold both ways to `no_rule` and the mixes, and give the same answers.

Results on 2026-12-28 with the IP module branch at 75a35d8d0a: build with `-warnaserror` 0 warnings, 0 errors; ArchTests 5105, Spaarke.Rules.Tests 3629, Spaarke.Rules.Cli.Tests 292, Spaarke.Rules.Migration.Tests 342, BFF tests of Rules and Ip 15276, Spaarke.AI.Widgets jest 1202, all passed. Publish size 46.143 MB before and 46.145 MB after, 185 files each (`Compress-Archive`). One adversarial pass: no runtime defect; its points are fixed here or listed above.
