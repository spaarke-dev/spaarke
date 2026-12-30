# NodaTime on .NET 10 check (task 007)

> Spec: FR-02, NFR-11. Measured 2026-12-08 on SDK 10.0.404 (runtime 10.0.15, `global.json` roll-forward from 10.0.100). Probe, throwaway BFF copies and zips live only in the session scratchpad; nothing from them is in the repo. Task 100 adds the packages; this task edited neither `Directory.Packages.props` nor any csproj.

## 1. Recommendation (what task 100 should pin)

| Package id | Exact version | Use | Published | Targets | CVE status |
|---|---|---|---|---|---|
| `NodaTime` | **3.3.7** | `Spaarke.Rules` core (`LocalDate`, `DateTimeZone`, `Instant`) | 2026-10-28 | `net8.0`, `netstandard2.0` | none (see §4) |
| `NodaTime.Serialization.SystemTextJson` | **1.4.0** | only where a type with `LocalDate` / `Instant` crosses JSON (bundle, plan, API DTOs) | 2026-06-06 | `net6.0`, `netstandard2.0`; needs `NodaTime [3.0.0, 4.0.0)` | none |
| `NodaTime.Testing` | **3.3.7** | test projects only (`FakeClock`); must equal the `NodaTime` version, it depends on `NodaTime >= 3.3.7` | 2026-10-28 | `netstandard2.0` | none |

- **Verdict: NodaTime works on net10.0.** No net10.0-specific asset ships; the `net8.0` asset is selected, which is the normal forward-compatible resolution. The probe built with `TreatWarningsAsErrors` and ran clean on `net10.0` (§3).
- 3.3.7 is the newest stable 3.x and the newest stable release; there is no 4.x or pre-release of NodaTime on NuGet newer than 3.x. The NuGet floor `[3.0.0, 4.0.0)` of the serialisation package accepts 3.3.7.
- Use exact versions, never floating ranges (deterministic engine, NFR-01).
- `NodaTime.Serialization.SystemTextJson` is optional. The core has no JSON; add it only to the project that serialises NodaTime types, so `Spaarke.Rules` stays at one runtime package (NFR-11 "NodaTime is the only new runtime package expected"). If dates cross JSON only as ISO strings the project formats itself, skip it (+0.019 MB).
- The probe round-trips `LocalDate` as `"2026-02-28"` and `Instant` as `"2026-06-30T20:00:00Z"` with `ConfigureForNodaTime(DateTimeZoneProviders.Tzdb)`.

## 2. TZDB pin and update policy

Facts (verified): NodaTime embeds its own IANA tz data, so zone rules do not depend on the OS. NodaTime 3.3.7 embeds **TZDB 2026f** (`TzdbDateTimeZoneSource.Default.TzdbVersion`, `VersionId` = `TZDB: 2026f (mapping: 49)`). `https://nodatime.org/tzdb/latest.txt` points at `tzdb2026f.nzd` on 2026-12-08, so 3.3.7 is current. `TzdbDateTimeZoneSource.FromStream(Stream)` (load a specific `.nzd`) compiles on net10.0 (probe).

**Pin.**
1. **The exact `NodaTime` package version is the pin.** 3.3.7 = TZDB 2026f.
2. Always get zones from `new DateTimeZoneCache(TzdbDateTimeZoneSource.Default)` (or `DateTimeZoneProviders.Tzdb`). **Never** `DateTimeZoneProviders.Bcl` or `TimeZoneInfo`: they read the host OS tz data, which differs between a Windows dev machine, CI and Linux App Service.
3. Keep one constant in the core, `PinnedTzdbVersion = "2026f"`, and one unit test asserting `TzdbDateTimeZoneSource.Default.TzdbVersion == PinnedTzdbVersion`. A package bump that silently moves TZDB then fails CI (the probe's mismatch check exits 2 with `expected 2025c, got 2026f`).
4. Record `PinnedTzdbVersion` in the release bundle manifest and in each run's provenance. A plan is then reproducible: same inputs + same bundle + same TZDB = byte-identical output (NFR-01).

**Update policy.**
- TZDB moves only through a deliberate PR that bumps the `NodaTime` and `NodaTime.Testing` versions together, updates `PinnedTzdbVersion`, and re-runs the golden corpus. Never a floating range, never a Dependabot auto-merge for this package.
- Cadence: review at each quarterly dependency pass, and out of band when IANA announces a rule change for a zone an office uses (US, EPO/DE/NL, UK, JP, AU, CA). NodaTime has followed tzdata releases within days to weeks (3.3.x published 2026-01, 03, 04, 07, 09, 09, 10, 10).
- Effect of a TZDB bump on deadlines is narrow: a deadline is a `LocalDate` and date arithmetic does not touch TZDB. TZDB matters only when converting an `Instant` to the office's local date ("today", miss detection, event timestamps) near midnight or a DST change. The golden corpus should therefore carry office-zone instant cases (the probe's cases 04, 05, 09, 10 are the starting set).
- Not recommended for R1: decoupling TZDB from the package by checking a `.nzd` file into `content/`. It works (`FromStream`) but adds a binary artifact and a second pin. Revisit only if a customer needs a TZDB newer than the latest NodaTime release.

