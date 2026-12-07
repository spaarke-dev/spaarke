# Research: loading Dataverse at volume for customer onboarding (December 2026)

- **Date**: 2026-12-07
- **Author**: researcher agent
- **Scope**: Microsoft guidance for a one-off, high-volume load into Dataverse (standard tables), plus document upload to SharePoint Embedded, for Spaarke customer onboarding. Spaarke has no Dataverse plug-ins and no Power Automate flows (ADR-002).
- **Source tags**: `[Learn]` Microsoft Learn page fetched or searched on 2026-12-07 unless a different date is given · `[Release plan]` Microsoft release plan · `[Blog]` Microsoft blog or event page · `[Community]` vendor or individual blog.
- **Citation form**: each claim carries a key such as `[Learn L4]`. The key resolves to a URL in "Sources" at the end.
- **Words used for certainty**: "documented" = stated on the cited page. "Undocumented" = I looked and found no Microsoft statement. "Judgment" = my inference, not a Microsoft statement.

## Headline

1. The Microsoft-recommended path is: `CreateMultiple` / `UpsertMultiple` on standard tables, 100 to 1,000 rows per request, sent in parallel at the degree of parallelism the server reports in `x-ms-dop-hint`, with the affinity cookie off and `Retry-After` honoured `[Learn L1, L2, L3, L4]`.
2. The binding service protection limit for bulk messages is execution time: 20 minutes of server time per 5 minutes, per user, per web server `[Learn L1, L4]`. That is an average of 4 seconds of server work per second, per user, per web server.
3. On paper the mid-sized load (about 2.1 million rows including the docket build) fits in 8 hours if the server spends about 54 ms or less per row on one web server. Microsoft publishes no per-row cost and no web server count, so a measured test decides it (section 12).
4. Two things are missing from the current project design and matter more than throughput:
   - **Power Platform request entitlement.** Each row in a bulk request counts as one request. Application users share one tenant pool, which is 25,000 requests per 24 hours for a tenant with only Power Apps licences `[Learn L1, L5]`. A 2.1 million row load is about 84 times that pool. Microsoft documents this as not yet technically enforced for Dataverse calls but "reserves the right to enforce" `[Learn L5, L6]`.
   - **Documents.** SharePoint Embedded now has a migration API on Microsoft Graph v1.0 for large content sets `[Learn L32, L33]`. Graph upload is capped at 3,000 resource units per minute per container and 12,000 per app per tenant `[Learn L27]`.
5. I found no Ignite 2026 announcement about Dataverse bulk loading, migration, elastic tables or throughput (section 11).

## Check of the `knowledge/` folder

- Grep of `C:\code_files\spaarke\knowledge` (and the worktree copy) for "CreateMultiple", "service protection" and "elastic" returned **no matches**. There is nothing on bulk loading to be stale: it is a gap.
- `knowledge/dataverse-sync/README.md` (researched 2026-05-19) covers the opposite direction (Dataverse to Azure AI Search). Not relevant here and not contradicted by this research.
- `knowledge/sharepoint-embedded/` (captured 2026-05-14, about seven months old against a monthly refresh cadence) is **stale by omission**:
  - No throttling numbers. The current page is `plan/limits-calling-patterns` `[Learn L27]`.
  - `NOTES.md` line 406 still carries a TODO for the upload-session pattern.
  - No mention of the SharePoint Embedded migration API `[Learn L32]`.
- Prior researcher memory used: 2026-09-24 (landing data into Dataverse: Fabric, ADF, dataflows), 2026-10-13 (licensing and request limits), 2026-10-15 (duplicate detection defaults), 2026-10-16 (audit defaults). Where I rely on those without re-fetching today, the text says so.

---

## 1. CreateMultiple / UpdateMultiple / UpsertMultiple / DeleteMultiple

**Availability**

- Standard tables: `CreateMultiple` and `UpdateMultiple` work on "custom standard tables and many common standard tables, but not all" `[Learn L1]`. The performance page says "Any custom table supports them, but not all the core Dataverse tables support them, such as Account or Contact" `[Learn L2]`.
- Test a table by querying `sdkmessagefilter` for the message name and table `[Learn L1]`.
- `UpsertMultiple` is available where both `CreateMultiple` and `UpdateMultiple` are. The availability query returns nothing for `UpsertMultiple` itself `[Learn L1]`.
- `DeleteMultiple` is elastic tables only. On a standard table it returns "DeleteMultiple has not yet been implemented." Use `BulkDelete` for standard tables `[Learn L1]`.
- All four messages work on every elastic table `[Learn L1]`.

**Batch size**

- Standard: "Generally, 100 to 1,000 records per request is a reasonable place to start if the size of the record data is small and there are no plug-ins." There is "no set limit" on count, only message size and time limits. Make the batch size configurable `[Learn L1]`.
- Elastic: "Send 100 operations per request and send requests in parallel" `[Learn L1]`.
- Time limit: the `ServiceClient` default timeout is 4 minutes (`ServiceClient.MaxConnectionTimeout`). Microsoft's advice is to reduce the batch before raising the timeout `[Learn L1]`.
- Size limit: the 116.85 MB "Message size exceeded when sending context to Sandbox" error applies only when a plug-in is registered. "This error doesn't occur if you don't register a plug-in for the event" `[Learn L1]`.

**Error behaviour**

- Standard: "Any error that occurs in a bulk operation with a standard table causes the entire operation to roll back" `[Learn L1]`.
- Elastic: partial success. SDK: read `Plugin.BulkApiErrorDetails` from the fault (`RequestIndex`, `Id`, `StatusCode`). Web API: send `Prefer: odata.include-annotations=*` `[Learn L1]`.
- `UpsertMultiple` returns an error if two targets in one payload share a primary or alternate key. `UpdateMultiple` silently applies only the first `[Learn L1]`.

**Interaction with ExecuteMultiple / `$batch`**

- Microsoft positions `ExecuteMultiple` (SDK) and `$batch` (Web API) as the fallback: when the table does not support bulk messages, or to retry a failed bulk request row by row so the bad rows can be identified. "Only use this fallback strategy when you expect most operations to succeed" `[Learn L1, L2]`.
- `ExecuteMultiple` and `$batch` carry up to 1,000 operations, applied sequentially on the server, "so there's no improved efficiency per operation" `[Learn L2]`.
- Whether a bulk message may be nested inside `ExecuteMultiple` is undocumented on the pages I read.
- Bulk messages are not supported inside plug-ins `[Learn L1]`. Not relevant to Spaarke.

**Web API versus SDK from .NET**

| Point | SDK (`ServiceClient`) | Web API |
|---|---|---|
| Request | `CreateMultipleRequest`, `UpdateMultipleRequest`, `UpsertMultipleRequest` with an `EntityCollection` `[Learn L1]` | `POST .../<entityset>/Microsoft.Dynamics.CRM.CreateMultiple`; each target needs `@odata.type` `[Learn L1]` |
| Upsert result | `UpsertMultipleResponse.Results` gives `RecordCreated` per row `[Learn L1]` | `204 No Content`, no per-row result `[Learn L1]` |
| Alternate keys | `Entity(logicalName, keyName, keyValue)` `[Learn L1]` | `@odata.id` relative URL; **not supported with `UpdateMultiple`** `[Learn L1]` |
| DOP hint | `RecommendedDegreesOfParallelism` `[Learn L3]` | `x-ms-dop-hint` response header `[Learn L3]` |
| Throttle retry | Built in: pauses and resends after `Retry-After` `[Learn L4]` | Write your own, for example Polly reading `Retry-After` `[Learn L4]` |

