# Task 035 notes — Integration.Auth and Integration.Regression classes (Phase 3)

Branch `claude/ths-p3-035`, from master `08442ed1c0`. Nothing under `src/**` changed (`git diff --stat origin/master -- src` is empty).
No test was deleted, renamed, skipped or re-parameterised; no assertion, `[Theory]` row or attribute changed; no test method was added.

## Fixture design per class

All classes derive `SharedHostTest<TFixture>` and implement `IClassFixture<TFixture>`; the fixture's `BeginTest` runs the registered resets before
each test. Three of the factories the classes used (`BriefingProgramHostFactory`, `ExternalAccessContractFixture`, `ExternalTodoScopeTestFixture`)
are `sealed` and belong to other tasks or to no task in this project, so they are not edited. Each such class gets a nested `Host : SharedHostFixture, IDisposable`
that composes the factory (never started: `WithWebHostBuilder` derives the host, and the parent's doubles and state are the derived host's) and builds
ONE derived host in its constructor with `WithWebHostBuilder`. The ratchet scan counts a `WithWebHostBuilder` call in the constructor of a type named
in `IClassFixture<T>` as fixture construction, not per-test use; `Host` is that type.

| Class | Fixture | What it holds |
|---|---|---|
| `PreAuthTokenClaimLoggingRetirementTests` | new `AuthLogCaptureHost` (`CustomWebAppFactory`, `ISharedHostFixture`) | one host; one capturing `ILoggerProvider` (`Logs`) added in `ConfigureWebHost`; reset = `Logs.Clear` |
| `Issue2762_AuthFailureLogTests` | nested `Host : AuthLogCaptureHost` | as above, plus `UseAudienceConfigured(bool)` (see deviation 1) |
| `Issue975_ProblemJsonContentTypeTests` | `DocumentIdentitySharedHost` (task 032, existing) | `Fixture.Use(spe, entities, access, probe)` replaces `new DocumentIdentityTestWebAppFactory(...)`, same arguments |
| `Issue3232_BriefingAppliesSavedPreferencesTests` | nested `Host` | `Briefing` (`BriefingProgramHostFactory`, never started) + `Server` (one derived host with a capturing logger) + `Logs`; resets = `Briefing.Reset`, `Logs.Clear` |
| `BinderFaultStatusTests` | nested `Host` | `State` (`ExternalAccessContractFixture`) + `Server` + `Resolver` (strict `Slot<IWorkforcePrincipalResolver>`); reset = `State.Reset` |
| `LicensedFirstSignInHintTests` | nested `Host` | `State` + `Server` built once with the registration-required resolver and the header-email claims transformation; reset = `State.Reset` |
| `Issue3313_ExternalAccessLogHygieneTests` | nested `Host` | `State` (`ExternalTodoScopeTestFixture`) + `Server` + `Logs`; resets = `State.Reset`, `State.WorkforceCeiling.Reset`, `Logs.Clear` |
| `SendEmailToolAuthTests` | two class fixtures: `CommunicationRecordAuthorizationHost` (unchanged) and `McpProgramHostFactory` (new, for the tools/list test) | `McpProgramHostFactory` is stateless for this test, so no reset; see "Two harnesses" |

`LicensedFirstSignInHintTests` and `Issue3313_ExternalAccessLogHygieneTests` are not in the brief's list of six, but they are in the POML's `modify` list and
the ratchet entries are owned by 035 (one site each), so they are converted here. Their host counts stay 1 -> 1; the gain is the removed per-test site.

## Deviations

1. **Issue2762, per-test audience.** The old `CreateClient(logs, audienceIsConfigured)` rebuilt the host per test with a different `ValidAudiences`.
   On the shared host the fixture's `UseAudienceConfigured(bool)` mutates the cached `JwtBearerOptions.TokenValidationParameters.ValidAudiences` through
   `IOptionsMonitor<JwtBearerOptions>` (the instance the handler reads) and a registered reset restores the baseline list, so a test that forgets to
   state it gets the baseline. The test's own assertion (`AudienceConfigured=True/False` in the logged line) proves the setting took effect. This is host-state
   mutation, but of one object, restored by the reset; no `WithWebHostBuilder` and no `src` seam.
2. **Strict slot for the workforce resolver (BinderFault).** The CIAM-plane host test never reaches the workforce resolver, so a strict `Slot<T>` is enough; no
   optional override slot (and so no owner-approved exception) is needed.
