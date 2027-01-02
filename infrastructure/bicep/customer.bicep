// infrastructure/bicep/customer.bicep
// Per-customer Bicep template for Spaarke production environment
// Deploys isolated data resources into a dedicated customer resource group.
// The ONLY customer-stamp template (owner D19, task 249): deployed by L2 handler H2a (ArmDeploymentRunner)
// into the customer's own subscription, for new stamps and upgrades alike.
//
// Resources deployed:
//   - Storage Account (temp files, document processing)
//   - Key Vault (customer-specific secrets)
//   - Service Bus namespace (job queues)
//   - Azure Managed Redis (per-customer cache, Microsoft Entra only — see REDIS CACHE below)
//
// Note (Redis): every customer stamp has its own Redis (D-12, 2026-09-28: Redis access control is per
// instance, so a shared cache cannot separate customers). Since task 242 (owner D12/D13, 2026-09-30) it is
// Azure Managed Redis Balanced_B0 with high availability, access keys disabled, reached by the stamp UAMI
// through an access-policy assignment. No Redis key, connection string or Key Vault secret exists for a stamp.

targetScope = 'subscription'

// ============================================================================
// PARAMETERS
// ============================================================================

// CUSTOMER IDENTIFIER — the canonical standard. See
// docs/architecture/AZURE-RESOURCE-NAMING-CONVENTION.md § "The customerId standard" for the derivation.
//
// 🔴 THE LIMIT IS 8, NOT 10, AND IT IS DERIVED — NOT A PREFERENCE. THIS file composes its Key Vault name as
// take(format('sprk-{0}-{1}-kv', customerId, environmentName), 24). Key Vault names are 3-24 chars and MAY
// NOT END IN A HYPHEN. With environmentName = 'staging' (the longest allowed value):
//     len  8 -> 'sprk-xxxxxxxx-staging-kv'  (24) complete
//     len  9 -> 'sprk-xxxxxxxxx-staging-k'  (24) truncated, loses the 'v'
//     len 10 -> 'sprk-xxxxxxxxxx-staging-'  (24) INVALID — trailing hyphen, Azure REJECTS it
// So the previous @maxLength(10) admitted a value that FAILS TO DEPLOY. take() hid it: the name was
// silently shortened rather than the deployment refusing, so the error surfaced from Azure, not from here.
//
// 🔴 THE CHARACTER RULE CANNOT BE ENFORCED HERE. Bicep/ARM has NO regex constraint on parameters — there
// is no @pattern decorator, and this repo has no bicepconfig.json enabling the experimental assertions
// feature. Only the LENGTH is enforceable at this layer, and it is, above.
//
// That matters because the character rule is not cosmetic: the storage-account name strips hyphens
// (replace(...,'-','')), so 'acme-x' and 'acmex' resolve to the SAME storage account with nothing
// validating it. The rule is therefore enforced where the value is ASSIGNED — at provisioning intake —
// and this parameter documents it so the two cannot drift apart silently.
//
// Leading letter is a READABILITY convention, not an Azure rule — the 'sprk' prefix already satisfies the
// platform's start-character requirements.
@description('Customer identifier. 3-8 chars, lowercase letters and digits, starting with a letter. Drives all resource naming; the 8-char limit comes from the Key Vault name composed below (see AZURE-RESOURCE-NAMING-CONVENTION.md).')
@minLength(3)
@maxLength(8)
param customerId string

@description('Environment name')
@allowed(['dev', 'staging', 'prod'])
param environmentName string = 'prod'

@description('Primary Azure region for all customer resources')
param location string = 'westus2'

@description('Azure region for Azure OpenAI deployment. Defaults to westus3 per canonical Spaarke strategy: westus2 platform services + westus3 OpenAI (see operator memory reference_azure_fresh_sub_regional_gotchas). Split-region is intentional: westus3 has richer OpenAI catalog + higher frontier-tier TPM; westus2 has richer platform-service SKUs. Cross-region OpenAI adds ~15-25ms per call (negligible vs AI inference time) and ~5-15 dollars per month egress for trial customers (rounding error for production). Override to co-locate ONLY when data-residency or single-region compliance requires it.')
param openAiLocation string = 'westus3'

@description('Azure region for the Azure AI Content Safety account (task 246). It must offer BOTH Prompt Shields and Groundedness Detection; per the Microsoft region table (2026-09-18) the US regions with both are westus, eastus, eastus2 and canadaeast. westus2 (the stamp default location) has no Groundedness Detection, so this does NOT follow `location`: default westus, the nearest such region to westus2 (keeps the Prompt Shield call inside its deadline). Split-region like openAiLocation.')
param contentSafetyLocation string = 'westus'

@description('Azure region for the Azure Content Understanding account and its model deployments (eBilling; #1915). Content Understanding runs in a subset of regions and westus2 (the stamp default location) is NOT one of them, so this does NOT follow `location`: default westus, the nearest GA region to westus2 (the dev resource is there too). Used only when deployEbilling is true. Split-region like contentSafetyLocation.')
param contentUnderstandingLocation string = 'westus'

// --- Storage Account options ---

@description('SKU for the customer Storage Account')
@allowed(['Standard_LRS', 'Standard_GRS', 'Standard_ZRS'])
param storageSku string = 'Standard_LRS'

@description('Blob containers to create in the customer storage account')
param storageContainers array = ['temp-files', 'document-processing', 'ai-chunks']

// --- Key Vault options ---

@description('Key Vault SKU')
@allowed(['standard', 'premium'])
param keyVaultSku string = 'standard'

// --- Service Bus options ---

@description('Service Bus SKU')
@allowed(['Basic', 'Standard', 'Premium'])
param serviceBusSku string = 'Standard'

@description('Service Bus queue names to create')
// T186 L47: the BFF's Office workers hard-code office-upload-finalization / office-profile / office-indexing;
// H4bBulkAppSettingsHandlerTests.T186_L47_… fails when a BFF queue constant is missing here.
param serviceBusQueues array = [
  'sdap-jobs'
  'document-indexing'
  'ai-indexing'
  'sdap-communication'
  'office-upload-finalization'
  'office-profile'
  'office-indexing'
]

@description('Principal ID of the platform BFF App Service Managed Identity (granted Sender on membership topic + Receiver on recon subscription per R3 D3 / FR-2P2.3). Leave empty to skip RBAC assignment — operator must grant manually.')
param bffPrincipalId string = ''

@description('Principal ID of the fleet-scoped L2 control-plane UAMI (sprk-controlplane-{env}-uami, provisioned by infrastructure/bicep/platform-controlplane.bicep). REQUIRED for the per-customer BFF Website Contributor grant (customer-provisioning-orchestration-r1 task 203b, punch list row A21 / task 201 Deferred #1): the L2 Worker`s H4b handler fetches Kudu docker logs from this customer`s BFF App Service and the H9 handler zip-deploys BFF artifacts to the same site -- both operations require Website Contributor. H2a (ArmDeploymentRunner) sends it for Model 1 stamps only (task 249): a Model 2 stamp is in the customer\'s tenant, where a role assignment cannot name a Spaarke-tenant principal, and L2 reaches it through its Lighthouse delegation. Empty skips the grant.')
param controlPlaneUamiPrincipalId string = ''

// --- Optional SignalR (per ADR-032 Null-Object Kill-Switch pattern; ADR-034 realtime spine) ---

@description('Deploy the per-customer Azure SignalR Service resource for the notifications spine (ADR-034). Default false — no resource + downstream BFF resolves the Null-Object variant per ADR-032. Set true to provision the resource; requires the BFF Notifications:SignalRSpine:Enabled flag to be true in the same environment for end-to-end enablement.')
param signalrEnabled bool = false

@description('SignalR SKU (ignored when signalrEnabled=false). Default Free_F1 for scaffold + dev; production customers requiring realtime bump to Standard_S1 (~$48/mo/unit per notes/pricing-research-2026-08-12.md).')
@allowed(['Free_F1', 'Standard_S1', 'Premium_P1'])
param signalrSku string = 'Free_F1'

// --- App Service options (Phase C — customer-provisioning-orchestration-r1, task 127) ---

@description('SKU for the BFF App Service Plan. Default P1v3 (2 vCPU, 8 GB) for every customer: the production app and its staging slot share the plan, and S1 (1.75 GB) is too small for both.')
@allowed(['B1', 'B2', 'B3', 'S1', 'S2', 'S3', 'P1v3', 'P2v3', 'P3v3'])
param appServiceSku string = 'P1v3'

// --- Azure Managed Redis options (task 242, owner D12) ---

@description('Azure Managed Redis SKU for the per-customer cache. Owner D12: Balanced_B0. Size up only on a measured memory metric — Managed Redis has no scale-down.')
@allowed(['Balanced_B0', 'Balanced_B1', 'Balanced_B3', 'Balanced_B5', 'Balanced_B10'])
param redisSkuName string = 'Balanced_B0'

@description('High availability for the per-customer cache. Owner D12: Enabled. Fixed at create time — changing it on an existing stamp is rejected by Azure.')
@allowed(['Enabled', 'Disabled'])
param redisHighAvailability string = 'Enabled'

// --- Intake engine (spaarke-intake-pipeline-r1 task 002, FR-01) ---

