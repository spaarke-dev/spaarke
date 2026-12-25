// -----------------------------------------------------------------------------
// HandlerFleetRegistrationModule.cs
//
// The provisioning handler fleet's DI: every handler's concrete type, its
// options and its collaborators, in the order the L2 Worker host registered
// them. Moved verbatim out of Sprk.Provisioning.ControlPlane.Worker/Program.cs
// (#2866): the host kept a second copy of every handler namespace's `using`
// list next to HandlerDispatchRegistrationModule's, and the weekly duplication
// sweep flagged the pair. The registrations are unchanged; Program.cs calls
// this at the same point, so the registration order is the same.
//
// The keyed IProvisioningHandler surface the dispatcher resolves stays in
// HandlerDispatchRegistrationModule (task 103); it forwards to the concrete
// types registered here.
//
// Comments in the handler files that say a registration is "in
// Worker/Program.cs" (or quote a Program.cs line) mean this file.
// -----------------------------------------------------------------------------

using Azure.Core;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Core.Models;
using Sprk.Provisioning.ControlPlane.Handlers.AiSearchIndex;
using Sprk.Provisioning.ControlPlane.Handlers.AiSeedChain;
using Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;
using Sprk.Provisioning.ControlPlane.Handlers.BffDeploy;
using Sprk.Provisioning.ControlPlane.Handlers.BicepInfraDeploy;
using Sprk.Provisioning.ControlPlane.Handlers.BillingAdminRole;
using Sprk.Provisioning.ControlPlane.Handlers.DocumentPointerSettings;
using Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;
using Sprk.Provisioning.ControlPlane.Handlers.ConsentCapture;
using Sprk.Provisioning.ControlPlane.Handlers.Credentials;
using Sprk.Provisioning.ControlPlane.Handlers.CustomerOwnerTeams;
using Sprk.Provisioning.ControlPlane.Handlers.DataverseAppUserGraphParity;
using Sprk.Provisioning.ControlPlane.Handlers.DataverseEnvCreation;
using Sprk.Provisioning.ControlPlane.Handlers.E2EAcceptance;
using Sprk.Provisioning.ControlPlane.Handlers.EntraAppReg;
using Sprk.Provisioning.ControlPlane.Handlers.EnvVarValues;
using Sprk.Provisioning.ControlPlane.Handlers.GuestExternalFlag;
using Sprk.Provisioning.ControlPlane.Handlers.IntegrationWiring;
using Sprk.Provisioning.ControlPlane.Handlers.KvSecretsPopulation;
using Sprk.Provisioning.ControlPlane.Handlers.RuntimeReferences;
using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;
using Sprk.Provisioning.ControlPlane.Handlers.SolutionImport;
using Sprk.Provisioning.ControlPlane.Handlers.SpeContainer;
using Sprk.Provisioning.ControlPlane.Handlers.SubscriptionReadiness;
using Sprk.Provisioning.ControlPlane.Handlers.UserProvisioning;
using Sprk.Provisioning.ControlPlane.Infrastructure.Http;
using Sprk.Provisioning.ControlPlane.Modules;
using Sprk.Provisioning.ControlPlane.Registry;

namespace Sprk.Provisioning.ControlPlane.Handlers;

/// <summary>
/// Registers the provisioning handler fleet (every handler's concrete type, options and collaborators) for the L2
/// Worker host. Program.cs calls it once, where these registrations used to be inline.
/// </summary>
public static class HandlerFleetRegistrationModule
{
    /// <summary>Adds the handler fleet's registrations, in the order the Worker host has always made them.</summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">The host configuration the handlers' options bind from.</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddProvisioningHandlerFleet(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // Task 041: Provisioning handler surface — H0 preflight handler + the four
        // IPreflightQuotaProbe registrations (one per script under
        // scripts/preflight/*.ps1). H0 blocks the pipeline BEFORE H1 starts on any
        // insufficient headroom (spec.md FR-01 + NFR-12; design.md § 15 north-star:
        // surface lead-time items UP-FRONT, not after the 30-min Bicep step). The
        // dispatcher (task 102) resolves H0 by HandlerId; today they resolve via
        // IProvisioningHandler for unit tests + the temporary H0-enqueues-H0.5
        // bridge documented in H0PreflightHandler.
        services.AddProvisioningHandlers(configuration);

        // Task 042: H0.5 consent-capture handler. Task 112 (Wave G-1 C1.4) built
        // the real Path X (MI-native) DataverseEnvironmentRegistryClient; task 122
        // (Wave G-2, THIS registration) swaps the NullDataverseEnvironmentRegistryClient
        // placeholder for it via DataverseEnvironmentRegistryModule.AddDataverseEnvironmentRegistry.
        // This is a GLOBAL swap — the same IDataverseEnvironmentRegistryClient
        // registration also serves H13's idempotency-short-circuit registry
        // Ready-check READ (AddH13E2EAcceptanceGateHandler below); H13's WRITE path
        // (IRegistrySetupStatusUpdater) is a SEPARATE seam swapped independently by
        // task 184. NullDataverseEnvironmentRegistryClient is NOT deleted — it
        // remains in Sprk.Provisioning.ControlPlane.Core/Registry/ as the documented
        // ADR-032 P2 Null-Object shape (its own unit tests in
        // DataverseEnvironmentRegistryClientTests.cs continue to exercise its
        // contract) but is no longer registered anywhere in this composition root.
        // Registration UNCONDITIONAL — no feature-gate branch; DS-8 mandates Path X
        // be real from day one (no environment-based kill-switch for this seam).
        // NFR-05: DataverseEnvironmentRegistryOptions.Validate() fails fast at boot
        // if DataverseEnvironmentRegistry:AdminEnvironmentUrl is unset — see
        // infrastructure/bicep/modules/controlplane-worker-app-service.bicep for the
        // corresponding app-setting (added alongside this swap so a live deploy
        // does not crash-loop on the newly-unconditional requirement).
        // Placement Justification (CLAUDE.md §10): the handler lives in L2 (not
        // BFF) per spec §5.2 / D3 / D8 / D12; it consumes NO AI-internal types
        // (ADR-013 forcing-function rule — no IActionResolver, IActionRunner,
        // IOpenAiClient, IPlaybookService injection).
        services.AddDataverseEnvironmentRegistry(configuration);
        services.AddScoped<H05ConsentCaptureHandler>();

        // Task 043 / task 121: H1 subscription-readiness handler + real ARM readiness
        // probe. Task 121 (Wave G-2) replaced the Wave-C4 NullSubscriptionReadinessProbe
        // placeholder (which returned Passed=true unconditionally, no ARM call — DS-4
        // §3's classified PLACEHOLDER) with ArmSubscriptionReadinessProbe — a real
        // Azure.ResourceManager-SDK-backed impl performing two ARM calls:
        //   (1) ArmClient.GetSubscriptionResource(...).GetAsync() for reachability
        //       (equivalent to `az account show`).
        //   (2) ArmClient.GetManagedServicesRegistrationAssignments(...).GetAllAsync()
        //       for Lighthouse delegation (CustomerOwned tenancy branch only, gated
        //       by the H1 handler — not this probe).
        // The probe is constructed via a factory lambda that wraps the TokenCredential
        // singleton already registered by AddCosmosModule (UAMI-pinned via
        // ManagedIdentity:ClientId, ADR-028 MI-outbound) in a probe-local ArmClient —
        // no second credential chain, no shared ArmClient DI registration (keeps this
        // registration self-contained against sibling Wave-G-2 handler ports that may
        // also construct their own ArmClient instances for other resource types).
        // Both registrations UNCONDITIONAL per ADR-032 — no feature-gate branches.
        // Placement Justification (CLAUDE.md §10): H1 lives in L2 (not BFF) per
        // spec §5.2 / D3 / D8 / D12; it consumes NO AI-internal types (ADR-013).
        // H1 uses IProvisioningRunRepository (task 037) + IHandlerEnqueuer (task
        // 038); no BFF-facade dependencies. Downstream H2a is owned by sibling
        // task 044.
        services.AddSingleton<ISubscriptionReadinessProbe>(sp =>
        {
            var credential = sp.GetRequiredService<TokenCredential>();
            var armClient = new Azure.ResourceManager.ArmClient(credential);
            var logger = sp.GetRequiredService<ILogger<ArmSubscriptionReadinessProbe>>();
            return new ArmSubscriptionReadinessProbe(armClient, logger);
        });
        // HANDLER-04 (Wave 2 pre-dispatch remediation 2026-08-27): bind
        // SubscriptionReadinessOptions with the canonical required-provider list
        // H1 registers + polls before H2a's Bicep deploy. Sensible defaults ship
        // in the options class; operators override via config section
        // `SubscriptionReadiness:RequiredResourceProviders` if the platform
        // composition changes.
        services.Configure<SubscriptionReadinessOptions>(
            configuration.GetSection("SubscriptionReadiness"));
        services.AddScoped<H1SubscriptionReadinessHandler>();