3. **No change to `ExternalAccessContractFixture`, `ExternalTodoScopeTestFixture` or `BriefingProgramHostFactory`.** Wrapping them in nested `Host` fixtures keeps
   their per-test constructors and every other consumer working, and avoids a guard conflict if task 036 later gives `BriefingProgramHostFactory` a shared mode.
   `CapturingLoggerProvider` and `CapturingLogger<T>` in the Issue3313 file became `internal sealed` with a `Clear()` added (same file).
4. **Issue3232 failed-read test** used `PortfolioProgramHostFactory.CapturedLogs` and `WithWebHostBuilder` per test; it now reads `Fixture.Logs`, the
   fixture's resettable capture. The assertion text is unchanged.
5. **`SendEmailToolAuthTests` was not converted** (it was already one host for its 35 tests): one test stays on its own host. See below.

## Before / after (one combined run of the eight classes, same filter, same machine, 2026-12-12)

| Class | Tests | Names identical | Hosts before | Hosts after | Test-seconds before | Test-seconds after |
|---|---|---|---|---|---|---|
| `Auth.ExternalAccess.BinderFaultStatusTests` | 19 | yes | 2 | 1 | 11.02 | 6.44 |
| `Auth.ExternalAccess.LicensedFirstSignInHintTests` | 11 | yes | 1 | 1 | 5.08 | 6.37 |
| `Auth.Mcp.Email.SendEmailToolAuthTests` | 36 | yes | 2 | 2 | 11.29 | 11.39 |
| `Regression.Issue2762_AuthFailureLogTests` | 2 | yes | 2 | 1 | 10.90 | 6.52 |
| `Regression.Issue3232_BriefingAppliesSavedPreferencesTests` | 30 | yes | 2 | 1 | 11.49 | 6.97 |
| `Regression.Issue3313_ExternalAccessLogHygieneTests` | 22 | yes | 1 | 1 | 4.81 | 5.90 |
| `Regression.Issue975_ProblemJsonContentTypeTests` | 2 | yes | 2 | 1 | 11.19 | 6.40 |
| `Regression.PreAuthTokenClaimLoggingRetirementTests` | 2 | yes | 2 | 1 | 11.06 | 6.49 |
| **Total** | **124** | yes (124 passed before, 124 passed after) | **14** | **9** | | |

Wall (TRX start to finish of the combined run): 18.1 s before, 20.1 s after. Test-seconds are per-class sums of test durations and are dominated by the
first request of each host (JIT and start-up): a host that was built twice paid that twice. `LicensedFirstSignInHintTests` and
`Issue3313_ExternalAccessLogHygieneTests` build one host before and after, so their seconds are run-to-run noise on a shared machine (no gain expected). Host counts come from the `SPRK_TEST_HOST_LEDGER` ledger (a host counts for the class on its stop line if its start line shows `-`).
Names compared as sorted `(test name, outcome)` pairs: identical.

Rate limiters are host state. Authenticated rate-limited requests per host after the conversion (from the ledger's request counts and the routes' policies):

| Class | Requests on the one host | Rate-limited route and policy | Limit |
|---|---|---|---|
| BinderFaultStatusTests | 2 (`/api/v1/external/me` x2) | none | n/a |
| LicensedFirstSignInHintTests | 2 (`/api/v1/external/me`) | none | n/a |
| PreAuth..., Issue2762 | 2 each (`/api/me`, `graph-read` partition per caller) | `graph-read` | well above 2 per minute; no 429 seen |
| Issue975 | 2 (`/api/documents/resolve-identity`) | none (the route declares no policy) | n/a |
| Issue3313 | 1 | none | n/a |
| Issue3232 | 28: about 24 MCP `tools/call` as caller OidA, the rest as other callers or the REST daily-briefing render (2) | `mcp` 60 per minute per caller; `ai-batch` 20 per minute (queue 5) for the render route | OidA 24 < 60; REST 2 < 20 |

No test sees a 429. The Issue3232 count is unchanged by the conversion (it was already 27 + 1 on two hosts; the single host takes both).

## Leak check

`scripts/quality/Invoke-TestLeakCheck.ps1 -NoBuild -Class <the seven converted classes>`: 88 test results in 48 methods, normal, reversed
(`SPRK_TEST_ORDER=reverse`) and each test alone: passed in all three: 88; failed in all three: 0; DIFFERENT: 0.
**VERDICT: IDENTICAL.** (`SendEmailToolAuthTests` was not converted and is not in the check.)

## Seeded production regressions

Applied in a throwaway worktree (`ths-p3-035-seed`, detached at the base commit, removed at the end) to `src` only, together, and built; never committed.
The same seeds were run first against the unconverted tests (BEFORE), then against the converted tests (AFTER; the converted test files copied over,
the `src` seeds left in place).

