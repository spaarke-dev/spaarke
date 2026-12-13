# Task 036 notes: Api Mcp, Ai, health and Communication classes

Branch `claude/ths-p3-036` (from master `628bba5e97`). Test-only change: `git diff --stat origin/master -- src` is empty.
Evidence tooling and raw outputs: session scratchpad (TRX, ledgers, leak-check folder, seed failing lists).

## Before / after (nine classes, one run each, 125 tests, 0 failed before and after; names byte-identical)

| Class (`Sprk.Bff.Api.Tests.` prefix) | Tests | BFF hosts before | after | Test-seconds before | after |
|---|---:|---:|---:|---:|---:|
| `Api.Ai.AiSpendLimitContractTests` | 4 | 4 | 2 | 19.3 | 9.5 |
| `Api.CatalogHealthMemoContractTests` | 10 | 2 | 1 | 8.5 | 4.7 |
| `Api.Communication.CommunicationSendContractBaselineTests` | 10 | 2 | 2 | 10.7 | 7.2 |
| `Api.Compose.ComposeIdentityKeyHealthCheckContractTests` | 13 | 1 | 1 | 5.4 | 4.5 |
| `Api.ContentUnderstandingHostContractTests` | 3 | 2 | 2 | 12.6 | 7.8 |
| `Api.Mcp.Briefing.GetBriefingToolTests` | 38 | 4 | 2 | 20.3 | 8.4 |
| `Api.Mcp.FinanceTool.GetMatterFinanceToolContractTests` | 17 | 2 | 1 | 13.0 | 4.8 |
| `Api.Mcp.McpHostContractTests` | 18 | 4 | 3 (+13 slim, unchanged) | 21.8 | 12.1 |
| `Api.Mcp.Portfolio.GetPortfolioToolTests` | 12 | 3 | 1 | 17.2 | 4.7 |
| Total | 125 | 24 | 15 | | |

Wall (TRX start to finish of the nine-class run): 29.0 s before, 18.0 s after (shared, busy machine; indicative only).

## Fixture design per class

- **GetBriefingToolTests**: new `BriefingSharedHost : BriefingProgramHostFactory, ISharedHostFixture` (same file). `BriefingProgramHostFactory` was
  unsealed (task 035's Issue3232 regression class still builds it per test and is unchanged). Resets: the factory's `Reset()` and the captured
  log. The log provider is added to the host from start-up, so the two telemetry tests read `Logs` instead of `WithWebHostBuilder`.
  The `Mcp:Enabled=false` host in `GetBriefing_WithoutAToken_...` is a second class fixture, `BriefingMcpOffHost` (nested; a host configured
  differently, not an FR-05 start-up case; review-fix round).
- **GetPortfolioToolTests**: `PortfolioProgramHostFactory` implements `ISharedHostFixture` in place (`GetPortfolioToolTests` is its only
  consumer; `McpSizeMeasurement` builds only `BriefingProgramHostFactory`, and the other classes use just the nested `CapturedLogs`). Resets: `PortfolioSeed.Reset()` (new), `CapturedLogs.Clear()` (new). The
  `failingCache` constructor flag became an optional override slot `Cache` (`Slot<IDistributedCache>`, unset = the registered cache read by
  `RegisteredDefault.Of`); the fault test sets a `ThrowingCache` and asserts the fault reaches the tool and route (the swap took effect).
- **GetMatterFinanceToolContractTests**: `FinanceProgramHostFactory` implements `ISharedHostFixture` in place. Resets: `Summary.Reset()`,
  step-0 caller kind back to `FlagFalse`, captured log. The `RecordingAccessDataSource` rights table is not reset: each test grants on its
  own fresh matter id and `Lookups` is read as before/after deltas (as before).
- **AiSpendLimitContractTests**: class-local fixture `AiSpendLimitHosts` (Plain route-proof host + lazily built OverLimit host, seeded with $6
  once). Two hosts = two distinct start-up configurations (no limit; `$5` limit + fixed clock). Reset: `ResetBoundaries` for the doubles both
  hosts share. The three over-limit tests no longer `using var` the host (the fixture owns and disposes it). Refusals add no spend, so the
  one-time $6 holds for every test.
- **CatalogHealthMemoContractTests**: `CatalogHealthMemoHost : CustomWebAppFactory, ISharedHostFixture` with optional override slots `Clock`
  and `KeyCheck` (unset = the registered `TimeProvider` / `ComposeIdentityKeyHealthCheck` via `RegisteredDefault.Of`; registered through a
  forwarding `TimeProvider` and a scoped factory). Only `HealthzCatalog_RequestsWithinTheWindow_...` sets them and it asserts Dataverse read
  counts and window behaviour, so a no-op swap fails it. The memo state lives for the host life but only that test hits `/healthz/catalog`.
- **ComposeIdentityKeyHealthCheckContractTests**: nested `BrokenKeyHost : CustomWebAppFactory` as the class fixture with the broken probe
  registered at start-up; the test now uses `CreateClient()` directly. Ratchet entry removed. Deviation: the old fixture was
  `ComposeContractFixture` (host with the Compose test doubles); the one test hits only `/healthz`, so the Compose doubles were not needed;
  the base host config is `CustomWebAppFactory`.
- **McpHostContractTests**: the two non-start-up tests share the class's one `McpProgramHostFactory` (stateless fixture, no
  `SharedHostTest`). The kill-switch theory takes one host per state as two more class fixtures, `McpOnHost` and `McpOffHost` (nested
  `CustomWebAppFactory` subclasses that call `UseSetting("Mcp:Enabled", ...)` in `ConfigureWebHost`, as `McpProgramHostFactory` does). A host
  configured differently is a second class fixture, not an FR-05 start-up case. Ratchet entry removed (review-fix round).
