# Task 020 notes — MCP route body limit (FR-17)

> 2026-12-12. Rigor FULL, Sonnet @ high. Gates: owner chose 48 MiB (notes/decisions.md, "MCP route body limit value"); mcp-r2's OK replaced by the owner's approval ("Peer OKs for tasks 012, 020, 021"). The merge-origin/master step was skipped (main session manages the branch).

## Change

- `McpEndpoints.MaxRequestBodyBytes` 256 KiB -> `48 * 1024 * 1024` (50,331,648 bytes). XML doc states the reason (FR-17, D-004), the arithmetic (30 MiB x 4/3 = 40 MiB + envelope = 42 MiB, rounded to 48 MiB for host JSON escaping), that over-limit is Kestrel's 413 before any tool runs, and that FR-02 file limits live in the tools. The type-level remark that still said "256 KiB" was updated (doc only). The `MapMcp` chain is unchanged.
- `McpHostContractTests`: the 413 test is now `Request_BodyOneByteOverTheLimit_Returns413_AndTheLimitIs48MiB` (pins the value; limit+1 bytes). `Request_BodyJustUnderTheLimit_ReachesTheToolWhole` (limit-1 bytes; echo length equals the sent length; 1 tool invocation). New order proofs, each with an over-limit body and zero tool invocations: unauthenticated -> 401; refused connector token -> 401; disallowed Origin (Enforce) -> 403 `origin_refused`; caller over the rate limit -> 429.
- Test technique: the request carries `Expect: 100-continue`, so the client holds the 48 MiB back until the server asks. A refusal that comes before the body is read is received as a clean status; without it the server closes the socket on the unread body and the client sees a connection reset (seen on first run: 4 failures, all "connection aborted"). A passing refusal test therefore also shows the body was never requested.

## Host-limit findings (step 2)

| Layer | Finding | Evidence |
|---|---|---|
| Kestrel global `MaxRequestBodySize` | Not set anywhere in `Sprk.Bff.Api` (no `ConfigureKestrel`, `MaxRequestBodySize` or `KestrelServerOptions` in `Program.cs`, `Infrastructure/DI`, appsettings or csproj). Default 30,000,000 bytes is overridden per endpoint by `RequestSizeLimitAttribute` (contract test passes at 48 MiB - 1 byte) | grep; test |
| IIS `maxAllowedContentLength` / ANCM | N/A. Dev App Service is Linux: live read-only check `az webapp show -g rg-spaarke-dev -n spaarke-bff-dev` -> `kind=app,linux`, `reserved=true`; `linuxFxVersion=DOTNETCORE|10.0`. Bicep default is `app,linux` (`infrastructure/bicep/modules/app-service.bicep:107`). If a customer stamp is ever Windows, IIS's 30,000,000-byte cap binds first | az; bicep |
| App Service front end | No documented body cap; only task 039's live step 1 settles it (spike 001 (d)) | spike |
| MCP C# SDK 2.3.1 | No message-size limit; it deserializes the whole body (measured below: a 48 MiB - 1 byte `tools/call` reaches the tool whole in the contract test) | test |
| Cowork / Chat | Cowork allows 150 MiB per call; Chat has no file channel (spike 001 a, d). No escalation trigger from spike | spike |

## Memory measurement (escalation trigger 4 — for the owner)

Throwaway probe (not committed), in-process Kestrel + production MCP module, `probe_echo` with a 48 MiB - 1 byte message, workstation GC, Windows, .NET 10. The probe tool echoes the whole message back, so the response is also ~48 MiB; a real tool returns far less, so these numbers over-state a real call.

| Case | Result |
|---|---|
| 1 call, run 0/1/2 | allocated 997 / 498 / 754 MiB per call (LOH garbage, gen-2 collected); 200-300 ms |
| working-set growth, 1 call | ~420 MiB (peak ~1.08 GiB from a 660 MiB base) |
| 4 parallel calls | working-set growth ~1.37 GiB (~340 MiB per call) |
| 8 parallel calls | working-set growth ~1.99 GiB (~250 MiB per call) |

