// infrastructure/bicep/modules/onboarding-job.bicep
//
// DATA ONBOARDING JOB -- a Container Apps managed environment plus ONE manually triggered Container Apps Job that
// runs the data-onboarding stages (spaarke-data-onboarding-r1 task 018, FR-29; design sections 9.1, 9.2 and 9.4;
// ADR-052 "Container Apps Jobs"). Copied from intake-engine-job.bicep with the differences listed below.
//
// HOW IT RUNS
//   The operator starts each stage on purpose (design 9.1): the control surface starts ONE execution of this Job
//   with `--stage {name} --batch {guid}` as the container arguments (the contract of
//   src/server/services/Sprk.Onboarding.Job). There is no queue trigger and no scale rule: a Manual trigger runs only
//   when someone starts it. A stage can run for hours (NFR-01), so `replicaTimeoutSeconds` defaults to 12 hours.
//   `replicaRetryLimit` is 0: a failed stage is re-run by the operator after reading its result, never by the
//   platform (a platform retry would repeat a partly applied load).
//
// DIFFERENCES FROM intake-engine-job.bicep
//   - triggerType Manual (manualTriggerConfig), not Event: no KEDA scale rule, no scaler identity.
//   - ONE Service Bus queue, `onboarding-batch-signals` (task 063), on the stamp's existing namespace, and exactly
//     two QUEUE-scope Azure Service Bus Data Sender grants on it (see "IDENTITY"). The Job does not consume a queue:
//     the queue is the ids-only signal channel to the rules engine (ImportBatchSignalContract), so there is still no
//     scale rule and no Receiver grant here.
//   - Long replica timeout (43200 s default) instead of 600 s; larger default CPU and memory.
//   - The BFF principal gets TWO grants here: Data Sender on the signal queue (it sends the Released signal, task 063)
//     and a custom start-and-read role on this ONE Job (task 047). Task 018 gave the BFF nothing, because the operator
//     started the Job from Azure; the BFF route now starts each stage for a recorded person (see "WHY THE BFF MAY
//     START THIS JOB").
//   - Dataverse access comes from the job identity's application user in the stamp's Dataverse environment
//     (task 021), NOT from Azure RBAC; nothing in this module grants Dataverse access.
//
// IDENTITY (ADR-028) -- NO KEYS ANYWHERE
//   The Job runs as its OWN user-assigned managed identity (customer.bicep `uamiOnboardingJob`, passed in), never
//   the stamp UAMI (the BFF's identity: System Administrator in Dataverse, Graph roles, namespace-wide Service
//   Bus, Key Vault, Search, OpenAI). The identity is the Job's whole Azure access:
//   - Storage Blob Data Contributor on the staging container      (onboarding-staging-storage.bicep)
//   - AcrPull on the registry                                     (optional grant, see registry note below)
//   - Azure Service Bus Data Sender on the signal queue           (queue scope; sends Loaded and RolledBack)
//   BFF identity (`bffPrincipalId`, the stamp UAMI):
//   - Azure Service Bus Data Sender on the signal queue           (queue scope; sends Released)
//   - Spaarke Onboarding Job Start, a custom role                 (Job scope; starts the Job and reads its state)
//   Both Sender grants are at QUEUE scope, never the namespace: Sender is per queue, not per message type. No Receiver
//   grant: the consumer of this queue is the rules engine, which grants itself. The stamp UAMI also holds
//   namespace-wide Sender + Receiver (bff-runtime-rbac.bicep); the BFF grant here makes the dependency explicit and
//   survives narrowing that role.
//   The registry pull uses the identity, and the container reaches blob storage and Dataverse with it
//   (ManagedIdentityCredential + AZURE_CLIENT_ID). No listKeys(), no SAS, no connection string, no secret output
//   (CustomerStampKeylessTemplateTests). The managed environment sends logs to Log Analytics through a diagnostic
//   setting (destination azure-monitor), NOT the `customerId` + shared-key pair that
//   appLogsConfiguration.logAnalyticsConfiguration takes -- that pair needs a listKeys() call.
//   Exception, deliberate and not a credential: APPLICATIONINSIGHTS_CONNECTION_STRING, the same value the BFF
//   receives as an app setting (customer.bicep, monitoring.outputs.connectionString). It is held as a Job secret
//   and read with secretRef, as the intake module does.
//
// WHY THE BFF MAY START THIS JOB (task 047, owner D-ON-23 section 5; unified-access-control-r2 conditions 2026-12-08)
//   The BFF route (task 042) records the person first, then starts one execution. An Azure start alone would record
//   only an Azure identity. The role below is exactly three actions, listed one by one: start the Job, read the Job,
//   read its execution history. No wildcard, no data action, no stop (there is no cancel route in R1). No built-in role
//   is this narrow, and no Contributor-family role may be granted on the Job.
//   Microsoft.App/jobs/start/action also covers a start that carries its own execution template, which replaces the
//   Job's template for that run. The BFF therefore sends the Job's current template (jobs/read) and changes only the
//   container arguments. Grant the role to no other principal: starting the Job means running as the Job.
//   Scope: the Job resource, never the environment, the resource group or the subscription. The role and its assignment
//   deploy only with the Job (`image` set). CustomerStampKeylessTemplateTests ("onboarding-job-start") pins the
//   actions, the scope and the principal. Sources: projects/spaarke-data-onboarding-r1/notes/047-job-start-role.md.
//
// ENVIRONMENT VARIABLES (what Sprk.Onboarding.Job reads; ASP.NET Core maps `__` to `:`)
//   AZURE_CLIENT_ID                          the job identity's client id (OnboardingJobOptions.ManagedIdentityClientId)
//   Dataverse__ServiceUrl                    the stamp's Dataverse environment URL (set only when a value is passed)
//   Dataverse__EnableAffinityCookie=false    task 014: no server affinity for bulk calls
//   Onboarding__StageTimeoutMinutes          hard cap on one stage, kept below the replica timeout
//   Onboarding__StagingBlobEndpoint          https://{account}.blob.{suffix}  (read by the staging tasks)
//   Onboarding__StagingContainer             the staging container name
//   OnboardingSignals__FullyQualifiedNamespace  the stamp Service Bus host name (OnboardingSignalOptions; read lazily
//                                            by the signal sender, so a stage that sends no signal needs neither)
//   OnboardingSignals__QueueName             the signal queue name (default in code: onboarding-batch-signals)
//   APPLICATIONINSIGHTS_CONNECTION_STRING    secretRef, as above
//   No customer value and no secret is passed as a plain variable.
//
// REGISTRY: this module never CREATES a registry (decided 2026-11-25, as the intake job): dev and Model 1 stamps
//   pull from the platform ACR. Pass its login server in `registryLoginServer`; provisioning grants the Job
//   identity (customer.bicep output onboardingJobIdentityObjectId) AcrPull on it, because that registry is outside
//   this deployment's scope. Alternatively `registryName` names a registry in this resource group and
//   `grantAcrPull` grants AcrPull here (the path a Model 2 stamp needs after importing the image).

