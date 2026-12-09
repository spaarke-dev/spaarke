# bff-performance-r1 — dev baseline after candidate 66 (2026-12)

> **Status: COMPLETE (2026-12-09, §8).** Was PARTIAL: Candidate 66 is confirmed live on dev and the 7-day route baseline is recorded. **No Create Matter Finish has run on dev since the deploy**, so the Finish wall time, per-call server times, send stage breakdown and sender-creation count are **pending the owner's Finish runs** (hand steps in §5, ready-to-run queries in §6). Nothing here was measured against the pre-candidate-66 build.
> Measured read-only from dev App Insights on 2026-12-08, 17:52Z. Behaviour and timings only.
>
> **Build update (2026-12-08, late):** uac-r2 deployed **candidate 69** (`87838be08e` = live `4db44d0870` + master `e5c2fe84e9`) to dev with GATE PASS. Compared with candidate 66 it changes the send path (`CommunicationService.cs` +122/−, the email filing mirror and alignment job) and `RecordCreationService.Mapping.cs`. The owner's Finish runs will therefore measure candidate 69; record that build in §5's results, and task 041 compares against the same build line. The 7-day route table below is unaffected.

## 1. Which build is live (read-only evidence)

| Check | Result |
|---|---|
| Latest App Service deployment (Kudu `GET /api/deployments`, App Service `spaarke-bff-dev`) | One `OneDeploy`, received 2026-12-08 03:00:46Z, finished **03:00:52Z**. The one before it is 2026-12-07 05:36Z (before the create-latency fix merged), so no later deployment has replaced it. |
| Process restart after that deploy (App Insights trace `Application started`, query Q1) | 2026-12-08 **03:01:18Z**. Earlier starts: 12-07 05:36Z, 06:14Z, 14:16Z. |
| Assembly times on the site (Kudu `GET /api/vfs/site/wwwroot/`) | `Spaarke.Core.dll` and `Spaarke.Dataverse.dll` 21:41:32, `Sprk.Bff.Api.dll` 21:59:46 on 12-07. These are Eastern local build times that Kudu labels as `+00:00` (the zip keeps local times), i.e. 02:41Z and 02:59Z on 12-08. Candidate 66 (`5e9f2c610c`) was committed 2026-12-07 21:41:13 Eastern (02:41Z), so the build and the deploy line up with it. |
| Commit order | create-latency fix `8489a2081b` merged 12-07 17:19 Eastern; sender cache `3c611e76a2` merged 12-07 15:52 Eastern; both are before the candidate commit, which merges live `b841ac0897` with master `84a331bb24`. |
| Owner-side record | `projects/field-mapping-server-write-path-r1/current-task.md` states "Candidate 66 (5e9f2c610c) LIVE + GATE PASS (uac-r2)". |

Verdict: the build deployed at 03:00:52Z is the candidate-66 build, by timing, restart and the other project's record. The deploy finished at 03:00:52Z, later than the "about 02:48Z" in the task brief. The assembly contents were not hash-compared with the candidate-66 package (that needs a file download, not done). The App Service reports one role instance and no `application_Version`, so the version cannot be read from telemetry.

Gap: a read-only check of the assembly's version string is not available; the confirmation above is by deploy record and timing.

## 2. Finish measurements (post candidate 66)

| Run | Status |
|---|---|
| Create Matter Finish, two files + email, **without** wizard files attached to the email | **Done 2026-12-09 on candidate 69: 43.8 s (MAT-000122), §8.** |
| Create Matter Finish, two files + email **with** the wizard files attached | **Done 2026-12-09 on candidate 69: 36.1 s (MAT-000123), §8.** |

Requests since the deploy (03:01Z to 17:52Z, 2026-12-08) for the Finish routes `POST /api/v1/child-records/*`, `PUT /api/obo/records/*/files/*`, `POST /api/v1/documents/{id}/file`, `POST /api/ai/rag/index-file`, `POST /api/communications/send`: **none** (query Q4). Nothing was created on dev by this task.

