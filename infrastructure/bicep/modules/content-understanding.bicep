// infrastructure/bicep/modules/content-understanding.bicep
// Azure Content Understanding (Foundry Tools) account for the stamp's eBilling invoice extraction
// (customer-provisioning-orchestration-r1, closing #1915 / ebilling-r1 DEF-001). Modelled on content-safety.bicep.
//
// What it deploys:
//   - A Microsoft.CognitiveServices/accounts of kind 'AIServices' (the resource kind Content Understanding runs on),
//     custom subdomain = name (Entra needs it), local auth DISABLED (owner D13: stamps are keyless).
//   - The model deployments Content Understanding needs for OUR analyzers. Every analyzer in
//     infrastructure/content-understanding/ (sprk_invoice_v2, sprk_invoice_v2p) names
//     models.completion = 'gpt-5.2' and models.embedding = 'text-embedding-3-large'; the service maps those model
//     names to deployments through its defaults (PATCH /contentunderstanding/defaults — done by L2 H12a, not here).
//     The deployment names equal the model names, as on dev (ebilling-r1 notes/003-model-deployments.md §4-§5).
//     DataZoneStandard (owner 2026-12-01: prompts are processed inside the US data zone, same SKU as openai.bicep),
//     modest capacity, deployed one at a time (@batchSize(1): parallel deployments on one account
//     conflict with HTTP 409 RequestConflict).
//   - Role assignments:
//       * stamp UAMI -> Cognitive Services Content Understanding Reader (analyze + read only; the BFF's runtime role).
//       * L2 control-plane identity -> Cognitive Services Content Understanding Contributor (H4b PUTs the analyzers
//         and PATCHes the defaults). Model 1 only: customer.bicep receives controlPlaneUamiPrincipalId for Model 1
//         stamps only; empty skips the grant (Model 2 is refused at intake while eBilling has no Model 2 path).
//
// Regional note: Content Understanding is offered in a subset of regions; westus2 (the stamp default) is NOT one of
// them. customer.bicep passes contentUnderstandingLocation (default westus — the nearest GA region; the dev resource
// spaarke-docintel-invoices-dev is in westus too). The model deployments live in the same account and region.
//
// Keyless: no listKeys(), no key output (tests/Spaarke.ArchTests/CustomerStampKeylessTemplateTests.cs).

@description('Name of the Content Understanding account (also its custom subdomain).')
param contentUnderstandingName string

@description('Location for the account and its model deployments. Must be a Content Understanding region (westus2 is not).')
param location string

@description('Principal ID of the stamp UAMI (modules/uami.bicep). Granted Cognitive Services Content Understanding Reader: the BFF analyzes invoices with it. Empty skips the grant.')
param userAssignedIdentityPrincipalId string = ''

@description('Principal ID of the L2 control-plane identity. Granted Cognitive Services Content Understanding Contributor so H12a can create the analyzers and set the model defaults. Sent for Model 1 stamps only; empty skips the grant.')
param controlPlaneUamiPrincipalId string = ''

@description('Model deployments the analyzers need: name, model, version (pinned, ADR-020), sku, capacity (thousands of tokens per minute). The names must equal the model names the analyzer files declare (models.completion / models.embedding).')
param deployments array = [
  {
    name: 'gpt-5.2'
    model: 'gpt-5.2'
    version: '2025-12-11'
    sku: 'DataZoneStandard'
    capacity: 100
  }
  {
    name: 'text-embedding-3-large'
    model: 'text-embedding-3-large'
    version: '1'
    sku: 'DataZoneStandard'
    capacity: 50
  }
]

@description('Tags for the resource')
param tags object = {}

// ============================================================================
// ACCOUNT
// ============================================================================

resource contentUnderstanding 'Microsoft.CognitiveServices/accounts@2024-10-01' = {
  name: contentUnderstandingName
  location: location
  tags: tags
  kind: 'AIServices'
  sku: {
    name: 'S0'
  }
  properties: {
    customSubDomainName: contentUnderstandingName
    publicNetworkAccess: 'Enabled'
    networkAcls: {
      defaultAction: 'Allow'
    }
    // Keyless (owner D13): Microsoft Entra only. The BFF and L2 call with bearer tokens for
    // https://cognitiveservices.azure.com/.default.
    disableLocalAuth: true
  }
}

// ============================================================================
// MODEL DEPLOYMENTS — serialized (one at a time) to avoid 409 RequestConflict on the account
// ============================================================================

@batchSize(1)
resource modelDeployments 'Microsoft.CognitiveServices/accounts/deployments@2024-10-01' = [for deployment in deployments: {
  parent: contentUnderstanding
  name: deployment.name
  sku: {
    name: deployment.sku
    capacity: deployment.capacity
  }
  properties: {
    model: {
      format: 'OpenAI'
      name: deployment.model
      version: deployment.version
    }
    raiPolicyName: 'Microsoft.Default'
  }
}]

// ============================================================================
// RBAC
// Role ids (Content Understanding built-in roles, introduced May 2026):
//   Reader      379c52cb-64de-498c-8b5b-c6170d6c49d4 — read, list and analyze; cannot create or update anything.
//   Contributor 59a2dba3-6303-4fd8-9a2e-8cbb4bdda972 — dataActions accounts/MultiModalIntelligence/* except four
//               deletes: the least-privileged built-in role that permits analyzer PUT and defaults PATCH (Reader has
//               defaults/read only; Owner adds the deletes and listkeys).
// https://learn.microsoft.com/azure/ai-services/content-understanding/concepts/secure-communications#managed-identities
// (role descriptions); data actions: https://learn.microsoft.com/azure/role-based-access-control/permissions/ai-machine-learning#microsoftcognitiveservices
// ============================================================================

var contentUnderstandingReaderRoleId = '379c52cb-64de-498c-8b5b-c6170d6c49d4'
var contentUnderstandingContributorRoleId = '59a2dba3-6303-4fd8-9a2e-8cbb4bdda972'

resource uamiContentUnderstandingReader 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(userAssignedIdentityPrincipalId)) {
  scope: contentUnderstanding
  name: guid(contentUnderstanding.id, userAssignedIdentityPrincipalId, contentUnderstandingReaderRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', contentUnderstandingReaderRoleId)
    principalId: userAssignedIdentityPrincipalId
    principalType: 'ServicePrincipal'
    description: 'Stamp UAMI analyzes invoices with Content Understanding (eBilling; #1915)'
  }
}

resource l2ContentUnderstandingContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(controlPlaneUamiPrincipalId)) {
  scope: contentUnderstanding
  name: guid(contentUnderstanding.id, controlPlaneUamiPrincipalId, contentUnderstandingContributorRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', contentUnderstandingContributorRoleId)
    principalId: controlPlaneUamiPrincipalId
    principalType: 'ServicePrincipal'
    description: 'L2 UAMI -- H12a creates the stamp Content Understanding analyzers and sets the model defaults (eBilling; #1915)'
  }
}

// ============================================================================
// OUTPUTS — no key output: local auth is disabled
// ============================================================================

output contentUnderstandingId string = contentUnderstanding.id
output contentUnderstandingName string = contentUnderstanding.name
output contentUnderstandingEndpoint string = contentUnderstanding.properties.endpoint
