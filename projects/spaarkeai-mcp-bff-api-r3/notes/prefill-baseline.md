# Pre-fill baseline and queue delay (task 002, spike e)

Measured 2026-12-12 on DEV, read-only (Application Insights REST query API via `az rest`, no setting changed). Feeds NFR-03 (p95 ≤ 15 s, request to filled form, typical file) and plan risk R8. Task 019 reports it to the owner; task 039 measures the Copilot path against it.

## 1. Headline

- **Matter pre-fill today (synchronous Console route): p50 6.9 s, p95 13.6 s (max 13.6 s), n = 10 requests. LOW SAMPLE.** All 10 are small inputs (1–2 files, 1–2 pages each, at most about 7,600 characters). A p95 from 10 requests is the maximum, not a distribution.
- **Project pre-fill: zero requests in 30 days. No baseline exists.** The route `POST /api/workspace/projects/pre-fill` has no telemetry on DEV. `ProjectPreFillService` is the same shape as the matter service, so expect similar numbers, but this is an assumption, not a measurement.
- **sdap-jobs pickup delay (job submitted to handler start): p50 about 1 ms, p95 about 9 ms, max 1.7 s, n = 105 jobs.** Queue delay is not a lever.
- **Gap to 15 s: 1.4 s of headroom at p95 on a small file, before the job hop and polling are added.** The extraction step is the largest and least predictable piece and is measured only on 1–2 page files. A 20-page file is **not measured**. NFR-03 cannot be confirmed from this data; see section 7 for what the owner should decide.

## 2. Telemetry facts

| Item | Value |
|---|---|
| App Insights resource | `spe-insights-dev-67e2xz` (appId `6a76b012-46d9-412f-b4ab-4905658a9559`, resource group `spe-infrastructure-westus2`; matches the runbook) |
| Window queried | 30 days to 2026-12-13 02:30 UTC (data starts 2026-11-13) |
| Pre-fill POST requests found | 10 matter, 0 project; all first seen 2026-12-07 to 2026-12-10 |
| Sampling | None on these rows: every request, dependency, trace and exception row in the window has `itemCount = 1`, and the 10 pre-fill requests carry `microsoft.sample_rate = 100`. The runbook's 25–33 % note does not apply to this resource or window, so the counts are complete, not extrapolated |
| Success | 10 of 10 HTTP 200; 0 failed; 0 with 408/504 |
| Timeout share | **0 % observed, but the signal is blind.** The service returns HTTP 200 with confidence 0 on its 45 s AI timeout (`MatterPreFillService.cs:229`, endpoint description), so a timeout would not show as 504. No request ran longer than 13.6 s, so none reached the 45 s cap. A trace search for timeout text near pre-fill rows returned 0 |

Percentile labelling: every pre-fill percentile below comes from 10 requests, so it is **low sample** (threshold 20). The sdap-jobs numbers (n = 105) are not low sample.

## 3. Request duration (matter route)

Success only (all 10).

| Route | n | p50 | p95 | max |
|---|---|---|---|---|
| `POST /api/workspace/matters/pre-fill` | 10 (low sample) | 6.9 s | 13.6 s | 13.6 s |
| `POST /api/workspace/projects/pre-fill` | 0 | no data | no data | no data |

Individual durations (s): 5.2, 6.1, 6.3, 6.3, 6.9, 7.5, 8.9, 9.8, 10.0, 13.6.

## 4. Extraction vs AI split (matter route)

The split is possible from existing dependency telemetry; no instrumentation was added. In every operation the steps run strictly in sequence: Document Intelligence per file (one file after another, `prebuilt-read`, polled), then a Dataverse action read, then the reference retrieval (embedding, then Azure AI Search), then Dataverse lookups, then one `gpt-4o-mini` chat completion.

| Step | What is summed | p50 | p95 (low sample) |
|---|---|---|---|
| Extraction | `DocumentIntelligenceClient.AnalyzeDocument` (all files in the request) | 3.3 s | 6.4 s |
| Retrieval | `text-embedding-3-large` call plus `SearchClient.Search` over `spaarke-rag-references` | 0.5 s | 4.7 s |
| AI | `gpt-4o-mini` chat completion | 2.1 s | 2.9 s |
| Dataverse | HTTP calls to the Dataverse API (action definition, lookup tables) | 0.7 s | 0.8 s |
| Remainder | request duration minus the four above (auth, cache, parsing, gaps) | 0.2 s | 2.6 s |

