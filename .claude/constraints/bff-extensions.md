# BFF Extensions — Governance Constraints

> **Domain**: Adding new features, endpoints, services, modules, or background work to `src/server/api/Sprk.Bff.Api/`
> **Source ADRs**: ADR-001, ADR-007, ADR-008, ADR-010, ADR-013 (refined 2026-05-20), ADR-029 (forthcoming — publish hygiene)
> **Source Assessment**: [`docs/assessments/bff-ai-extraction-assessment-2026-05-20.md`](../../docs/assessments/bff-ai-extraction-assessment-2026-05-20.md)
> **Last Updated**: 2026-05-20
> **Last Reviewed**: 2026-11-12 (cross-reference links only; the `IInvokePlaybookAi` wording is stale, tracked in #2740)
> **Status**: Active (binding)

---

## Why This Constraint Exists

The BFF (`Sprk.Bff.Api`) is the single backend for **every** Spaarke client surface (PCFs, Code Pages, External SPA, Office Add-ins, M365 Copilot plugin, Dataverse plugins). It currently hosts ~120 endpoints, ~244 DI registrations across ~30 feature modules, and ~16 hosted services. The 2026-05-20 BFF AI extraction assessment found the codebase is structurally AI-dominant (69% of `Services/` LOC) and operationally well-justified — but it also surfaced **process debt**: multiple projects (R1, R2, R3, Insights Engine, etc.) have each added features without holistic consideration of BFF quality. The 2026-05-19 publish-size jump (65 → 75 MB) and the 20 inbound CRUD→AI direct dependencies are downstream consequences of that pattern.

**This constraint exists to make additions to the BFF deliberate, evidenced, and quality-preserving.** It applies to every PR that adds new endpoints, services, DI registrations, packages, background work, or feature modules to the BFF.

---

## When to Load This File

Load when:
- Adding any new endpoint, service, DI module, or background service to `src/server/api/Sprk.Bff.Api/`
- Adding a new NuGet package reference to `Sprk.Bff.Api.csproj` (or to `Spaarke.Core` / `Spaarke.Dataverse` if consumed by BFF)
- Planning a new AI feature, capability, tool, or playbook
- Designing a new project that will add code to the BFF (any `projects/*` with BFF in scope)
- Reviewing a PR that touches `src/server/api/Sprk.Bff.Api/` and adds material code

---

## MUST Rules

### A. Before ANY BFF Addition (Pre-Merge Checklist — Binding)

Every PR that adds material new code/dependencies to the BFF MUST be able to answer YES to all of these:

1. **MUST** have considered whether the new functionality belongs OUTSIDE the BFF (Azure Functions or Container Apps Jobs per [ADR-052](../adr/ADR-052-workload-placement.md) — cite its signals and costs; a separate deployable per refined ADR-013 if all four exception criteria are met). The PR description MUST state the placement decision with one-sentence justification — even if the answer is "obviously in BFF."

2. **MUST** cite the relevant ADRs (and any constraints) that bind the design. ADR-001 (Minimal API), ADR-007 (SpeFileStore), ADR-008 (endpoint filters), ADR-010 (DI minimalism), ADR-013 (AI architecture) are the most common. If unsure which apply, load [`.claude/adr/INDEX.md`](../adr/INDEX.md).

3. **MUST** report the publish-size delta against a fresh master build on every BFF-touching task — rule: [`.claude/rules/bff-hygiene.md`](../rules/bff-hygiene.md) item 4; procedure and current baseline: [`azure-deployment.md`](azure-deployment.md) "BFF Publish-Size Per-Task Verification Rule". Do not compare against a remembered baseline. New direct package references are the most common bloat source.

4. **MUST NOT** add a new direct CRUD→AI dependency. If CRUD code (Finance, Workspace, Jobs handlers outside `Services/Ai/`, etc.) needs AI capability, it MUST consume through `Services/Ai/PublicContracts/` facade types — not by injecting `IOpenAiClient`, `IPlaybookService`, or other AI-internal interfaces directly. The 2026-05-20 extraction assessment found 20 existing direct deps; the BFF remediation project is migrating them. New code MUST NOT add to that backlog.

5. **MUST** verify the addition follows feature-module DI conventions per ADR-010 — register through a focused `Add{Feature}Module()` extension, not as a flat blob of `Program.cs` registrations.

6. **MUST** verify any new config field (column, JSON property, scope entry) is on the right entity per the [Action/Node/Playbook config boundary decision tree](../../docs/architecture/ai-architecture-actions-nodes-scopes.md) — Home A (Action row) vs Home B (Playbook header columns) vs Home C (Node row + `sprk_configjson`) vs Home D (N:N scope relationships). See §G below. PR description MUST state the chosen home + why it does not belong in any of the other three. Added 2026-06-26 (R4 canonical-truth loop).

### B. New Package References (Binding)

- **MUST** check `dotnet list package --vulnerable --include-transitive` before adding any package. New packages MUST NOT introduce HIGH-severity CVEs into the transitive graph. When no fixed version exists upstream, follow the escalation in [`.claude/rules/bff-hygiene.md`](../rules/bff-hygiene.md) item 5 (owner sign-off in the PR).
- **MUST** verify package version compatibility with the pinned chains documented inline in [`Sprk.Bff.Api.csproj`](../../src/server/api/Sprk.Bff.Api/Sprk.Bff.Api.csproj) — particularly Microsoft.Graph + Kiota (all Kiota packages MUST stay version-matched), Microsoft.Extensions.AI chain, Azure.AI.OpenAI chain.
- **MUST NOT** add pre-release packages (`-beta`, `-rc`, `-preview`) without an inline csproj comment justifying the chain-compat reason. Pre-release packages are a known risk surface; three already exist (`Azure.AI.Projects beta.8`, `Microsoft.Agents.AI rc1`, `Azure.AI.OpenAI 2.8.0-beta.1`).

### C. New Endpoints (Binding per ADR-001, ADR-008)

- **MUST** use Minimal API (`MapPost`/`MapPut`/`MapGet` with explicit handlers) — never MVC controllers
- **MUST** apply endpoint-filter-based authorization (`.AddEndpointFilter<...>()`) per ADR-008 — not global middleware
- **MUST** use `Results.Problem(...)` (RFC 7807) for error responses
- **MUST** apply rate limiting where appropriate (`.RequireRateLimiting("policy-name")`)
- **MUST NOT** add new endpoints to `Program.cs` directly — register through a `Map{Feature}Endpoints` extension method in the appropriate `Api/{Feature}/` folder

### D. New Background Work

- **MUST** decide the host — the BFF, Azure Functions or Container Apps Jobs — under [ADR-052](../adr/ADR-052-workload-placement.md), and record it in the Placement Justification (§A).
- Inside the BFF, the mechanism follows the trigger: queue/topic message → Service Bus + `IJobHandler` via `ServiceBusJobProcessor` (ADR-004); schedule → `IScheduledJob` on `ScheduledJobHost`, registered with `AddScheduledJob<TJob>` (ADR-036 — the host's lease gives one dispatch per schedule); startup, or a long-lived connection that is not a message consumer → plain `IHostedService`. A queue or topic consumer is never a "long-lived listener". **MUST NOT** add a hand-rolled timer `BackgroundService`.
- **MUST** keep AI-coupled job handlers in `Services/Ai/Jobs/` (post-Outcome E reorganization) — NOT in `Services/Jobs/Handlers/`
- **MUST NOT** add new direct LLM/Azure-OpenAI calls outside `Services/Ai/`
- **MUST** read SPE files in background work app-only, after verifying the document pointer (`RecordContainerResolver.IsDocumentPointerContainerAllowedAsync`). Task 171 (2026-10-06) superseded the old writer-identity rule; history is in [`.claude/patterns/auth/spe-writer-identity-matching.md`](../patterns/auth/spe-writer-identity-matching.md).

### E. AI Feature Additions

- **MUST** check refined ADR-013 decision criteria before assuming "AI work goes in BFF" — the default is yes, but the criteria are now explicit, not categorical
- **MUST** keep AI synthesis/chat/orchestration in BFF (latency + transactional coupling)
- **MUST** decide where non-request AI work (sync, scheduled, webhook-triggered) runs under [ADR-052](../adr/ADR-052-workload-placement.md). A trigger type alone never decides it
- **MUST NOT** propose extracting existing AI code into a separate service without a successor ADR amending ADR-013 + fresh extraction-assessment evidence

### F. Test Update Obligation (Binding per FR-22 / D-05)

**Binding rule**: When a PR modifies `src/server/api/Sprk.Bff.Api/Services/` (or `Api/`, `Infrastructure/`, `Filters/`), it MUST include corresponding test additions or updates in `tests/unit/Sprk.Bff.Api.Tests/` (and `tests/integration/Spe.Integration.Tests/` if the modification crosses an integration boundary).

**Specifically MUST**:
- Update unit tests in the matching `Services/{Feature}/`, `Api/{Feature}/`, `Infrastructure/{Module}/`, or `Filters/` test folder when behavior changes
- If a new endpoint is mapped, ensure a corresponding `*EndpointsTests.cs` or integration fixture covers it. **Endpoints map unconditionally; service registration must also be unconditional** — RB-T028-03/04/05/06 (HIGH × 4, filed 2026-05-31) documented a regression where `INotificationService` was registered conditionally but endpoints depending on it mapped unconditionally → 37 integration test failures masked by host-build failures, surfaced only after fixture config was added in the `sdap-bff.api-test-suite-repair` project. The pattern MUST be avoided in future additions.
- If a new test fixture (`*TestFixture.cs`) is added, it MUST inherit from `IntegrationTestFixture` OR copy the canonical config keys (`CosmosPersistence:Endpoint`, `SpeAdmin:KeyVaultUri`, `AgentService:*`) — see RB-T044, RB-T028, and the 5 sibling-fixture sites identified by tasks 018, 060, 062, 027, 071 for the canonical pattern
- Tag every touched test with `[Trait("status", …)]` from the §6.2 taxonomy: `repaired` / `real-bug-pending-fix` / `flaky-quarantined`
- Any test left in `Skip` state MUST have an entry in the active project's `ledgers/real-bug-ledger.md` or `ledgers/flaky-ledger.md` with severity, fix-by date, and owner-TBD slot

**Exception clause**: Exceptions require explicit code review sign-off citing reason (e.g., "test already covers new behavior via existing parametric case", "change is internal refactor with no behavioral surface area", "test surface is generated by a tested upstream contract"). Bare "trivial" or "no time" exceptions are NOT acceptable.

**Enforcement** (per design.md §5.5 — NO CI script; over-engineering against the wrong failure mode):
1. PR template question: `.github/pull_request_template.md` checkbox prompts the author (FR-23 / task 081)
2. Code review procedure: `docs/procedures/testing-and-code-quality.md` requires reviewer confirmation (FR-24 / task 082)
3. Reviewer judgment: per this constraint section, applied at PR review

**Cross-reference**: See root [`CLAUDE.md`](../../CLAUDE.md) §10 for BFF Hygiene binding context including the test-update obligation.

#### F.1 Asymmetric-Registration Tier 1.5 Anti-Pattern (Binding per r2 task 081 / D-13)

**Codified 2026-06-01** from `sdap.bff.api-test-suite-repair-r2` task 011 + task 044 (Phase 4 Track E anti-drift effectiveness report) execution evidence: the original asymmetric-registration rule (cited above for RB-T028-03/04/05/06) catches the obvious BLOCKING cases but **misses LATENT cases where the missing service is only triggered by metadata-gen, not by a failing test**. r2 task 011 discovered **5 LATENT residuals iteratively** (ChatContextMappingService, DocxExportService, IWorkingDocumentService, IVisualizationService, IFileIndexingService) — each fix surfaced the next.

**Binding rule extension**: For every NEW service registration added to a `*Module.cs` file inside an `if (flag) { ... }` block:

1. **Identify all endpoint handlers** that inject the service (grep for the type as a method parameter in `src/server/api/Sprk.Bff.Api/Api/**`):
   ```bash
   # For a new service Foo:
   rg -t cs -n "[\s,(]Foo\s+\w+[,)]" src/server/api/Sprk.Bff.Api/Api/
   ```
2. **For each consuming endpoint, verify**: Is the `MapXxxEndpoints()` call in `Infrastructure/DI/EndpointMappingExtensions.cs` ITSELF wrapped in the same `if (flag)` block? If NO → apply ADR-032.
3. **Apply ADR-032 per the 3 patterns** (P1 Promote-to-unconditional / P2 Quiet no-op / P3 Fail-fast Null-Object). See [`.claude/adr/ADR-032-bff-nullobject-kill-switch.md`](../adr/ADR-032-bff-nullobject-kill-switch.md) §10 for the PR review checklist and full static-scan recipe.

**Why this rule exists**: r2 task 011 Phase 1a inventory identified 13 conditional services + matching unconditional consumers via a static pass. Phase 1c + Step 9.5 surfaced 5 MORE that the static pass missed — because:
- Phase 1a focused on "find conditional registrations" + "find unconditional endpoint mappings" but did NOT systematically cross-reference all CONSUMERS of conditional services across the full endpoint surface
- The 5 missed services were consumed by endpoints whose tests did not exercise the kill-switch state, OR their fixtures stubbed them via Moq (papering over the latent bug)

**The pattern is easy to introduce by accident** — it requires explicit reviewer discipline + the static-scan recipe to prevent. Apply to every PR touching `*Module.cs` DI files.

**Cross-reference**:
- ADR-032 (canonical pattern) — [`.claude/adr/ADR-032-bff-nullobject-kill-switch.md`](../adr/ADR-032-bff-nullobject-kill-switch.md)
- r2 evidence — [`projects/sdap.bff.api-test-suite-repair-r2/baseline/phase4-track-e-anti-drift-report-2026-06-01.md`](../../projects/sdap.bff.api-test-suite-repair-r2/baseline/phase4-track-e-anti-drift-report-2026-06-01.md) §2.1 + Appendix A
- Phase 5 procedure-doc codification — [`docs/procedures/testing-and-code-quality.md`](../../docs/procedures/testing-and-code-quality.md) §18.1
- Per-service inventory — [`projects/sdap.bff.api-test-suite-repair-r2/baseline/asymmetric-registration-inventory-2026-06-01.md`](../../projects/sdap.bff.api-test-suite-repair-r2/baseline/asymmetric-registration-inventory-2026-06-01.md)
- **2026-06-05 audit reinforcement** — [`bff-ai-architecture-audit-r1` LATENT BUG #1](../../projects/bff-ai-architecture-audit-r1/decisions/DR-003-public-contracts-facade.md) surfaced a **transitive** instance of this anti-pattern (`IInsightsAi` registered unconditionally, but ctor-resolved deps `IPlaybookOrchestrationService` + `IOpenAiClient` + `IInsightsPlaybookExecutionCache` conditional behind compound-AI gate → 500 instead of 503 under OFF). Fix: PR #351 moved facade registration into the compound-ON helper + added 4 Null peers in the compound-OFF helper. **Static scan extension**: the static scan must ALSO be applied transitively to the ctor dep chain of every conditional service.

##### F.1-runtime — Runtime-verifiable detection fixture (W4-2 / NEW 2026-06-05)

The static scan above catches the obvious case. The audit W4-2 finding recommends a complementary **runtime fixture** that boots the host with all 4 compound-gate combinations and resolves every public endpoint's ctor params:

```csharp
[Theory]
[InlineData(analysisEnabled: true,  docIntelEnabled: true)]   // ON × ON
[InlineData(analysisEnabled: true,  docIntelEnabled: false)]  // ON × OFF
[InlineData(analysisEnabled: false, docIntelEnabled: true)]   // OFF × ON
[InlineData(analysisEnabled: false, docIntelEnabled: false)]  // OFF × OFF
public async Task EveryPublicEndpoint_ResolvesItsHandlerCtorParams(bool analysisEnabled, bool docIntelEnabled) { /* ... */ }
```

When all 4 combinations resolve without `InvalidOperationException`, the §F.1 anti-pattern is empirically blocked. **Implemented 2026-10-09 (task 204e)** as `tests/Spaarke.ArchTests/Adr032/GateCombinationConstructibilityTests.cs`: it boots the real BFF per gate combination with `ValidateOnBuild`, ratcheted against a ledger of filed defects. The static half is `AsymmetricRegistrationTests` (scans `Program.cs` → every `Add*` registration → `if`/`else` paths). Both run in the blocking `arch-tests` job.

#### F.2 Fixture-Config-FIRST Inspection Protocol (Binding per r2 task 081 / D-13)

**Codified 2026-06-01** from r2 tasks 025 (RB-T028-07) + 037 (RB-T028-08) execution: in BOTH cases, the failing test was initially flagged as "verify subsumed by 011 cluster fix" but turned out to be a **fixture-config gap** (missing `CosmosPersistence:DatabaseName` in task 025; non-GUID `TestUserId` violating Entra ID `oid` contract in task 037).

**Binding rule**: When a test is Skip'd due to suspected DI/registration issue:

1. **FIRST inspect** the test fixture's config dictionary (`CustomWebAppFactory.cs`, `IntegrationTestFixture.cs`) for non-contract values vs production expectations
2. **THEN inspect** claims / auth state / mock setups for contract violations
3. **ONLY THEN** assume the bug is in production code

DO NOT collapse fixture-config gaps into "upstream cluster fix subsumes it" — this leaves a latent contract violation in the test fixture that will resurface in other tests.

**Cross-reference**: Phase 5 procedure-doc codification at [`docs/procedures/testing-and-code-quality.md`](../../docs/procedures/testing-and-code-quality.md) §18.2.

##### F.2.1 Env-name allow-list parity rule (Binding per spaarke-redis-cache-remediation-r2 FR-06 followup, 2026-06-29)

**Codified 2026-06-29** from the AzureMonitorGuard (R2 task 006) + CacheModule (R1 task 003) twin incident: both shipped startup fail-fast guards that allow-listed only `ASPNETCORE_ENVIRONMENT=Development`. Both broke CI months later when `WebApplicationFactory<Program>` fixtures landed using `ASPNETCORE_ENVIRONMENT=Testing` (the canonical ASP.NET Core test-runtime name). PR #520 surfaced the AzureMonitorGuard breakage; the proactive audit dispatched after that fix found the CacheModule had the same latent bug. Both fixed in PR #521.

**The bug class**:
- Code throws / returns based on `IHostEnvironment.IsDevelopment()` or `EnvironmentName == "Development"`.
- The only allow-listed env is `Development`.
- A `WebApplicationFactory<Program>`-based integration test fixture uses `UseEnvironment("Testing")` (canonical ASP.NET Core convention) and inherits the throwing path.
- CI is invisibly broken until someone runs full integration tests + sees `InvalidOperationException` at `WebApplicationFactory<>` construction time.

**Binding rule — when adding ANY startup invariant that branches on env name**:

1. **Allow-list `Testing` alongside `Development`** (the default). Use a single helper variable named `isLocalLike` (or equivalent) computed once at the top:
   ```csharp
   var isLocalLike = environment.IsDevelopment() ||
       string.Equals(environment.EnvironmentName, "Testing", StringComparison.OrdinalIgnoreCase);
   ```
   App Service uses `ASPNETCORE_ENVIRONMENT=Production`, never `Testing`, so allow-listing it does NOT weaken the deployed-env guarantee. `Staging` / `Demo` / `QA` are deployed envs where the invariant MUST still fire.

2. **OR**, if the gate genuinely needs to throw in `Testing` (rare; argue the case): perform a full §F.2 fixture sweep in the SAME PR, updating EVERY `WebApplicationFactory<Program>`-based fixture that may inherit the throwing path. This is the same protocol R1 task 009 used for the original CacheModule 4-branch fail-fast (337 latent test failures swept in 15 fixtures).

3. **Add a case-insensitive Theory unit test** verifying the env-name allow-list matches ASP.NET Core's convention:
   ```csharp
   [Theory]
   [InlineData("testing")]
   [InlineData("TESTING")]
   [InlineData("Testing")]
   public void Guard_TestingEnvNameIsCaseInsensitive(string envName) { ... }
   ```
   The Theory acts as a forcing function: if someone tightens the env-name match later, this test breaks loudly.

4. **Update the InvalidOperationException message** to enumerate the actual allow-list explicitly (e.g., "Development or Testing only", NOT "Development only" or "non-Development"). Operators reading the error need the correct allow-list to debug. The original FR-06 message said "non-Development environments" — accurate-but-misleading; the followup PR #521 changed it to "deployed environments (Staging, Production, etc.)".

5. **Reviewer checklist** (load this section explicitly when reviewing any BFF-touching task that adds a `throw new InvalidOperationException(...)` in `Infrastructure/DI/*Module.cs` or `Infrastructure/Startup/*.cs`):
   - [ ] Does the gate allow-list `Testing` alongside `Development`? (If no: rule 2 above must be argued.)
   - [ ] Is the exception message accurate about which envs are allow-listed? (Avoid "non-X" phrasing; enumerate explicitly.)
   - [ ] Is there a case-insensitive Theory test for the Testing env-name match?

**Audit lineage** (2026-06-29):
- AzureMonitorGuard.cs — broken on master from 2026-06-27 (PR #489 merge); fixed in PR #521.
- CacheModule.cs — broken from R1 task 003 (2026-06-25, PR #458 merge); fixed in PR #521.
- CorsModule.cs — already correctly allow-lists both `Development` AND `Testing` (no fix needed).
- StartupValidationService.cs — does NOT gate by env; throws on missing required options in any env. No bug class match.

**Cross-reference**: `projects/spaarke-redis-cache-remediation-r2/notes/post-deploy-verification.md` for FR-06 implementation; audit report compiled into PR #521 description.

#### F.3 Empirical-Reproduction-FIRST Protocol (Binding per r2 task 081 / D-13)

**Codified 2026-06-01** from r2 tasks 010 (RB-T044-01), 011 (RB-T028-03/04/05/06 cluster), 012 (RB-T028-02) execution: **r1 ledger entries' recommended fixes were INCOMPLETE in 100% of investigated cases**. Each task's agent surfaced an empirical correction:
- Task 010: ledger's one-line `fromTurnIndex` inversion would have broken `Sanitizer_StripsRetrievalBlocks_PreservesConclusions`. Two-mode semantic implemented instead.
- Task 011: ledger framed as "4-entry cluster, shared root cause"; actual scope was 18 services across 5-layer asymmetric cascade.
- Task 012: ledger cited `Layer2OutcomeExtractor.cs` which didn't exist; actual fix was in `GroundingVerifier.cs` (CRLF↔LF normalization gap).

**Binding rule**: Before applying a ledger entry's recommended fix:

1. **Read the production code path** from the test's failure point backward to the ledger's cited location
2. **Hand-trace** the production behavior against the test's input
3. **Reproduce the failure empirically** (run the test with the prior code; observe the actual error)
4. **If actual root cause differs from ledger's hypothesis**: file a path-b decision record (`projects/{project}/decisions/D-XX-{ledger-id}-resolution.md`) documenting the corrected analysis BEFORE applying the fix

**Cross-reference**: Phase 5 procedure-doc codification at [`docs/procedures/testing-and-code-quality.md`](../../docs/procedures/testing-and-code-quality.md) §18.3.

#### F.4 Deploy Coordination Across Parallel Projects (Binding per Insights Engine r2 Wave B post-merge)

**Codified 2026-06-02** from Insights Engine r2 Wave B post-merge planning: multiple worktree-based projects can touch BFF code concurrently. No workflow deploys the BFF and a merge to master deploys nothing (`deploy-bff-api.yml` was deleted 2026-12-27; its production App Service was decommissioned):

| Target | How it is deployed |
|---|---|
| Dev (`spaarke-bff-dev`) | `scripts/Deploy-BffApi.ps1`, run by the release coordinator |
| A customer environment | `publish-bff-artifact.yml` (manual, `publish: true`) publishes a build of a master commit; the control plane's H9 step deploys it in the customer's next provisioning run |

**Binding rules**:

1. **Customer deploys go through PR-to-master only**: `publish-bff-artifact.yml` builds only commits that are on master. Master is protected; no direct push. Status checks (Build, Trivy, actionlint, Security Scan, Client Quality) must pass. This means a customer cannot be deployed to by accident or by uncoordinated dev action.

2. **`spaarke-bff-dev` is shared state**. A `Deploy-BffApi.ps1` run from any worktree overwrites the running deployment. Last write wins. **MUST coordinate dev deploys** when multiple projects are actively iterating:
   - Deploy dev with `scripts/Deploy-BffApi.ps1` (default target `spaarke-bff-dev`).
   - **Avoid**: ad-hoc `Deploy-BffApi.ps1` from a worktree from a project session at all: send the request to the release coordinator, the only session that deploys (`docs/procedures/release-coordination.md`)

3. **For active worktree projects with BFF changes**: until merge, the project's BFF changes are dev-only. **Don't deploy from the worktree branch close to another project's smoke window.** Use dry-run / build verification (`dotnet build` + `dotnet test`) for as much validation as possible without deploying.

4. **A merge to master deploys nothing**: ask the release coordinator for the dev deploy (`docs/procedures/release-coordination.md`). Whoever publishes a customer build first reads the release-order notes in `docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md` §7.6, because the published build is what every customer's next run deploys.

**Cross-reference**: [`docs/procedures/dev-bff-deploy-coordination.md`](../../docs/procedures/dev-bff-deploy-coordination.md) (referenced; expand here if/when a longer narrative is needed). For solo-deploy mechanics see [`.claude/skills/bff-deploy/SKILL.md`](../skills/bff-deploy/SKILL.md).

#### F.5 Tier-1-IOptions Deploy Checklist (Binding per customer-provisioning-orchestration-r1 task 204e / punch row B15)

**Codified 2026-10-09** from the F20/F20a SIGABRT chain (2026-08-24) and the task 081.5 rollback: an options type registered with `AddOptions<T>()…ValidateOnStart()` refuses to boot a stamp whose settings do not satisfy it, and nothing used to connect "this type demands key K" to "something deploys K". `IOptionsDriftTests.IOptionsInventoryMustMatchManifest` now enforces it in the blocking `arch-tests` job; this checklist is what the reviewer applies when a PR adds or changes such a chain.

1. **Manifest entry.** Every key `T` demands at startup (each `[Required]` member, and each key a custom `IValidateOptions<T>` or `.Validate(…)` lambda demands outside Development/Testing) has an entry in `scripts/canonical-secret-catalog/manifest.yaml`: a secret's `app_settings` or a `per_env_settings` key (with a `per_env_source` from the closed `PerEnvSourceCatalog` set), or a setting in `customer.bicep`. `appsettings.template.json` does not count: it is not published to a stamp.
2. **Secret binding provisioned.** If a demanded key is a secret, the manifest `secrets:` entry exists, `customer.bicep`'s `kvSecretValues` (or the entry's `value_source`) writes it, and the app setting is a Key Vault reference to the canonical secret name. A reference with no value surfaces the literal `@Microsoft.KeyVault(...)` string as the setting.
3. **Fail-fast path tested.** A test proves the missing-config failure is the intended one: `T`'s validator rejects an empty value with a message naming the key (a pure `Validate(…)` unit test), and for an environment-conditional rule a case per environment class. Do not rely on the booted-host route guard to notice.
4. **Local run before approving.** The reviewer runs `dotnet test tests/Spaarke.ArchTests --filter "FullyQualifiedName~IOptionsDriftTests"`. A failure is one of: `NO CHANNEL` (do step 1; never weaken the validator), `NO CENSUS ENTRY` (add the type to `IOptionsDriftTests.Census` with the keys its validator demands, each `Supplied`, `Exempt` with the gate that is off for every stamp, named in the row's `Gate` — the test fails if a stamp channel writes that gate, or `KnownDrift` with a filed row), `NOW SUPPLIED` (change the ledger entry to `Supplied`).

A `KnownDrift` entry is a confirmed deployment gap with a filed punch-list row, never a way to make CI pass. Case study: SESSION 5 Model 1 Prod stand-up (the sequential-gate chain behind `e3a15db91`) and the task 204e findings (rows 204e-F5..F8: `Onboarding:HmacSigningKey`, `PublicConfig:*`, `Graph:Scopes`, `ServiceBus:QueueName` had no stamp channel). Closed by task 258: PublicConfig/Graph:Scopes/ServiceBus:QueueName are written by H4b; the Onboarding consent callback is off unless `Onboarding:Enabled`.

**Cross-reference**: `tests/Spaarke.ArchTests/IOptionsDriftTests.cs`; `.claude/constraints/provisioning.md` "Progressive fail-fast recovery"; `.claude/patterns/provisioning/manifest-driven-secret-catalog.md`.

### G. Action / Node / Playbook Config Boundary — Dispatch + Prompt + Categorization (Binding per R4 canonical-truth loop 2026-06-26; rewritten per R7 spec FR-29 on 2026-06-29)

**Codified 2026-06-26** from the spaarke-daily-update-service-r4 canonical-truth loop after surfacing a design smell where playbook config gets stuffed into the wrong column (node-level wire-up onto Action row, playbook-level scope decisions in node configjson, or node-graph data in `sprk_analysisplaybook.sprk_configjson` — which the runtime ignores).

**Rewritten 2026-06-29** per R7 single-hop-dispatch reform (FR-07/08/09 + FR-29). The legacy 3-layer dispatch storage (`node.sprk_nodetype` + `Action.sprk_executoractiontype` INT + `Action.sprk_actiontypeid` lookup) was removed; the Wave 4 schema cleanup (tasks 043+044) dropped the two Action-side columns. Dispatch identity now lives single-source-of-truth on the **node**, prompt template still on Action, categorization preserved as decorative table for makers.

**Binding rule**: every new config field added to the playbook surface (column on `sprk_analysisaction`, `sprk_analysisplaybook`, `sprk_playbooknode`; JSON property inside `sprk_canvaslayoutjson` or any `sprk_configjson`; N:N scope entry) MUST be placed in the correct "home" per the decision tree in [`docs/architecture/ai-architecture-actions-nodes-scopes.md`](../../docs/architecture/ai-architecture-actions-nodes-scopes.md):

| Home | What lives here (post-R7) |
|---|---|
| **A. Action row** | Action-intrinsic prompt template: `sprk_systemprompt` (Memo), `sprk_outputschemajson` (Memo), `sprk_temperature` (Decimal). Action is a **reusable prompt template for prompt-driven executors** (AiAnalysis, AiCompletion, AiEmbedding). Action does NOT carry dispatch identity post-R7 — the `sprk_actiontypeid` lookup + `sprk_executoractiontype` INT columns were dropped in Wave 4. |
| **B. Playbook row direct columns** | Playbook header metadata: name, type, capabilities, builder hints, canvas JSON |
| **C. Node row** (incl. `sprk_configjson`) | **Per-node DISPATCH identity** (`sprk_executortype` Choice — the single-hop dispatch axis; 33 values from global `sprk_playbookexecutortype`) + per-node runtime config: optional Action FK (required for prompt-driven executors, NULL for pure), input bindings, dependencies, output variable, position, executor-specific input shape. |
| **D. N:N scope relationships** | Declarative resource scope: which Actions/Skills/Knowledge/Tools the playbook is allowed/expected to use. The `sprk_analysisactiontype` lookup table is preserved (FR-05) for decorative maker categorization — NOT for runtime dispatch. |

**Binding MUST rules** (R7 dispatch contract):

- ✅ **MUST dispatch from `sprk_playbooknode.sprk_executortype`** (Choice; required on every node post-FR-19 backfill). `PlaybookOrchestrationService.ExecuteNodeAsync` reads this single-hop and routes to the matching `INodeExecutor` registration.
- ✅ **MUST read prompt content from Action via `sprk_playbooknode.sprk_actionid`** when the executor is prompt-driven (AiAnalysis / AiCompletion / AiEmbedding). Action FK is OPTIONAL at schema level, REQUIRED at executor `Validate()` for prompt-driven executors. Pure executors (Condition, Start, ReturnResponse, EntityNameValidator, UpdateRecord, SendEmail, etc.) MUST leave Action FK NULL.
- ✅ **MUST use the `Services/Ai/PublicContracts/` facade** for any CRUD code that needs AI capability (per ADR-013).
- ✅ **MUST declare `GetConfigSchema()`** on every new `INodeExecutor` (per FR-16 + Wave 3 tasks 030-036); the schema is declared in code and consumed at authoring/validation time. (The former `GET /api/ai/playbook-builder/executor-config-schemas` endpoint was DELETED 2026-07-07 by ai-architecture-redesign-r1 task 050 with the AI-assisted builder surface — validate against the `INodeExecutor.GetConfigSchema()` implementations in source instead.)

**Binding MUST NOT rules** (R7 dispatch anti-patterns):

- ❌ **MUST NOT read `sprk_analysisaction.sprk_actiontypeid`** (lookup column — DROPPED in Wave 4 task 043, 2026-06-29). The column literally does not exist; any request that projects it will 400.
- ❌ **MUST NOT read `sprk_analysisaction.sprk_executoractiontype`** (INT column — DROPPED in Wave 4 task 044, 2026-06-29). Same 400 failure mode.
- ❌ **MUST NOT chain through `sprk_analysisactiontype` lookup table for runtime dispatch decisions** — the table is preserved (FR-05) for decorative maker categorization only. Browse-read for picker UI: OK. Dispatch read: forbidden.
- ❌ **MUST NOT read `sprk_playbooknode.sprk_nodetype`** — column was removed from schema pre-R7. The current canonical column is `sprk_executortype`.
- ❌ **MUST NOT read `sprk_playbooknode.sprk_configjson.__actionType`** as a fallback dispatch signal — the structural fallback ladder (~150 LOC) was deleted in Wave 2 task 025. Reading `__actionType` is now load-NOT-bearing.
- ❌ **MUST NOT carry dispatch identity on the Action** in any form. Action JPS describes WHAT the Action does (prompt + schema + temperature); the consuming node describes WHO runs it (executor) and HOW it's wired (config).

**Specifically MUST NOT** (legacy R4-era anti-patterns, still binding):

- ❌ **Stuff node-level wire-up into `sprk_analysisaction.sprk_configjson`** — defeats Action reusability across playbooks. (Note: `sprk_configurationjson` with "uration" does NOT exist on `sprk_analysisaction`; the canonical column is `sprk_configjson` on node + playbook.)
- ❌ **Stuff playbook-level scope decisions into `sprk_playbooknode.sprk_configjson`** — bypasses `jps-playbook-audit` + `jps-scope-refresh` tooling.
- ❌ **Use `sprk_analysisplaybook.sprk_configjson` to carry node-graph data when `sprk_playbooknode` rows exist** — runtime reads node rows, not playbook configjson. This was the R4 deploy bug.
- ❌ **Routing config (destination, widgetType, deliveryType) in node configJson** — current state per `node-routing-config.schema.json`; flagged as tech debt for R5/R6 promotion to first-class columns. Acceptable for now but call out in `design.md` Placement Justification.

**Decision criteria (3 fast questions)**:

1. **My code needs to decide which executor to run** → read `node.sprk_executortype` Choice. Single-hop. No ladder. No fallback.
2. **My code needs the prompt template / output schema / temperature** → resolve `node.sprk_actionid` lookup → `sprk_analysisaction` row → read the three Memo/Decimal columns.
3. **My code is rendering a maker browser / picker / filter** → use the `sprk_analysisactiontype` lookup table (decorative categorization). Do not use it for runtime dispatch.

**Pre-merge check**: the PR description's Placement Justification section MUST state, for each new config field: (1) which Home the field belongs to; (2) why it does NOT belong to any of the other three Homes; (3) if it lives in `sprk_configjson` (per-node), why first-class columns weren't justified. For dispatch-touching code: explicitly cite which of the §G MUST/MUST NOT rules above apply.

**Cross-reference**:
- [`docs/architecture/ai-architecture-actions-nodes-scopes.md`](../../docs/architecture/ai-architecture-actions-nodes-scopes.md) — the canonical decision tree + worked examples (R4 surfaces, updated R7 Wave 6 task 062 for new 4-Home tree).
- Root [`CLAUDE.md`](../../CLAUDE.md) §10 BFF Hygiene — invokes this constraint file at every BFF-touching task.
- [`docs/adr/ADR-013-ai-architecture.md`](../../docs/adr/ADR-013-ai-architecture.md) — BFF AI architecture (IInvokePlaybookAi triangle stays canonical; R7 deepens, doesn't replace).
- R7 spec FR-07 (single-hop dispatch), FR-08 (delete structural fallback), FR-09 (delete Action override branch), FR-12 (AiCompletionNodeExecutor), FR-29 (this rewrite), FR-16 (typed config schemas).

---

### H. Hot-Path Declaration (Binding per ci-cd-unit-test-remediation-r1 FR-C04, added 2026-06-26; renumbered §G→§H on 2026-06-29 to fix duplicate-§G ambiguity introduced by parallel project landings)

Any project that touches BFF (`src/server/api/Sprk.Bff.Api/**`, `src/server/shared/Spaarke.Core/**`, or `src/server/shared/Spaarke.Dataverse/**`) — or that touches the parallel SpaarkeAi code page at `src/solutions/SpaarkeAi/**` — MUST include a `<hot-path-declaration>` XML block in its `design.md`. The block enumerates the project's hot-path touches across five surfaces so concurrent projects can coordinate ordering.

**Required block format**:

```xml
<hot-path-declaration>
  <bff-api>YES | NO — describe what's touched if YES</bff-api>
  <spaarke-ai>YES | NO — describe what's touched if YES</spaarke-ai>
  <ci-workflows>YES | NO — describe which workflows if YES</ci-workflows>
  <skill-directives>YES | NO — describe which .claude/skills/* if YES</skill-directives>
  <root-CLAUDE-md>YES | NO — describe which sections if YES</root-CLAUDE-md>
</hot-path-declaration>
```

**Enforcement points**:

- **`/project-pipeline` Step 3** (modified by ci-cd-unit-test-remediation-r1 task CICD-061): emits HARD WARNING if a new BFF/SpaarkeAi-touching project's design.md is missing this block. Pipeline proceeds (informational only) but flags for backfill.
- **`/task-execute` Step 0.5** (modified by ci-cd-unit-test-remediation-r1 task CICD-060): cross-references `projects/INDEX.md` against the project's hot-path declaration; auto-invokes `/conflict-check` if changed files match the watchlist in `.claude/skills/conflict-check/SKILL.md`.
- **Code review**: PR reviewer checks the block exists and matches the actual changes. Discrepancy = update one or the other.

**Why this rule exists** (evidence): the 2026-06-26 sweep by `ci-cd-unit-test-remediation-r1` task CICD-030 found **17 active worktrees** with **13 touching BFF** and **8 touching SpaarkeAi**. Without coordination, concurrent edits to `Program.cs`, `Services/Ai/*Module.cs`, widget/route registries, and `package.json` produce avoidable rebase pain and deploy reordering. The declaration is the cheap up-front signal that lets the operator sequence merges intelligently.

**Cross-reference**: [`projects/INDEX.md`](../../projects/INDEX.md) (the live registry of active worktrees + their hot-path declarations). The pipeline appends rows; task-execute reads rows.

---

## MUST NOT Rules

- **MUST NOT** add new code to the BFF without considering "should this go elsewhere?" — even one sentence in the PR description satisfies the rule; absence does not
- **MUST NOT** add new direct CRUD→AI dependencies (use `Services/Ai/PublicContracts/` facades)
- **MUST NOT** add packages that introduce known HIGH-severity CVEs (no upstream fix → escalation in `.claude/rules/bff-hygiene.md` item 5)
- **MUST NOT** add `<PublishTrimmed>true</PublishTrimmed>` or `<PublishAot>true</PublishAot>` — the BFF's reflection-heavy stack (Graph SDK, Identity.Web, EF, DI, JSON serializers) breaks silently under trimming
- **MUST NOT** publish from `/tmp` or any directory outside `deploy/api-publish/` (per [`azure-deployment.md`](azure-deployment.md) — produces incomplete ~22 MB packages, missing DLLs, silent 404s)
- **MUST NOT** bypass the `bff-deploy` skill for deploys (it enforces hash-verify, health-check window, slot-swap rollback)

---

## Decision Criteria: Does This Belong in the BFF?

Use this table when designing new functionality. **All four "BFF" answers → BFF. Three or four "elsewhere" answers + concrete justification → write a design doc and consult before proceeding.**

| Question | Answer → BFF | Answer → Elsewhere |
|---|---|---|
| Does it have a latency/TTFB budget against BFF state (<500ms)? | YES | NO (consider Functions) |
| Does it write to BFF-managed session/audit/safety state in the same request lifecycle? | YES | NO |
| Does it require retroactive annotation of a streaming response? | YES | NO |
| Does ADR-052 place it outside the BFF (an F-signal outweighs the costs)? | NO | YES (Functions / Container Apps Jobs per ADR-052) |
| Is it a thin facade exposing capabilities to EXTERNAL consumers (e.g., MCP for M365 Copilot)? | (consider) | (consider — needs successor ADR per refined ADR-013) |

---

## Project-Level Imperative

If you are scoping a new project that will add code to the BFF, the project's `design.md` MUST include:

1. **Placement justification section**: which new code lives in BFF, which lives in Functions, which (if any) lives in a future separate deployable. Cite the decision criteria above with a one-sentence answer per row for each major component.
2. **Size impact estimate**: rough estimate of the whole project's compressed publish-size delta. If >2 MB, the owner acknowledges it at design review. (Project-level; separate from the per-task measurement and its ≥ +5 MB justification trigger in `.claude/rules/bff-hygiene.md` item 4.)
3. **Boundary preservation statement**: confirmation that new code follows facade patterns where applicable (no new direct CRUD→AI deps); follows feature-module DI; follows endpoint-filter auth.
4. **Reference to this file**: cite `.claude/constraints/bff-extensions.md` in the project's design.md as a binding constraint.

This is non-negotiable. Projects that skip these sections will be flagged in code review.

---

## Quick Reference

```csharp
// ✅ CORRECT: CRUD code (Workspace) consuming AI through facade
public class BriefingService
{
    private readonly IBriefingAi _ai;  // facade in Services/Ai/PublicContracts/
    public BriefingService(IBriefingAi ai) { _ai = ai; }
}

// ❌ WRONG: CRUD code (Workspace) directly injecting AI-internal type
public class BriefingService
{
    private readonly IOpenAiClient _openAi;  // AI-internal; do not inject here
    public BriefingService(IOpenAiClient openAi) { _openAi = openAi; }
}

// ✅ CORRECT: New endpoint via extension method
public static class MyFeatureEndpoints
{
    public static IEndpointRouteBuilder MapMyFeatureEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/my-feature", Handle)
           .AddEndpointFilter<MyAuthFilter>()
           .RequireAuthorization()
           .RequireRateLimiting("standard");
        return app;
    }
}

// ❌ WRONG: Endpoint directly in Program.cs
app.MapPost("/api/my-feature", async (HttpContext ctx, ...) => { ... });  // do not do this
```

---

## Pattern Files (Complete Examples)

- [`.claude/patterns/api/endpoint-definition.md`](../patterns/api/endpoint-definition.md) — how to add endpoints
- [`.claude/patterns/api/service-registration.md`](../patterns/api/service-registration.md) — feature-module DI patterns
- [`.claude/patterns/api/endpoint-filters.md`](../patterns/api/endpoint-filters.md) — authorization patterns
- [`.claude/patterns/api/background-workers.md`](../patterns/api/background-workers.md) — BackgroundService and Job Contract patterns

---

## Source ADRs (Full Context)

- [ADR-001 Minimal API](../../docs/adr/ADR-001-minimal-api-and-workers.md) — the single BFF runtime
- [ADR-052 Workload Placement](../../docs/adr/ADR-052-workload-placement.md) — where background, scheduled and event-driven work runs
- [ADR-007 SpeFileStore Facade](../../docs/adr/ADR-007-spe-storage-seam-minimalism.md) — file access via facade
- [ADR-008 Endpoint Filters](../../docs/adr/ADR-008-authorization-endpoint-filters.md) — authorization model
- [ADR-010 DI Minimalism](../../docs/adr/ADR-010-di-minimalism.md) — feature-module DI
- [ADR-013 AI Architecture (refined 2026-05-20)](../../docs/adr/ADR-013-ai-architecture.md) — decision criteria for AI placement; supersedes the prior categorical rejection of separate AI services
- ADR-029 (forthcoming, from `projects/sdap-bff-api-remediation-fix/`) — publish hygiene + CI guards

---

## Related

- [`.claude/constraints/api.md`](api.md) — endpoint-level constraints (load alongside this file)
- [`.claude/constraints/azure-deployment.md`](azure-deployment.md) — deploy-time constraints (publish location, baseline size)
- [`.claude/constraints/ai.md`](ai.md) — AI-specific MUST/MUST NOT
- [`docs/assessments/bff-ai-extraction-assessment-2026-05-20.md`](../../docs/assessments/bff-ai-extraction-assessment-2026-05-20.md) — the evidence base behind this constraint

---

**Lines**: ~160
**Purpose**: Make additions to the BFF deliberate. Prevent the "many projects each adding without holistic consideration" pattern from continuing.
