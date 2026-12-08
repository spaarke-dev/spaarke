# Dataverse throughput expectations for customer onboarding

- **Date**: 2026-12-07 (all Learn pages re-fetched on this date unless a row says otherwise)
- **Task**: 001 (FR-31, NFR-01, D-ON-03, D-ON-11). Extends `notes/research-dataverse-bulk-load-2026-12.md` (the "research note"); does not repeat it.
- **Source tags**: `[Learn Ln]` Microsoft Learn · `[Blog Bn]` Microsoft blog · `[Community Cn]` partner or individual write-up · `[Design §n]` this project's design.md. Keys resolve in "Sources". Retrieval date for every source: 2026-12-07.
- **Certainty words**: "documented" = stated on the cited page; "undocumented" = looked, found no statement; "judgment" = my inference.
- **Reading method**: Learn pages were fetched in full. Blog and community pages were read through a fetch tool that extracts the requested facts, so figures are as extracted, not re-read by eye; where an extraction said a detail was "implied" or "not stated", this note says so.

## Headline

**NFR-01 targets (Mid <= 8 h, Large <= 48 h) stand pending task 004's measurement.** No current Microsoft Learn page makes them impossible on paper, and none says the Power Platform request entitlement is enforced for Dataverse calls (escalation triggers 1 and 2 did not fire). Three points to carry forward:

1. **The documented binding limit is unchanged**: execution time of 1,200 s per 300 s per user per web server, i.e. 4.0 server-seconds per second `[Learn L4]`. Rows/s = 4.0 x W / t, with W (web servers reached) and t (server seconds per row) both undocumented. Break-even per-row cost for the full Mid volume is **41 to 48 ms at W = 1** (section 5).
2. **Published figures are compatible with the targets but none is comparable enough to rely on.** The closest, a production cutover of 2 million rows in 6 hours (about 93 rows/s) used `ExecuteMultiple`, not the bulk messages `[Community C6]`; a custom-table test with the bulk messages reached 300 to 476 rows/s with five identities and 20 threads `[Community C2]`; Microsoft's own "10 million rows in under an hour" has no stated environment or table `[Blog B1, B5]`. None used Spaarke-shaped tables with alternate keys and upsert.
3. **The entitlement question is still open and is a licensing question, not a speed question.** A 2.4 to 2.8 million row onboarding is about 96 to 112 times the 25,000-requests-per-24-hours pool of a Power Apps-only tenant `[Learn L5]`. Microsoft documents it as not enforced for Dataverse calls, with "provisions for occasional overages" `[Learn L6]`, and says to ask the account team for "a custom solution" `[Learn L5]`. Whether a one-off load at this scale counts as "occasional and reasonable" is the question the draft request asks (`notes/drafts/microsoft-entitlement-request.md`).

## Scope: what this note narrows from the research note

| Research note item | Narrowed here? | Where |
|---|---|---|
| Open question 1, written Microsoft position on entitlement | Not answerable from public sources; request drafted | Section 3, draft request |
| Open question 2, web server count / DOP hint | No: undocumented, only measurable | Section 6 (U2) |
| Open question 3, server time per row | No public figure; published cases bound it only loosely | Sections 4, 6 (U1) |
| Open question 5, `CreateMultiple` id order | No: still not stated | Section 6 (U4) |
| 12 arithmetic, volumes | Re-based on design §10.1 totals (2.4 to 2.8 M) | Section 5 |
| 4, "no Learn page recommends a staging table" | **Corrected**: one Learn page does, for elastic tables | Section 7 |
| 3, entitlement enforcement wording | Re-checked; one added nuance | Section 7 |

## 1. Documented limits (Microsoft Learn)

All rows re-fetched 2026-12-07. Where a row repeats a research-note figure, it is unchanged unless section 7 says otherwise.

