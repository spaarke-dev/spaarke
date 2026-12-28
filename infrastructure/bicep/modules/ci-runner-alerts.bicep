// infrastructure/bicep/modules/ci-runner-alerts.bicep
// Alerts of the CI runner resource group (projects/ci-self-hosting-r1 task 034; spec FR-17, NFR-06): a heartbeat alert
// per VM and a monthly cost budget, both mailed to one address. Nothing here gives the VMs an identity.
// Enforced by (no identity, no role): tests/Spaarke.ArchTests/CiRunnerBicepGuardTests.cs
//
// NO DISK-USAGE ALERT. Azure has no platform metric for used space inside a VM. Guest metrics need the Azure Monitor
// Agent, which needs a managed identity on the VM, and a CI VM has none (NFR-04). A full disk is reported instead by
// .github/workflows/runner-disk.yml, a job on the runner that runner-health.yml turns into the quality alert
// runner-health/runner-disk; hooks/job-started.sh also refuses jobs under 15% free on /mnt or /.

targetScope = 'resourceGroup'

@description('Numbers of the runner VMs of this deployment (vm-ci-runner-NN). The VMs must exist.')
param vmNumbers int[]

@description('Address the alerts and budget notifications are mailed to')
param alertEmail string

@description('Monthly cost budget of the resource group, in the billing currency')
param budgetAmount int

@description('First day of the budget period (yyyy-MM-01)')
param budgetStartDate string

@description('Tags applied to all resources')
param tags object

resource actionGroup 'Microsoft.Insights/actionGroups@2023-01-01' = {
  name: 'ag-spaarke-ci-runners'
  location: 'global'
  tags: tags
  properties: {
    groupShortName: 'ciRunners'
    enabled: true
    emailReceivers: [
      {
        name: 'critical-alerts'
        emailAddress: alertEmail
        useCommonAlertSchema: true
      }
    ]
  }
}

// Heartbeat: the platform's VM availability metric (1 available, 0 unavailable), which needs no agent. Fires when the VM
// was unavailable for 10 of the last 15 minutes (metric alerts have no 10-minute window). A deallocated VM emits nothing
// and does not fire; scripts/ci/runner-health.ps1 reports its runners as offline.
resource heartbeat 'Microsoft.Insights/metricAlerts@2018-03-01' = [
  for vmNumber in vmNumbers: {
    name: 'alert-vm-ci-runner-${padLeft(string(vmNumber), 2, '0')}-heartbeat'
    location: 'global'
    tags: tags
    properties: {
      description: 'CI runner VM unavailable for 10 minutes. Runbook: projects/ci-self-hosting-r1/design.md section 6.3.'
      severity: 1
      enabled: true
      scopes: [
        resourceId('Microsoft.Compute/virtualMachines', 'vm-ci-runner-${padLeft(string(vmNumber), 2, '0')}')
      ]
      evaluationFrequency: 'PT1M'
      windowSize: 'PT15M'
      autoMitigate: true
      criteria: {
        'odata.type': 'Microsoft.Azure.Monitor.SingleResourceMultipleMetricCriteria'
        allOf: [
          {
            name: 'unavailable'
            criterionType: 'StaticThresholdCriterion'
            metricNamespace: 'Microsoft.Compute/virtualMachines'
            metricName: 'VmAvailabilityMetric'
            timeAggregation: 'Average'
            operator: 'LessThan'
            // At least 10 of 15 one-minute samples are 0: the average is 5/15 or lower.
            threshold: json('0.34')
          }
        ]
      }
      actions: [
        {
          actionGroupId: actionGroup.id
        }
      ]
    }
  }
]

resource budget 'Microsoft.Consumption/budgets@2023-11-01' = {
  name: 'budget-ci-runners'
  properties: {
    category: 'Cost'
    amount: budgetAmount
    timeGrain: 'Monthly'
    timePeriod: {
      startDate: budgetStartDate
    }
    notifications: {
      actual80Percent: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 80
        thresholdType: 'Actual'
        contactEmails: [
          alertEmail
        ]
      }
      actual100Percent: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 100
        thresholdType: 'Actual'
        contactEmails: [
          alertEmail
        ]
      }
    }
  }
}
