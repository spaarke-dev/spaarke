# Task 210 - release import, rule store adapter, compiled index, module and endpoint skeleton

Status: done, uncommitted (the main session commits). Branch `work/spaarke-rules-engine-r1`. Written 2026-12-09.

## What it adds

| Area | Files |
|---|---|
| Skeleton | `Infrastructure/DI/RulesModule.cs` plus 30 `RulesModule.{Area}.cs`; `Api/Rules/RulesEndpoints.cs` plus 30 `Rules{Area}Endpoints.cs`. One partial-method slot per area, one file per area, so a later task edits only its own area file. `Program.cs` gets `AddRulesModule()` and `MapRulesEndpoints()`, and is not touched again. |
| Store | `Services/Rules/Store/`: `ReleaseImporter`, `RuleStore`, `CompiledIndexCache`, `IReleaseImportedHandler`, `ReleaseResponses`. `CompiledRuleIndex` and `ReleaseBundleContent` are in `Spaarke.Rules/Bundles/` since 414a. |
| Routes | `POST /api/rules/releases` (multipart: `bundle`, `manifest`, optional `effectiveFrom`) and `GET /api/rules/releases/current`, both behind the existing `SystemAdmin` policy, in `Api/Rules/RulesStoreEndpoints.cs`. |
| Identity | `ReleaseManifestRow.BundleFileIdFor` and `ManifestFileIdFor` (deterministic v5 ids in the rules engine's own namespace, beside task 302's `RuleSetIdFor`). |
| Stored Files | ebilling-reviewed extension of the BFF file store for purposes 100000005 and 100000006 (see below). |

### Import flow (`ReleaseImporter`)

1. Size limits (bundle 32 MiB, manifest 1 MiB), then `ReleaseManifest.Parse`, then `effectiveFrom` as `yyyy-MM-dd` (it comes from the request or stays empty; it is never read from `manifest.json`).
2. Canonicalise the incoming bundle bytes (RFC 8785, `CanonicalJson`), then `ReleaseManifest.FindBundleMismatch` against the manifest (size, hash, format, schema version, release id, label, effective date, artifacts). A mismatch is 422 `rules.release.bundle_mismatch` and nothing is written.
3. `ReleaseBundleReader.Read` reads the calendars and every artifact from the bundle (never from the manifest) and checks the content; a failure is 422 `rules.release.content_invalid`.
4. Existing row for the deterministic rule-set id: stored hash null is 503 (fail closed); different hash is 409 `content_conflict`; Retired is 409; an older release than the applied one is 409 `superseded`; same hash and Published is 200 `alreadyApplied` (no rows, handlers retried).
5. Otherwise: `CanStageAsync` precheck, owner question through `IRecordOwnershipResolver` (`RuleSetService.ContentOwnerContext`), create the Draft row (Official, Docketing, release columns), store bundle and manifest through `StoredFileService.CreateForAppAsync` as the approving administrator, read both back through `OpenForProcessingAsync` (SHA-256 and scan verdict checked) and run `FindBundleMismatch` again, and only then set Published with `sprk_appliedon` and `sprk_appliedby`. A pending malware scan is 202 `pendingScan`; re-posting the same files resumes.
6. `IReleaseImportedHandler` implementations run after apply (task 301 registers its catalog sync there). A handler failure is counted in the response and retried when the same bundle is posted again; it never rolls back the release.

### Load flow (`RuleStore`, `CompiledIndexCache`)

The applied release is the latest Published Official Docketing row by `sprk_appliedon`. `LoadCurrentAsync` verifies the stored files against the row (hash, manifest) before it compiles. The compiled index is cached in memory, one per tenant, single-flight, keyed by (tenant, release id, content hash, settings version); a failed build is not kept, and a caller's cancellation does not cancel the shared build. A settings-version change rebuilds; otherwise the index is reused (build-counter test).