Reading: one full-size call costs a few hundred MiB of transient memory. The `mcp` rate limit is 60 calls per minute per caller and does not bound concurrency, so many simultaneous 48 MiB bodies from one authenticated caller could exhaust a P1v3 (8 GiB). The owner already chose 48 MiB with the spike's memory note in view (decisions.md); whether to add a concurrency cap or a lower ceiling is theirs. Not done here: no streaming code, per the trigger.

## Quality gates

- code-review (standard): no F-class finding in the two files. Found in passing: stale "256 KiB" in `tests/integration/contract/Api/Mcp/McpTestHost.cs:32` (comment) and `docs/architecture/SPAARKE-MCP-SERVER-ARCHITECTURE.md:20` (route table). Not edited: outside this task's file list; for the operator / mcp-r2 owner. K-class: the six 48 MiB tests each allocate a 48 MiB array (sequential within the class, no assertion on timing).
- Class search (Step 9.5 rule 6): grep for `256 KiB|256 * 1024|256KiB` across `Api/Mcp`, `McpModule.cs`, `tests/integration`, `tests/Spaarke.ArchTests`, the MCP architecture doc, guides, patterns and constraints found only the two stale mentions above.
- adr-check: ADR-001, 008 (filter chain and order unchanged; five new order tests), 016 (rate limit before body), 028 (auth first), 029, 032, 010, 038 (tests in the contract KEEP path, no banned mocks): no violation.

## Test results

- Clean worktree at HEAD + this change (`C:\tmp\pubsize\020\b`): `McpHostContractTests` + `McpOriginCheckTests` 56 passed, 0 failed.
- Before the constant change (old `McpEndpoints.cs` with the new tests): 1 failed (`Request_BodyOneByteOverTheLimit_Returns413_AndTheLimitIs48MiB`: the value pin), 55 passed. The size tests are written relative to the constant, so the pin is the failing-before proof; the order tests are controls that fire if a filter is moved after the body read.
- Shared worktree after task 012 landed: `McpHostContractTests` + `McpOriginCheckTests` 56 passed, 0 failed. At the main session's request this task also added `spaarke_show_record` and `spaarke_get_record_card` (app-only) to the pinned `tools/list` in `RealBffHost_ToolsList_WhenEnabledWithAValidToken_IsExactlyThePinnedTools`, which task 012's tools had broken.
- `Spaarke.ArchTests` (clean worktree, HEAD + this change): 3,397 passed, 0 failed.
- Conformance host (`run-conformance.sh`, `MCP_SKIP_WIDGET=1`, clean worktree): the only unexpected failure is `caching:sep-2549-resources-read-caching-hints`, which the script documents as the result of skipping the widget build; everything else matches the baseline.

## Publish size and CVE (root CLAUDE.md §10)

- Command `dotnet publish -c Release src/server/api/Sprk.Bff.Api -o deploy/api-publish`, framework-dependent linux-x64, `Compress-Archive -CompressionLevel Optimal`, PDBs included, fresh worktrees at `C:\tmp\pubsize\020\m` (origin/master `ed91dc456b`) and `\b` (branch HEAD `14cb6b39cb` + this change).
- master 44,945,647 bytes (42.86 MiB), branch 44,977,884 bytes (42.89 MiB), 185 files each. Delta +32,237 bytes (+0.03 MB); this task's own contribution is one constant and doc comments, so nearly all of it is other branch tasks. Under the +5 MB, 55 MB and 60 MB thresholds.
- `dotnet list package --vulnerable --include-transitive` (Sprk.Bff.Api): no vulnerable packages.

rework: none task 020

## Fix round 1 (adversarial review F1, F2)

