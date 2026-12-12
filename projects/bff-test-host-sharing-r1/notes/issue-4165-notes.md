# Issue #4165 — OfficeEmailReSaveAddsAttachmentsTests first save hung 100 s in CI

Branch `claude/ths-4165` (from master `6d4215e498`). Investigation only: no fixture, reset, test or `src/**` change.

## Verdict

**Not a sharing defect.** The hang was a real outbound HTTPS call from the test host to a third-party Azure AI
Search service (`https://test.search.windows.net`, the host the Office test factories configure as
`DocumentIntelligence:AiSearchEndpoint`). That one call stalled for 98.3 s. The 100 s HttpClient timeout then
cancelled the request; that cancellation is what freed the call. The same call is made by every email save in
every host, shared or per-test, and was made the same way before task 012.

## What I read

- CI run 48881700159, job 150327844290 (Tier 2 `office-version-save`, pass 1). I read the job log and the
  `tier2-unit-test-results-Debug-office-version-save` artifact: pass-1 TRX timings and the run-level stdout,
  which holds every host's console log.
- The test class, `OfficeVersionSaveOptionalSwapsHost`, `OfficeVersionSaveTestWebAppFactory` /
  `OfficeTestWebAppFactory` (with `EnableSharedHost` resets and `ResettableDistributedCache`), `SharedHostFixture`,
  and `SharedHostTest`.
- The save path: `OfficeEndpoints.SaveAsync`, `IdempotencyFilter` (in-flight lock), `OfficeService.SaveAsync`
  → `EmailUploadCaptureService.CaptureWithOutcomeAsync` → `IncomingAssociationResolver.EvaluateRungsAsync` →
  `RecordNameMatchRung` → `RecordSearchService.SearchAsync` → `SearchClient.SearchAsync`
  (built by `SearchClientFactory` with default `SearchClientOptions`).
- The TestHost source (`dotnet/aspnetcore` release/10.0: `HttpContextBuilder`, `ClientHandler`,
  `ResponseBodyReaderStream`), to read the exception shape.
- `TestOutboundNetworkGuard` (its stated coverage boundary).

## Evidence

1. **The failing test was the first test of its class, on a fresh host.** From the pass-1 TRX, it ended at 21:56:09.39
   after 102.36 s (so it started at about 21:54:27.03). The class's other six tests ended after it, 21:56:10 to 21:56:12.
   xUnit runs a class's tests one at a time, so no earlier test had used this host: there was no per-test state to
   leak. Every other test in the assembly had ended by 21:54:32.49. For the last 97 s the process was running only
   this request.
2. **The exception shape means "the server answered only after the timeout".** `ClientHandler` returns the response
   once the server starts writing. On a client timeout, `ClientInitiatedAbort` aborts the response reader stream with
   `IOException("The client aborted the request.")` and cancels `HttpContext.RequestAborted`. It does not end a
   pending `SendAsync`. The trace shows that exception thrown from `ResponseBodyReaderStream.ReadAsync`
   (`CheckAborted`) under `LoadIntoBufferAsync`. So the server was blocked on an await that honours
   `RequestAborted`. It finished once the 100 s timeout cancelled that token, and the client then found its reader
   already aborted.
3. **The run-level stdout names the await.** It is in the lines just before the xUnit failure (line 57486 of the
   extracted stdout):
   `Rung telemetry | ... Rung: RecordNameMatch, RungOrder: 3, ... Outcome: error, ... ElapsedMs: 98346` —
   `TaskCanceledException` at `Azure.Core.Pipeline.ResponseBodyPolicy` ← `SearchClient.SearchAsync` ←
   `RecordSearchService.SearchAsync` (RecordSearchService.cs:259) ← `RecordNameMatchRung.EvaluateAsync`
   (RecordNameMatchRung.cs:127) ← `IncomingAssociationResolver.EvaluateRungsAsync` (IncomingAssociationResolver.cs:422).
   The next rung (`SemanticMatchRung` embedding) failed at once on the same cancelled token.
4. **The search host is real.** `test.search.windows.net` resolves to `azsdtdd.northeurope.cloudapp.azure.com`
   (20.191.59.83): someone else's Azure AI Search service. It answers the fake `test-search-key` with
   `403 "The given API key doesn't match service's internal, primary or secondary keys."` (1,644 lines in the CI stdout).
   `test.openai.azure.com` is a real gateway too (HTTP 401 in the same stdout).
5. **The call is normally fast, and this time it stalled.** In the same CI run, 138 `RecordNameMatch` rung calls ran:
   min 100 ms, median 102 ms, p90 112 ms, max 98,346 ms (only this one call was above 1 s). Locally the calls take
   117 ms to 852 ms (table below).
6. **Why the guard did not stop it.** `TestOutboundNetworkGuard` blocks only `IHttpClientFactory` clients (layer 2). It
   relies on token acquisition failing offline for Azure SDK clients (layer 1). `SearchClientFactory` uses an
   `AzureKeyCredential` whenever `DocumentIntelligence:AiSearchKey` is set, and the Office test config sets it
   (`test-search-key`). So no token is needed, and the SDK calls the real host over its own transport.