@description('Deploy the intake engine: a Container Apps environment + event-triggered Job (KEDA Service Bus) running as its own least-privileged identity, the stamp-private `intake-staging` blob container with a 7-day lifecycle delete rule, and the `intake-engine-requests` and `intake-engine-completions` queues. Default false: existing stamps are unchanged until provisioning opts in (customer-provisioning-orchestration-r1 owes the call).')
param deployIntakeEngine bool = false

@description('Engine image pinned by digest ({loginServer}/sprk-intake-engine@sha256:{digest}, from provisioning-artifacts/intake-engine/latest.json). Empty = deploy the engine infrastructure and identity WITHOUT the Job, because Job creation validates the image pull and the identity\'s AcrPull on the platform ACR is granted by provisioning after this deployment. Deploy again with the image to create or upgrade the Job.')
param intakeEngineImage string = ''

@description('Login server of the platform ACR that holds the engine image (platform-controlplane.bicep output acrLoginServer). The decided registry for dev and Model 1 stamps. When set, intakeEngineRegistryName is ignored and provisioning grants AcrPull on the platform ACR to output intakeEngineIdentityObjectId.')
param intakeEngineRegistryLoginServer string = ''

@description('Name of an EXISTING Azure Container Registry in the stamp resource group (only when intakeEngineRegistryLoginServer is empty, e.g. a Model 2 stamp with an imported image). Never created here.')
param intakeEngineRegistryName string = ''

@description('Grant the intake engine identity AcrPull on intakeEngineRegistryName. Set false when the registry is elsewhere and the grant is made there (controlplane-acr.bicep).')
param intakeEngineGrantAcrPull bool = true

// --- Data onboarding job (spaarke-data-onboarding-r1 task 018, FR-29 / FR-25 / NFR-07) ---

@description('Deploy the data onboarding job: its own user-assigned identity, a Container Apps environment + manually triggered Job (the operator starts each stage), and the stamp-private `onboarding-staging` blob container with one container-scope grant for that identity. One Service Bus queue (`onboarding-batch-signals`, task 063) with two queue-scope Data Sender grants. With the image, one custom role (start and read that Job) assigned to the BFF identity at the Job (task 047). Default false: existing stamps are unchanged until provisioning opts in (customer-provisioning-orchestration-r1 owns that call).')
param deployOnboardingJob bool = false

@description('Onboarding job image pinned by digest ({loginServer}/sprk-onboarding-job@sha256:{digest}, from the manifest build-onboarding-job-image.yml publishes). Empty = deploy the identity, environment and staging container WITHOUT the Job, because Job creation validates the image pull and the identity\'s AcrPull on the platform ACR is granted after this deployment. Deploy again with the image to create or upgrade the Job.')
param onboardingJobImage string = ''

@description('Login server of the platform ACR that holds the onboarding job image (platform-controlplane.bicep output acrLoginServer). When set, onboardingJobRegistryName is ignored and AcrPull on the platform ACR is granted to output onboardingJobIdentityObjectId.')
param onboardingJobRegistryLoginServer string = ''

@description('Name of an EXISTING Azure Container Registry in the stamp resource group (only when onboardingJobRegistryLoginServer is empty, e.g. a Model 2 stamp with an imported image). Never created here.')
param onboardingJobRegistryName string = ''

@description('Grant the onboarding job identity AcrPull on onboardingJobRegistryName. Set false when the registry is elsewhere and the grant is made there (controlplane-acr.bicep).')
param onboardingJobGrantAcrPull bool = true

@description('The stamp\'s Dataverse environment URL (https), passed to the job as Dataverse__ServiceUrl. Empty = not set; only the `noop` stage starts without it. Not a secret.')
param onboardingDataverseServiceUrl string = ''

// --- Rules job (spaarke-rules-engine-r1 piece 414b) ---

@description('Deploy the rules engine job: its own Container Apps environment, identity, storage account and two queues. Default false: nothing changes on a stamp until provisioning opts in.')
param deployRulesJob bool = false

@description('Rules job image pinned by digest. Empty = deploy everything except the job, so provisioning can grant the new identity AcrPull first; then deploy again with the image.')
param rulesJobImage string = ''

@description('Login server of the platform registry that holds the rules job image.')
param rulesJobRegistryLoginServer string = ''

// --- eBilling (customer-provisioning-orchestration-r1; closes #2232 and #1915 / ebilling-r1 DEF-001) ---

@description('Deploy the eBilling resources: a separate file-store storage account wired through modules/ebilling-file-store.bicep (custom least-privilege role granted to the stamp UAMI per container; Defender malware scanning on prod stamps) and an Azure Content Understanding account with its model deployments. Default false: a stamp without eBilling is unchanged. Sent by H2a from intake `ebillingEnabled` (Model 1 only; POST /api/runs refuses it for Model 2).')
param deployEbilling bool = false

@description('Every app setting production holds now (name: value). H2a reads them before a redeploy and sends them here, because an upgrade keeps the existing app settings: the template joins them to its own names, which win. Empty = a new environment. Deploying this template by hand onto an environment in use without them leaves only the names of this template.')
@secure()
param existingAppSettings object = {}

// --- Alert e-mails (owner decision 2026-12-29) ---

// H2a sends controlPlaneUamiPrincipalId for Model 1 stamps only. A Model 2 stamp is in the customer's own tenant, and its
// alerts name that tenant's resources, so nothing is sent to Spaarke from there unless a deployment names the addresses.
@description('Addresses the alerts of this environment are mailed to (modules/customer-alerts.bicep). Empty = no alerts are deployed. Default: Spaarke operations for a Model 1 stamp, nobody for a Model 2 stamp.')
param alertEmailAddresses array = empty(controlPlaneUamiPrincipalId) ? [] : [
  'spaarke-notifications@spaarke.com'
  'dev@spaarke.com'
]

// --- Tags ---

// task 249 (D19, 2026-10-02): `createdDate: utcNow(...)` was dropped from the default. A `utcNow()`
// parameter default is evaluated at EVERY deployment (not compile time), so on an UPGRADE run the tag
// value changes on every deploy even though nothing about the customer or environment changed — the
// upgrade what-if then reports a spurious tag Modify on every tagged resource (ArmWhatIfDriftDetector /
// T225a CR-1 pattern). There is no Bicep-only way to compute a value that is genuinely stable "since
// first deploy" without an external input this template does not have, and ARM already records creation
// time (`systemData.createdAt` on most resource types; `createdTime` via `$expand=createdTime` on resource
// listings) — this tag added nothing the platform doesn't expose, while actively causing drift. Dropped, not
// replaced. One-time effect: the first upgrade of a stamp deployed before task 249 sees a tag-removal Modify.
@description('Tags applied to ALL resources for cost tracking and management')
param tags object = {
  customer: customerId
  environment: environmentName
  application: 'spaarke'
  managedBy: 'bicep'
}

// ============================================================================
// VARIABLES
// ============================================================================

// Resource group name follows naming standard: rg-spaarke-{customerId}-{env}
var resourceGroupName = 'rg-spaarke-${customerId}-${environmentName}'

// Base name for resource naming: sprk{customer}{env}
var baseName = 'sprk${customerId}${environmentName}'

// Storage account: sprk{customer}{env}sa (lowercase, no hyphens, max 24 chars)
var storageAccountName = take(toLower(replace('${baseName}sa', '-', '')), 24)

// Key Vault: sprk-{customer}-{env}-kv (max 24 chars).
// Canonical per AZURE-RESOURCE-NAMING-CONVENTION.md § "KV-Secret & Resource Naming
// Standard" (R3). Dev exception: `spaarke-spekvcert` is a DO-NOT-RENAME live
// dev-artifact per projects/customer-provisioning-orchestration-r1/notes/naming-exception-registry.md
// (owner directive #3 · FR-35 · §7.9 R3). Task 018 parameterizes vault-name to
// allow the dev exception to be honored via caller override at deployment time.
@description('Customer Key Vault name. Canonical per-customer form incorporates customerId per AZURE-RESOURCE-NAMING-CONVENTION.md § "Multi-Customer Prod Environment" (customer + env combo isolates per-customer vaults; capped at 24 chars per Key Vault limit). Parameterized by task 018 (was hardcoded `var keyVaultName`) so H4 handler + Phase H seeder address vaults deterministically. Override supported for codified exceptions per task 020 (see naming-exception-registry.md).')
param keyVaultName string = take('sprk-${customerId}-${environmentName}-kv', 24)

// Service Bus: spaarke-{customer}-{env}-sbus (Note: '-sb' suffix is reserved by Azure)
var serviceBusName = 'spaarke-${customerId}-${environmentName}-sbus'

// Cosmos DB account: spaarke-{customer}-{env}-cosmos (per-customer; max 44 chars per naming convention)
// Serverless SQL API; hosts the `spaarke-ai` database (sessions/prompts/audit/memory/feedback) per
// docs/architecture/AZURE-RESOURCE-NAMING-CONVENTION.md. BFF is per-customer's dedicated data plane.
var cosmosAccountName = take('spaarke-${customerId}-${environmentName}-cosmos', 44)

