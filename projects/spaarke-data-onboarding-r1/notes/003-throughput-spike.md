# Task 003 notes: throughput spike harness

- **Status (2026-12-07):** harness, both scripts and the offline self-check are built and verified. **The live steps (5, 6, 7) have not run: each is pending the owner's OK.** The acceptance criteria that need live results (reserved-character matrix, results CSVs, key build time, id-order, Retry-After behaviour, table deleted, owner OK record) stay open until then.
- **Not product code.** The harness is a throwaway under `notes/spikes/throughput-spike/`. It is not in `Spaarke.sln`, `src/` or `tests/`, and nothing there references it (checked with `git grep "throughput-spike"`). It is removed at wrap-up (task 090).

## 1. What is built

| File (`notes/spikes/throughput-spike/`) | Purpose |
|---|---|
| `ThroughputSpike.csproj` | net10.0 console; pins copied from `Spaarke.Dataverse.csproj` (Dataverse.Client 1.2.26, Azure.Identity 1.17.1, CVE pins); repo `Directory.Build.props` applies, so warnings are errors |
| `Program.cs` | Scenario dispatch and header with every argument |
| `SpikeSupport.cs` | Token source (`AzureCliCredential`, ADR-028), `ServiceClient` and `HttpClient` setup (affinity cookie off), CSV writer, row budget, deterministic row generator, name-based (v5) GUIDs, SDK and Web API request builders, the two bulk transports and throttle classification |
| `BulkScenarios.cs` | `env-facts`, `bulk`, `matrix`, `retry-probe`, `id-order`, `delete-all`, the DOP-hint monitor |
| `ReservedCharacterProbe.cs` | `reserved-chars` (11 rows by 3 channels; `--extended` adds 23 characters outside the FR-13 list) |
| `SelfTest.cs` | `selftest`: 22 offline checks of the harness's own logic (no environment, no login) |
| `New-ThroughputSpikeTable.ps1`, `Remove-ThroughputSpikeTable.ps1` | Create (and wait for the key) and delete the temporary table; both idempotent with `-DryRun` |

Design points that matter when reading results:

