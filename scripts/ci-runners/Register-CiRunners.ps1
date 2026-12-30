#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Register the runner slots of one CI VM. An owner step, run only after the repository is private.

.DESCRIPTION
    The VM accepts no inbound connection, and `az vm run-command` stores and echoes the script it is given. So the
    registration token never goes into a run-command in clear:
      1. the VM creates a one-use key pair in memory and returns the public key;
      2. you type the token (hidden); it is encrypted here with that public key;
      3. run-command carries only the encrypted text; register-runners.sh on the VM decrypts it in a pipe and the
         private key is deleted.
    The token is never on a command line, in a file or in output, on this machine or on the VM.

    Get the token from the repository: Settings > Actions > Runners > New self-hosted runner. It expires after one hour.

.EXAMPLE
    pwsh ./scripts/ci-runners/Register-CiRunners.ps1 -SubscriptionId <id>
#>
[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
param(
    [string]$ResourceGroup = 'rg-spaarke-ci-runners',
    [string]$VMName = 'vm-ci-runner-01',
    [ValidatePattern('^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$')]
    [string]$Repository = 'spaarke-dev/spaarke',
    [string]$SubscriptionId
)

$ErrorActionPreference = 'Stop'
$subArgs = @(if ($SubscriptionId) { '--subscription', $SubscriptionId })

# Runs a shell script on the VM and returns its output. The script goes through a file to avoid az.cmd quoting.
function Invoke-VmScript([string]$Script) {
    $file = Join-Path ([System.IO.Path]::GetTempPath()) "ci-runner-$([guid]::NewGuid().ToString('N')).sh"
    try {
        [System.IO.File]::WriteAllText($file, $Script)
        $json = az vm run-command invoke @subArgs --resource-group $ResourceGroup --name $VMName `
            --command-id RunShellScript --scripts "@$file" -o json
        if ($LASTEXITCODE -ne 0) { throw "az vm run-command failed (exit $LASTEXITCODE)." }
        return ($json | ConvertFrom-Json).value[0].message
    } finally {
        Remove-Item -LiteralPath $file -ErrorAction SilentlyContinue -WhatIf:$false -Confirm:$false
    }
}

if (-not $PSCmdlet.ShouldProcess("$VMName in $ResourceGroup", "Register self-hosted runners for $Repository")) {
    return
}

$keyOutput = Invoke-VmScript '/opt/spaarke-ci/register-runners.sh --new-key'
$pem = [regex]::Match($keyOutput, '-----BEGIN PUBLIC KEY-----[\s\S]+?-----END PUBLIC KEY-----').Value
if (-not $pem) { throw "The VM returned no public key:`n$keyOutput" }

$secure = Read-Host 'Registration token (hidden)' -AsSecureString
$rsa = [System.Security.Cryptography.RSA]::Create()
$rsa.ImportFromPem($pem)
$bytes = [System.Text.Encoding]::UTF8.GetBytes([System.Net.NetworkCredential]::new('', $secure).Password.Trim())
if ($bytes.Length -eq 0) { throw 'No token entered.' }
try {
    $sealed = [Convert]::ToBase64String($rsa.Encrypt($bytes, [System.Security.Cryptography.RSAEncryptionPadding]::OaepSHA256))
} finally {
    [Array]::Clear($bytes, 0, $bytes.Length)
    $rsa.Dispose()
}

$result = Invoke-VmScript ("printf '%s\n' '$sealed' | /opt/spaarke-ci/register-runners.sh --sealed " +
    "--url https://github.com/$Repository && echo spaarke-ci-ok")
Write-Host $result
# run-command reports success even when the script failed, so look for the marker.
if ($result -notmatch '(?m)^spaarke-ci-ok\s*$') { throw 'Registration did not complete; see the output above.' }
