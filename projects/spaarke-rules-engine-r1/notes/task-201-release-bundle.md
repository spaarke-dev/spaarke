# Task 201: release bundle builder (`build-bundle`)

> Code: `src/server/tools/Spaarke.Rules.Cli/Commands/BuildBundleCommand.cs`, `Bundle/{BundleBuilder,BundleOptions,BundleEnvironment}.cs`; `ContentTree.Artifacts` (the one reader, no second loader); core: `src/server/shared/Spaarke.Rules/Model/ReleaseManifest.cs` (new file, the 201/210 contract). Tests: `tests/unit/Spaarke.Rules.Cli.Tests/Bundle/BuildBundleCommandTests.cs`, `tests/unit/Spaarke.Rules.Tests/Model/ReleaseManifestTests.cs`.

## Command

```
Spaarke.Rules.Cli build-bundle [content-folder] --release-id id --version-label label
    [--effective-date yyyy-MM-dd] [--out folder] [--engine-version v] [--record-build-time] [--updatable-field path]...
```

1. `ContentTree.Load` then `ValidateCommand.Check` at the Publish stage (exactly `validate`). Any error: exit 1, prints the findings and `No bundle was built.`, **writes nothing** (an earlier bundle in the folder stays).
2. No error: `BundleBuilder.Build` packs the tree's files (`ContentTree.Artifacts`, read once by the loaders) into `bundle.json` and `manifest.json` in `--out` (default `{content}/releases/{version-label}`).
3. Usage errors (exit 2): missing `--release-id` or `--version-label`; an id, label or date `ReleaseManifest.ValidateIdentity` refuses; empty `--engine-version`; unknown option; no content folder.

## Bundle format (`bundleFormat` 1.0)

