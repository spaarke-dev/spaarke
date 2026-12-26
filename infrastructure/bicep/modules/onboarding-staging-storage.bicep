// infrastructure/bicep/modules/onboarding-staging-storage.bicep
//
// DATA ONBOARDING STAGING CONTAINER -- a stamp-private blob container over an EXISTING stamp storage account
// (spaarke-data-onboarding-r1 task 018, FR-25, NFR-07).
//
// WHAT IT HOLDS
//   The staging area of the data-onboarding stages (onboarding-job.bicep): the job reads each stage's input
//   files from here and writes its intermediate output here, in the stamp and in the stamp's region (NFR-07: no
//   customer data leaves the stamp). The records of truth are the batch rows in Dataverse and the
//   `onboarding-reports` container (ebilling-file-store.bicep, task 011), never these blobs.
//
// SHAPE (copied from intake-staging-storage.bicep, with the differences below)
//   - Private container (publicAccess None) and the container-scoped role assignment, as the intake module.
//   - TWO grantees, one role each: the onboarding job identity (Storage Blob Data Contributor) and, optionally,
//     the BFF identity (Storage Blob Data Reader). The job is the only writer.
//
// WHY THE BFF GETS A READ GRANT (task 036, unified-access-control-r2 acceptance 2026-12-08)
//   Approving a batch reads and hashes the staged validation report (`{batchId}/reports/{name}.json`, see
//   Sprk.Onboarding.Job/Staging/StagingPaths.cs) and copies it to `onboarding-reports` (ebilling-file-store.bicep),
//   where the BFF stays the only StoredFile writer. Reader is the least role that allows that read; the BFF holds no
//   write right here. The grant is container-wide, so it also allows reading the raw staged rows
//   (`{batchId}/raw/...`). The BFF code MUST NOT do that: it reads report blobs only, through StagingPaths.
//   Empty `bffPrincipalId` = no second assignment (the job-only shape of task 018).
//
// SECURITY (ADR-015, ADR-028)
//   Storage Blob Data Contributor (job) and Storage Blob Data Reader (BFF), both built-in, both at CONTAINER scope
//   (never the account or the group; pinned by CustomerStampKeylessTemplateTests "StampBlobDataRoles_AreContainerScoped"
//   and "OnboardingStaging_BffGrant_IsReaderAtContainerScope"). No key, connection string or SAS; the only outputs
//   are names and the blob endpoint.
//
// NO LIFECYCLE POLICY HERE -- READ BEFORE ADDING ONE
//   This module deploys NO `managementPolicies` resource, on purpose. `managementPolicies/default` is a singleton
//   on a storage account: whoever deploys it last replaces the whole rule set. intake-staging-storage.bicep owns
//   the stamp account's ONLY policy (the 7-day intake TTL; customer.bicep passes enableTestDocumentLifecycle=false
//   to storage-account.bicep). A second policy from this module would silently replace that rule and the TTL on
//   staged NDA content would stop applying. Retention for onboarding staging (FR-28: 30 days after the final
//   batch is Released) is task 064, which MUST merge its rule into that single policy (the intake module's rules
//   list), not add another resource.

@description('Name of the existing stamp storage account, in the resource group this module deploys into.')
param storageAccountName string

@description('Name of the private staging container (the onboarding job reads it from configuration: Onboarding__StagingContainer).')
param containerName string = 'onboarding-staging'

@description('Principal (object) id of the onboarding job identity (customer.bicep uamiOnboardingJob). Granted Storage Blob Data Contributor on this container only. Never the stamp UAMI.')
@minLength(36)
param jobPrincipalId string

@description('Principal (object) id of the BFF identity that reads the staged validation report when a batch is approved (task 036). On a stamp: the stamp UAMI (customer.bicep uami). Granted Storage Blob Data Reader on this container only. Empty = no BFF grant.')
param bffPrincipalId string = ''

// Storage Blob Data Contributor (built-in)
// https://learn.microsoft.com/azure/role-based-access-control/built-in-roles/storage#storage-blob-data-contributor
var storageBlobDataContributorRoleId = 'ba92f5b4-2d11-453d-a403-e96b0029c9fe'

// Storage Blob Data Reader (built-in)
// https://learn.microsoft.com/azure/role-based-access-control/built-in-roles/storage#storage-blob-data-reader
var storageBlobDataReaderRoleId = '2a2b9908-6ea1-4ae2-8e65-a410df84e7d1'

resource storageAccount 'Microsoft.Storage/storageAccounts@2023-01-01' existing = {
  name: storageAccountName
}

// The blob service is declared by storage-account.bicep (soft delete); referenced only here.
resource blobService 'Microsoft.Storage/storageAccounts/blobServices@2023-01-01' existing = {
  parent: storageAccount
  name: 'default'
}

resource stagingContainer 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-01-01' = {
  parent: blobService
  name: containerName
  properties: {
    publicAccess: 'None'
    metadata: {
      purpose: 'data-onboarding-staging'
    }
  }
}

// Container scope only (never the account). A deterministic guid() name makes a re-deploy a no-op.
resource containerBlobRbac 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(stagingContainer.id, jobPrincipalId, storageBlobDataContributorRoleId)
  scope: stagingContainer
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', storageBlobDataContributorRoleId)
    principalId: jobPrincipalId
    principalType: 'ServicePrincipal'
    description: 'Data onboarding job: staging container only (container scope; spaarke-data-onboarding-r1 task 018)'
  }
}

// BFF read access (task 036): Reader, container scope only, only when a principal is supplied.
resource bffReaderRbac 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(bffPrincipalId)) {
  name: guid(stagingContainer.id, bffPrincipalId, storageBlobDataReaderRoleId)
  scope: stagingContainer
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', storageBlobDataReaderRoleId)
    principalId: bffPrincipalId
    principalType: 'ServicePrincipal'
    description: 'BFF read of the staged validation report on approve: staging container only, read-only (container scope; spaarke-data-onboarding-r1 task 036)'
  }
}

output containerName string = stagingContainer.name
output blobEndpoint string = storageAccount.properties.primaryEndpoints.blob
