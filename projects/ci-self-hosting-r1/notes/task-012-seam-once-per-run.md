# Task 012: seam namespaces run once per PR run

## Deviations from the POML

- **Two shards, not one.** `Tests.Seam.` was in `api-seam`; `Tests.Integration.Seam.` was in `api-insights-integration`. Both now exclude their part.
- **Tier 1 path filter widened.** `tests/Insights/**` added to `bff_seam`: it was in the router's `dotnet_tests` but not there, so such a diff ran the shards and skipped the seam job. `SEAM_FILTER` and the blocking status are unchanged.
- **`api-seam` not folded.** The duration of what remains is not measured. Measure it on the first PR run; fold only if under 3 minutes (and update the aggregator shard list).

## Discovered tests (`Sprk.Bff.Api.Tests`, filters applied to `dotnet vstest` names; not executed counts)

| Job | Before | After |
|---|---|---|
| Tier 1 seam | 1,926 | 1,926 |
| `api-insights-integration` | 4,923 | 4,856 |
| `api-seam` | 3,320 | 1,461 |

After: the union is all 41,049 unique discovered names and no two jobs overlap.

**Repeated before merge** on the tree combined with master 35ec5014ab: all 42,091 unique discovered names run in exactly one job. On master 2,085 of them (the seam tests) run in two.

## Seeding proofs (each restored, then green)

| Seed | Failing test | Message |
|---|---|---|
| `Api.Office.` also in `api-ai-finance-external` | `EveryTestNamespace_RunsInExactlyOnePrJob` | `Api.Office runs in 2 PR jobs` |
| `api-office` filter matches nothing | `EveryTestNamespace_RunsInExactlyOnePrJob` | `Api.Office runs in 0 PR jobs` |
| `tests/Insights/**` removed from `bff_seam` | `SeamJob_CannotBeSkippedByPathWhenTheShardsRun` | `bff_seam does not cover 'tests/Insights/**'` |

Before the workflow edits, all three live scans failed for the expected reasons.

## Known limit

The guard works at namespace granularity: a shard filter that names a single class is not checked.