// SignalR resource: sprk-{customer}-{env}-signalr (per design.md §7.1 naming convention).
// Only referenced when signalrEnabled=true (ADR-032 Null-Object kill-switch caller-side gate).
var signalrName = 'sprk-${customerId}-${environmentName}-signalr'

// Azure OpenAI: sprk-{customer}-{env}-openai (per design.md §7.1 naming convention).
var openAiName = 'sprk-${customerId}-${environmentName}-openai'

// AI Search: sprk-{customer}-{env}-search (per design.md §7.1 naming convention).
var searchServiceName = 'sprk-${customerId}-${environmentName}-search'

// App Insights: sprk-{customer}-{env}-insights (per design.md §7.1 naming convention).
var appInsightsName = 'sprk-${customerId}-${environmentName}-insights'

// Log Analytics workspace: sprk-{customer}-{env}-logs (per design.md §7.1 naming convention).
var logAnalyticsName = 'sprk-${customerId}-${environmentName}-logs'

// Document Intelligence: sprk-{customer}-{env}-docintel (per design.md §7.1 naming convention).
var docIntelligenceName = 'sprk-${customerId}-${environmentName}-docintel'

// Azure AI Content Safety: sprk-{customer}-{env}-contentsafety (task 246; also the custom subdomain).
var contentSafetyName = 'sprk-${customerId}-${environmentName}-contentsafety'

// eBilling file-store account (deployEbilling only): sprk{customer}{env}bill — a SEPARATE account from the stamp's
// main one, so its custom file-store role, soft delete and Defender scanning never touch the main account's containers.
// Lowercase, no hyphens, max 24 chars (sprk + 8 + 'staging' + 'bill' = 23).
var ebillingStorageAccountName = take(toLower(replace('${baseName}bill', '-', '')), 24)

// Rules job account (deployRulesJob only): sprk{customer}{env}rule. Its runs can name restricted rights, so it is
// neither the stamp's main account nor intake's. Same length limit as above.
var rulesStorageAccountName = take(toLower(replace('${baseName}rule', '-', '')), 24)
var rulesStorageSoftDeleteDays = 7

// Azure Content Understanding (deployEbilling only): sprk-{customer}-{env}-cu (also the custom subdomain).
var contentUnderstandingName = 'sprk-${customerId}-${environmentName}-cu'

// Azure Managed Redis: sprk-{customer}-{env}-redis (task 128b naming; Managed Redis since task 242).
var redisCacheName = 'sprk-${customerId}-${environmentName}-redis'

// Containers the stamp UAMI is granted Storage Blob Data Contributor on, each at container scope
// (owner 2026-10-21, ebilling-r1 re-plan Q5: no account-scope data role). Inventory in
// projects/ebilling-r1/notes/091-storage-provisioning.md §2: the BFF's only blob consumer today is
// SessionFileBlobStore (+ the H13 keyless probe), on SessionFileStore:ContainerName, default
// 'ai-chunks'. A new BFF blob consumer adds its container here, or its calls fail 403.
var bffBlobContainerNames = ['ai-chunks']

// The granted containers always exist, even if a caller overrides storageContainers without them.
var effectiveStorageContainers = union(storageContainers, bffBlobContainerNames)

// ============================================================================
// RESOURCE GROUP
// ============================================================================

resource rg 'Microsoft.Resources/resourceGroups@2023-07-01' = {
  name: resourceGroupName
  location: location
  tags: tags
}

// ============================================================================
// USER-ASSIGNED MANAGED IDENTITY (Phase C — customer-provisioning-orchestration-r1,
// task 127; module authored by task 028)
// ONE stable per-customer identity bound to BOTH the production App Service and
// its staging slot (below), so a slot-swap does not rotate downstream KV/Storage/
// Cosmos/Graph/Dataverse App-User grants (T5 structural fix). Declared before Key
// Vault + App Service per design.md §7.6 Deployment Order steps 2/4/9/14 — both
// consume `uami.outputs.principalId` / `uami.outputs.id` for RBAC + identity binding.
// ============================================================================

module uami 'modules/uami.bicep' = {
  scope: rg
  name: 'uami-${baseName}'
  params: {
    name: 'mi-spaarke-${customerId}-${environmentName}'
    location: location
    tags: tags
  }
}

// Ontology writer identity (task 266 / #2605, ontology FR-21). The BFF's SignalWriter and DecisionRecordWriter
// authenticate ONLY as this identity (Ontology__Writer__ManagedIdentityClientId, written by H4b from this module's
// clientId); without it they fail closed and no Signal or Decision Record is ever written on the stamp. It is a
// SEPARATE, least-privileged identity, never the stamp UAMI above (which is System Administrator in Dataverse):
// it holds no Azure role and no Graph role (H13 T3), and in Dataverse only what H7b S24 grants. Attached to the
// BFF site and its staging slot next to the stamp UAMI; keyVaultReferenceIdentity stays the stamp UAMI.
module uamiOntologyWriter 'modules/uami.bicep' = {
  scope: rg
  name: 'uami-ontology-writer-${baseName}'
  params: {
    name: 'mi-spaarke-${customerId}-${environmentName}-ontology-writer'
    location: location
    tags: tags
  }
}

// Intake engine Job identity (spaarke-intake-pipeline-r1). A SEPARATE, least-privileged identity, never the stamp
// UAMI above: the Job parses untrusted .docx from any intake sender, so a parser exploit must not inherit the BFF's
// Dataverse, Graph, Key Vault or namespace-wide Service Bus rights. It holds only what intake-engine-job.bicep and
// intake-staging-storage.bicep grant (its two queues, the staging container, AcrPull); no Graph role, no Dataverse
// application user. Not attached to the BFF. Deployed only with the engine.
module uamiIntakeEngine 'modules/uami.bicep' = if (deployIntakeEngine) {
  scope: rg
  name: 'uami-intake-engine-${baseName}'
  params: {
    name: 'mi-spaarke-${customerId}-${environmentName}-intake-engine'
    location: location
    tags: tags
  }
}

// Data onboarding job identity (spaarke-data-onboarding-r1 task 018, FR-29). A SEPARATE, least-privileged identity,
// never the stamp UAMI above (System Administrator in Dataverse, Graph roles, namespace-wide Service Bus, Key Vault):
// the job loads customer data in bulk, so it holds only what onboarding-job.bicep and
// onboarding-staging-storage.bicep grant (Storage Blob Data Contributor on the staging container, AcrPull). No Graph
// role, no Service Bus role; its Dataverse access is an application user made by task 021, not Azure RBAC. Not
// attached to the BFF. Deployed only with the job.
module uamiOnboardingJob 'modules/uami.bicep' = if (deployOnboardingJob) {
  scope: rg
  name: 'uami-onboarding-job-${baseName}'
  params: {
    name: 'mi-spaarke-${customerId}-${environmentName}-onboarding-job'
    location: location
    tags: tags
  }
}

// Rules job identity (spaarke-rules-engine-r1): its own, never the stamp UAMI. Everything it can reach is listed in
// modules/rules-job.bicep. Not attached to the BFF.
module uamiRulesJob 'modules/uami.bicep' = if (deployRulesJob) {
  scope: rg
  name: 'uami-rules-job-${baseName}'
  params: {
    name: 'mi-spaarke-${customerId}-${environmentName}-rules-job'
    location: location
    tags: tags
  }
}

// ============================================================================
// KEY VAULT (Deploy first - other resources store secrets here)
// ============================================================================

module keyVault 'modules/key-vault.bicep' = {
  scope: rg
  name: 'keyVault-${baseName}'
  params: {
    keyVaultName: keyVaultName
    location: location
    sku: keyVaultSku
    // T5 structural fix (task 127): grant Key Vault Secrets User to the stable
    // per-customer UAMI (uami.bicep, task 028) via key-vault.bicep's existing
    // `userAssignedIdentityPrincipalId` param (task 030 wiring point).
    userAssignedIdentityPrincipalId: uami.outputs.principalId
    // task 249 (D19, 2026-10-02): wire audit-log diagnostics to the stamp's OWN Log Analytics
    // workspace (`monitoring` module below) via key-vault.bicep's existing `logAnalyticsWorkspaceId`
    // param. It takes the workspace's ARM RESOURCE ID (`logAnalyticsId`) — NOT monitoring's
    // `logAnalyticsWorkspaceId` output, which is the workspace's customerId GUID and makes the
    // diagnostic setting fail at deploy time. The module already declares the diagnosticSettings resource (conditional on this being
    // non-empty); this caller simply never supplied it. Referencing `monitoring.outputs.*` here creates
    // an implicit dependency (keyVault after monitoring) regardless of declaration order — no cycle,
    // since monitoring does not reference keyVault.
    logAnalyticsWorkspaceId: monitoring.outputs.logAnalyticsId
    tags: tags
  }
}

// ============================================================================
// MONITORING (App Insights + Log Analytics) — Phase C — customer-provisioning-
// orchestration-r1, task 128b. Single module (modules/monitoring.bicep) emits
// BOTH the Log Analytics workspace AND the App Insights instance wired to it via
// `WorkspaceResourceId`. Per design.md §7.2 row 12 / §7.6 Deployment Order step 3
// -- placed immediately after Key Vault (closest available position to the
// documented early placement without reordering already-shipped modules). No
// UAMI RBAC param -- App Insights auth is connection-string/instrumentation-key
// based, not MI-based, so there is nothing to grant. No `retentionInDays`
// override passed -- module default (90) already matches design.md.
// ============================================================================

