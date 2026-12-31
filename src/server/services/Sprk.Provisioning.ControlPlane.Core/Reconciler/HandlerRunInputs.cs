// -----------------------------------------------------------------------------
// HandlerRunInputs.cs
//
// Task 245a (G25 — run-context contract). The declared inputs of every
// provisioning handler, and where each one comes from:
//
//   Intake  — an IntakeParameterCatalog key in run.Parameters.NonSecret
//             (written once, at POST /api/runs)
//   Output  — a typed InterStepState property, written by its [ProducedBy]
//             handler
//   Gap     — an input whose source is still being fixed by a named task.
//             None remain since task 245c; the (empty) set is pinned by
//             RunContextContractTests, so a new one can only be added
//             deliberately.
//
// NOT run inputs (task 245b): L2 configuration (validated options — e.g. the SPE
// owning-app credentials, the L2 principal H4 grants, the vendor-key vault) and
// artifact versions L2 computes from the artifacts it applies (ArtifactVersion).
//
// WHY: until task 245a about twenty required handler inputs had no producer at
// all — handlers read them from run parameters nothing wrote, and unit tests
// seeded them by hand (notes/run-context-dataflow-gap.md). RunContextContractTests
// now proves, for every handler: each required Output is produced by a handler
// that runs strictly before it (DagAdvancer.HandlerDependencies); each Intake
// key is an accepted intake key; and the handler's source reads nothing it has
// not declared here (a source scan of its Handlers/ folder).
//
// MAINTENANCE: adding a handler input = add it here, with its real source. If
// the contract test fails, fix the data flow — do not add a Gap to make it pass.
// -----------------------------------------------------------------------------

using Sprk.Provisioning.ControlPlane.Handlers;
using Sprk.Provisioning.ControlPlane.Handlers.Preflight;
using Sprk.Provisioning.ControlPlane.Models;

namespace Sprk.Provisioning.ControlPlane.Reconciler;

/// <summary>Where a handler input comes from.</summary>
public enum RunInputSource
{
    /// <summary>An accepted intake key (<see cref="IntakeParameterCatalog"/>) in <c>run.Parameters.NonSecret</c>.</summary>
    Intake = 1,

    /// <summary>A typed <see cref="InterStepState"/> property written by its <see cref="ProducedByAttribute"/> handler.</summary>
    Output = 2,

    /// <summary>An input whose correct source is still owed by a named follow-up task.</summary>
    Gap = 3,
}

/// <summary>One declared handler input.</summary>
/// <param name="Source">Where it comes from.</param>
/// <param name="Name">The intake key, or the <see cref="InterStepState"/> property name, or the gap's key.</param>
/// <param name="Required">True when the handler cannot do its job without it.</param>
/// <param name="OwningTask">For <see cref="RunInputSource.Gap"/>: the task that fixes the source.</param>
public sealed record RunInput(RunInputSource Source, string Name, bool Required, string? OwningTask = null)
{
    /// <summary>An intake key.</summary>
    public static RunInput Intake(string key, bool required = true) => new(RunInputSource.Intake, key, required);

    /// <summary>A typed InterStepState output of another handler.</summary>
    public static RunInput Output(string interStepStateProperty, bool required = true)
        => new(RunInputSource.Output, interStepStateProperty, required);

    /// <summary>A known gap (still read from intake today), owned by <paramref name="owningTask"/>.</summary>
    public static RunInput Gap(string key, string owningTask) => new(RunInputSource.Gap, key, true, owningTask);
}

/// <summary>The declared inputs of every provisioning handler (task 245a run-context contract).</summary>
public static class HandlerRunInputs
{
    // Intake keys used by many handlers.
    private static readonly RunInput Tenant = RunInput.Intake(IntakeParameterCatalog.TenantId);
    private static readonly RunInput Subscription = RunInput.Intake(IntakeParameterCatalog.SubscriptionId);