## Placement justification (bff-extensions.md, CLAUDE.md section 10)

Placement: the BFF (design 16.3). Import needs Dataverse, the Stored File store and the auth stack, which only the BFF holds; the pure compile and the bundle model stay in `Spaarke.Rules` (no new Dataverse or Azure dependency there). No new project, no new package, no background work (the import is request-driven; ADR-004 and ADR-036 do not apply), no cache beyond one in-process object (ADR-009: a distributed cache is out of scope for a per-tenant compiled index that every instance can rebuild from the stored release).

## Component justification (CLAUDE.md section 11)

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `RulesModule` and `RulesEndpoints` slot skeleton (30 areas) | Every feature has a `*Module.cs`; none is slot-per-area | Extending `SignalsModule` or `FinanceModule` puts 30 areas in another project's hot file | 30 areas edit one module, one endpoints file and `Program.cs`; parallel tasks collide on every merge |
| `ReleaseImporter`, two routes | `RuleSetService` (Signals) writes billing rule sets; `StoredFileService` stores files | Both are reused (`ContentOwnerContext`, `CreateForAppAsync`); neither can verify an RFC 8785 bundle against a manifest | The engine has no rules at runtime (FR-13) |
| `RuleStore`, `CompiledIndexCache` | `PolicyScopeResolver` reads policy rows | Task 302's Official scope and `RuleDomains.AddDomainFilter` are reused for the row read; the bundle path and the compiled index are new because releases are file-backed (D-DK-14) | Every evaluation would re-read and re-compile the bundle |
| `IReleaseImportedHandler` | none | n/a | Task 301 would have to edit `RulesModule.Store.cs` and the importer |
| `StoredFileSchema` purposes 100000005/6 and parents `sprk_ruleset`, `sprk_rulesimulation`, container `rules-files` | The file store already extends this way for BillingExport and ImportBatch | Extended in place, not a second store | A release bundle could not be a Stored File; the second parent is task 414's |

## ADR check (adr-check, step 9.5)