module monitoring 'modules/monitoring.bicep' = {
  scope: rg
  name: 'monitoring-${baseName}'
  params: {
    appInsightsName: appInsightsName
    logAnalyticsName: logAnalyticsName
    location: location
    tags: tags
  }
}

// ============================================================================
// STORAGE ACCOUNT (Temp files, document processing)
// ============================================================================

module storage 'modules/storage-account.bicep' = {
  scope: rg
  name: 'storage-${baseName}'
  params: {
    storageAccountName: storageAccountName
    location: location
    sku: storageSku
    containers: effectiveStorageContainers
    enableTestDocumentLifecycle: false
    // G-8 Batch 1 defect #13: grant the per-customer UAMI Storage Blob Data
    // Contributor (ba92f5b4-2d11-453d-a403-e96b0029c9fe). Same T5-stable UAMI
    // pattern as openAi/aiSearch/docIntelligence below. Owner 2026-10-21
    // (ebilling-r1 re-plan Q5): CONTAINER scope only, on bffBlobContainerNames —
    // never on the account.
    userAssignedIdentityPrincipalId: uami.outputs.principalId
    userAssignedIdentityContainerNames: bffBlobContainerNames
    // Keyless (owner D13, task 244): no shared-key access. Any caller uses the blob endpoint with an
    // identity — the stamp UAMI holds Storage Blob Data Contributor on its containers (above).
    disableSharedKeyAccess: true
    tags: tags
  }
}

// ============================================================================
// SERVICE BUS (Job queues for async processing)
// ============================================================================

module serviceBus 'modules/service-bus.bicep' = {
  scope: rg
  name: 'serviceBus-${baseName}'
  params: {
    serviceBusName: serviceBusName
    location: location
    sku: serviceBusSku
    queueNames: serviceBusQueues
    tags: tags
  }
}

// ============================================================================
// COSMOS DB (Per-customer AI platform state — Wave C2 prep, task 014)
// Per spec §5.3 + FR-04 + R11 + § MUST rules: Cosmos MUST be per-customer (BFF prereq —
// BFF will not start without it, R11). Unconditional invocation (no feature gate).
// (Wave C2's multi-stack plan is moot: this is the template H2a deploys for both models (D-12;
// Model 1 since task 228); task 225a retired stacks/model1-shared.bicep.)
// Redis is per-customer too (see the REDIS CACHE section below + the header note). It is
// grouped with the other supporting-infra resources after AI Search per §7.6.
// Database + containers + RBAC (Data Contributor for BFF MI) are owned by the module.
// ============================================================================

module cosmosDb 'modules/cosmos-db.bicep' = {
  scope: rg
  name: 'cosmos-${baseName}'
  params: {
    accountName: cosmosAccountName
    location: location
    databaseName: 'spaarke-ai'
    appServicePrincipalId: bffPrincipalId
    // G-8 Batch 1 defect #12: the UAMI is the BFF's actual runtime identity
    // (ADR-028 DefaultAzureCredential over UAMI). `bffPrincipalId` defaults ''
    // and H2a never passes it — without this grant the module's sqlRoleAssignment
    // never fires and the BFF 403s on every Cosmos data-plane call at runtime
    // (deploy stays green). Module grants Cosmos DB Built-in Data Contributor
    // (data-plane role 00000000-0000-0000-0000-000000000002) via sqlRoleAssignments.
    userAssignedIdentityPrincipalId: uami.outputs.principalId
    tags: tags
  }
}

// ============================================================================
// AZURE OPENAI (Phase C — customer-provisioning-orchestration-r1, task 128;
// module authored by task 046). Per design.md §7.2 row 9 / §7.6 Deployment
// Order step 10 — UAMI (task 127's `uami` module) granted Cognitive Services
// User RBAC (built-in role a97b65f3-24c7-4388-baec-2e87135dc908) via the
// module's existing `userAssignedIdentityPrincipalId` param. NO `deployments`
// override is passed — the module's own default array is the stamp set
// (task 247: DataZoneStandard gpt-4o 150, gpt-4o-mini → gpt-4.1-mini 200,
// text-embedding-3-large 350), mirrored by L2's PinnedModelCatalog and checked
// against this template by ArmTemplateInspectorTests. `openAiEndpoint` output name is
// LOAD-BEARING — ArmDeploymentRunner.MapOutputs (task 123) reads it exactly.
// ============================================================================

module openAi 'modules/openai.bicep' = {
  scope: rg
  name: 'openAi-${baseName}'
  params: {
    openAiName: openAiName
    location: openAiLocation
    sku: 'S0'
    userAssignedIdentityPrincipalId: uami.outputs.principalId
    tags: tags
  }
}

// ============================================================================
// AI SEARCH (Phase C — customer-provisioning-orchestration-r1, task 128;
// module authored by task 046). Per design.md §7.2 row 10 / §7.6 Deployment
// Order step 11 — UAMI granted Cognitive Services User RBAC per task 030
// POML constraint (c); see ai-search.bicep's own header note for the
// documented N1 caveat (role is functionally dormant on Microsoft.Search —
// not fixed here, honors the literal spec/design instruction as the module
// already does). Module defaults used for sku/replicaCount/partitionCount/
// semanticSearch — task 124's H2b completion notes confirm the real
// SearchIndexClientProvisioner authenticates via the UAMI-pinned
// TokenCredential (zero admin-key handling) and needs no infra shape beyond
// the service endpoint; index creation is H2b's job (SearchIndexClient via
// Deploy-AllIndexes.ps1's catalog), not this Bicep phase. `aiSearchEndpoint`
// output name is LOAD-BEARING — ArmDeploymentRunner.MapOutputs (task 123)
// reads it exactly.
// ============================================================================

module aiSearch 'modules/ai-search.bicep' = {
  scope: rg
  name: 'aiSearch-${baseName}'
  params: {
    searchServiceName: searchServiceName
    location: location
    userAssignedIdentityPrincipalId: uami.outputs.principalId
    tags: tags
  }
}

// ============================================================================
// DOCUMENT INTELLIGENCE (Phase C — customer-provisioning-orchestration-r1,
// task 128b; module authored by task 030). Per design.md §7.2 row 11 / §7.6
// Deployment Order step 12 -- placed immediately after AI Search (still before
// Membership Topic), grouping with the other AI resources per design.md §7.6's
// 10-11-12 (OpenAI -> AI Search -> DocIntel) adjacency. UAMI granted Cognitive
// Services User RBAC (built-in role a97b65f3-24c7-4388-baec-2e87135dc908) via
// the module's existing `userAssignedIdentityPrincipalId` param, same pattern
// task 128 wired for openai.bicep/ai-search.bicep. `docIntelligenceEndpoint`
// output name is LOAD-BEARING -- ArmDeploymentRunner.MapOutputs (task 123)
// reads it exactly. The module has no key output (T243: the BFF uses the stamp UAMI).
// ============================================================================

module docIntelligence 'modules/doc-intelligence.bicep' = {
  scope: rg
  name: 'docIntelligence-${baseName}'
  params: {
    docIntelligenceName: docIntelligenceName
    location: location
    sku: 'S0'
    userAssignedIdentityPrincipalId: uami.outputs.principalId
    tags: tags
  }
}

// ============================================================================
// AZURE AI CONTENT SAFETY (task 246, plan G26)
// The stamp's own safety perimeter for the BFF's Prompt Shield + groundedness checks. Before this,
// a stamp had no Content Safety resource and the BFF fell back to a hard-coded dev endpoint.
// Keyless like its siblings (owner D13): custom subdomain + local auth disabled; the UAMI holds
// Cognitive Services User via the module. `contentSafetyEndpoint` output name is LOAD-BEARING --
// ArmDeploymentRunner.MapOutputs reads it into InterStepState for H4b.
// ============================================================================

module contentSafety 'modules/content-safety.bicep' = {
  scope: rg
  name: 'contentSafety-${baseName}'
  params: {
    contentSafetyName: contentSafetyName
    location: contentSafetyLocation
    sku: 'S0'
    userAssignedIdentityPrincipalId: uami.outputs.principalId
    tags: tags
  }
}

// ============================================================================
// eBILLING (deployEbilling; closes #2232 per-stamp file store and #1915 / DEF-001 Content Understanding)
//
// File store: a NEW storage account (keyless, no containers of its own) and modules/ebilling-file-store.bicep over it
// — the eBilling containers, the custom role (Storage Blob Data Contributor + blobs/tags/read, assignable only in this
// RG) granted to the stamp UAMI once per container, blob soft delete 30 days, and Defender on-upload malware scanning on
// production stamps (EB-D-164: production must scan; dev/staging may not — H4b then writes
// Finance__FileStore__MalwareScanningEnabled=false so the BFF does not wait for a verdict that never comes).
// The storage module is passed the same soft-delete retention the file-store module writes on the same blob service.
//
// Content Understanding: modules/content-understanding.bicep (AIServices, keyless, gpt-5.2 + text-embedding-3-large).
// The stamp UAMI gets Content Understanding Reader; the L2 identity (Model 1 only) gets Contributor for H4b, which
// sets the model defaults and creates the analyzers over the data plane after this deployment.
// ============================================================================