**Where no plug-ins changes the guidance**

- Batch size can start at the high end of 100 to 1,000 (the range is stated for "no plug-ins") `[Learn L1]`.
- The 116.85 MB sandbox limit does not apply `[Learn L1]`.
- The older advice "avoid large batches, start with 10" on the limits page is about `ExecuteMultiple` and execution-time risk `[Learn L4]`. It predates the bulk messages guidance and does not fit a plug-in-free table.

**Recommendation for Spaarke**: Use `UpsertMultiple` keyed on a source-id alternate key for every re-runnable load, and `CreateMultiple` only where the batch is known to be new. Start at 500 rows per request and tune between 100 and 1,000. Validate every row before sending. On a failed request, split it and retry, ending in `ExecuteMultiple` with continue-on-error for the last failing chunk so each bad row is named. Deduplicate keys inside each payload before sending.

---

## 2. Parallelism

- Use the integer from the `x-ms-dop-hint` response header. "There's no fixed number for the optimum degree of parallelism" `[Learn L3]`.
- "Performance worsens if you send more parallel requests than the response header recommends" `[Learn L2]`.
- The hint is for the environment. With two clients and a hint of 50, "configure each client to use 25" `[Learn L2]`.
- Disable the affinity cookie for bulk work. Each request then routes to any eligible server, which "increases total throughput" and "helps reduce the impact of service protection limits because each limit applies per server" `[Learn L3]`.
  - SDK: `serviceClient.EnableAffinityCookie = false` `[Learn L3]`.
  - Web API: `HttpClientHandler { UseCookies = false }`, set through `ConfigurePrimaryHttpMessageHandler` when using dependency injection `[Learn L3]`.
- .NET 6 or later: use `Parallel.ForEachAsync` with the `ServiceClient` async methods and `MaxDegreeOfParallelism = RecommendedDegreesOfParallelism`. The sample uses one `ServiceClient` instance `[Learn L3]`.
- `Clone()` per thread is shown for `CrmServiceClient` on .NET Framework `[Learn L3]`. The .NET 6+ sample does not clone.
- Connection settings Microsoft lists `[Learn L3]`:
  - `ThreadPool.SetMinThreads(100, 100)`
  - `ServicePointManager.DefaultConnectionLimit = 65000`
  - `ServicePointManager.Expect100Continue = false`
  - `ServicePointManager.UseNagleAlgorithm = false`
- The same page says "with .NET Core, Microsoft recommends settings in `HttpClient` instead": `HttpClientHandler.MaxConnectionsPerServer` already defaults to `int.MaxValue` and `ExpectContinue` defaults to false `[Learn L3]`. So on .NET 10 with `HttpClient` only the thread pool minimum needs thought. The page does not say whether the `ServicePointManager` lines do anything for `ServiceClient` on modern .NET.
- The client is often the bottleneck: "Bottlenecks in client-side code are the primary cause of performance problems" `[Learn L2]`.
- The concurrency ceiling is 52 simultaneous requests per user per web server, "or higher" `[Learn L4]`.

**Recommendation for Spaarke**: Read the DOP hint at start (one `WhoAmI`), cap a bounded worker pool at that value, turn the affinity cookie off for the bulk client only, and log the hint. Keep the bulk client separate from the BFF's interactive Dataverse client so cookie and thread settings do not leak into interactive traffic. Run the loader in its own host with enough cores.

---

## 3. Service protection limits and Power Platform request entitlements

**Service protection (enforced today)**

| Measure | Limit, per user, per web server | Source |
|---|---|---|
| Number of requests | 6,000 in a 5-minute sliding window | `[Learn L4]` |
| Execution time | 20 minutes (1,200 seconds) in a 5-minute sliding window | `[Learn L4]` |
| Concurrent requests | 52 or higher, evaluated immediately | `[Learn L4]` |

- "These limits can change and might vary between different environments" `[Learn L4]`.
- A bulk message counts as one request, so the request-count limit is rarely hit. It is "more likely to hit the execution time limit" `[Learn L1]`.
- Errors: Web API `429` with `Retry-After` in seconds. SDK fault codes `-2147015902` (requests), `-2147015903` (execution time), `-2147015898` (concurrency) with a `Retry-After` `TimeSpan` `[Learn L4]`.
- `Retry-After` grows if the client keeps pushing: "the duration is extended" `[Learn L4]`.
- Recommended behaviour: ramp up gradually, then "let the server tell you how much it can handle" `[Learn L4]`. "If you aren't getting some service protection limit errors, you haven't maximized the capability of your application" `[Learn L2]`.
- Debug-only headers: `x-ms-ratelimit-burst-remaining-xrm-requests` and `x-ms-ratelimit-time-remaining-xrm-requests`. "Don't depend on these values to control how many requests you send" `[Learn L4]`.
- Plug-in work is added to the triggering request's execution time `[Learn L4]`. With no plug-ins, Spaarke's execution time is platform work only.

**Web servers**

- Each web server enforces the limits independently. "Most environments have more than one web server. Trial environments allocate only a single web server." The count depends on several factors, including "how many user licenses you purchase" `[Learn L4]`.
- The number of web servers for a given environment is **undocumented** and not exposed. The DOP hint is the only signal `[Learn L3]`.
- Judgment: a newly provisioned customer environment with few licences should be assumed small until the hint is observed.

**Power Platform request entitlement (licensing)**

- Dataverse create, update and delete operations count, from any client. "Each item included in the `Targets` parameter of a bulk operation request accrues to this limit" `[Learn L1, L5]`.
- Application users, non-interactive users, administrative users and SYSTEM share one tenant-level pool `[Learn L5]`:
  - Power Apps (all licences): 25,000 base requests per 24 hours, no per-licence accrual.
  - Dynamics 365 Enterprise and Professional: 500,000 base + 5,000 per licence, up to 10,000,000.
- "All application users ... within the tenant share tenant-level limits" `[Learn L5]`.
- Licensed users: 40,000 per 24 hours (Power Apps Premium class), 6,000 for per-app and pay-as-you-go `[Learn L5]`.
- Add-on: +50,000 requests per 24 hours each. The same page also says "You can't currently assign Power Platform requests add-on packs to users or flows" `[Learn L5]`. The two statements conflict.
- Enforcement, as documented:
  - "Will be enforced after preview report ... is made generally available" `[Learn L6]`.
  - The usage reports are "currently limited to Power Automate API requests. API requests from Dataverse ... aren't included at this time" `[Learn L5]`.
  - "Microsoft reserves the right to enforce limits for overages. If you experience high usage enforcement, you might see throttling" `[Learn L5]`.
  - "If you anticipate exceeding the non-licensed user limits, reach out to your reseller or Microsoft Account team to discuss a custom solution" `[Learn L5]`.
  - The April 2027 end of the transition period applies to Power Automate cloud flows under user licences, not to Dataverse API calls `[Learn L5]`.
- Batching does not avoid this: "Batch operations aren't a valid strategy to bypass entitlement limits" `[Learn L4]`.