Notes. The step percentiles do not add up to the request percentile (each is computed on its own). Extraction is about half the request at p50. Search once took 4.3 s on an otherwise 6.9 s request (one of two outliers; the other request with a slow search also had the slowest total). A Document Intelligence call on a one-page file takes 2.2–4.2 s, which is mostly its submit-and-poll cycle, so the cost is per file, not per page. Dataverse is a steady 0.4–1.0 s.

## 5. sdap-jobs pickup delay (AppOnlyDocumentAnalysis)

Enqueue to handler start, taken as the "submitted to Service Bus queue sdap-jobs (AppOnlyDocumentAnalysis)" trace to the "Processing job … of type AppOnlyDocumentAnalysis" trace of the same job id.

| Measure | Value |
|---|---|
| Jobs paired | 105 (not low sample) |
| p50 / p75 / p90 / p95 | 0.8 ms / 2.3 ms / 4.5 ms / 9.0 ms |
| Max | 1.7 s (one job, 2026-12-10) |
| Over 5 s / over 15 s | 0 / 0 |
| Negative values | 2 (the handler's trace landed before the submitter's trace; the submit log is written after the send returns, so the true delay is at or below these figures) |
| Handler run time for these jobs (job-completed trace) | p50 6.2 s, p95 10.6 s, max 27.2 s, 119 trace rows (the job analyses a document; it is not the pre-fill, which has no job handler yet) |

Reading: the processor is push-based and picks messages up within milliseconds when it is idle. Caveats for NFR-03: the sample is from a lightly loaded DEV (about 105 jobs in 30 days), so queue delay under concurrent load, a cold App Service instance, or a job queued behind a long job (handler p95 10.6 s, max 27.2 s, with the shared `sdap-jobs` queue also carrying RagIndexing, GateDecisionRecord and others) is not measured. The "Processing job" line is logged once per delivery; all 84 recorded in the window were first deliveries (delivery count 1).

## 6. Typical file (NFR-03)

NFR-03 says one DOCX or PDF of about 20 pages or fewer. From the observed requests:

| Observed | Value |
|---|---|
| Files per request | 1 (4 requests) or 2 (6 requests) |
| Types | PDF (7 requests), DOCX plus PDF (2), DOCX (1) |
| Pages per request | 1–2 |
| Extracted text | 151 to 7,570 characters total per request (small; the service truncates at its own character cap) |

Definition proposed for NFR-03: **one PDF or DOCX, up to 20 pages, text-bearing, up to about 10 MB (the per-file limit).** The measured evidence covers only the bottom of that band (1–2 pages, at most about 7,600 characters). The upper band (20 pages, perhaps 40,000+ characters) has **no measurement**. Expect Document Intelligence time to rise with pages and the embedding, retrieval and chat steps to rise with text length (the text is also what is sent to `text-embedding-3-large` and the chat model). Do not extrapolate a number from this data. The remedy is a timed run with a known 20-page file on DEV, run by the owner or in task 039 (see section 7, option A).

## 7. Gap to 15 s and levers

Budget view for the Copilot path (request to filled form):

| Component | Baseline (small file) | Note |
|---|---|---|
| Pre-fill work (extraction, retrieval, AI) | p95 13.6 s (low sample) | The 10 requests above |
| Queue hop (new, task 021 onward) | p95 about 0.01 s on idle DEV | Not measured under load |
| Staging the upload and the draft cache write (new) | not measured | Redis calls in the trace cost about 1–2 ms each |
| Widget polling interval (new) | not measured | Adds up to one interval to the wait; at a 2 s poll the expected cost is about 1 s |
| **Total at p95, small file** | **about 14.6 s** | **Headroom of about 0.4 s to 15 s, with the two largest unknowns (20-page file, polling) still open** |

The baseline p95 alone (13.6 s) does not exceed 15 s, so the second escalation trigger did not fire. It is close, and low sample. For a 20-page file the 15 s goal is **likely missed without a lever**; this is an inference from the step structure, not a measurement.

Levers, with owners (this project proposes no code change):

