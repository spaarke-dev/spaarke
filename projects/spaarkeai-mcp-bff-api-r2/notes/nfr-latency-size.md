# NFR-01 latency and NFR-02 result size — task 042

Measured 2026-12-04 (latency query run 2026-12-05 about 04:15Z). Spec NFR-01, NFR-02, FR-14. Method: D-042-method in `notes/decisions.md` (owner, 2026-12-04): latency from dev logs, size in-process. Nothing was written on dev and no token, claim, email address, email content or query text appears here.

## Method

- **Latency (dev logs).** Dev App Insights (appId `6a76b012-46d9-412f-b4ab-4905658a9559`), `traces` since 2026-12-02T00:00Z, from the per-call line at `Decisions/DecisionToolCall.cs:95`: `MCP tool {ToolName} completed: outcome {Outcome}, {RowCount} rows, {ElapsedMs} ms, correlation {CorrelationId}.` These are the real Copilot calls of routing run C, the hand checks and the 2026-12-04 checks. The test user was not driven: there are no 50-call runs, so **call counts are small and p95 is weak**. With n ≤ 20, p95 is the second-largest call or the max; with n ≤ 3 it equals the max. The query ran from PowerShell (`az monitor app-insights query --offset P3D`; Git Bash breaks az.cmd quoting).
- **Cross-check of the logs.** The MCP SDK's own line (`"<tool>" completed. IsError = ...`) gives exactly the same per-tool count as the Spaarke line for all 21 tools that have rows, and `itemCount` is 1 on all 5.4 million traces in the window (no sampling). So the two sources agree; neither carries elapsed time except the Spaarke line.
- **Size (in process).** `dotnet tests/integration/Mcp.Conformance.Host/bin/Release/net10.0/Mcp.Conformance.Host.dll --measure` (build: `dotnet build tests/integration/Mcp.Conformance.Host -c Release`). Size = UTF-8 bytes of the `tools/call` result. **wire** = a real call over the production MCP route (real JwtBearer, rate limiter, A10 filter, SDK transport, tool) over the module-boundary doubles of the existing contract tests (`SearchToolsHost`, `TaskToolsHost`, `DocumentToolsWorld`, `ListPlaybooksHost`, `BriefingProgramHostFactory`, `DecisionToolsTestHost`). **builder** = the tool's own internal result builder (`ResultOf`, `StatusResult`, ...) called with a maximum-size input and serialised with `McpJsonUtilities.DefaultOptions`, which is how the tool's xUnit size test measures it, for tools whose host is heavy. The code is `tests/integration/regression/Mcp/McpSizeMeasurement.cs` (in the test assembly because the tool classes are internal to the BFF), called from `MeasureMode.cs`. Commit `bc3ac5a913`.

## Dev builds

