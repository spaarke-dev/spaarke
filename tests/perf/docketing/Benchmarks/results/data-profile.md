# M1 data profile (real release 2027.Q1-full-draft2)

Machine: CPU AMD Ryzen 9 9950X 16-Core Processor; logical processors 32; RAM 61.7 GB available to the process; Microsoft Windows 10.0.26300 (X64); .NET 10.0.16; GC workstation, concurrent off; latency mode Batch; build Release

## Rule set (content/docketing/releases/2027.Q1-full-draft2/bundle.json, read with the BFF's ReleaseBundleReader)

| Item | Count |
|---|---|
| Rule versions in the bundle | 1,491 |
| ... DeadlineFamily | 1,419 |
| ... CycleSchedule | 57 |
| ... FieldDerivation | 14 |
| ... Watch | 1 |
| Index entries = sum over action-triggered rules of offices x IP types (the 'expanded instances' of this content) | 6,427 |
| Rules the index does not cover (trigger is not an Action type code) | 0 |
| Distinct trigger codes | 365 |
| Rules scoped to office ANY | 86 |
| Bundle size (bytes) | 3,179,365 |

## Candidate sets (rules whose scope covers an (office, IP type) key; ANY rules counted under every office)

| Measure | Value |
|---|---|
| Keys with at least one rule | 972 |
| Max candidates (busiest key: EP PATENT) | 165 |
| Mean candidates over keys | 28.3 |
| Median / p95 candidates over keys | 32 / 41 |
| Mean-size key used (AT UTILITY_MODEL) | 28 |
| Busiest key: distinct trigger codes | 129 (largest trigger has 9 rules) |
| Volume-model targets | max 573, mean 65 |
| Scaled 573 dataset: candidates of the busiest key / total rules | 573 / 1899 |

Index keys (trigger, office, IP type): 25,670; candidates per index key: max 20, mean 1.07, p95 1.

## What one evaluation does on these inputs (88 variants: 11 golden fact fixtures x 8 base dates; fixture re-keyed to the key's office and IP type)

| Scenario | Evaluate calls | Mean intents / call | Mean diagnostics / call | Calls with intents | Calls with diagnostics |
|---|---|---|---|---|---|
| Busiest key, one Action vs candidate set | 11352 | 0.18 | 0.00 | 1409 | 7 |
| Busiest key, every trigger once | 11352 | 0.18 | 0.00 | 1409 | 7 |
| Mean key, one Action vs candidate set | 2464 | 0.01 | 0.00 | 24 | 0 |
| Mean key, every trigger once | 2464 | 0.01 | 0.00 | 24 | 0 |
| 573-candidate key (scaled), one Action | 11352 | 0.61 | 0.00 | 1409 | 7 |
| 573-candidate key (scaled), every trigger once | 11352 | 0.61 | 0.00 | 1409 | 7 |