## Candidates from the brief, checked

| Candidate | Finding |
|---|---|
| Idempotency in-flight lock (`TenantCache.TrySetIfAbsent`) | Not involved: a held lock answers 409 at once (`IdempotencyFilter` does not wait). The host was fresh, and the distributed cache is reset per test. |
| Semaphore in `TenantCache` or elsewhere | None on this path; the stalled await is the Search SDK's HTTP call. |
| Background task from a previous test | No previous test on this host (first test of the class). |
| Optional slot / forwarder at a disposed double | All five slots were unset (this test sets none); defaults resolve from the live host's registrations. |
| `TaskCompletionSource` / channel never completed | None on this path. |
| Runner starvation | No: the process was otherwise idle, and the log names the stalled network await and its 98 s duration. |

## Runs (local, this worktree, Debug, `--no-build` after one build)

| Run | Command | Result | `RecordNameMatch` rung calls (min / median / max ms) |
|---|---|---|---|
| leak 1 | `Invoke-TestLeakCheck.ps1 -Class …OfficeEmailReSaveAddsAttachmentsTests -NoBuild` | IDENTICAL; 21 results (7 normal, 7 reversed, 7 alone), 0 failed | 27 calls: 117 / 127 / 852 |
| leak 2 | same | IDENTICAL; 21 results, 0 failed | 27 calls: 117 / 125 / 770 |
| leak 3 | same | IDENTICAL; 21 results, 0 failed | 27 calls: 117 / 127 / 866 |
| folder 1 | `dotnet test … --no-build --filter FullyQualifiedName~…DataMutation.OfficeVersionSave.` | 400 / 400 passed, 2 m 23 s | 139 calls: 115 / 128 / 873 |
| folder 2 | same | 400 / 400 passed, 2 m 8 s | 139 calls: 117 / 130 / 812 |
| folder 3 | same | 400 / 400 passed, 2 m 25 s | 139 calls: 116 / 124 / 2,264 |

Not reproduced locally: 6 runs (63 runs of the class's tests and 1,200 folder results), 0 failures, no request near
100 s. Every local run reached the same third-party host: 108 occurrences of the 403 text in the leak-1 normal TRX
alone. That fits the cause: a rare network stall, not a deterministic state leak.

Side observation (not this issue): in the local folder runs, about 34 save requests per run take 40–48 s, about one
per host class. These are the first requests on hosts that all start at once on a shared desktop; in CI, apart
from the hung request, the slowest request was 3.9 s. No local request came near the 100 s timeout.

## Production finding (not changed: `src/**` is out of scope)

The email save waits, inside the user's request, on association rungs that have no time budget of their own.
- `src/server/api/Sprk.Bff.Api/Services/Communication/Engine/Rungs/RecordNameMatchRung.cs:127`: `await matcher.SearchAsync(..., ct)`
  with the request's token only.
- `src/server/api/Sprk.Bff.Api/Services/Communication/IncomingAssociationResolver.cs:422`: each rung awaited in turn with
  the request token. A rung that throws is skipped (NFR-06), but a rung that stalls holds the save.
- `src/server/api/Sprk.Bff.Api/Infrastructure/Auth/SearchClientFactory.cs:73-74`: `SearchClient` with default
  `SearchClientOptions`, so Azure.Core's defaults apply: `NetworkTimeout` 100 s per try and 3 retries with backoff.
  One stalled AI Search connection can hold `POST /api/office/save` for several minutes.
- `src/server/api/Sprk.Bff.Api/Services/Office/OfficeService.cs:780`: the capture runs inside the save request
  (`CaptureWithOutcomeAsync(request, userId, cancellationToken)`).
- Related: `OpenAiClient` sets `NetworkTimeout` to `DocumentIntelligence:OpenAiNetworkTimeoutSeconds` (default 300 s),
  and `SemanticMatchRung` reaches it from the same rung loop.

## Test-infrastructure finding (not changed here; needs the owner)

The Office test hosts are not hermetic for Azure AI Search, and in practice not for Azure OpenAI either. Every email
save sends its subject and body text (test data only) as a search query to a third party's service. A stall there
shows up as a 100 s hang in whichever class happens to be running. 154 lines in 80 `.cs` files under `tests/` set
`AiSearchKey` or a `search.windows.net` endpoint. A fix belongs in one of two places:
- the shared Office base factory (`OfficeTestWebAppFactory` in `OfficeEndpointsContractTests.cs`), which this
  project's CLAUDE.md §4 reserves to tasks 010 and 023 (escalate first). For example, double `IRecordMatchingAi`
  at the module boundary, or point the endpoint at a host that never resolves (`https://test-search.invalid`);
- or `TestOutboundNetworkGuard`, extended to Azure SDK clients that use key credentials (for example a
  `HttpPipelinePolicy` / transport block, or a config override for the AI endpoints). This is assembly-wide, and is
  the better place.

Do **not** add this test to `tests/.reliability-registry.json`. Its assertions are not timing- or
concurrency-dependent (testing.md §2a). The cause is an external dependency, not the test.
