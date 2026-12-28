#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Redeploy one CI runner VM (`az vm redeploy`) and keep its runner registration.

.DESCRIPTION
    A redeploy moves the VM to another host: the OS disk stays, the local temp disk is wiped. The script first stops the
    runners and copies each runner's .runner, .credentials and .credentials_rsaparams to a root-only folder on the OS
    disk, redeploys, then puts them back, installs the newest runner application and starts the runners. The files never
    leave the VM. The local disk is prepared again by spaarke-ci-boot.service. The runners are disabled as well as
    stopped, so that they do not start at boot, before the restore. If this script is interrupted, run
    `/opt/spaarke-ci/bootstrap.sh --restore-registration` on the VM: until then no runner starts.

    Run it at least every 30 days: the runners do not update themselves (their directory is read-only for jobs), and
    GitHub sends no job to a runner that is more than 30 days behind a release.

    It refuses while a job is running, unless -Force is given. It does not rebuild the OS and does not re-run
    cloud-init; deleting and recreating the VM loses the OS disk, and then the runners must be registered again.

.EXAMPLE
    pwsh ./scripts/ci-runners/Redeploy-CiRunner.ps1 -SubscriptionId <id>
#>
[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
param(
    [string]$ResourceGroup = 'rg-spaarke-ci-runners',
    [string]$VMName = 'vm-ci-runner-01',
    [string]$SubscriptionId,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$subArgs = @(if ($SubscriptionId) { '--subscription', $SubscriptionId })

# Runs a shell script on the VM; throws unless it reached its end. run-command reports success even when it did not.
function Invoke-VmScript([string]$Script) {
    $file = Join-Path ([System.IO.Path]::GetTempPath()) "ci-runner-$([guid]::NewGuid().ToString('N')).sh"
    try {
        [System.IO.File]::WriteAllText($file, "$Script && echo spaarke-ci-ok")
        $json = az vm run-command invoke @subArgs --resource-group $ResourceGroup --name $VMName `
            --command-id RunShellScript --scripts "@$file" -o json
        if ($LASTEXITCODE -ne 0) { throw "az vm run-command failed (exit $LASTEXITCODE)." }
        $message = ($json | ConvertFrom-Json).value[0].message
        Write-Host $message
        if ($message -notmatch '(?m)^spaarke-ci-ok\s*$') { throw "The script did not complete on ${VMName}: $Script" }
    } finally {
        Remove-Item -LiteralPath $file -ErrorAction SilentlyContinue -WhatIf:$false -Confirm:$false
    }
}

if (-not $PSCmdlet.ShouldProcess("$VMName in $ResourceGroup", 'Stop the runners and redeploy the VM')) {
    return
}

$restore = 'systemctl start spaarke-ci-boot.service && /opt/spaarke-ci/bootstrap.sh --restore-registration'
$forceFlag = if ($Force) { ' --force' } else { '' }
try {
    Invoke-VmScript "/opt/spaarke-ci/bootstrap.sh --backup-registration$forceFlag"
} catch {
    # A refusal ("a job is running") changed nothing, and a backup that fails starts the runners again itself. Without an
    # answer from the VM the backup may have completed. The restore itself refuses while a job runs.
    if ($_.Exception.Message -notlike 'The script did not complete*') {
        try { Invoke-VmScript $restore } catch { Write-Warning "The runners of $VMName may be stopped: $($_.Exception.Message)" }
    }
    throw
}
try {
    az vm redeploy @subArgs --resource-group $ResourceGroup --name $VMName
    if ($LASTEXITCODE -ne 0) { throw "az vm redeploy failed (exit $LASTEXITCODE)." }
} finally {
    # Also after a failed redeploy: the runners were stopped and must run again.
    Invoke-VmScript $restore
}
Write-Host "$VMName redeployed; runners restored."