One canonical JSON document (task 101, RFC 8785; the file's bytes are their own canonical form, no BOM, no whitespace, no trailing newline), so **bundle hash = `sha256:` + SHA-256 of the file**:

```
{"artifacts":[{"content":{...canonical file...},"hash":"sha256:..","kind":"rule","path":"rules/US/PAT/x.json"}, ...],
 "bundleFormat":"1.0","release":{"effectiveDate":"..","id":"..","versionLabel":".."},"schemaVersion":"1.0"}
```

Artifacts are in ordinal order of path. Kinds: `calendar`, `catalog`, `parameters`, `rule`, `signalMap`. Each artifact's `hash` is the content hash of its canonical JSON (the same value as the manifest's). Hashed part = canonical content of the files + release id, label and optional effective date. No timestamp, no machine path, no culture. (A calendar's own `recordedAt` is content.) Engine and date-library versions are build facts: manifest only.

## Manifest (`manifest.json`, `ReleaseManifest` in the core)

Indented, LF, one trailing LF, fixed property order: `manifestFormat`, `releaseId`, `versionLabel`, `effectiveDate?`, `schemaVersion`, `engineVersion`, `dateLibraryVersion` (`NodaTime 3.3.7`), `tzdbVersion` (`PinnedTimeZoneData.PinnedTzdbVersion`), `bundleHash`, `bundleBytes`, `assuranceCounts` (the three draft tiers plus `verified`, always 0 in R1), `calendars[]` (id, office, kind, calendarVersion, coverageFrom, coverageTo, **provisionalDays**, a union lists its members' days), `artifacts[]` (kind, path, hash, bytes, assurance), `builtAt?` (only with `--record-build-time`; outside the hash).

The core type also gives the importer (210): `ReleaseManifest.Parse` (strict; unknown property, missing property, wrong type, unsorted or repeated artifacts, counts that do not add up and bad hashes are refused with a pointer), `Validate`, `ToUtf8`, `ValidateIdentity` and **`FindBundleMismatch(bundleBytes)`** (size, then hash; the clear error FR-13 asks for on a tampered bundle). Pure: bytes and strings only.

## Decisions and deviations

1. **`ReleaseManifest.cs` is a new file in the core**, which the dispatch said not to edit. It is the POML's own output (`src/server/shared/Spaarke.Rules/Model/ReleaseManifest.cs`, shared with 210) and no existing core file was touched. Purity ArchTest result is in the verify section.
2. **Engine version** has no constant anywhere (the BFF supplies `EvaluationSettings.EngineVersion`). Default: the `Spaarke.Rules` assembly's informational version without `+metadata` (today `1.0.0`); `--engine-version` overrides. OQ-201-1 below.
3. **Build time**: not recorded by default, so the manifest too is reproducible. `--record-build-time` writes it to the manifest only. The command takes a `TimeProvider` (internal overload) so the "two clock times" test is real; the core cannot hold a clock (purity), so `ReleaseManifest.BuiltAt` is a caller-supplied `Instant?`.
4. **Collector = `ContentTree.Artifacts`**: the loaders record each file's text as they read it (one new list and a `Read` helper in `ContentTree.cs`); the builder opens no file. A file that does not load is still listed, and its load finding stops the build.
5. **Assurance** is read from each file's top-level `assurance` (all five content schemas have it). A file without one of the three tiers is `BUNDLE-ASSURANCE`; a file the canonical form refuses (duplicate key, a number that would round) is `BUNDLE-CANONICAL`. Both stop the build (defence in depth behind the validator).
6. **Provisional days** (task 204): per calendar the closed days with `provisional: true` and not withdrawn; the EPO union shows its members' days (what a roll over EPO would hit). The production USPTO list starts 2027, EPO 2028.
7. **Size limit**: `sprk_storedfile.sprk_sizebytes` is 0 .. 2,147,483,647 (data-model doc). `BundleBuilder.StoredFileMaxBytes` enforces it (`BUNDLE-SIZE`, exit 1). Real size: the seed (7 files) is 156 KB; design estimate 10 to 20 MB for the full library. No escalation needed.
8. **No signing** (assumption A2): the hash is the check. Atomicity: the two files are written one after the other; a failure between them leaves a pair the importer's hash check refuses.
9. README "Layout and the CLI" is not updated here (not in this task's file list): see hand-offs.
10. **Adversarial review (one pass, `adversarial-reviewer`) and what was done with it.**
    - F4 purity ArchTest red (the record's generated `PrintMembers` called `Instant.ToString()`): fixed with an explicit `PrintMembers` (test `ToString_IsTheIdentity`).
    - F1 invalid UTF-8 in a content file was replaced by U+FFFD and shipped (two files, one hash): `ContentTree` reads strictly; the file is `LAYOUT-FILE-ENCODING`, exit 1 (this also hardens `validate` and `analyze`).
    - F1 `X.JSON` was read on Windows and skipped on Linux, a nested file under a top-level-only folder was silently dropped: `ContentTree.Files` now looks at every file; `LAYOUT-FILE-EXTENSION` and `LAYOUT-FILE-NESTED` errors.
    - F2 `FindBundleMismatch` only checked size and hash, so an edited manifest (a draft "promoted" by changing its label) passed: it now also compares the bundle's format, schema version, release id, label, effective date and every artifact's kind, path, declared hash (recomputed from the content) and assurance to the manifest. The bundle format constant moved to the core (`SupportedBundleFormat`).
    - F2 the size guard could not fire and its test was a tautology: `Build` takes `maxBytes` (default the storedfile limit); the test lowers it. A `byte[]` cannot exceed 2,147,483,647 anyway, so the guard is a documented limit, not a reachable one today.
    - K2 second canonical pass could throw on a file near the depth limit: now a `BUNDLE-CANONICAL` finding. Non-atomic writes: both files are written under `.tmp` names and moved. Two labels differing only by case or a trailing dot share a folder on Windows: not fixed (K2).
    - K, not fixed: the manifest's calendar list, versions and `builtAt` are not re-derived from the bundle by `FindBundleMismatch` (unsigned until A2); `engineVersion` source (OQ-201-1); `ReleaseAssuranceTiers` repeats the `ContentAssurance` spellings (the manifest reads strings, the core's enum lives in the content models).

## Hand-offs

| To | What |
|---|---|
| 210 (importer) | Read `manifest.json` with `ReleaseManifest.Parse`; call `FindBundleMismatch(bundleBytes)` on import and on every load; per artifact, `bundle.artifacts[i].hash` must equal `manifest.artifacts[i].hash` and `ContentHash.OfCanonicalBytes(canonical(content))`. `sprk_ruleset` row: release id, label, `bundleHash`, `schemaVersion`, effective date. `sprk_storedfile` Purpose 100000005 "Rules release bundle", parent lookups `sprk_ruleset` and `sprk_rulesimulation`, and the ebilling-r1 review items are 210's (policy-store-fit 10.3). The importer must wait for Servable (malware scan) before loading |
| 202 (CI) | Build twice into two folders and compare `manifest.bundleHash`; `build-bundle` runs validate itself, so run it after `validate`, `analyze`, `golden` |
| 212 | `build-bundle content/docketing --release-id docketing/us/2027.Q1-draft --version-label 2027.Q1-draft --effective-date ...` writes `releases/2027.Q1-draft/{bundle,manifest}.json`; "zero verified" is `assuranceCounts.verified` = 0; per-area and per-tier counts come from `artifacts[].path` and `.assurance` |
| main session | Add a `build-bundle` paragraph to `content/docketing/README.md` "Layout and the CLI" (not in 201's list) |

## Owner questions

- **OQ-201-1** Where does the engine version live? Today: the `Spaarke.Rules` assembly version, overridable. The BFF stamps `EvaluationSettings.EngineVersion` from somewhere else; both should read one constant.
- **OQ-201-2** Effective date is optional in the CLI (a draft needs none). Should `build-bundle` require it for a non-draft label?

## Verify

See the verify block in the completion report (build, tests, purity). Mutation checks (production code broken on purpose, bundle tests red, then restored): validation skipped (3 fail), a timestamp in the bundle header (9 fail), file order not sorted (2 fail), rule content not packed (1 fail), provisional filter dropped (1 fail), `FindBundleMismatch` always null (1 fail).
