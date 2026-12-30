// infrastructure/bicep/modules/customer-alerts.bicep
// Alert e-mails of one customer stamp (owner decision 2026-12-29). Called from customer.bicep when it has an address.
// What each alert means and what to do: docs/guides/MONITORING-AND-ALERTING-GUIDE.md "Customer Environment Alerts".
//
// Every rule except the ontology pair watches a metric or event the Azure platform sends itself, so each can be created
// before the BFF has run. A rule on a custom metric cannot (alerts.bicep).
// Expected on a NEW stamp: "api-unreachable", "api-unhealthy" and "ontology-evaluator-stalled" fire until the BFF is
// deployed (H9) and the first nightly run has succeeded, then resolve by themselves.
// H2a stops an upgrade when its preview reports Unsupported or Modify (ArmWhatIfDriftDetector): every name and scope
// here can be worked out before the deployment, so pass names, never module outputs, and use no changing value.

targetScope = 'resourceGroup'

@description('Name prefix for the alert rules, for example sprk-acme-prod')
param alertNamePrefix string

@description('Location of the availability test and the log rules: the region of the Application Insights resource')
param location string = resourceGroup().location

@description('Addresses every alert is mailed to. Azure sends at most 100 e-mails an hour to one address.')
param emailAddresses array

@description('Name of the Application Insights resource of the stamp')
param appInsightsName string

@description('Name of the BFF App Service')
param appServiceName string

@description('Name of the Service Bus namespace of the stamp')
param serviceBusName string

@description('Tags for the resources')
param tags object = {}

resource appInsights 'Microsoft.Insights/components@2020-02-02' existing = {
  name: appInsightsName
}

resource actionGroup 'Microsoft.Insights/actionGroups@2023-01-01' = {
  name: '${alertNamePrefix}-alerts'
  location: 'global'
  tags: tags
  properties: {
    groupShortName: 'SpaarkeOps' // at most 12 characters
    enabled: true
    emailReceivers: [
      for address in emailAddresses: {
        name: address
        emailAddress: address
        useCommonAlertSchema: true
      }
    ]
  }
}

// ---- The API cannot be reached from outside ----

// Five locations, each every five minutes: 15 results in the window of the alert. A restart (about 4 minutes from start
// to answer on S1) fails at most 5 of them, and one unreachable location fails 3, so neither goes under half; an outage
// does after about 8 minutes. Every run is billed (0.0005 USD): about 22 USD a month.
var testLocations = [
  'us-ca-sjc-azr' // West US
  'us-tx-sn1-azr' // South Central US
  'us-il-ch1-azr' // North Central US
  'us-va-ash-azr' // East US
  'us-fl-mia-edge' // Central US
]

resource availabilityTest 'Microsoft.Insights/webtests@2022-06-15' = {
  name: '${alertNamePrefix}-api-availability'
  location: location
  // Azure finds the Application Insights resource of a test by this tag.
  tags: union(tags, {
    'hidden-link:${appInsights.id}': 'Resource'
  })
  kind: 'standard'
  properties: {
    SyntheticMonitorId: '${alertNamePrefix}-api-availability'
    Name: '${alertNamePrefix}-api-availability'
    Description: 'GET /healthz of the BFF from outside Azure App Service'
    Enabled: true
    Frequency: 300
    Timeout: 30
    Kind: 'standard'
    RetryEnabled: true
    Locations: [for id in testLocations: { Id: id }]
    Request: {
      RequestUrl: 'https://${appServiceName}.azurewebsites.net/healthz'
      HttpVerb: 'GET'
      ParseDependentRequests: false
      FollowRedirects: false
    }
    ValidationRules: {
      ExpectedHttpStatusCode: 200
      IgnoreHttpStatusCode: false
      SSLCheck: true
      SSLCertRemainingLifetimeCheck: 7
    }
  }
}

resource apiUnreachableAlert 'Microsoft.Insights/metricAlerts@2018-03-01' = {
  name: '${alertNamePrefix}-api-unreachable'
  location: 'global'
  tags: tags
  properties: {
    description: 'More than half of the tests of the last 15 minutes from five places failed: the API did not answer GET /healthz with 200, or its certificate expires within 7 days.'
    severity: 0
    enabled: true
    scopes: [
      appInsights.id
    ]
    evaluationFrequency: 'PT1M'
    windowSize: 'PT15M'
    criteria: {
      'odata.type': 'Microsoft.Azure.Monitor.SingleResourceMultipleMetricCriteria'
      allOf: [
        {
          name: 'api-unreachable'
          criterionType: 'StaticThresholdCriterion'
          metricNamespace: 'microsoft.insights/components'
          metricName: 'availabilityResults/availabilityPercentage'
          timeAggregation: 'Average'
          operator: 'LessThan'
          threshold: 50
          dimensions: [
            {
              name: 'availabilityResult/name'
              operator: 'Include'
              values: [
                availabilityTest.name
              ]
            }
          ]
        }
      ]
    }
    actions: [
      {
        actionGroupId: actionGroup.id
      }
    ]
    autoMitigate: true
  }
}

// ---- Platform metrics of the API and the queues ----