### 2.1 Reference only: the pre-deploy Finish (assessment §2, MAT-000120, 2026-12-07 17:07:37Z, old build)

Not a baseline. Kept so the post-deploy run can be read against it: about 51 s wall; create 8,963 ms; send 19,197 ms (response could return at about 4,100 ms); two `rag/index-file` calls 4,303 + 3,929 ms; 4 new Service Bus senders at about 270 ms each. `field-mapping-server-write-path-r1` has not yet re-timed the create on dev after candidate 66 (its notes still list it as waiting for the owner's go), so there is no figure to reuse.

## 3. Sender creation count

"Creating a ServiceBusSender" log lines (query Q5, last 7 days): **15, all on 2026-12-07** (14:27Z to 17:08Z, on the old build); **0 since the 03:01Z restart**. Zero is not yet a result: no send or enqueue-heavy path has run since the restart. After the owner's Finish, expect at most one line per queue (`sdap-jobs`, `sprk-membership-changes`) for the whole run, and none when the instance already cached them.

## 4. 7-day route statistics (dev, 2026-12-01 18:00Z to 2026-12-08 17:52Z; query Q2)

The week is mostly the build before candidate 66. Candidate 66 changes the create path and the sender cache, not these routes, so the table is the starting point for P4 (poll back-off) and P8.

| # | Route | Calls | p50 ms | p95 ms | Server-min | Assessment (12-07) calls / p50 / p95 / min |
|---:|---|---:|---:|---:|---:|---|
| 1 | `GET /api/communications/by-regarding/{entityType}/{id:guid}` | **21,856** | 534 | 863 | **195.4** | 23,561 / 525 / 851 / 208.5 |
| 2 | `GET /api/v1/external/notifications` | 1,624 | 2,213 | 4,002 | 70.1 | 1,627 / 2,215 / 4,028 / 70.4 |
| 3 | `POST /mcp/legal-operations/` | 1,160 | 3 | 5,221 | 42.9 | 984 / 3 / 6,547 / 40.9 |
| 4 | `GET /api/v1/external/{root}/{id:guid}/messages` | 90 | 1,553 | 3,978 | 4.8 | not in the earlier table |
| 5 | `GET /api/v1/records/{table}/{id:guid}/family` | 18 | 9,389 | 24,544 | 2.9 | 18 / 9,389 / 24,544 / 2.9 |

`by-regarding` is about 3 times the next route and about 195 of the roughly 330 server-minutes in the top ten. By day (query Q3): 12-01 322 calls (partial day) / 3.3 min; 12-02 2,910 / 27.4; 12-03 4,470 / 42.3; 12-04 2,261 / 16.3; 12-05 3,481 / 21.5; 12-06 5,911 / 48.2; 12-07 3,214 / 36.2; 12-08 (to 17:52Z) 31 / 0.2. Since the 03:01Z restart only: 14 calls, p50 338 ms, p95 1,800 ms (query Q6).

Notes on the comparison: the 7-day window moved, so counts differ by what was used on each day; per-call p50 and p95 are stable (525 to 534 ms, 851 to 863 ms). Route names now carry the `:guid` constraint in the telemetry name. Later tasks measure the same routes over a like-for-like window.

## 5. Owner hand steps (the pending rows)

Run on dev, in a Console or Matter Management session, a few minutes apart. Record the **UTC start time** (a clock or the browser console) and the **matter number** for each run.

1. **Run A (without attachments):** open Create Matter, fill the minimum fields, add the same two small files used for MAT-000120, add a recipient so the email is sent, leave the wizard files **not** attached to the email, click Finish. Note the time the click happened, the time the success view appeared, and the matter number.
2. **Run B (with attachments):** the same again, this time keep both wizard files as attachments of the email.
3. Give the coordinating session the two timestamps and matter numbers (or paste them into this task's notes); then run §6 with those windows (from the click time to two minutes after the success view) and fill §2.
4. Optional but useful: hold the browser Network panel open during each run and save the HAR path, for the client-side time outside the BFF trace (the assessment found about 3 s).

Both runs create matters and documents on dev and send two emails; they are the owner's call. Test records can be deleted afterwards under the existing test-artifact rule.

## 6. Queries used (all read-only; PowerShell; single-quoted KQL; `--offset` set)

Common call shape, from PowerShell (the quote pitfall: inside single-quoted KQL write string literals with `''`; double quotes inside are stripped by `az.cmd`):

```powershell
az monitor app-insights query --app 6a76b012-46d9-412f-b4ab-4905658a9559 --offset 7d --analytics-query '<KQL>' -o json
```

Component: the App Insights of `spaarke-bff-dev` (resource group `rg-spaarke-dev`), ApplicationId `6a76b012-46d9-412f-b4ab-4905658a9559`. A column named `first` breaks a query (`BadArgumentError`); use `tmin`.

Run, with their windows:

| Id | Window | KQL |
|---|---|---|
| Q1 | 2026-12-07 00:00Z onward, `--offset 3d` | `traces \| where timestamp > datetime(2026-12-07T00:00:00Z) \| where message has 'MembershipJunctionUpdaterHost starting' or message has 'Application started' or message has 'Hosting environment' \| project timestamp, message \| order by timestamp asc` |
| Q1b | same | `requests \| where timestamp > datetime(2026-12-07T00:00:00Z) \| summarize n=count(), tmin=min(timestamp), tmax=max(timestamp) by application_Version, cloud_RoleInstance \| order by tmin asc` (one instance, empty `application_Version`) |
| Q2 | last 7 d, `--offset 7d`, run 2026-12-08 17:52Z | `requests \| where timestamp > ago(7d) \| summarize calls=count(), p50=round(percentile(duration,50),0), p95=round(percentile(duration,95),0), servermin=round(sum(duration)/60000,1) by name \| order by servermin desc \| take 10` |
| Q3 | last 7 d | `requests \| where timestamp > ago(7d) \| where name has 'by-regarding' \| summarize calls=count(), servermin=round(sum(duration)/60000,1), p50=round(percentile(duration,50),0), p95=round(percentile(duration,95),0) by day=bin(timestamp,1d) \| order by day asc` |
| Q4 | 2026-12-08 03:01Z to now, `--offset 1d` | `requests \| where timestamp > datetime(2026-12-08T03:01:00Z) \| where name has 'child-records' or name has '/files/' or name has 'documents/{id}/file' or name has 'rag/index-file' or name has 'communications/send' or name has 'analyze' \| project timestamp, name, duration, resultCode, operation_Id \| order by timestamp asc` (0 rows) |
| Q5 | last 7 d | `traces \| where timestamp > ago(7d) \| where message has 'Creating a ServiceBusSender' \| summarize n=count(), tmin=min(timestamp), tmax=max(timestamp) by bin(timestamp,1d) \| order by timestamp asc` |
| Q6 | 2026-12-08 03:01Z to now | `requests \| where timestamp > datetime(2026-12-08T03:01:00Z) \| summarize n=count(), p50=percentile(duration,50), p95=percentile(duration,95), mins=sum(duration)/60000 by name \| order by mins desc \| take 12` |

Deploy evidence used Kudu `GET https://spaarke-bff-dev.scm.azurewebsites.net/api/deployments` and `GET .../api/vfs/site/wwwroot/` with a management-plane token (read-only GETs).

To run after the owner's Finish (replace `FROM` and `TO` with the UTC window from §5). F1 and F4 were checked against the 2026-12-07 17:07:30 to 17:08:40Z window and reproduce the assessment §2 table (create 8,963 ms, send 19,197 ms); F2 and F3 were syntax-checked only (empty set for a dummy id); F5 is unchecked (its trace wording is a guess, adjust after task 020):

| Id | Purpose | KQL |
|---|---|---|
| F1 | Per-call server times for the Finish, input order | `requests \| where timestamp between (datetime(FROM) .. datetime(TO)) \| where name !has 'by-regarding' and name !has 'healthz' and name !has 'notifications' and name !has 'mcp' \| project timestamp, name, duration, resultCode, operation_Id \| order by timestamp asc` |
| F2 | Send stage breakdown: take the `operation_Id` of the `POST /api/communications/send` row from F1 | `union requests, dependencies, traces \| where operation_Id == 'OPERATION_ID' \| project timestamp, itemType, what=coalesce(name, message), duration, resultCode \| order by timestamp asc` |
| F3 | Same breakdown per other Finish call (create, documents, attach, index-file) | the F2 query with that call's `operation_Id` |
| F4 | Sender creations per Finish | `traces \| where timestamp between (datetime(FROM) .. datetime(TO)) \| where message has 'Creating a ServiceBusSender' \| project timestamp, message \| order by timestamp asc` (count the rows; the entity name is in the message; on the old-build Finish of 12-07 17:07:30 to 17:08:40Z it returned 9 rows) |
| F5 | Queued work after the send (tail running as a job, if task 020 has landed) | `traces \| where timestamp between (datetime(FROM) .. datetime(TO_PLUS_2_MIN)) \| where message has 'PostSend' or message has 'RagIndexing' \| project timestamp, message \| order by timestamp asc` |

Wall time is the interval from the first Finish request to the success view (owner timestamps), with the BFF-side first-request-to-last-response from F1 beside it.

## 7. Deltas against the assessment

Only what is measured so far: the route table (§4) is within a few percent of the assessment; `by-regarding` stays the top route at about 195 server-min per 7 days. Create, send and index-file deltas wait for §2.

## 8. Finish runs on dev, 2026-12-09 (candidate 69, run by the coordinator in the browser pane with the owner's OK)

Both runs: Create Matter from the Matters list, no association, two small generated text PDFs (~1 KB each), AI pre-fill
accepted, Matter Type Commercial / Practice Area Commercial Transactions, "Send Notification Email" from the Spaarke shared
mailbox to the owner's own dev mailbox only. Times are client-side (wizard iframe Resource Timing, relative to the scripted
Finish click). Test records: names start "TEST perf-baseline 2026-12-09"; deletable under the test-artifact rule.

### Run A: wizard files NOT attached to the email — MAT-000122 (sprk_matter af689113-…)

Click 2026-12-09T16:06:49.403Z; "Matter created!" at ~43.8 s (last response end 43,799 ms).

| Start ms | End ms | Duration ms | Call |
|---:|---:|---:|---|
| 1 | 168 | 167 | Dataverse metadata (sprk_matter relationships) |
| 170 | 4,148 | 3,979 | `POST /api/v1/child-records/sprk_matter` |
| 4,150 | 6,105 | 1,955 | `PUT /api/obo/records/sprk_matter/{id}/files/…agreement.pdf` |
| 6,106 | 7,282 | 1,176 | `PUT /api/obo/records/sprk_matter/{id}/files/…sow.pdf` |
| 7,284 | 7,385 | 101 | Dataverse metadata (sprk_document relationships) |
| 7,387 | 10,469 | 3,082 | `POST /api/v1/child-records/sprk_document` |
| 10,470 | 13,421 | 2,951 | `POST /api/v1/documents/{id}/file` |
| 13,422 | 15,701 | 2,279 | `POST /api/v1/child-records/sprk_document` |
| 15,703 | 17,062 | 1,359 | `POST /api/v1/documents/{id}/file` |
| 17,063 | 17,439 | 375 | `POST /api/documents/{id}/analyze` |
| 17,440 | 17,789 | 349 | `POST /api/documents/{id}/analyze` |
| 17,789 | 22,286 | 4,497 | `POST /api/ai/rag/index-file` |
| 22,288 | 26,074 | 3,786 | `POST /api/ai/rag/index-file` |
| 26,076 | 43,799 | 17,723 | `POST /api/communications/send` |

Every call is sequential. Index-file 8.3 s and the send 17.7 s are ~59 % of the wall time.

### Run B: both wizard files attached to the email — MAT-000123 (sprk_matter 8ed0ac30-…)

Click 2026-12-09T16:09:32.685Z; "Matter created!" at ~36.1 s (last response end 36,094 ms).

| Start ms | End ms | Duration ms | Call |
|---:|---:|---:|---|
| 1 | 98 | 98 | Dataverse metadata (sprk_matter relationships) |
| 100 | 2,265 | 2,165 | `POST /api/v1/child-records/sprk_matter` |
| 2,266 | 3,493 | 1,227 | `PUT /api/obo/records/sprk_matter/{id}/files/…agreement.pdf` |
| 3,494 | 4,947 | 1,453 | `PUT /api/obo/records/sprk_matter/{id}/files/…sow.pdf` |
| 4,948 | 5,047 | 98 | Dataverse metadata (sprk_document relationships) |
| 5,048 | 7,107 | 2,059 | `POST /api/v1/child-records/sprk_document` |
| 7,108 | 8,615 | 1,507 | `POST /api/v1/documents/{id}/file` |
| 8,616 | 10,444 | 1,828 | `POST /api/v1/child-records/sprk_document` |
| 10,445 | 12,011 | 1,566 | `POST /api/v1/documents/{id}/file` |
| 12,012 | 12,347 | 335 | `POST /api/documents/{id}/analyze` |
| 12,348 | 12,711 | 362 | `POST /api/documents/{id}/analyze` |
| 12,712 | 16,786 | 4,074 | `POST /api/ai/rag/index-file` |
| 16,787 | 20,480 | 3,694 | `POST /api/ai/rag/index-file` |
| 20,482 | 36,094 | 15,612 | `POST /api/communications/send` |

Run B ran ~3 minutes after Run A; its create and uploads were faster (warm instance), the send and index-file about
the same. Both runs are far above the targets (≤ 15 s; ≤ 20 s with attachments). Server-side breakdown: §8.1.

### 8.1 Server side (App Insights, queries F1/F2/F4 over 16:06:45Z–16:12:30Z)

Server durations (ms) for the same calls, Run A / Run B: create matter 3,625 / 1,933; two file PUTs 1,774 + 997 /
1,048 + 1,273; create document 2,909 + 2,188 / 1,960 + 1,733; attach file 2,149 + 1,182 / 1,324 + 1,386; analyze 195 + 153
/ 157 + 186 (202 Accepted); **index-file 4,324 + 3,693 / 3,984 + 3,602**; **send 17,542 / 15,524**. Client minus server per
call is ~150–350 ms (network + CORS preflight; every call has an `OPTIONS` first).

Inside the send (operation ids `24dd5307…` / `06d85e81…`):

| | Run A | Run B |
|---|---:|---:|
| Graph `sendMail` (202) starts at | 1,525 ms | 2,685 ms (after 6 attachment downloads from SPE) |
| Request ends at | 17,542 ms | 15,524 ms |
| Time after the mail left (post-send tail held in the request) | ~15.8 s | ~12.6 s |
| Dataverse calls / summed ms | 79 / 8,684 | 116 / 10,850 |
| OpenAI calls / ms (enrichment) | 2 / 3,904 | 2 / 1,534 |
| Graph calls / ms | 5 / 883 | 10 / 1,532 |
| `.eml` archive PUT to SPE starts at | 7,643 ms | 6,716 ms |

Dataverse calls run steadily through the whole request (8–22 per 2 s bucket), i.e. the archive, enrichment, participant
index and arrived steps run in the request after the mail has gone. That is the P1/FR-01 target (task 021 queues it).

Service Bus sender creations (F4): **2** in the whole window (`sdap-jobs`, `sprk-membership-changes`, both at 16:06:52Z on
Run A's first call); **0** in Run B. The candidate-66 sender cache works (old build: 9 per Finish).

Queued work seen (F5): one `RagIndexing` job per run, submitted by the send's archive (`.eml` document), processed at once.
The wizard's two index-file calls run inline in the request (task 030/031 replace them with the attach-endpoint job).

**Baseline for task 041 (same build line, candidate 69):** Finish wall 43.8 s (A, no attachments) and 36.1 s (B, with
attachments); send 17.5 / 15.5 s server; index-file 8.0 / 7.6 s server for two files; everything sequential.
