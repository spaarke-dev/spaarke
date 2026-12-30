# Task 419 - Provenance and reporting-by-version endpoints

Worktree `spaarke-wt-rre-t419`, branch `work/spaarke-rules-engine-r1-t419`. FR-27, FR-39, NFR-07.

## What was built

| File | Role |
|---|---|
| `Api/Rules/RulesProvenanceEndpoints.cs` | `GET /api/rules/tasks/{id}/provenance` (record-route filter, caller's Read on the Task) and `GET /api/rules/reports/by-version` (`SystemAdmin`) |
| `Services/Rules/Provenance/ProvenanceService.cs` | Reads the stamp (app-only, after the gate), resolves the stamped release from the store, checks the content hash, renders `RuleExplainer.ExplainRule` |
| `Services/Rules/Provenance/ReportByVersionService.cs` | Reads engine Tasks as the caller (OBO `IDataverseUserClient`), counts per (rule key, version, release) in memory per request |
| `Services/Rules/Provenance/ProvenanceModels.cs` | Outbound shapes and stable error codes (`rules.provenance.*`, `rules.report.*`) |
| `Infrastructure/DI/RulesModule.Provenance.cs` | The only DI registration (ADR-010): two scoped classes |
| tests | `tests/unit/.../Services/Rules/Provenance/*` (51), `tests/integration/auth/Rules/ProvenanceAuthTests.cs` (20) |
| `tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.Ledger.cs` | GovernedFile + AdminOnlyGroup for the new file, endpoint-file count 163 -> 164 |

## Placement Justification (bff-extensions.md)

The BFF, per design section 16.3: both endpoints need the Dataverse write-path identities (app-only for the stamp row, OBO for the caller-trimmed report) and the rules store, all of which live in the BFF. The pure part (rendering the rule) stays in `Spaarke.Rules` (`RuleExplainer`, `AssuranceText`); nothing was added there. New surface: 2 routes, 2 scoped services, no package, no column, no background work. Existing: reuses `RuleStore`, `RuleExplainer`, `EngineEventColumns`, `AddRecordRouteAccessAuthorizationFilter`, `IDataverseUserClient`, `ProblemDetailsHelper.UniformRecordNotFound`. Cost of doing nothing: no way to answer "where did this Task come from" or "which rule version created how many Tasks" (FR-27).

## Decisions and deviations

1. **Report audience = existing `SystemAdmin` policy.** The POML says "admin-or-docketing role"; no docketing role exists in code. Task 418 (paused) adds the docketing-admin marker later; the report route is the place it plugs in. Open owner point only in that 418's A/B decision applies here too.
2. **Report counts are per reader.** The report is read through the caller's own Dataverse context (OBO), so Dataverse trims rows; counts are computed in memory per request and never stored or cached; no total, page count or hint is returned, and a rule version whose Tasks are all unreadable is absent (not a row of zeros). uac-r2 should review at its gate. A read that cannot be answered as the caller returns nothing (503), never partial counts. Cap 100,000 readable rows -> 413 `rules.report.too_large` (narrow with `ruleKey`).
3. **Provenance 404** is the shared `UniformRecordNotFound` (reasonCode only, no `errorCode` extension) so a walled Task and an absent one are byte-identical. Other failures carry `errorCode` + `traceId` (ADR-019).
4. **Escalation trigger (release no longer stored):** not fired - nothing in the code deletes a release, and none was observed. If it ever happens the endpoint answers 500 `rules.provenance.release_missing` (or `hash_mismatch`), never a Task with no explanation. Superseded releases are read by id and still explain (tested).
5. **"Open"** = status not in Completed, Closed, Cancelled, Transferred, NoFurtherAction. **"Task"** = event whose type is catalog kind Task (`sprk_catalogkind` 100000001); system Actions are not counted. The `$expand` navigation name `sprk_EventType_Ref` and `sprk_catalogkind` are taken from code (EventTypeSyncPlanner); not verified live (no live changes allowed).
6. No release caching: each provenance lookup reads and parses the bundle (known limit K; optimise if the endpoint becomes hot).
7. A scan-pending release answers 503 `release_unavailable` (retry), a storage fault the same.

## Tests

- Unit (Provenance folder): 51; auth: 20; together 71 passed, 0 failed. Rules filter: 2143 passed, 0 failed.
- Failed-before: the new types, routes and DI did not exist (the originals were empty stubs), so the tests fail to compile against the pre-change tree.
- Coverage of the binding asks: 401 on both routes; 403 on the report for User role and for delegated-without-role (nothing read behind the gate); outsider report equals insider report minus the walled Tasks, with nothing that counts them; walled Task and absent Task byte-identical 404; an admin who cannot read the Task still gets 404; stamp, `draft - not counsel-verified`, manual/other origins, partial stamp -> `unknown`, release/rule/hash/version faults, scan pending, storage fault; log lines carry codes only.

## Gates

- Build `Sprk.Bff.Api`: 0 warnings, 0 errors.
- `dotnet format whitespace` on the changed files: clean.
- ArchTests (full, `tests/Spaarke.ArchTests`): 3384 passed, 0 failed.
- /conflict-check: 40 open PRs scanned for the hot-path files; one soft overlap: PR 4124 edits `RouteAuthorizationGuardTests.Ledger.cs` (different lines; the endpoint-file count line is the likely merge conflict - whoever merges second bumps the count by one). No overlap on any Provenance file.
- Code review / adr-check: done in-session against ADR-003/008 (record filter + SystemAdmin policy, no AllowAnonymous), ADR-010 (DI only in RulesModule.Provenance, concrete classes), ADR-015/044 (logs ids and codes), ADR-019 (ProblemDetails + errorCode), ADR-038 (tests at KEEP paths). No F-class finding open.
- Publish-size delta (Release publish of this branch vs a fresh publish of origin/master, same command): branch folder 149,170,870 bytes, master 149,190,930 bytes; `Sprk.Bff.Api.dll` 32,569,344 vs 32,587,776. The delta is -20 KB because master carries later commits than this branch's base; this task adds no package and four small source files, so its own contribution is tens of KB, far under +5 MB. The publish folder total (about 149 MB) is the unpruned output folder (same on master) and not the 60 MB deployment-package figure the thresholds use; that figure was not re-measured here.
- `dotnet list package --vulnerable --include-transitive` on `Sprk.Bff.Api`: no vulnerable packages.

## Out-of-scope observations

- Shared `UniformRecordNotFound` carries no `errorCode` (ADR-019 says every error has one); deliberate for byte-identity - raise with uac-r2 if they want a code in the shared helper.

rework: none task 419

## Review fixes (2026-12-11, branch `work/spaarke-rules-engine-r1-fix408`)

| Finding | Fix | Proof |
|---|---|---|
| **F3: provenance re-downloaded and re-verified the release bundle (about 3.5 MB) on every call** (was known limit 6) | `ProvenanceService.FindRuleAsync`: when the stamp's release is the applied release, the rule comes from the compiled index the evaluator already holds (`RuleStore.LoadCurrentAsync` over `CompiledIndexCache`; it verifies the bundle when it builds). Any other release: the row is still read on every call (so a gone row is `release_missing` at once), and its VERIFIED content is held in the new singleton `VerifiedReleaseCache`, keyed by (release id, content hash), at most 4 entries, least recently used dropped. Only an `Ok` bundle is cached: missing, pending, quarantined and mismatched releases are read again each call. The rule-level hash check (`hash_mismatch`) is unchanged on both paths. | `AppliedRelease_IsAnsweredFromTheCompiledIndex_WithNoBundleRead` (two calls, zero storage calls, zero builds), `SupersededRelease_IsReadOnce_ThenCached`, `VerifiedReleaseCache_IsBounded_AndKeyedByHash`; the existing `release_missing`, files-gone, hash-mismatch and scan-pending tests pass unchanged. |
| **K4: the report's response cap answered 413** | 422 with `errorCode` `rules.report.too_large`, still no partial counts (`RulesProvenanceEndpoints.cs`; the `Produces` metadata says 422). | Host test `Report_TooLarge_Is422_WithNoCounts` (100,001 readable rows through the real host). |
| **F1 (auth hosts)** | See task 408's review fixes: the interactive auth host now builds from the real `AddRulesModule()`; this area's `ProvenanceAuthTests` already used the full `Program` host. | Both auth classes green. |

**Behaviour note (F3).** For the applied release the answer now comes from the compiled index in memory, so if that release's files are deleted from storage after the index was built, provenance still explains its Tasks (the evaluator is still evaluating from that same index). A release row that is gone is still `release_missing`, because a non-applied release reads its row on every call and the applied one is the row `LoadCurrentAsync` just read.

**New surface (CLAUDE.md section 11):** `VerifiedReleaseCache` (one singleton in `RulesModule.Provenance.cs`). Existing: `CompiledIndexCache` (one index per tenant, dropped on a new key: used here for the applied release) and `IMemoryCache` (registered with no size limit in this host). Extension: making `CompiledIndexCache` keep history breaks its one-index contract the evaluator relies on. Cost of doing nothing: every lookup of a Task of an earlier release downloads and re-verifies the whole bundle.

**Known limit added by the review (not built here): K3.** The report's live Dataverse query (the `$expand` of `sprk_EventType_Ref` and the `sprk_catalogkind` filter, decision 5 above) is verified only against the fake user client; it needs a DEV run (no live calls in this fix).

**Gates:** see task 408's review-fix gates (one branch): Rules filter 2329 passed, `Auth.Rules` 63 passed, ArchTests 3387 passed, format clean, publish delta +0.034 MB against a fresh master build.