| Lever | Saves (estimate from the traces) | Owner |
|---|---|---|
| Extract files in parallel instead of one after another (`MatterPreFillService.cs:289` loop; Document Intelligence calls run sequentially) | Up to about half of extraction on two-file requests (p50 3.3 s) | consolidation-r1 (service); this project calls it |
| Cut the input sent on (truncate or summarise extracted text before embedding, retrieval and the chat call; lower the `maxTextChars` cap) | Embedding, search and chat time on long files | consolidation-r1 (service and Binding); the cap value is a decision for the owner |
| Reference retrieval: skip it for pre-fill or cache per tenant (the ReferenceResultCache already exists and missed in the sampled run); fix the 4 s Azure AI Search outliers | 0.5 s p50, up to 4.7 s at p95 | consolidation-r1 |
| Model deployment: `gpt-4o-mini` is already the small model, so the gain is mostly from a faster or provisioned deployment, not a smaller one | At most about 1 s | consolidation-r1 (Binding) with the owner (deployment) |
| Use the text-first path for native DOCX (read the DOCX text directly rather than send it through Document Intelligence) | About 2–4 s per DOCX | consolidation-r1 |
| Queue delay | about 0 | Not a lever; keep the job on `sdap-jobs` as designed (task 021) |
| Poll interval and progress indicator | Up to about 1 s at a 2 s poll | This project (widget, task 029 onward) |
| Keep job and API instances warm (a cold start would add to pickup) | Unknown | Platform/ops, only if the load test shows it |

## 8. What the owner should decide before Phase 1 commits to NFR-03

The data supports "pre-fill takes 5–14 s for a 1–2 page file today", and no more. Options:

- **A (recommended).** Run 3 to 5 timed runs on DEV with a known 20-page PDF and a known 20-page DOCX before 039, or put that measurement in task 019's exit, then confirm or relax NFR-03 (for example "p95 ≤ 15 s for files up to 5 pages; progress indicator and a longer ceiling above that").
- **B.** Confirm NFR-03 now as a goal and treat the parallel-extraction and input-cut levers as the plan to reach it, measured in 039 on the Copilot path.
- **C.** Ask consolidation-r1 to apply the parallel-extraction lever first, then re-measure.

Gaps in this baseline: (1) 20-page files are not measured; (2) the project route has no traffic and no baseline; (3) 10 requests make every pre-fill percentile low sample; (4) queue delay under load and polling are not measured; (5) telemetry after 08:52 on 2026-12-12 was not affected here (the 10 requests are from 2026-12-07 to 2026-12-10).

## 9. KQL used (every number above)

Run against appId `6a76b012-46d9-412f-b4ab-4905658a9559` with a 30-day timespan:

```
az rest --method post --resource https://api.applicationinsights.io \
  --url https://api.applicationinsights.io/v1/apps/<appId>/query \
  --body '{"query":"<KQL>","timespan":"P30D"}'
```

(The `az monitor app-insights` extension was not installed, and installing extensions is outside this task, so the REST query API was used. Both are read-only.)

**Q1. Existence, counts, codes, sampling.**
```
requests | where timestamp > ago(30d) | where url has "pre-fill"
| summarize n=count(), si=avg(itemCount), mn=min(timestamp), mx=max(timestamp) by name, resultCode
```
Project route: `requests | where timestamp > ago(30d) and url has "projects/pre-fill" | count` returned 0. Sampling across all tables: `union requests, dependencies, traces, exceptions | summarize minItem=min(itemCount), maxItem=max(itemCount) by itemType` returned 1 and 1 for each type. Failures: `requests | where name has "pre-fill" | summarize n=count(), fail=countif(success==false), c504=countif(resultCode in ("504","408")) by name`.

**Q2. Per-request detail (durations, files, characters, pages, extraction/retrieval/AI/Dataverse).**
```
let ops = requests | where timestamp > ago(30d) and url has "matters/pre-fill" and name startswith "POST" | project operation_Id, rd=duration;
let fc = traces | where timestamp > ago(30d) and message startswith "Matter AI pre-fill request received" | project operation_Id, files=toint(extract("FileCount=([0-9]+)", 1, message));
let tc = traces | where timestamp > ago(30d) and message startswith "Text extraction complete" | project operation_Id, chars=toint(extract("TotalChars=([0-9]+)", 1, message));
let pg = traces | where timestamp > ago(30d) and message has "using Document Intelligence (" | extend p=toint(extract("\\(([0-9]+) pages", 1, message)) | summarize pages=sum(p), ext=make_set(extract("a (\\.[a-z]+) file", 1, message)) by operation_Id;
let d = dependencies | where timestamp > ago(30d) | summarize di=sumif(duration, type has "InProc" and name == "DocumentIntelligenceClient.AnalyzeDocument"), embed=sumif(duration, name has "embeddings"), srch=sumif(duration, name == "SearchClient.Search"), chat=sumif(duration, name has "chat/completions"), dv=sumif(duration, target has "crm" and type == "HTTP") by operation_Id;
ops | join kind=leftouter fc on operation_Id | join kind=leftouter tc on operation_Id | join kind=leftouter pg on operation_Id | join kind=leftouter d on operation_Id
| project rd, files, chars, pages, ext, di, embed, srch, chat, dv
```

