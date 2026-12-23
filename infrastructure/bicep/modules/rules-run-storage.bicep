// infrastructure/bicep/modules/rules-run-storage.bicep
//
// The private container that holds the rules job's runs (spaarke-rules-engine-r1 piece 414b; design:
// projects/spaarke-rules-engine-r1/notes/rules-job-replan.md section 3), on a storage account of its own that
// customer.bicep creates with storage-account.bicep. Results can name restricted rights, so:
//   - only the job's and the BFF's identities get a role, on the container and never on the account;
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

// https://learn.microsoft.com/azure/role-based-access-control/built-in-roles/storage#storage-blob-data-contributor
var storageBlobDataContributorRoleId = 'ba92f5b4-2d11-453d-a403-e96b0029c9fe'

// The folders of RulesRunContract.FolderOf (src/server/shared/Spaarke.Rules/Runs).
var folders = [
  { name: 'previews', days: previewRetentionDays - softDeleteDays }
  { name: 'dockets', days: docketRetentionDays - softDeleteDays }
]

resource storageAccount 'Microsoft.Storage/storageAccounts@2023-01-01' existing = {
  name: storageAccountName
}

resource blobService 'Microsoft.Storage/storageAccounts/blobServices@2023-01-01' existing = {
  parent: storageAccount
  name: 'default'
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

resource containerRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for principalId in [jobPrincipalId, bffPrincipalId]: {
  scope: container
  name: guid(container.id, principalId, storageBlobDataContributorRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', storageBlobDataContributorRoleId)
    principalId: principalId
    principalType: 'ServicePrincipal'
    description: 'Rules job runs, this container only (spaarke-rules-engine-r1 414b)'
  }
}]

output containerName string = container.name
output containerUrl string = '${storageAccount.properties.primaryEndpoints.blob}${container.name}'