        // Task 044 / task 123: H2a Bicep infra-deploy handler + four collaborator
        // seams. Task 123 (Wave G-2, Option D hybrid) replaced the three shell-out
        // collaborators (ProvisionCustomerScriptBicepDeployRunner /
        // AzCliArmKeyVaultRefProbe / AzCliUpgradeDriftDetector — all RETIRED, kept
        // on disk unregistered per the retirement banners in their file headers)
        // with pure Azure.ResourceManager SDK ports: ArmDeploymentRunner
        // (SubscriptionResource.GetArmDeployments().CreateOrUpdateAsync() against
        // the CI-precompiled ARM JSON artifact task 117 publishes),
        // ArmKeyVaultRefProbe (WebSiteResource/WebSiteSlotResource.Data.KeyVaultReferenceIdentity),
        // and ArmWhatIfDriftDetector (ArmDeploymentResource.WhatIfAsync() — typed
        // WhatIfChange[] results, not stdout-parsed JSON). ArmTemplateInspector
        // (task 245b, concrete — pure, no seam): it checks the resolved ARM template
        // JSON H2a deploys — the earlier on-disk .bicep inspector read a directory the
        // publish output never contained. All registrations UNCONDITIONAL per
        // ADR-032 — SignalR is the feature-gated resource, not the handler; the
        // handler passes through the SignalREnabled parameter to the runner
        // unconditionally (Null-Object kill-switch applies to the RESOURCE, not the
        // DI branch — spec MUST rule + design.md §7.2 row 13).
        //
        // ArmClient + BlobContainerClient are constructed via factory lambdas that
        // reuse the shared UAMI-pinned TokenCredential singleton already registered
        // by AddCosmosModule (ADR-028 MI-outbound) — NO shared ArmClient/
        // BlobContainerClient DI singleton registration, so this stays
        // self-contained against sibling Wave-G-2 handler ports that construct
        // their OWN ArmClient/Blob clients for other resource types (parity with
        // task 121's ArmSubscriptionReadinessProbe registration comment above).
        //
        // Placement Justification (CLAUDE.md §10): H2a lives in L2 (not BFF) per
        // spec §5.2 / D3 / D8 / D12; it consumes NO AI-internal types (ADR-013
        // forcing-function rule — no IActionResolver, IActionRunner, IOpenAiClient,
        // IPlaybookService injection). H2a owns silent-fail trap T1 verification
        // per POML acceptance §4B — this is the sole reason H2a exists as a handler
        // wrapping the deploy (deploy alone leaves T1 as a runtime null-KV-ref
        // timebomb; handler adds ARM read post-condition).
        //
        // ADR Tension citations for PR description (per CLAUDE.md §6.5):
        //   - ADR-027: no longer an exception (amended 2026-09-28 — one subscription per customer
        //     in both models). Both models deploy customer.bicep into the customer's own subscription (Model 1 since
        //     task 228; task 225a retired stacks/model1-shared.bicep). See project spec.md § ADR Tensions.
        //   - ADR-028 UAMI outbound: ArmDeploymentRunner / ArmKeyVaultRefProbe /
        //     ArmWhatIfDriftDetector all use DefaultAzureCredential pinned to the L2
        //     UAMI (via the shared TokenCredential singleton) — no account keys, no
        //     operator `az login` chain (task 123 REMOVES the last three `az` CLI
        //     shell-outs from H2a's collaborator set).
        //   - §4C rollback: partial Bicep deploys are QuarantineRequired (orphaned
        //     resources per design.md §4C example); §4C classification is inline in
        //     H2aBicepInfraDeployHandler file header + the FailAsync helper.
        // Task 249: the L2 control plane's own identity — ONE validated Worker option shared by H2a (sent as
        // customer.bicep's controlPlaneUamiPrincipalId, Model 1 stamps) and H4 (Key Vault Secrets Officer on each
        // customer vault). An L2-owned value (run-context contract): validated when the host starts.
        // T255 (INCOMING-141): the tenants that are never a customer's workforce tenant (Spaarke's own + the CIAM tenant[s]).
        // H4b re-applies CustomerWorkforceTenantsRule before writing WorkforceIdentity__CustomerTenantIds__N, and H13's T7
        // reads the expected list through it. Dual-hosted with the Api (POST /api/runs applies the same rule). ValidateOnStart.
        services.AddReservedTenants(configuration);
        services.AddOptions<ControlPlaneIdentityOptions>()
            .Bind(configuration.GetSection(ControlPlaneIdentityOptions.SectionName))
            .Validate(o =>
            {
                o.Validate();
                return true;
            }, "ControlPlaneIdentityOptions failed validation — see inner exception (Validate throws).")
            .ValidateOnStart();
        // Task 249: H2a's options are validated when the host starts too — a missing artifacts URI or manifest
        // name must not wait for the first customer's H2a (NFR-05; ADR-010 ValidateOnStart).
        services.AddOptions<BicepInfraDeployOptions>()
            .Bind(configuration.GetSection(nameof(BicepInfraDeployOptions)))
            .Validate(o =>
            {
                o.Validate();
                return true;
            }, "BicepInfraDeployOptions failed validation — see inner exception (Validate throws).")
            .ValidateOnStart();
        services.AddSingleton<IBicepDeployRunner>(sp =>
        {
            var credential = sp.GetRequiredService<TokenCredential>();
            var armClient = new Azure.ResourceManager.ArmClient(credential);
            var options = sp.GetRequiredService<IOptions<BicepInfraDeployOptions>>();
            var artifactsContainer = new Azure.Storage.Blobs.BlobContainerClient(
                new Uri(options.Value.ProvisioningArtifactsContainerUri), credential);
            var identity = sp.GetRequiredService<IOptions<ControlPlaneIdentityOptions>>();
            var logger = sp.GetRequiredService<ILogger<ArmDeploymentRunner>>();
            return new ArmDeploymentRunner(armClient, artifactsContainer, options, identity, logger);
        });
        services.AddSingleton<IArmKeyVaultRefProbe>(sp =>
        {
            var credential = sp.GetRequiredService<TokenCredential>();
            var armClient = new Azure.ResourceManager.ArmClient(credential);
            var logger = sp.GetRequiredService<ILogger<ArmKeyVaultRefProbe>>();
            return new ArmKeyVaultRefProbe(armClient, logger);
        });
        services.AddSingleton<IUpgradeDriftDetector>(sp =>
        {
            var credential = sp.GetRequiredService<TokenCredential>();
            var armClient = new Azure.ResourceManager.ArmClient(credential);
            var identity = sp.GetRequiredService<IOptions<ControlPlaneIdentityOptions>>();
            var logger = sp.GetRequiredService<ILogger<ArmWhatIfDriftDetector>>();
            return new ArmWhatIfDriftDetector(armClient, identity, logger);
        });
        // Task 245b: inspects the resolved ARM template JSON (the bytes H2a deploys), not .bicep source
        // on disk — the L2 publish never shipped infrastructure/bicep, so the file inspector failed every run.
        services.AddSingleton<ArmTemplateInspector>();
        // HANDLER-05 (Wave 2 pre-dispatch remediation 2026-08-27): resource-name
        // availability probe wired into H2a's precondition chain (after inspector,
        // before runner). Reuses the shared platform ArmClient singleton — no
        // second credential chain.
        services.AddSingleton<IResourceNameAvailabilityProbe>(sp =>
        {
            var credential = sp.GetRequiredService<TokenCredential>();
            var armClient = new Azure.ResourceManager.ArmClient(credential);
            var logger = sp.GetRequiredService<ILogger<ArmResourceNameAvailabilityProbe>>();
            return new ArmResourceNameAvailabilityProbe(armClient, logger);
        });
        services.AddScoped<H2aBicepInfraDeployHandler>();

