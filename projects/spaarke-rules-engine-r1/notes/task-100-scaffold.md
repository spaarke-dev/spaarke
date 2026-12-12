# Task 100 notes: `Spaarke.Rules` scaffold and purity guard

> Spec NFR-01, FR-01..FR-09. Built 2026-12-08 on SDK 10.0.404. Status of the work: scaffold, tests and guard done; see section 5 for what the main session still owes.

## 1. What was built

| Path | Purpose |
|---|---|
| `src/server/shared/Spaarke.Rules/Spaarke.Rules.csproj` | net10.0, nullable, warnings as errors; one package, `NodaTime` 3.3.7 (inline pin) |
| `src/server/shared/Spaarke.Rules/PinnedTimeZoneData.cs` | `PinnedTzdbVersion = "2026f"` and `Zones` (`DateTimeZoneCache` over `TzdbDateTimeZoneSource.Default`) |
| `src/server/shared/Spaarke.Rules/{Model,Canonical,Dates,Calendars,Validation,Plans,Evaluation,Analysis,Explanation,Timeline,SignalMap}/Namespace.cs` | Placeholder namespace files. Delete each when its first real type lands |
| `src/server/shared/Spaarke.Rules/README.md` | Purity rules, layout, TZDB pin |
| `tests/unit/Spaarke.Rules.Tests/` | net10.0 xUnit project, `Scaffold/ScaffoldTests.cs` (4 tests). Packages as `Spaarke.Scheduling.Tests` plus `NodaTime.Testing` 3.3.7 |
| `tests/Spaarke.ArchTests/RulesPurityTests.cs` | The purity guard, 13 tests (3 on the product, 10 controls). Hardened 2026-12-08 after review (F2-1..F2-3, section 2) |
| `tests/Spaarke.ArchTests/Spaarke.ArchTests.csproj` | New `ProjectReference` to `Spaarke.Rules` (no cycle: the core references nothing) |
| `Spaarke.sln` | Both new projects added, under the existing `shared` and `unit` solution folders |
| `src/server/shared/CLAUDE.md` | One table row and one test line for the new library |

## 2. The purity guard (what it checks, what it does not)

Three checks on the BUILT product, so a comment or a string cannot hide or fake a violation:

1. **Referenced assemblies** of `Spaarke.Rules`: fails on `Microsoft.PowerPlatform.Dataverse*`, `Microsoft.Xrm*`, `Spaarke.Dataverse`, `Spaarke.Core`, `Spaarke.Scheduling`, `Sprk.*`, `Microsoft.AspNetCore*`, `System.Net.*` (every network assembly). A prefix ends at a name boundary: the name equals it or the next character is `.`; a prefix that ends in `.` matches any continuation. `Spaarke.CoreTools` no longer matches `Spaarke.Core` (no existing prefix relied on the old loose match).
2. **Compiled IL** of every type (through `IlCallScan`, the one IL reader): fails on
   - clock: `DateTime.Now/UtcNow/Today`, `DateTimeOffset.Now/UtcNow`, `TimeProvider`, `NodaTime.SystemClock`;
   - host: `System.Environment`, `System.IO.File/Directory/FileStream/FileInfo/DirectoryInfo/FileSystemInfo/DriveInfo`, the `StreamReader`/`StreamWriter` constructors whose first parameter is a path string (the `Stream` ones are fine), `HttpClient`;
   - zones: `TimeZoneInfo`, `DateTimeZoneProviders.Bcl`, `BclDateTimeZone`, `DateTime.ToLocalTime/ToUniversalTime`, `DateTimeOffset.ToLocalTime/LocalDateTime`;
   - randomness and timing: `Guid.NewGuid/CreateVersion7`, `System.Random` (all members, seeded too), `RandomNumberGenerator`, `Stopwatch`;
   - thread culture: `CultureInfo.CurrentCulture/CurrentUICulture/InstalledUICulture/DefaultThreadCurrentCulture/DefaultThreadCurrentUICulture`, `Thread.CurrentCulture/CurrentUICulture`, every NodaTime `*Pattern.CreateWithCurrentCulture`;
   - culture-sensitive default formatting of a NodaTime value (task 007 trap): `ToString()`, string interpolation (`AppendFormatted<T>` on ANY type marked `[InterpolatedStringHandler]`: string, `StringBuilder.Append($"..")`, `Span.TryWrite`, the `Debug` handlers), `string.Join<T>`/`string.Concat<T>`/`StringBuilder.AppendJoin<T>` with a NodaTime type argument, `box` (string.Concat/Format of an object). NodaTime types: `LocalDate`, `LocalDateTime`, `LocalTime`, `YearMonth`, `ZonedDateTime`, `OffsetDateTime`, `OffsetDate`, `OffsetTime`, `Instant`, `Offset`, `Duration`. A 11-culture probe showed `LocalDate`, `LocalDateTime`, `LocalTime` and `YearMonth` really differ; `AnnualDate`, `Period`, `Interval` and `DateInterval` print the same under all 11 and are not listed.