**F1 — an over-limit MCP body answered 500 `server_error` in production, not 413.** The MCP SDK reads the body itself and does not catch Kestrel's `BadHttpRequestException(413)`; it reached `UseExceptionHandler` (`MiddlewarePipelineExtensions.cs`), whose switch sent every unknown exception to 500 and `LogError`. `McpTestHost` ran a bare three-middleware pipeline with no exception handler, so the 413 test passed on a pipeline production never runs.

- Fix: a new arm in the exception-handler switch maps `Microsoft.AspNetCore.Http.BadHttpRequestException` to its own `StatusCode` (413 here; 408 / 400 for other body faults), code `request_rejected`, title "Request Rejected", fixed detail text (never the exception's), logged at Warning ("Request rejected | Status | Code | ExceptionType | Path | CorrelationId", no stack, no body content).
- Option chosen: **the global exception-handler arm, not an MCP-route endpoint filter.** Why: (1) I built the filter first (innermost `AddEndpointFilter` on the MCP chain) and it worked, but a new attachment on a route chain must be classified in `RouteAuthorizationGuardTests.Ledger.cs` (`EveryAttachmentFormIsClassifiedExactlyOnce` failed: "no classification list"), a file outside this fix round's allowed list, so I dropped it rather than edit the ledger; (2) the handler arm is correct for every route, and today an unhandled `BadHttpRequestException` on any other route is the same mislabelled 500 (the Finance and Rules upload routes each catch it locally; a route that forgets does not); (3) the change is two arms and no new route surface (root §11). Cost: the framework's own `ExceptionHandlerMiddleware` still writes its one "An unhandled exception has occurred" Error line before our handler runs (not suppressible from the handler), so an over-limit MCP body leaves one Error line (no stack of ours) plus our Warning; the filter would have avoided that. If the operator prefers no Error line, the filter variant needs only a one-line `NotAuthorizationForm("AddEndpointFilter(...)")` ledger entry beside `RequireMcpEnabled`.
- Test fidelity: `McpTestHost.StartAsync(..., productionPipeline: true)` registers `AddCors()` and runs the production `UseSpaarkeMiddleware()` (CORS, security headers, global exception handler, authentication, authorization, audit enrichment, rate limiter) in place of the bare stack. Opt-in; every other caller keeps the old pipeline. `McpHostContractTests`: the 413 test, the under-limit control and the four filter-order tests (401, 401 refused connector token, 403 Origin, 429) now run with `productionPipeline: true`. The 413 test also asserts `application/problem+json`, `status` 413, `extensions.code` `request_rejected`, zero tool runs, no "Request failed" Error entry and one "Request rejected" Warning.
- Fail-before: with the new switch arm disabled (`... br when false`), `Request_BodyOneByteOverTheLimit_Returns413_AndTheLimitIs48MiB` fails with `500 InternalServerError` (expected 413), the other 21 `McpHostContract` tests pass; with the arm restored 22/22 pass. (Run before this on the first, filter-based variant: same 500 without the filter.)

**F2 — stale "256 KiB".** `docs/architecture/SPAARKE-MCP-SERVER-ARCHITECTURE.md` (route-mapping row, step 5, the request-size row, the MUST in the rules list) now say 48 MiB / `McpEndpoints.MaxRequestBodyBytes`, that over-limit is 413 before any tool runs and that the rate limit answers 429; `McpTestHost.cs` class comment now names `MaxRequestBodyBytes` (48 MiB). `McpEndpoints` remarks note the 413 path. grep for `256 KiB` in those files: none left.

**Results.** `Sprk.Bff.Api.Tests` filter `Mcp|ExceptionHandler|Issue975`: 1,018 passed, 2 failed, 5 skipped; both failures are task 012's, not this round's (`DecisionsWidgetResourceTests.ResourcesList_ServesTheDecisionsWidget...` now sees `ui://spaarke/record-card.html`; `McpCallerPathTests.Test5_...` sees `spaarke_get_record_card` and `spaarke_show_record` as extra pinned-schema tools). `McpHostContract` 22/22.