        // Task 045: H2b AI Search index-provisioning handler + collaborator seams
        // (ICanonicalIndexCatalog is the retired-lineage guard; IAiSearchIndexProvisioner
        // = SearchIndexClientProvisioner (task 124, Wave G-2 — Azure.Search.Documents.
        // Indexes.SearchIndexClient under UAMI RBAC); IAiSearchIndexVerifier calls the
        // AI Search REST API for presence + invariants. Task 225b (D-12): one path for
        // both tenancy models on the stamp's own AI Search service — the Model 1
        // shared-platform branch, its Cosmos tenant-filter template store and
        // provisioner are deleted. All registrations UNCONDITIONAL per ADR-032. The
        // verifier is registered via AddHttpClient (typed) so DefaultAzureCredential's
        // token cache is shared across handler invocations (ADR-028 UAMI-outbound MUST
        // rule); SearchIndexClientProvisioner reuses the SAME shared TokenCredential
        // singleton (registered by AddCosmosModule above) via constructor injection
        // — zero admin-key handling anywhere in H2b's collaborator graph.
        //
        // Placement Justification (CLAUDE.md §10): H2b lives in L2 (not BFF) per
        // spec §5.2 / D3 / D8 / D12; it consumes NO AI-internal types (ADR-013
        // forcing-function rule — no IActionResolver, IActionRunner, IOpenAiClient,
        // IPlaybookService injection). The §4D I2 (FR-29) `tenantId eq` filter is
        // enforced at query time by BFF services + the Wave-C6 ArchTest; H13's I2
        // acceptance probe checks it with a live sample query.
        //
        // ADR Tension citations for PR description (per CLAUDE.md §6.5):
        //   - ADR-039 (compliance path C — pivot): retired `spaarke-playbook-embeddings`
        //     is rejected structurally by ICanonicalIndexCatalog.RetiredIndexNames +
        //     H2b's pre-check guard. Full retired lineage per task 002 audit § 2.
        //   - ADR-028 UAMI outbound: REST verifier + SearchIndexClientProvisioner use
        //     the shared UAMI-pinned TokenCredential — zero admin-key, zero operator
        //     `az` chain anywhere in H2b's collaborator graph (task 124, Wave G-2).
        //   - §4C rollback: retired-index / provisioner-failure / invariant-violation
        //     are QuarantineRequired; parameter-missing / endpoint-missing are
        //     Resumable. Full mapping inline in H2bAiSearchIndexHandler file header.
        services.Configure<AiSearchIndexOptions>(
            configuration.GetSection(nameof(AiSearchIndexOptions)));
        services.AddSingleton<ICanonicalIndexCatalog, CanonicalIndexCatalog>();
        services.AddSingleton<IAiSearchIndexProvisioner, SearchIndexClientProvisioner>();
        services.AddHttpClient<IAiSearchIndexVerifier, RestApiAiSearchIndexVerifier>();
        services.AddScoped<H2bAiSearchIndexHandler>();

        // Task 046 / task 130: H3 Entra app-registration handler + two collaborator
        // seams. Task 130 (Wave G-3, xhigh, Option D hybrid) REPLACED the shell-out
        // scaffold (RegisterEntraAppRegScriptProvisioner + NullAdminConsentVerifier —
        // the script provisioner since deleted; NullAdminConsentVerifier kept unregistered) with
        // pure Microsoft.Graph 6.5.0 SDK ports: GraphAppRegistrationProvisioner
        // (Applications/ServicePrincipals/FederatedIdentityCredentials/AddPassword —
        // Model 2 ensure/create + FIC trusting the shared BFF UAMI per auth-v4 §3.1)
        // and GraphAdminConsentVerifier (a REAL oauth2PermissionGrants query —
        // closes DS-4 §3's "consent gate can advance on fiction" defect finding).
        // Task 130 also added the Model 1 vs Model 2 tenancy-model runtime branch
        // (I6-enforced, design.md §4D / spec.md FR-40 — no default/fallback) inside
        // H3EntraAppRegHandler itself. All registrations UNCONDITIONAL per ADR-032 —
        // no feature-gate branches.
        //
        // Both Graph collaborators construct a FRESH per-tenant DefaultAzureCredential
        // per call (parity with H10's GraphRestAppRoleGranter — §4D I5 explicit
        // per-tenant scope) rather than reusing the shared UAMI-pinned TokenCredential
        // singleton (that credential is only used for GraphAppRegistrationProvisioner's
        // KV writes, which target the customer's own vault under L2's own platform
        // UAMI's RBAC grant — see that file's header for the full Graph-vs-KV
        // credential split rationale + the 2 SDK gotchas ground-truthed via reflection
        // before authoring).
        //
        // Placement Justification (CLAUDE.md §10): H3 lives in L2 (not BFF) per
        // spec §5.2 / D3 / D8 / D12; consumes NO AI-internal types (ADR-013). H3
        // uses IProvisioningRunRepository (task 037) + two dedicated seams; no BFF-
        // facade dependencies. H3 writes BFF-API-ClientId / BFF-API-Audience straight
        // into the customer vault and records bffAppRegId in InterStepState (H4b, H6,
        // H7, H8, H10, H13, H14 read it); H4 runs BEFORE H3 and skips those two
        // `written-by-h3` manifest entries (task 245a). H3 does NOT enqueue anything
        // directly — the reconciler owns fan-out.
        //
        // ADR Tension citations for PR description (per CLAUDE.md §6.5):
        //   - ADR-028 UAMI-outbound + KV-secret-ref: client secret stored in KV as
        //     BFF-API-ClientSecret and referenced downstream as
        //     @Microsoft.KeyVault(SecretUri=...) — cleartext NEVER traverses Cosmos
        //     parameters/interStepState (handler leak-guard enforces); KV writes are
        //     DEFERRED (PendingKvSecretWrite, in-memory only) until admin-consent is
        //     verified, per DS-4 §3's binding recipe ordering.
        //   - spec.md MUST rule (Dataverse S2S drop per r3 task 060): NO S2sAppRegId
        //     field on EntraAppRegOutputs (compile-time guard); NO code path to
        //     invoke a script that would create one.
        //   - §4C rollback: provisioner failures + missing precondition are Resumable;
        //     cleartext-secret-leak + S2S-forbidden + deferred-KV-commit-failure are
        //     QuarantineRequired.
        //   - Admin-consent WaitingOnGate is NOT a failure per design.md §4.1 H3 row —
        //     envelope is processed correctly; the gate is external.
        //   - CLAUDE.md §11 Path C (documented in H3EntraAppRegHandler.cs "SCOPE
        //     DEVIATION" notes): H3 does NOT grant the GraphAppRoles.cs app-only
        //     roles (H10 already owns that, correctly targeting the UAMI SP) and does
        //     NOT perform its own Dataverse-app-user assignment (H10 already performs
        //     this for BOTH the BFF app-reg and the UAMI, using H3's own
        //     InterStepState.BffAppRegId output).
        services.Configure<EntraAppRegOptions>(
            configuration.GetSection(nameof(EntraAppRegOptions)));
        services.AddSingleton<IEntraAppRegProvisioner>(sp =>
        {
            var credential = sp.GetRequiredService<TokenCredential>();
            var options = sp.GetRequiredService<IOptions<EntraAppRegOptions>>();
            var identity = sp.GetRequiredService<IOptions<ControlPlaneIdentityOptions>>();
            var logger = sp.GetRequiredService<ILogger<GraphAppRegistrationProvisioner>>();
            return new GraphAppRegistrationProvisioner(credential, options, identity, logger);
        });
        services.AddSingleton<IAdminConsentVerifier, GraphAdminConsentVerifier>();
        services.AddScoped<H3EntraAppRegHandler>();

        // H5 (T228): adopts the Dataverse environment the operator created — no creation seam. The WhoAmI probe uses a NAMED
        // HttpClient (task 103: its ctor takes IHttpClientFactory, which a typed AddHttpClient<I, T>() registration cannot satisfy).
        services.Configure<DataverseEnvAdoptionOptions>(
            configuration.GetSection(nameof(DataverseEnvAdoptionOptions)));
        services.AddHttpClient(DataverseWebApiHealthProbe.HttpClientName);
        services.AddScoped<IDataverseHealthProbe, DataverseWebApiHealthProbe>();
        services.AddScoped<H5DataverseEnvAdoptionHandler>();

