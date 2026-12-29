# Deploy-ControlPlane.ps1: the Worker is not made live while production's .Api stays on its earlier build
# (must-fire and must-not-fire controls; deployment guide 7.6).
# Run: Invoke-Pester -Path tests/scripts/Deploy-ControlPlane.Tests.ps1 (Pester 5; CI pins 5.7.1).
# The script runs from a copy in TestDrive with az, the health request and Start-Sleep replaced: no Azure, no network, no build.

BeforeAll {
    $root = Join-Path $TestDrive 'repo'
    foreach ($dir in 'scripts/provisioning', 'deploy/controlplane-api-publish', 'deploy/controlplane-worker-publish',
        'src/server/services/Sprk.Provisioning.ControlPlane.Api', 'src/server/services/Sprk.Provisioning.ControlPlane.Worker') {
        New-Item -ItemType Directory -Path (Join-Path $root $dir) -Force | Out-Null
    }
    foreach ($name in 'api', 'worker') { Set-Content -Path (Join-Path $root "deploy/controlplane-$name-publish/app.txt") -Value $name }
    Copy-Item (Join-Path $PSScriptRoot '..' '..' 'scripts' 'provisioning' 'Deploy-ControlPlane.ps1') (Join-Path $root 'scripts/provisioning')
    $script:Copy = Join-Path $root 'scripts/provisioning/Deploy-ControlPlane.ps1'

    $script:Harness = Join-Path $TestDrive 'harness.ps1'
    Set-Content -Path $script:Harness -Value @'
param([string]$Script, [string]$Arguments, [string]$UnhealthyUrl)
function global:az {
    $global:LASTEXITCODE = 0
    $line = $args -join ' '
    Write-Host "AZ> $line"
    switch -Regex ($line) {
        '^--version' { 'azure-cli 2.0' }
        '^account show' { '{"id":"00000000-0000-0000-0000-000000000001","name":"test","user":{"name":"test"}}' }
        '^(identity|resource) show' { '/uami' }
        'appsettings list' { 'ReservedTenants__SpaarkeTenantId'; 'ReservedTenants__CiamTenantIds__0' }
    }
}
function global:Start-Sleep { }
function global:Invoke-RestMethod { param($Uri) if ($UnhealthyUrl -and $Uri -match $UnhealthyUrl) { throw 'unhealthy' } 'ok' }
Invoke-Expression "& '$Script' -SkipBuild -SkipQueueVerification -SkipConfigVerification -MaxHealthCheckRetries 1 -Confirm:`$false $Arguments"
exit $LASTEXITCODE
'@

    function Invoke-Deploy([string]$Arguments, [string]$UnhealthyUrl = '') {
        $out = & pwsh -NoProfile -NonInteractive -File $script:Harness -Script $script:Copy -Arguments $Arguments -UnhealthyUrl $UnhealthyUrl 2>&1
        [pscustomobject]@{ Code = $LASTEXITCODE; Output = (($out | ForEach-Object { "$_" }) -join "`n") }
    }
    $script:WorkerStop = 'AZ> webapp stop .*controlplane-worker-dev'
    $script:Swap = 'AZ> webapp deployment slot swap'
}

Describe 'Deploy-ControlPlane must fire' {
    It 'refuses <Arguments> before any Azure call' -ForEach @(
        @{ Arguments = '' }
        @{ Arguments = '-Target Both' }
        @{ Arguments = '-Target Worker' }
        @{ Arguments = '-Target Worker -Swap' }
    ) {
        $r = Invoke-Deploy $Arguments
        $r.Code | Should -Not -Be 0
        $r.Output | Should -Match 'makes the Worker live'
        $r.Output | Should -Not -Match 'AZ>'
    }
    It 'leaves the Worker alone when the new .Api did not reach production (<Unhealthy>)' -ForEach @(
        @{ Unhealthy = 'dev-staging'; Swaps = 0 }
        @{ Unhealthy = 'controlplane-dev\.'; Swaps = 2 }   # the swap, and the swap back
    ) {
        $r = Invoke-Deploy '-Swap' $Unhealthy
        $r.Code | Should -Be 1
        $r.Output | Should -Match 'Worker NOT deployed'
        $r.Output | Should -Not -Match $script:WorkerStop
        [regex]::Matches($r.Output, $script:Swap).Count | Should -Be $Swaps
    }
    It 'says so in a dry run, which still runs' {
        $r = Invoke-Deploy '-WhatIf'
        $r.Code | Should -Be 0
        $r.Output | Should -Match 'Would be refused'
        $r.Output | Should -Not -Match $script:WorkerStop
    }
}

Describe 'Deploy-ControlPlane must not fire' {
    It 'deploys the Worker after the swap' {
        $r = Invoke-Deploy '-Swap'
        $r.Code | Should -Be 0 -Because $r.Output
        $r.Output.IndexOf('AZ> webapp deployment slot swap') | Should -BeGreaterThan -1
        $r.Output.IndexOf('AZ> webapp stop') | Should -BeGreaterThan $r.Output.IndexOf('AZ> webapp deployment slot swap')
    }
    It 'accepts <Arguments>' -ForEach @(
        @{ Arguments = '-Target Worker -WorkerWithoutApi'; Worker = $true }
        @{ Arguments = '-WorkerWithoutApi'; Worker = $true }
        @{ Arguments = '-Target Api'; Worker = $false }
    ) {
        $r = Invoke-Deploy $Arguments
        $r.Code | Should -Be 0 -Because $r.Output
        ($r.Output -match $script:WorkerStop) | Should -Be $Worker
    }
}