| Seed | Class that must catch it | Failing before | Failing after | Identical |
|---|---|---|---|---|
| S1: the problem-details response for a malformed URL (`SdapProblemException`) is written without the `application/problem+json` content type | Issue975 | 1 | 1 | yes |
| S2: the CopilotAuth `JWT auth failed` log line also writes the token's audience (`Aud=...`) | Issue2762 | 2 | 2 | yes |
| S3: `IsBinderFault` no longer treats `DenyContactBindFailed` as a binder fault (so the host answers the other status instead of the 503) | BinderFault | 3 | 3 | yes |
| S4: a saved `dueWithinDays` preference is ignored (the default is used) | Issue3232 | 6 | 6 | yes |
| S5: the create-document failure log passes the whole error body instead of only its error code | Issue3313 | 2 | 2 | yes |
| S6: a middleware before `UseAuthentication` logs the token's `aud` and `iss` under the CopilotAuth category | PreAuth | 1 | 1 | yes |
| S7: the registration-required hint always says `licensedUser = false` | LicensedFirst | 3 | 3 | yes |

Combined: 18 failed before, 18 failed after, the sorted lists of failing test names are identical (`diff` empty). SendEmailToolAuthTests: 0 and 0 (no seed).

## Two harnesses, one shared host each

- `Sprk.Bff.Api.Tests.Integration.Auth.Mcp.Email.SendEmailToolAuthTests`: the class has two harnesses, one shared host each (021/032 precedent). The 35 send tests
  share `CommunicationRecordAuthorizationHost` (through `EmailToolsWorld`); `ToolsList_AsTheModelSeesIt_HasComposeAndNotSend_AndSendIsAppOnly` asserts the tool
  catalog the real MCP host serves (the production assembly scan behind the MCP route and its A10 JwtBearer scheme), so it takes `McpProgramHostFactory` as a
  second `IClassFixture` and calls `_mcpHost.CreateClient()`; the communication-contract host maps no MCP route. This is not FR-05 (it asserts a running host's
  response, not start-up behaviour) and no test constructs a host in its body. `McpProgramHostFactory` keeps no per-test state (it is not an
  `ISharedHostFixture`), so no reset is needed. Owner decision needed for `maxHosts` 2 (see `host-budget/035.md`).

No deferrals (no test keeps a second host only because a factory lacks a shared mode).

## Ratchet entries removed (`WithWebHostBuilderRatchetTests.cs`, owner 035)

`BinderFaultStatusTests.cs`, `LicensedFirstSignInHintTests.cs`, `Issue2762_AuthFailureLogTests.cs`, `Issue3232_BriefingAppliesSavedPreferencesTests.cs`,
`Issue3313_ExternalAccessLogHygieneTests.cs`, `PreAuthTokenClaimLoggingRetirementTests.cs` (each with its Reason and Citation lines; the blank lines
that separate the remaining entries are kept). `Issue975` and `SendEmailToolAuth` had no entry. `tests/.reliability-registry.json` has no entry for any of the
eight classes, so nothing was deleted or added there.

## Runs

- Build `dotnet build tests/unit/Sprk.Bff.Api.Tests/`: 0 warnings, 0 errors, before and after (one `CS0103` for a missing `using` in the Issue3232 file was fixed
  during the work).
- Combined eight-class run: 124 passed, 0 failed before and after.
- Folder run `FullyQualifiedName~Sprk.Bff.Api.Tests.Integration.Auth.|...Integration.Regression.`: 1614 passed, 0 failed, 5 skipped (the Redis live tests of
  `Issue3231_TenantCacheRedisLiveTests`, skipped by their own condition; not this task's).
- No consumer of a changed factory exists outside the converted classes: no shared factory or fixture file was edited (only `AuthLogCaptureHost.cs` is new).
- `dotnet test tests/Spaarke.ArchTests/`: 3396 passed, 0 failed (includes the ratchet, `SharedHostDerivationGuard` and `SharedHostProcessLocalGuard`).
- `dotnet format whitespace . --folder --verify-no-changes --include <the ten changed .cs files>`: clean (working tree CRLF).
- No `Stopwatch`, `DateTime.UtcNow`, `Task.Delay`, fixed port, named mutex/semaphore/event, memory-mapped file or fixed temp path added.
- The #2460 guard (real Azure hosts) did not fire in any of these classes.

## Noticed, not changed

- `host-budget.json` still has rows for the six converted classes at 2; the Phase 3 close-out (039) applies `host-budget/035.md`.
- The `Issue3232_PreferenceReadBudgetTests` class in the same file is untouched (it builds no host).