        // Task 047 / task 125: H4 KV secrets-population handler + FOUR collaborator
        // seams. Task 125 (Wave G-2, Option D hybrid) replaced the three shell-out
        // collaborators (AzCliKvSecretsWriter / AzCliAppServiceIdentityPatcher /
        // AzCliSlotIdentityRoleGranter — all RETIRED, kept on disk unregistered per
        // the retirement banners in their file headers) with pure Azure SDK ports:
        // SecretClientKvWriter (Azure.Security.KeyVault.Secrets.SecretClient —
        // SetSecretAsync/GetSecretAsync/StartDeleteSecretAsync; the "az account show"
        // prerequisite probe becomes ArmClient.GetDefaultSubscriptionAsync()),
        // ArmAppServiceIdentityPatcher (Azure.ResourceManager.AppService —
        // WebSiteResource/WebSiteSlotResource.UpdateAsync(SitePatchInfo) on BOTH
        // slots — T1 trap owner), and ArmSlotIdentityRoleGranter
        // (Azure.ResourceManager.Authorization — RoleAssignmentCollection
        // .CreateOrUpdateAsync against slot System-Assigned MIs — T5 interim trap
        // owner). IKvSecretManifest reads task 084's real canonical secret-catalog
        // manifest (task 126 C2.2 DI-swap — see the registration comment below;
        // UNCHANGED by task 125 — manifest reading was always a separate seam from
        // KV writing). H4 also REUSES
        // IArmKeyVaultRefProbe from H2a (task 044/123) for T1 post-condition verify —
        // single source of truth for the T1 trap. All registrations UNCONDITIONAL
        // per ADR-032 — no feature-gate branches. The T5 granter's
        // NoSlotSystemAssignedIdentity outcome is a domain SUCCESS (post-Phase-C
        // UAMI-only steady state), NOT a null-object kill-switch.
        //
        // ArmClient instances are constructed via factory lambdas that reuse the
        // shared UAMI-pinned TokenCredential singleton already registered by
        // AddCosmosModule (ADR-028 MI-outbound) — NO shared ArmClient DI singleton
        // registration, parity with task 121/123's registration-comment precedent.
        // SecretClientKvWriter additionally takes the raw TokenCredential (SecretClient
        // is constructed per-vault-per-call).
        //
        // spec.md MUST rule (BINDING pre-check per r3 handoff): H4
        // BindingNeverDeleteSecrets = { Dataverse-ClientSecret, BFF-API-ClientSecret };
        // handler refuses any manifest with a Delete op on those two names + fails
        // QuarantineRequired BEFORE any external write. Full ADR-tension citations
        // preserved in H4KvSecretsPopulationHandler.cs file header.
        //
        // FR-39 pluggability (auth-v4 MI-FIC coordination, spec.md FR-39): none of
        // the three new collaborators special-case `BFF-API-ClientSecret` by name —
        // every manifest entry (including that one) flows through the SAME generic
        // Upsert/Delete/rotation-safe path, so the writer stays agnostic to whichever
        // credential-creation path (secret vs FIC) produced the value it is asked to
        // persist. Task 126 (H4 real-values correctness gate) owns the
        // value-provenance branching (IKvSecretValueResolver, registered below), not
        // this registration.
        //
        // Task 126 (Wave G-2 Batch G-2C) C2.2 manifest DI-swap: the interim 7-entry
        // placeholder reader is replaced by FileKvSecretManifest (task 084's real
        // 26-entry canonical manifest, embedded from scripts/canonical-secret-catalog/
        // manifest.yaml). H4 handler + tests are UNCHANGED by this swap (parity with
        // H1's Null-probe -> real-ARM-probe transition) — only the DI registration
        // target changed.
        // The principal H4 grants Key Vault Secrets Officer on each customer vault (task 245b) is
        // ControlPlaneIdentityOptions (registered above with H2a's options; task 249). Nothing left here needs
        // startup validation. (The platform-vault option — the source of the Spaarke-shared vendor keys — was
        // removed with those keys by task 225b, owner D18 2026-10-02.)
        services.AddOptions<KvSecretsPopulationOptions>()
            .Bind(configuration.GetSection(nameof(KvSecretsPopulationOptions)));
        services.AddSingleton<IKvSecretManifest, FileKvSecretManifest>();
        services.AddSingleton<IKvSecretValueResolver>(sp =>
        {
            var credential = sp.GetRequiredService<TokenCredential>();
            return new KvSecretValueResolver(credential);
        });
        services.AddSingleton<IKvSecretsWriter>(sp =>
        {
            var credential = sp.GetRequiredService<TokenCredential>();
            var armClient = new Azure.ResourceManager.ArmClient(credential);
            var resolver = sp.GetRequiredService<IKvSecretValueResolver>();
            var options = sp.GetRequiredService<IOptions<KvSecretsPopulationOptions>>();
            var logger = sp.GetRequiredService<ILogger<SecretClientKvWriter>>();
            return new SecretClientKvWriter(credential, armClient, resolver, options, logger);
        });
        services.AddSingleton<IAppServiceIdentityPatcher>(sp =>
        {
            var credential = sp.GetRequiredService<TokenCredential>();
            var armClient = new Azure.ResourceManager.ArmClient(credential);
            var options = sp.GetRequiredService<IOptions<KvSecretsPopulationOptions>>();
            var logger = sp.GetRequiredService<ILogger<ArmAppServiceIdentityPatcher>>();
            return new ArmAppServiceIdentityPatcher(armClient, options, logger);
        });
        services.AddSingleton<ISlotIdentityRoleGranter>(sp =>
        {
            var credential = sp.GetRequiredService<TokenCredential>();
            var armClient = new Azure.ResourceManager.ArmClient(credential);
            var logger = sp.GetRequiredService<ILogger<ArmSlotIdentityRoleGranter>>();
            return new ArmSlotIdentityRoleGranter(armClient, logger);
        });

        // Row A38a (task 205a, 2026-08-25): positive secret-free migration marker
        // applier — KV resource tag (spaarke-secret-free-identity=true, via ArmClient
        // GenericResource — no new package) + sprk_dataverseenvironment.
        // sprk_credentialmode (via the task-112 registry client's A38a
        // UpdateCredentialModeAsync extension). Consumed by H4 (per-customer
        // vault; dispatch fan-out = once per vault). Driven by
        // KvSecretsPopulationOptions.RequireSecretFreeIdentity
        // (default true since task 225b / G21). ADR-032: registered
        // UNCONDITIONALLY — no feature-gate branch; the option gates behavior inside
        // the handlers, not the DI graph.
        services.AddSingleton<ISecretFreeMarkerApplier>(sp =>
        {
            var credential = sp.GetRequiredService<TokenCredential>();
            var armClient = new Azure.ResourceManager.ArmClient(credential);
            var registryClient = sp.GetRequiredService<Sprk.Provisioning.ControlPlane.Registry.IDataverseEnvironmentRegistryClient>();
            var logger = sp.GetRequiredService<ILogger<ArmSecretFreeMarkerApplier>>();
            return new ArmSecretFreeMarkerApplier(armClient, registryClient, logger);
        });
        // HANDLER-09 (Wave 2 pre-dispatch remediation 2026-08-27; live impl Wave 2.5
        // 2026-08-27): operator KV RBAC bootstrapper — singleton consumed by H4
        // (H4-shared, its second consumer, retired T226). Real Azure.ResourceManager.Authorization
        // RoleAssignmentCollection PUT (replaced the Wave-2 log-and-return-Success
        // scaffold). ArmClient factory-lambda-constructed with the shared UAMI-pinned
        // TokenCredential (parity with sibling H4 collaborators above).
        services.AddSingleton<IOperatorKvRbacBootstrapper>(sp =>
        {
            var credential = sp.GetRequiredService<TokenCredential>();
            var armClient = new Azure.ResourceManager.ArmClient(credential);
            var logger = sp.GetRequiredService<ILogger<ArmOperatorKvRbacBootstrapper>>();
            return new ArmOperatorKvRbacBootstrapper(armClient, logger);
        });
        services.AddScoped<H4KvSecretsPopulationHandler>();