3. **Project file**: no `ProjectReference`; no package but `NodaTime` (ADR-029, NFR-11).

Controls (all in `RulesPurityTests.cs`): must-fire fixtures for clock, host and zone, and format (one method per formatting route), plus `RulesPurityControlFormatMore` (13 routes) and `RulesPurityControlHostMore` (18 routes) and an assembly-prefix boundary control; the reference check run on the ArchTests assembly itself (which does reference Dataverse and ASP.NET); the project-file check run on a seeded csproj string. Must-not-fire: a clean fixture (ISO pattern, invariant `ToString(pattern, culture)`, `PlusMonths`, pinned zones, `DateTime` as a constant, an `int` interpolation, a `Dictionary<LocalDate,int>`, `StreamReader`/`StreamWriter` over a `Stream`, `CreateWithInvariantCulture`, `Create(text, namedCulture)`, `string.Join` over strings and ints, `DateTimeOffset.ToUniversalTime`, `Guid.Parse`), a NodaTime-only csproj, and the product itself.

Seeded-violation check on the real product (temporary file `Dates/ZzSeed.cs`, since removed): `$"{localDate}" + DateTime.Now` made `RulesCompiledCodeIsPure` fail naming `clock: System.DateTime::get_Now` and `format: interpolation of NodaTime.LocalDate`.

Second plant, after the F2-1..F2-3 hardening (temporary `ZzPlantedPurityViolations.cs`, since deleted): every reviewer pattern (StringBuilder interpolation, `string.Join` over `LocalDate[]` and `IEnumerable<LocalDate>` including one inside a lambda, `CreateWithCurrentCulture`, `CultureInfo.CurrentCulture/CurrentUICulture`, `YearMonth.ToString()`, `StreamReader/StreamWriter/FileStream/FileInfo/DirectoryInfo`, `Dns.GetHostName`, `ToLocalTime`, `LocalDateTime`, `DateTime.Today`, `Guid.NewGuid`, `Random`, `Random.Shared`, `RandomNumberGenerator`, `Stopwatch`) made `RulesCompiledCodeIsPure` and `RulesReferencesNoForbiddenAssembly` fail, each named. The first reproduction of each gap was a clean pass at 10/10.

**Known limits (K-class, not defects on a real path).**
- A call through reflection, a delegate or a dynamic call is not seen.
- Only `Spaarke.Rules`' own bodies are read; a banned call inside NodaTime or the framework is out of reach (including `System.Net.WebUtility`, which lives in the base library and is pure).
- A time source or `IClock` passed in as a parameter is the design, not a violation.
- The guard does not read arguments: `ToString(pattern, null)` (null provider = thread culture) is not seen. `ToString(pattern, CultureInfo.CurrentCulture)` is caught, but only because the getter is banned.
- A generic `T : IFormattable` formatted through a type parameter, and culture-bound parsing (`DateTime.Parse(string)`, `int.Parse(string)`), are not seen. `int.ToString()` is not banned.
- A call inside a lambda of a must-fire fixture is not scanned (fixtures are read without their nested types); the product scan reads nested types, so a lambda in `Spaarke.Rules` IS scanned (proved by the 2026-12-08 plant).
- The csproj check reads `Spaarke.Rules.csproj` only. A package from `Directory.Build.props`, an import, or NodaTime's own dependencies is not seen there; the referenced-assembly check still catches what reaches the compiled code.
- Other nondeterminism left to review: `Process`, `Thread.Sleep`, `Task.Delay`, `Path.GetTempPath/GetFullPath/GetRandomFileName`, `AppContext`, `Console`, `GC`.
- `Random` is banned including seeded use, although a seeded sequence is stable in practice.
- `InterpolatedStringHandler` ctor with an `IFormatProvider` (for example `string.Create(CultureInfo.InvariantCulture, $"{date}")`) names its culture but is still flagged: the check sees `AppendFormatted<LocalDate>`, not the provider. Use `LocalDatePattern.Iso` instead.
- `ToString(pattern, CultureInfo.CurrentCulture)` names a culture and is not banned; the guard cannot judge which culture.
- `DateTime` as plain data is allowed. FR-02 ("no DateTime arithmetic") stays a review rule. If wanted, ban `System.DateTime` and `DateTimeOffset` wholesale by adding rows to `Banned`.
- Boxing a NodaTime value is banned even when the object is not formatted (for example `object.Equals`). The failure message says how to proceed; revisit if a real case appears.
- `ToString()` of a struct compiles to `constrained. <struct> callvirt Object::ToString()`, so the declaring type is `Object`; the guard reads the `constrained.` operand. This was found by the first control run, which is why the controls matter.