**Recommendation for Spaarke**: Build for service protection (adaptive parallelism, `Retry-After`, resumable batches). Treat the request entitlement as a licensing question to settle before the first customer load: a 2.1 million row onboarding exceeds a 25,000 request daily pool by about 84 times, and in the ISV-tenant hosting model every customer's application users draw on the same pool. Ask the Microsoft account team or reseller for the "custom solution" the page refers to, in writing.

---

## 4. Elastic versus standard tables

**When Microsoft says to use which** `[Learn L7, L8]`

- Elastic (Azure Cosmos DB): very high read and write volume, bursty load, semi-structured data, automatic expiry.
- Standard (Azure SQL): strong consistency, relational modelling, transactions, complex joins.
- "If data load times are your primary concern, elastic tables provide the best performance" `[Learn L2]`.

**Elastic table limits that matter here**

| Area | Elastic table behaviour | Source |
|---|---|---|
| Transactions | No multi-record transactions; `$batch` change sets and `ExecuteTransaction` are not atomic | `[Learn L7]` |
| Consistency | Strong only within a session, using `x-ms-session-token` | `[Learn L7]` |
| Custom alternate keys | "You can't create custom alternate keys for elastic tables"; only the built-in primary key + `partitionid` key | `[Learn L9]` |
| Relationships | One-to-many supported; no N:N; cascading must be `Cascade.None` | `[Learn L8, L9]` |
| Cascade operations | Delete, Reparent, Assign, Share, Unshare not supported | `[Learn L8]` |
| Queries | No filters on related tables; related rows cannot be included in a query | `[Learn L8, L9]` |
| Not supported | Business rules, charts, duplicate detection, calculated and rollup columns, currency columns, table sharing, access teams, queues, attachments, import and export of table data | `[Learn L8]` |
| Supported | Ownership, field-level security, change tracking, auditing, Dataverse search, file columns | `[Learn L8]` |
| TTL | `ttlinseconds` per row; counted from last modification | `[Learn L7, L8]` |
| Partition | `partitionid` cannot change after create; 20 GB per logical partition | `[Learn L7]` |
| Upsert | Overwrites the whole row; no Create or Update event | `[Learn L13]` |
| Backup | "Point in time restore doesn't restore 'updated' records" | `[Learn L8]` |
| Storage | Counted against **log** capacity | `[Learn L8, L38]` |
| Deep insert | Not supported | `[Learn L7]` |

- The developer page still carries a "Known issues ... before this feature becomes generally available" heading `[Learn L7]`, although bulk messages and elastic tables were announced as generally available in December 2023 `[Blog B1]`. The page wording is out of date.

**Staging-table pattern**