        // Task 201: H4b BulkAppSettings handler + four collaborator seams
        // (IPerEnvSettingsManifest — reads the same embedded manifest.yaml as
        // IKvSecretManifest: the per_env_settings list + each secret's app_settings;
        // IAppServiceSettingsWriter — task 253 (G38): ArmAppServiceSettingsWriter
        // merges the settings into the production site + staging slot through the
        // ARM SDK, replacing the pwsh run of the generated Configure script (this
        // host has no pwsh and no scripts/ folder); IHealthzProbe — 8-min backoff
        // HTTP /healthz poll; IContainerLogFetcher — Kudu SCM docker-log fetch +
        // regex parse of the failing IOptions module name on healthz timeout).
        //
        // All registrations UNCONDITIONAL per ADR-032 — no feature-gate branches.
        // HttpClient injections use AddHttpClient (typed) so DefaultAzureCredential's
        // token cache is shared across handler invocations (ADR-028 UAMI-outbound MUST
        // rule for KuduContainerLogFetcher). KuduContainerLogFetcher additionally
        // injects the shared UAMI-pinned TokenCredential singleton (registered by
        // AddCosmosModule) via constructor.
        //
        // Placement Justification (CLAUDE.md §10): H4b lives in L2 (not BFF) per
        // spec §5.2 / D3 / D8 / D12; consumes NO AI-internal types (ADR-013). H4b
        // uses IProvisioningRunRepository (task 037) + the three dedicated seams;
        // no BFF-facade dependencies. Runs AFTER H4 (task 047) — KV must be
        // seeded so the KV-ref settings resolve when H4b writes them — and BEFORE
        // H9 (BFF deploy).
        //
        // ADR Tension citations for PR description (per CLAUDE.md §6.5):
        //   - ADR-028 UAMI outbound: KuduContainerLogFetcher and
        //     ArmAppServiceSettingsWriter use the shared UAMI-pinned TokenCredential
        //     (Kudu SCM bearer token; ArmClient); no `az` / pwsh shell-out. Per-env
        //     values are never Log*'d (setting names only) nor persisted to Cosmos.
        //   - §4C rollback: per-env-input-missing / write-failed / concurrent-conflict
        //     are Resumable; /healthz timeout with parsed fail-fast module is
        //     QuarantineRequired (half-configured App Service — new dispatch compounds).
        services.Configure<BulkAppSettingsOptions>(
            configuration.GetSection(nameof(BulkAppSettingsOptions)));
        services.AddSingleton<IPerEnvSettingsManifest, FilePerEnvSettingsManifest>();
        services.AddSingleton(sp =>
        {
            var credential = sp.GetRequiredService<TokenCredential>();
            var armClient = new Azure.ResourceManager.ArmClient(credential);
            var logger = sp.GetRequiredService<ILogger<ArmAppServiceSettingsWriter>>();
            return new ArmAppServiceSettingsWriter(armClient, logger);
        });
        services.AddSingleton<IAppServiceSettingsWriter>(sp => sp.GetRequiredService<ArmAppServiceSettingsWriter>());
        // P2-C: the read side of the same instance — H11b reads back the external-access switches it merges (no second writer).
        services.AddSingleton<IAppServiceSettingsReader>(sp => sp.GetRequiredService<ArmAppServiceSettingsWriter>());
        services.AddHttpClient<IHealthzProbe, HttpHealthzProbe>();
        services.AddHttpClient<IContainerLogFetcher, KuduContainerLogFetcher>();
        services.AddScoped<H4bBulkAppSettingsHandler>();

        // Task 070 / 150: H12a AI seed chain handler + two collaborator seams
        // (ISeedManifestReader = EmbeddedSeedManifestReader: the embedded manifest
        // + SHA-256 hash + defense-in-depth retired-artifact scan — task 253 (G38):
        // never a disk read, this publish has no scripts/ folder; also read by H12b;
        // ISeedManifestRunner = task 150's
        // DataverseWebApiSeedWriter — YamlDotNet manifest parse + direct Dataverse
        // Web API writes, replacing the pwsh shell-out to task-069's
        // scripts/seed-data/Invoke-SeedManifest.ps1 -Live + its powershell-yaml
        // dependency, DS-1b matrix-correction). All registrations UNCONDITIONAL per
        // ADR-032 — no feature-gate branches. Typed-HttpClient registration for the
        // writer — parity with H12c's AddHttpClient<IModelDeploymentReferenceWriter,
        // DataverseWebApiModelDeploymentReferenceWriter>() (RuntimeReferencesModule.cs).
        //
        // Placement Justification (CLAUDE.md §10): H12a lives in L2 (not BFF) per
        // spec §5.2 / D3 / D8 / D12; consumes NO AI-internal types (ADR-013 forcing-
        // function rule — no IActionResolver, IActionRunner, IOpenAiClient,
        // IPlaybookService injection). H12a is the terminal AI-domain seeder per
        // spec.md FR-15 — it wraps the seed manifest with Cosmos state management +
        // idempotency (h12a-{customerId}-{SHA256(manifest.yaml)}) + defense-in-depth
        // retired-artifact check.
        services.Configure<AiSeedChainOptions>(
            configuration.GetSection(nameof(AiSeedChainOptions)));
        services.AddSingleton<ISeedManifestReader, EmbeddedSeedManifestReader>();
        // T186 audit: one bounded retry of Dataverse/Graph 429s (any method) and 408/502/503/504 + transport
        // failures (GET/HEAD only) for every Worker client that calls Dataverse or Graph REST — see the handler.
        services.AddTransient<TransientHttpRetryHandler>();
        services.AddHttpClient<ISeedManifestRunner, DataverseWebApiSeedWriter>()
            .AddHttpMessageHandler<TransientHttpRetryHandler>();
        // L56 / W2: the AI content set (fixed primary keys, create-if-missing), run by H12a before the manifest writer.
        services.AddHttpClient<IAiContentSeeder, DataverseWebApiAiContentSeeder>()
            .AddHttpMessageHandler<TransientHttpRetryHandler>();
        // eBilling (#1915): the Content Understanding defaults + invoice analyzers on an eBilling stamp, as the L2 identity (the
        // shared UAMI-pinned TokenCredential, which holds Content Understanding Contributor on the account). Retries its own
        // 429/503 like Deploy-Analyzers.ps1, so no TransientHttpRetryHandler.
        services.AddHttpClient<IContentUnderstandingAnalyzerDeployer, RestApiContentUnderstandingAnalyzerDeployer>();
        services.AddScoped<H12aAiSeedChainHandler>();

        // Task 071: H12b app-config seed handler + four IAppConfigSeeder registrations.
        // Single AddH12bAppConfigSeedHandler() extension method replaces 6 raw
        // registrations (ADR-010 god-class-ratchet). DAG-parallel with H12a; no
        // cross-dependency; both handlers can fire post-H7.
        services.AddH12bAppConfigSeedHandler(configuration);

        // Task 049 / task 141 / T218b: H6 solution-import handler + 2 collaborator seams.
        // ISolutionImporter = DataverseWebApiSolutionImporter imports the ONE Spaarke
        // package, SpaarkeMaster (managed by default, unmanaged on explicit
        // instruction — ADR-027 §3 amended 2026-10-07), through the Dataverse Web API
        // (ImportSolutionAsync / StageAndUpgradeAsync + asyncoperations polling), resolving the ZIP
        // from the versioned blob-artifact manifest in the `provisioning-artifacts`
        // container (never a local path); it refuses a package-type switch and a
        // downgrade. ISolutionVerifier = DataverseWebApiSolutionVerifier (one GET of
        // the SpaarkeMaster row: present + ismanaged as requested + the imported version;
        // an unreadable environment is Unavailable → Resumable).
        //
        // BlobContainerClient pattern: the artifacts container is constructed via a
        // factory lambda reusing the shared UAMI-pinned TokenCredential singleton
        // (ADR-028 MI-outbound) — parity with H9's ArtifactManifestVerifier /
        // BlobArtifactDownloader registration. This credential is DISTINCT from the
        // credential the importer/verifier select (FR-39 chain) to authenticate INTO
        // the customer's Dataverse env — two intentionally separate trust boundaries.
        // The manifest + zips are published by publish-dataverse-solutions-manifest.yml (T218d).
        services.Configure<SolutionImportOptions>(
            configuration.GetSection(nameof(SolutionImportOptions)));
        services.PostConfigure<SolutionImportOptions>(o => o.Validate());
        // T218b review: the per-request timeout is the option, not HttpClient's silent 100 s default.
        services.AddHttpClient(DataverseWebApiSolutionImporter.HttpClientName)
            .ConfigureHttpClient((sp, client) =>
                client.Timeout = sp.GetRequiredService<IOptions<SolutionImportOptions>>().Value.DataverseWebApiRequestTimeout)
            .AddHttpMessageHandler<TransientHttpRetryHandler>();
        // A44.5 (task 205i): FR-39 ordered credential factory for the L2 Worker's
        // OWN Dataverse auth as the customer's BFF app-reg (D-13) — consumed by H7's writer +
        // H6's importer/verifier. Mirrors master's DataverseServiceClientImpl
        // ordered-credential migration (auth-v4 task 022, brought in via A35):
        // MI-FIC first on secret-free envs (EnvVarValues__Credentials__Order__0 /
        // SolutionImportOptions__Credentials__Order__0 = ManagedIdentityFederated),
        // ClientSecret only for prong-3 unmigrated envs. Singleton — stateless over
        // IConfiguration; performs no I/O at selection time.
        services.AddSingleton<WorkerDataverseCredentialFactory>();
        services.AddSingleton<ISolutionImporter>(sp =>
        {
            var credential = sp.GetRequiredService<TokenCredential>();
            var options = sp.GetRequiredService<IOptions<SolutionImportOptions>>();
            var artifactsContainer = new Azure.Storage.Blobs.BlobContainerClient(
                new Uri(options.Value.ProvisioningArtifactsContainerUri), credential);
            var httpClient = sp.GetRequiredService<IHttpClientFactory>().CreateClient(DataverseWebApiSolutionImporter.HttpClientName);
            var workerCredentialFactory = sp.GetRequiredService<WorkerDataverseCredentialFactory>();
            var logger = sp.GetRequiredService<ILogger<DataverseWebApiSolutionImporter>>();
            return new DataverseWebApiSolutionImporter(httpClient, artifactsContainer, options, workerCredentialFactory, logger);
        });
        // DataverseWebApiSolutionVerifier's public ctor only needs HttpClient +
        // IOptions<SolutionImportOptions> + ILogger — all DI-resolvable — so the
        // plain typed-client registration applies directly, no manual factory lambda / named client required.
        services.AddHttpClient<ISolutionVerifier, DataverseWebApiSolutionVerifier>()
            .ConfigureHttpClient((sp, client) =>
                client.Timeout = sp.GetRequiredService<IOptions<SolutionImportOptions>>().Value.DataverseWebApiRequestTimeout)
            .AddHttpMessageHandler<TransientHttpRetryHandler>();
        // HANDLER-08 (F14) org-settings applier + its canonical contract. Task 253
        // (G38): DataverseWebApiOrgSettingsContractApplier — one organization GET +
        // PATCH as H6's importer identity — replaced the `pac org update-settings`
        // shell-out (this host has no pac). The HANDLER-07 required-applications
        // installer (`pac application install`) is deleted: the CI-built SpaarkeMaster
        // depends on no application a fresh environment lacks.
        services.AddHttpClient<IOrgSettingsContractApplier, DataverseWebApiOrgSettingsContractApplier>()
            .ConfigureHttpClient((sp, client) =>
                client.Timeout = sp.GetRequiredService<IOptions<SolutionImportOptions>>().Value.DataverseWebApiRequestTimeout)
            .AddHttpMessageHandler<TransientHttpRetryHandler>();
        services.AddSingleton<IOrgSettingsContractManifest, StaticOrgSettingsContractManifest>();
        services.AddScoped<H6SolutionImportHandler>();