- **ContentUnderstandingHostContractTests**: test 1 uses the class host. The reader-configured test takes a nested `ReaderConfiguredHost :
  CustomWebAppFactory` (its three `UseSetting` calls) as a second class fixture: a differently configured host, not FR-05. Only
  `Host_MalformedEndpoint_FailsAtStartup` is a genuine start-up case (FR-05) and keeps its own host; ratchet count 2 to 1, reason names only it.
- **CommunicationSendContractBaselineTests**: `Send_Unauthenticated_Returns401` now uses the class host with the new `X-Test-Anonymous` header
  (owner-approved, see below). The class is on 1 host; ratchet entry removed.

Deviation from the POML's literal FR-11 wording: classes whose fixture is a stateless factory or not an `ISharedHostFixture` (McpHostContract,
Compose, ContentUnderstanding, Communication) do not derive from `SharedHostTest<T>`; the derivation guard only covers `ISharedHostFixture`
fixtures and these hold no per-test state.

## Owner decision (2026-12-12): anonymous header on the Communication test host

`CommunicationSendContractBaselineTests.Send_Unauthenticated_Returns401` needs an anonymous caller, and `RecordAuthTestAuthHandler` of
`CommunicationRecordAuthorizationHost` (about 15 files use it) had no anonymous mode. The owner approved ("Add the header in 036"; recorded
in `decisions.md`): the handler now returns `AuthenticateResult.NoResult()` when the request carries `X-Test-Anonymous`, so the challenge falls
back to the base 401. Anonymity is keyed on that header only, never on a missing Authorization header: `Send_NoBearerToken_Returns403SendDeny`
sends no token and expects to be authenticated. `Request(..., anonymous: true)` sets the header. Arrange only; the assertion is unchanged.

## Pre-existing leak fixed here: SendEmailToolAuthTests in reversed order

Found by task 035's leak check. `SendEmailToolAuthTests.SendEmail_AnAttachmentTheCallerCannotRead_IsRestsSendDeny403_AndNothingIsSent` and
`SendEmail_AFaultReadingTheAttachmentDocument_IsTheUniformFault_AndNothingIsSent` failed with "Email already sent with this key" in reversed
order. `EmailToolsWorld.SendArguments` defaults every test to idempotency key `key-040`, the tool keeps its retry entries in the host's
`ITenantCache` (the real `TenantCache` over an in-memory distributed cache, which has no clear), and `CommunicationRecordAuthorizationHost.Reset()`
did not clear it. Fix: the host registers a host-owned `InMemoryTenantCache` (the stand-in task 001 gave a `Clear`) as its `ITenantCache` and
`Reset()` clears it. No assertion changed. `EmailToolsWorld.Cache` still overrides it where a test needs its own clock. Evidence: leak check
of `SendEmailToolAuthTests` before the fix: DIFFERENT (the two tests Passed / Failed / Passed in normal / reversed / alone); after the fix, with
the four other changed classes in one invocation (105 tests, 87 methods alone): 105 passed in all three, DIFFERENT 0, IDENTICAL. The
data-mutation email classes that share `EmailToolsWorld` (`SendEmailToolTests`, `SendEmailTimeLimitTests`, 39 tests): IDENTICAL as well. All
consumers of the host (Api.Communication namespace, Auth Mcp Email, DataMutation Mcp Email, RouteBudgets, DataMutation Communication,
Issue3556): 430 passed, 0 failed.

## K2, recorded only: private fallback forwarders

`SwitchableCache` (`GetPortfolioToolTests`) and `SwitchableTimeProvider` (`CatalogHealthMemoContractTests`) are private fallback forwarders for
an optional override slot. The main session recorded them on #4138 for a later consolidation onto `RegisteredDefault.Of`; they are not changed here.

## Rate limiters (per host, authenticated requests, from the ledger totals and test reading)

| Class | Requests to the shared host | Policies |
|---|---:|---|
| GetBriefingToolTests | 35 (all MCP and REST; REST render route 5 calls) | mcp 60/min per oid (OidA the main caller, total 35 < 60); ai-batch 20/min (3) |
| GetMatterFinanceToolContractTests | 30 | mcp 60/min (30 total); finance REST (no group limiter seen) |
| GetPortfolioToolTests | 14 | mcp 60/min (14) |
| CatalogHealthMemoContractTests | 6 | health-probe 120/min per IP (6) |
| ComposeIdentityKeyHealthCheckContractTests | 1 | health-probe |
| AiSpendLimit (Plain / OverLimit) | 1 / 1 | ai-stream 10/min, none near |
| McpHostContractTests | class host: the tools-list and schema tests (a handful of requests); theory rows 1 each; the 429 test (62 requests to its own oid) runs on its own slim host, unchanged | mcp 60/min, not near on the shared host |
All are at or below the lowest limit that applies, and the 429 test asserts its own fixed caller (unchanged).