var metricRules = [
  {
    name: 'api-unhealthy'
    // The share of healthy instances. App Service counts an instance as unhealthy after 10 failed pings, one a minute,
    // so a restart does not show and this mail comes later than api-unreachable. It covers what that alert cannot
    // see: one of two instances is down while the other still answers.
    description: 'App Service reports half of the instances of the API or more unhealthy (10 failed health checks in a row).'
    severity: 1
    scope: resourceId('Microsoft.Web/sites', appServiceName)
    namespace: 'Microsoft.Web/sites'
    metric: 'HealthCheckStatus'
    aggregation: 'Average'
    operator: 'LessThanOrEqual'
    threshold: 50
    dimensions: []
  }
  {
    name: 'api-server-errors'
    // A count, not a rate: a stamp has little traffic, so one failed request at night would be a high rate. The outside
    // test itself, with its retries, can add 15 errors during a restart.
    description: 'The API answered more than 20 requests with a server error (HTTP 5xx) in 15 minutes.'
    severity: 1
    scope: resourceId('Microsoft.Web/sites', appServiceName)
    namespace: 'Microsoft.Web/sites'
    metric: 'Http5xx'
    aggregation: 'Total'
    operator: 'GreaterThan'
    threshold: 20
    dimensions: []
  }
  {
    name: 'messages-failed'
    // One alert per queue or topic ('*' includes ones added later). It stays fired until the messages are gone, so
    // further failures in the same queue send no second e-mail.
    description: 'A background message failed for good and is in the dead-letter queue. The alert names the queue.'
    severity: 2
    scope: resourceId('Microsoft.ServiceBus/namespaces', serviceBusName)
    namespace: 'Microsoft.ServiceBus/namespaces'
    metric: 'DeadletteredMessages'
    aggregation: 'Maximum'
    operator: 'GreaterThan'
    threshold: 0
    dimensions: [
      {
        name: 'EntityName'
        operator: 'Include'
        values: ['*']
      }
    ]
  }
]

resource metricAlerts 'Microsoft.Insights/metricAlerts@2018-03-01' = [
  for rule in metricRules: {
    name: '${alertNamePrefix}-${rule.name}'
    location: 'global'
    tags: tags
    properties: {
      description: rule.description
      severity: rule.severity
      enabled: true
      scopes: [
        rule.scope
      ]
      evaluationFrequency: 'PT5M'
      windowSize: 'PT15M'
      criteria: {
        'odata.type': 'Microsoft.Azure.Monitor.SingleResourceMultipleMetricCriteria'
        allOf: [
          {
            name: rule.name
            criterionType: 'StaticThresholdCriterion'
            metricNamespace: rule.namespace
            metricName: rule.metric
            timeAggregation: rule.aggregation
            operator: rule.operator
            threshold: rule.threshold
            dimensions: rule.dimensions
          }
        ]
      }
      actions: [
        {
          actionGroupId: actionGroup.id
        }
      ]
      autoMitigate: true
    }
  }
]

// ---- The nightly signals job and its writer ----

module ontologyAlerts 'ontology-alerts.bicep' = {
  name: '${alertNamePrefix}-ontology-alerts'
  params: {
    alertNamePrefix: alertNamePrefix
    location: location
    appInsightsId: appInsights.id
    actionGroupId: actionGroup.id
    tags: tags
  }
}

// ---- Azure itself has a fault (free; Azure never reports these alerts as resolved) ----

resource azureServiceAlert 'Microsoft.Insights/activityLogAlerts@2020-10-01' = {
  name: '${alertNamePrefix}-azure-service-incident'
  location: 'global'
  tags: tags
  properties: {
    description: 'Microsoft reports an incident or a security advisory for an Azure service this subscription uses.'
    enabled: true
    // Service Health events belong to the subscription; a resource group is not an accepted scope for them.
    scopes: [
      subscription().id
    ]
    condition: {
      allOf: [
        {
          field: 'category'
          equals: 'ServiceHealth'
        }
        {
          anyOf: [
            {
              field: 'properties.incidentType'
              equals: 'Incident'
            }
            {
              field: 'properties.incidentType'
              equals: 'Security'
            }
          ]
        }
      ]
    }
    actions: {
      actionGroups: [
        {
          actionGroupId: actionGroup.id
        }
      ]
    }
  }
}

resource azureResourceAlert 'Microsoft.Insights/activityLogAlerts@2020-10-01' = {
  name: '${alertNamePrefix}-azure-resource-unavailable'
  location: 'global'
  tags: tags
  properties: {
    description: 'Azure reports a resource of this customer unavailable or degraded.'
    enabled: true
    scopes: [
      resourceGroup().id
    ]
    // No condition on properties.cause: Azure can leave it empty in the first event, and that event would be missed.
    condition: {
      allOf: [
        {
          field: 'category'
          equals: 'ResourceHealth'
        }
        {
          field: 'status'
          equals: 'Active'
        }
        {
          anyOf: [
            {
              field: 'properties.currentHealthStatus'
              equals: 'Unavailable'
            }
            {
              field: 'properties.currentHealthStatus'
              equals: 'Degraded'
            }
          ]
        }
      ]
    }
    actions: {
      actionGroups: [
        {
          actionGroupId: actionGroup.id
        }
      ]
    }
  }
}