        // Task 050: H7 Dataverse env-var values handler + 1 collaborator seam
        // (IEnvVarValuesWriter issues direct Dataverse Web API REST calls — find
        // environmentvariabledefinition by schema name, then PATCH-if-exists /
        // POST-if-not on environmentvariablevalues — replicating
        // scripts/Provision-Customer.ps1 Step 8's sequence in C#). Registration is
        // UNCONDITIONAL per ADR-032 — no feature-gate branches. Auth is confidential-
        // client (BFF app-reg client-credentials via Azure.Identity.ClientSecretCredential),
        // the SAME identity + pattern H6 uses — the MI-Dataverse App User (H10) has
        // not yet been created at H7's point in the DAG (H10 runs AFTER H7 per
        // design.md §4.1 order "H5 → H6 → H7 → H10 → H11"; since T228 H10 runs right after H3 + H5, before H6 (DagAdvancer).
        //
        // NAMED HttpClient (task 103 fix, applied 2026-08-19 per g1-task-103 report):
        // DataverseWebApiEnvVarValuesWriter takes IHttpClientFactory (not HttpClient)
        // and resolves its own named client via DataverseWebApiEnvVarValuesWriter.HttpClientName
        // — parity with DataverseWebApiHealthProbe's (H5) identical fix immediately
        // above. The previous AddHttpClient<IEnvVarValuesWriter, DataverseWebApiEnvVarValuesWriter>()
        // typed-client registration failed DI resolution at runtime (Microsoft.Extensions.Http
        // requires an HttpClient ctor param for typed clients), so H7DataverseEnvVarValuesHandler
        // was NOT actually resolvable — surfaced by task 103's HandlerRegistrationCompletenessTests.
        //
        // Task 142 (Wave G-4): EnvVarValuesOptions.ClientSecret wired via
        // modules/controlplane-worker-app-service.bicep's EnvVarValues__ClientSecret
        // KV-reference app setting — emitted ONLY on the legacy prong-3 chain
        // (requireSecretFreeIdentity=false; the default is the secret-free chain
        // since task 252, where the slot is empty and Validate accepts it). On that
        // legacy chain it resolves the platform KV's BFF-API-ClientSecret (ISS-015:
        // not the secret of the per-customer app H7 signs in as). AddOptions +
        // Validate + ValidateOnStart fails fast at Worker boot (NFR-05 parity with
        // DataverseEnvironmentRegistryModule.AddDataverseEnvironmentRegistry, task 122)
        // if a deployed Worker is missing this setting — replaces the plain
        // Configure<T>() call so a config-gap fails loud at startup instead of only
        // surfacing on H7's first dispatch (the handler's own runtime
        // MissingClientSecret guard stays as defense-in-depth).
        //
        // A44.5 (task 205i, 2026-08-25 — closes the H7/task-142 half of A30's
        // sentinel contract): the KV-ref is NO LONGER unconditional — the Bicep
        // module omits it when requireSecretFreeIdentity=true and instead emits the
        // FR-39 chain settings (EnvVarValues__Credentials__Order__0=
        // ManagedIdentityFederated + __RequireSecretFreeIdentity=true, mirror of the
        // BFF's Graph__Credentials__* contract). EnvVarValuesOptions.Validate()
        // accepts an EMPTY ClientSecret under an MI-FIC-first chain (empty is the
        // SIGNAL on secret-free envs — auth-v4 §9.1; never a sentinel) and still
        // fail-fasts on (a) empty secret under the legacy/secret-first chain and
        // (b) any invalid provider-chain configuration.
        services.AddOptions<EnvVarValuesOptions>()
            .Bind(configuration.GetSection(EnvVarValuesOptions.SectionName))
            .Validate(o =>
            {
                o.Validate();
                return true;
            }, "EnvVarValues options failed validation — see inner exception (Validate throws).")
            .ValidateOnStart();
        services.AddHttpClient(DataverseWebApiEnvVarValuesWriter.HttpClientName)
            .AddHttpMessageHandler<TransientHttpRetryHandler>();
        services.AddScoped<IEnvVarValuesWriter, DataverseWebApiEnvVarValuesWriter>();
        services.AddScoped<H7DataverseEnvVarValuesHandler>();
        // T256: H7b Secure Record setup — signs in exactly as H7 (EnvVarValuesOptions + the FR-39 factory above).
        services.AddH7bSecureRecordSetupHandler();
        // #2429: H7c customer owner teams — H7b's Dataverse seam and identity (registered on the line above).
        services.AddH7cCustomerOwnerTeamsHandler();

        // Task 214 (H8-B rewrite, 2026-08-30): H8 SPE-container-CREATION handler
        // (H8-B semantics — container-TYPE creation retired to operator prereq per
        // topology doc §R5 verified 403 accessDenied 2026-08-30, see
        // runs/h8-live-test-2026-08-30.md + docs/guides/SPAARKE-SPE-TOPOLOGY-SETUP-RUNBOOK.md).
        // Two collaborator seams:
        //   - ISpeContainerProvisioner -> GraphContainerProvisioner: POST
        //     /storage/fileStorage/containers (CREATE) + POST /storage/fileStorage/
        //     containers/{id}/activate (ACTIVATE) under Microsoft.Graph 6.5.0, app-only
        //     as the container type's owning app; first it ensures the customer BFF
        //     identities' grants on the container-type registration (task 227b).
        //     Container CREATION is app-only-capable per topology doc §6 (unlike
        //     container-TYPE creation per §R5 which requires delegated).
        //   - ISpeContainerVerifier -> GraphAppOnlyContainerVerifier: single GET
        //     /storage/fileStorage/containers/{id} via app-only. Owns the 24h
        //     SPE-replication-lag classification (404 -> ReplicationPending ->
        //     handler sets RunStatus.WaitingOnGate, never Resumable/QuarantineRequired
        //     — DS-4 §2 / this project's CLAUDE.md MUST rules).
        // Task 248 (G28, owner D16): both collaborators — and H0's SpeOwnerCredentialProbe and H13's T6
        // probe — sign in as the owning app through SpeConfidentialClientGraphFactory: a client assertion
        // minted by the Worker UAMI (WorkerDataverseCredentialFactory.CreateManagedIdentityFederatedCredential)
        // for the owning app's federated identity credential. No certificate, no secret (ADR-028 A4).
        //
        // REMOVED FROM H8-A (pre-214-rewrite):
        //   - GraphContainerTypeProvisioner (container-TYPE creation retired)
        //   - SecretClientSpeContainerIdKvWriter + ISpeContainerIdKvWriter (per-customer
        //     SPE-ContainerTypeId KV write retired; containerTypeId now sourced from
        //     spaarke-constants.yaml, not per-customer KV)
        //   - SpeContainerAppOnlyVerifier (retired PS-script version deleted)
        //
        // spec.md MUST rule (T6, FR-33): H8-B does NOT participate in T6-trap
        // detection (per task 214.4 Option A). H13's T6SpeConfidentialClientTrapProbe
        // owns the T6 acceptance gate. SpeConfidentialClientGraphFactory.
        // IsDelegatedTokenTrapError is retained ONLY for H13's use.
        // Task 245b: SpeContainerOptions.ContainerTypeOwners — {ContainerTypeId, OwnerAppId} per SPE container
        // type (task 248), read by H0's SpeOwnerCredential probe, H8 and H13's T6 probe — is validated at startup.
        services.AddOptions<SpeContainerOptions>()
            .Bind(configuration.GetSection(nameof(SpeContainerOptions)))
            .Validate(o =>
            {
                o.Validate();
                return true;
            }, "SpeContainerOptions failed validation — see inner exception (Validate throws).")
            .ValidateOnStart();
        services.AddSingleton<SpeConfidentialClientGraphFactory>();