## 3. Probe: net10.0 build and results

- Project: console app, `net10.0`, `TreatWarningsAsErrors=true`, the three packages above. **`dotnet build -c Release`: Build succeeded, 0 warnings, 0 errors** (SDK 10.0.404, runtime 10.0.15). An earlier build with the SDK 11.0.100 default also succeeded; the SDK 10 result is the one that counts.
- Ran with an explicit pin argument: `Probe.dll 2026f` exits 0; `Probe.dll 2025c` exits 2 with the mismatch message.
- Output hash: `475C0316721252FFE453350B6BABC869578CB7677A4E3F6EBEBD95A35D2C9113`, identical on four runs: default culture, a second default run, `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1`, and a `de-DE` thread culture.
- Ten sample dates plus extras (TZDB 2026f):

| # | Case | Result |
|---|---|---|
| 01 | 2026-01-31 `PlusMonths(1)` | 2026-02-28 (clamps to month end) |
| 02 | 2024-01-31 `PlusMonths(1)` | 2024-02-29 (leap year) |
| 03 | 2026-01-31 `PlusMonths(1).PlusMonths(1)` vs `PlusMonths(2)` | 2026-03-28 vs 2026-03-31 (not associative: the formula must not chain month steps) |
| 04 | Instant 2026-06-30T20:00Z, UTC date vs Asia/Tokyo date | 2026-06-30 vs 2026-07-01 (office-zone date differs from UTC date) |
| 05 | America/New_York 2026-03-08 02:30 (spring-forward gap), `InZoneLeniently` | 2026-03-08T03:30 -04 |
| 06 | 2026-12-26 (Saturday), roll forward over weekend | 2026-12-28 (Monday) |
| 07 | 2025-11-30 `PlusMonths(3)` | 2026-02-28 |
| 08 | 2026-08-31 `PlusMonths(6)` | 2027-02-28 |
| 09 | Europe/Berlin 2026-10-25 02:30 (ambiguous, autumn), `AtLeniently` | date 2026-10-25, earlier offset +2h |
| 10 | Instant 2026-12-31T14:30Z in Australia/Sydney | 2027-01-01 |
| 11, 12 | `System.Text.Json` with `ConfigureForNodaTime` | `{"due":"2026-02-28","at":"2026-06-30T20:00:00Z"}`; `LocalDate` round trip equal |
| 13 | `FakeClock` at 2026-03-01T04:30Z, date in New York vs UTC | 2026-02-28 vs 2026-03-01 |
| 14 | BCL `DateOnly(2026,1,31).AddMonths(1)` | 2026-02-28 (matches NodaTime on month end) |

**Findings for task 100 (implementation traps):**
1. **Never use the default `LocalDate.ToString()` / `ZonedDateTime.ToString()` in anything that is hashed, logged as evidence or compared.** My first probe used them: output was `Saturday, February 28, 2026` and the hash changed under invariant globalization (`C7261DEF...` vs `57ADEE10...`). Always format with `LocalDatePattern.Iso` (or the invariant ISO patterns). This belongs in the purity guard of task 100 as a banned call.
2. Month addition is `PlusMonths` on `LocalDate`, with clamping; `DateOnly.AddMonths` agrees on the cases tried (so the BCL `DateOnly` fallback named in design.md, NodaTime bullet, is viable), but NodaTime also gives `Period`, `DateTimeZone` and `Instant` conversions, which `DateOnly` lacks. Recommendation: keep NodaTime (FR-02).
3. Use `DateTimeZoneCache(TzdbDateTimeZoneSource.Default)`, not `DateTimeZoneProviders.Bcl` (§2).
4. Not run on Linux. The probe ran on Windows only. Embedded TZDB makes zone data host-independent, but the first CI run on Linux should repeat the hash comparison.

## 4. CVE and advisory check