ADR-001 (Minimal API, no controllers), ADR-002 and ADR-052 (no plugin, no timer; request-driven), ADR-008 and ADR-028 (`RequireAuthorization("SystemAdmin")` on each route, group requires sign-in; the route-authorization guard classifies the file), ADR-010 (feature module; three registrations: `CompiledIndexCache`, `RuleStore`, `ReleaseImporter`, plus `TryAddSingleton(TimeProvider.System)`), ADR-019 (ProblemDetails with a stable `errorCode`; the 415 for a wrong content type is the framework's), ADR-044 and ADR-015 (responses carry ids and the content hash only; no file content in logs): compliant.

**ADR-009 tension (CLAUDE.md section 6.5), proposed Path A, owner to choose.**
- Rule: "MUST NOT add L1 cache without profiling proof"; "MUST document ADR-009 exception for any `IMemoryCache` use". Redis (`ITenantCache`) is the cross-request cache.
- Conflict: `CompiledIndexCache` keeps the compiled rule index (the evaluator's lookup structure over the release's rules) in process memory, one per tenant. The task and the design ask for exactly this (a compiled index "reused otherwise", test with a build counter; task-briefs.md: "R1 uses the in-memory index only"). A compiled object graph is not serialisable data, so Redis cannot hold it; the cacheable inputs (the bundle bytes) are already in the file store.
- Why the exception is narrow: the cached value is derived only from an immutable, hash-verified release (key: tenant, release id, content hash, settings version, so it cannot be stale by construction); it holds no authorization decision and nothing per principal; every instance rebuilds the same index from the same stored files, so there is no coherence problem; a failed build is not kept.
- Not provided: profiling proof. The first-load compile time is unmeasured; if it proves small against the load, drop the cache and keep the store (the store is the contract; the cache is behind `CompiledIndexCache.GetOrBuildAsync`).
- Rejected: caching the bundle bytes in Redis (no saving: the compile is the cost), and a distributed index (not serialisable).
- Action for the main session: copy this into `spec.md` ADR Tensions and cite it in the PR; code-review approves it explicitly (Path A).

## Conflict check

`/conflict-check` against open PRs and master: no overlap on the new Rules files. Expected textual overlap with `work/spaarke-data-onboarding-r1` on the ebilling-reviewed files (it extends the same `StoredFileSchema` lists for ImportBatch): `StoredFileContracts.cs`, `StoredFileReconcileJob.cs`, `StoredFileBlobs.cs`, `StoredFileEndpoints.cs`, the bicep module, `Test-EbillingFileStoreRole.ps1`, `sprk_storedfile.md`, and the test lists (`AccessTableReaderScanTests`, `ExternalFileStoreRouteCensusTests`, `StoredFileServiceOwnershipTests`), plus `Program.cs`. Resolve by keeping both sets of cases; the changes are additive list entries. The `ContainerNotFound` tolerance in `StoredFileBlobs.ListAllAsync` is ported from onboarding's commit and should merge to the same text.

## CVE scan

No package added or upgraded: `Sprk.Bff.Api.csproj` is unchanged, so no new HIGH CVE.

## Publish-size delta

Measured 2026-12-09 from fresh worktrees at short paths (`C:/tmp/m210`, `C:/tmp/b210`, removed afterwards with `Remove-WorktreeSafe.ps1`), each with `dotnet publish -c Release src/server/api/Sprk.Bff.Api/ -o deploy/api-publish/` (framework-dependent linux-x64, Release), zipped with `Compress-Archive -CompressionLevel Optimal` over `deploy/api-publish/*`, **PDBs included** (5.3 to 5.5 MB raw; the MCP widgets are not built on either side, so they cancel).

| Build | Compressed (incl. PDBs) |
|---|---|
| master 905dd6309f (fresh) | 42.212 MB |
| branch HEAD 0da09d18e0, without task 210 | 42.696 MB |
| branch HEAD plus task 210's BFF files | 42.731 MB |

**Task 210 delta: +0.035 MB** (under the +5 MB trigger). Branch versus fresh master: +0.519 MB, of which +0.484 MB is the other branch tasks (302 to 304). Absolute 42.73 MB: under the 55 MB review line and the 60 MB hard stop.

## Deviations from the POML, and why

1. **Canonical bytes are stored, not the committed bytes.** `content/docketing/releases/2027.Q1-draft/bundle.json` is pretty-printed (537,484 bytes); the manifest was written for the canonical form (371,499 bytes, `sha256:de3fe6e3...ac97`). The importer therefore canonicalises the incoming bytes first, checks them against the manifest, and stores the canonical bytes. The hash it verifies is the RFC 8785 hash the brief asks for. **Underlying defect to fix upstream:** a formatter re-wrote `bundle.json` (task 212's files, and `.prettierignore` has no entry for `content/docketing/releases/`). Until that is fixed, an operator who posts the file from the repository works only because of the canonicalisation; anyone comparing the file's SHA-256 with the manifest will see a mismatch.
2. **Two Stored Files per release, not one.** The bundle and the manifest are both stored (same purpose, separate deterministic ids), so every later load can run `FindBundleMismatch` with the manifest and not trust a hash column alone.
3. **Apply after read-back, and a re-post never rewrites good files.** The row is created Draft and becomes Published only after both files read back verified. A re-post first reads what is stored: files in order are not touched (with the malware scan on, a rewrite restarts the scan, so the release could never become loadable), a scan still pending answers 202 again, and only missing files are put back. An already applied release is answered `alreadyApplied` only when its files verify (lost files are put back first). A staged release without an effective date takes the one on the resuming request; a date, once carried, is never changed (409 `content_conflict`).
4. **`superseded` (409).** A release that was applied before and is no longer THE applied one is refused, not mis-reported as already applied. A release never applied before is applied when posted, whatever its version label: the import is the administrator's explicit act, and "the applied release" is the latest Published row by `sprk_appliedon`. Owner decision for the main session: if an older, never-applied release must not be appliable over a newer one, the guard needs a version order the manifest does not carry yet.
5. **Authorization.** The existing `SystemAdmin` policy (Admin or SystemAdmin app role). Task 418 adds the docketing-admin marker later.
6. **Slot names are `Register{Area}Routes`, not `Map{Area}`, and are called qualified** (`RulesEndpoints.RegisterStoreRoutes(group)`). The route-authorization guard's scanner binds a bare call only inside one file and refuses a `.Map*(` call whose method has no body; an unimplemented partial slot has none. `RulesEndpoints.cs` is a pinned aggregator in `RouteAuthorizationGuardTests.Ledger.cs`. A task that registers the first route of an area also adds that file to `GovernedFiles` (GroupGated) and its routes to `AdminOnlyRoutes` or `HandlerDecisions`, and raises `ExpectedEndpointFileCount` (now 163). The DI slots keep the `Add{Area}` names (no guard reads them).
7. **`sprk_visibletofirms` is not written.** The column default is No (fail closed) and the ISS-038 reader guard lists every place that names it; a rules release is never firm-visible, so the row relies on the default.

## ebilling-reviewed change: Stored File purposes, parents, download refusal

- Purposes `RulesReleaseBundle = 100000005` and `RulesSimulationReport = 100000006`; parent kinds `RuleSet` and `RuleSimulation`; container `rules-files`. Extended in `StoredFileContracts.cs` (`ParentLookups`, `ReadColumns`, `TableOf`, `EntitySetOf`, `TryKindOfTable`, `ContainerOf`, `ParentKindOf`, `Containers`) and `StoredFileReconcileJob.cs`, the way data-onboarding did for ImportBatch.
- **Download decision: refused.** `GET /api/finance/files/{id}/content` answers the uniform 404 for both new purposes (`StoredFileEndpoints.DecideRowAsync`). No download is intended: rules files are read only by the rules module's own routes. If a later task wants an operator download of a release bundle or a simulation report, it adds a rules-module route with its own authorization; it must not reopen this one.
- Bicep: `rules-files` added to `containerNames` in `ebilling-file-store.bicep`; `ebilling-file-store.json` and `customer.json` rebuilt with `az bicep build` (diffs are the array entry, the description and the template hash only). Author-only: no deploy. `Test-EbillingFileStoreRole.ps1` lists the new container.
- `StoredFileBlobs.ListAllAsync` treats a missing container (`ContainerNotFound`) as empty with a warning, so the reconcile job does not fault on a customer whose `rules-files` container is not provisioned yet; any other fault propagates.
- Docs: `docs/data-model/sprk_storedfile.md` (parents, purposes, relationships, access classification, the refusal).
- Tests: `StoredFileRulesPurposesTests` (18; 5 fail with the three source files reverted), `StoredFileServiceOwnershipTests` kinds extended.

## ArchTests reconciled

ISS-038 reader census (no write), `AccessTableReaderScanTests` (`sprk_rulesimulation` listed as a Stored File parent), ADR-052 doc-drift wording in `RulesModule.cs`, `RecordOwnerAssignmentCensusTests` (`ReleaseImporter.cs` / `sprk_ruleset`, Routed), `ExternalFileStoreRouteCensusTests` (`ReleaseImporter`, `RuleStore` as non-external callers), route guard (aggregator, `GovernedFiles`, `AdminOnlyRoutes`, file count 162 to 163).

## Hand-offs

- **301** (catalog sync): register an `IReleaseImportedHandler` in `RulesModule.Catalog.cs`; no edit to `RulesModule.Store.cs` or the importer.
- **700 / 701** (DEV deploy, uac-r2 gate): the new BFF build; provision the `rules-files` container (owner OK; wait for the file store to report Servable before the first import). No live change was made here.
- **702** (DEV import of the 2027.Q1-draft bundle through the route), and **414** (simulation reports: the second Stored File parent is `sprk_rulesimulation`; it needs its own writer and census entry).
- **418** (docketing-admin marker on the two routes, replacing or adding to `SystemAdmin`).
- **413** (recalculation on a new release): register an `IReleaseImportedHandler` to learn that a release was applied; `RuleStore.ReadAppliedReleaseAsync` is the single answer to "which release is applied" (latest Published Official Docketing row by `sprk_appliedon`). There is no release rollback in this task: a Retired row is refused for re-import (409 `retired`) and an older release is refused (409 `superseded`).
- Defect to file: `bundle.json` formatting (deviation 1).

## Known limits (reviewed, not fixed here)

- **Deploy order (700/701).** `StoredFileSchema.ReadColumns` and the reconcile job's `ColumnSet` now name the lookups `sprk_storedfile.sprk_ruleset` and `.sprk_rulesimulation`. A BFF with this change faults every Stored File read (all eBilling file routes and the reconcile job) in an environment where task 303's schema script (`-IncludeStoredFile`) has not run. Run 303's script before deploying this BFF, in every environment that tracks dev. The same applies to the `rules-files` container for the reconcile job only (a missing container is a warning, not a fault).
- **A failure after the row write leaves a Draft row that pins the release id.** A rebuilt bundle under the same release id is `content_conflict` for good (a release's content never changes; build a new release id), and no route discards a Draft. A discard route is task 418's if wanted.
- **Two simultaneous imports of one release** may answer one of them 500 `file_refused` (the file flip lost a race) or 202; the next post converges (files in order are not rewritten).
- **`LoadCurrentAsync` makes one Dataverse query per call**, and the cache holds one entry per tenant, so alternating settings versions rebuild each time (the build does not use the settings version yet: task 301/418).
- **`ContainerNotFound` tolerance covers all four containers.** A missing old container is a warning and a successful reconcile; the blob pass deletes only blobs that have no row, so nothing is deleted on that account.
- **Q-700-1 review K1 (OPEN): every bundle posted to `POST /api/rules/releases` becomes Official.**
  - The route needs only the Admin or SystemAdmin app role (`RulesStoreEndpoints.cs:23`), and the bundle is unsigned.
  - So an environment admin can upload self-written rules that become root-owned "product content".
  - No one sees more (hard-deny tables, a memberless team, app-only reads), but it breaks "the root holds only Spaarke data".
  - It closes when task 418's docketing-admin marker or bundle signing lands.
  - `ReleaseImporter.OwnerQuestionOf` takes no scope for this reason: every row the importer writes is Official, and nothing checks authorship.
- **Q-700-1 review K3: the `officialRulesRelease: true` literal is not IL-pinned.** `StoredFileService.CreateOfficialRulesReleaseFileAsync` passes it to the private `StageCreateFlipAsync`; the guards pin the callers of the Official question and of the Official helper (`AskOfficialRulesReleaseOwnerAsync`), not that bool. Accepted.
- **Q-700-1 review K4: a same-name team in a child unit blocks imports.** By design (it fails closed: `TEAM PLACE` drift, `record_owner_product_content_team_unresolved`). Accepted.
- **Q-700-1 review K5: a pre-existing release row keeps its old owner.** The importer asks the owner question when it writes a row; it never re-owns one. A row from before the team existed is stale, not a leak. DEV has none.
- **Q-700-1 review K6: a member added to the team later can read release rows until the next import or `-Verify` notices.** This is the same limit as the customer restricted-content team (the BFF identifies the team at ask time, and `-Verify` is run on demand). Follow-up: a periodic membership check for both teams.

## Verification

See the report in the task's final message: BFF build 0 warnings; `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Rules` 1680 passed (96 of them are this task's: 31 importer, 20 store, 8 compiled index, 19 auth, 18 Stored File purposes); ArchTests 3108 passed, 0 failed (full run after the last change); `dotnet format whitespace` clean on every changed .cs file; Pester (v3.4, as its header says) `Test-EbillingFileStoreRole.Tests.ps1` 22 passed.

## Ownership of Official release rows (Q-700-1, owner 2026-12-10; uac-r2 conditions 2026-12-10)

**Rule.** An Official release row (`sprk_ruleset`, `sprk_scope` Official) and its stored files (`sprk_storedfile`, purpose `RulesReleaseBundle` = 100000005: `bundle.json` and `manifest.json`) are Spaarke product content. They are owned by the named, memberless Owner team **"Spaarke Product Content Owners"** (`ProductContent:OwnerTeamName`) in the ROOT business unit. The role is **"Product Content Owner"**: Read at Basic on `sprk_ruleset` and `sprk_storedfile` only (`config/product-content-owner-role.json`).

**How.**
- `RecordOwnershipContext.ForOfficialRulesRelease(table)` is the only setter of the `private init` flag `OfficialRulesRelease`.
- `RecordOwnershipResolver.OfficialRulesReleaseOwnerAsync` answers that question with `ProductContentOwnerTeam.IdentifyAsync`. The team must be: the one root business unit; exactly one non-default Owner team with the name; none of that name in any other unit; no member of any kind.
- Anything else refuses with `record_owner_product_content_team_unresolved`, and so does a question that gained a parent, a caller or another rule. There is no fallback to the root default team, the administrator or the application user.
- The callers are `ReleaseImporter.OwnerQuestionOf` (it takes no scope: every release row the importer writes is Official; review K1) and `StoredFileService.CreateOfficialRulesReleaseFileAsync`, whose file question is put to the resolver by `AskOfficialRulesReleaseOwnerAsync` alone (review K3; `HardDenyOwnershipQuestionGuardTests` accepts the Official builder for that method and `ReleaseImporter.CreateRowAsync` only). That method refuses any spec other than a non-Firm-visible, sourceless `RulesReleaseBundle` under a rule set, and only `ReleaseImporter.StoreFileAsync` calls it. `OfficialRulesReleaseOwnerCallerGuardTests` (IL) pins those call sites.
- Every other hard-deny question, including ebilling's `RuleSetService` and an ordinary `sprk_storedfile` or `sprk_ruleset` row answered at the root, still refuses with `AnswerIsRootBusinessUnit`. `OfficialRulesReleaseOwnerTests` has the must-not-fire controls.

**Readers (uac-r2 condition 5): confirmed, no user path depends on business-unit depth.**
- Official release rows are read only by `RuleStore` (`ReadReleaseRowAsync` and the applied-release query on `sprk_scope = Official`). It reads app-only through `IGenericEntityService`, behind the rules routes' own authorization.
- No client code (`src/client`, `src/solutions`) reads Official release rows.
- Release files are read only by `RuleStore`, through `StoredFileService`, app-only. The eBilling download route (`StoredFileEndpoints`) answers NotFound for `RulesReleaseBundle` before any caller Read probe.
- No user role is changed. Holding Read on the rule set grants nothing through a BFF route. A System Administrator's own org-wide Read in the maker is unaffected.
- Not reached by the reconciler. `SecureChildLineage` files `sprk_ruleset` only under matter, project and work assignment, and `sprk_storedfile` only under invoice, and a release row has none of these.

**Live prerequisite.** Every environment needs the team. On DEV it exists and `-Verify` passes (read-only run 2026-12-10, including the role-assignment check: no user holds the role or a copy; this team alone holds it). The creation script is `scripts/rules/Deploy-RulesProductContentOwnerTeam.ps1`: `-PlanOnly`, then `-Apply` (owner go), then `-Verify`. Provisioning: `handoff-provisioning-product-content-team.md`.