        // Task 251 (owner D24): the Exchange Online token the Worker sends to the H14a sidecar — signed in as
        // 'Spaarke Exchange Admin' through the same managed-identity federated credential mechanism (no
        // certificate, no secret; the sidecar holds no credential). Consumed by ExchangePolicySidecarClient.
        services.AddSingleton<ExchangeAdminTokenSource>();
        services.AddSingleton<ISpeContainerProvisioner, GraphContainerProvisioner>();
        services.AddSingleton<ISpeContainerVerifier, GraphAppOnlyContainerVerifier>();
        // unified-access-control-r2 task 165, owner round 35 item 1: H8 binds the container it creates to the customer environment's
        // root business unit — read through this typed-HttpClient seam (same idiom as H10's Dataverse collaborators).
        services.AddHttpClient<IDataverseRootBusinessUnitReader, DataverseWebApiRootBusinessUnitReader>()
            .AddHttpMessageHandler<TransientHttpRetryHandler>();
        services.AddScoped<H8SpeContainerHandler>();

        // Task 053 (Batch 3E): H10 Dataverse App User + Graph app-role parity handler
        // (T2 + T3 silent-fail trap owner) + FIVE collaborator seams
        // (IGraphAppRolesRegistry = L2GraphAppRolesRegistry, a compiled mirror of
        // Sprk.Bff.Api.Infrastructure.Auth.GraphAppRoles — L2 cannot reference the BFF
        // assembly per ADR-010 / project MUST rule, so the catalog (the stamp set, 4 roles
        // since task 261) is duplicated as its own DI-registered source of truth; IDataverseAppUserCreator
        // = DataverseWebApiAppUserCreator issues real Dataverse Web API systemusers
        // upsert + role-association calls for BOTH the BFF app-reg and the UAMI;
        // IDataverseAppUserVerifier = DataverseWebApiAppUserVerifier is the INDEPENDENT
        // T2 post-registration re-query; IGraphAppRoleGranter = GraphRestAppRoleGranter
        // grants the roles onto the UAMI SP via raw Graph REST calls;
        // IGraphAppRoleParityVerifier = GraphRestAppRoleParityVerifier is the INDEPENDENT
        // T3 post-grant re-query).
        services.Configure<H10DataverseAppUserGraphParityOptions>(
            configuration.GetSection(nameof(H10DataverseAppUserGraphParityOptions)));
        services.AddSingleton<IGraphAppRolesRegistry, L2GraphAppRolesRegistry>();
        services.AddHttpClient<IDataverseAppUserCreator, DataverseWebApiAppUserCreator>()
            .AddHttpMessageHandler<TransientHttpRetryHandler>();
        services.AddHttpClient<IDataverseAppUserVerifier, DataverseWebApiAppUserVerifier>()
            .AddHttpMessageHandler<TransientHttpRetryHandler>();
        services.AddHttpClient<IGraphAppRoleGranter, GraphRestAppRoleGranter>()
            .AddHttpMessageHandler<TransientHttpRetryHandler>();
        services.AddHttpClient<IGraphAppRoleParityVerifier, GraphRestAppRoleParityVerifier>()
            .AddHttpMessageHandler<TransientHttpRetryHandler>();
        services.AddScoped<H10DataverseAppUserGraphParityHandler>();

        // Task 054 (Batch 3F): H11 user-provisioning handler (D6 identity-preset
        // branch) + THREE collaborator seams (IGraphUserProvisioner =
        // GraphRestUserProvisioner issues real Graph REST /users + assignLicense
        // calls — NativeAccount branch; IB2BInvitationClient =
        // GraphRestB2BInvitationClient issues real Graph REST /invitations calls —
        // B2BGuest branch; IB2BConsentVerifier = GraphRestB2BConsentVerifier is the
        // consent-verification gate — independent GET /users/{id}?$select=
        // externalUserState re-query per invited guest, parity with H3's
        // IAdminConsentVerifier gate shape).
        // T232: validated at start — a blank role name would otherwise be found only by the first Model 1 run, after H0–H10.
        services.AddOptions<H11UserProvisioningOptions>()
            .Bind(configuration.GetSection(nameof(H11UserProvisioningOptions)))
            .Validate(o => o.GuestSecurityRoleNames.TrueForAll(n => !string.IsNullOrWhiteSpace(n)),
                "H11UserProvisioningOptions:GuestSecurityRoleNames holds a blank role name.")
            .ValidateOnStart();
        services.AddHttpClient<IGraphUserProvisioner, GraphRestUserProvisioner>()
            .AddHttpMessageHandler<TransientHttpRetryHandler>();
        services.AddHttpClient<IB2BInvitationClient, GraphRestB2BInvitationClient>()
            .AddHttpMessageHandler<TransientHttpRetryHandler>();
        services.AddHttpClient<IB2BConsentVerifier, GraphRestB2BConsentVerifier>()
            .AddHttpMessageHandler<TransientHttpRetryHandler>();
        // Task 232 (D2, G10): the environment security group (Graph) and the guest's Dataverse user + role(s) (Web API).
        services.AddHttpClient<IEnvironmentSecurityGroupClient, GraphRestEnvironmentSecurityGroupClient>()
            .AddHttpMessageHandler<TransientHttpRetryHandler>();
        services.AddHttpClient<IDataverseGuestUserWriter, DataverseWebApiGuestUserWriter>()
            .AddHttpMessageHandler<TransientHttpRetryHandler>();
        services.AddScoped<H11UserProvisioningHandler>();
        // P2 B: H11b — the Model 1 guest external flag (after H11; same identity; H11's timeouts).
        services.AddH11bGuestExternalFlagHandler();
        // P3: H11c — the Billing Administrator role step (after H9, H7b, H11b; H7b's Dataverse identity, H11b's flagged-user list).
        services.AddH11cBillingAdminRoleHandler();

        // Task 072 (Batch 3F): H12c runtime references handler + ONE collaborator
        // seam (IModelDeploymentReferenceWriter = DataverseWebApiModelDeployment
        // ReferenceWriter issues real Dataverse Web API upserts against
        // sprk_aimodeldeployment — find-by-sprk_name, PATCH if found, POST if not).
        // H12c is the DAG-join point requiring BOTH H12a (task 070) + H12b (task
        // 071) complete before it dispatches (design.md §4.1 DAG: "H12c — needs both
        // H12a + H12b + H2a OpenAI"). Registered via a single AddH12cRuntimeReferences
        // Handler() extension method (RuntimeReferencesModule.cs) — parity with
        // H12b's AddH12bAppConfigSeedHandler() god-class-ratchet pattern.
        services.AddH12cRuntimeReferencesHandler(configuration);

        // Task 073 (Batch 3F): H14 post-deploy integration wiring handler (parent) +
        // its H14a sub-handler (Exchange RBAC for Applications — T4 silent-fail trap
        // owner; H14b/H14c removed under ISS-019) + the collaborator seams. Registered via a
        // single AddH14IntegrationWiringHandler() extension method
        // (IntegrationWiringModule.cs) — parity with H12b/H12c's god-class-ratchet
        // pattern.
        services.AddH14IntegrationWiringHandler(configuration);