## Review-fix round (2026-12-12): hosts after, five changed classes

| Class (`Sprk.Bff.Api.Tests.` prefix) | Tests | BFF hosts before the round | after | Test-seconds after (busy machine) |
|---|---:|---:|---:|---:|
| `Api.Mcp.McpHostContractTests` | 18 | 3 (+13 slim) | 3 (+13 slim), all class fixtures, 0 per-test | 42.9 |
| `Api.ContentUnderstandingHostContractTests` | 3 | 2 | 2 (class host, `ReaderConfiguredHost`); the malformed-endpoint test starts none | 17.2 |
| `Api.Mcp.Briefing.GetBriefingToolTests` | 38 | 2 | 2 (`BriefingSharedHost`, `BriefingMcpOffHost`) | 28.0 |
| `Api.Communication.CommunicationSendContractBaselineTests` | 10 | 2 | 1 | 10.0 |
| `Integration.Auth.Mcp.Email.SendEmailToolAuthTests` | 36 | 2 | 2 (unchanged) | 25.6 |

Test names and counts are unchanged (105 tests in the five-class run, 0 failed). Total BFF hosts of the nine-class set: 24 before the task, 14 now.

## Leak check (`scripts/quality/Invoke-TestLeakCheck.ps1`, all nine classes in one invocation, `-NoBuild`)

125 tests: passed in all three (normal, reversed, each of 99 methods alone) = 125; DIFFERENT 0. Verdict: IDENTICAL.

## Seeds (4; applied once on base `628bba5e97`, once on the conversion commit, throwaway worktrees, removed with Remove-WorktreeSafe)

| Seed (production change, never committed) | Failing before | Failing after | Lists equal |
|---|---:|---:|---|
| `GetPortfolioTool` descriptor `ReadOnly = true` to `false` | 63 | 63 | yes |
| `MemoizedHealthCheck` memo window check `>= _state.Ttl` to `>= TimeSpan.Zero` (never memoizes) | 5 | 5 | yes |
| `AiSpendLimit` `if (spent < limit)` to `limit + 1000000m` (never refuses) | 3 | 3 | yes |
| `GetBriefingTool.MaxDueWithinDays = 31` to `30` | 1 | 1 | yes |
| K4, review-fix round: `ComposeModule` registers the identity-key check with `AddCheck<ComposeIdentityKeyHealthCheck>` instead of `AddCatalogCheck<...>` (drops the `catalog` tag, so `/healthz` reports `Degraded`), run on `ComposeIdentityKeyHealthCheckContractTests` (13 tests) | 1 | 1 | yes |

The K4 seed (base `628bba5e97`, conversion head `9a261298e2`, never committed) fails only
`Healthz_WhenTheIdentityKeyIsBroken_StaysHealthySoInstancesAreNotRecycled` on both, with the same message (`"Degraded"` where `"Healthy"` was
expected). It is the discriminating seed for the `BrokenKeyHost` conversion: the other 12 tests of the class never touch the swap.

## Other runs

- Whole namespaces `Api.Mcp.`, `Api.Ai.`, `Api.Communication.`, `Api.Compose.` plus `CatalogHealthMemoContractTests`,
  `ContentUnderstandingHostContractTests`, and the consumers of the changed factories (`Issue3232_BriefingAppliesSavedPreferencesTests`,
  `McpSizeMeasurement`): see the final report for counts.
- `dotnet format whitespace . --folder --verify-no-changes --include <changed .cs files>`: exit 0.
- `tests/.reliability-registry.json`: no entries for these tests; none added.
- Ratchet: entries removed for AiSpendLimit, CatalogHealthMemo, ComposeIdentityKeyHealthCheck, GetBriefingToolTests,
  GetMatterFinance, GetPortfolio, McpHostContractTests (review-fix round), CommunicationSendContractBaselineTests (review-fix round).
  ContentUnderstandingHostContractTests lowered from 2 to 1 with its reason naming only `Host_MalformedEndpoint_FailsAtStartup`. Nothing added.
- No `host-budget.json` edit (see `host-budget/036.md`).

## Run results

- Namespace run (`Api.Mcp.`, `Api.Ai.`, `Api.Communication.`, `Api.Compose.`, CatalogHealthMemo, ContentUnderstandingHost, Issue3232 briefing
  regression, McpSizeMeasurement): 2006 tests, 2001 passed, 0 failed, 5 skipped (pre-existing skips, e.g. widget-resource tests).
- `dotnet test tests/Spaarke.ArchTests/`: 3396 passed, 0 failed (derivation guard, process-local guard and `WithWebHostBuilder` ratchet included);
  re-run after the review-fix round: 3396 passed, 0 failed.