    /// <summary>Declared inputs by handler id (<see cref="HandlerIds"/>).</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<RunInput>> ByHandler { get; } =
        new Dictionary<string, IReadOnlyList<RunInput>>(StringComparer.Ordinal)
        {
            [HandlerIds.H0] =
            [
                Tenant, Subscription,
                // No "region": it was read only by the removed Compute vCPU probe (T186 L17); the OpenAI probes use openAiLocation.
                RunInput.Intake(CostEnvelopeIntake.TierParameterKey),                    // T229: required (CostEnvelopeIntake)
                RunInput.Intake(CostEnvelopeIntake.EstimatedMonthlyUsdParameterKey),
                RunInput.Intake("openaiPinFreshnessMinDays", required: false),
                RunInput.Intake("openAiLocation", required: false),   // T247: H0's OpenAI probes (else westus3)
                RunInput.Intake(IntakeParameterCatalog.EbillingEnabled, required: false),   // eBilling: H0 also checks Content Understanding quota
                // ISS-061: the TPM probe reads the stamp's own deployments in rg-spaarke-{id}-{env} (else "prod").
                RunInput.Intake(IntakeParameterCatalog.EnvironmentName, required: false),
                RunInput.Intake("provisionedOn", required: false),
                RunInput.Intake("currentBffVersion", required: false),
                RunInput.Intake("currentSolutionVersion", required: false),
                RunInput.Intake("targetBffVersion", required: false),
                RunInput.Intake("targetSolutionVersion", required: false),
                // Selects the SPE owning app the SpeOwnerCredential probe signs in as (task 245b / 248).
                RunInput.Intake(IntakeParameterCatalog.ContainerTypeId),
            ],
            [HandlerIds.H05] = [],
            [HandlerIds.H1] = [Tenant, Subscription],
            [HandlerIds.H2a] =
            [
                Tenant, Subscription,
                RunInput.Intake(IntakeParameterCatalog.EnvironmentName, required: false),
                RunInput.Intake("location", required: false),
                RunInput.Intake("openAiLocation", required: false),
                RunInput.Intake("provisionedOn", required: false),
                RunInput.Intake("signalrEnabled", required: false),
                RunInput.Intake(IntakeParameterCatalog.EbillingEnabled, required: false),   // eBilling: customer.bicep deployEbilling
                // eBilling: with provisionedOn, marks a run against an existing stamp (the ebillingEnabled-absent check).
                RunInput.Intake(IntakeParameterCatalog.UpgradeOfProvisionedOn, required: false),
            ],
            [HandlerIds.H2b] =
            [
                Tenant,
                RunInput.Intake(IntakeParameterCatalog.EnvironmentName, required: false),
                RunInput.Intake("requestedIndexes", required: false),
                RunInput.Output(nameof(InterStepState.AiSearchEndpoint)),
            ],
            [HandlerIds.H3] =
            [
                Tenant,
                RunInput.Intake(IntakeParameterCatalog.DataverseEnvUrl),   // T240a: the code pages' SPA redirect
                RunInput.Intake(IntakeParameterCatalog.EnvironmentName, required: false),   // T240a: the URL rule's domain
                RunInput.Output(nameof(InterStepState.KeyVaultName)),
                RunInput.Output(nameof(InterStepState.MiObjectId)),
                RunInput.Output(nameof(InterStepState.S2SAppRegId), required: false),   // refused if present
            ],
            [HandlerIds.H4] =
            [
                Tenant, Subscription,
                RunInput.Intake(IntakeParameterCatalog.CommunicationDefaultMailbox),   // T245c: KV Communication-DefaultMailbox
                RunInput.Intake("provisionedOn", required: false),
                RunInput.Intake("rotate", required: false),
                RunInput.Intake("ficOmitSecretNames", required: false),
                RunInput.Output(nameof(InterStepState.KeyVaultName)),
                RunInput.Output(nameof(InterStepState.ResourceGroupName)),
                RunInput.Output(nameof(InterStepState.AppServiceName)),
                RunInput.Output(nameof(InterStepState.MiResourceId)),
                RunInput.Output(nameof(InterStepState.AppServiceStagingSlotName), required: false),
                // Not inputs: the cleartext-leak guard reflects over every InterStepState string property
                // (whatever is present), so it depends on no particular producer.
            ],
            [HandlerIds.H4b] =
            [
                Tenant, Subscription,
                RunInput.Intake(IntakeParameterCatalog.EnvironmentName, required: false),
                RunInput.Intake(IntakeParameterCatalog.ContainerTypeId),
                RunInput.Intake(IntakeParameterCatalog.OpenAiMonthlyLimitUsd, required: false),   // T254: optional spend limit (G37)
                RunInput.Intake(IntakeParameterCatalog.CustomerWorkforceTenantIds),   // T255: WorkforceIdentity__CustomerTenantIds__N
                RunInput.Intake("provisionedOn", required: false),   // T186 L28: upgrade runs poll /healthz; a fresh stamp has no code yet
                RunInput.Output(nameof(InterStepState.KeyVaultName)),
                RunInput.Output(nameof(InterStepState.ResourceGroupName)),
                RunInput.Output(nameof(InterStepState.AppServiceName)),   // also the bff_url source (T258: PublicConfig__BffUrl)
                // PerEnvSourceCatalog sources:
                RunInput.Output(nameof(InterStepState.KeyVaultUri)),
                RunInput.Output(nameof(InterStepState.CosmosEndpoint)),
                RunInput.Output(nameof(InterStepState.MiClientId)),
                RunInput.Output(nameof(InterStepState.ServiceBusFullyQualifiedNamespace)),
                RunInput.Output(nameof(InterStepState.RedisEndpoint)),     // T242: Redis__Endpoint
                RunInput.Output(nameof(InterStepState.ContentSafetyEndpoint)),   // T246: AiSafety__ContentSafety__Endpoint
                RunInput.Output(nameof(InterStepState.StorageBlobEndpoint)),   // T186 follow-up: SessionFileStore__BlobEndpoint
                RunInput.Output(nameof(InterStepState.OntologyWriterClientId)),   // T266: Ontology__Writer__ManagedIdentityClientId
                RunInput.Output(nameof(InterStepState.SignalRHostName), required: false),   // ISS-022: Notifications__SignalR__* (only when SignalR deployed)
                // eBilling (#2232 / #1915): Ebilling__*, Finance__FileStore__*, ContentUnderstanding__Endpoint — only when deployed,
                // and only after step (5b) set up the Content Understanding defaults + analyzers on ContentUnderstandingEndpoint.
                RunInput.Intake(IntakeParameterCatalog.EbillingEnabled, required: false),   // an explicit "false" writes the two Ebilling__* switches as "false"
                RunInput.Output(nameof(InterStepState.EbillingDeployed), required: false),
                RunInput.Output(nameof(InterStepState.EbillingFileStoreBlobEndpoint), required: false),
                RunInput.Output(nameof(InterStepState.ContentUnderstandingEndpoint), required: false),
                RunInput.Output(nameof(InterStepState.DataverseOrganizationId), required: false),
                RunInput.Output(nameof(InterStepState.BffAppRegId)),
                RunInput.Output(nameof(InterStepState.DataverseEnvUrl)),   // T245b: Dataverse__ServiceUrl / __EnvironmentUrl
                RunInput.Output(nameof(InterStepState.SpeContainerId)),    // T227c: EmailProcessing__DefaultContainerId / Communication__ArchiveContainerId
                RunInput.Output(nameof(InterStepState.CustomerBusinessUnitId)),   // R3 073 / A9: ExternalAccess__CustomerBusinessUnitId
                RunInput.Output(nameof(InterStepState.AiSearchIndexNames)),   // T186 follow-up: AiSearch__AllowedIndexes__N
                // (+ intake tenantId / containerTypeId above; customer_id reads run.CustomerId — run
                //  identity, which RunInputSource has no kind for and needs no declaration.)
            ],
            [HandlerIds.H5] =
            [
                Tenant,
                // T228: the environment the operator created — H5 adopts it, never creates one.
                RunInput.Intake(IntakeParameterCatalog.DataverseEnvUrl),
                RunInput.Intake(IntakeParameterCatalog.EnvironmentName, required: false),
                // eBilling: the WhoAmI organization id is required when H2a deployed eBilling.
                RunInput.Output(nameof(InterStepState.EbillingDeployed), required: false),
            ],
            [HandlerIds.H6] =
            [
                Tenant,
                // T218b: managed (default, stored at CreateRun) | unmanaged — explicit instruction only.
                RunInput.Intake(IntakeParameterCatalog.SolutionPackageType, required: false),
                RunInput.Output(nameof(InterStepState.BffAppRegId)),
                RunInput.Output(nameof(InterStepState.DataverseEnvUrl)),
            ],
            [HandlerIds.H7] =
            [
                Tenant,
                RunInput.Intake("msalClientId", required: false),
                RunInput.Intake("shareLinkBaseUrl", required: false),
                RunInput.Output(nameof(InterStepState.BffAppRegId)),
                RunInput.Output(nameof(InterStepState.DataverseEnvUrl)),
                RunInput.Output(nameof(InterStepState.OpenAiEndpoint), required: false),
                RunInput.Output(nameof(InterStepState.SpeContainerId)),
                RunInput.Output(nameof(InterStepState.BffApiUrl)),   // T245b: the stamp's own BFF (H9) — no platform default
                // T259 (ISS-010): the customer's unit (H10) is linked to H8's container beside the root — its users own records there.
                RunInput.Output(nameof(InterStepState.CustomerBusinessUnitId)),
            ],
            [HandlerIds.H7b] =
            [
                Tenant,
                // T256: dry run (validated at POST /api/runs by SecureRecordSetupIntake). Absent = apply.
                RunInput.Intake(IntakeParameterCatalog.SecureRecordSetupDryRun, required: false),
                // The environment H5 adopted, signed in to as the BFF app registration (H3) — the identity H6/H7 use.
                RunInput.Output(nameof(InterStepState.DataverseEnvUrl)),
                RunInput.Output(nameof(InterStepState.BffAppRegId)),
                // S12: the BFF's two Dataverse application users (H10) — the only members of the BFF writer profile.
                RunInput.Output(nameof(InterStepState.BffAppRegSystemUserId)),
                RunInput.Output(nameof(InterStepState.SystemUserId)),
                // T259 (ISS-010): the customer's business unit H10 created — H7b checks it is a direct child of the root
                // and that both application users are in it (INCOMING-145 §6 T1/T3).
                RunInput.Output(nameof(InterStepState.CustomerBusinessUnitId)),
                // T266 S24 (#2605): the ontology writer's App User (H10) — role and the three writer profiles.
                RunInput.Output(nameof(InterStepState.OntologyWriterSystemUserId)),
                // T267 (#2618): the ontology writer's own business unit (H10) — S24 checks it by id and resolves the role there.
                RunInput.Output(nameof(InterStepState.OntologyWriterBusinessUnitId)),
                // S32: the application ids of the managed identity's and the writer's users (the third is BffAppRegId above).
                RunInput.Output(nameof(InterStepState.MiClientId)),
                RunInput.Output(nameof(InterStepState.OntologyWriterClientId)),
            ],
            [HandlerIds.H7c] =
            [
                Tenant,
                // #2429: H7b's environment and identity — the environment H5 adopted, signed in to as the BFF app registration (H3).
                RunInput.Output(nameof(InterStepState.DataverseEnvUrl)),
                RunInput.Output(nameof(InterStepState.BffAppRegId)),
                // The customer's top business unit H10 created — the owner teams live there (never the root).
                RunInput.Output(nameof(InterStepState.CustomerBusinessUnitId)),
                // Task 267/269: the ontology writer's own unit (H10) — never a customer unit; checked against the unit of its
                // name (absent → found by name only, as scripts/common/OntologyWriterUnit.ps1 does).
                RunInput.Output(nameof(InterStepState.OntologyWriterBusinessUnitId), required: false),
            ],
            [HandlerIds.H8] =
            [
                Tenant,
                // Also selects the owning-app credential (SpeContainerOptions.ContainerTypeOwners — T245b).
                RunInput.Intake(IntakeParameterCatalog.ContainerTypeId),
                RunInput.Intake("speContainerDisplayName", required: false),
                // T227b: H8 grants these two on the container-type registration before creating the container.
                RunInput.Output(nameof(InterStepState.MiClientId)),
                RunInput.Output(nameof(InterStepState.BffAppRegId)),
                // unified-access-control-r2 task 165, owner round 35 item 1: the container is bound to this environment's
                // ROOT business unit (read before anything is created) — H5 output; H8 depends on H5. T227e: H8 also reads
                // that environment's recorded container (sprk_SharePointEmbeddedContainerId) to reuse it on a later run.
                RunInput.Output(nameof(InterStepState.DataverseEnvUrl)),
            ],
            [HandlerIds.H9] =
            [
                Tenant, Subscription,
                RunInput.Intake("buildId", required: false),
                RunInput.Intake("healthCheckPath", required: false),
                RunInput.Output(nameof(InterStepState.ResourceGroupName)),
                RunInput.Output(nameof(InterStepState.AppServiceName)),
                RunInput.Output(nameof(InterStepState.AppServiceStagingSlotName), required: false),
            ],
            [HandlerIds.H9b] =
            [
                Tenant, Subscription,
                // The environment whose documents it reads, as the L2 Worker.
                RunInput.Output(nameof(InterStepState.DataverseEnvUrl)),
                // The stamp BFF whose two settings it reads and writes, and whose health it checks.
                RunInput.Output(nameof(InterStepState.ResourceGroupName)),
                RunInput.Output(nameof(InterStepState.AppServiceName)),
                RunInput.Output(nameof(InterStepState.BffApiUrl)),
            ],
            [HandlerIds.H10] =
            [
                Tenant,
                // T259 (ISS-010): the customer business unit's name (T237 displayName), validated at POST /api/runs by
                // CustomerBusinessUnitIntake — H10's own rule.
                RunInput.Intake(IntakeParameterCatalog.DisplayName),
                RunInput.Output(nameof(InterStepState.BffAppRegId)),
                RunInput.Output(nameof(InterStepState.MiClientId)),
                RunInput.Output(nameof(InterStepState.MiObjectId)),
                RunInput.Output(nameof(InterStepState.OntologyWriterClientId)),   // T266: the writer's App User
                RunInput.Output(nameof(InterStepState.OntologyWriterObjectId)),   // T266: its azureactivedirectoryobjectid
                RunInput.Output(nameof(InterStepState.DataverseEnvUrl)),
            ],
            [HandlerIds.H11] =
            [
                Tenant,
                // T245c: required intake, validated at POST /api/runs by UserProvisioningIntake (H11's own rules).
                RunInput.Intake(IntakeParameterCatalog.IdentityPreset),
                RunInput.Intake(IntakeParameterCatalog.UsersJson),
                // T232: required for B2BGuest only (every Model 1 run) — UserProvisioningIntake enforces that at intake.
                RunInput.Intake(IntakeParameterCatalog.EnvironmentSecurityGroupId, required: false),
                // T232: each guest becomes a Dataverse user of the environment H5 adopted (H5 → H10 → H11).
                RunInput.Output(nameof(InterStepState.DataverseEnvUrl)),
                // T259 (ISS-010): every guest is placed in the customer's business unit (H10), never the root.
                RunInput.Output(nameof(InterStepState.CustomerBusinessUnitId)),
            ],
            [HandlerIds.H11b] =
            [
                // The stamp's own directory (a Model 1 stamp's tenantId) — refused as a customer directory; also the tenant
                // the Worker signs in to for Graph and Dataverse.
                Tenant,
                // The customer directories (T255, validated at POST /api/runs; H4b writes them as the BFF's
                // WorkforceIdentity__CustomerTenantIds__N) — a guest whose home directory is listed is never flagged.
                RunInput.Intake(IntakeParameterCatalog.CustomerWorkforceTenantIds),
                // Optional: guests a person confirmed are customer staff (the script's -InternalUserIds) — never flagged,
                // never reviewed as unresolved (CustomerStaffSystemUsersRule, validated at POST /api/runs).
                RunInput.Intake(IntakeParameterCatalog.CustomerStaffSystemUserIds, required: false),
                // The environment H5 adopted, where H11 made each guest a systemuser.
                RunInput.Output(nameof(InterStepState.DataverseEnvUrl)),
                // H11's own guest list — every one must have a systemuser, never only the #EXT# rows found.
                RunInput.Output(nameof(InterStepState.ProvisionedUsers)),
                // P2-C: the stamp BFF whose external-access switches H11b writes (proven-fresh stamp) or reads (re-run gate).
                Subscription,
                RunInput.Output(nameof(InterStepState.ResourceGroupName)),
                RunInput.Output(nameof(InterStepState.AppServiceName)),
                // P2-C: set on a run against a provisioned stamp — never proven fresh, so no switch is written.
                RunInput.Intake("provisionedOn", required: false),
                // P2-C: either key marks a run against an existing stamp (as in H2a and POST /api/runs) — never fresh.
                RunInput.Intake(IntakeParameterCatalog.UpgradeOfProvisionedOn, required: false),
            ],
            [HandlerIds.H11c] =
            [
                // The stamp's directory: the tenant the Worker and the BFF app registration sign in to.
                Tenant,
                // The stamp BFF whose flagged-user placement setting check 4 reads (production slot, name only).
                Subscription,
                RunInput.Output(nameof(InterStepState.ResourceGroupName)),
                RunInput.Output(nameof(InterStepState.AppServiceName)),
                // The environment whose roles it checks and edits, as the BFF app registration (H7b's identity).
                RunInput.Output(nameof(InterStepState.DataverseEnvUrl)),
                RunInput.Output(nameof(InterStepState.BffAppRegId)),
                // Absent or false = skipped (eBilling not deployed): never a missing-input failure.
                RunInput.Output(nameof(InterStepState.EbillingDeployed), required: false),
                // uac-r2 ruling 5: the deployed build's commit and required-ancestors map (H9). Absent = the ancestry gate.
                RunInput.Output(nameof(InterStepState.BffSourceSha), required: false),
                RunInput.Output(nameof(InterStepState.BffRequiredAncestors), required: false),
                RunInput.Output(nameof(InterStepState.BffBuildId), required: false),   // evidence only
            ],
            [HandlerIds.H12a] =
            [
                Tenant,
                RunInput.Output(nameof(InterStepState.DataverseEnvUrl)),
            ],
            [HandlerIds.H12b] =
            [
                Tenant,
                // Data-setup plan D4: legal-standard (default, stored at CreateRun) | none — the starter taxonomy pack.
                RunInput.Intake(IntakeParameterCatalog.ReferenceDataPack, required: false),
                RunInput.Output(nameof(InterStepState.DataverseEnvUrl)),
                // #2300: the policies scope owns the rows it creates by the restricted-content owner team H7c recorded (H12b <- H7c, a
                // direct edge since the #2429 review; also H12b <- H11 <- H7 <- H9 <- H7c).
                RunInput.Output(nameof(InterStepState.RestrictedContentOwnerTeamId)),
                // #2429 (FR-39): the field-mapping and search-index catalog scopes own the rows they create by the customer configuration
                // owner team H7c recorded (same edges as above).
                RunInput.Output(nameof(InterStepState.CustomerConfigurationOwnerTeamId)),
                // #3515: the catalog rows name the stamp's own search service (H2a) and indexes H2b verified there
                // (H12b <- H11 <- H7 <- H9 <- H4b <- H2b <- H2a).
                RunInput.Output(nameof(InterStepState.AiSearchEndpoint)),
                RunInput.Output(nameof(InterStepState.AiSearchIndexNames)),
            ],
            [HandlerIds.H12c] =
            [
                Tenant,
                RunInput.Output(nameof(InterStepState.DataverseEnvUrl)),
                RunInput.Output(nameof(InterStepState.OpenAiEndpoint)),
            ],
            [HandlerIds.H13] =
            [
                Tenant, Subscription,
                // Registry column + T6's owning-app credential selector (T245b).
                RunInput.Intake(IntakeParameterCatalog.ContainerTypeId, required: false),
                RunInput.Output(nameof(InterStepState.BffBuildId)),   // T245b: idempotency key + sprk_bffversion
                RunInput.Output(nameof(InterStepState.BffApiUrl)),    // T245b: health / E2E target
                RunInput.Output(nameof(InterStepState.OwedItems), required: false),   // #4203: reported with the completion
                RunInput.Output(nameof(InterStepState.ImportedSolutions), required: false),   // T245b: sprk_solutionversion
                RunInput.Output(nameof(InterStepState.ResourceGroupName)),
                RunInput.Output(nameof(InterStepState.AppServiceName)),
                RunInput.Output(nameof(InterStepState.KeyVaultName)),
                RunInput.Output(nameof(InterStepState.AiSearchEndpoint)),
                RunInput.Output(nameof(InterStepState.CosmosEndpoint)),
                RunInput.Output(nameof(InterStepState.BffAppRegId)),
                RunInput.Output(nameof(InterStepState.DataverseEnvUrl)),
                RunInput.Output(nameof(InterStepState.MiClientId)),
                RunInput.Output(nameof(InterStepState.MiObjectId)),
                // T248: T6 looks for H8's container in the owning app's app-only listing (absent → T6 InfraFault).
                // T227c: I4 compares the BFF's container settings with it (absent → I4 InfraFault).
                RunInput.Output(nameof(InterStepState.SpeContainerId), required: false),
                RunInput.Intake(IntakeParameterCatalog.ExchangePolicyScopeGroupId, required: false),   // T251: T4 scope
                // T263: the customer mailbox check reads the mailbox at this address with this display name (absent -> Inconclusive).
                RunInput.Intake(IntakeParameterCatalog.CommunicationDefaultMailbox, required: false),
                RunInput.Intake(IntakeParameterCatalog.DisplayName, required: false),
                // T255: T7 checks both slots carry exactly this list (absent → T7 Failed: the stamp denies every
                // first sign-in of a customer employee).
                RunInput.Intake(IntakeParameterCatalog.CustomerWorkforceTenantIds, required: false),
                // T265 (#2265): T7 checks both slots carry ExternalAccess__CustomerBusinessUnitId == H10's customer unit
                // (absent → T7 Failed, not an H13 rejection).
                RunInput.Output(nameof(InterStepState.CustomerBusinessUnitId), required: false),
                // T266 (#2605): T7 checks both slots carry the writer's client id; T3 that the writer holds no Graph app role
                // (absent → T7 / T3 Failed, not an H13 rejection).
                RunInput.Output(nameof(InterStepState.OntologyWriterClientId), required: false),
                RunInput.Output(nameof(InterStepState.OntologyWriterObjectId), required: false),
                // #4645 step 7k: the production app-setting names from before H2a's redeploy, and the lists H4b wrote whole
                // (absent → H2a recorded nothing to compare).
                RunInput.Output(nameof(InterStepState.ProductionAppSettingNames), required: false),
                RunInput.Output(nameof(InterStepState.RewrittenAppSettingLists), required: false),
                // #2429 step 7e: the customer owner teams check refuses the writer's unit as a customer unit (absent → by name only).
                RunInput.Output(nameof(InterStepState.OntologyWriterBusinessUnitId), required: false),
            ],
            [HandlerIds.H14] =
            [
                Tenant,
                // T245c: required intake (scope group created by the customer's Exchange admin, PRQ-C-08).
                RunInput.Intake(IntakeParameterCatalog.ExchangePolicyScopeGroupId),
                RunInput.Output(nameof(InterStepState.MiClientId)),
                RunInput.Output(nameof(InterStepState.MiObjectId)),   // T251: H14a registers the identity in Exchange
                // T263 (H14m): the customer's shared mailbox — its display name and address are intake values (the
                // address is the SAME communicationDefaultMailbox H4 writes to KV: one producer), and its account row
                // goes to the Dataverse H5 adopted, written as the BFF app registration H3 created (the H7/H7b identity).
                RunInput.Intake(IntakeParameterCatalog.DisplayName),
                RunInput.Intake(IntakeParameterCatalog.CommunicationDefaultMailbox),
                RunInput.Output(nameof(InterStepState.DataverseEnvUrl)),
                RunInput.Output(nameof(InterStepState.BffAppRegId)),
            ],
        };
}