| Limit | Value | Applies to | Source |
|---|---|---|---|
| Number of requests | 6,000 per 5-minute sliding window | per user, per web server | `[Learn L4]` |
| Execution time | 1,200 s (20 min) per 5-minute sliding window | per user, per web server | `[Learn L4]` |
| Concurrent requests | 52 or higher, evaluated immediately | per user, per web server | `[Learn L4, L3]` |
| Statement on variability | "These limits can change and might vary between different environments" | all | `[Learn L4]` |
| Application users | Same limits as all users; no separate treatment | all | `[Learn L4]` |
| Web servers | "Most environments have more than one." Trial: one. Count depends on several factors, including licences purchased | environment | `[Learn L4]` |
| Recommended parallelism | Integer in `x-ms-dop-hint` / `RecommendedDegreesOfParallelism`; "no fixed number"; "performance worsens" above it | environment | `[Learn L3, L2]` |
| Server affinity | Disable the cookie for parallel bulk work; limits then apply per server reached | client | `[Learn L3]` |
| Bulk message batch, standard table | Start at 100 to 1,000 rows if rows are small and there are no plug-ins; no set maximum; operations get more efficient as batch grows until size or time limits | per request | `[Learn L1]` |
| Bulk message batch, elastic table | 100 per request | per request | `[Learn L1]` |
| Client timeout | `ServiceClient` default 4 minutes; reduce batch before raising | client | `[Learn L1]` |
| Bulk messages and service protection | One request counts once for the request limit; "more likely to hit the execution time limit" | standard and elastic | `[Learn L1]` |
| Entitlement per row | "Each item included in the `Targets` parameter ... accrues to this limit" | Power Platform requests | `[Learn L1, L5]` |
| Non-licensed (application user) pool, Power Apps tenant | 25,000 requests per 24 h, tenant-wide, no per-licence accrual | all application, non-interactive, administrative and SYSTEM identities | `[Learn L5]` |
| Non-licensed pool, Dynamics 365 Enterprise or Professional | 500,000 base + 5,000 per licence, up to 10,000,000 per 24 h | same identities | `[Learn L5]` |
| Larger of several subscriptions | The tenant takes the product line with the larger pool, not the sum | tenant | `[Learn L5]` |
| Entitlement enforcement for Dataverse | "Will be enforced after preview report ... is made generally available"; "provisions for occasional overages on Dataverse, when enforced"; "Users won't be blocked ... for occasional and reasonable overages at this point of time" | tenant | `[Learn L6]` |
| Entitlement enforcement, restated | "Microsoft reserves the right to enforce limits for overages"; if exceeded, "reach out to your reseller or Microsoft Account team to discuss a custom solution" | tenant | `[Learn L5]` |
| Usage reporting | Preview reports cover Power Automate requests only; "API requests from Dataverse ... aren't included at this time" | admin center | `[Learn L5]` |
| Capacity add-on | +50,000 requests per 24 h each; the same page also says add-on packs cannot currently be assigned to users or flows (conflict persists) | tenant | `[Learn L5]` |
| Batching and entitlement | "Batch operations aren't a valid strategy to bypass entitlement limits" | all | `[Learn L4]` |
| Data-migration infrastructure | Run the loader on a VM in the same region as the environment; at least a D4-class VM (eight cores, 28 GB, 500 GB); local staging database on the VM | client | `[Learn L56]` |
| Data-migration batch and thread tuning | By table complexity: OOB tables batch 200 to 300, up to 30 threads; simple tables batch <= 10, up to 50 threads; moderately complex custom tables batch <= 100, up to 30 threads; large or complex tables (over 100 columns or over 20 lookups) batch 10 to 20, 10 to 20 threads. The page does not say which message these figures are for; they disagree with the bulk-message range above (100 to 1,000), so treat them as an `ExecuteMultiple`-era starting point and measure (U9) | per request | `[Learn L56]` |

## 2. Microsoft-supplied reference figures (to be filled from the account team's reply)

None yet. Spec FR-31 and design §10.2 call for these through the account team or FastTrack in the same conversation as D-ON-11. The draft request asks for them. The owner fills this table from Microsoft's written reply and records the date and the person's role (not name) with each row.

| Question asked | Microsoft's figure or position | Date received | Environment type and region the figure applies to | Written source (reference, not the file) |
|---|---|---|---|---|
| Written position on request entitlement for a one-off multi-million-row load by an application user | _pending_ | | | |
| Pool that applies if enforced (tenant licence mix) and capacity to buy | _pending_ | | | |
| Reference throughput, `CreateMultiple` / `UpsertMultiple` on a custom standard table, rows/s | _pending_ | | | |
| Web-server count, or DOP hint, for a production-sized environment of the customer's licence size | _pending_ | | | |
| Recommendation, `CreateMultiple` vs `UpsertMultiple` with alternate keys at this scale | _pending_ | | | |
| Per-row server cost guidance for a table of about 60 columns with 5 lookups | _pending_ | | | |