var ebillingBlobSoftDeleteRetentionDays = 30

module ebillingStorage 'modules/storage-account.bicep' = if (deployEbilling) {
  scope: rg
  name: 'ebillingStorage-${baseName}'
  params: {
    storageAccountName: ebillingStorageAccountName
    location: location
    sku: storageSku
    containers: []
    enableTestDocumentLifecycle: false
    disableSharedKeyAccess: true
    blobSoftDeleteRetentionDays: ebillingBlobSoftDeleteRetentionDays
    tags: tags
  }
}

module ebillingFileStore 'modules/ebilling-file-store.bicep' = if (deployEbilling) {
  scope: rg
  name: 'ebillingFileStore-${baseName}'
  params: {
    storageAccountName: ebillingStorage!.outputs.storageAccountName
    principalId: uami.outputs.principalId
    enableMalwareScanning: environmentName == 'prod'
    blobSoftDeleteRetentionDays: ebillingBlobSoftDeleteRetentionDays
  }
}

module contentUnderstanding 'modules/content-understanding.bicep' = if (deployEbilling) {
  scope: rg
  name: 'contentUnderstanding-${baseName}'
  params: {
    contentUnderstandingName: contentUnderstandingName
    location: contentUnderstandingLocation
    userAssignedIdentityPrincipalId: uami.outputs.principalId
    controlPlaneUamiPrincipalId: controlPlaneUamiPrincipalId
    tags: tags
  }
}

// ============================================================================
// REDIS CACHE — Azure Managed Redis, Microsoft Entra only (task 242, owner D12/D13)
// Balanced_B0 with high availability by default; one database ('default', port 10000,
// OSSCluster, AllKeysLRU) with access keys DISABLED. The stamp UAMI is the only identity
// with a data-access policy: the BFF runs as the UAMI (ADR-028) and connects with
// Microsoft.Azure.StackExchangeRedis over RESP3 using `Redis__Endpoint` (host:10000, a
// plain app setting — not a secret). Public endpoint, matching Cosmos DB / OpenAI /
// AI Search in this file (no VNet module here).
// ============================================================================

module redisCache 'modules/redis.bicep' = {
  scope: rg
  name: 'redisCache-${baseName}'
  params: {
    redisName: redisCacheName
    location: location
    skuName: redisSkuName
    highAvailability: redisHighAvailability
    accessPolicyPrincipalIds: [
      uami.outputs.principalId
    ]
    tags: tags
  }
}

// ============================================================================
// MEMBERSHIP TOPIC (R3 Phase 2 — D3 / FR-2P2.3)
// Topic + subscription for membership-change events, with BFF MI Sender+Receiver RBAC.
// ============================================================================

module membershipTopic 'modules/membership-topic.bicep' = {
  scope: rg
  name: 'membershipTopic-${baseName}'
  params: {
    serviceBusNamespaceName: serviceBusName
    bffPrincipalId: bffPrincipalId
  }
  dependsOn: [
    serviceBus
  ]
}

// ============================================================================
// SIGNALR (OPTIONAL — per ADR-032 Null-Object Kill-Switch pattern)
// Per-customer Azure SignalR Service for the ADR-034 notifications spine.
//   - Feature-gated on `signalrEnabled` (default false). When false, NO SignalR
//     resource is deployed AND the BFF DI container resolves the Null-Object
//     variant (per ADR-032 P3 Fail-fast Null-Object).
//   - When true, provisions the resource + grants the stamp's BFF identity (the per-customer
//     UAMI, `uami.outputs.principalId` — task 249) the built-in "SignalR App Server" role.
//   - `signalrEnabled=true` in Bicep is the *caller-side* half of the switch; the
//     BFF-side half is the `Notifications:SignalRSpine:Enabled` config flag. Both
//     must be true for end-to-end realtime; either false = feature disabled with
//     no dangling resource + no client-side crash.
// ============================================================================

module signalr 'modules/signalr.bicep' = if (signalrEnabled) {
  scope: rg
  name: 'signalr-${baseName}'
  params: {
    signalrName: signalrName
    location: location
    signalrSku: signalrSku
    // task 249 (D19, 2026-10-02): the stamp's BFF runs AS the UAMI (ADR-028 — no separate "BFF
    // principal" exists; `bffPrincipalId` above defaults '' and H2a never passes it, so the role
    // assignment this module makes conditional on a non-empty principal never fired). Pass the stamp
    // UAMI's principalId — the same identity bffRuntimeRbac/cosmosDb/openAi/aiSearch already grant.
    // Key auth stays disabled (signalr.bicep's own `disableLocalAuth: true` default — unchanged).
    bffPrincipalId: uami.outputs.principalId
    tags: tags
  }
}

// ============================================================================
// APP SERVICE PLAN + APP SERVICE (BFF) + STAGING SLOT
// (Phase C — customer-provisioning-orchestration-r1, task 127; modules authored
// by tasks 029/028). UAMI-only identity (ADR-028 — no co-emitted SA-MI per the
// anti-pattern app-service.bicep's header eliminates) bound to BOTH the
// production App Service and its staging slot via the SAME
// `uami.outputs.id`, so a slot-swap does not rotate the effective identity
// (T5 structural fix). The modules also set `keyVaultReferenceIdentity` to the UAMI on both slots at creation
// (T186 L21 — H2a verifies T1 before H4 runs); H4's ArmAppServiceIdentityPatcher re-asserts it idempotently.
// Per design.md §7.6 Deployment Order steps 9 (plan) / 14 (App Service).
// ============================================================================

module appServicePlan 'modules/app-service-plan.bicep' = {
  scope: rg
  name: 'appServicePlan-${baseName}'
  params: {
    planName: 'sprk-${customerId}-${environmentName}-plan'
    location: location
    sku: appServiceSku
    os: 'Linux'
    tags: tags
  }
}

module bffApi 'modules/app-service.bicep' = {
  scope: rg
  name: 'bffApi-${baseName}'
  params: {
    appServiceName: 'sprk-${customerId}-${environmentName}-api'
    appServicePlanId: appServicePlan.outputs.planId
    location: location
    userAssignedIdentityResourceId: uami.outputs.id
    additionalUserAssignedIdentityResourceIds: [uamiOntologyWriter.outputs.id]
    // G-8 Batch 1 defect #14: this invocation previously passed ZERO appSettings
    // — the Model 2 BFF booted with no config and no AZURE_CLIENT_ID UAMI pin,
    // so DefaultAzureCredential could not resolve the UAMI and the H9 health
    // probe 404'd post-zip-deploy. Mirrored the (since retired, task 225a)
    // model1-shared.bicep sharedBffApi pattern, adapted per-customer:
    //   - KV references target the CUSTOMER vault using the CANONICAL secret
    //     names written by the kvSecrets module below (kv-secrets.generated.bicep
    //     / manifest.yaml) — NOT the legacy lowercase names the retired shared
    //     stack carried for Redis/ServiceBus/Storage.
    //   - Only secrets in this file's resolvable kvSecretValues set get KV refs. An
    //     unresolvable KV ref surfaces the literal @Microsoft.KeyVault(...) string as the
    //     setting value, which the BFF would then send as a key.
    //   - T226 (owner 2026-09-30): OpenAI, AI Search and Service Bus are reached with
    //     the stamp UAMI (ADR-028) - no key setting is emitted for them. The UAMI holds
    //     Cognitive Services User on OpenAI and Data Sender/Receiver + Index
    //     Data/Service Contributor on Service Bus + AI Search (bffRuntimeRbac below).
    //     H4b adds the MI selectors (ServiceBus__FullyQualifiedNamespace,
    //     AiSearch__ManagedIdentity__Enabled). Storage's connection string was unused
    //     by any BFF code and is not emitted. Since T244 (G16 closed) every one of these
    //     services has local/key auth DISABLED (Storage: shared key off), so the UAMI is
    //     the only way in — a key setting could not work even if one were emitted.
    //   - Document Intelligence is reached with the stamp UAMI too (T243, owner D13): the
    //     BFF uses managed identity when no DocumentIntelligence__DocIntelKey is set, and no
    //     stamp is given one. The module sets a custom subdomain (Entra needs it) and grants
    //     the UAMI Cognitive Services User. H4b emits DocumentIntelligence__Enabled=true
    //     (the BFF's AI master switch) and the endpoint.
    //   - KV references resolve with the UAMI set as keyVaultReferenceIdentity on both slots (Bicep, re-asserted
    //     by H4's ArmAppServiceIdentityPatcher) once
    //     the kvSecrets module has written real values. No ARM dependsOn needed:
    //     KV refs are runtime-resolved strings (and kvSecrets depends on THIS
    //     module for Communication-WebhookUrl — a dependsOn here would cycle).
    appSettings: {
      // Customer runtime identity (D-14 / unified-access-control-r2 task 123). customerId names this
      // whole resource group and everything in it; before this setting, no line of BFF code could read
      // it. D-12 established that tenantId is IDENTICAL for every Model 1 customer, so tenant-keyed
      // controls separate Entra tenants rather than customers — this is the runtime handle on the
      // boundary the infrastructure already draws.
      //
      // The BFF can also DERIVE this from WEBSITE_RESOURCE_GROUP (which App Service sets automatically
      // and which is literally rg-spaarke-{customerId}-{env}), so an older stamp without this setting
      // still works. Emitting it explicitly is nonetheless correct: the derived path logs a WARNING by
      // design, because a stamp running on the fallback forever is a stamp whose settings were never
      // finished. Absent BOTH, the BFF refuses to start rather than defaulting to a shared value.
      Customer__Id: customerId

      // UAMI pin — DefaultAzureCredential resolves this client ID (ADR-028 / T5).
      AZURE_CLIENT_ID: uami.outputs.clientId
      ManagedIdentity__ClientId: uami.outputs.clientId

      // Redis (per-customer Azure Managed Redis, Entra only — task 242). The BFF authenticates
      // with the UAMI (ManagedIdentity__ClientId above); there is no Redis key or connection
      // string. H4b writes the same Redis__Endpoint value (per_env_settings, from H2a's output).
      Redis__Enabled: 'true'
      Redis__Endpoint: redisCache.outputs.redisEndpoint
      Redis__InstanceName: 'spaarke:' // Prefix for key isolation

      // AI Services — endpoints direct from sibling-module outputs; auth is the stamp
      // UAMI for OpenAI and AI Search (see header note above).
      OPENAI_ENDPOINT: openAi.outputs.openAiEndpoint
      AI_SEARCH_ENDPOINT: aiSearch.outputs.searchServiceEndpoint

      // Document Intelligence (per-customer, task 128b)
      DOC_INTELLIGENCE_ENDPOINT: docIntelligence.outputs.docIntelligenceEndpoint

      // Content Safety (per-customer, task 246). The BFF refuses to start outside Development/Testing
      // without this setting; it authenticates with the UAMI (H4b also sets
      // AiSafety__ContentSafety__ManagedIdentity__Enabled=true and re-applies this endpoint from H2a's output).
      AiSafety__ContentSafety__Endpoint: contentSafety.outputs.contentSafetyEndpoint

      // Monitoring (per-customer App Insights, task 128b)
      APPLICATIONINSIGHTS_CONNECTION_STRING: monitoring.outputs.connectionString
      ApplicationInsightsAgent_EXTENSION_VERSION: '~3'

      // T186 L48: on an S1 plan (the default before P1v3) the BFF needed ~220 s from container start to listening (live, ACME);
      // App Service's default startup limit is 230 s, so a slot deploy failed the startup probe. Non-sticky, so H9
      // gives the staging slot the same value (L46).
      WEBSITES_CONTAINER_START_TIME_LIMIT: '600'
    }
    existingAppSettings: existingAppSettings
    tags: tags
  }
}