| Check | Result |
|---|---|
| `dotnet list package --vulnerable --include-transitive` on the probe (NodaTime 3.3.7, Serialization 1.4.0, Testing 3.3.7, net10.0) | no vulnerable packages |
| Same command on the BFF built from master `0797891e33` | no vulnerable packages |
| Same command on that BFF with `NodaTime` and `NodaTime.Serialization.SystemTextJson` added | no vulnerable packages; **no new HIGH** (NFR-11, bff-hygiene item 5) |
| NuGet registration `vulnerabilities` field for the three pinned versions | empty |
| GitHub Advisory Database (`gh api advisories?ecosystem=nuget&affects=<id>`) for `nodatime`, `nodatime.serialization.systemtextjson`, `nodatime.testing` | 0 advisories each |
| `gh api repos/nodatime/nodatime/security-advisories` | 0 |

Transitive dependencies added: `System.Runtime.CompilerServices.Unsafe` is only a netstandard2.0 dependency (not used on net10.0); `System.Text.Json >= 8.0.5` of the serialisation package is satisfied by the net10 framework. No escalation trigger fired.

## 5. Publish-size delta (NFR-11, ADR-029)

Convention (all five fields, per `azure-deployment.md`): command `dotnet publish -c Release src/server/api/Sprk.Bff.Api/ -o deploy/api-publish/`; framework-dependent `linux-x64` (from the csproj); Release; `Compress-Archive -CompressionLevel Optimal` over `deploy/api-publish/*`; PDBs included unless stated. Baseline is a fresh `git archive` of master `0797891e33` (the merge-base of this branch) extracted outside the repo, not a recorded number. The "with" variants are the same tree with only the package references added to `Sprk.Bff.Api.csproj` in the copy.

| Variant | Files | Uncompressed (MB) | Compressed incl. PDBs (MB) | Compressed excl. PDBs (MB) |
|---|---|---|---|---|
| master baseline | 186 | 139.530 | 42.095 (44,140,200 B) | 40.043 (41,987,656 B) |
| + `NodaTime` 3.3.7 | 187 | 140.040 | 42.296 | 40.244 |
| + `NodaTime` + `Serialization.SystemTextJson` 1.4.0 | 188 | 140.075 | 42.315 | 40.263 |

**Delta: +0.201 MB compressed (NodaTime alone), +0.220 MB with the serialisation package; +0.545 MB uncompressed.** Same with or without PDBs (NodaTime ships no PDB in the package). `NodaTime.dll` is 533,864 B, the serialisation DLL 35,784 B; no `runtimes/` folder added. This is far under the +5 MB escalation trigger and the 55 / 60 MB thresholds. NodaTime.Testing is test-only and not in the publish.

Note: this baseline (42.10 MB) is not comparable with the ADR-029 figure of 49.63 MB (2026-07-08, different tree and lineage); only the same-method delta is meaningful. Task 100's own BFF-touching PR must still measure its publish delta (it adds `Spaarke.Rules` and more than NodaTime).

## 6. Acceptance criteria

1. Package ids, exact versions, CVE status: met (§1, §4).
2. TZDB pin and update policy: met (§2).
3. Measured publish-size delta in MB: met, +0.201 / +0.220 MB (§5).
4. Probe net10.0 build result: met, succeeded with 0 warnings and 0 errors (§3).
5. Negative, nothing added to the repo except this note: met (see "Deviations and handoff"; the POML status edit is the only other change).
6. Negative, `Directory.Packages.props` unchanged: met, and note that **the file does not exist** at this HEAD.

## 7. Deviations and handoff for task 100

- **No `Directory.Packages.props` exists at master `0797891e33` or this branch's HEAD** (not tracked; no `ManagePackageVersionsCentrally` in any csproj). The BFF pins versions inline in `Sprk.Bff.Api.csproj`. The task text assumes central package management. Task 003 was editing a `Directory.Packages.props` at the time; if it lands, add the versions there, otherwise add `<PackageReference Include="NodaTime" Version="3.3.7" />` inline in `Spaarke.Rules.csproj` (and the serialisation package only where JSON needs it, `NodaTime.Testing` 3.3.7 in `Spaarke.Rules.Tests.csproj`).
- **The `researcher` agent was not used.** The launch was refused (concurrent sub-agent limit). The platform facts were gathered directly from the NuGet v3 API (versions, publish dates, target frameworks, vulnerabilities), the GitHub Advisory API, `nodatime.org/tzdb/latest.txt` and the probe itself. `knowledge/` has no NodaTime or TZDB content (searched). All facts above were measured or fetched on 2026-12-08, none taken from memory.
- No `.nzd` file was downloaded; only the text pointer `latest.txt` was read.
- `TASK-INDEX.md` and `current-task.md` were deliberately not edited (parallel run); the main session sets task 007 to `✅ [done]` and runs `pwsh scripts/check-task-status-drift.ps1`.
- Not done: Linux run of the probe; a project-level publish of `Spaarke.Rules` (does not exist yet).

rework: none task 007