## 3. Published cases (public, not Spaarke's own)

Comparability scale: **low** = different table kind (core or elastic) or no environment given; **medium** = custom standard table or production migration but a different message; **none yet** = Spaarke-shaped (custom tables, alternate keys, upsert, production-sized environment). No case is rated higher than medium. Rates in the "derived" column are my arithmetic on the cited figures.

| # | Source | Date | Figure as published | Message and table | Environment | Derived rate | Comparability to Spaarke |
|---|---|---|---|---|---|---|---|
| P1 | `[Blog B1]` Microsoft Power Platform dev blog | 2023-12-04 | Customer went from "2 million records created per hour" with `ExecuteMultiple` to "10 million records in less than an hour" with `CreateMultiple`; "up to 5x" | `ExecuteMultiple` then `CreateMultiple`; table kind not stated | Not stated; customer-reported | 556 rows/s, then at least 2,778 rows/s | Low: no environment, table, or batch size |
| P2 | `[Blog B1]` | 2023-12-04 | `CreateMultiple` creates 1,000 records ">23 times faster" than single `Create` | `CreateMultiple`, a SQL (standard) table | Postman test, same table and environment, no special configuration | n/a (ratio) | Low: ratio only |
| P3 | `[Blog B1]`, `[Blog B5]` | 2023-12-04; 2024-10-04 | "Up to 82%" less time end to end for bulk messages on standard tables | `CreateMultiple`, `UpdateMultiple` (B1); also `UpsertMultiple` (B5) | Early preview customers; none stated | n/a | Low |
| P4 | `[Blog B1]`, `[Blog B5]` | 2023-12-04; 2024-10-04 | "Over 25,000 records per second" `UpsertMultiple`; 120 million writes per hour | `UpsertMultiple`, **elastic** tables | None stated | 25,000 rows/s; 33,333 rows/s | Low: elastic tables are not Spaarke's target (research note section 4) |
| P5 | `[Community C2]` practitioner blog (KingswaySoft SSIS) | 2023-09-26 | Custom table, 20,000 rows: batch 10 without bulk messages 3:04; bulk messages batch 100 1:06; batch 500 0:42; batch 1,000 1:04 | Bulk messages ("xMultiple") vs batch of 10; custom table "My Table" | Not stated. 20 threads and five application users implied by the text, not stated for every run | 109, 303, 476, 313 rows/s (20,000 / seconds) | Medium: custom table, bulk messages, multiplexed identities. Environment unknown. Peak at 500 per batch, falling at 1,000, supports tuning rather than maximising batch size |
| P6 | `[Community C2]` | 2023-09-26 | Standard (core) table: batch 100 gave a service protection error, 17:45; batch 50 gave 10:42 with no warning | Bulk messages; core standard table; record count not stated | As above | not derivable | Low: core table with built-in logic |
| P7 | `[Community C1]` KingswaySoft blog | 2023-11-29 | "Nearly 100%" improvement for creates with bulk messages vs `ExecuteMultiple` | Bulk messages; `account`; sizes not stated | Temporary trial instance in a resource-restricted tenant; author calls it preliminary | ratio about 2x | Low: trial (single web server), core table |
| P8 | `[Community C3]` Rob Wood | 2024-12-09 | `contact`: about 2 records/s with batch 1 and no parallelism; about 33 requests/s parallel with batch 1; about 250 records/s with parallel and batch 25; best batch alone 250 (estimated 42 h per million); batches above about 250 were slower | PowerShell module; message not stated; core `contact` | A dev environment; not repeated scientifically (author) | 2; 33; about 250 rows/s | Low: core table, dev environment, tool-dependent |
| P9 | `[Community C4]` Temmy blog (BenchmarkDotNet) | 2024-09-28, updated 2026-06-06 | 10 records: `CreateMultiple` 431 ms vs `ExecuteMultiple` 714 ms | Batch size 10; table `ins_calculate` | Environment not named; client was a 2.8 GHz laptop | 23 rows/s for one request in flight | Low: tiny batch, single request, latency not server cost; useful only as the bulk message being faster |
| P10 | `[Community C5]` bycode.dev | 2026-09-11 | POST: about 165 ops/s with five concurrent `$batch` envelopes vs about 58 ops/s as individual requests at parallelism 20. PATCH: about 132 ops/s with two concurrent `UpdateMultiple` envelopes vs about 51 ops/s individual | `$batch` envelopes and `UpdateMultiple`; a temporary table | Table type and environment type not stated | 165; 132 | Low: tool benchmark, environment unknown. Shows a 2x to 3x gain from batching, not an absolute rate |
| P11 | `[Community C6]` dev.to write-up | "last year" (undated) | A 2 million row legacy-CRM cutover took 6 hours of wall clock on the real run, after three rehearsals | Custom C# tool, `ExecuteMultiple` batching; table mix not stated | Production cutover; rehearsals on a UAT clone | 2,000,000 / 21,600 s = about 93 rows/s end to end | Medium: real production migration at Mid scale, but the older message and an unknown table mix; includes all waits and retries |