- I found **no Microsoft Learn page that recommends** loading raw rows into a Dataverse staging table and then promoting them. It is undocumented as a pattern.
- The classic Import feature does stage internally ("View source data that is stored inside the temporary parse tables") `[Learn L25]`, but Microsoft limits that feature to about 20,000 rows (section 8).
- Judgment on an elastic staging table:
  - For: fastest ingest, partial success per row, TTL cleans up after the load.
  - Against: promotion to standard tables is still a Dataverse write through the same API and the same service protection limits, so staging in Dataverse does not shorten the slow step. It adds a second copy to pay for (log capacity) and a second load to operate.
  - Better place to stage: outside Dataverse (Azure Blob or Azure SQL in the loader's host), where validation, de-duplication and key mapping are free of API limits.

**Recommendation for Spaarke**: Keep assets, matters, contacts, organisations, history events and tasks on **standard** tables. They need lookups, security, alternate keys and transactional invariants. Stage and validate outside Dataverse. Consider elastic only for append-only, non-relational, expiring data such as the reminder delivery log or a per-row import result log, and only after pricing the log capacity.

---

## 5. Alternate keys and upsert

**Defining keys** `[Learn L11]`

- Up to 10 alternate keys per table.
- Key size must fit SQL index limits: 900 bytes and 16 columns.
- Allowed column types: decimal, whole number, single line of text, date time, lookup, option set.
- Key columns must not have field-level security.
- Not supported on virtual tables.
- Values containing `/ < > * % & : \ ? +` break retrieve, update and upsert by key through the Web API `[Learn L11, L12]`.

**Index creation**

- The index is built by a background system job. `EntityKeyIndexStatus` moves through Pending, In Progress, Active or Failed `[Learn L11]`.
- "If a table has many existing records, creating an index can take a long time" `[Learn L11]`. No duration or rate is documented.
- On failure, fix the cause and call `ReactivateEntityKey` `[Learn L11]`.

**Upsert semantics**

- "There's a performance penalty when you use `Upsert` instead of `Create`. If you're sure the record doesn't exist, use `Create`" `[Learn L13]`.
- Do not put the key columns in the row data. On update they are ignored; on create they are copied from the key `[Learn L13, L14]`.
- Single-row Web API upsert is `PATCH` by key. `If-Match: *` blocks create; `If-None-Match: *` blocks update `[Learn L13, L14]`.
- `UpsertMultiple` with alternate keys: SDK uses the `Entity(name, keyName, keyValue)` constructor; Web API uses `"@odata.id": "sample_examples(sample_keyattribute='0000001')"` `[Learn L1]`.
- A row can also be upserted by a caller-supplied primary key GUID. Microsoft notes that system-assigned GUIDs "are optimized for the index" `[Learn L14]`.

**Lookup binding by alternate key**

- Web API: `@odata.bind` takes a URL, and the URL may use alternate key syntax, for example `/accounts(accountnumber='ABC123')` `[Learn L12]`.
- SDK: `new EntityReference(logicalName, keyName, keyValue)`. "The key values find the primary key value, and the primary key value is stored" `[Learn L12]`.
- "Because alternate keys are indexed, lookup operations show increased performance as compared to adding a custom column as an identifier" `[Learn L50]`.
- For dataflows Microsoft states that resolving a parent by alternate key instead of GUID makes uploads slower because of extra queries `[Learn L19]`. Whether the same cost applies inside `UpsertMultiple` is undocumented. Judgment: assume it does and measure both ways.

**Spaarke-specific risk**

- IP identifiers often contain reserved characters: US application numbers (`16/123,456`), PCT numbers (`PCT/US2020/012345`). An alternate key on the raw official number would hit the reserved-character restriction `[Learn L11, L12]`.
- Whether the restriction also applies to SDK `KeyAttributes` and to the `@odata.id` form in `UpsertMultiple` is not stated. Test it.

**Recommendation for Spaarke**: Put one alternate key on every migrated table over `(source system, source record id)` using URL-safe values (the source system's internal id, or a hash of it), never the official number. Create the keys while the tables are empty and confirm `Active` before loading. Load parents before children. Compare two lookup strategies in the volume test: binding by alternate key, and binding by GUID from a source-id map held by the loader.

---

## 6. Application users and throttling budgets

- Service protection limits are per user. "Are limits applied differently for application users? No. Dataverse applies the same limits to all users" `[Learn L4]`.
- So a second application user has its own 6,000 request, 20 minute and 52 concurrent budgets per web server `[Learn L4]`.
- Is using several application users to multiply throughput recommended?
  - The Dataverse limits page neither recommends nor forbids it `[Learn L4]`.
  - The finance and operations guidance does recommend it: "Distribute workloads across multiple service principals" `[Learn L47]`. That page is for a different product on the same limit model.
  - The Dataverse performance page says to split the environment's recommended DOP across clients and that exceeding it makes performance worse `[Learn L2]`. Judgment: extra users lift the per-user ceiling but do not add server capacity.
  - Community practice exists ("user multiplexing" in SSIS tooling) `[Community C2]`.
- Licensing: application users need no licence (Learn `create-users`, verified 2026-10-13, not re-fetched today) `[Learn L53]`. They all draw on the single tenant request pool, so more users add no entitlement `[Learn L5]`.
- Security implications (judgment):
  - Each application user is a separate Entra application or managed identity with its own security role, so each is another identity to govern and audit.
  - A dedicated migration identity with a narrow, time-boxed role is safer than widening the BFF identity's role.
  - `prvBypassCustomBusinessLogic` and `prvOverrideCreatedOnCreatedBy` are powerful; grant them only to the migration role and only if used `[Learn L15, L26]`.

**Recommendation for Spaarke**: Use **one dedicated migration application user**, separate from the BFF's identity. The main value is isolation: bulk work cannot consume the interactive budget, and the role can be removed after cutover. Add a second migration identity only if the test shows the per-user execution-time limit is the bottleneck while the DOP hint has headroom. Any new identity needs the ADR-028 sign-off the design already calls for.

---

## 7. Dataflows, Azure Data Factory, Microsoft Fabric

**Power Platform standard dataflows (Power Query)**

- Indicative speed: "about 2,000 records usually completes in two to five minutes, and a refresh of 10,000 or more records usually takes 15 to 30 minutes" with no plug-ins and normal parallelism. "Not a service-level agreement" `[Learn L19]`.
- Arithmetic: 10,000 rows in 15 to 30 minutes is about 5.6 to 11 rows per second.
- "Large datasets, such as those containing millions of records, can take considerable time to upload" `[Learn L19]`.
- Record count per table is "Unbounded" but subject to service protection limits; a throttled record is retried "up to three times" `[Learn L20]`.
- Per-table refresh time: "Up to 2 hours" `[Learn L21]`. My 2026-09-24 notes recorded different figures (24 hours per refresh, 4 hours per query) from other pages; the pages disagree.
- Supplying complete alternate keys, and parent GUIDs for lookups, avoids extra lookups `[Learn L19]`.
- Ownership: "you can't assign service principals as owners", and the connection must be re-established by hand after each deployment `[Learn L49b]`.

**Azure Data Factory (Dataverse / Dynamics connector)**

- Sink write behaviour must be `Upsert`. `alternateKeyName` is supported `[Learn L17]`.
- `writeBatchSize` default 10; `parallelCopies` default 10; "100 records are concurrently submitted by default" `[Learn L17]`.
- "Keep **writeBatchSize** at 10 or less to avoid such throttling of concurrent calls." The 10 × 10 default "is the recommendation according to the Dynamics service ... although it might not give the best performance" `[Learn L17]`.
- The page describes the limit as "52 concurrent batch calls per organization" `[Learn L17]`, where the Dataverse page says per user per web server `[Learn L4]`. The Dataverse page is authoritative.
- Sink options: `bypassBusinessLogicExecution` (needs `prvBypassCustomBusinessLogic`), `bypassPowerAutomateFlows`, `ignoreNullValues`, `maxConcurrentConnections` `[Learn L17]`.
- Elastic tables: `partitionid` can be mapped `[Learn L17]`.
- Lookups by alternate key: only in mapping data flows with an inline dataset `[Learn L17]`.
- Whether the connector calls `CreateMultiple` / `UpsertMultiple` or `ExecuteMultiple` is undocumented. No throughput figure is published.
- ADF remains supported with new investment going to Fabric Data Factory (Learn, verified 2026-09-24, not re-fetched today).

**Microsoft Fabric**

- Fabric Data Factory copy activity writes to Dataverse: write behaviour "must be Upsert", alternate key name, write batch size default 10, max concurrent connections `[Learn L18]`. The bypass options are not listed on that page.
- Copy job supports Dataverse as an upsert destination; Dataflow Gen2 has no Dataverse destination (Learn, verified 2026-09-24, not re-fetched today).
- Link to Fabric and mirroring are Dataverse to OneLake only. Nothing in Fabric writes back into Dataverse rows except the copy activity and Copy job (Learn, verified 2026-09-24, not re-fetched today).
- Fabric needs a capacity in the tenant that runs it (verified 2026-09-24).

**Recommendation for Spaarke**: Do not use dataflows for the onboarding load: at the documented indicative rate, 1.9 million rows would take roughly 48 to 95 hours. ADF or Fabric copy is a workable secondary route for a customer who insists on their own pipeline, but its defaults are tuned for plug-in-laden Dynamics tables and it cannot run Spaarke's server-side invariants, so rows would bypass the ADR-002 write path. Spaarke-owned code stays the primary route.

---

## 8. Configuration Migration tool, SSIS tools, Dataverse data import

**Configuration Migration tool and `pac data`**

- "These commands are intend to handle configuration data. They are not suitable for large volumes of data" `[Learn L22]`.
- `pac data import` default is 5 parallel connections; the commands run only on the .NET Framework build of the CLI `[Learn L22]`.
- Limits: no Calendar table, no image columns `[Learn L23]`.

**Dataverse data import (Import Data wizard, import tables)**

- "We recommend limiting your import to 20K rows or fewer" `[Learn L24]`.
- File limits: 8 MB per file, 32 MB for a zip `[Learn L24]`.
- "To import large volumes of data, we recommend a programmatic way" `[Learn L24]`.
- Parsing, transforming and uploading run as asynchronous jobs in the background `[Learn L25]`.
- `createdon` can be set by mapping to `overriddencreatedon` (needs `prvOverrideCreatedOnCreatedBy`). `modifiedon`, `createdby` and `modifiedby` cannot be imported `[Learn L26]`.
- A newer "Import from Excel (preview)" exists; it is a maker feature in preview `[Learn L54]`.

**SSIS tools (KingswaySoft and similar)**

- Microsoft's only statement: "Work with the ETL application vendor to learn which settings to apply. Make sure you're using a version of the product that supports the Retry-After behavior" `[Learn L4]`.
- KingswaySoft reports support for the bulk messages and "nearly a 100%" gain for creates in its own preliminary tests, and notes the whole batch fails on one bad row `[Community C1]`.
- A practitioner test found batch sizes of 500 and 1,000 with the bulk messages much faster on a custom table than batch size 100 `[Community C2]`. I read both through search summaries, not in full.
- Third-party tools are "subject to the exact same limits" for request entitlement `[Learn L5]`.

**Recommendation for Spaarke**: None of these fits 1 million rows or more as the product path. CMT stays for configuration and reference data. The import wizard stays for customer self-service loads under 20,000 rows. An SSIS tool is a reasonable choice for a services team doing a one-off extract and transform, but the write into Dataverse should still go through Spaarke's bulk write path so invariants hold.

---

## 9. Files and attachments

**SharePoint Embedded through Microsoft Graph**

- Rate limits `[Learn L27]`:

| Scope | Limit |
|---|---|
| Per container | 3,000 resource units per minute (increase can be requested) |
| Per app per tenant | 12,000 resource units per minute (increase can be requested) |
| Per user | 600 resource units per minute (increase can be requested) |
| Container creation | 5 new containers per second per consuming tenant in peak hours |

- Resource unit cost: 1 for a single-item read; 2 for list, create, update, delete and upload; 5 for permission operations `[Learn L27]`.
- Arithmetic at 2 units per upload: 1,500 uploads per minute per container (25 per second); 6,000 per minute per app per tenant (100 per second).
- Throttling returns `429` or `503`, both with `Retry-After`. "Throttled requests count toward usage limits" `[Learn L27]`.
- Microsoft's guidance is to reduce concurrency after throttling, avoid bursts and "spread load across as many containers as possible" `[Learn L27]`. No recommended parallelism number is published.
- Throttling is more likely in peak hours; off-peak is "typically nights and weekends in your region's time zone" `[Learn L28]`.
- Decorate traffic (User-Agent); "well-decorated traffic will be prioritized" `[Learn L28]`.
- Conflict on headers: the SharePoint Embedded page says to track `RateLimit-*` headers `[Learn L27]`; the SharePoint Online page says "SharePoint Online does not return or support IETF RateLimit headers" and, a few paragraphs later, to "use the Retry-After and RateLimit HTTP headers" `[Learn L28]`. Rely on `Retry-After` only.
- Upload size rules:
  - Simple `PUT` upload: files up to 250 MB `[Learn L29, L31]`.
  - Upload session for larger files; "Use resumable file transfers for files larger than 10 MiB" `[Learn L29, L30]`.
  - Each fragment must be a multiple of 320 KiB and under 60 MiB; recommended fragment size 5 to 10 MiB; fragments must be sent in order `[Learn L30]`.
  - Retry 5xx with exponential back-off; on `404` restart the upload `[Learn L30]`.
- Whether fragment `PUT`s to the pre-authenticated upload URL count resource units is undocumented.

**SharePoint Embedded migration API (new to our notes)**

- Graph v1.0. Purpose: "import large content sets into a target container" `[Learn L32, L33]`.
- Flow: `provisionMigrationContainers` returns SAS URLs for temporary Azure Blob containers and an AES-256-CBC key; upload content and XML deployment manifests; `POST .../migrationJobs`; poll `progressEvents` `[Learn L32]`.
- Preserves `TimeCreated`, `TimeLastModified`, `Author`, `ModifiedBy` from the manifest `[Learn L32]`.
- Permission: `FileStorageContainer.Selected`, delegated or app-only `[Learn L32]`.
- Operational limits: SAS URLs must stay valid for at least 12 hours; progress events are kept for four days; `429` with `RetryAfterDelay` / `activityLimitReached` on provisioning `[Learn L32]`.
- A `200 OK` on the progress call does not mean success; check `totalErrors` and `isCompleted` `[Learn L32]`.
- No throughput figure, job size limit or concurrent job limit is given on the page. Undocumented.
- It is the same manifest format as the SharePoint Migration API, which "imports content into SharePoint at scale" `[Learn L55]`.

**Dataverse file and image columns (for contrast)**

| Type | Limit | Source |
|---|---|---|
| File column | Up to 10 GB per column setting; client controls limited to 128 MB | `[Learn L34, L36]` |
| Image column | Up to 30 MB | `[Learn L34, L36]` |
| Notes and attachments | Up to 128 MB (`Organization.MaxUploadFileSize`) | `[Learn L34]` |
| Upload | Blocks of 4 MB or less; one file per request, after the row exists | `[Learn L35, L36]` |

**Recommendation for Spaarke**: Load document metadata rows into Dataverse with `UpsertMultiple`, and content into SharePoint Embedded separately. For small and medium sets use Graph upload with a per-container limiter (about 20 uploads per second per container, 80 across the app) and night or weekend windows. For large sets, or where original dates and authors must survive, spike the SharePoint Embedded migration API. The document count and total size for the reference firm are missing inputs: the document leg, not the Dataverse leg, is likely to set the overall window.

---

## 10. Audit, bypass options, duplicate detection, rollups, search, storage

**Auditing**

- Audit logs "consume log storage capacity" `[Learn L37]`. Create, update and delete operations on audited tables are logged `[Learn L37]`.
- Table-level audit only writes when organisation-level auditing is on (Learn, verified 2026-10-16, not re-fetched today).
- I found no Microsoft statement recommending that audit be switched off during a migration. Undocumented.
- Audit configuration should be managed "as part of a solution" `[Learn L37]`. Judgment: toggling table audit in a customer environment creates an unmanaged change; for a pre-go-live load, switching the organisation-level setting off for the load window is cleaner. Test it.
- Fallback: audit logs can be deleted by table at "approximately 100 million records per day"; storage reports can take up to 72 hours to reflect it `[Learn L37, L46]`.

**Bypass parameters** `[Learn L15]`

| Parameter | Bypasses | Privilege |
|---|---|---|
| `BypassBusinessLogicExecution` = `CustomSync`, `CustomAsync` or both | Custom plug-ins and workflows, synchronous and/or asynchronous; not Power Automate flows | `prvBypassCustomBusinessLogic` (`0ea552b0-a491-4470-9a1b-82068deccf66`) |
| `BypassBusinessLogicExecutionStepIds` | Only the listed plug-in steps; default limit 3, recommended maximum 10 | `prvBypassCustomBusinessLogic` |
| `BypassCustomPluginExecution` | Custom synchronous logic; "supported, but not recommended" | `prvBypassCustomPlugins` (`148a9eaf-d0c4-4196-9852-c3a38e35f6a1`) |

- Not bypassed: plug-ins in the core system or in a solution "where Microsoft is the publisher", and Microsoft-published workflows `[Learn L15]`.
- Other ISVs' solutions **are** bypassed `[Learn L15]`.
- Only System Administrator has the privileges by default; they can be added to another role only through the API (`AddPrivilegesRole`) `[Learn L15]`.
- Business rules are not mentioned on the page. Whether table-scoped business rules are bypassed is undocumented.
- Power Automate flows are suppressed separately with `SuppressCallbackRegistrationExpanderJob`, which needs no privilege `[Learn L16]`.
- Relevance with no plug-ins: there is nothing custom for the parameters to bypass, and they do not remove Microsoft's own logic. They add no speed on Spaarke's custom tables unless another publisher's solution or a customer-added workflow is present.

**Duplicate detection**

- Suppressed by default for Web API create and update; runs only with `MSCRM.SuppressDuplicateDetection: false` (Learn, verified 2026-10-15, not re-fetched today) `[Learn L52]`.
- Behaviour for the bulk messages is not documented (same check, 2026-10-15).
- Not supported on elastic tables `[Learn L8]`.

**Rollup and calculated columns**

- Rollups are computed by asynchronous system jobs. The incremental "Calculate Rollup Field" job has a default minimum recurrence of one hour `[Learn L43]`.
- "Mass Calculate Rollup Field" runs 12 hours after a rollup column is created or changed, and "occurs immediately when a solution containing a rollup column is imported" `[Learn L43, L44]`.
- How long the incremental job takes after millions of new rows is undocumented.
- Calculated columns: not checked today.

**Dataverse search**

- "Changes ... to the searchable data might take up to 15 minutes to appear." A full sync takes "an hour or more ... for average size organizations, and a couple of days for large size organizations" `[Learn L41]`.
- Search is On by default for new production and sandbox environments `[Learn L38]`.
- May 2026: search initialisation "up to 6× faster", minutes not hours for a new environment `[Blog B3]` (read through a search summary).
- Whether a multi-million-row load behaves like incremental change (minutes) or like a full sync (hours to days) is undocumented. Measure it.
- The index consumes storage (the `DataverseSearch` table) `[Learn L38]`.
- The search API has its own limit: one request per second per user, 150 per minute per organisation `[Learn L42]`.

**Storage capacity**

- Three types: database (table rows), file (attachments, file and image columns), log (audit, plug-in trace, **elastic tables**) `[Learn L38]`.
- Power Apps per-user licences accrue +250 MB database, +2 GB file and **+0 log**; per-app accrue +50 MB database, +400 MB file, +0 log `[Learn L40]`.
- "There's no technical limit on the size of a Dataverse environment"; the limits are entitlements `[Learn L38]`.
- Bytes per row are undocumented. Measure with the per-table consumption report `[Learn L38]`.
- Upcoming "Dataverse storage validation" (documented September 2026, rollout by Message center) `[Learn L38, L39]`:
  - Over 100%: environment create, copy, restore, convert and recover are blocked.
  - 30 days over: affected sandbox environments go to administration mode.
  - 90 days over: affected sandbox environments are disabled.
  - Production environments are not put in administration mode or disabled.
- With "Keep deleted Dataverse records" on (1 to 90 days), deleted rows "continue to count toward your organization's storage capacity" `[Learn L45]`. A failed load removed with bulk delete keeps consuming storage unless the job uses permanent deletion `[Learn L46]`.

**Recommendation for Spaarke**: Do not send bypass parameters by default; keep `BypassBusinessLogicExecution` as a contingency for environments with third-party solutions. Decide audit per table before the load and prefer the organisation-level switch for a pre-go-live window. Do not rely on rollup columns or search results immediately after a load; publish a "ready" signal only after measured search lag has passed. Size database capacity from a measured sample before each customer load, and make rollback of a failed batch a permanent bulk delete.

---

## 11. Ignite 2026 and the 2026 release waves

**What I searched**

- Ignite 2026 Book of News (17 to 20 November 2026), read in full in two passes, for: Dataverse, Power Platform, Power Apps, elastic tables, bulk import, data migration, Link to Fabric, Fabric Data Factory, copy job, mirroring, SharePoint Embedded, SharePoint migration, Graph throttling `[Blog B4]`.
- Power Platform blog "October/November 2026 feature update" (10 November 2026). Only the first third of the page was read `[Blog B2]`.
- Web searches for Ignite 2026 with Dataverse, bulk import, elastic tables, Fabric Data Factory and copy job.
- Dataverse 2026 release wave 1 planned features `[Release plan R1]`.
- Earlier scan today for the rules engine (same Book of News, product blogs).

**What I found**

- **No Ignite 2026 announcement** on Dataverse bulk loading, data migration, elastic tables, API limits or Dataverse and Fabric write-back. The Book of News has no Dataverse, Power Apps or SharePoint Embedded item `[Blog B4]`.
- The only "data migration" item is Dynamics 365 Activate for ERP migration, which is not a Dataverse bulk-load feature `[Blog B4]`.
- Fabric items at Ignite concerned HorizonDB and mirroring into Fabric, not writing to Dataverse `[Blog B4]`.
- Release plans: the 2026 wave 1 page is marked "As of October 2026, this content is archived and no longer maintained" and points to the AI at Work roadmap `[Release plan R1]`. No 2026 wave 2 plan exists (verified 2026-09-24).

**Relevant 2026 changes outside Ignite**

| Change | Status | Source |
|---|---|---|
| Restore deleted records | GA 2026-04-27 | `[Release plan R1]` |
| Improved bulk delete experience | GA 2026-06-04 | `[Release plan R1]` |
| Dataverse SDK for Python | GA 2026-06-01 | `[Release plan R1]` |
| Dataverse search initialisation up to 6× faster | Announced May 2026 | `[Blog B3]` |
| Dataverse storage validation with staged restrictions | Documented September 2026, rolling out | `[Learn L38, L39]` |
| SharePoint Embedded migration API on Graph v1.0 | Documented; GA date not established | `[Learn L32, L33]` |
| New Learn training "Synchronize external data reliably with Microsoft Dataverse" (change tracking, alternate keys, upsert) | Listed as new in the October/November 2026 update | `[Blog B2]`, `[Learn L49]` |
| Power Automate request-limit transition period ends, phased from April 2027 (flows only) | Documented | `[Learn L5]` |

**Recommendation for Spaarke**: Plan on the 2023 bulk-message guidance as current; nothing in 2026 replaced it. Add the SharePoint Embedded migration API and the storage validation rollout to the onboarding project's watch list.

---

## 12. Throughput estimate

**Measured test required.** Microsoft publishes limits, not per-row costs or web server counts. Everything below is arithmetic on documented limits plus stated assumptions.

**Volumes**

| Load | Rows |
|---|---|
| History rows | 1,400,000 |
| Assets, matters, contacts, organisations, document metadata (given as about 500,000) | 500,000 |
| Subtotal, record import | 1,900,000 |
| Docket build task rows | 220,000 |
| Total, mid-sized firm | 2,120,000 |
| Large firm at 5× | 10,600,000 |

**Required average rate**

- Mid-sized, 8 hours (28,800 s): 1,900,000 ÷ 28,800 = 66 rows/s for the import; 2,120,000 ÷ 28,800 = 74 rows/s with the docket build.
- Large, 48 hours (172,800 s): 10,600,000 ÷ 172,800 = 61 rows/s.

**(a) One application user, standard tables, bulk messages**

- Execution-time limit: 1,200 s per 300 s = **4.0 seconds of server work per second**, per user, per web server `[Learn L4]`.
- Ceiling formula: rows/s = 4.0 × W ÷ t, where W is the number of web servers reached (affinity off) and t is server seconds per row inside a bulk request. W and t are both undocumented.
- Request-count limit: 6,000 per 300 s = 20 requests/s per web server. At 500 rows per request that is 10,000 rows/s, so it is not the binding limit `[Learn L1, L4]`.
- Concurrency limit: 52 per web server; sustained use needs only about 4 busy requests per web server, so it is not binding either `[Learn L4]`.

| Assumed server time per row (t) | Ceiling at W = 1 | Ceiling at W = 2 | 2.12 M rows at W = 1 |
|---|---|---|---|
| 5 ms | 800 rows/s | 1,600 rows/s | 0.7 h |
| 20 ms | 200 rows/s | 400 rows/s | 2.9 h |
| 50 ms | 80 rows/s | 160 rows/s | 7.4 h |
| 100 ms | 40 rows/s | 80 rows/s | 14.7 h |

- Break-even for the mid-sized target: t ≤ 4.0 ÷ 74 = **54 ms per row at W = 1**, 108 ms at W = 2.
- Break-even for the large target: t ≤ 4.0 ÷ 61 = 65 ms per row at W = 1.
- Outside reference points, environment sizes not stated:
  - A customer went from "2 million records created per hour using ExecuteMultiple" (556 rows/s) to "10 million records in less than an hour using CreateMultiple" (at least 2,778 rows/s) `[Blog B1]`.
  - "CreateMultiple API completes creation of 1000 records >23 times faster than Create API" in a Postman test `[Blog B1]`.
  - Dataflows: about 5.6 to 11 rows/s `[Learn L19]`.
- Factors that raise t for Spaarke (judgment): upsert instead of create `[Learn L13]`; lookups resolved by alternate key; several indexes and alternate keys per table; auditing on; wide rows.
- Factors that lower it: no plug-ins, no flows, custom tables.
- **Assessment**: the mid-sized load fits in 8 hours with wide margin if Spaarke's rate is anywhere near the published customer figures, and fits narrowly if the per-row cost is near 50 ms on a single web server. The docket build alone (220,000 rows) is 46 minutes at 80 rows/s.

**(b) Elastic tables**

- 100 rows per request `[Learn L1]`. Request-count ceiling: 6,000 × 100 ÷ 300 = **2,000 rows/s per user per web server** `[Learn L4]`.
- Execution-time ceiling: 4.0 × 100 ÷ (seconds per request). At 0.5 s per request that is 800 rows/s per web server. The per-request time is undocumented.
- Microsoft's claims: "ingest tens of millions of rows every hour" `[Learn L8]`; "over 25,000 records per second with UpsertMultiple on Elastic Tables" for early customers `[Blog B1]`; "10 times the throughput with the same Dataverse API throttling limits" when using bulk messages `[Learn L8]`.
- At 800 to 2,000 rows/s, 1.4 million history rows would load in 12 to 29 minutes. That speed does not make elastic a fit for the history table (section 4).

**Does 1.4 M + about 500 k fit in 8 hours?**

- On standard tables with one application user: **probably yes**, conditional on a measured per-row cost at or below about 50 ms per web server.
- Not included in the row arithmetic, and each could exceed it: alternate key index builds, document upload to SharePoint Embedded, Dataverse search catch-up, rollup recalculation, retries after validation failures.
- If the test falls short, in order: tune batch size and DOP; pre-resolve lookups to GUIDs; switch create-only tables to `CreateMultiple`; load the 31% closed assets and their history in a second window; a second migration identity (section 6).

---

## 13. Measures to capture in a volume test

Run on an environment sized and licensed like a real customer environment, not a trial (a trial has one web server `[Learn L4]`).

**Environment facts**

- `x-ms-dop-hint` at start and every 15 minutes.
- Environment type, region, licence counts, audit and search settings.
- Table definitions: column count, alternate keys, indexes, audit flag.

**Throughput**

- Rows/s per table, as average and as a time series.
- Rows/s by batch size (100, 250, 500, 1,000) and by DOP (1, 2, 4, 8, hint, hint × 2).
- `CreateMultiple` versus `UpsertMultiple` on the same data.
- Lookup by alternate key versus lookup by GUID.
- First load versus idempotent re-run of the same batch.

**Latency**

- Per-request latency p50, p95, p99, client-side.
- Server execution time per request where available, and derived server ms per row.
- Client CPU, thread pool queue length, connection count.

**Throttling**

- 429 count and rate, split by the three error codes.
- `Retry-After` values: count, total seconds, maximum.
- `x-ms-ratelimit-burst-remaining-xrm-requests` and `x-ms-ratelimit-time-remaining-xrm-requests` samples.
- Time lost to waiting as a share of wall-clock time.

**Failures**

- Rolled-back bulk requests: count and cause.
- Rows sent to the `ExecuteMultiple` fallback and the time it took.
- Timeouts against the 4-minute client timeout.
- Duplicate-key-in-payload errors.

**Side effects**

- Alternate key index build time on empty and on loaded tables.
- Audit rows written and log capacity growth, with audit on and off.
- Database capacity growth per table and bytes per row (allow for report lag).
- Dataverse search lag: time from last write until a sampled row is findable.
- Rollup job duration after the load, if any rollup columns exist.
- System job backlog during and after the load.
- Interactive latency for a scripted user session while the load runs.

**Entitlement**

- Total create, update and delete operations issued, to compare with the tenant's request pool.

**Documents**

- Uploads/s per container and across the app; 429 and 503 counts; `Retry-After` totals.
- Simple upload versus upload session by file size band.
- If spiked: migration API job duration per GB and per 10,000 files, and error events.

**Recovery**

- Time to resume after a forced stop mid-batch.
- Time to bulk delete a failed batch permanently.

---

## Notes against the current design (`projects/spaarke-rules-engine-r1/design.md` v0.4)

Read-only observations; nothing was edited.

- Section 8.4 line 478 lists "52 concurrent requests in a five-minute window". The concurrency limit is evaluated immediately, not over five minutes `[Learn L4]`.
- The design does not mention the Power Platform request entitlement (section 3 above).
- Section 15.1 line 978 says a second application user "would multiply the per-user limits". True for service protection; it does not add request entitlement or server capacity (sections 3 and 6).
- "Stage into an elastic table and promote" does not remove the standard-table write, so it does not shorten the constrained step (section 4).
- The other statements in section 8.4 match Microsoft's current pages.

---

## Summary table

| Option | Fit for Spaarke onboarding | Reason |
|---|---|---|
| Spaarke loader in .NET using `UpsertMultiple` / `CreateMultiple`, parallel at the DOP hint | **Primary** | Microsoft's highest-throughput path; runs the ADR-002 invariants; idempotent by alternate key |
| Dedicated migration application user | **Primary** | Isolates the bulk budget from interactive use; removable after cutover |
| Staging and validation outside Dataverse (Blob or SQL) | **Primary** | Standard-table bulk requests roll back on one bad row; validation outside is free of API limits |
| `ExecuteMultiple` / `$batch` | Secondary | Fallback for a failed chunk or a table without bulk messages; slower per row |
| Second migration application user | Secondary | Only if the per-user limit is the measured bottleneck; needs security sign-off |
| Elastic tables for core records | Not recommended | No custom alternate keys, cascade, sharing, access teams or transactions |
| Elastic table for delivery or import logs | Secondary | Append-only, expiring, non-relational; consumes log capacity |
| Elastic staging table inside Dataverse | Not recommended | Promotion still pays the standard-table limits; second copy to store |
| Power Platform standard dataflows | Not recommended | About 6 to 11 rows/s indicative; no service principal ownership; manual connection steps |
| Azure Data Factory copy to Dataverse | Secondary | Works with upsert and alternate keys; conservative defaults; bypasses Spaarke's write path |
| Fabric copy activity or Copy job | Secondary | Same connector limits; needs Fabric capacity; bypasses Spaarke's write path |
| Link to Fabric, mirroring | Not recommended | Read direction only |
| Configuration Migration tool, `pac data` | Not recommended | Microsoft: not suitable for large volumes |
| Import Data wizard, import tables | Not recommended | Microsoft: 20,000 rows or fewer; 8 MB files |
| SSIS tools (KingswaySoft and similar) | Secondary | Good for one-off extract and transform by a services team; same limits; outside the write path |
| Graph upload to SharePoint Embedded | **Primary** for small and medium sets | 3,000 units/min per container, 12,000 per app per tenant |
| SharePoint Embedded migration API | **Primary** candidate for large sets | Built for large content sets; preserves dates and authors; needs a spike |
| Dataverse file columns for documents | Not recommended | Spaarke stores documents in SharePoint Embedded; 4 MB blocks, one file per request |
| Bypass parameters | Secondary | Nothing custom to bypass; contingency for third-party solutions |

---

## Open questions

1. Will Microsoft confirm, in writing, how a one-off multi-million-row load by an application user is treated against a 25,000 request daily pool?
2. How many web servers does a typical new Spaarke customer environment get, as shown by the DOP hint?
3. What is the server time per row for Spaarke's widest table with upsert and alternate-key lookups?
4. Does the reserved-character restriction on alternate key values apply to SDK `KeyAttributes` and to `@odata.id` in `UpsertMultiple`?
5. Are `CreateMultipleResponse.Ids` returned in the same order as the targets? I did not find it stated.
6. What are the throughput and job size limits of the SharePoint Embedded migration API, and when did it reach general availability?
7. Does a bulk load trigger incremental or full-sync behaviour in Dataverse search?
8. How many documents, and how many GB, does the reference firm have?
9. Are table-scoped business rules skipped by `BypassBusinessLogicExecution`?

---

## Sources

### Microsoft Learn `[Learn]`

| Key | URL |
|---|---|
| L1 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/bulk-operations |
| L2 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/optimize-performance-create-update |
| L3 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/send-parallel-requests |
| L4 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/api-limits |
| L5 | https://learn.microsoft.com/en-us/power-platform/admin/api-request-limits-allocations |
| L6 | https://learn.microsoft.com/en-us/power-apps/maker/data-platform/api-limits-overview |
| L7 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/elastic-tables |
| L8 | https://learn.microsoft.com/en-us/power-apps/maker/data-platform/create-edit-elastic-tables |
| L9 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/create-elastic-tables |
| L10 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/use-elastic-tables |
| L11 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/define-alternate-keys-entity |
| L12 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/use-alternate-key-reference-record |
| L13 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/use-upsert-insert-update-record |
| L14 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/webapi/update-delete-table-rows |
| L15 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/bypass-custom-business-logic |
| L16 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/bypass-power-automate-flows |
| L17 | https://learn.microsoft.com/en-us/azure/data-factory/connector-dynamics-crm-office-365 |
| L18 | https://learn.microsoft.com/en-us/fabric/data-factory/connector-dataverse-copy-activity |
| L19 | https://learn.microsoft.com/en-us/power-apps/maker/data-platform/dataflow-refresh-performance |
| L20 | https://learn.microsoft.com/en-us/power-query/dataflows/understanding-differences-between-analytical-standard-dataflows |
| L21 | https://learn.microsoft.com/en-us/power-query/dataflows/create-use |
| L22 | https://learn.microsoft.com/en-us/power-platform/developer/cli/reference/data |
| L23 | https://learn.microsoft.com/en-us/power-platform/admin/manage-configuration-data |
| L24 | https://learn.microsoft.com/en-us/power-platform/admin/import-data-all-record-types |
| L25 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/import-data |
| L26 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/run-data-import |
| L27 | https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/limits-calling-patterns |
| L28 | https://learn.microsoft.com/en-us/sharepoint/dev/general-development/how-to-avoid-getting-throttled-or-blocked-in-sharepoint-online |
| L29 | https://learn.microsoft.com/en-us/sharepoint/dev/embedded/build/manage-files |
| L30 | https://learn.microsoft.com/en-us/graph/api/driveitem-createuploadsession?view=graph-rest-1.0 |
| L31 | https://learn.microsoft.com/en-us/graph/api/driveitem-put-content?view=graph-rest-1.0 |
| L32 | https://learn.microsoft.com/en-us/sharepoint/dev/embedded/build/migrate-content-with-sharepoint-embedded-migration-api |
| L33 | https://learn.microsoft.com/en-us/graph/api/resources/sharepointmigration-api-overview?view=graph-rest-1.0 |
| L34 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/files-images-overview |
| L35 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/file-column-data |
| L36 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/image-column-data |
| L37 | https://learn.microsoft.com/en-us/power-platform/admin/manage-dataverse-auditing |
| L38 | https://learn.microsoft.com/en-us/power-platform/admin/capacity-storage |
| L39 | https://learn.microsoft.com/en-us/power-platform/admin/whats-new-storage |
| L40 | https://learn.microsoft.com/en-us/power-platform/admin/powerapps-flow-licensing-faq |
| L41 | https://learn.microsoft.com/en-us/power-platform/admin/configure-relevance-search-organization |
| L42 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/search/overview |
| L43 | https://learn.microsoft.com/en-us/power-apps/maker/data-platform/define-rollup-fields |
| L44 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/specialized-columns |
| L45 | https://learn.microsoft.com/en-us/power-platform/admin/restore-deleted-table-records |
| L46 | https://learn.microsoft.com/en-us/power-platform/admin/dataverse-governance-policies |
| L47 | https://learn.microsoft.com/en-us/dynamics365/fin-ops-core/dev-itpro/data-entities/service-protection-maximizing-api-throughput |
| L48 | https://learn.microsoft.com/en-us/dynamics365/guidance/resources/test-load-tests-scaling |
| L49 | https://learn.microsoft.com/en-us/training/modules/synchronize-external-data-dataverse/ |
| L49b | https://learn.microsoft.com/en-us/power-platform/architecture/reference-architectures/sync-dataverse-data |
| L50 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/data-synchronization |
| L51 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/delete-data-bulk |
| L52 | https://learn.microsoft.com/en-us/power-apps/developer/data-platform/webapi/manage-duplicate-detection-create-update (verified 2026-10-15) |
| L53 | https://learn.microsoft.com/en-us/power-platform/admin/create-users (verified 2026-10-13) |
| L54 | https://learn.microsoft.com/en-us/power-apps/maker/data-platform/data-platform-import-export |
| L55 | https://learn.microsoft.com/en-us/sharepoint/dev/apis/migration-api-overview |

Also read: Microsoft sample repository README referenced from L1, https://github.com/microsoft/PowerApps-Samples/blob/master/dataverse/orgsvc/CSharp-NETCore/BulkOperations/README.md (no measured numbers; elastic batch size 100 recommended; `ExecuteMultiple` cannot exceed 1,000).

### Release plan `[Release plan]`

| Key | URL |
|---|---|
| R1 | https://learn.microsoft.com/en-us/power-platform/release-plan/2026wave1/data-platform/planned-features |

### Microsoft blogs and event pages `[Blog]`

| Key | URL | Note |
|---|---|---|
| B1 | https://devblogs.microsoft.com/powerplatform/build-your-next-application-on-dataverse-now-with-hyperscale-support-for-any-enterprise-data | 2023-12-04, Srikumar Nair. Measurement methods not described |
| B2 | https://www.microsoft.com/en-us/power-platform/blog/power-apps/whats-new-in-power-platform-october-2026-feature-update/ | 2026-11-10. First third of the page read |
| B3 | https://www.microsoft.com/en-us/power-platform/blog/2026/05/05/dataverse-agent-data-platform/ | Read through a search summary |
| B4 | https://news.microsoft.com/events/ignite/2026/book-of-news/ | Read in full |

### Community `[Community]`

| Key | URL | Note |
|---|---|---|
| C1 | https://www.kingswaysoft.com/blog/2023/11/29/Use-Homogeneous-Batch-Operation-Messages-for-Greater-DataverseCRM-Writing-Performance | Vendor blog; read through a search summary |
| C2 | https://nishantrana.me/2023/09/26/using-xmultiple-along-with-user-multiplexing-for-improved-performance-kingswaysoft-ssis-integration-toolkit-dataverse-dynamics-365/ | Practitioner blog; read through a search summary |

### Local files read

- `C:\code_files\spaarke\knowledge\dataverse-sync\README.md`
- `C:\code_files\spaarke\knowledge\sharepoint-embedded\SOURCE.md` and `NOTES.md`
- `C:\code_files\spaarke\knowledge\REFRESH-LOG.md`
- `C:\code_files\spaarke-wt-spaarke-rules-engine-r1\projects\spaarke-rules-engine-r1\design.md` (sections 8.4 and 15.1)
