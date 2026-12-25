// -----------------------------------------------------------------------------
// InterStepState.cs
//
// Handler-authored, read-by-downstream state for ProvisioningRun.interStepState.
//
// DESIGN REF:
//   - projects/customer-provisioning-orchestration-r1/design.md §6.2 field `interStepState`:
//     "Enumerated keys: bffAppRegId, s2sAppRegId, miObjectId, miClientId, containerTypeId,
//      dataverseEnvUrl, openAiEndpoint, aiSearchEndpoint, cosmosEndpoint, systemUserId,
//      speConsentCorrelationId. Handlers write once; downstream handlers read."
//
// Modeled as a POCO (not IDictionary) because the keys are ENUMERATED — new keys
// require a design change + type extension, catching typos and unknown keys at
// compile time rather than at reconciler-runtime.
//
// RUN-CONTEXT CONTRACT (task 245a, G25): every property carries exactly one of
// [ProducedBy(handler)] or [NoProducer(reason)]. A handler that needs a value
// another handler produces reads it HERE — never from run.Parameters.NonSecret,
// which only intake writes. RunContextContractTests proves each required
// reader runs after the producer (Reconciler/HandlerRunInputs.cs declares the
// readers). Evidence for why: notes/run-context-dataflow-gap.md.
// -----------------------------------------------------------------------------

using System.Text.Json.Serialization;
using Sprk.Provisioning.ControlPlane.Handlers;
using Sprk.Provisioning.ControlPlane.Handlers.SolutionImport;
using Sprk.Provisioning.ControlPlane.Handlers.UserProvisioning;

namespace Sprk.Provisioning.ControlPlane.Models;