module bffApiSlot 'modules/app-service-slot.bicep' = {
  scope: rg
  name: 'bffApiSlot-${baseName}'
  params: {
    appServiceName: bffApi.outputs.appServiceName
    slotName: 'staging'
    location: location
    appServicePlanId: appServicePlan.outputs.planId
    userAssignedIdentityResourceId: uami.outputs.id
    additionalUserAssignedIdentityResourceIds: [uamiOntologyWriter.outputs.id]
    tags: tags
  }
}

// ============================================================================
// ALERT E-MAILS — an action group, an outside test of the API and the alert rules of this stamp
// (owner decision 2026-12-29; about 25 USD a month). Deployed whenever there is an address to mail.
// The names are passed as strings, not as outputs, so that an upgrade preview can work out every scope.
// ============================================================================

module customerAlerts 'modules/customer-alerts.bicep' = if (!empty(alertEmailAddresses)) {
  scope: rg
  name: 'customerAlerts-${baseName}'
  params: {
    alertNamePrefix: 'sprk-${customerId}-${environmentName}'
    location: location
    emailAddresses: alertEmailAddresses
    appInsightsName: appInsightsName
    appServiceName: 'sprk-${customerId}-${environmentName}-api'
    serviceBusName: serviceBusName
    tags: tags
  }
  dependsOn: [
    monitoring
    bffApi
    serviceBus
  ]
}

// ============================================================================
// L2 CONTROL-PLANE UAMI -- Website Contributor on the per-customer BFF App
// Service (customer-provisioning-orchestration-r1 task 203b, punch list row A21
// / task 201 "Deferred #1"). Enables H4b Kudu docker-log fetch + H9 zip-deploy
// from the L2 Worker. Plus Search Service Contributor + Search Index Data
// Contributor on the stamp AI Search service for H2b (task 244, G16 -- the
// service has local auth disabled). Split into modules/customer-l2-bff-rbac.bicep because
// this stack (targetScope='subscription') cannot inline RG-scoped role
// assignments (BCP139) -- same pattern as modules/bff-runtime-rbac.bicep.
// ============================================================================

module customerL2BffRbac 'modules/customer-l2-bff-rbac.bicep' = {
  scope: rg
  name: 'l2-bff-rbac-${baseName}'
  params: {
    controlPlaneUamiPrincipalId: controlPlaneUamiPrincipalId
    // Implicit dependency on bffApi via bffApi.outputs.appServiceName -- no
    // explicit dependsOn needed (BCP linter rule no-unnecessary-dependson).
    bffAppServiceName: bffApi.outputs.appServiceName
    searchServiceName: aiSearch.outputs.searchServiceName
  }
}

// ============================================================================
// BFF RUNTIME UAMI -- MI-ONLY RBAC on per-customer Service Bus + AI Search
// (auth-v4 PROVISIONING-CHANGE-REQUEST §10.1 Δ1 + Δ2 + §10.3; punch rows
//  A36 + A37)
//
// Grants the per-customer BFF runtime UAMI (uami) the four data-plane role
// assignments required by the auth-v4 §10.2 live contract on the per-customer
// stamp's Service Bus namespace + AI Search service:
//   A36 Service Bus:  Data Sender + Data Receiver
//   A37 AI Search:    Index Data Contributor + Service Contributor
//
// Same BCP139 forcing-function as customerL2BffRbac above; invoked with
// `scope: rg`. Different principal from A20 (Model 1 L2 UAMI grants) --
// this is the per-customer BFF's own runtime identity, not the L2 provisioning
// UAMI.
// ============================================================================

module bffRuntimeRbac 'modules/bff-runtime-rbac.bicep' = {
  scope: rg
  name: 'bff-runtime-rbac-${baseName}'
  params: {
    bffUamiPrincipalId: uami.outputs.principalId
    serviceBusNamespaceName: serviceBus.outputs.serviceBusName
    searchServiceName: aiSearch.outputs.searchServiceName
  }
}

// NOTE (2026-08-25, A37 dispatch reconciling A36 concurrent-add):
//   A36's agent landed after A37 and added a REDUNDANT second invocation of
//   the SAME module here (`bffRuntimeSbRbac`) with the SAME deployment name
//   (`bff-runtime-rbac-${baseName}`) as `bffRuntimeRbac` above -- would have
//   ARM-errored at deploy time on duplicate deployment name + was also missing
//   the required `searchServiceName` param. The single invocation above
//   already binds A36 SB roles + A37 Search roles together
//   (bff-runtime-rbac.bicep is comprehensive by design per the coordination
//   instruction in the A37 dispatch). A36's block deleted here; A36 role
//   coverage preserved unchanged.

// ============================================================================
// INTAKE ENGINE (spaarke-intake-pipeline-r1 task 002, FR-01; ADR-052, ADR-004 A2)
// The NDA redline engines run as an event-triggered Container Apps Job. The Job runs as its own identity
// (uamiIntakeEngine above, never the stamp UAMI), is triggered by a KEDA Service Bus scaler on
// `intake-engine-requests`, reads and writes the stamp-private `intake-staging` container (7-day lifecycle)
// and sends its completion Job Contract to `intake-engine-completions` (both queues created by the module
// with maxDeliveryCount 5). It has no send right on any BFF queue. The BFF (stamp UAMI) dispatches to the
// request queue and consumes the completion queue. Gated on deployIntakeEngine (default false): nothing here
// deploys until it is true.
// ============================================================================

module intakeStagingStorage 'modules/intake-staging-storage.bicep' = if (deployIntakeEngine) {
  scope: rg
  name: 'intake-staging-${baseName}'
  params: {
    storageAccountName: storage.outputs.storageAccountName
    jobPrincipalId: uamiIntakeEngine!.outputs.principalId
    bffPrincipalId: uami.outputs.principalId
  }
}

module intakeEngineJob 'modules/intake-engine-job.bicep' = if (deployIntakeEngine) {
  scope: rg
  name: 'intake-engine-${baseName}'
  params: {
    environmentName: 'sprk-${customerId}-${environmentName}-cae'
    jobName: 'sprk-${customerId}-${environmentName}-intake-job'
    location: location
    logAnalyticsWorkspaceId: monitoring.outputs.logAnalyticsId
    serviceBusNamespaceName: serviceBus.outputs.serviceBusName
    identityResourceId: uamiIntakeEngine!.outputs.id
    identityPrincipalId: uamiIntakeEngine!.outputs.principalId
    identityClientId: uamiIntakeEngine!.outputs.clientId
    bffPrincipalId: uami.outputs.principalId
    registryLoginServer: intakeEngineRegistryLoginServer
    registryName: intakeEngineRegistryName
    grantAcrPull: intakeEngineGrantAcrPull
    image: intakeEngineImage
    stagingStorageAccountName: storage.outputs.storageAccountName
    stagingContainerName: intakeStagingStorage!.outputs.containerName
    // Same source and value the BFF gets as its APPLICATIONINSIGHTS_CONNECTION_STRING app setting.
    appInsightsConnectionString: monitoring.outputs.connectionString
    tags: tags
  }
}

