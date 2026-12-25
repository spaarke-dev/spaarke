// infrastructure/bicep/parameters/ci-runners.bicepparam
// The CI runner stack (stacks/ci-runners.bicep). This file decides region, size and count;
// scripts/ci-runners/Deploy-CiRunners.ps1 reads them from here for its quota check.
// No secret and no runner registration token belongs in this file.

using '../stacks/ci-runners.bicep'

param location = 'eastus'
param vmSize = 'Standard_D16ads_v6'
param vmCount = 1
param osDiskSizeGb = 128

// The VMs of this deployment, set by Deploy-CiRunners.ps1 (a JSON array, such as [2]). Unset: all vmCount VMs.
param vmNumbers = json(readEnvironmentVariable('CI_RUNNERS_VM_NUMBERS', '[]'))

// The administrator's SSH PUBLIC key, set by Deploy-CiRunners.ps1 from -AdminPublicKeyPath. No key is committed.
// Empty when unset, so that CI can compile this file; Azure refuses an empty key at deployment.
param adminPublicKey = readEnvironmentVariable('CI_RUNNERS_ADMIN_PUBLIC_KEY', '')

// Alerts and budget: no default in the stack. Set all three in the shell before Deploy-CiRunners.ps1 (it inherits them).
// If one is unset this file still compiles (for CI), and Azure refuses the deployment: an unset amount or address makes
// the amount 0, below the stack's minimum of 1, and an unset start date is empty, shorter than the stack allows.
// The 0 goes through int() on purpose: Bicep rejects a literal below the minimum at compile time.
param budgetAmount = int(empty(readEnvironmentVariable('CRITICAL_ALERTS_EMAIL', '')) ? '0' : readEnvironmentVariable('CI_RUNNERS_BUDGET_AMOUNT', '0'))
param criticalAlertsEmail = readEnvironmentVariable('CRITICAL_ALERTS_EMAIL', 'CRITICAL_ALERTS_EMAIL-is-not-set')
// The first day of the month of the first deployment (yyyy-MM-01); never change it afterwards, also not on a redeploy.
// any() on purpose: like int() above, it keeps Bicep from rejecting the empty value of CI at compile time.
param budgetStartDate = any(readEnvironmentVariable('CI_RUNNERS_BUDGET_START_DATE', ''))

param tags = {
  application: 'spaarke'
  component: 'ci-runners'
  managedBy: 'bicep'
}
