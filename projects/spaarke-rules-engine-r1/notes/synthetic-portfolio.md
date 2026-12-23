# Synthetic IP portfolio with planted old-docket discrepancies (spaarke-rules-engine-r1 task 015)

Destination: `projects/spaarke-rules-engine-r1/notes/synthetic-portfolio.md` in the spaarke repo (move this file there).

## What was built

A sibling generator and CLI command in SPAARKE-DATA-CLI, stacked on the onboarding task 002 generator (`work/source-shaped-generator`, PR spaarke-dev/spaarke-data-cli#1, not yet merged; owner approved building on it). Branch `work/ip-portfolio-plants`, worktree `C:\code_files\SPAARKE-DATA-CLI-wt-ip-plants`. Nothing pushed, no PR.

It produces, for a profile and a scenario:

1. **Asset rows** (`tables/ip_assets.csv`) shaped like the golden `IpRightFacts` (task 011): type, filing type, route, office, lifecycle, stage, closed reason, key dates (filing, priority, publication, grant, registration, designation, expiry, next renewal), entity size, claims count, SYN application and registration numbers. `manifest.json` maps each column to its fact path (`factPath`). Closed assets also carry `closed_date`, which is not a fact.
2. **The true docket** (`tables/expected_tasks.csv`): every open Task the engine should produce, with trigger event, trigger date, due date and responsible attorney.
3. **The old docket** (`tables/old_docket.csv`): the legacy export, derived from the true docket with planted discrepancies.
4. **`plants-manifest.json`**: every plant (id, type, asset id, true Task id, old-docket row ids, field, expected value, planted value, note) plus per-type counts. A plant and its manifest entry are created in the same call (`PlantPlan.record`, the `defects.ts` pattern), and the generator throws if the planned and recorded counts differ.
5. `tables/attorneys.csv` (synthetic, `.example` emails) and `manifest.json` (counts, table columns, sha256 and size of every other file, and a combined `contentHash`).

The old docket and the true docket match on the key `(asset_id, task_code)`, unique per asset by construction.

## Plant types (exactly five)

| Type | What is planted | Where it is detectable |
|---|---|---|
| `missing-task` | a true open Task has no row in the old docket | true Task with no OPEN old row |
| `wrong-date` | the old row's due date is 1 to 60 days off (never equal) | same key, different `due_date` |
| `extra-task` | an OPEN row on an open asset with a `LEGACY_MANUAL_*` code the rule set never produces | OPEN old row, key not in the true docket, asset Active or In force |
| `closed-but-open` | an OPEN row on a Closed asset (the true docket holds nothing for a Closed asset) | OPEN old row, key not in the true docket, asset Closed |
| `wrong-attorney` | the old row names another responsible attorney | same key, different `responsible_attorney_id` |

Each true Task carries at most one plant. Interpretation to confirm: "closed-but-open" is read as an open row for a Closed asset; a row for a Task completed on a still-open asset is not modelled.

## Files

| Path (SPAARKE-DATA-CLI) | Role |
|---|---|
| `profiles/ip-portfolio-small.json`, `profiles/ip-portfolio-mid.json` | The profiles (named by the POML): exact per-type and per-state counts, Base and Stress scenario parameters, plant rates, attorney count. The generator loads these. |
| `src/generators/ip-portfolio/profiles.ts` | Loader and validation (profiles stay JSON, not TS objects, so the rules-engine project can read the same numbers) |
| `src/generators/ip-portfolio/catalog.ts` | Filing types per type and state, open Task codes, history and legacy codes |
| `src/generators/ip-portfolio/portfolio.ts` | Layout (exact quotas via bijection), asset facts, true Tasks |
| `src/generators/ip-portfolio/plants.ts` | The plant plan and manifest entries |
| `src/generators/ip-portfolio/index.ts` | Orchestration, file writing, hashes, the command body |
| `src/cli/index.ts`, `README.md` | The `generate-ip-portfolio` command (a sibling of `generate-source`) |
| `tests/generators/ipPortfolio.test.ts` | 26 tests |

Reused from the onboarding generator without change: `rng.ts` (seeded streams, `makePermutation`), `csvWriter.ts` (streamed CSV, JSON), `AS_OF_DATE` (2026-12-07) and `DEFAULT_SEED` (20261207). No `source-shaped` file was modified, so `generate-source` output for `fixture`, `small`, `mid` and `large` is unchanged and `generate-source` still rejects the new profile names.

## Command

```
npx ts-node src/cli/index.ts generate-ip-portfolio -p ip-portfolio-small --scenario base   -o output/ip
npx ts-node src/cli/index.ts generate-ip-portfolio -p ip-portfolio-small --scenario stress -o output/ip
npx ts-node src/cli/index.ts generate-ip-portfolio -p ip-portfolio-mid   --scenario base   -o output/ip
npx ts-node src/cli/index.ts generate-ip-portfolio -p ip-portfolio-mid   --scenario stress -o output/ip
```
`--seed <n>` (default 20261207). Output: `<out>/<profile>/<scenario>/`. `output/` is gitignored; no generated data is committed.

## Asset counts achieved against the volume model (section 4.1)

Exact at both sizes (0% error; the profile holds the model's cells and the generator deals states by bijection).

| Profile | Type | Total | Active | In force | Closed |
|---|---|---|---|---|---|
| Small | Trademarks | 9,783 | 1,087 | 5,435 | 3,261 |
| Small | Patents | 4,348 | 1,087 | 2,174 | 1,087 |
| Small | Designs | 870 | 272 | 272 | 326 |
| **Small** | **All** | **15,001** | 2,446 | 7,881 | 4,674 |
| Mid | Trademarks | 90,000 | 10,000 | 50,000 | 30,000 |
| Mid | Patents | 40,000 | 10,000 | 20,000 | 10,000 |
| Mid | Designs | 8,000 | 2,500 | 2,500 | 3,000 |
| **Mid** | **All** | **138,000** | 22,500 | 72,500 | 43,000 |

Open Tasks: Active assets get exactly 5 (Base) or 10 (Stress); In-force assets 1.5 or 3.0 on average (1 or 2 in Base, 3 in Stress; cumulative round-half-up); Closed assets 0. Result: Small 24,052 Base / 48,103 Stress, Mid 221,250 Base / 442,500 Stress, equal to the model's section 4.2.

## Plants (Small and Mid, Base and Stress)

Rates are in the profile JSON: missing 0.4%, wrong date 0.5%, extra 0.3% and wrong attorney 0.3% of open Tasks; closed-but-open 0.6% of Closed assets; minimum 10 per type.

| Type | Small Base | Small Stress | Mid Base | Mid Stress |
|---|---|---|---|---|
| missing-task | 96 | 192 | 885 | 1,770 |
| wrong-date | 120 | 241 | 1,106 | 2,213 |
| extra-task | 72 | 144 | 664 | 1,328 |
| closed-but-open | 28 | 28 | 258 | 258 |
| wrong-attorney | 72 | 144 | 664 | 1,328 |
| **Total** | **388** | **749** | **3,577** | **6,897** |

Old-docket rows: Small Base 24,056; Small Stress 72,134; Mid Base 221,287; Mid Stress 663,566. Expected tasks rows are the open Task counts above.

## Run time, size and determinism (this machine, `ts-node`, one process each)

| Run | Generation | Output size | Content hash (sha256 over the sorted per-file hashes) |
|---|---|---|---|
| Small Base | 0.4 s | 7.4 MB | `e6b108d63883ca3a216ba67a8492288e956978019ff07a187d9acda08f7a8aac` |
| Small Stress | 0.7 s | 15 MB | `30f4ba2d12d22daffe998105abda0281af737e2d521e2303bbaa4f1d8445c558` |
| Mid Base | 6.3 s | 68 MB | `9af737e34ef9e19d5cd493151ed72833fb1378ba5c262e4a59d63fef5e0c6131` |
| Mid Stress | 6.6 s | 134 MB | `0cb9e7eee95ba27ebf6d22f494233c2ece55cabc334347c446fb1091a77b8028` |

All with seed 20261207. Wall time including ts-node start is 6 to 16 s. Regenerating Small Base into a second folder gave the same hash and the test suite checks every file byte for byte. Memory is bounded (rows are streamed; only per-asset index arrays are held).

## Verification

- `npx tsc --noEmit -p .`: clean.
- `npx jest` (whole suite): 2 suites, 65 tests passed (26 new in `ipPortfolio.test.ts`, 39 existing onboarding tests unchanged).
- A separate script read the generated CSVs for all four runs and re-derived every discrepancy from the rows; the result equals the manifest, plant for plant (388 / 749 / 3,577 / 6,897).
- Mutation check: stopping the manifest record for wrong-attorney plants made the manifest-versus-rows tests fail (72 and 144 unlisted discrepancies).

## Deviations and decisions to confirm

1. **Sibling command, JSON profiles.** `generate-source` was not extended; `generate-ip-portfolio` is new and the profiles are JSON files under `profiles/` (the POML names these paths), validated on load.
2. **Stress old-docket density.** The model says 1.5 old-docket rows per open Task, with "legacy duplicates, unaccepted and custom rows" as diff classes without a count. To keep the manifest complete (every difference is a plant), the extra 0.5 rows per Task are **completed (CLOSED) legacy rows** with `HIST_*` codes, which a reconciliation must ignore; Base has none. The 1.5 figure is met within 0.1% (72,134 against 72,154 at Small), the gap being the net of the plants. If the reconciliation test should also see duplicate or custom OPEN rows in Stress, that needs a sixth plant class: owner decision.
3. **"Closed-but-open"** is an OPEN old row on a Closed asset (see above).
4. **Task codes and filing types are synthetic.** Filing-type, route and office codes come from the golden facts; open Task codes (`TM_RESPOND_OFFICE_ACTION`, `PAT_ANNUITY_DUE` and so on) are invented stand-ins, not rule ids. Rule golden cases will not match them; the engine's output is compared to the true docket by `(asset_id, task_code)` only after the engine's task codes are mapped. `st27State` for Closed assets is `ENDED` (inferred; the fixtures show only `ACTIVE`).
5. Patents renew yearly, so a patent's next renewal is within 364 days; trademark and design next renewals are within 1,100 days.
6. Small plants are not tuned to the "10" floor: counts are 28 to 120 per type (rates in the profile).
7. Nothing was pushed and no PR opened. The POML step "ask the owner for the push OK" is still open.
