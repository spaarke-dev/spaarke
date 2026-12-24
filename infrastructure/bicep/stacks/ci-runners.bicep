// infrastructure/bicep/stacks/ci-runners.bicep
// Self-hosted CI runners (projects/ci-self-hosting-r1 design section 2.2; spec FR-13).
// Deploy with scripts/ci-runners/Deploy-CiRunners.ps1 into the rg-spaarke-ci-runners resource group. The deployment is
// incremental: lowering vmCount does not delete a VM.
//
// Azure refuses to change the custom data (cloud-init) of an existing VM, so a deployment that includes an existing VM
// fails after any change to the runner scripts. vmNumbers names the VMs of one deployment; Deploy-CiRunners.ps1 passes
// the missing ones. A new script version reaches an existing VM by deleting and recreating it (scripts/ci-runners/README.md).
//
// The VMs hold no Azure identity and accept no inbound traffic.
// Enforced by: tests/Spaarke.ArchTests/CiRunnerBicepGuardTests.cs

targetScope = 'resourceGroup'

// ============================================================================
// PARAMETERS
// ============================================================================

@description('Azure region for every resource')
param location string = 'eastus'

@description('VM size')
param vmSize string = 'Standard_D16ads_v5'

@description('Number of runner VMs. The burst VM is the second instance.')
@minValue(1)
param vmCount int = 1

@description('Numbers of the VMs to deploy now, from 1. Empty: all of them (1 to vmCount), which is right only when none exists.')
param vmNumbers int[] = []

@description('OS disk size in GiB (Premium SSD)')
param osDiskSizeGb int = 128

@description('SSH public key of the administrator (required; password authentication is disabled). A public key, not a secret.')
param adminPublicKey string

@description('Monthly cost budget of the resource group, in the billing currency. No default: the owner sets it.')
@minValue(1)
param budgetAmount int

@description('Address for the runner alerts and the 80% and 100% budget notifications (the CRITICAL_ALERTS_EMAIL convention).')
@minLength(3)
param criticalAlertsEmail string

@description('Start of the budget period (yyyy-MM-01): the first day of the month of the first deployment; never change it afterwards. No default: a date taken from the deployment time would change an existing budget on a redeploy in a later month.')
@minLength(10)
@maxLength(10)
param budgetStartDate string

@description('Tags applied to all resources')
param tags object = {
  application: 'spaarke'
  component: 'ci-runners'
  managedBy: 'bicep'
}

var selectedVmNumbers = empty(vmNumbers) ? range(1, vmCount) : vmNumbers

// ============================================================================
// RUNNER VMS
// ============================================================================

// One at a time: every instance declares the same virtual network and network security group.
@batchSize(1)
module runners '../modules/ci-runner-vm.bicep' = [for vmNumber in selectedVmNumbers: {
  name: 'ci-runner-vm-${vmNumber}'
  params: {
    location: location
    vmNumber: vmNumber
    vmSize: vmSize
    osDiskSizeGb: osDiskSizeGb
    adminUsername: 'ciadmin'
    adminPublicKey: adminPublicKey
    tags: tags
  }
}]

// ============================================================================
// ALERTS AND BUDGET
// ============================================================================

// Heartbeat alerts for the VMs of this deployment (each VM's alert arrives with the deployment that creates it).
module alerts '../modules/ci-runner-alerts.bicep' = {
  name: 'ci-runner-alerts'
  params: {
    vmNumbers: selectedVmNumbers
    alertEmail: criticalAlertsEmail
    budgetAmount: budgetAmount
    budgetStartDate: budgetStartDate
    tags: tags
  }
  dependsOn: [
    runners
  ]
}

// ============================================================================
// OUTPUTS
// ============================================================================

output vms array = [for index in range(0, length(selectedVmNumbers)): {
  name: runners[index].outputs.vmName
  id: runners[index].outputs.vmId
  privateIp: runners[index].outputs.privateIp
}]
