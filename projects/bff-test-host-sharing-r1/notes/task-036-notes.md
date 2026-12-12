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
  The `Mcp:Enabled=false` host in `GetBriefing_WithoutAToken_...` keeps its own host (FR-05).
- **GetPortfolioToolTests**: `PortfolioProgramHostFactory` implements `ISharedHostFixture` in place (only this class and `McpSizeMeasurement`
  consume it; `McpSizeMeasurement` uses the parameterless ctor). Resets: `PortfolioSeed.Reset()` (new), `CapturedLogs.Clear()` (new). The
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
  `SharedHostTest`). The theory that builds a host per row with `Mcp:Enabled` on/off keeps its own hosts (FR-05).
- **ContentUnderstandingHostContractTests**: test 1 already used the class host. The other two assert start-up (reader configured, malformed
  endpoint fails at start-up): FR-05, comments added, ratchet reason rewritten, count 2 unchanged.
- **CommunicationSendContractBaselineTests**: unchanged but for a comment. DEFERRED (not FR-05), see below.

Deviation from the POML's literal FR-11 wording: classes whose fixture is a stateless factory or not an `ISharedHostFixture` (McpHostContract,
Compose, ContentUnderstanding, Communication) do not derive from `SharedHostTest<T>`; the derivation guard only covers `ISharedHostFixture`
fixtures and these hold no per-test state.

## Escalation / owner decision

`CommunicationSendContractBaselineTests.Send_Unauthenticated_Returns401` needs an anonymous caller. The class host
(`CommunicationRecordAuthorizationHost`, used by about 14 other files) has no anonymous mode in `RecordAuthTestAuthHandler`, and that file is
not in task 036's list. Proposed fix: an additive header (like the existing `NoOidHeader`) the handler honours as "no authenticated user".
Left as a deferral: ratchet entry kept (owner `036`, reason "deferred (not FR-05)"), 2 hosts for the class.

## Rate limiters (per host, authenticated requests, from the ledger totals and test reading)

| Class | Requests to the shared host | Policies |
|---|---:|---|
| GetBriefingToolTests | 35 (all MCP and REST; REST render route 3) | mcp 60/min per oid (OidA the main caller, total 35 < 60); ai-batch 20/min (3) |
| GetMatterFinanceToolContractTests | 30 | mcp 60/min (30 total); finance REST (no group limiter seen) |
| GetPortfolioToolTests | 14 | mcp 60/min (14) |
| CatalogHealthMemoContractTests | 6 | health-probe 120/min per IP (6) |
| ComposeIdentityKeyHealthCheckContractTests | 1 | health-probe |
| AiSpendLimit (Plain / OverLimit) | 1 / 1 | ai-stream 10/min, none near |
| McpHostContractTests | class host: the tools-list and schema tests (a handful of requests); theory rows 1 each; the 429 test (62 requests to its own oid) runs on its own slim host, unchanged | mcp 60/min, not near on the shared host |
All are at or below the lowest limit that applies, and the 429 test asserts its own fixed caller (unchanged).

## Leak check (`scripts/quality/Invoke-TestLeakCheck.ps1`, all nine classes in one invocation, `-NoBuild`)

125 tests: passed in all three (normal, reversed, each of 99 methods alone) = 125; DIFFERENT 0. Verdict: IDENTICAL.

## Seeds (4; applied once on base `628bba5e97`, once on the conversion commit, throwaway worktrees, removed with Remove-WorktreeSafe)

| Seed (production change, never committed) | Failing before | Failing after | Lists equal |
|---|---:|---:|---|
| `GetPortfolioTool` descriptor `ReadOnly = true` to `false` | 63 | 63 | yes |
| `MemoizedHealthCheck` memo window check `>= _state.Ttl` to `>= TimeSpan.Zero` (never memoizes) | 5 | 5 | yes |
| `AiSpendLimit` `if (spent < limit)` to `limit + 1000000m` (never refuses) | 3 | 3 | yes |
| `GetBriefingTool.MaxDueWithinDays = 31` to `30` | 1 | 1 | yes |

## Other runs

- Whole namespaces `Api.Mcp.`, `Api.Ai.`, `Api.Communication.`, `Api.Compose.` plus `CatalogHealthMemoContractTests`,
  `ContentUnderstandingHostContractTests`, and the consumers of the changed factories (`Issue3232_BriefingAppliesSavedPreferencesTests`,
  `McpSizeMeasurement`): see the final report for counts.
- `dotnet format whitespace . --folder --verify-no-changes --include <changed .cs files>`: exit 0.
- `tests/.reliability-registry.json`: no entries for these tests; none added.
- Ratchet: entries removed for AiSpendLimit, CatalogHealthMemo, ComposeIdentityKeyHealthCheck, GetBriefingToolTests,
  GetMatterFinance, GetPortfolio. Reasons rewritten (count kept): McpHostContractTests (1) and ContentUnderstandingHostContractTests (2) as
  "keeps its own host (FR-05)"; CommunicationSendContractBaselineTests (1) as "deferred (not FR-05)". Nothing added.
- No `host-budget.json` edit (see `host-budget/036.md`).

## Run results

- Namespace run (`Api.Mcp.`, `Api.Ai.`, `Api.Communication.`, `Api.Compose.`, CatalogHealthMemo, ContentUnderstandingHost, Issue3232 briefing
  regression, McpSizeMeasurement): 2006 tests, 2001 passed, 0 failed, 5 skipped (pre-existing skips, e.g. widget-resource tests).
- `dotnet test tests/Spaarke.ArchTests/`: 3396 passed, 0 failed (derivation guard, process-local guard and `WithWebHostBuilder` ratchet included).