        // Task 052 (Batch 4B) / task 132 (Wave G-3, Option D hybrid, DS-4 §5
        // re-scope): H9 BFF-deploy handler + SEVEN collaborator seams (the seventh,
        // ISlotStickyAppSettingWriter = ArmSlotStickyAppSettingWriter, is the
        // scheduled-jobs slot guard added for GitHub #987 — registered below). Task 132
        // replaced the two shell-out collaborators (DotnetR3GateVerifier /
        // DeployBffApiScriptRunner — both RETIRED; DotnetR3GateVerifier deleted by
        // task 253) AND the ARM-adjacent-but-CLI AzCliAppServiceSlotSwapper
        // (also RETIRED) with pure SDK/REST ports: IArtifactManifestVerifier =
        // ArtifactManifestVerifier (pure C# metadata check — downloads + parses
        // task 116's latest.json manifest via a shared BlobContainerClient; hard-
        // blocks on missing/red gates — the r3-era gates now run in CI, not here),
        // IBffArtifactDownloader = BlobArtifactDownloader (Azure.Storage.Blobs
        // BlobClient.DownloadToAsync — UAMI RBAC, no stored key), IKuduZipDeployer =
        // KuduZipDeployer (typed HttpClient POST to the Kudu SCM zip-deploy route —
        // no ARM SDK zip-deploy primitive exists; MI-acquired ARM-scope bearer
        // token), and IAppServiceSlotSwapper = ArmSlotSwapper
        // (Azure.ResourceManager.AppService WebSiteSlotResource.SwapSlotAsync — a
        // proper awaited LRO, replacing the CLI's fire-and-parse). IHealthProbe =
        // HttpHealthProbe (UNCHANGED — already real, reused unmodified per DS-4 §5
        // item 3) issues HttpClient GETs against BFF /healthz with retry parity to
        // Deploy-BffApi.ps1's Test-HealthCheck; IBffPublishSizeReporter =
        // FileBffPublishSizeReporter (UNCHANGED) measures the DOWNLOADED artifact
        // zip + computes NFR-01 delta vs the configured baseline.
        //
        // ArmClient + BlobContainerClient are constructed via factory lambdas that
        // reuse the shared UAMI-pinned TokenCredential singleton (ADR-028
        // MI-outbound) — parity with task 123's H2a ArmDeploymentRunner registration
        // comment above (self-contained against sibling handler ports).
        //
        // LIVE-CEREMONY DEPENDENCY: BffDeployOptions:ProvisioningArtifactsContainerUri
        // points at the SAME `provisioning-artifacts` storage account task 116/117
        // publish to, which does NOT YET EXIST (Wave G-1 live-ceremony backlog item
        // #4, project current-task.md). PostConfigure.Validate() fails fast at boot
        // if the app-setting is blank — this handler is fully buildable/unit-testable
        // today; a real end-to-end run additionally requires that live-ceremony item.
        services.Configure<BffDeployOptions>(
            configuration.GetSection(nameof(BffDeployOptions)));
        services.PostConfigure<BffDeployOptions>(o => o.Validate());
        services.AddSingleton<IArtifactManifestVerifier>(sp =>
        {
            var credential = sp.GetRequiredService<TokenCredential>();
            var options = sp.GetRequiredService<IOptions<BffDeployOptions>>();
            var artifactsContainer = new Azure.Storage.Blobs.BlobContainerClient(
                new Uri(options.Value.ProvisioningArtifactsContainerUri), credential);
            var logger = sp.GetRequiredService<ILogger<ArtifactManifestVerifier>>();
            return new ArtifactManifestVerifier(artifactsContainer, options, logger);
        });
        services.AddSingleton<IBffArtifactDownloader>(sp =>
        {
            var credential = sp.GetRequiredService<TokenCredential>();
            var options = sp.GetRequiredService<IOptions<BffDeployOptions>>();
            var artifactsContainer = new Azure.Storage.Blobs.BlobContainerClient(
                new Uri(options.Value.ProvisioningArtifactsContainerUri), credential);
            var logger = sp.GetRequiredService<ILogger<BlobArtifactDownloader>>();
            return new BlobArtifactDownloader(artifactsContainer, options, logger);
        });
        // T186 L45: HttpClient's default 100 s Timeout cut the zip-deploy off live; BffDeployOptions.KuduZipDeployTimeout
        // (the deployer's own linked token over POST + status poll) is the one ceiling.
        services.AddHttpClient<IKuduZipDeployer, KuduZipDeployer>(client => client.Timeout = Timeout.InfiniteTimeSpan);
        services.AddSingleton<IAppServiceSlotSwapper>(sp =>
        {
            var credential = sp.GetRequiredService<TokenCredential>();
            var armClient = new Azure.ResourceManager.ArmClient(credential);
            var options = sp.GetRequiredService<IOptions<BffDeployOptions>>();
            var logger = sp.GetRequiredService<ILogger<ArmSlotSwapper>>();
            return new ArmSlotSwapper(armClient, options, logger);
        });
        // GitHub #987 (ADR-036 A1 rule 2): the scheduled-jobs slot guard H9 sets on the
        // staging slot before its zip-deploy — same ArmClient-from-shared-TokenCredential
        // path as the swapper above (ADR-028 MI-outbound, no stored key).
        services.AddSingleton(sp =>
        {
            var credential = sp.GetRequiredService<TokenCredential>();
            var armClient = new Azure.ResourceManager.ArmClient(credential);
            var options = sp.GetRequiredService<IOptions<BffDeployOptions>>();
            var logger = sp.GetRequiredService<ILogger<ArmSlotStickyAppSettingWriter>>();
            return new ArmSlotStickyAppSettingWriter(armClient, options, logger);
        });
        services.AddSingleton<ISlotStickyAppSettingWriter>(sp => sp.GetRequiredService<ArmSlotStickyAppSettingWriter>());
        services.AddSingleton<ISlotStickyNameWriter>(sp => sp.GetRequiredService<ArmSlotStickyAppSettingWriter>());   // H9b (#4203)
        services.AddHttpClient<IHealthProbe, HttpHealthProbe>();
        services.AddSingleton<IBffPublishSizeReporter, FileBffPublishSizeReporter>();
        services.AddScoped<H9BffDeployHandler>();
        // #4203: H9b — the document-pointer settings (after H9; the L2 Worker's Dataverse identity, H4b's settings writer).
        services.AddH9bDocumentPointerSettingsHandler();

        // Task 055 (Batch 4E): H13 E2E acceptance-gate handler + FIVE collaborator seams,
        // ALL NOW REAL as of Wave G-7 (task 185, 2026-08-20) — see
        // E2EAcceptanceModule.AddH13E2EAcceptanceGateHandler for the authoritative
        // registration (this comment summarizes; that module is the source of truth):
        // IE2EValidationRunner = E2EValidationRunner — pure-C# port (task 181,
        // 2026-08-20) with live BFF /healthz + /ping + CORS effect probes + explicit
        // ChecksSkipped list for the Dataverse-auth-gated + Phase-B extended set
        // (Phase F rerun task 186 closes); IE2ETrapVerifier = CompositeTrapVerifier
        // dispatching per-TrapKind to the 7 registered real ITrapProbe implementations
        // (T1–T7, tasks 171/177/178/180/172/175/238); IE2EInvariantVerifier =
        // CompositeInvariantVerifier dispatching to the 4 registered real
        // IInvariantProbe implementations (I2–I5, tasks 173/174/204c/179);
        // ICostEnvelopeChecker = ArmCostEnvelopeChecker (task 183, Wave G-7 SDK port,
        // 2026-08-20) uses Azure.ResourceManager.CostManagement.UsageQueryAsync per
        // subscription + compares against §15 #14 envelopes;
        // IRegistrySetupStatusUpdater = DataverseRegistrySetupStatusUpdater (task 184)
        // performs the real Web API PATCH via IDataverseEnvironmentRegistryClient —
        // THE acceptance-target sprk_setupstatus = Ready transition (spec.md FR-18 /
        // SC #5). Task 230a deleted the naming-conformance checker and the runtime I1
        // probe (both read Spaarke repo files absent from this publish — naming runs
        // once in CI, I1 is the I1 ArchTest) and the unregistered Wave-C4
        // PlaceholderTrapVerifier / PlaceholderInvariantVerifier stubs. The retired
        // shell-out predecessors (ValidateDeployedEnvironmentScriptRunner,
        // NamingConformanceScriptRunner, AzCliCostEnvelopeChecker, and the Wave-C4
        // logged-no-op registry updater) were deleted in the Wave G-8 cleanup sweep
        // (2026-08-20) — none were registered anywhere and none had live test
        // dependencies. E2EAcceptanceCompositionRootTests.cs (task 186) asserts the
        // REAL types resolve from Worker DI, not the placeholders. H13 also REUSES
        // IDataverseEnvironmentRegistryClient (task 042) for the
        // idempotency-short-circuit registry Ready-check lookup.
        services.AddH13E2EAcceptanceGateHandler(configuration);

        return services;
    }
}