@description('Container Apps environment name.')
param environmentName string

@description('Container Apps Job name (2-32 characters).')
@minLength(2)
@maxLength(32)
param jobName string

@description('Location for the environment and job.')
param location string = resourceGroup().location

@description('Resource id of the stamp Log Analytics workspace (monitoring.bicep logAnalyticsId). The environment sends its console and system logs there through a diagnostic setting.')
param logAnalyticsWorkspaceId string

@description('Resource id of the Job\'s OWN user-assigned managed identity (customer.bicep uamiOnboardingJob). Never the stamp UAMI.')
param identityResourceId string

@description('Principal (object) id of the Job identity, for its RBAC grants.')
@minLength(36)
param identityPrincipalId string

@description('Client id of the Job identity, exposed to the container as AZURE_CLIENT_ID so the job selects it.')
@minLength(36)
param identityClientId string

@description('Login server of a registry OUTSIDE this resource group (the platform ACR: platform-controlplane.bicep output acrLoginServer). When set, registryName is ignored, no lookup is made here, and the AcrPull grant is made on that registry by provisioning. Empty = use registryName in this resource group.')
param registryLoginServer string = ''

@description('Name of an EXISTING Azure Container Registry in this resource group (only when registryLoginServer is empty). Never created here.')
param registryName string = ''

