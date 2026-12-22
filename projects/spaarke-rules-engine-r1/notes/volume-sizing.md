# Volume sizing: M1–M8 measurements and the D-DK-19 decision (tasks 015, 016, 017)

> Status: **in progress** (2026-12-22). Model: `volume-model.md` (task 014). Results here are **DEV, not representative, provisional** (see §1).

## 1. Owner decisions and deviations (recorded 2026-12-22)

| Item | Decision | Source |
|---|---|---|
| Data CLI push (onboarding 002 generator, 015 plants) | Push both branches and open PRs; the owner merges them | Owner in chat, 2026-12-22 |
| 015 gate "onboarding 002 merged" | 015 is built stacked on the unmerged 002 branch (`work/source-shaped-generator`, spaarke-dev/spaarke-data-cli#1), with the owner's OK; it merges after #1 | Owner in chat, 2026-12-22 |
| A7 performance environment | **DEV (`spaarkedev1`), provisional.** This overrides the 016/017 POML constraint "never DEV". All figures are labelled "DEV, not representative". D-DK-19 is recorded as **provisional** and re-checked on a customer-sized environment (onboarding D-ON-09) before go-live | Owner in chat, 2026-12-22 |
| Loads into DEV | OK to load synthetic rows and delete them after measuring. uac-r2 notified before the first write | Owner in chat, 2026-12-22 |
| M4 / M7 subject | The docket build (415) and impact preview (414) do not exist yet. M4 and M7 are measured with a **prototype harness**: real paged reads, the pure `Spaarke.Rules` core and real bulk writes, plus a forced kill and resume. The figure is a floor for the shape, not a measurement of product code | Main session (directional steps) |
| Identity | The harness runs as the signed-in admin through the Dataverse SDK, not as the BFF application user, so per-user limits apply to that user. Noted as a known limit | Main session |
| `IBulkRecordWriter` (onboarding 014) | Not on master on 2026-12-22 (it is on the onboarding branch). The harness uses the SDK bulk messages directly (CreateMultiple), with the onboarding 003 retry pattern | Main session |

### 1.1 uac-r2 conditions for the DEV load (2026-12-22, no objection)

uac-r2 accepted raw SDK writes to `sprk_event`, because a copy table would not measure the real indexes or row sizes. Its conditions:
1. Start no write until uac-r2 sends GATE for DEV BFF build 95. Tell uac-r2 before each later run.
2. Nothing on DEV may turn the creates into BFF work: no webhook or service-endpoint step, and no engine/IP job acting on the rows. Exclude the rows or pause the job, telling uac-r2 first. A BFF-setting pause is uac-r2's to do.
3. Leave `sprk_source` unset (never Engine) and the engine stamps unset, unless the measurement needs them. If it does, expect "unverified holder" warnings and refusal counts.
4. Self-contained: no synthetic row may reference a real record, and no real row may reference a synthetic one. Before cleanup, the count of untagged rows with a tagged parent must be 0. Delete children before parents, by tag only, with counts before and after.
5. The M8 tables are a schema change: create them in the default solution only, with throwaway names, never in SpaarkeMaster, then drop them and confirm they are gone.
6. Touch no security: no field security, sharing, teams, roles or secure flags. The admin user owns the rows.
7. After cleanup, report the final counts to uac-r2: tagged rows 0, throwaway tables gone.

Platform check (read-only, 2026-12-22):
- `sprk_event`, `sprk_ipright` and `sprk_ipfamily` carry only Microsoft platform steps: "ObjectModel Implementation" and the hidden `Microsoft.CDS.DataArchival.Plugins.ArchivePlugin`.
- There are no custom plugin steps, no webhook or service-endpoint steps and no active workflows. The one service endpoint is Microsoft's "Managed Data Lake".
- BFF background jobs (code map of every `IScheduledJob` and queue handler; DEV app settings read 2026-12-22):
  - `RecordRepairPassJob` **would act**: `RecordRepair__Pass__GoLive` = 2026-12-07T06:13Z is set on `spaarke-bff-dev`, and the pass repairs `sprk_event` rows created by a non-product principal after go-live. Avoided by setting `overriddencreatedon` = 2026-12-01 on every synthetic row; the pass scans only `createdon` from go-live onwards (`RecordRepairPassJob.cs` remarks, `:563`). No BFF setting changes.
  - `TodoGenerationService` (Rules 1 and 3, daily at 02:00 UTC) reads open events with due dates. `TodoGeneration:EnableEventSourcedGeneration` is not set on DEV (default false), so it only queries and logs "WOULD create"; it writes no to-dos and sends no notifications.
  - `CoreAncestorStampReconciliationJob` reacts only to rows with a source or regarding link; synthetic events leave every `sprk_regarding*` column null.
  - `MissSweepJob` needs `sprk_source = Engine` and `createdby` = the BFF app, so it does not match. Nothing else selects these tables.

## 2. Results

_To be filled: M1 (017), M2, M3, M6, M8 (016), M4, M5, M7 (017)._

## 3. D-DK-19 proposal

_To be filled._
