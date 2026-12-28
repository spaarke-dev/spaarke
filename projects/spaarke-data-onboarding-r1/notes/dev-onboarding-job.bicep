// projects/spaarke-data-onboarding-r1/notes/dev-onboarding-job.bicep
//
// DEV-ONLY wrapper for task 022 (deploy Phase 1 to DEV). NOT a stamp template. NOT deployed by task 018.
//
// Why a wrapper and not customer.bicep: the shared dev environment was never deployed from customer.bicep (see
// projects/spaarke-intake-pipeline-r1/notes/spikes/dev-intake-engine.bicep, which this copies in shape). It is a
// hand-built set of resource groups: the BFF and its keyless storage account `sprkspaarkedevebillsa` in
// rg-spaarke-dev, the Log Analytics workspace in spe-infrastructure-westus2. customer.bicep at subscription
// scope would create a whole stamp, so this file calls ONLY the three task 018 modules against the existing dev
// resources. Same modules, no copy of their content.
//
// Placement on dev:
//   - identity, staging container, Container Apps environment and Job: rg-spaarke-dev (next to the BFF). The
//     onboarding job has no queues, so unlike the intake job nothing ties it to the SharePointEmbedded group.
//   - NO lifecycle policy is deployed (the intake policy on sprkspaarkedevebillsa is the account's only one).
//
// Three-step deploy (the flow the intake job used):
//   1. image empty                        -> identity, environment, diagnostic setting, staging container, grant
//   2. AcrPull on sprkcontrolplanedevacr  -> to output onboardingJobIdentityObjectId (owner action)
//   3. redeploy with image = the digest-pinned reference the image workflow publishes -> the Job
// Run `az deployment sub what-if` before each `create` (commands: notes/018-onboarding-bicep-modules-notes.md).

targetScope = 'subscription'

@description('Digest-pinned job image ({loginServer}/sprk-onboarding-job@sha256:...). Empty = step 1 (no Job).')
param onboardingJobImage string = ''

@description('Platform ACR login server.')
param onboardingJobRegistryLoginServer string = 'sprkcontrolplanedevacr.azurecr.io'

@description('The dev Dataverse environment URL (https). Empty = the variable is not set and only the noop stage starts.')
param dataverseServiceUrl string = ''

@description('The dev BFF APPLICATIONINSIGHTS_CONNECTION_STRING (same value the BFF has).')
@secure()
param appInsightsConnectionString string

@description('Object (principal) id of mi-bff-api-dev, the dev BFF identity. Supplied at run time (az identity show -g rg-spaarke-dev -n mi-bff-api-dev --query principalId). Granted Storage Blob Data Reader on the staging container only. Empty = no BFF grant.')
param bffPrincipalId string = ''

param location string = 'westus2'

var tags = {
  application: 'spaarke'
  environment: 'dev'
  project: 'spaarke-data-onboarding-r1'
  managedBy: 'bicep'
}

resource rgBff 'Microsoft.Resources/resourceGroups@2024-03-01' existing = {
  name: 'rg-spaarke-dev'
}

resource rgInfra 'Microsoft.Resources/resourceGroups@2024-03-01' existing = {
  name: 'spe-infrastructure-westus2'
}

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' existing = {
  scope: rgInfra
  name: 'spe-logs-dev-67e2xz'
}

module uamiOnboardingJob '../../../infrastructure/bicep/modules/uami.bicep' = {
  scope: rgBff
  name: 'dev-uami-onboarding-job'
  params: {
    name: 'mi-onboarding-job-dev'
    location: location
    tags: tags
  }
}

module onboardingStagingStorage '../../../infrastructure/bicep/modules/onboarding-staging-storage.bicep' = {
  scope: rgBff
  name: 'dev-onboarding-staging'
  params: {
    storageAccountName: 'sprkspaarkedevebillsa'
    jobPrincipalId: uamiOnboardingJob.outputs.principalId
    bffPrincipalId: bffPrincipalId
  }
}

module onboardingJob '../../../infrastructure/bicep/modules/onboarding-job.bicep' = {
  scope: rgBff
  name: 'dev-onboarding-job'
  params: {
    environmentName: 'spaarke-onboarding-cae-dev'
    jobName: 'spaarke-onboarding-job-dev'
    location: location
    logAnalyticsWorkspaceId: logs.id
    identityResourceId: uamiOnboardingJob.outputs.id
    identityPrincipalId: uamiOnboardingJob.outputs.principalId
    identityClientId: uamiOnboardingJob.outputs.clientId
    registryLoginServer: onboardingJobRegistryLoginServer
    grantAcrPull: false
    image: onboardingJobImage
    stagingStorageAccountName: 'sprkspaarkedevebillsa'
    stagingContainerName: onboardingStagingStorage.outputs.containerName
    dataverseServiceUrl: dataverseServiceUrl
    appInsightsConnectionString: appInsightsConnectionString
    tags: tags
  }
}

output onboardingJobIdentityObjectId string = uamiOnboardingJob.outputs.principalId
output onboardingJobIdentityClientId string = uamiOnboardingJob.outputs.clientId
output onboardingJobIdentityId string = uamiOnboardingJob.outputs.id
output onboardingJobEnvironmentId string = onboardingJob.outputs.environmentId
output onboardingJobName string = onboardingJob.outputs.jobName
output onboardingStagingContainerName string = onboardingStagingStorage.outputs.containerName