// ============================================================================
// DATA ONBOARDING JOB (spaarke-data-onboarding-r1 task 018, FR-29 / FR-25 / NFR-07; ADR-052)
// The onboarding stages run as a MANUALLY triggered Container Apps Job (the operator starts each stage; no scale
// rule; the module also creates the `onboarding-batch-signals` queue, task 063). It runs as its own identity (uamiOnboardingJob above, never the stamp UAMI), reads and writes the
// stamp-private `onboarding-staging` container in the stamp storage account (one Storage Blob Data Contributor grant,
// container scope, that identity only; plus a read-only Reader grant to the stamp UAMI for the approve report read) and reaches Dataverse as an application user (task 021). It has its own
// managed environment, separate from the intake job's, so neither can block the other. The stamp UAMI (the BFF) gets a
// custom role on that one Job: start it and read its state (task 047; actions in the module). Gated on deployOnboardingJob
// (default false): nothing here deploys until it is true. An empty onboardingJobImage deploys the identity,
// environment and staging container but no Job and no job start role.
// ============================================================================

module onboardingStagingStorage 'modules/onboarding-staging-storage.bicep' = if (deployOnboardingJob) {
  scope: rg
  name: 'onboarding-staging-${baseName}'
  params: {
    storageAccountName: storage.outputs.storageAccountName
    jobPrincipalId: uamiOnboardingJob!.outputs.principalId
    bffPrincipalId: uami.outputs.principalId
  }
}

module onboardingJob 'modules/onboarding-job.bicep' = if (deployOnboardingJob) {
  scope: rg
  name: 'onboarding-job-${baseName}'
  params: {
    environmentName: 'sprk-${customerId}-${environmentName}-onb-cae'
    jobName: 'sprk-${customerId}-${environmentName}-onb-job'
    location: location
    logAnalyticsWorkspaceId: monitoring.outputs.logAnalyticsId
    identityResourceId: uamiOnboardingJob!.outputs.id
    identityPrincipalId: uamiOnboardingJob!.outputs.principalId
    identityClientId: uamiOnboardingJob!.outputs.clientId
    registryLoginServer: onboardingJobRegistryLoginServer
    registryName: onboardingJobRegistryName
    grantAcrPull: onboardingJobGrantAcrPull
    image: onboardingJobImage
    stagingStorageAccountName: storage.outputs.storageAccountName
    stagingContainerName: onboardingStagingStorage!.outputs.containerName
    dataverseServiceUrl: onboardingDataverseServiceUrl
    // Task 063: the signal queue is created on the stamp namespace; Data Sender at queue scope for the job
    // identity (above) and the BFF identity (the stamp UAMI, as for intakeEngineJob).
    serviceBusNamespaceName: serviceBus.outputs.serviceBusName
    // Also the one principal of the job start role (task 047): the BFF starts each stage for a recorded person.
    bffPrincipalId: uami.outputs.principalId
    // Same source and value the BFF gets as its APPLICATIONINSIGHTS_CONNECTION_STRING app setting.
    appInsightsConnectionString: monitoring.outputs.connectionString
    tags: tags
  }
}

// ============================================================================
// RULES JOB (spaarke-rules-engine-r1 piece 414b, D-DK-19, ADR-052)
// Impact previews and docket builds run here, outside the BFF. Off by default.
// ============================================================================

module rulesStorage 'modules/storage-account.bicep' = if (deployRulesJob) {
  scope: rg
  name: 'rulesStorage-${baseName}'
  params: {
    storageAccountName: rulesStorageAccountName
    location: location
    sku: storageSku
    containers: []
    enableTestDocumentLifecycle: false
    disableSharedKeyAccess: true
    blobSoftDeleteRetentionDays: rulesStorageSoftDeleteDays
    tags: tags
  }
}

module rulesRunStorage 'modules/rules-run-storage.bicep' = if (deployRulesJob) {
  scope: rg
  name: 'rulesRunStorage-${baseName}'
  params: {
    storageAccountName: rulesStorage!.outputs.storageAccountName
    softDeleteDays: rulesStorageSoftDeleteDays
    jobPrincipalId: uamiRulesJob!.outputs.principalId
    bffPrincipalId: uami.outputs.principalId
    logAnalyticsWorkspaceId: monitoring.outputs.logAnalyticsId
  }
}

module rulesJob 'modules/rules-job.bicep' = if (deployRulesJob) {
  scope: rg
  name: 'rules-job-${baseName}'
  params: {
    environmentName: 'sprk-${customerId}-${environmentName}-rules-cae'
    jobName: 'sprk-${customerId}-${environmentName}-rules-job'
    location: location
    logAnalyticsWorkspaceId: monitoring.outputs.logAnalyticsId
    serviceBusNamespaceName: serviceBus.outputs.serviceBusName
    identityResourceId: uamiRulesJob!.outputs.id
    identityPrincipalId: uamiRulesJob!.outputs.principalId
    identityClientId: uamiRulesJob!.outputs.clientId
    bffPrincipalId: uami.outputs.principalId
    registryLoginServer: rulesJobRegistryLoginServer
    image: rulesJobImage
    runsContainerUrl: rulesRunStorage!.outputs.containerUrl
    tags: tags
  }
}

// ============================================================================
// KEY VAULT SECRETS (canonical secret catalog) — Phase C — customer-provisioning-
// orchestration-r1, task 129. Invokes scripts/canonical-secret-catalog/generated/
// kv-secrets.generated.bicep (task 084 -- DO NOT EDIT BY HAND; generated from
// scripts/canonical-secret-catalog/manifest.yaml) to WRITE REAL VALUES onto the
// customer Key Vault for every canonical secret this Bicep composition can
// genuinely resolve from its own sibling-module outputs. Per task-126-deviations.md
// Deviation #3: H4's SecretClientKvWriter checks secret EXISTENCE on the vault
// (not ARM deployment outputs) for FromBicepOutput entries -- this module call is
// therefore the actual value-writer H4 depends on to no-op/succeed on these
// entries instead of failing QuarantineRequired on a fresh customer.
//
// Resolvable (5) -- direct sibling-module output references:
//   AiSearch-Endpoint, AppInsights-ConnectionString, AzureOpenAI-Endpoint,
//   Communication-WebhookUrl, DocumentIntelligence-Endpoint
//
// REMOVED FROM THE PROCESS (T226, owner 2026-09-30) -- the BFF reaches these services
// with the stamp UAMI, so no key is written to the vault for them:
//   AiSearch--AdminKey, ServiceBus-ConnectionString, AzureOpenAI-ApiKey;
//   Storage-ConnectionString (no BFF reader at all); DocumentIntelligence-ApiKey (T243);
//   Redis-ConnectionString (T242: Azure Managed Redis with access keys disabled — the BFF
//     connects with the UAMI using the plain Redis__Endpoint app setting).
//
// Deliberately OMITTED (2) -- never fabricated; each has a documented reason +
// recommended resolution path (honest-signal discipline, root CLAUDE.md §6.5):
//   (No SPE secrets remain. T227c / G18: SPE-DefaultContainerId and
//    SPE-CommunicationArchiveContainerId left the catalog — the customer's container is
//    created at runtime by H8 and reaches the BFF as plain app settings H4b writes from
//    H8's output. T227e: SPE-ContainerTypeId left too — nothing read it; the BFF reads
//    the container type as the plain H4b setting SharePointEmbedded__ContainerTypeId.)
//   BFF-API-ClientId, BFF-API-Audience
//     -> H3 creates the per-customer BFF app-registration at RUNTIME and writes
//        ClientId/Audience to this vault itself (manifest value_source
//        `written-by-h3`, task 245a; H4 skips them). No Bicep resource produces
//        these values; this composition correctly has nothing to contribute.
//   RunContextContractTests rule (g) checks this map against the manifest's
//   from-bicep-output entries in both directions.
// ============================================================================

var kvSecretValues = {
  'AiSearch-Endpoint': aiSearch.outputs.searchServiceEndpoint
  'AppInsights-ConnectionString': monitoring.outputs.connectionString
  'AzureOpenAI-Endpoint': openAi.outputs.openAiEndpoint
  'Communication-WebhookUrl': '${bffApi.outputs.appServiceUrl}/api/communications/incoming-webhook'
  'DocumentIntelligence-Endpoint': docIntelligence.outputs.docIntelligenceEndpoint
}

module kvSecrets '../../scripts/canonical-secret-catalog/generated/kv-secrets.generated.bicep' = {
  scope: rg
  name: 'kvSecrets-${baseName}'
  params: {
    keyVaultName: keyVaultName
    secretValues: kvSecretValues
  }
  dependsOn: [
    keyVault
  ]
}

// ============================================================================
// OUTPUTS
// ============================================================================

// --- Resource identifiers ---
output resourceGroupName string = rg.name
output customerId string = customerId
output location string = location

