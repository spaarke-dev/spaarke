#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Deploy the self-hosted CI runner VMs (infrastructure/bicep/stacks/ci-runners.bicep).

.DESCRIPTION
    Project ci-self-hosting-r1, spec FR-13. Region, VM size and VM count come from
    infrastructure/bicep/parameters/ci-runners.bicepparam.

    It deploys only the VMs that do not exist yet: Azure refuses to change the custom data (cloud-init) of an existing
    VM. To bring a changed script or image to an existing VM, delete the VM and run this script again (README.md,
    "Rebuild a VM").

    Before deploying (and before a what-if) the script checks the vCPU quota of the VM family and of the region for
    the VMs it will create, and stops when it is short.

    Creating these resources is billed and needs the owner's approval. Without -WhatIf the script asks for
    confirmation (ConfirmImpact High); it creates the resource group first if it does not exist. The deployment
    is incremental: lowering vmCount does not delete a VM.

    It handles no secret: the SSH key is a public key, and runner registration is a separate, manual step.

.PARAMETER AdminPublicKeyPath
    Path to the SSH PUBLIC key file (ssh-ed25519 or ssh-rsa) of the VM administrator.

.PARAMETER ResourceGroup
    Resource group of the runners. Default: rg-spaarke-ci-runners.

.PARAMETER SubscriptionId
    Subscription to deploy into. Default: the az CLI's current subscription. Pass it rather than running
    `az account set` - the CLI context is shared by every session on the machine.

.PARAMETER VmNumber
    Deploy only these VMs, for example 2 or 1,2 (from 1 to vmCount of the parameter file). Default: every missing VM.
    A named VM that already exists is refused.

.PARAMETER WhatIf
    Run `az deployment group what-if`: show the planned changes and write nothing to Azure. The resource group
    must already exist.

.EXAMPLE
    pwsh ./scripts/ci-runners/Deploy-CiRunners.ps1 -AdminPublicKeyPath ~/.ssh/id_ed25519.pub -WhatIf

.EXAMPLE
    pwsh ./scripts/ci-runners/Deploy-CiRunners.ps1 -AdminPublicKeyPath ~/.ssh/id_ed25519.pub

.NOTES
    Exit codes: 1 az call failed; 2 bad public key file; 3 VM size not available; 4 vCPU quota short;
    5 -WhatIf but the resource group does not exist; 6 -VmNumber out of range or already deployed.
#>

[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory = $true)]
    [string]$AdminPublicKeyPath,

    [string]$ResourceGroup = 'rg-spaarke-ci-runners',

    # Strings, because `pwsh -File` hands over "1,2" as one string, which [int[]] would read as 12.
    [ValidatePattern('^[1-9]\d?(,[1-9]\d?)*$')]
    [string[]]$VmNumber,

    [string]$SubscriptionId
)

$ErrorActionPreference = 'Stop'

# Write-Error throws under ErrorActionPreference=Stop, so report and exit with the documented code instead.
function Exit-WithError([string]$Message, [int]$Code) {
    Write-Host "ERROR: $Message" -ForegroundColor Red
    exit $Code
}

function Assert-AzSucceeded([string]$What) {
    if ($LASTEXITCODE -ne 0) {
        Exit-WithError "$What failed (az exit $LASTEXITCODE)." 1
    }
}

# Every az call names the subscription when one was given (never `az account set`).
$subArgs = @(if ($SubscriptionId) { '--subscription', $SubscriptionId })
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$stack = Join-Path $repoRoot 'infrastructure/bicep/stacks/ci-runners.bicep'
$paramFile = Join-Path $repoRoot 'infrastructure/bicep/parameters/ci-runners.bicepparam'