@description('Grant the identity AcrPull on registryName (local registry only; ignored when registryLoginServer is set).')
param grantAcrPull bool = true

@description('Full image reference pinned by digest: {loginServer}/sprk-onboarding-job@sha256:{digest}, read from the digest manifest build-onboarding-job-image.yml publishes. EMPTY = deploy everything except the Job: Container Apps validates the image pull when the Job is created, so the Job identity\'s AcrPull on the platform ACR must exist first, and that grant is made after this deployment creates the identity. Deploy again with the image to create (or upgrade) the Job.')
param image string = ''

// The Job is created only with an image (see the `image` description): create-time pull validation would fail
// before the new identity can be granted AcrPull on the platform registry.
var deployJob = !empty(image)

@description('Stamp storage account name; the staging container lives in it (onboarding-staging-storage.bicep).')
param stagingStorageAccountName string

@description('Staging container name (onboarding-staging-storage.bicep).')
param stagingContainerName string = 'onboarding-staging'

@description('The stamp\'s Dataverse environment URL (https). Passed as Dataverse__ServiceUrl when set. Empty = the variable is not set and only the `noop` stage can start (the job refuses to start any other stage without it).')
param dataverseServiceUrl string = ''

@description('Application Insights connection string (monitoring.outputs.connectionString), the same value the BFF gets. Held as a Job secret.')
@secure()
param appInsightsConnectionString string

@description('Hard stop per execution, in seconds. 43200 = 12 hours (stages run for hours, spec NFR-01). A Job execution that exceeds it is stopped by the platform.')
@minValue(60)
param replicaTimeoutSeconds int = 43200

@description('Cap on one stage inside the job (Onboarding__StageTimeoutMinutes, 1..1440). Keep it BELOW replicaTimeoutSeconds so a long stage ends with a logged timeout and a result instead of being killed. 660 = 11 hours, one hour under the default replica timeout.')
@minValue(1)
@maxValue(1440)
param stageTimeoutMinutes int = 660

@description('Container CPU cores (Consumption profile: 0.25 to 4.0, memory at twice the cores in Gi).')
param cpu string = '2.0'

@description('Container memory (Consumption profile: up to 8Gi, paired with the cpu value).')
param memory string = '4Gi'

@description('Name of the stamp\'s EXISTING Service Bus namespace (service-bus.bicep output serviceBusName). Never created here; the signal queue is created on it.')
param serviceBusNamespaceName string

@description('Signal queue created here (task 063): ids-only import-batch signals (ImportBatchLoaded, ImportBatchReleased, ImportBatchRolledBack, ADR-004 envelope). Must equal ImportBatchSignalContract.QueueName.')
param signalQueueName string = 'onboarding-batch-signals'

@description('Principal (object) id of the BFF identity (the stamp UAMI). Granted Azure Service Bus Data Sender on the signal queue (the BFF sends the Released signal) and the custom job start role on the Job (the BFF starts each stage). Nothing else.')
@minLength(36)
param bffPrincipalId string

@description('Tags for all resources.')
param tags object = {}

// ============================================================================
// VARIABLES -- built-in role definition ids
// ============================================================================

// https://learn.microsoft.com/azure/role-based-access-control/built-in-roles/integration#azure-service-bus-data-sender
var serviceBusDataSenderRoleId = '69a216fc-b8fb-44d8-bc22-1f3c2cd27a39'
// https://learn.microsoft.com/azure/role-based-access-control/built-in-roles/containers#acrpull
var acrPullRoleId = '7f951dda-4ed3-4680-a7ca-43fe172d538d'

// ============================================================================
// EXISTING RESOURCES (referenced only)
// ============================================================================

resource serviceBusNamespace 'Microsoft.ServiceBus/namespaces@2022-10-01-preview' existing = {
  name: serviceBusNamespaceName
}

// A registry in another resource group (the platform ACR) cannot be looked up from this scope: an `existing`
// reference resolves in THIS resource group and would fail the deployment. So the lookup is made only for a
// local registry; a remote one is named by its login server.
var useLocalRegistry = empty(registryLoginServer)

resource registry 'Microsoft.ContainerRegistry/registries@2023-07-01' existing = if (useLocalRegistry) {
  name: registryName
}

var effectiveLoginServer = useLocalRegistry ? registry!.properties.loginServer : registryLoginServer