// --- Key Vault ---
output keyVaultName string = keyVault.outputs.keyVaultName
output keyVaultUri string = keyVault.outputs.keyVaultUri
output keyVaultId string = keyVault.outputs.keyVaultId

// --- Storage Account ---
output storageAccountName string = storage.outputs.storageAccountName
output storagePrimaryEndpoint string = storage.outputs.primaryEndpoint
// No storage connection-string output (task 244): shared-key access is disabled.

// --- Service Bus ---
output serviceBusName string = serviceBus.outputs.serviceBusName
output serviceBusEndpoint string = serviceBus.outputs.serviceBusEndpoint
// No Service Bus connection-string output (task 244): local (SAS) auth is disabled.

// --- Cosmos DB (task 014 Wave C2 prep — per-customer AI platform state) ---
output cosmosAccountName string = cosmosDb.outputs.accountName
output cosmosAccountId string = cosmosDb.outputs.accountId
output cosmosAccountEndpoint string = cosmosDb.outputs.accountEndpoint
output cosmosDatabaseName string = cosmosDb.outputs.databaseName

// --- Azure OpenAI (task 128 / Phase C). Output name is LOAD-BEARING:
// ArmDeploymentRunner.MapOutputs (task 123) reads this exact name to populate
// BicepDeployOutputs.OpenAiEndpoint. There is no key: local auth is disabled
// (task 244) and the stamp BFF uses its UAMI. ---
output openAiEndpoint string = openAi.outputs.openAiEndpoint

// --- AI Search (task 128 / Phase C). Output name is LOAD-BEARING:
// ArmDeploymentRunner.MapOutputs (task 123) reads this exact name to populate
// BicepDeployOutputs.AiSearchEndpoint. There is no key: local auth is disabled
// (task 244); the BFF UAMI and the L2 UAMI hold Search roles. ---
output aiSearchEndpoint string = aiSearch.outputs.searchServiceEndpoint

// --- Document Intelligence (task 128b / Phase C). Output name is LOAD-BEARING:
// ArmDeploymentRunner.MapOutputs (task 123) reads this exact name to populate
// BicepDeployOutputs.DocIntelligenceEndpoint. There is no key output: the stamp BFF
// reaches Document Intelligence with its UAMI (T243). ---
output docIntelligenceEndpoint string = docIntelligence.outputs.docIntelligenceEndpoint
output docIntelligenceName string = docIntelligence.outputs.docIntelligenceName

// --- Azure AI Content Safety (task 246). Output name is LOAD-BEARING: ArmDeploymentRunner.MapOutputs
// reads it into BicepDeployOutputs.ContentSafetyEndpoint -> InterStepState -> H4b's
// AiSafety__ContentSafety__Endpoint. No key output: local auth is disabled. ---
output contentSafetyEndpoint string = contentSafety.outputs.contentSafetyEndpoint
output contentSafetyName string = contentSafety.outputs.contentSafetyName

// --- eBilling (deployEbilling) — always declared, empty when off. ArmDeploymentRunner.MapOutputs reads them into
// BicepDeployOutputs -> InterStepState (H4b's Finance__FileStore__BlobEndpoint / ContentUnderstanding__Endpoint and
// H4b's Content Understanding data-plane step). No key output: both resources are keyless. ---
output ebillingDeployed bool = deployEbilling
output ebillingFileStoreBlobEndpoint string = ebillingFileStore.?outputs.blobEndpoint ?? ''
output contentUnderstandingEndpoint string = contentUnderstanding.?outputs.contentUnderstandingEndpoint ?? ''
output contentUnderstandingName string = contentUnderstanding.?outputs.contentUnderstandingName ?? ''

// --- Monitoring: App Insights + Log Analytics (task 128b / Phase C). Raw
// `connectionString`/`instrumentationKey` are intentionally NOT echoed here —
// flows through a future kv-secrets wiring task instead (task 129 territory). ---
output appInsightsName string = monitoring.outputs.appInsightsName
output appInsightsId string = monitoring.outputs.appInsightsId
output logAnalyticsName string = monitoring.outputs.logAnalyticsName
output logAnalyticsWorkspaceId string = monitoring.outputs.logAnalyticsWorkspaceId

// --- Azure Managed Redis (task 242). Output name `redisEndpoint` is LOAD-BEARING:
// ArmDeploymentRunner.MapOutputs reads it into BicepDeployOutputs.RedisEndpoint → InterStepState →
// H4b's Redis__Endpoint. Not a secret (host:port); the cache has no keys. ---
output redisName string = redisCache.outputs.redisName
output redisHostName string = redisCache.outputs.redisHostName
output redisPort int = redisCache.outputs.redisPort
output redisEndpoint string = redisCache.outputs.redisEndpoint

// --- Membership topic (R3 Phase 2) ---
output membershipTopicName string = membershipTopic.outputs.topicName
output membershipReconSubscriptionName string = membershipTopic.outputs.subscriptionName

// --- SignalR (optional; task 027 / ADR-032 / ADR-034) — populated only when signalrEnabled=true ---
// Uses Bicep null-safe access + coalesce to satisfy BCP318 on conditional module outputs.
output signalrEnabled bool = signalrEnabled
output signalrResourceId string = signalr.?outputs.signalrId ?? ''
output signalrHostName string = signalr.?outputs.signalrHostName ?? ''
output signalrSkuDeployed string = signalr.?outputs.signalrSku ?? ''

// --- User-Assigned Managed Identity (task 127 / Phase C) — real values, not a pass-through.
// Output names are LOAD-BEARING: ArmDeploymentRunner.MapOutputs (task 123) reads these exact
// names to populate BicepDeployOutputs.UserAssignedIdentity{ResourceId,ObjectId,ClientId}. ---
output userAssignedIdentityResourceId string = uami.outputs.id
output userAssignedIdentityObjectId string = uami.outputs.principalId
output userAssignedIdentityClientId string = uami.outputs.clientId

// Ontology writer UAMI (task 266 / #2605). H2a captures the client id; H4b writes it to both slots.
output ontologyWriterIdentityResourceId string = uamiOntologyWriter.outputs.id
output ontologyWriterIdentityObjectId string = uamiOntologyWriter.outputs.principalId
output ontologyWriterIdentityClientId string = uamiOntologyWriter.outputs.clientId

// --- App Service (BFF) — task 127 / Phase C. Output names are LOAD-BEARING: ArmDeploymentRunner.MapOutputs
// (task 123) reads these exact names to populate BicepDeployOutputs.AppServiceName / AppServiceStagingSlotName. ---
output appServiceName string = bffApi.outputs.appServiceName
output appServiceStagingSlotName string = bffApiSlot.outputs.slotName

// --- Intake engine (task 002). Empty strings when deployIntakeEngine is false. ---
output intakeEngineDeployed bool = deployIntakeEngine
output intakeEngineJobName string = intakeEngineJob.?outputs.jobName ?? ''
output intakeEngineEnvironmentName string = intakeEngineJob.?outputs.environmentName ?? ''
output intakeEngineRequestQueueName string = intakeEngineJob.?outputs.requestQueueName ?? ''
output intakeEngineCompletionQueueName string = intakeEngineJob.?outputs.completionQueueName ?? ''
// The platform-registry AcrPull grant (intakeEngineGrantAcrPull=false) is made on this principal.
output intakeEngineIdentityObjectId string = uamiIntakeEngine.?outputs.principalId ?? ''
output intakeEngineIdentityClientId string = uamiIntakeEngine.?outputs.clientId ?? ''
output intakeStagingContainerName string = intakeStagingStorage.?outputs.containerName ?? ''

// --- Data onboarding job (task 018). Empty strings when deployOnboardingJob is false. ---
// ARM allows 64 outputs per template and this one had 60. Only the two identity ids are emitted (agreed with
// customer-provisioning-orchestration-r1, 2026-12-08, to keep headroom). Not emitted, because they are fixed by
// convention: the environment name `sprk-{customerId}-{environmentName}-onb-cae`, the job name
// `sprk-{customerId}-{environmentName}-onb-job` (created only with onboardingJobImage), and the staging container
// `onboarding-staging` (passed to the job as Onboarding__StagingContainer). No `onboardingJobDeployed` flag: an
// empty identity id says it.
// The platform-registry AcrPull grant (onboardingJobGrantAcrPull=false) is made on this principal; the client id
// is the application user's application id in Dataverse (task 021).
output onboardingJobIdentityObjectId string = uamiOnboardingJob.?outputs.principalId ?? ''
output onboardingJobIdentityClientId string = uamiOnboardingJob.?outputs.clientId ?? ''

// --- Rules job (414b). Empty strings when deployRulesJob is false. ---
output rulesJobName string = rulesJob.?outputs.jobName ?? ''
output rulesJobRequestQueueName string = rulesJob.?outputs.requestQueueName ?? ''
output rulesJobCompletionQueueName string = rulesJob.?outputs.completionQueueName ?? ''
output rulesJobRunsContainerUrl string = rulesRunStorage.?outputs.containerUrl ?? ''
// Provisioning grants this principal AcrPull on the platform registry.
output rulesJobIdentityObjectId string = uamiRulesJob.?outputs.principalId ?? ''
