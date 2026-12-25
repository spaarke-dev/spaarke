// infrastructure/bicep/modules/rules-run-storage.bicep
//
// The private container that holds the rules job's runs (spaarke-rules-engine-r1 piece 414b; design:
// projects/spaarke-rules-engine-r1/notes/rules-job-replan.md section 3), on a storage account of its own that
// customer.bicep creates with storage-account.bicep. Results can name restricted rights, so:
//   - only the job's and the BFF's identities get a role, on the container and never on the account;
//   - that role cannot delete: the lifecycle rules below are the only thing that deletes a run;
//   - no key, connection string or SAS (shared keys are off on the account);
//   - every read, write and delete is logged.
//
// RETENTION (owner, 2026-12-23): 30 days for previews, 90 for docket builds, the 7 days of soft delete included.
// managementPolicies/default is one per account: this module owns it. The account must not get another lifecycle module.

@description('The rules job\'s own storage account, in this resource group. Never the stamp\'s main account.')
param storageAccountName string

@description('Container name.')
param containerName string = 'rules-runs'

@description('Soft delete retention of the account in days: the value passed to storage-account.bicep. It counts towards the retention.')
@minValue(1)
@maxValue(29)
param softDeleteDays int

@description('Total days a preview can be recovered from its creation, soft delete included.')
param previewRetentionDays int = 30

@description('Total days a docket build can be recovered from its creation, soft delete included.')
param docketRetentionDays int = 90

@description('Principal (object) id of the rules job\'s identity.')
@minLength(36)
param jobPrincipalId string

@description('Principal (object) id of the BFF identity (the stamp UAMI).')
@minLength(36)
param bffPrincipalId string

@description('Resource id of the stamp Log Analytics workspace, for the access log.')
param logAnalyticsWorkspaceId string

// The folders of RulesRunContract.FolderOf (src/server/shared/Spaarke.Rules/Runs).
var folders = [
  { name: 'previews', days: previewRetentionDays - softDeleteDays }
  { name: 'dockets', days: docketRetentionDays - softDeleteDays }
]

resource storageAccount 'Microsoft.Storage/storageAccounts@2023-01-01' existing = {
  name: storageAccountName
}

// Declared, not only referenced, to add soft delete for the container itself. A PUT replaces the settings, so the blob soft
// delete that storage-account.bicep set is repeated with the same number of days.
resource blobService 'Microsoft.Storage/storageAccounts/blobServices@2023-01-01' = {
  parent: storageAccount
  name: 'default'
  properties: {
    deleteRetentionPolicy: {
      enabled: true
      days: softDeleteDays
    }
    containerDeleteRetentionPolicy: {
      enabled: true
      days: softDeleteDays
    }
  }
}

resource container 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-01-01' = {
  parent: blobService
  name: containerName
  properties: {
    publicAccess: 'None'
  }
}

resource lifecyclePolicy 'Microsoft.Storage/storageAccounts/managementPolicies@2023-01-01' = {
  parent: storageAccount
  name: 'default'
  properties: {
    policy: {
      rules: [for folder in folders: {
        name: 'delete-${folder.name}'
        enabled: true
        type: 'Lifecycle'
        definition: {
          filters: {
            blobTypes: ['blockBlob', 'appendBlob']
            prefixMatch: ['${containerName}/${folder.name}/']
          }
          actions: {
            baseBlob: {
              delete: {
                daysAfterCreationGreaterThan: folder.days
              }
            }
          }
        }
      }]
    }
  }
}

resource accessLog 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = {
  scope: blobService
  name: 'access-to-log-analytics'
  properties: {
    workspaceId: logAnalyticsWorkspaceId
    logs: [for category in ['StorageRead', 'StorageWrite', 'StorageDelete']: {
      category: category
      enabled: true
    }]
  }
}

// Storage Blob Data Contributor without its delete, move and container rights. Taking and renewing a lease is a blob write.
resource runsRole 'Microsoft.Authorization/roleDefinitions@2022-04-01' = {
  name: guid(resourceGroup().id, 'spaarke-rules-runs-blob-role')
  properties: {
    roleName: 'Spaarke Rules Runs Blob Data (${uniqueString(resourceGroup().id)})'
    description: 'Read, create and write blobs. Cannot delete. Assigned on the rules job runs container only (spaarke-rules-engine-r1 414b).'
    type: 'customRole'
    permissions: [
      {
        actions: []
        notActions: []
        dataActions: [
          'Microsoft.Storage/storageAccounts/blobServices/containers/blobs/read'
          'Microsoft.Storage/storageAccounts/blobServices/containers/blobs/write'
          'Microsoft.Storage/storageAccounts/blobServices/containers/blobs/add/action'
        ]
        notDataActions: []
      }
    ]
    assignableScopes: [
      resourceGroup().id
    ]
  }
}

resource jobUsesRuns 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: container
  name: guid(container.id, jobPrincipalId, runsRole.id)
  properties: {
    // An assignment names the definition by its subscription-level id.
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', runsRole.name)
    principalId: jobPrincipalId
    principalType: 'ServicePrincipal'
  }
}

resource bffUsesRuns 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: container
  name: guid(container.id, bffPrincipalId, runsRole.id)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', runsRole.name)
    principalId: bffPrincipalId
    principalType: 'ServicePrincipal'
  }
}

output containerName string = container.name
output containerUrl string = '${storageAccount.properties.primaryEndpoints.blob}${container.name}'