What the cases say (judgment):

- The only end-to-end figure at Mid scale (P11) is about 93 rows/s using the slower message, which is above the 66 rows/s the design needs for the 1.9 million row Main batch but below the 83 to 97 rows/s needed if all 2.4 to 2.8 million rows had to load in 8 h (section 5).
- The only bulk-message figures on a custom table (P5) are 300 to 476 rows/s with several identities. That is 3 to 5 times the requirement, but the environment is unknown and the test is small (20,000 rows).
- Microsoft's strongest claim (P1) implies at least 2,778 rows/s. That is not credible as a planning figure for Spaarke without the environment, table and licence size. It is why the request asks Microsoft for reference figures on a stated configuration.
- No source gives upsert-with-alternate-key throughput. The only statement is a cost penalty `[Learn L13]`.

## 4. Per-row server cost and web-server count

No public source states either. The five numbers the design needs to turn limits into a time estimate (t, W, batch size, DOP, upsert penalty) are measured, not looked up. The cases in section 3 bound the answer only weakly (judgment): P5 ran about 20 threads (implied) at 476 rows/s, and 20 busy threads supply at most 20 seconds of server time per second, so t was at most about 42 ms per row on that table (20 / 476). That is an upper bound, not an estimate; the true value could be far lower. P11 at 93 rows/s implies nothing about t, because `ExecuteMultiple` applies operations one by one and client waits are included. Do not use either as a planning value.

## 5. Arithmetic against NFR-01

Restated from design §10.2 and research note section 12. The formula and the 4.0 s/s limit are unchanged `[Learn L4]`. The volume changes: research section 12 used 2.12 M rows (Main batch plus docket build); design §10.1 now gives **2.4 to 2.8 M** Dataverse rows for Mid, plus document records `[Design §10.1]`. Both are shown because the design's pre-load pattern (§5.2) moves the closed 31% and their history out of the window.

| Case | Rows | Window | Required rate | Break-even t at W = 1 | at W = 2 | Source |
|---|---|---|---|---|---|---|
| Mid Main batch, as in design §10.2 | 1,900,000 | 8 h (28,800 s) | 66 rows/s | 61 ms | 121 ms | `[Design §10.2]`; design rounds to about 54 ms because it adds the docket build |
| Mid Main batch plus docket build (research §12) | 2,120,000 | 8 h | 74 rows/s | 54 ms | 108 ms | research note section 12 |
| Mid, full design §10.1 volume, low | 2,400,000 | 8 h | 83 rows/s | 48 ms | 96 ms | `[Design §10.1]` |
| Mid, full design §10.1 volume, high | 2,800,000 | 8 h | 97 rows/s | 41 ms | 82 ms | `[Design §10.1]` |
| Large (5x Mid), low | 12,000,000 | 48 h (172,800 s) | 69 rows/s | 58 ms | 115 ms | `[Design §10.1]` |
| Large (5x Mid), high | 14,000,000 | 48 h | 81 rows/s | 49 ms | 99 ms | `[Design §10.1]` |

Formula: break-even t = 4.0 x W / required rate (all rows through one application user; a second identity multiplies the per-user ceiling but not server capacity `[Learn L4, L2]`). The Main-batch row at 1.9 M gives 61 ms (4.0 / 66); the design text's "about 54 ms" is the 2.12 M case. No contradiction: the two rows are the same method on different row counts.