// ============================================================================
// SIGNAL QUEUE -- shape copied from the intake engine request queue (intake-engine-job.bicep)
// ============================================================================

// A queue, not a topic (agreed with rules-engine-r1, 2026-12-11). Per-queue settings are needed because
// service-bus.bicep gives every queue maxDeliveryCount 10 and no per-queue settings; this one needs 5
// (JobContract.MaxDeliveryCount, which ImportBatchSignalContract pins to its envelope's maxAttempts).
// Duplicate detection is OFF (JobQueueDuplicateDetectionOffGuardTests): requiresDuplicateDetection is create-time
// only, and idempotency is the receive-side claim (ImportBatchSignalClaim), not the broker.
resource signalQueue 'Microsoft.ServiceBus/namespaces/queues@2022-10-01-preview' = {
  parent: serviceBusNamespace
  name: signalQueueName
  properties: {
    lockDuration: 'PT5M'
    maxSizeInMegabytes: 1024
    requiresDuplicateDetection: false
    requiresSession: false
    defaultMessageTimeToLive: 'P14D'
    deadLetteringOnMessageExpiration: true
    // JobContract.MaxDeliveryCount (ADR-004): the 5th failed delivery dead-letters.
    maxDeliveryCount: 5
    enablePartitioning: false
  }
}

// ============================================================================
// RBAC -- signal queue scope (Data Sender, two principals) and registry scope
// (the staging grant is in onboarding-staging-storage.bicep; the job start role is after the Job)
// ============================================================================

resource jobSenderOnSignalQueue 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: signalQueue
  name: guid(signalQueue.id, identityPrincipalId, serviceBusDataSenderRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', serviceBusDataSenderRoleId)
    principalId: identityPrincipalId
    principalType: 'ServicePrincipal'
    description: 'Data onboarding Job sends the Loaded and RolledBack batch signals to the signal queue (spaarke-data-onboarding-r1 task 063)'
  }
}

resource bffSenderOnSignalQueue 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: signalQueue
  name: guid(signalQueue.id, bffPrincipalId, serviceBusDataSenderRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', serviceBusDataSenderRoleId)
    principalId: bffPrincipalId
    principalType: 'ServicePrincipal'
    description: 'BFF sends the Released batch signal to the signal queue (spaarke-data-onboarding-r1 task 063)'
  }
}

resource acrPull 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (useLocalRegistry && grantAcrPull) {
  scope: registry
  name: guid(registry!.id, identityPrincipalId, acrPullRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', acrPullRoleId)
    principalId: identityPrincipalId
    principalType: 'ServicePrincipal'
    description: 'Data onboarding Job pulls the job image (spaarke-data-onboarding-r1 task 018)'
  }
}

// ============================================================================
// MANAGED ENVIRONMENT -- Consumption only; logs through a diagnostic setting (no shared key)
// ============================================================================

resource managedEnvironment 'Microsoft.App/managedEnvironments@2025-01-01' = {
  name: environmentName
  location: location
  tags: tags
  properties: {
    appLogsConfiguration: {
      destination: 'azure-monitor'
    }
    workloadProfiles: [
      {
        name: 'Consumption'
        workloadProfileType: 'Consumption'
      }
    ]
    zoneRedundant: false
  }
}

resource environmentDiagnostics 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = {
  scope: managedEnvironment
  name: 'to-log-analytics'
  properties: {
    workspaceId: logAnalyticsWorkspaceId
    logs: [
      {
        category: 'ContainerAppConsoleLogs'
        enabled: true
      }
      {
        category: 'ContainerAppSystemLogs'
        enabled: true
      }
    ]
  }
}

// ============================================================================
// CONTAINER APPS JOB -- manual trigger; the operator starts each stage
// ============================================================================