| SHA | Notes |
|---|---|
| `8bd9d9aa4f` | Live on dev 2026-12-03 (D1 description fixes, #3616; footer check PASS 23:57:59Z). |
| `2c7a4879e3` | Live 2026-12-04 (#3649 check about 17:35Z). |
| `82100e5dfb` | Live since **2026-12-04 21:27:49Z** (= `2c7a4879e3` + master `93627bc134`: #3681, #3668, #3648, #3679). |

**Caveat the log cannot resolve.** The log lines carry no build SHA (the only role instance id is constant), and `notes/routing-eval-summary.md` says run C's calls on 2026-12-03 ran on `c2bcac4773` (until about 16:47Z) and `f4fb293635` (from about 16:55Z), not on the three SHAs above; 2026-12-02 calls ran on still earlier builds. So the table below mixes builds. Only the split for `spaarke_search_documents` at 21:27:49Z is a build boundary I can state.

## Latency table (dev logs)

Classes: **read** ≤ 3 s, **search** ≤ 5 s, **start** ≤ 5 s, **send** ≤ 15 s (D-040-3: up to 5 min, exempt from FR-14's 30 s rule), every tool < 30 s. The spec names no class for the writes `spaarke_complete_decision`, `spaarke_create_task`, `spaarke_complete_task` and no class for `spaarke_compose_email` (it opens a widget; I treated it as a read). For the unnamed writes only the 30 s bound is binding; the 3 s read figure is shown for reference. p50 and p95 are `percentile()` over the logged calls; ms are `(long)TotalMilliseconds`.

| Tool | Class (bound) | Calls | p50 ms | p95 ms | max ms | Breach? |
|---|---|---|---|---|---|---|
| `spaarke_show_decisions` | read (3,000) | 8 | 1,449 | 2,866 | 2,866 | no |
| `spaarke_list_decision_page` | read (3,000) | 9 | 931 | 2,918 | 2,918 | no (82 ms headroom) |
| `spaarke_get_decision_plan` | read (3,000) | 1 | 2,977 | 2,977 | 2,977 | no (23 ms headroom, n=1) |
| `spaarke_search_decision_lookup` | search (5,000) | 2 | 443 | 713 | 713 | no |
| `spaarke_complete_decision` | write, none named (30 s) | 2 | 8,487 | 16,635 | 16,635 | no for 30 s; over the 3 s reference |
| `spaarke_get_briefing` | read (3,000) | 6 | 3,697 | 16,138 | 16,138 | **yes** — all 6 calls took 3.3 s or more (3,306; 3,628; 3,697; 4,852; 6,132; 16,138) |
| `spaarke_get_portfolio` | read (3,000) | 3 | 2 | 731 | 731 | no |
| `spaarke_find_records` | search (5,000) | 26 | 392 | 1,474 | 1,743 | no |
| `spaarke_search_documents` | search (5,000) | 7 | 9,299 | 15,902 | 15,902 | **yes** (see below) |
| `spaarke_list_documents` | read (3,000) | 20 | 465 | 672 | 708 | no |
| `spaarke_get_document` | read (3,000) | 7 | 1,917 | 2,404 | 2,404 | no |
| `spaarke_get_matter_finance` | read (3,000) | 7 | 470 | 677 | 677 | no (all 7 are the not-found outcome, below) |
| `spaarke_get_matter_summary` | read (3,000) | 0 | — | — | — | **no data** |
| `spaarke_list_playbooks` | read (3,000) | 11 | 645 | 1,167 | 1,167 | no |
| `spaarke_run_playbook` | start (5,000) | 2 | 6,259 | 6,541 | 6,541 | **yes** (n=2: 6,259 and 6,541) |
| `spaarke_get_playbook_run` | read (3,000) | 5 | 0 | 0 | 0 | no (0 ms is real, below) |
| `spaarke_get_playbook_run_results` | read (3,000) | 3 | 370 | 1,297 | 1,297 | no |
| `spaarke_start_analysis` | start (5,000) | 3 | 3,146 | 3,364 | 3,364 | no |
| `spaarke_get_analysis` | read (3,000) | 3 | 235 | 380 | 380 | no |
| `spaarke_list_tasks` | read (3,000) | 0 | — | — | — | **no data** |
| `spaarke_get_task` | read (3,000) | 2 | 282 | 531 | 531 | no |
| `spaarke_create_task` | write, none named (30 s) | 0 | — | — | — | **no data** |
| `spaarke_complete_task` | write, none named (30 s) | 0 | — | — | — | **no data** |
| `spaarke_compose_email` | read (3,000) | 5 | 265 | 572 | 572 | no |
| `spaarke_send_email` | send (15,000; D-040-3 ceiling 5 min) | 2 | 15,694 | 15,772 | 15,772 | **yes against the 15 s p95**, 772 ms over (n=2); well inside the D-040-3 5 min ceiling |

**Every tool is under 30 s** (largest 16,635 ms), so FR-14's latency acceptance holds on this evidence, with the n caveat above.

### (a) Tools with no rows: `list_tasks`, `create_task`, `complete_task`, `get_matter_summary`

All four use the same `DecisionToolCall.LogAroundAsync` (or, for the matter summary, its own `GetMatterSummaryTool.cs:211-223` try/finally calling `DecisionToolCall.LogCompleted`), so a call cannot skip the line. The window also has **no** SDK `"<tool>" completed` line and no mention of the four names anywhere in `traces` (the only hits are the unrelated `Create_Task_From_Email` completion schema). The two logs agree on every other tool, so this is not the F4 undercount: the tools **were not called** on dev in the window. That matches `notes/routing-eval-summary.md`: run C picked `list_tasks` 0/8 and `create_task` 0/8 (Copilot used the Dataverse connector, the briefing or Outlook), so `complete_task` had nothing to complete; `get_matter_summary` showed the consent prompt on four rows and was not allowed. **Run D has not been run** (its sheet has empty result columns), so these four have no latency evidence until it is.

### (b) `get_playbook_run` at 0 ms

Not a logging bug. `GetPlaybookRunTool.cs:117-123` wraps `RunAsync` in `DecisionToolCall.LogAroundAsync` (`DecisionToolCall.cs:106-125`), which times with `TimeProvider.GetTimestamp` / `GetElapsedTime`, the same as every other tool. The five calls read a run that is still in `DetachedPlaybookRunner._runs` (`ReadAsCallerAsync`, `DetachedPlaybookRunner.cs:775-790`: `Prune()` then `_runs.TryGetValue`, returns `live.Snapshot()`), an in-memory lookup with no I/O. `(long)elapsed.TotalMilliseconds` truncates a sub-millisecond time to 0. `get_portfolio`'s p50 of 2 ms is the same effect.

### (c) `search_documents` before and after build `82100e5dfb` (21:27:49Z, carries #3679 "batched search detail reads")

| Window | Calls | Hits returned (rows) | ms |
|---|---|---|---|
| Before 21:27:49Z 2026-12-04 | 7 | 5, 20, 20, 30, 38, 47, 50 | 1,516; 7,076; 9,299; 9,135; 9,510; 14,918; 15,902 |
| After 21:27:49Z | **0** | — | — |

The latest call was 2026-12-04T14:26:46Z. There is **no post-#3679 evidence**, so whether #3679 fixes the breach is unknown. The pre-#3679 time grows with the hit count (about 1.5 s at 5 hits, about 7 to 9 s at 20 to 30, about 15 s at 47 to 50: roughly 300 ms per hit beyond the first handful), which fits the per-hit detail reads that #3679 batches. Re-measure `search_documents` at 20 and 50 hits on `82100e5dfb` (or later) before calling this closed.

### (d) `get_matter_finance`: 7 non-ok outcomes

All 7 are `finance.summary.not_found` (the tool's own reason code, `GetMatterFinanceTool.cs:64`, 404, returned when `FinanceSummaryService` has no summary for the matter), 2026-12-03 18:06 to 18:14Z, on the routing-eval test matters. This is finding F3 of `routing-eval-summary.md` (a matter with a budget and no spend snapshot returns not-found, REST parity), a correct answer, not a fault. The 7 latencies (87 to 677 ms) are therefore **not-found-path latencies**; no successful finance read has been timed on dev. The SDK line shows `IsError = True` for the same 7.

## Size table (in process, `--measure`)

Limit: **65,536 bytes** (64 KiB). Realistic maxima are the spec's 50 search hits and 200 tasks, the list tools' row limits (50 documents, 20 + 20 playbooks, 100 tasks per page) and each tool's own caps; "longest text" rows fill every text field to its maximum.

| Tool | Case | Via | Bytes | KiB | Under 64 KiB |
|---|---|---|---|---|---|
| `spaarke_search_documents` | 50 realistic hits | wire | 46,368 | 45.3 | yes (50 of 50 kept) |
| `spaarke_search_documents` | 50 hits, longest text | wire | 54,753 | 53.5 | yes (cut to 9 hits, `truncated`) |
| `spaarke_find_records` | 50 realistic hits | wire | 33,966 | 33.2 | yes (50 of 50 kept) |
| `spaarke_find_records` | 50 hits, longest text | wire | 54,526 | 53.2 | yes (cut to 11 hits, `truncated`) |
| `spaarke_list_tasks` | 200 realistic tasks | builder | **60,191** | 58.8 | yes (5 KiB headroom) |
| `spaarke_list_tasks` | 200 tasks, escape-heavy longest text | builder | 61,515 | 60.1 | yes (cut to 114, `truncated`) |
| `spaarke_list_tasks` | one page of 100 tasks (page maximum) | wire | 23,014 | 22.5 | yes |
| `spaarke_get_task` | 5,000-character subject and regarding name | builder | 1,752 | 1.7 | yes |
| `spaarke_create_task` | 5,000-character subject and description | builder | 1,350 | 1.3 | yes |
| `spaarke_complete_task` | already completed, replayed | builder | 553 | 0.5 | yes |
| `spaarke_list_documents` | 50 documents (the service row limit) | wire | 16,998 | 16.6 | yes |
| `spaarke_get_document` | one document | wire | 912 | 0.9 | yes |
| `spaarke_compose_email` | 20,000-character **ASCII prose** body, 20 recipients, 50 suggested documents | wire | 33,346 | 32.6 | yes |
| `spaarke_compose_email` | 20,000 **CJK** characters body (the schema maximum) | wire | **133,617** | 130.5 | **NO** before the fix; now refused, 607 B (breach 5) |
| `spaarke_compose_email` | 20,000 **double quotes** body (the schema maximum) | wire | **233,617** | 228.1 | **NO** before the fix; now refused, 607 B (breach 5) |
| `spaarke_list_playbooks` | 20 owned + 20 public, 200-char names, 2,000-char descriptions | wire | 30,846 | 30.1 | yes (40 rows) |
| `spaarke_list_playbooks` | 20 + 20, escape-heavy longest text | wire | 56,631 | 55.3 | yes (cut to 15, `truncated`) |
| `spaarke_get_playbook_run` | worst-case status | builder | 678 | 0.7 | yes |
| `spaarke_run_playbook` | worst-case start | builder | 2,371 | 2.3 | yes |
| `spaarke_get_playbook_run_results` | 400 sections, 20 documents with 850-char names | builder | 52,541 | 51.3 | yes (cut, "more in Spaarke" link) |
| `spaarke_get_analysis` | 100,000-character output | builder | 9,316 | 9.1 | yes |
| `spaarke_start_analysis` | 850-char non-ASCII document name | builder | 11,071 | 10.8 | yes |
| `spaarke_get_matter_finance` | 300 signals of 1,000 chars | builder | 2,166 | 2.1 | yes (tool keeps 20) |
| `spaarke_get_matter_summary` | the reader's maximum (3 TL;DR of 500 + 2,000-char summary, non-ASCII) | builder | 42,181 | 41.2 | yes |
| `spaarke_get_matter_summary` | in flight, worst-case run view plus the stale summary | builder | 42,532 | 41.5 | yes |
| `spaarke_get_briefing` | 4 channels of 38 bullets (152 rows) | wire | 34,172 | 33.4 | yes |
| `spaarke_get_briefing` | 4 channels of 50 bullets, long names | wire | 45,360 | 44.3 | yes (cut to fit) |
| `spaarke_show_decisions` | 200 items, worst case (r1 seed) | wire | 26,682 | 26.1 | yes |
| `spaarke_list_decision_page` | 200 items, worst case | wire | 26,752 | 26.1 | yes |
| `spaarke_get_decision_plan` | largest catalog plan + 1,000 longest evidence lines | wire | **58,458** | 57.1 | yes (7 KiB headroom; plausible case 41,709) |
| `spaarke_search_decision_lookup` | 25 candidates | wire | 5,795 | 5.7 | yes |
| `spaarke_complete_decision` | names all 200 Signals | wire | 28,512 | 27.8 | yes |

Notes on the table:
- The model-supplied input of `spaarke_compose_email` is the only unbounded-by-the-tool field. The tool allows a `body` of 20,000 characters (`ComposeEmailTool.BodyMaxLength`; the source comment says this keeps the draft under 64 KiB) and returns it HTML-encoded once, JSON-escaped by the writer: ASCII prose costs about 1 byte per character, but non-ASCII costs 6 bytes (`\uXXXX`) and `"` costs 12 (`&quot;` becomes `&quot;`). With about 13.6 KB of fixed draft (50 suggested document names, recipients, subject) the result passes 64 KiB at about **8,600 non-ASCII characters** (derived from 133,617 − 13,617 = 120,000 bytes for 20,000 characters; not measured at that length). A long non-English draft, or any body full of quotes, is a real path.
- `spaarke_get_decision_plan`'s worst case is now 58,458 bytes (r1 measured 47,432 for the same seed; the plan has grown since). Plausible case 41,709 (r1: 37,711). Still under the limit; watch it.
- `list_tasks` 200 realistic tasks sits at 58.8 KiB: under, with 5 KiB of headroom; the tool cuts the escape-heavy case at 114 tasks.
- The bound-protected tools (`search_*`, `list_playbooks`, `list_tasks`, `get_playbook_run_results`, `get_briefing`) cut to fit and say so (`truncated`), so they do not breach by design.

## Gaps

| Tool | Gap | Why |
|---|---|---|
| `spaarke_send_email` (size) | not measured | Its result builder `SendEmailTool.SentResult` is `private` and the host (`EmailToolsWorld`) is a heavier auth-test world; the result is one fixed-size record (communication id and a replay flag). Not measured; confirm in the Run D hand check or expose the builder. |
| `spaarke_get_portfolio` (size) | not measured | Fixed-shape record of seven numbers (the test file says so); its host (`PortfolioProgramHostFactory`) was not wired. Not measured. |
| `spaarke_list_tasks`, `create_task`, `complete_task`, `get_matter_summary` (latency) | no dev calls | Never called in the window (above). Need routing run D or a hand call. |
| `get_matter_finance` success path (latency) | none | All 7 calls were not-found. |
| `search_documents` after #3679 (latency) | no calls | Re-measure on `82100e5dfb` or later. |
| Every tool (latency) | n small, SHA unknown | Real Copilot calls only (D-042-method); p95 is the max or near it for n ≤ 20; builds are mixed (see Dev builds). No 50-call run was made. |
| `spaarke_get_briefing`, `search_*`, `list_documents` etc. (size) | not run against dev data | In-process doubles show the bounds; dev data was not read back (D-042-method). |

## Breaches

NFR-01 (named bounds):
1. **`spaarke_search_documents`**: p95 15,902 ms vs 5,000 (n=7, p50 9,299 ms; 6 of 7 calls over 5 s: all the calls with 20 or more hits). All 7 predate #3679; there is no data after it.
2. **`spaarke_get_briefing`**: p95 16,138 ms vs 3,000 (n=6; every call 3.3 s or more; p50 3,697 ms). The briefing is AI-narrated over about 150 rows, so a 3 s read bound looks unreachable for it as specced; this needs either a re-class (a start/status or a cached read) or an owner decision on the bound. Not a defect in the logging.
3. **`spaarke_run_playbook`**: p95 6,541 ms vs 5,000 (n=2: 6,259 and 6,541). Cause not investigated. Note the runs themselves fail at their first node (finding F1, data not code), so this is the cost of starting, not of running.
4. **`spaarke_send_email`**: p95 15,772 ms vs 15,000 (n=2: 15,694 and 15,772; one call carried 1 attachment, the other 0, so attachment count is not the driver). Inside D-040-3's 5 min ceiling; only the 15 s p95 line of NFR-01 is exceeded, by 772 ms. Cause not investigated.

Not named in NFR-01 but worth a decision: `spaarke_complete_decision` took 16,635 ms and 8,487 ms (n=2), under 30 s, far over a read-class 3 s.

NFR-02:
5. **`spaarke_compose_email`** returned more than 64 KiB for a `body` of 20,000 non-ASCII characters (133,617 bytes) or 20,000 quotes (233,617 bytes), both inside the tool's own input limit. **Fixed in task 042:**
   - `ComposeEmailTool.RunAsync` now measures the whole result as the wire writes it (`WireBytes`). A draft that would reach 64 KiB is refused with `mcp.invalid_argument` and the fix text (`DraftTooLong`). It is never cut, because a cut body would change what the user sends.
   - Plain prose at the 20,000-character limit still opens (33,346 bytes).
   - Tests: `SendEmailToolAuthTests.ComposeEmail_ABodyWithinTheCharacterLimitThatEncodesPast64KiB_IsRefusedWithTheFix` (CJK and quotes) and `ComposeEmail_APlainBodyAtTheCharacterLimit_OpensUnder64KiB`.
   - `--measure` records the two adversarial rows as expected refusals (607 bytes each) and exits 0.
   - Review fixes (1bdc7eae8b on the PR branch): each to/cc item is capped at 320 characters; the refusal states the real limits; a boundary test.
   - PR #3717 (branch `work/spaarkeai-mcp-bff-api-r2-042`; zip delta +78 B; no CVE). Not merged yet.

Disposition:

| # | Breach | Disposition |
|---|---|---|
| 1 | `search_documents` | D-042-1, #3714: re-measure after #3679, fix if still over. |
| 2 | `get_briefing` | D-042-2, #3715: decided 2026-12-05 (D-042-briefing-bound). AI-narrated read, p95 ≤ 20 s, under 30 s; the measured calls are within it. Closed. |
| 3 | `run_playbook` | D-042-3, #3716: find the start-path cost. |
| 4 | `send_email` | Covered by the owner's D-040-3 exception (send may take up to 5 min, an irreversible user Send with up to 150 attachments). Not filed. |
| 5 | `compose_email` size | Fixed (above). |

FR-14's 30 s rule holds on the evidence (largest 16,635 ms), so the owner rule Q3 escalation ("any tool's p95 over 30 s") is not triggered.

## Other observations

- F4 (App Insights missing calls) was seen for the playbook run rows in run C; in this window the two log lines agree for every tool, so the table above is complete for what reached the BFF.
- `--measure` also reprints r1's in-process latency tables (all under 6 ms p50 except the worst-case plan at 115 ms p50, 384 ms p95, a test input of 168 MB of stored evidence).