/// <summary>
/// Handler-authored state that flows between phases of a single ProvisioningRun.
/// Each property is written exactly once by the owning handler and then read by
/// zero-or-more downstream handlers. Null indicates "not yet produced".
/// </summary>
/// <remarks>
/// Ordering, meaning, and enumeration of keys are LOCKED by design.md §6.2. Do
/// NOT add ad-hoc properties without amending the design first — the reconciler
/// treats this shape as contract.
/// </remarks>
public sealed class InterStepState
{
    /// <summary>Entra app registration (client) ID for the customer's BFF API app (H3 output).</summary>
    [JsonPropertyName("bffAppRegId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H3)]
    public string? BffAppRegId { get; set; }

    /// <summary>Entra app registration ID for the customer's S2S app if applicable (legacy — Model-2 dedicated only; may remain null in Model 1).</summary>
    [JsonPropertyName("s2sAppRegId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [NoProducer("Legacy S2S app registration, dropped by r3 task 060. H3 reads it only to refuse a run that still carries one; H4's leak scan reads it if present.")]
    public string? S2SAppRegId { get; set; }

    /// <summary>UAMI object ID for the customer's App Service managed identity (H2a output).</summary>
    [JsonPropertyName("miObjectId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2a)]
    public string? MiObjectId { get; set; }

    /// <summary>UAMI client ID for the customer's App Service managed identity (H2a output).</summary>
    [JsonPropertyName("miClientId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2a)]
    public string? MiClientId { get; set; }

    /// <summary>
    /// SharePoint Embedded container-type ID. NOT written by any handler: the container type is a
    /// pre-existing per-environment value supplied at intake (run parameter <c>containerTypeId</c>,
    /// from spaarke-constants.yaml). Readers use the intake value.
    /// </summary>
    [JsonPropertyName("containerTypeId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [NoProducer("The container type is an intake value (run parameter containerTypeId); no handler writes this property. H4's leak scan reads it if present.")]
    public string? ContainerTypeId { get; set; }

    /// <summary>Dataverse environment URL (e.g. https://spaarke-acme.crm.dynamics.com) — H5 output.</summary>
    [JsonPropertyName("dataverseEnvUrl")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H5)]
    public string? DataverseEnvUrl { get; set; }

    /// <summary>
    /// The Dataverse ORGANIZATION id of the environment H5 adopted ("D"-format GUID — the <c>organizations</c> row id from
    /// H5's WhoAmI answer, NOT the Entra tenant) — H5 output. H4b sets it as the BFF's <c>Finance__FileStore__TenantId</c>
    /// on an eBilling stamp (the file store's per-environment key). Null when WhoAmI carried none; H5 fails an eBilling
    /// stamp in that case.
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (eBilling provisioning, #2232).</remarks>
    [JsonPropertyName("dataverseOrganizationId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H5)]
    public string? DataverseOrganizationId { get; set; }

    /// <summary>Azure OpenAI endpoint URI for the customer's deployment (H2a output).</summary>
    [JsonPropertyName("openAiEndpoint")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2a)]
    public string? OpenAiEndpoint { get; set; }

    /// <summary>Azure AI Search endpoint URI for the customer's search service (H2a output).</summary>
    [JsonPropertyName("aiSearchEndpoint")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2a)]
    public string? AiSearchEndpoint { get; set; }

    /// <summary>Cosmos DB account endpoint URI for the customer's runtime data (H2a output).</summary>
    [JsonPropertyName("cosmosEndpoint")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2a)]
    public string? CosmosEndpoint { get; set; }

    /// <summary>
    /// Resource group the customer stack deployed into (H2a output — ARM output
    /// <c>resourceGroupName</c>, e.g. <c>rg-spaarke-acme-prod</c>).
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (task 245a, G25) — previously captured by H2a and dropped.</remarks>
    [JsonPropertyName("resourceGroupName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2a)]
    public string? ResourceGroupName { get; set; }

    /// <summary>The customer BFF App Service name (H2a output — ARM output <c>appServiceName</c>).</summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (task 245a, G25).</remarks>
    [JsonPropertyName("appServiceName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2a)]
    public string? AppServiceName { get; set; }

    /// <summary>The BFF App Service's staging slot name (H2a output — ARM output <c>appServiceStagingSlotName</c>).</summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (task 245a, G25).</remarks>
    [JsonPropertyName("appServiceStagingSlotName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2a)]
    public string? AppServiceStagingSlotName { get; set; }

    /// <summary>The customer Key Vault name (H2a output — ARM output <c>keyVaultName</c>).</summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (task 245a, G25). The CUSTOMER vault — not the Spaarke platform (L2) vault.</remarks>
    [JsonPropertyName("keyVaultName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2a)]
    public string? KeyVaultName { get; set; }

    /// <summary>The customer Key Vault URI (H2a output — ARM output <c>keyVaultUri</c>).</summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (task 245a, G25).</remarks>
    [JsonPropertyName("keyVaultUri")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2a)]
    public string? KeyVaultUri { get; set; }

    /// <summary>Resource id of the customer stamp's UAMI (H2a output — ARM output <c>userAssignedIdentityResourceId</c>).</summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (task 245a, G25).</remarks>
    [JsonPropertyName("miResourceId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2a)]
    public string? MiResourceId { get; set; }

    /// <summary>
    /// The customer Service Bus fully-qualified namespace, <c>{namespace}.servicebus.windows.net</c>
    /// (H2a output — the host of ARM output <c>serviceBusEndpoint</c>).
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (task 245a, G25).</remarks>
    [JsonPropertyName("serviceBusFullyQualifiedNamespace")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2a)]
    public string? ServiceBusFullyQualifiedNamespace { get; set; }

    /// <summary>
    /// The customer Azure Managed Redis endpoint, <c>{host}:10000</c> (H2a output — ARM output <c>redisEndpoint</c>).
    /// H4b sets it as the BFF's <c>Redis__Endpoint</c>; the BFF connects with the stamp UAMI (no key exists).
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (task 242, owner D12/D13).</remarks>
    [JsonPropertyName("redisEndpoint")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2a)]
    public string? RedisEndpoint { get; set; }

    /// <summary>
    /// The customer Azure AI Content Safety endpoint (H2a output — ARM output <c>contentSafetyEndpoint</c>).
    /// H4b sets it as the BFF's <c>AiSafety__ContentSafety__Endpoint</c>; the BFF calls with the stamp UAMI (no key exists).
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (task 246, plan G26).</remarks>
    [JsonPropertyName("contentSafetyEndpoint")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2a)]
    public string? ContentSafetyEndpoint { get; set; }

    /// <summary>
    /// The customer storage account's blob endpoint (H2a output — ARM output <c>storagePrimaryEndpoint</c>,
    /// <c>https://{account}.blob.core.windows.net/</c>). H4b sets it as the BFF's <c>SessionFileStore__BlobEndpoint</c>
    /// (the chat session-file store; managed identity only — the container defaults to <c>ai-chunks</c>).
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (T186 follow-up).</remarks>
    [JsonPropertyName("storageBlobEndpoint")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2a)]
    public string? StorageBlobEndpoint { get; set; }

    /// <summary>
    /// Host name of the stamp's Azure SignalR Service (H2a output — ARM output <c>signalrHostName</c>,
    /// <c>{name}.service.signalr.net</c>), set ONLY when SignalR was deployed (<c>signalrEnabled</c>); null otherwise.
    /// H4b builds the keyless managed-identity <c>Notifications__SignalR__ConnectionString</c> from it
    /// (<see cref="StampSignalRConnection"/>). The resource has local auth disabled, so there is no key to carry.
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (ISS-022, plan D36).</remarks>
    [JsonPropertyName("signalrHostName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2a)]
    public string? SignalRHostName { get; set; }

    /// <summary>
    /// Whether H2a deployed the stamp's eBilling resources (ARM output <c>ebillingDeployed</c>; intake <c>ebillingEnabled</c>,
    /// #2232 / #1915). Null on a run whose H2a predates eBilling. Only when true does H4b set up the Content Understanding
    /// analyzers and then write the eBilling settings.
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (eBilling provisioning, 2026-12-01).</remarks>
    [JsonPropertyName("ebillingDeployed")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2a)]
    public bool? EbillingDeployed { get; set; }

    /// <summary>
    /// The eBilling file store's blob endpoint (H2a output — ARM output <c>ebillingFileStoreBlobEndpoint</c>,
    /// <c>https://{account}.blob.core.windows.net/</c>), set ONLY when eBilling was deployed. H4b sets it as the BFF's
    /// <c>Finance__FileStore__BlobEndpoint</c> (managed identity only — the stamp UAMI holds the file-store role per container).
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (eBilling provisioning, #2232).</remarks>
    [JsonPropertyName("ebillingFileStoreBlobEndpoint")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2a)]
    public string? EbillingFileStoreBlobEndpoint { get; set; }

    /// <summary>
    /// The stamp's Azure Content Understanding endpoint (H2a output — ARM output <c>contentUnderstandingEndpoint</c>), set
    /// ONLY when eBilling was deployed. H4b sets the model defaults and creates the analyzers on it, then sets it as the
    /// BFF's <c>ContentUnderstanding__Endpoint</c>. Not a secret: local auth is disabled.
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (eBilling provisioning, #1915 / ebilling-r1 DEF-001).</remarks>
    [JsonPropertyName("contentUnderstandingEndpoint")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2a)]
    public string? ContentUnderstandingEndpoint { get; set; }

    /// <summary>
    /// Client id of the stamp's ontology writer UAMI (H2a output — ARM output <c>ontologyWriterIdentityClientId</c>,
    /// task 266 / #2605). The BFF's Signal and Decision Record writers authenticate only as this identity
    /// (<c>Ontology__Writer__ManagedIdentityClientId</c>, written by H4b); H10 creates its Dataverse application user
    /// and H7b S24 gives that user exactly the writer grants. Never the stamp UAMI (<see cref="MiClientId"/>).
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (task 266).</remarks>
    [JsonPropertyName("ontologyWriterClientId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2a)]
    public string? OntologyWriterClientId { get; set; }

    /// <summary>
    /// Principal (object) id of the ontology writer UAMI (H2a output — ARM output <c>ontologyWriterIdentityObjectId</c>,
    /// task 266). H10 writes it as the writer application user's <c>azureactivedirectoryobjectid</c> (auth-v4 §10.4).
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (task 266).</remarks>
    [JsonPropertyName("ontologyWriterObjectId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2a)]
    public string? OntologyWriterObjectId { get; set; }

    /// <summary>
    /// The AI Search indexes H2b built AND verified present on the stamp's own search service, in canonical-catalog
    /// order (H2b output — <c>ICanonicalIndexCatalog.CanonicalIndexNames</c>, the set its verifier checked). H4b sets
    /// it as the BFF's <c>AiSearch__AllowedIndexes__N</c> on both slots (the BFF allows those names plus any active
    /// <c>sprk_aisearchindex</c> row's; without it a stamp's allow-list holds only the rows and every other
    /// index-naming call is refused with INDEX_NOT_ALLOWED), and H12b seeds the Semantic Search picker rows only for
    /// indexes in it (#3515). Null until H2b succeeds; never set on a failure.
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (T186 follow-up — AiSearch allow-list).</remarks>
    [JsonPropertyName("aiSearchIndexNames")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2b)]
    public IList<string>? AiSearchIndexNames { get; set; }

    /// <summary>Dataverse `systemuser` GUID for the MI/UAMI Dataverse App User (H10 output; T2 trap subject).</summary>
    [JsonPropertyName("systemUserId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H10)]
    public string? SystemUserId { get; set; }

    /// <summary>
    /// Dataverse `systemuser` GUID for the BFF app-registration's Dataverse App
    /// User (H10 output).
    /// </summary>
    /// <remarks>
    /// CONTROLLED SCHEMA EXTENSION (task 053 / wave C4): design.md §6.2 names
    /// a single <c>systemUserId</c> key. H10 registers TWO App Users (BFF
    /// app-reg + UAMI); the pre-existing <c>systemUserId</c> field's doc
    /// comment already scoped it to the "MI-Dataverse App User" (the T2 trap
    /// subject), so this field is a deliberate, minimal addition for the
    /// second registration — parity with task 049's <c>ImportedSolutions</c>
    /// controlled-extension precedent (an explicit type extension, not an
    /// ad-hoc dictionary insert).
    /// </remarks>
    [JsonPropertyName("bffAppRegSystemUserId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H10)]
    public string? BffAppRegSystemUserId { get; set; }

    /// <summary>
    /// T259 (ISS-010 / #1486, owner decision 2026-10-09; INCOMING-145 §6 T1): the customer's own Dataverse business unit —
    /// named by intake <c>displayName</c>, a DIRECT child of the root and a sibling of the Secure Record unit — that H10
    /// found or created and created both BFF application users in. Canonical lowercase GUID (ADR-044). H7b checks the
    /// unit's parent and that both application users are in it; H11 puts every guest in it.
    /// </summary>
    /// <remarks>
    /// CONTROLLED SCHEMA EXTENSION (same discipline as <see cref="BffAppRegSystemUserId"/>): a typed key, not an ad-hoc
    /// dictionary insert.
    /// </remarks>
    [JsonPropertyName("customerBusinessUnitId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H10)]
    public string? CustomerBusinessUnitId { get; set; }

    /// <summary>
    /// Task 266 (#2605): the Dataverse <c>systemuser</c> id of the ontology writer UAMI's application user, which H10
    /// found (by applicationid) or created with NO security role — since task 267 IN its own business unit
    /// (<see cref="OntologyWriterBusinessUnitId"/>). H7b S24 gives it exactly the writer role and the writer field-security
    /// profiles. Canonical lowercase GUID (ADR-044).
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (task 266).</remarks>
    [JsonPropertyName("ontologyWriterSystemUserId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H10)]
    public string? OntologyWriterSystemUserId { get; set; }

    /// <summary>
    /// Task 267 (#2618): the Dataverse <c>businessunit</c> id of the ontology writer's own unit ("Spaarke Ontology Writer"),
    /// which H10 found or created directly under the root, holding the writer's application user only. H7b S24 checks it
    /// by id (direct child of the root, neither the customer's nor the Secure Record unit, no other user) and assigns the
    /// writer the copy of "Spaarke Ontology Service" in it. Canonical lowercase GUID (ADR-044).
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (task 267). A run whose H10 completed before task 267 lacks it: H7b refuses.</remarks>
    [JsonPropertyName("ontologyWriterBusinessUnitId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H10)]
    public string? OntologyWriterBusinessUnitId { get; set; }

    /// <summary>
    /// #2429 (H7c): the memberless Owner team "Spaarke Restricted Content Owners" in the customer's top business unit
    /// (<see cref="CustomerBusinessUnitId"/>), holding that unit's copy of "Restricted Content Owner". Canonical "D" GUID.
    /// Written only once H7c has verified both teams.
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (same discipline as <see cref="CustomerBusinessUnitId"/>).</remarks>
    [JsonPropertyName("restrictedContentOwnerTeamId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H7c)]
    public string? RestrictedContentOwnerTeamId { get; set; }

    /// <summary>
    /// #2429 (H7c): the memberless Owner team "Spaarke Customer Configuration Owners" in the customer's top business unit,
    /// holding that unit's copy of "Customer Configuration Owner". Canonical "D" GUID. H12b binds the owner of the
    /// customer configuration rows it creates to it (field-mapping FR-39: the field-mapping profiles and rules, and the
    /// <c>sprk_aisearchindex</c> picker rows, #3515). Written only once H7c has verified both teams.
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (same discipline as <see cref="CustomerBusinessUnitId"/>).</remarks>
    [JsonPropertyName("customerConfigurationOwnerTeamId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H7c)]
    public string? CustomerConfigurationOwnerTeamId { get; set; }

    /// <summary>Correlation ID for the SPE consent flow (design intent: H0.5 output). No handler writes it today.</summary>
    [JsonPropertyName("speConsentCorrelationId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [NoProducer("Model 2 H0.5 consent-flow correlation id (Model 2 is out of scope, D3); H0.5 does not write it. H4's leak scan reads it if present.")]
    public string? SpeConsentCorrelationId { get; set; }

    /// <summary>
    /// True when H3's Model 2 FIC creation completed with the <c>-FicOnly</c>
    /// script's exit-2 equivalent (H3 output; task 205b row A42, SF-8): the
    /// federated identity credential persisted and its (issuer, subject,
    /// audience) triple was structurally confirmed by an independent re-GET,
    /// but it could NOT be exchange-verified from L2 (L2's Worker cannot mint
    /// the BFF UAMI's assertion — GraphAppRegistrationProvisioner GOTCHA 2 /
    /// SF-4). This is the NORMAL creation-time result, and it is NEVER
    /// terminal success: H13/T4 (post-App-Service verification) MUST discharge
    /// it with a REAL token exchange, using FicExchangeOutcomeClassifier's
    /// parity semantics. Null = not applicable (Model 1 — zero FIC objects
    /// per I6 — or H3 not yet run).
    /// </summary>
    /// <remarks>
    /// CONTROLLED SCHEMA EXTENSION (task 205b / row A42). design.md §6.2's
    /// enumerated interStepState keys did not include a FIC-verification
    /// slot; auth-v4's §10 DELIVERED exit-code contract (0/1/2) +
    /// remediation-plan §5 item 2 ("run reports MUST distinguish
    /// persisted-verified from exchange-verified") require one. Follows the
    /// enumerated-keys discipline established by tasks 049/050/053/054: a
    /// deliberate type extension, not an ad-hoc dictionary insert. design.md
    /// §6.2 key-list refresh rides the S3 doc cascade (main session).
    /// </remarks>
    [JsonPropertyName("ficPendingPostAppServiceVerification")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H3)]
    public bool? FicPendingPostAppServiceVerification { get; set; }

    /// <summary>
    /// H6-authored manifest of the 8 authoritative Spaarke managed solutions
    /// imported by Package Deployer (spec.md §11.1a + FR-09). Populated once
    /// H6 completes successfully; each record carries the solution unique
    /// name + installed version + Dataverse-assigned solutionId + dependency
    /// tier. Consumed by H7 (env-var values — task 050) for option-set / config
    /// lookups keyed by solutionId, and by operator UI for solution-level
    /// status views. Null / empty until H6 succeeds.
    /// </summary>
    /// <remarks>
    /// CONTROLLED SCHEMA EXTENSION (task 049 / wave C4 Batch 3D):
    /// design.md §6.2 field <c>interStepState</c> was originally enumerated
    /// with 11 keys; this field is a POML-driven addition per task 049
    /// step 5 + acceptance criterion 6 ("Cosmos interStepState contains
    /// manifest of 8 imported solutions with name + version + solutionId").
    /// Follows the enumerated-keys discipline: adding this required a
    /// deliberate type extension (not an ad-hoc dictionary insert). The
    /// key <c>importedSolutions</c> is now part of the interStepState
    /// contract that downstream handlers rely on.
    /// </remarks>
    [JsonPropertyName("importedSolutions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H6)]
    public IList<ImportedSolutionRecord>? ImportedSolutions { get; set; }

    /// <summary>
    /// SharePoint Embedded root container ID for the customer (H8 output).
    /// Distinct from <see cref="ContainerTypeId"/> — the container-TYPE is a
    /// template GUID; this is the actual per-customer root container/drive
    /// identifier (design.md §7.7 row 12 storage format —
    /// <c>b!...</c>-style Drive ID). Consumed by H7 (env-var values — task
    /// 050) as the value written to Dataverse env-var
    /// <c>sprk_SharePointEmbeddedContainerId</c> (design.md §10.3 row 7).
    /// </summary>
    /// <remarks>
    /// CONTROLLED SCHEMA EXTENSION (task 050 / wave 3E). design.md §6.2's
    /// enumerated interStepState keys did not include a slot for the SPE
    /// root container id (only <c>containerTypeId</c>, the type template).
    /// Follows the enumerated-keys discipline established by task 049's
    /// <see cref="ImportedSolutions"/> addition: a deliberate type extension,
    /// not an ad-hoc dictionary insert. H8 (task 051, wave C4 Batch 3E,
    /// parallel-authored alongside this field) is the intended writer of this
    /// slot — H8's own POML step 6 currently only documents writing the
    /// Dataverse env-var + KV secret directly, NOT this Cosmos field; H7
    /// treats a missing value here as <c>MissingUpstreamState</c> (Resumable)
    /// so the run naturally waits for H8 (or an operator patch) to populate
    /// it rather than guessing. See
    /// projects/customer-provisioning-orchestration-r1/notes/task-050-deviations.md
    /// for the cross-task coordination note.
    /// </remarks>
    [JsonPropertyName("speContainerId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H8)]
    public string? SpeContainerId { get; set; }

    /// <summary>
    /// H8's CREATION RECORD (H8 output; read only by H8): the root container H8 created and has not finished binding,
    /// the further containers it must bind, and whether a container creation got no authoritative answer. Every H8
    /// re-entry resumes from it, so nothing is created twice and nothing is left unbound. The container type is an
    /// intake value (run parameter <c>containerTypeId</c>), not part of the record.
    /// </summary>
    /// <remarks>
    /// CONTROLLED SCHEMA EXTENSION (unified-access-control-r2 task 165, owner round 49 item 2: "the resume record is
    /// persisted as typed fields — never as JsonElement evidence"). Round 41 kept the root container in the
    /// <c>h8-t6-verified</c> gate's evidence, which the Cosmos SDK's Newtonsoft serializer wrote as
    /// <c>{"valueKind":1}</c>; every resume then created a second root container. Same enumerated-keys discipline as
    /// <see cref="ImportedSolutions"/> / <see cref="SpeContainerId"/>: a deliberate type extension, not a dictionary
    /// insert.
    /// </remarks>
    [JsonPropertyName("speContainerCreation")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H8)]
    public SpeContainerCreationRecord? SpeContainerCreation { get; set; }

    /// <summary>
    /// H11-authored list of provisioned user identities (H11 output). One
    /// entry per user in run.Parameters.NonSecret["usersJson"], recording
    /// the Graph user object id + UPN (NativeAccount) or invited-guest
    /// object id + email (B2BGuest) + which D6 identity preset produced it.
    /// Populated on both the terminal-success write AND the B2BGuest
    /// WaitingOnGate write (so an operator can see who was invited while
    /// consent is pending). Null/empty until H11 first runs.
    /// </summary>
    /// <remarks>
    /// CONTROLLED SCHEMA EXTENSION (task 054 / wave C4 Batch 3F). design.md
    /// §6.2's enumerated interStepState keys did not include a user-
    /// provisioning slot. Follows the enumerated-keys discipline established
    /// by task 049's <see cref="ImportedSolutions"/> + task 050's
    /// <see cref="SpeContainerId"/> additions: a deliberate type extension,
    /// not an ad-hoc dictionary insert.
    /// </remarks>
    [JsonPropertyName("provisionedUsers")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H11)]
    public IList<ProvisionedUserRecord>? ProvisionedUsers { get; set; }

    /// <summary>
    /// P2 B (H11b, the Model 1 guest external flag): <c>true</c> only when H11b completed a Model 1 pass with no
    /// unresolved guest left for review, no H11 guest without a systemuser and no refusal — every guest whose home
    /// directory is not a customer directory then holds <c>sprk_isexternal = true</c>, read back. <c>false</c> on a
    /// Model 2 skip and on every H11b stop (gate or failure), so a stale <c>true</c> never survives a later stop. Null
    /// until H11b first runs. Consumers read it through <c>GuestExternalFlagCleanPass.IsClean(run)</c>, which also
    /// requires H11b in <see cref="ProvisioningRun.CompletedPhases"/>.
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (same discipline as <see cref="ProvisionedUsers"/>).</remarks>
    [JsonPropertyName("externalFlagCleanPass")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H11b)]
    public bool? ExternalFlagCleanPass { get; set; }

    /// <summary>
    /// P2-C (H11b): the systemuser ids (GUID "D") on which H11b wrote <c>sprk_isexternal = true</c> in THIS run, in any
    /// pass — kept across gate re-runs so a later pass still knows the run flagged someone. On a stamp not proven fresh a
    /// non-empty list makes §7.7 step 8 a condition of the owner-go re-check (#3943). Ids only (D15). Recorded and saved
    /// BEFORE each write is attempted (fail closed: a write that committed but answered an error is still counted). Null
    /// until H11b first has a flag to write.
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (same discipline as <see cref="ProvisionedUsers"/>).</remarks>
    [JsonPropertyName("externalFlagWrittenSystemUserIds")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H11b)]
    public IList<string>? ExternalFlagWrittenSystemUserIds { get; set; }

    /// <summary>
    /// P2 B (H11b), stamps not proven fresh: the home directory ids (GUID "D") of guests H11b would flag that are not
    /// customer directories and that no operator has approved in this run — exactly the ids the pending manual gate
    /// <c>h11b-other-tenant-guests-review</c> lists. Set when that gate is written Pending; null once the operator's
    /// advance approves them (they move to <see cref="ExternalFlagApprovedOtherTenantIds"/>) or the gate's condition no
    /// longer holds. Directory ids only (D15).
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (same discipline as <see cref="ProvisionedUsers"/>).</remarks>
    [JsonPropertyName("externalFlagOtherTenantsUnderReview")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H11b)]
    public IList<string>? ExternalFlagOtherTenantsUnderReview { get; set; }

    /// <summary>
    /// P2 B (H11b), stamps not proven fresh: the home directory ids (GUID "D") an operator approved in this run by
    /// advancing <c>h11b-other-tenant-guests-review</c> (only an advance of that gate, recorded on its
    /// <see cref="GateEntry.AdvanceRequestedAt"/>, approves). H11b flags a guest of such a directory without asking
    /// again; a guest of any other non-customer directory stops the run at the gate again. Kept across passes; null until
    /// the first approval. Directory ids only (D15).
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (same discipline as <see cref="ProvisionedUsers"/>).</remarks>
    [JsonPropertyName("externalFlagApprovedOtherTenantIds")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H11b)]
    public IList<string>? ExternalFlagApprovedOtherTenantIds { get; set; }

    /// <summary>
    /// P2 (H7b, S30): the id (GUID "D") of the External Collaborators business unit H7b CREATED in this run. A resume after
    /// a partial write finishes that unit (removes the roles Dataverse gave its new default team) instead of quarantining
    /// it; a unit H7b did not create keeps the quarantine. Null when this run created none.
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (same discipline as <see cref="ProvisionedUsers"/>).</remarks>
    [JsonPropertyName("externalCollaboratorsCreatedUnitId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H7b)]
    public string? ExternalCollaboratorsCreatedUnitId { get; set; }

    /// <summary>
    /// P2 (H7b, S30): the id (GUID "D") of the External Collaborator role H7b CREATED in this run. A resume after a partial
    /// write finishes that role (adds the missing declared privileges, removes the injected extras) instead of quarantining
    /// it; a role H7b did not create keeps the quarantine. Null when this run created none.
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (same discipline as <see cref="ProvisionedUsers"/>).</remarks>
    [JsonPropertyName("externalCollaboratorsCreatedRoleId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H7b)]
    public string? ExternalCollaboratorsCreatedRoleId { get; set; }

    /// <summary>
    /// H2a: the NAMES (never a value) of the app settings production held when H2a FIRST read them in this run, before any
    /// redeploy. Written once and never replaced: a repeated H2a, and H13 at the end, compare with this list, because the value
    /// of a setting that is gone cannot be read again. Empty = there was no App Service yet; null = H2a has not read them.
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (#4645).</remarks>
    [JsonPropertyName("productionAppSettingNames")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2a)]
    public List<string>? ProductionAppSettingNames { get; set; }

    /// <summary>
    /// H2a: the NAMES of the app settings production held whose value the customer template changed (the template's own names
    /// win). Null = not known yet, or an attempt stopped before it could compare.
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (#4645).</remarks>
    [JsonPropertyName("appSettingNamesChangedByTemplate")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H2a)]
    public List<string>? AppSettingNamesChangedByTemplate { get; set; }

    /// <summary>
    /// H4b: the settings lists it wrote whole in this run (the base names it passes as exclusive lists). It removes every other
    /// setting under them on purpose, so those names do not count as missing.
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (#4645).</remarks>
    [JsonPropertyName("rewrittenAppSettingLists")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H4b)]
    public List<string>? RewrittenAppSettingLists { get; set; }

    /// <summary>
    /// H7c: the id (GUID "D") of the Direct-message business unit H7c CREATED in this run and has not verified yet, saved the
    /// moment the create returned. A resume finishes that unit instead of refusing it; a unit H7c did not create keeps the
    /// refusal. Null when there is none, and again once H7c completes.
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (same discipline as <see cref="ExternalCollaboratorsCreatedUnitId"/>).</remarks>
    [JsonPropertyName("directMessageCreatedUnitId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H7c)]
    public string? DirectMessageCreatedUnitId { get; set; }

    /// <summary>H7c: as <see cref="DirectMessageCreatedUnitId"/>, for the Direct-message owner team.</summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (same discipline as <see cref="ExternalCollaboratorsCreatedUnitId"/>).</remarks>
    [JsonPropertyName("directMessageCreatedTeamId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H7c)]
    public string? DirectMessageCreatedTeamId { get; set; }

    /// <summary>H7c: as <see cref="DirectMessageCreatedUnitId"/>, for the Direct-message owner role (the root role).</summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (same discipline as <see cref="ExternalCollaboratorsCreatedUnitId"/>).</remarks>
    [JsonPropertyName("directMessageCreatedRoleId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H7c)]
    public string? DirectMessageCreatedRoleId { get; set; }

    /// <summary>
    /// The stamp's own BFF base URL — the production slot H9 deployed to and health-probed
    /// (<c>https://{appServiceName}.azurewebsites.net</c>, no <c>/api</c> suffix). Task 245b: H7 writes it
    /// as <c>sprk_BffApiBaseUrl</c>, H13 probes it.
    /// Before T245b those read run parameters nothing wrote, and H7 fell back to the PLATFORM BFF.
    /// </summary>
    [JsonPropertyName("bffApiUrl")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H9)]
    public string? BffApiUrl { get; set; }

    /// <summary>
    /// The BFF build H9 deployed (the CI artifact manifest's <c>buildId</c>, e.g. <c>2026.09.30-123</c>).
    /// Task 245b: H13's idempotency key (<c>validate-{customerId}-{buildId}</c>) and the registry column
    /// <c>sprk_bffversion</c>.
    /// </summary>
    [JsonPropertyName("bffBuildId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H9)]
    public string? BffBuildId { get; set; }

    /// <summary>
    /// P3 (uac-r2 ruling 5): the commit the deployed BFF build was made from — the CI artifact manifest's <c>sha</c>
    /// (publish-bff-artifact.yml SOURCE_SHA). Written by H9 with <see cref="BffBuildId"/>; H11c requires it.
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (P3, 2026-12-10).</remarks>
    [JsonPropertyName("bffSourceSha")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H9)]
    public string? BffSourceSha { get; set; }

    /// <summary>
    /// P3 (uac-r2 ruling 5): the deployed build's manifest <c>requiredAncestors</c> map — name → { sha, isAncestor }, computed
    /// by CI from config/bff-required-ancestors.json. Written by H9 on every successful deploy (null when the manifest has
    /// no map: a build published before P3), so a later deploy never leaves an older build's map behind. H11c refuses at a
    /// named manual gate unless the "placement-job-3786" entry is present, matches the file's sha and is an ancestor.
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (P3, 2026-12-10).</remarks>
    [JsonPropertyName("bffRequiredAncestors")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Newtonsoft.Json.JsonConverter(typeof(NewtonsoftVerbatimKeysDictionaryConverter<BffRequiredAncestor>), false, true)] // names verbatim (task 165); null stays null
    [ProducedBy(HandlerIds.H9)]
    public IDictionary<string, BffRequiredAncestor>? BffRequiredAncestors { get; set; }

    /// <summary>
    /// #4203 (H9b): what this run leaves for a person to do, although it completes. A run with an entry here is reported as
    /// "completed, N item(s) owed", never as a plain success: H13 logs it and the hand-off report lists it. Null when nothing
    /// is owed; every later run works it out again.
    /// </summary>
    /// <remarks>CONTROLLED SCHEMA EXTENSION (#4203, 2026-12-23).</remarks>
    [JsonPropertyName("owedItems")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ProducedBy(HandlerIds.H9b)]
    public IList<OwedItem>? OwedItems { get; set; }

    /// <summary>
    /// Fields of the stored document this build does not know, written by a newer one: read and written back unchanged, so a
    /// host that is one release behind does not drop them. Cosmos's own <c>_</c> fields are not kept. Null when there are none.
    /// </summary>
    [JsonIgnore]
    [Newtonsoft.Json.JsonExtensionData]
    [NoProducer("Fields of a newer build, carried through unread.")]
    public IDictionary<string, Newtonsoft.Json.Linq.JToken>? UnknownFields { get; set; }
}
