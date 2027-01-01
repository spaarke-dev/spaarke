# 046: the Don't Monitor route

## Slice 1 (2026-12-31): the schema and the baseline answer

No route, filter, service, Decision Record entry, regarding map or lineage row yet; those are slice 2. Nothing was run against an environment.

### The two lookups on `sprk_decisionrecord`

| | Budget | Budget revision |
|---|---|---|
| Column | `sprk_regardingbudget` | `sprk_regardingbudgetrevision` |
| Schema name | `sprk_RegardingBudget` | `sprk_RegardingBudgetRevision` |
| Target | `sprk_budget` | `sprk_budgetrevision` |
| Relationship | `sprk_decisionrecord_regbudget` | `sprk_decisionrecord_regbudgetrevision` |
| Delete, Archive | RemoveLink | RemoveLink |
| Assign, Merge, Reparent, Share, Unshare, RollupView | NoCascade | NoCascade |
| Column auditing | on | on |
| Field security | none | none |

- **Script:** `Setup-OnboardingBatchSchema.ps1 -IncludeDecisionRecordBudgetLookups`, section G. A run writes only with `-Apply`; the dry run (the default), a second run and `-VerifyOnly` work as in section D.
- **Solution source:** `Entities/sprk_DecisionRecord/Entity.xml`, `Other/Relationships.xml`, `Other/Relationships/sprk_Budget.xml`, `Other/Relationships/sprk_BudgetRevision.xml` (new). Written by hand, as the task says; `IntroducedVersion` is 1.6.0.0, the version of the source. After the live run, compare a fresh export with them.
- `DecisionRecordBudgetLookupsGuardTests` compares script and source, casing included.

### The record type row of `sprk_budgetrevision`

| Column of `sprk_recordtype_ref` | Value |
|---|---|
| `sprk_recordlogicalname` | `sprk_budgetrevision` |
| `sprk_recordtypename`, `sprk_recorddisplayname` | Budget Revision |
| `sprk_recordtypecode` | `BDRV` |
| `sprk_recorddisplaynamefield` | `sprk_name` |
| `sprk_regardingfield` | `sprk_regardingbudgetrevision` |
| `sprk_regardingrecordnumberfield` | empty |

Section G creates it when no row names the table. Two rows, or one with other values, stop the run before any write. Provisioning seeds the same row (`DataverseWebApiRecordTypeSeeder`). The code is unique among the seed's codes and the invoice line's `INVL`, which only its own script creates.

### `SignalBaseline.BaselineRecordAsync`

| The record | Answer | Test |
|---|---|---|
| Not returned by the read | Failed, `record_not_returned`; nothing evaluated or written | `BaselineRecord_ThatTheReadDoesNotReturn_IsFailed_AndWritesNothing` |
| Returned, not flagged | Completed, as before | `BaselineRecord_ThatIsNotFlagged_IsLeftToRaise` |
| Returned, flagged | The pass, as before | `BaselineRecord_ASubject_IsBaselined_KeepsItsFlag_AndASecondRunChangesNothing` |

`SignalEvaluator.JudgeAsync` is the read of `LeftOutAsync` before its filter: it also returns the records that count.

### Proofs

Each rule was broken once, the named test failed, and the file was restored. The script's rules were broken on a copy, against the fake.

| Broken | Failed |
|---|---|
| The not-returned case is passed over | `BaselineRecord_ThatTheReadDoesNotReturn_IsFailed_AndWritesNothing` |
| The seed's code is `BDRX` | `Onboarding046_TheSchemaScriptsBudgetRevisionRow_HasTheValuesOfTheSeed` |
| `Entity.xml`: casing of a schema name | `DecisionRecordBudgetLookupsGuardTests.TheSolutionSourceEqualsTheScript` |
| Script: casing of a schema name | section G, "sends the names, targets and cascade of the list" |
| Script: no cascade passed to the create | section G, the dry run, the first and second live run, the cascade sent |
| Script: a third lookup, on `sprk_signal` | section G, the dry run and the live run |
| Script: the two lookups are not audited | section G, the dry run, the live run, "fails when one of them is not audited" |
| Script: the row is always created | section G, the second run, two rows, other values, an inactive row |
| Script: the cascade check passes over the two | section G, "-VerifyOnly fails on another cascade" |
| Script: writes with no mode switch | mode switches, "with no mode switch is a dry run" and "does not say an existing table was completed" |
| Script: `-Apply` is not refused with `-DryRun` or `-VerifyOnly` | mode switches, "refuses -Apply with -DryRun" and "with -VerifyOnly" |

`DecisionRecordBudgetLookupsGuardTests.GuardFires` changes one value at a time in the real files (in memory): casing, target, relationship name, cascade.

### Open

- **Role grant.** The role source holds `prvAppendTosprk_BudgetRevision`. The live grant is not applied (`projects/spaarke-ontology-platform-r1/notes/security-roles.md` section 21).