**Q3. Percentiles (sections 3 and 4).**
```
let ops = requests | where timestamp > ago(30d) and url has "matters/pre-fill" and name startswith "POST" | project operation_Id, rd=duration;
let d = dependencies | where timestamp > ago(30d) | summarize di=sumif(duration, type has "InProc" and name == "DocumentIntelligenceClient.AnalyzeDocument"), emb=sumif(duration, name has "embeddings"), srch=sumif(duration, name == "SearchClient.Search"), chat=sumif(duration, name has "chat/completions"), dv=sumif(duration, target has "crm" and type == "HTTP") by operation_Id;
ops | join kind=inner d on operation_Id | extend ret=emb+srch, other=rd-di-emb-srch-chat-dv
| summarize n=count(), rd50=percentile(rd,50)/1000, rd95=percentile(rd,95)/1000, rdmax=max(rd)/1000, di50=percentile(di,50)/1000, di95=percentile(di,95)/1000, ret50=percentile(ret,50)/1000, ret95=percentile(ret,95)/1000, chat50=percentile(chat,50)/1000, chat95=percentile(chat,95)/1000, dv50=percentile(dv,50)/1000, dv95=percentile(dv,95)/1000, oth50=percentile(other,50)/1000, oth95=percentile(other,95)/1000
```

**Q4. Step order inside one operation** (confirms the sequence): `dependencies | where operation_Id == "<one pre-fill operation id>" | project timestamp, type, target, name, duration | order by timestamp asc` (output not reproduced; it contains file names in neighbouring traces, which this note leaves out).

**Q5. sdap-jobs pickup delay (section 5).**
```
let sub = traces | where timestamp > ago(30d) and message has "submitted to Service Bus queue sdap-jobs" and message has "(AppOnlyDocumentAnalysis)" | summarize st=min(timestamp) by jid=extract("Job ([0-9a-f-]{36})", 1, message);
let pr = traces | where timestamp > ago(30d) and message has "Processing job" and message has "of type AppOnlyDocumentAnalysis" | summarize pt=min(timestamp) by jid=extract("job ([0-9a-f-]{36})", 1, message);
sub | join kind=inner pr on jid | extend delay=(pt-st)/1s
| summarize n=count(), p50=percentile(delay,50), p75=percentile(delay,75), p90=percentile(delay,90), p95=percentile(delay,95), mx=max(delay), neg=countif(delay<0), gt1=countif(delay>1), gt5=countif(delay>5), gt15=countif(delay>15)
```
Handler run time: the `completed successfully in <n>ms` trace joined to the same job ids, `percentile(ms/1000, 50|95)`.

## 10. Source references

`MatterPreFillService.cs` (sequential file loop at :289, 45 s cap at :229); `WorkspaceMatterEndpoints.cs` (route, rate limit `ai-stream` 10 requests per minute per user); `ServiceBusJobProcessor.cs` (the "Processing job" and "completed successfully" log lines used in Q5); `docs/guides/SPAARKE-COPILOT-CONNECTOR-RUNBOOK.md` (App Insights resource name).

## 11. Record pre-fill on DEV, 2026-12-24 to 2026-12-30 (task 039)

Job time (`ElapsedMs` in the job's own log line), 15 runs, all `Done` with 4 fields. The form asks every 2 s, so the user sees the result up to about 2.4 s later.

| Runs | n | Slowest | p95 (nearest rank) | Against 15 s |
|---|---|---|---|---|
| One file, 37-39 KB (three of them 20 pages) | 9 | 12.4 s | 12.4 s | met |
| 5 files, 30.9 MB, one at a time | 2 | 20.7 s | - | missed by 5.7 s |
| All 11 runs above | 11 | 20.7 s | 20.7 s | missed by 5.7 s |
| 5 files, 30.9 MB, four at once | 4 | 39.3 s | - | missed by 24.3 s |

With 9 and 11 runs the p95 is simply the slowest run. All are inside the form's 55 s wait.

```
traces | where message startswith 'RecordPrefill job' and message has 'finished'
| project timestamp, customDimensions.Stage, customDimensions.FileCount, customDimensions.TotalBytes, customDimensions.FieldCount, customDimensions.ElapsedMs
```