var baseEnv = [
  // The job builds its ManagedIdentityCredential from this client id.
  { name: 'AZURE_CLIENT_ID', value: identityClientId }
  // Task 014: bulk Dataverse calls must not pin to one server through the affinity cookie.
  { name: 'Dataverse__EnableAffinityCookie', value: 'false' }
  { name: 'Onboarding__StageTimeoutMinutes', value: string(stageTimeoutMinutes) }
  { name: 'Onboarding__StagingBlobEndpoint', value: 'https://${stagingStorageAccountName}.blob.${environment().suffixes.storage}' }
  { name: 'Onboarding__StagingContainer', value: stagingContainerName }
  // Task 063 (OnboardingSignalOptions): the stamp namespace host (same expression as intake-engine-job.bicep) and queue.
  { name: 'OnboardingSignals__FullyQualifiedNamespace', value: '${serviceBusNamespaceName}.servicebus.windows.net' }
  { name: 'OnboardingSignals__QueueName', value: signalQueueName }
  { name: 'APPLICATIONINSIGHTS_CONNECTION_STRING', secretRef: 'appinsights-connection-string' }
]

var dataverseEnv = empty(dataverseServiceUrl) ? [] : [
  { name: 'Dataverse__ServiceUrl', value: dataverseServiceUrl }
]

resource onboardingJob 'Microsoft.App/jobs@2025-01-01' = if (deployJob) {
  name: jobName
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${identityResourceId}': {}
    }
  }
  properties: {
    environmentId: managedEnvironment.id
    workloadProfileName: 'Consumption'
    configuration: {
      triggerType: 'Manual'
      replicaTimeout: replicaTimeoutSeconds
      // The operator re-runs a failed stage after reading its result; a platform retry would repeat a partly
      // applied load.
      replicaRetryLimit: 0
      // No `ingress` block: the Job exposes nothing (ADR-052).
      manualTriggerConfig: {
        parallelism: 1
        replicaCompletionCount: 1
      }
      registries: [
        {
          server: effectiveLoginServer
          identity: identityResourceId
        }
      ]
      secrets: [
        {
          name: 'appinsights-connection-string'
          value: appInsightsConnectionString
        }
      ]
    }
    template: {
      containers: [
        {
          name: 'onboarding-job'
          image: image
          resources: {
            cpu: json(cpu)
            memory: memory
          }
          env: concat(baseEnv, dataverseEnv)
        }
      ]
    }
  }
  dependsOn: [
    // The registry pull uses the identity: its grant must exist before the first execution.
    acrPull
    // The first signal send must not race the grant.
    jobSenderOnSignalQueue
  ]
}

// ============================================================================
// CUSTOM ROLE -- start this Job and read its state, nothing else (shape copied from ebilling-file-store.bicep)
// ============================================================================

// https://learn.microsoft.com/azure/role-based-access-control/permissions/compute#microsoftapp
resource jobStartRole 'Microsoft.Authorization/roleDefinitions@2022-04-01' = if (deployJob) {
  name: guid(resourceGroup().id, 'spaarke-onboarding-job-start-role')
  properties: {
    roleName: 'Spaarke Onboarding Job Start (${uniqueString(resourceGroup().id)})'
    description: 'Start the data onboarding Container Apps Job and read the Job and its executions. Cannot stop, change or delete it. Assigned to the BFF identity on that one Job only (spaarke-data-onboarding-r1 task 047).'
    type: 'customRole'
    permissions: [
      {
        actions: [
          'Microsoft.App/jobs/start/action'
          'Microsoft.App/jobs/read'
          'Microsoft.App/jobs/executions/read'
        ]
        notActions: []
        dataActions: []
        notDataActions: []
      }
    ]
    assignableScopes: [
      resourceGroup().id
    ]
  }
}

// Job scope only. The reason: the BFF starts each onboarding stage for a recorded person (task 042).
resource bffJobStart 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (deployJob) {
  scope: onboardingJob
  name: guid(onboardingJob.id, bffPrincipalId, jobStartRole.id)
  properties: {
    // The definition is deployed at resource-group scope; an assignment names it by its subscription-level id.
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', jobStartRole.name)
    principalId: bffPrincipalId
    principalType: 'ServicePrincipal'
    description: 'BFF starts an onboarding stage for a recorded person: this Job only (custom role: start and read; spaarke-data-onboarding-r1 task 047)'
  }
}

output environmentName string = managedEnvironment.name
output environmentId string = managedEnvironment.id
// Empty until a deployment passes the image (see `image`).
output jobName string = deployJob ? onboardingJob.name : ''
output jobId string = deployJob ? onboardingJob.id : ''
output signalQueueName string = signalQueue.name
