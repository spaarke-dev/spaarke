// infrastructure/bicep/modules/rules-job.bicep
//
// The rules engine's own job (spaarke-rules-engine-r1 piece 414b, D-DK-19, ADR-052): a Container Apps environment, one
// event-triggered job and its two queues. Shape copied from intake-engine-job.bicep, which explains the platform choices.
//
// WHY ITS OWN ENVIRONMENT, IDENTITY AND QUEUES: intake's job parses untrusted documents; this one will read restricted
// rights. Neither may reach what the other has.
//
// ACCESS OF THE JOB'S IDENTITY, all of it: receive on the request queue, send on the completion queue, the container of
// rules-run-storage.bicep, and AcrPull on the platform registry (granted there by provisioning). Differences from intake:
//   - No send right on the request queue. A failed run lets its message lock lapse and the broker delivers it again.
//   - No Application Insights secret. The job logs JSON lines, which the environment sends to Log Analytics.
// The BFF's identity can also send to and receive from both queues through its namespace-wide roles
// (modules/bff-runtime-rbac.bicep); its two grants here keep this module complete if those are ever narrowed.
// The job has no Dataverse access yet; piece 414c brings a read-only role.

@description('Container Apps environment name.')
param environmentName string

@description('Container Apps Job name.')
@maxLength(32)
param jobName string

param location string = resourceGroup().location

@description('Resource id of the stamp Log Analytics workspace.')
param logAnalyticsWorkspaceId string

@description('Existing stamp Service Bus namespace.')
param serviceBusNamespaceName string

param requestQueueName string = 'rules-job-requests'

param completionQueueName string = 'rules-job-completions'

@description('Resource id of the job\'s own user-assigned identity. Never the stamp UAMI.')
param identityResourceId string

@minLength(36)
param identityPrincipalId string

@minLength(36)
param identityClientId string

@description('Principal (object) id of the BFF identity (the stamp UAMI): sends requests, receives completions.')
@minLength(36)
param bffPrincipalId string

@description('Login server of the platform registry that holds the image. Required with an image: the deployment fails without it.')
param registryLoginServer string = ''

@description('Image pinned by digest. Empty = everything except the job: creating a job pulls its image, so the identity needs AcrPull first, and it exists only after this deployment.')
param image string = ''

@description('Address of the runs container (rules-run-storage.bicep).')
param runsContainerUrl string

@description('Hard stop of one execution, in seconds. Must stay well above the 330 seconds the job may wait for its message. To be set from the measurement of piece 414c.')
@minValue(900)
@maxValue(86400)
param replicaTimeoutSeconds int = 3600

param cpu string = '1.0'

param memory string = '2Gi'

param tags object = {}

var deployJob = !empty(image)
// https://learn.microsoft.com/azure/role-based-access-control/built-in-roles/integration
var serviceBusDataSenderRoleId = '69a216fc-b8fb-44d8-bc22-1f3c2cd27a39'
var serviceBusDataReceiverRoleId = '4f6d3b9b-027b-4f4c-9142-0e5a2a2247e0'

resource serviceBusNamespace 'Microsoft.ServiceBus/namespaces@2022-10-01-preview' existing = {
  name: serviceBusNamespaceName
}

resource requestQueue 'Microsoft.ServiceBus/namespaces/queues@2022-10-01-preview' = {
  parent: serviceBusNamespace
  name: requestQueueName
  properties: {
    // The longest the platform allows. The job renews it, and it is also the wait before a failed run is tried again.
    lockDuration: 'PT5M'
    maxSizeInMegabytes: 1024
    requiresDuplicateDetection: false
    requiresSession: false
    defaultMessageTimeToLive: 'P14D'
    deadLetteringOnMessageExpiration: true
    // RunProcessor.MaxDeliveryCount.
    maxDeliveryCount: 5
    enablePartitioning: false
  }
}

resource completionQueue 'Microsoft.ServiceBus/namespaces/queues@2022-10-01-preview' = {
  parent: serviceBusNamespace
  name: completionQueueName
  properties: {
    lockDuration: 'PT5M'
    maxSizeInMegabytes: 1024
    requiresDuplicateDetection: false
    requiresSession: false
    defaultMessageTimeToLive: 'P14D'
    deadLetteringOnMessageExpiration: true
    maxDeliveryCount: 5
    enablePartitioning: false
  }
}

resource jobReceivesRequests 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: requestQueue
  name: guid(requestQueue.id, identityPrincipalId, serviceBusDataReceiverRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', serviceBusDataReceiverRoleId)
    principalId: identityPrincipalId
    principalType: 'ServicePrincipal'
  }
}

resource jobSendsCompletions 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: completionQueue
  name: guid(completionQueue.id, identityPrincipalId, serviceBusDataSenderRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', serviceBusDataSenderRoleId)
    principalId: identityPrincipalId
    principalType: 'ServicePrincipal'
  }
}

resource bffSendsRequests 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: requestQueue
  name: guid(requestQueue.id, bffPrincipalId, serviceBusDataSenderRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', serviceBusDataSenderRoleId)
    principalId: bffPrincipalId
    principalType: 'ServicePrincipal'
  }
}

resource bffReceivesCompletions 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: completionQueue
  name: guid(completionQueue.id, bffPrincipalId, serviceBusDataReceiverRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', serviceBusDataReceiverRoleId)
    principalId: bffPrincipalId
    principalType: 'ServicePrincipal'
  }
}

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
    logs: [for category in ['ContainerAppConsoleLogs', 'ContainerAppSystemLogs']: {
      category: category
      enabled: true
    }]
  }
}

resource rulesJob 'Microsoft.App/jobs@2025-01-01' = if (deployJob) {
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
      triggerType: 'Event'
      replicaTimeout: replicaTimeoutSeconds
      // The broker's redelivery is the retry.
      replicaRetryLimit: 0
      eventTriggerConfig: {
        parallelism: 1
        replicaCompletionCount: 1
        scale: {
          minExecutions: 0
          // One run at a time: a run works in parallel inside its process, and two would compete for Dataverse.
          maxExecutions: 1
          pollingInterval: 30
          rules: [
            {
              name: 'rules-job-requests'
              type: 'azure-servicebus'
              metadata: {
                queueName: requestQueueName
                namespace: serviceBusNamespaceName
                messageCount: '1'
              }
              identity: identityResourceId
            }
          ]
        }
      }
      registries: [
        {
          server: empty(registryLoginServer) ? fail('rules-job: an image needs registryLoginServer.') : registryLoginServer
          identity: identityResourceId
        }
      ]
    }
    template: {
      containers: [
        {
          name: 'rules-job'
          image: image
          resources: {
            cpu: json(cpu)
            memory: memory
          }
          env: [
            { name: 'AZURE_CLIENT_ID', value: identityClientId }
            { name: 'RULES_SERVICEBUS_FQDN', value: '${serviceBusNamespaceName}.servicebus.windows.net' }
            { name: 'RULES_REQUEST_QUEUE', value: requestQueueName }
            { name: 'RULES_COMPLETION_QUEUE', value: completionQueueName }
            { name: 'RULES_RUNS_CONTAINER_URL', value: runsContainerUrl }
          ]
        }
      ]
    }
  }
  dependsOn: [
    jobReceivesRequests
    jobSendsCompletions
  ]
}

output jobName string = deployJob ? rulesJob.name : ''
output requestQueueName string = requestQueue.name
output completionQueueName string = completionQueue.name
