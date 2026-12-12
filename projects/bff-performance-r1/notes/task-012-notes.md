# Task 012 notes: one Document Intelligence client, manual poll loop

Rigor FULL, model tier sonnet @ high. Decision from task 005 (notes/spikes/docintel-retry-after.md): BUILD.

## What changed (`Services/Ai/TextExtractorService.cs`)

- **Client reuse (P9).** `GetDocIntelClient()` returns a client held in a private field, built on first use by the existing
  `CreateDocIntelClient()` (credential choice and endpoint selection untouched: key if configured, else managed identity).
  The holder records the endpoint and key it was built for and the client is rebuilt only if either differs, so a changed
  configuration still yields a correctly configured client. No DI registration, factory interface or service (ADR-010).
  `TextExtractorService` is a singleton, so one client serves every extraction. Azure SDK clients are documented as
  thread-safe and intended for reuse; the managed-identity token is cached by the credential. Escalation trigger not hit.
- **Poll loop (P5).** Both sites (`prebuilt-read`, `prebuilt-layout`) now start with `WaitUntil.Started` and call
  `WaitForAnalysisAsync`, which loops `UpdateStatusAsync` until `HasCompleted`, then returns `operation.Value`
  (throws the analysis's `RequestFailedException` on failure, as the SDK wait did). Same linked caller/timeout token, so
  `DocIntelTimeoutSeconds`, cancellation, the 400/credential/other catch blocks and circuit-breaker accounting are untouched.
- **Interval choice.** 300 ms fixed for the first 3 s of waiting (spike recommended 250-500 ms), then the status
  response's `Retry-After` (whole seconds, capped at 10 s), else 1 s (the SDK default). The window counts time slept, not
  GET time. Worst case about 10 fast GETs per extraction, roughly 1.7 GET/s while an analysis is young.

## Rate limit

Microsoft Learn (Service quotas and limits, S0 default): Get operations 50 per second per resource, Analyze 15 per second;
the page also advises not polling a given result more than once every 2 s and recommends honouring `Retry-After`.
This loop polls faster than that advice on purpose (task 005 measured 0.85 s mean saving). It stays inside the S0 GET limit
until about 29 extractions poll at the same moment, and 429s on a poll are retried by the SDK pipeline. The spike itself polled
dev every ~560 ms with no throttling. If the dev resource is the F0 tier (1 GET/s) this loop could be throttled; confirm the
tier before the task-040 deploy. Open question for the coordinator, not decided here.

## Tests (`tests/unit/Sprk.Bff.Api.Tests/Services/Ai/TextExtractorDocIntelPollTests.cs`)

Client reuse (same instance; new endpoint gives a new client; no credential still throws), poll loop (completes on the
second poll after two short waits; already-complete does not wait; honours `Retry-After` after the fast window;
cancellation and timeout tokens end the wait; failed analysis surfaces `RequestFailedException`), and the delay rule as a
data-driven table. The operation is a hand-written fake (no network, no live service). Test scope matches the POML
criterion (client reuse and completion/timeout); the delay-rule theory is the one extra and is one table for the
`Retry-After` parsing negatives (blank, zero, negative, HTTP-date).

## Results

- Build: BFF Debug build (via the test run) and Release publish both succeed.
- Tests: `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~TextExtractor` passed 91 of 91 (the existing
  extraction tests plus this task's new ones).
- Publish size (Release, framework-dependent linux-x64, Compress-Archive Optimal, same method as task 011): branch tip before
  this change `e897b0fb5a` 44,158,070 bytes; with this change 44,160,951 bytes; delta **+2,881 bytes** (186 files both;
  raw +15,392 bytes). The baseline is the branch tip, not a separate master build: the delta isolates this change, and master
  `d2b48b089e` measured 44,258,987 bytes in task 011's notes. No package added, so no CVE change.
- Quality gates: code-review and adr-check run by the executor (no independent reviewer launched): ADR-010 (no DI, no new
  service; the holder is a private field), ADR-009 n/a, no file names in logs, same catch blocks and breaker accounting.
  Independent review is left to the coordinator. Fix-the-class grep: only these two `AnalyzeDocumentAsync` sites in
  `TextExtractorService`; other `DocumentIntelligenceClient` users in the repo were not touched (out of scope).
- rework: none task 012

## Known limits (K-class)

- K4: the service-level extraction path with a fake HTTP transport is not covered; the options object does not take a
  transport and adding a seam was out of scope. The unchanged catch blocks still run the existing tests.