- **Two transports.** `--transport sdk` (default) uses `CreateMultipleRequest` / `UpsertMultipleRequest` through one shared `ServiceClient` (Microsoft's pattern). `--transport webapi` posts `CreateMultiple` / `UpsertMultiple` actions so the response headers (`x-ms-dop-hint`, `Retry-After`, `x-ms-ratelimit-*`) are visible.
- **Keys.** `--keys alternate`: create leaves the id to Dataverse, upsert addresses by `KeyAttributes` (SDK) or `@odata.id` (Web API), and the parent lookup is bound by alternate key. `--keys guid`: the row id is a name-based GUID of source system + source id, and the parent is bound by id. 100 parent rows (`PARENT-0000..0099`) are seeded once with both the name-based id and the key columns, so both bind styles resolve the same row. Nine in ten rows carry a parent.
- **Retry-After.** The SDK client runs with `MaxRetryCount = 0` so a service-protection fault surfaces. The harness waits the server's `Retry-After` (5 s if the header is missing, and counts that), then retries the same batch, up to 8 times; it never retries without waiting. Ten throttles in one cell stop the run (exit code 3: sustained 429s, escalation trigger 4). **Unverified until the first live run:** whether `MaxRetryCount = 0` really makes the SDK surface the fault. The CSV column `sdk_throttle_log_hits` counts throttle lines the SDK logged, so a retry the SDK did on its own is visible rather than silent. If it shows hits with zero harness throttles, say so in the results.
- **Server ms per row.** Web API at DOP 1: derived from successive `x-ms-ratelimit-time-remaining-xrm-requests` differences. Otherwise at DOP 1: single-request p50 latency divided by rows per request, which includes the network round trip and so overstates server time. At DOP above 1 the column is empty and says to use the DOP 1 row with the same message, size and keys. Every row carries its derivation text.
- **Row budget.** Rows written are counted in `results/row-budget.txt` across runs; the default cap is 50,000 (`--row-cap`). A run that would pass the cap is refused before it sends anything.
- **Dedupe.** Duplicate (source system, source id) rows are removed before batching and counted in `dupes_removed`; `--inject-dupes N` shows it working.
- **Hint.** `--dop hint` reads the SDK's `RecommendedDegreesOfParallelism` (`--hint-source header` reads the `x-ms-dop-hint` header instead). A monitor writes both values to `results/dop-hint-*.csv` at start, every 15 minutes and at the end.

## 2. Verified without a live write

| Check | Result |
|---|---|
| `dotnet build --no-incremental` in the harness folder | 0 warnings, 0 errors |
| `dotnet run -- selftest` | 22 of 22 checks pass: name-based GUID matches the published RFC version 5 vector; payload shape per message and key mode (no key columns on an upsert by key); duplicate removal; Web API error code mapping; SDK and wrapped-exception throttle classification with `Retry-After`; percentiles; percent encoding |
| `New-ThroughputSpikeTable.ps1 -DryRun` against DEV | WOULD lines only (create table, 9 columns, self-lookup, key, publish); read-only GETs |
| `Remove-ThroughputSpikeTable.ps1 -DryRun` against DEV | "table does not exist; nothing to remove" |
| `git grep "throughput-spike" -- Spaarke.sln src tests` | no hits |

The second live run of `New-` reporting "already present" and changing nothing is checked by the owner-approved live run, not yet seen.

## 3. Environment facts read so far (DEV, read-only, no OK needed)

From `results/env-facts-20261208T042449Z.csv`. DEV (`spaarkedev1`) is **not customer-sized: all throughput figures from this task are labelled "DEV, not representative"**.

| Fact | Value |
|---|---|
| Organization version | 9.2.26114.151 |
| Dataverse.Client SDK | 9.2.49.17970 |
| `ServiceClient.RecommendedDegreesOfParallelism` | **5** |
| `x-ms-dop-hint` response header (Web API, 6 samples) | **48** |
| `x-ms-ratelimit-burst-remaining-xrm-requests` on `WhoAmI` | 7,997 (after a handful of calls; suggests a limit of 8,000, not the documented 6,000, which is one reading of one header: not verified) |
| `x-ms-ratelimit-time-remaining-xrm-requests` on a `WhoAmI` GET | **absent**. The header-delta derivation may also be absent on bulk POSTs; the harness then falls back to latency and says so |
| Organization-level audit | on |
| Affinity cookie in this harness | off |
| Client | 32 logical cores, thread pool minimum 100 worker and 100 I/O threads |

**Two numbers for one hint (5 and 48).** The SDK property and the Web API header disagree in DEV, repeatably. The research note and Microsoft's guidance treat them as the same value. Which one a bulk loader should honour is a question for task 004 and 013. Cells with `--dop hint` use the SDK value (5) by default; a pass with `--hint-source header` would use 48. Record both in every run (the monitor does).

## 4. Pending live steps and exact commands

All run from the harness folder `projects/spaarke-data-onboarding-r1/notes/spikes/throughput-spike/`. `$env` = `https://spaarkedev1.crm.dynamics.com`. Each step needs its own OK in chat; an earlier OK does not cover the next one.

| Step | Needs owner OK for | Commands |
|---|---|---|
| 5 | Create the spike table in DEV | `./New-ThroughputSpikeTable.ps1 -EnvironmentUrl $env` (prints `KEY-BUILD-SECONDS` for the empty table); then run it again, which must report everything already present |
| 6 | Load at most 50,000 synthetic rows in DEV | `dotnet run -- id-order --env $env` · `dotnet run -- reserved-chars --env $env --extended` · `dotnet run -- retry-probe --env $env --affinity on [--ramp]` · `dotnet run -- matrix --env $env --transport sdk --run r1` · `dotnet run -- matrix --env $env --transport webapi --dops 1 --key-modes alternate --run w1` · `dotnet run -- bulk --env $env --tag r1-su500d1a --message upsert --size 500 --dop 1 --rows 1000 --keys alternate --observe-changes` (re-run of one upsert cell: how 0 changed rows is observed) |
| 7 | Delete the table | `dotnet run -- delete-all --env $env --method bulkdelete` (M-ON-12 shape; optionally also `--method executemultiple` on a re-created, re-loaded table) then `./Remove-ThroughputSpikeTable.ps1 -EnvironmentUrl $env`; confirm with the Dataverse MCP `describe` or a 404 |

Plan a dry listing first with `matrix ... --plan-only`.

Row budget (cap 50,000):

| Item | Rows |
|---|---|
| Parent seed | 100 |
| `reserved-chars --extended` | 34 |
| `id-order` | 200 |
| SDK matrix: 2 messages x 2 DOPs x 2 key modes x (1,000 + 1,000 + 2,000 for sizes 100, 500, 1,000) | 32,000 |
| Web API DOP-1 derivation pass: 2 messages x (1,000 + 1,000 + 2,000) | 8,000 |
| Idempotent re-run of one upsert cell | 1,000 |
| `retry-probe --ramp` (optional; the burst alone writes nothing) | up to 5,000 |
| **Total** | **about 41,300, up to 46,300 with the ramp** |

An escalation stop applies throughout: if the reserved-character probe exits with code 4 (a character outside the FR-13 list also breaks key access, or a listed one works in every channel), or any run exits with code 3 (sustained 429s), stop and report to the owner.

## 5. Results (to be filled after the live run)

The sections below are written when step 6 and 7 have run. They are placeholders now, not findings.

### 5.1 Reserved-character matrix (11 rows x 3 channels) and the proposed `sprk_sourceid` rule

Pending. Cell values: succeeded / failed / wrong-row, taken from `results/reserved-chars-*.csv` (Web API channels have encoded and raw variants).

### 5.2 CreateMultiple id order

Pending (`results/id-order-*.csv`; SDK and Web API, 100 rows each).

### 5.3 Retry-After behaviour

Pending (`results/retry-probe-*.csv`, and the `retry_after_*` and `sdk_throttle_log_hits` columns of the matrix). If DEV produces no 429, record that plainly.

### 5.4 Throughput and server time per row (DEV, not representative)

Pending (`results/matrix-*.csv`). The DOP hint at start and after 15 minutes is in `results/dop-hint-*.csv`; a run shorter than 15 minutes records start and end only and the notes will say so.

### 5.5 Key build time on the empty table

Pending (`KEY-BUILD-SECONDS` from step 5).

### 5.6 Delete timing (M-ON-12 shape)

Pending (`results/delete-all-*.csv`).

## 6. What task 004 must run on the customer-sized environment

1. Create the table and key there with the same script (keys on an empty table, Active before load).
2. `env-facts`, then `matrix` for the full grid with a larger `--rows` and `--row-cap`, once with `--hint-source sdk` and once with `--hint-source header` for the `hint` DOP, and `--dops 1,2,4,8,hint,hint x 2` as the research note's section 13 lists. Add `--transport webapi` at DOP 1 for the header-delta derivation if that header exists there.
3. A run longer than 15 minutes so the hint is re-read, and a sustained run to see throttling and execution time at volume.
4. `reserved-chars` result carries over from DEV (it is a platform behaviour, not a size effect), but re-run it once there if the platform version differs.

## 7. Owner OK record (acceptance: each live action has a matching OK with its date)

| Live action | Owner OK recorded | Date |
|---|---|---|
| Create `sprk_onboardingspike` in DEV (step 5) | none yet | none |
| Load at most 50,000 synthetic rows in DEV (step 6) | none yet | none |
| Delete the table in DEV (step 7) | none yet | none |

## 8. Deviations and things worth knowing

- **Two scripts' `-DryRun` makes read-only GET calls** against DEV (to see what exists), as `Create-BackgroundJobEntity.ps1` does. No write call is possible in that mode (the helper throws if one is attempted).
- **`env-facts` was run once against DEV before any OK.** It is read-only (`WhoAmI`, version, organization and table-definition reads) and writes one CSV. Its output is in section 3.
- **No default environment** in the harness or the scripts, unlike the reference script: a wrong environment is the expensive mistake, so the URL is a required argument.
- **Extra scenarios beyond the POML's list:** `selftest` (offline checks), `matrix` (runs the reduced matrix in one go), and `--extended` for the probe (needed to evaluate escalation trigger 2, "a character outside the list also breaks key access").
- **Unverified assumptions to confirm in the first live run:** `MaxRetryCount = 0` surfacing throttle faults (section 1); the `bulkdeleteoperation` polling in `delete-all` (id and status values written from memory of the SDK sample); the `x-ms-ratelimit-time-remaining-xrm-requests` unit (seconds, per the Learn page) and whether bulk POST responses carry it. Fix the harness, not the conclusion, if any of these is wrong.
- **Self-lookup delete behaviour.** The relationship uses delete = remove link (a self-referencing relationship cannot cascade). `delete-all` removes children before parents for that reason.
- The probe adds no rows outside the temporary table, and the table is created outside any solution, so nothing in an export carries it.