# ---------------------------------------------------------------------------
# Public key: one line, public key only. Anything else (a private key above all) must never reach Azure.
# ---------------------------------------------------------------------------
if (-not (Test-Path -LiteralPath $AdminPublicKeyPath -PathType Leaf)) {
    Exit-WithError "SSH public key file not found: $AdminPublicKeyPath" 2
}
$publicKey = ([string](Get-Content -LiteralPath $AdminPublicKeyPath -Raw)).Trim()
if ($publicKey -notmatch '\A(ssh-ed25519|ssh-rsa) [A-Za-z0-9+/=]+( [^\r\n]*)?\z') {
    Exit-WithError "'$AdminPublicKeyPath' is not a single-line ssh-ed25519 or ssh-rsa PUBLIC key (usually the .pub file)." 2
}

# The parameter file reads the key and the VM numbers from these variables; they are restored when the script ends.
$previousKey = $env:CI_RUNNERS_ADMIN_PUBLIC_KEY
$previousNumbers = $env:CI_RUNNERS_VM_NUMBERS
$env:CI_RUNNERS_ADMIN_PUBLIC_KEY = $publicKey
$env:CI_RUNNERS_VM_NUMBERS = $null
try {
    # -----------------------------------------------------------------------
    # What the parameter file asks for (compiled locally; no Azure call)
    # -----------------------------------------------------------------------
    $compiled = Join-Path ([System.IO.Path]::GetTempPath()) "ci-runners-$([guid]::NewGuid().ToString('N')).json"
    try {
        az bicep build-params --file $paramFile --outfile $compiled
        Assert-AzSucceeded 'Compiling ci-runners.bicepparam'
        $parameters = (Get-Content -LiteralPath $compiled -Raw | ConvertFrom-Json).parameters
    } finally {
        Remove-Item -LiteralPath $compiled -ErrorAction SilentlyContinue -WhatIf:$false -Confirm:$false
    }
    $location = $parameters.location.value
    $vmSize = $parameters.vmSize.value
    $vmCount = [int]$parameters.vmCount.value

    $subscriptionName = az account show @subArgs --query name -o tsv
    Assert-AzSucceeded 'Reading the subscription'

    Write-Host 'Deploy-CiRunners.ps1 starting'
    Write-Host "  Subscription   : $subscriptionName"
    Write-Host "  ResourceGroup  : $ResourceGroup"
    Write-Host "  Location       : $location"
    Write-Host "  VMs wanted     : $vmCount x $vmSize"
    Write-Host "  Mode           : $(if ($WhatIfPreference) { 'what-if' } else { 'deploy' })"
    Write-Host ''

    $groupExists = az group exists @subArgs --name $ResourceGroup
    Assert-AzSucceeded 'Checking the resource group'
    $groupExists = "$groupExists".Trim() -eq 'true'

    # -----------------------------------------------------------------------
    # Which VMs: the missing ones, or the ones named with -VmNumber
    # -----------------------------------------------------------------------
    $existing = @()
    if ($groupExists) {
        $existing = @(az vm list @subArgs --resource-group $ResourceGroup -o json | ConvertFrom-Json)
        Assert-AzSucceeded 'Listing existing VMs'
    }
    $isDeployed = { param($Number) $existing.name -contains ('vm-ci-runner-{0:d2}' -f $Number) }

    if ($VmNumber) {
        $numbers = @($VmNumber -split ',' | ForEach-Object { [int]$_ } | Sort-Object -Unique)
        foreach ($number in $numbers) {
            if ($number -gt $vmCount) {
                Exit-WithError "-VmNumber $number is out of range: ci-runners.bicepparam sets vmCount = $vmCount." 6
            }
            if (& $isDeployed $number) {
                Exit-WithError ("vm-ci-runner-{0:d2} already exists, and Azure refuses to change its custom data. " -f $number +
                    "Nothing was deployed. To rebuild it, delete it first (scripts/ci-runners/README.md, 'Rebuild a VM').") 6
            }
        }
    } else {
        $numbers = @(1..$vmCount | Where-Object { -not (& $isDeployed $_) })
    }
    foreach ($vm in ($existing | Where-Object { $_.name -like 'vm-ci-runner-*' })) {
        Write-Host "  Exists         : $($vm.name) ($($vm.provisioningState)); not changed"
    }
    if (-not $numbers) {
        Write-Host "All $vmCount VM(s) exist: nothing to deploy. To rebuild one, delete it first (scripts/ci-runners/README.md)."
        exit 0
    }
    $names = ($numbers | ForEach-Object { 'vm-ci-runner-{0:d2}' -f $_ }) -join ', '
    Write-Host "  To deploy      : $names"
    $env:CI_RUNNERS_VM_NUMBERS = ConvertTo-Json -InputObject $numbers -Compress

    # -----------------------------------------------------------------------
    # vCPU quota: VM family and region
    # -----------------------------------------------------------------------
    $skus = @(az vm list-skus @subArgs --location $location --resource-type virtualMachines -o json | ConvertFrom-Json)
    Assert-AzSucceeded 'Listing VM sizes'

    function Get-SizeInfo([string]$Name) {
        $sku = $skus | Where-Object { $_.name -eq $Name } | Select-Object -First 1
        if (-not $sku) { return $null }
        $vcpus = ($sku.capabilities | Where-Object { $_.name -eq 'vCPUs' } | Select-Object -First 1).value
        return [pscustomobject]@{ Family = $sku.family; VCpus = [int]$vcpus }
    }

    $target = Get-SizeInfo $vmSize
    if (-not $target) {
        Exit-WithError "VM size $vmSize is not available to this subscription in $location." 3
    }

    # Only new VMs are deployed, so the vCPUs that existing runners hold are never asked for again.
    $needed = $target.VCpus * $numbers.Count

    $usage = @(az vm list-usage @subArgs --location $location -o json | ConvertFrom-Json)
    Assert-AzSucceeded 'Reading vCPU usage'

    foreach ($check in @(
            @{ Name = $target.Family; Label = "family $($target.Family)"; Needed = $needed },
            @{ Name = 'cores'; Label = "family $($target.Family) (total regional vCPUs)"; Needed = $needed })) {
        $entry = $usage | Where-Object { $_.name.value -eq $check.Name } | Select-Object -First 1
        if (-not $entry) {
            Exit-WithError "No vCPU quota entry '$($check.Name)' in $location; cannot confirm quota for $($check.Label)." 4
        }
        $available = [int]$entry.limit - [int]$entry.currentValue
        if ($check.Needed -gt $available) {
            Exit-WithError ("vCPU quota short in $location for $($check.Label): need $($check.Needed) vCPUs, " +
                "$available available (limit $($entry.limit), in use $($entry.currentValue)). " +
                'Nothing was deployed. Request a quota increase, or change the parameter file.') 4
        }
        Write-Host "  Quota ok       : $($check.Label) needs $($check.Needed), $available available"
    }

    # -----------------------------------------------------------------------
    # What-if, or deploy after confirmation
    # -----------------------------------------------------------------------
    if ($WhatIfPreference) {
        if (-not $groupExists) {
            Exit-WithError ("Resource group '$ResourceGroup' does not exist, and what-if needs it. Creating it needs " +
                "the owner's approval: az group create --name $ResourceGroup --location $location") 5
        }
        az deployment group what-if @subArgs `
            --resource-group $ResourceGroup `
            --template-file $stack `
            --parameters $paramFile
        Assert-AzSucceeded 'What-if'
    } elseif ($PSCmdlet.ShouldProcess("$names ($vmSize) in $ResourceGroup ($subscriptionName)", 'Create billed CI runner resources (ci-runners.bicep)')) {
        if (-not $groupExists) {
            az group create @subArgs --name $ResourceGroup --location $location --output none
            Assert-AzSucceeded 'Creating the resource group'
        }
        az deployment group create @subArgs `
            --resource-group $ResourceGroup `
            --template-file $stack `
            --parameters $paramFile `
            --query 'properties.outputs' -o json
        Assert-AzSucceeded 'Bicep deploy'
    } else {
        Write-Host 'Not confirmed: nothing was deployed.'
    }
} finally {
    $env:CI_RUNNERS_ADMIN_PUBLIC_KEY = $previousKey
    $env:CI_RUNNERS_VM_NUMBERS = $previousNumbers
}

Write-Host ''
Write-Host 'Deploy-CiRunners.ps1 finished.'
exit 0
