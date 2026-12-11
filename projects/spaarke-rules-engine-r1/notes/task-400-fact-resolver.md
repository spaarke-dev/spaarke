# Task 400: fact resolver (IP read-model adapter and fixture reader)

> spaarke-rules-engine-r1, written 2026-12-08. Code: `src/server/api/Sprk.Bff.Api/Services/Rules/Facts/`. Tests: see section 7. No DI registration (task 401 registers). No Dataverse write, no deployment.

## 1. Placement Justification (root CLAUDE.md section 10, `.claude/constraints/bff-extensions.md`)

The BFF (design section 16.3): fact reads run under the caller's identity and the U-01 seams, and feed the evaluation job (ADR-004), all of which live in the BFF. The pure mapping logic is small and stays with its only consumer; the pure evaluator types stay in `Spaarke.Rules`. ADR-052: no workload of its own (a read, run inside the evaluation job or a request). No new endpoint, no new package, no background work, no AI dependency (no CRUD-to-AI dependency added). ADRs: 001 (n/a, no endpoint), 003, 010, 015, 018, 044. Hot-path: BFF `*.csproj` (one `ProjectReference`).

## 2. Section 11 answers (new surface)

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `IFactResolver` (+ `FactRequest`, `FactCaller`, `FactResolution`) | IP 061 owns the facts read; nothing in the BFF resolves engine facts (CAPABILITY-INDEX and Grep: none) | The engine consumes the IP read and does not re-implement it; the interface is the seam with two real implementations (fixture, IP) | The evaluator has no input (FR-03) |
| `IpFactResolver` | IP 061 (not merged: no type exists yet) | Thin adapter only; the read stays IP's | No IP-backed facts once IP 061 ships |
| `IIpFactSource` (port) | IP's recommended `IIpFactReader` (IP OQ-1), not in code yet | Cannot extend a type that does not exist; when IP 061 merges its seam implements this port or replaces it (rename, same JSON document) | Adapter and the security test (a fake IP service that denies the caller) cannot be written before IP 061 |
| `FixtureFactResolver` | `content/docketing/golden/facts/` (task 011) | Reads the fixtures, no new data | No facts in tests or in environments without the IP module |
| `FactResolverSelector` (+ `FactResolverOptions`) | ADR-018 flag convention (`*Options.Enabled`) | A selection flag, not a per-service flag (ADR-018 "flag the selection"): one option, `Rules:Facts:IpAdapterEnabled`, default false | Flag-off "IP never called" would be untestable and left to the registration |
| `IpFactMapper` (internal), `FactSnapshot`, `NullFact` | `Spaarke.Rules.Evaluation.FactSnapshot` (the engine's facts) | The BFF snapshot wraps it and adds the as-of, source, version and null-fact report; the engine type has no place for them | Unknown nulls could not be reported, the evaluator would not know which source answered |
| DI registrations | none added | n/a | Task 401 registers the selector as `IFactResolver` |

## 3. Decisions (deviations from the POML are marked D)

1. **D: contract 1.3.0.** The POML says 1.2.0. The IP contract is now 1.3.0 (agreed 2026-12-08, additive: `renewal.*`, `parentChain`). The reader accepts MAJOR 1 (1.2.0 and 1.3.0 tested); any other MAJOR throws `FactContractVersionException` (`ip.contract.versionUnsupported`): the escalation trigger "a shape other than 1.x" is a hard stop, not an adaptation. The fixtures are still 1.2.0 (no `renewal.*`, see hand-off to 109).
2. **Mapping.** Engine fact = `asset.` + contract path (fixtures README). Same flattening as task 107's golden runner (so evaluator tests and the resolver agree); `_`-prefixed keys and snapshot metadata are dropped. Collections of objects are not scalar facts (the engine snapshot cannot hold them); a list of strings is a code list.
3. **Null semantics (G-1 still open).** A null the source reports is held as `FactValue.Null` and listed in `FactSnapshot.NullFacts` (name and meaning, never a value, ADR-015). Never replaced by a default. Meaning is conservative: `NotApplicable` only where the contract itself says so (type-specific facts on another IP type, 1.6; closed reason on a right that is not Closed, 1.4; designation date off the Madrid/Hague designation routes, 1.5); every other null is `Unknown` ("cannot evaluate" is the safe reading). A fact the document does not hold stays missing (the evaluator reports it). The distinction will tighten when IP settles G-1.
4. **Snapshot instant is an input**: `FactRequest.AsOf`. The document's own `asOf` is dropped.
5. **Links for `linkDate`.** Task 107 hand-off asked the resolver to select links. Rule applied: OUTGOING and `claimed: true` (a link without `claimed` is unclaimed, contract 1.10; alignment note observation on `lnk-pct-prio-outside`). INCOMING links never give this right an anchor date. Question Q-400-1.
6. **Family.** `FactRequest.FamilyId` optional; a right not in that family is not found (never widens access). A document for another right than asked is not found and logged (`rules.facts.mismatch`).
7. **Identity (OQ-2, uac-r2 conditions of 2026-12-08).** `FactCaller` is `User` (principal) or `BackgroundSystem`. It goes to `IIpFactSource` unchanged; the source owns the access check (request path: check as the user, read app-only; background: BFF managed identity, walled rights readable, results only into same-family writes or section 3c outputs). Not found and forbidden are one shared value `FactResolution.NotFound`: no existence signal, no partial or nulled facts. Per-right reads, so a batch caller leaves unreadable rights out.
8. **Flag.** `FactResolverSelector` owns `Rules:Facts:IpAdapterEnabled` (default false in every environment). Off: `IpFactResolver` is never called. On: IP only, never a fallback to fixtures (a denied right does not fall back to fixture facts; tested).
9. **Fixture reader** needs `Rules:Facts:FixtureDirectory`. A missing or unset folder throws on the first read (names the setting) rather than answering "not found" for everything. Fixtures ignore the caller (public synthetic data).
10. **Tests placed on KEEP paths (D).** The dispatch listed `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Facts/`; `tests/CLAUDE.md` and ADR-038 say new files go under a KEEP path (the POML constraint itself names `tests/integration/auth/Rules/`). All are compiled into `Sprk.Bff.Api.Tests` by the existing globs, so `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Rules` runs them.

## 4. Verification

| Check | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | 0 warnings, 0 errors |
| `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Rules` | 1541 passed, 0 failed (61 of them are this task's) |
| Red to green | Three seeded defects, 28 of the 61 tests failed: mapper dropped null facts (null report and "held not missing" tests), selector ignored the flag (flag-off and flag-on tests), resolver swapped the caller for a background identity (user-denied, same-result, identity and no-fallback tests). Reverted; 61 of 61 pass. There was no code before the change, so "failed before" is the build error; the seeded runs are the behavioural proof. |
| `dotnet test tests/Spaarke.ArchTests/` | 3106 passed, 0 failed (a first run was blocked by a file lock from another session's `testhost`; the rerun was clean) |
| Publish size (`dotnet publish -c Release src/server/api/Sprk.Bff.Api/ -o deploy/api-publish/`, framework-dependent linux-x64, Release, `Compress-Archive -CompressionLevel Optimal` over `deploy/api-publish/*`, PDBs included, fresh worktrees `C:\wt400m` and `C:\wt400b`) | master (616e73475f) **44,158,810 B = 42.11 MB**, 186 files, 4 pdb. Branch HEAD (056c463a16) plus these files **44,725,005 B = 42.65 MB**, 189 files, 5 pdb. **Delta +0.54 MB** (under +5 MB; total under 55 MB). The three extra files are exactly `NodaTime.dll` (534 KB), `Spaarke.Rules.dll` (705 KB) and `Spaarke.Rules.pdb`; the file-count difference is that, not a partial publish. The branch HEAD is 13 commits behind master; the BFF differs from master in 2 files only (FieldMapping), negligible. Both worktrees removed with `Remove-WorktreeSafe.ps1`. |
| `dotnet list package --vulnerable --include-transitive` | "has no vulnerable packages given the current sources". No package added (NodaTime 3.3.7 reaches the BFF through `Spaarke.Rules`). |
| `/conflict-check` | 39 open PRs scanned. No overlap on `Services/Rules/**` or the test folders. One shared file, `Sprk.Bff.Api.csproj` (dependabot PRs #947 and #883 bump package versions on other lines; my edit adds one `ProjectReference` line): soft, no unresolved overlap. |
| Review (Step 9.5) | Self-review (no adversarial launch). adr-check: ADR-003, 010 (no registration, concretes), 015 (names and ids only), 018 (typed options, default off, documented), 038 (KEEP paths), 044 (Guid compare). No F-class finding. Class grep (a null replaced by a default): none in the files. |

## 5. Hand-offs

| To | What |
|---|---|
| 401 | Register `FactResolverSelector` as `IFactResolver`, plus `IpFactResolver`, `FixtureFactResolver`, bind `Rules:Facts`. The selector's constructor needs `IpFactResolver`, which needs an `IIpFactSource`: until IP 061 ships register a source that answers not found (or build the selector by factory), or the container fails. Set `Rules:Facts:FixtureDirectory` in every environment where the flag stays off: `content/` is not in the publish, so an unset folder fails every read. Request-path callers must build `FactCaller.ForUser`; only background jobs (ADR-004/036) may use `ForBackgroundRun` (uac-r2 2.d: a user never names the target of a background read); consider an ArchTest pinning the callers. Store `FactSnapshot.UnknownFacts` names as the run's unknown-fact diagnostics (names only). |
| IP 061 | Implement `IIpFactSource` (or give the seam this shape): `ReadAsync(rightId, asOf, caller)` returning the `IpRightFacts` JSON, `Forbidden` or `NotFound`. The document must stay alive for the call. Emit contract style codes (upper snake case). |
| 109 / 107 | The fixtures are 1.2.0: no `asset.renewal.*` or `parentChain`. A 1.3.0 fixture refresh is task 011 follow-up; the reader passes them through unchanged when they appear. `action.*` facts are not produced here (they come from the Action, 401); `derived.priorityElseFiling` is not produced (no rule reads it today). |
| 404 / 415 | Batch reads: call per right; an unreadable right yields `NotFound` and must be left out with no count (uac-r2 3c). |

## 6. Open items

- Q-400-1 (owner or IP): confirm that `linkDate` anchors read only OUTGOING, claimed links.
- Q-400-2 (IP): G-1 (unknown vs does not apply) still open; the classification in decision 3 is conservative and should follow IP's answer.
- Collections of objects (`classes`, `designItems`, `links`, `parties.currentOwnership`, `designations`) are not engine facts; the engine snapshot has no collection type. A rule that needs one needs a model change in `Spaarke.Rules` (not made here).

## 7. Files

Created: `Services/Rules/Facts/` `IFactResolver.cs`, `FactSnapshot.cs`, `FactResolverOptions.cs`, `IIpFactSource.cs`, `IpFactMapper.cs`, `IpFactResolver.cs`, `FixtureFactResolver.cs`, `FactResolverSelector.cs`. Changed: `Sprk.Bff.Api.csproj` (one `ProjectReference` to `Spaarke.Rules`). Tests: `tests/unit/domain/Rules/Facts/IpFactMapperTests.cs`, `tests/integration/seam/Rules/FactResolverSeamTests.cs`, `tests/integration/auth/Rules/FactResolverAccessTests.cs`, shared helper `tests/integration/Shared/Rules/RulesFactTestSupport.cs`. Rework: none task 400.