## 3. Deviations from the POML

1. **No central package management.** The POML goal and one acceptance criterion say "through `Directory.Packages.props`, no version in the csproj". The task-007 constraint (which the brief says wins) and the repo state say otherwise: there is no `Directory.Packages.props` and no `ManagePackageVersionsCentrally` anywhere, and the constraint forbids introducing it in this task. NodaTime 3.3.7 is pinned inline in `Spaarke.Rules.csproj`, `NodaTime.Testing` 3.3.7 inline in `Spaarke.Rules.Tests.csproj`. If CPM is ever adopted, move both together with `PinnedTzdbVersion`.
2. **`NodaTime.Serialization.SystemTextJson` not added.** No NodaTime type crosses JSON in the scaffold. The project-file guard would fail if a later task added it, which is the intended prompt to escalate or amend the allowed list (NFR-11 says NodaTime is the only new runtime package).
3. **Tests sit in `Scaffold/`**, per the ADR-038 constraint "tests go in `{Area}/`", not at the project root.
4. **`PinnedTimeZoneData.Zones`** is a small addition beyond the constant: it makes the "use `TzdbDateTimeZoneSource.Default`, never the BCL provider" rule one call site and gives the guard something real to read (non-vacuity assertion).
5. **`NodaTime.Testing`** was added to the test project because the constraint says to pin it; the scaffold's `TimeEntersAsAnArgument` test uses `FakeClock`.
6. The `Spaarke.Rules.Migration` tool and its tests from task 003 were **not** added to `Spaarke.sln` (task 203 does that).

## 4. ADR-038 KEEP-path Path A request (spec U-17, open owner question, not blocking)

**Request.** Grant `tests/unit/Spaarke.Rules.Tests/**` a project exception (root CLAUDE.md section 6.5, Path A) so `/test-diet` and the Step 9.5 path check treat it as deletion-protected like a KEEP path.

**Why it is not already covered.** ADR-038 section 2 lists eight KEEP paths. `tests/unit/domain/**` is the home for pure domain logic, but that folder has no project of its own: it compiles into `Sprk.Bff.Api.Tests.csproj`, which references the BFF. The rules core exists so the content CLI and the migration tool can share it without referencing `Sprk.Bff.Api` (spec ADR Tensions row 2), so its tests cannot live in the BFF test project. `tests/Spaarke.ArchTests/**` (KEEP, A1) holds the structural guard but not the behavioural suites.

**Precedent.** `tests/unit/Spaarke.Scheduling.Tests/` tests the shared library `Spaarke.Scheduling` in its own project outside every KEEP path. The ADR's own consequence section names it with the other unit-test projects (the ~7,900-test legacy base), and tests/CLAUDE.md grandfathers legacy tests outside the KEEP folders.

**What the tests are.** The date golden corpus (task 002, 019), property and mutation suites, the explanation and canonical-JSON byte-identity tests: pure, deterministic, no mocks of `IServiceClient` or `HttpMessageHandler` (so none of B1-B5). They are the regression net for FR-01..FR-09 and for the engine's byte-identical output (NFR-01), which no other test covers. Deleting them would leave the engine unguarded.

**Ask.** The same exception for `tests/unit/Spaarke.Rules.Migration.Tests/` (task 003, 107 tests), per U-17. Until decided: `/test-diet` must not delete either project (also recorded in the project CLAUDE.md gotchas).

**Operator action.** Raise U-17 with the owner. Task 100 does not block on it. Escalation trigger "owner rejects the KEEP-path exception" is not fired.

## 5. Handoff

- **TASK-INDEX.md**: set task 100 to `✅ [done]`, then run `pwsh scripts/check-task-status-drift.ps1`. This session did not edit `TASK-INDEX.md` or `current-task.md` (brief). The POML `<status>` is set to completed.
- **BFF publish-size delta (NFR-11, ADR-029)**: not measured. `Sprk.Bff.Api` does not reference `Spaarke.Rules` yet, so its publish output is unchanged (delta 0 MB by construction). Task 007 measured +0.201 MB compressed for NodaTime alone. The task that first references `Spaarke.Rules` from the BFF (task 210 or the first consumer) must measure the delta against a fresh master build.
- **`Spaarke.sln` build**: the solution now builds both new projects. `Spaarke.ArchTests` is not in the solution (tests/CLAUDE.md).
- **For later tasks**: add real types in the area folders and delete the matching `Namespace.cs`. Never reference a package or project from `Spaarke.Rules` without an escalation (the guard fails). Format dates only through `LocalDatePattern.Iso`. Get zones only from `PinnedTimeZoneData.Zones`. Tests go in `tests/unit/Spaarke.Rules.Tests/{Area}/`.

rework: none task 100
