# Task 003 — Process-local and derivation ArchTest guards

> Files: `tests/Spaarke.ArchTests/SharedHostProcessLocalGuardTests.cs` (FR-10, also holds `SharedHostGuardScope`, the scanned
> folders and a per-enumeration parse shared by both guards) and `tests/Spaarke.ArchTests/SharedHostDerivationGuardTests.cs` (FR-11).
> Today's tree has no violation of either rule, so the escalation trigger did not fire and neither guard has an allowlist.

## Today's tree (step 1)

Every `UseKestrel(.. Listen(IPAddress.Loopback, 0))` (9 files) and `UseUrls("http://127.0.0.1:0")` (1 file) binds port 0; the one
`Path.GetTempPath()` use in scope (`ComposeMergeIntegrityTests.cs:235`) has a `Guid`; no named `Mutex`/`Semaphore`/`EventWaitHandle`,
no `MemoryMappedFile`. `GraphWireMockFixture` uses `WireMockServer.Start()` (random port). The only shared-host consumer is
`SharedHostTestLifetimeControlTests` (task 001), which derives from `SharedHostTest<T>`.

## Deviations from the POML

- **Roslyn syntax tree over `SourceScan.ReadText`, not `CodeText`.** Same reason as task 004: `CodeText` cuts a line at `//`, so
  `UseUrls("http://127.0.0.1:5057")` would lose its port and a fixed port would pass. Source is still read only through
  `SourceScan.ReadText`; `SourceScan.cs` is unchanged. Trees are parsed as enumerated and not kept (60 MB of source; the ArchTests process
  already holds the text snapshot).
- **Derivation rule keys on the fixture type's base list, not on `SharedHostFixture` alone** (task 001's note): a fixture type is
  `ISharedHostFixture`, `SharedHostFixture` or any class listing one of them (to any depth); a consumer names one in
  `IClassFixture<>`/`ICollectionFixture<>` or takes one as a (primary) constructor parameter and is recognisably a test class.
- **No allowlist entries**, so no reasons to record; `SharedHostProcessLocalGuardTests` carries an empty `Allowlist` with its reason/ADR
  and stale-entry checks so the first owner-approved entry is held to ADR-038 A1.

## Test scope beyond the listed criteria (one line each)

- Two constructs beyond FR-10's list: fixed `WireMockServer.Start(port)`/`WireMockServerSettings.Port` (the direct counterpart of the sanctioned random-port `GraphWireMockFixture`) and `Mutex/Semaphore/EventWaitHandle.OpenExisting` (takes a named object without constructing it).
- Extra must-fire rows per branch: `ListenLocalhost`, `ListenAnyIP`, `Listen(IPEndPoint)`, named arguments, target-typed `new(..)`, `+`/interpolated/nested-`Combine`/`const` temp paths. Extra must-not-fire rows: `Listen` that is not Kestrel (`MeterListener`), unnamed primitives, `SemaphoreSlim`, unique temp paths, comment/string mentions.
- Derivation: collection-definition marker, partial class merged across two files, a base class between the test and `SharedHostTest`, qualified names, primary constructor, and the report naming file, class and fixture: each is a branch of the classifier.
- Required-constructs control (fails if a construct loses its last must-fire row) and two vacuity controls (random-port sites >= 5 and > 1000 files; consumer >= 1).

## Verification

- 72 new tests in the two classes (rules, controls, vacuity) pass; full `Spaarke.ArchTests` 3239 pass, 0 fail (6 m 12 s) before the final formatting edit; after it, the guards that scan `tests/**` (`SharedHost*`, `TestHostCredential`, `Adr038TestBan`, `WithWebHostBuilderRatchet`) 97 pass.
- Seeded mutations (classifier `IsZero` always true; fixed-temp-path always false; derivation check disabled): 21 of 72 controls fail, so the must-fire rows bite. Restored.
- `dotnet format --verify-no-changes` on both files clean (CRLF).
- Code-review finding fixed: syntax trees were retained for the process lifetime (F3); now parsed per enumeration. ADR-038 citation line added to both remarks (F2).
- Known limits (K-class), also in the class remarks: a fixed temp path through an identifier that is not a `const`/`static readonly` string passes; bare `UseKestrel()` (default port) and `ASPNETCORE_URLS` are not seen; types are matched by simple name.

rework: fix-round-1 task 003