Entitlement arithmetic: 2,400,000 / 25,000 = 96 days of the Power Apps-only pool; 2,800,000 / 25,000 = 112; Large at 12 to 14 M is 480 to 560 `[Learn L5]`. On a Dynamics 365 Enterprise pool (500,000 + 5,000 per licence) a Mid load is 4.8 to 5.6 times the base pool before licences. These are comparisons to a quota that Microsoft documents as not enforced for Dataverse calls `[Learn L5, L6]`; they only matter if enforcement starts.

**Reading** (judgment): the targets are feasible if t is below about 41 to 61 ms per row at W = 1 (or the equivalent at higher W). They fail if t is above that and the environment has few web servers. The only public data point on a custom table (P5) bounds t at about 42 ms (section 4), so it neither confirms nor excludes the failing region. The first customer test environment must therefore be production-sized (`[Design §10.4]`, D-ON-09); a trial measures a different system `[Learn L4]`.

## 6. Unknown, to be measured by task 004

Each row names the M-ON measure from design §10.4 that records it. "Planning value until measured" is a placeholder for sizing the test, not a result.

| ID | Unknown | Why public sources cannot answer | M-ON measure (design §10.4) | Planning value until measured |
|---|---|---|---|---|
| U1 | Server milliseconds per row for a Spaarke-shaped custom table (upsert, alternate keys, lookups, about 60 columns) | No per-row cost published; cases give end-to-end rates for other tables | **M-ON-4** (derived from M-ON-2 and M-ON-3) | None; assume 20 to 50 ms for test sizing only (research note section 12 table) |
| U2 | Web-server count (and `x-ms-dop-hint`) of a production-sized environment at the customer's licence size | Count is "undocumented and not exposed"; DOP hint is the only signal `[Learn L3, L4]` | **M-ON-1** (DOP hint at start and every 15 min) | W = 1 until the hint is observed |
| U3 | Alternate-key index build time on an empty table and on a loaded table | "Can take a long time" with no duration `[Learn L11]` (research note section 5) | **M-ON-5** | Create keys on empty tables first; confirm `Active` before loading |
| U4 | Whether `CreateMultiple` returns ids in the same order as the targets | The Learn example returns an `Ids` array but never states the order `[Learn L1]`; the parallel-request page warns that ids from parallel single creates are unordered `[Learn L3]`, which is a different case | **M-ON-5** (the loader's key map when binding lookups by GUID). Design §10.4 has no row for id order itself; recommend task 004 adds it as a sub-check of M-ON-5 | Do not rely on order; key every row by alternate key or by a caller-supplied GUID |
| U5 | Upsert cost versus create on the same table, with and without alternate-key lookups inside the bulk message | Only a general upsert penalty is documented `[Learn L13]` | **M-ON-2** (`CreateMultiple` vs `UpsertMultiple`) and **M-ON-5** (lookup by key vs by GUID) | Assume a penalty; measure |
| U6 | Reserved-character values in alternate keys through SDK `KeyAttributes` and `@odata.id` inside `UpsertMultiple` | Restriction documented for retrieve, update and upsert by key `[Learn L11, L12]`; bulk case not stated | **M-ON-5**, plus the Phase 0 reserved-character test (design §17, Phase 0 row) | Use URL-safe source ids only |
| U7 | Best batch size and DOP for Spaarke's tables, given conflicting guidance (100 to 1,000 for bulk messages `[Learn L1]`; 10 to 100 by table complexity `[Learn L56]`; peak at 500 in P5) | Guidance is generic; cases peak at different sizes | **M-ON-2** (batch 100, 250, 500, 1,000 by DOP 1, 2, 4, 8, hint, 2 x hint) | 500 rows and the hint, as in the research note |
| U8 | Throttling behaviour: 429 counts by limit type, `Retry-After` totals | Depends on t and W | **M-ON-3** | none |
| U9 | Deterministic GUIDs versus landing columns: whether caller-supplied GUIDs hurt performance. `[Learn L56]` says "avoid custom GUIDs ... to prevent fragmentation"; `[Learn L14]` says system GUIDs are "optimized for the index"; design D-ON-07 allows deterministic GUIDs only if M-ON-5 shows a gain | Two Learn pages lean against caller-supplied GUIDs; no figure | **M-ON-5** | Default to system-assigned GUIDs plus alternate key (D-ON-07 default) |
| U10 | Audit cost: audit rows and log capacity growth, audit on and off | Cost per row not published `[Learn L37]` | **M-ON-9** | none |
| U11 | Dataverse search lag after a multi-million-row load (incremental or full sync) | Not documented `[Learn L41]` | **M-ON-9** | Do not signal "ready" before measured lag |
| U12 | Rollup and system-job backlog after the load | Duration after millions of rows not documented `[Learn L43]` | **M-ON-9** | none |
| U13 | Interference with interactive users while loading | Per-user limits make a dedicated identity safe in principle; effect on shared servers not published | **M-ON-8** | none |
| U14 | Operations actually counted against the request pool during a load | Reporting excludes Dataverse calls `[Learn L5]`, so only the loader's own count is available | **M-ON-11** | Loader counts every row sent |
| U15 | Rollback time (permanent delete of a Mid batch) | Not published | **M-ON-12** | none |
| U16 | Whether Microsoft will treat a one-off onboarding load as "occasional and reasonable" | Policy, not a figure | Not measurable: answered by the account team (section 2). **M-ON-11** supplies the volume to show them | none |

Out of scope for the Dataverse measures: SharePoint Embedded migration-API throughput (research note section 9; no files move in R1).

## 7. Changes since the research note

Every item was re-fetched on 2026-12-07. Findings that change a statement in the research note, or the design, are marked **(correction)**.

1. **(correction) Elastic staging is recommended on one Learn page, for staging data for validation.** Research note section 4 says "I found no Microsoft Learn page that recommends loading raw rows into a Dataverse staging table". The Learn page "Suggested workflow for a complex data migration" lists "Staging data for validation: a temporary holding zone before syncing data to relational tables" among recommended uses of elastic tables, and also recommends staging in a separate database such as SQL Server for the extract and transform `[Learn L56]`. The research note's conclusion (promotion still pays standard-table limits, so Dataverse staging does not shorten the slow step) is unaffected; the "no page recommends it" sentence is not. Design §9.2 (Blob in-job and SQL repository) already stages outside Dataverse, consistent with the page's primary recommendation.
2. **(new) Deterministic GUIDs.** `[Learn L56]` says "Avoid custom GUIDs: let Dataverse generate GUIDs to prevent fragmentation and performance issues". This bears on design D-ON-07 ("deterministic GUIDs may be used as well if M-ON-5 shows a gain") and on the design §7.1 comparison in M-ON-5. It does not contradict the design (the default is landing columns plus an alternate key) but strengthens the default and means the deterministic-GUID branch needs a measured gain, not a neutral result. Tell the task-004 author.
3. **(new) Batch and thread guidance by table complexity** `[Learn L56]` (section 1). It disagrees with the 100 to 1,000 bulk-message range `[Learn L1]` and does not name its message, so the note records it as unresolved (U7) rather than choosing.
4. **(new) Infrastructure guidance**: run the loader in the same region as the environment, on at least a D4-class VM `[Learn L56]`. Matters for task 017's job host sizing (the research note section 2 says only "enough cores").
5. **(nuance) Entitlement wording.** `[Learn L6]` adds "will have provisions for occasional overages on Dataverse, when enforced" and "Users won't be blocked ... for occasional and reasonable overages at this point of time". The research note quoted only the enforcement sentence. The enforcement status is unchanged: not enforced for Dataverse calls, no GA date for the report `[Learn L5, L6]`. The nuance makes the request question sharper: is a one-off multi-million-row load "occasional and reasonable"?
6. **(unchanged)** Service protection numbers (6,000; 1,200 s; 52) and the application-user statement `[Learn L4]`; the 25,000 and 500,000 + 5,000 pools `[Learn L5]`; the add-on conflict `[Learn L5]`; the batch and parallelism guidance `[Learn L1, L2, L3]`.
7. **(unchanged, still missing)** No Learn page or Microsoft blog gives per-row cost, a web-server count, a published reference throughput on a stated configuration, or an id order guarantee. No FastTrack-specific public material was found for Dataverse bulk-load throughput.
8. **Design arithmetic.** No contradiction with design §10.2. Two clarifications for the design owner (judgment): (a) the "about 54 ms" figure uses 2.12 M rows (research note section 12), while §10.1 now totals 2.4 to 2.8 M, which lowers the break-even to 41 to 48 ms at W = 1 if the pre-load pattern is not used (section 5); (b) design §11 says a 2.4 M load is "about 100 times" the pool, which matches 96 to 112 times here.

## 8. Check of `knowledge/`

- Grep of `knowledge/` in this worktree for "CreateMultiple", "service protection", "dop-hint" and "UpsertMultiple" returned **no matches**. There is no Dataverse bulk-load material to be stale: a gap, as the research note found.
- `knowledge/README.md` lists `dataverse-mcp/` and `dataverse-sync/` only; neither covers bulk load. Not edited (read only, per the task).
- Recommendation for the operator: after task 004, a `knowledge/dataverse-bulk-load/` folder is warranted. Not created here.

## 9. Sources

All retrieved 2026-12-07.

### Microsoft Learn `[Learn]`

| Key | URL | Used for |
|---|---|---|
| L1 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/bulk-operations | Bulk messages, batch size, error behaviour, per-row entitlement |
| L2 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/optimize-performance-create-update | DOP, affinity, client bottlenecks |
| L3 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/send-parallel-requests | DOP hint, affinity, connection settings |
| L4 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/api-limits | Service protection limits, web servers, application users |
| L5 | https://learn.microsoft.com/en-us/power-platform/admin/api-request-limits-allocations | Request pools, enforcement, add-on |
| L6 | https://learn.microsoft.com/en-us/power-apps/maker/data-platform/api-limits-overview | Entitlement vs service protection; enforcement status |
| L11 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/define-alternate-keys-entity | Alternate keys (from research note, not re-fetched) |
| L12 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/use-alternate-key-reference-record | Reserved characters (from research note, not re-fetched) |
| L13 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/use-upsert-insert-update-record | Upsert penalty (from research note, not re-fetched) |
| L14 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/webapi/update-delete-table-rows | System GUIDs "optimized for the index" (from research note, not re-fetched) |
| L37 | https://learn.microsoft.com/en-us/power-platform/admin/manage-dataverse-auditing | Audit (from research note) |
| L41 | https://learn.microsoft.com/en-us/power-platform/admin/configure-relevance-search-organization | Search sync (from research note) |
| L43 | https://learn.microsoft.com/en-us/power-apps/maker/data-platform/define-rollup-fields | Rollups (from research note) |
| L56 | https://learn.microsoft.com/en-us/power-platform/architecture/key-concepts/data-migration/workflow-complex-data-migration | Staging, GUID, batch and thread, VM guidance (new in this note) |

### Microsoft blogs `[Blog]`

| Key | URL | Date |
|---|---|---|
| B1 | https://devblogs.microsoft.com/powerplatform/build-your-next-application-on-dataverse-now-with-hyperscale-support-for-any-enterprise-data | 2023-12-04 |
| B5 | https://www.microsoft.com/en-us/power-platform/blog/2024/10/04/hyperscale-your-enterprise-business-applications-with-microsoft-dataverse/ | 2024-10-04 |

### Community `[Community]`

| Key | URL | Date |
|---|---|---|
| C1 | https://www.kingswaysoft.com/blog/2023/11/29/Use-Homogeneous-Batch-Operation-Messages-for-Greater-DataverseCRM-Writing-Performance | 2023-11-29 |
| C2 | https://nishantrana.me/2023/09/26/using-xmultiple-along-with-user-multiplexing-for-improved-performance-kingswaysoft-ssis-integration-toolkit-dataverse-dynamics-365/ | 2023-09-26 |
| C3 | https://rnwood.co.uk/posts/getting-data-into-dataverse-fast/ | 2024-12-09 |
| C4 | https://temmy-blog.azurewebsites.net/posts/dataverse-executemultiplerequest-vs-createmultiplerequest-benchmark | 2024-09-28, updated 2026-06-06 |
| C5 | https://www.bycode.dev/psdataverse-2-rebuilding-a-fast-dataverse-tool-for-the-work-that-actually-matters/ | 2026-09-11 |
| C6 | https://dev.to/sapotacorp/dataverse-data-import-excel-to-dataflow-migration-path-4nf | undated ("last year") |

### Project documents

- `notes/research-dataverse-bulk-load-2026-12.md` (section numbers cited as "research note section n")
- `design.md` §10.1, §10.2, §10.4, §11 `[Design]`; `spec.md` FR-31, NFR-01, D-ON-03, D-ON-11
