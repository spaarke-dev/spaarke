# Tests for scripts/ci-runners/Redeploy-CiRunner.ps1 (ci-self-hosting-r1 task 031): when the runners are started again.
# Run: Invoke-Pester -Path scripts/ci-runners/tests/Redeploy-CiRunner.Tests.ps1 (Pester 5; CI pins 5.7.1).
#
# `az` is a function that stands in for Azure and records every call and the script a run-command sends: no sign-in, no
# network. What bootstrap.sh does on the VM is covered by test_hooks.sh.

BeforeAll {
    $script:ScriptPath = (Resolve-Path (Join-Path $PSScriptRoot '..' 'Redeploy-CiRunner.ps1')).Path

    # Global, because the script under test runs in its own scope.
    function global:az {
        $global:LASTEXITCODE = 0
        if ($args[0] -eq 'vm' -and $args[1] -eq 'redeploy') {
            $global:CiAz.Calls.Add('redeploy')
            $global:LASTEXITCODE = $global:CiAz.RedeployExit
            return
        }
        if ("$($args[0..2])" -ne 'vm run-command invoke') { throw "Unexpected az call: $args" }
        $file = $args[$args.IndexOf('--scripts') + 1].Substring(1)
        $step = if ((Get-Content -Raw -LiteralPath $file) -match '--(backup|restore)-registration( --force)?') { "$($Matches[1])$($Matches[2])" }
        $global:CiAz.Calls.Add($step)
        if ($step -like 'backup*' -and $global:CiAz.Backup -eq 'no answer') { $global:LASTEXITCODE = 1; return }
        $message = if ($step -like 'backup*' -and $global:CiAz.Backup -eq 'refused') { 'spaarke-ci: a job is running' } else { "done`nspaarke-ci-ok" }
        ConvertTo-Json -Depth 5 -InputObject @{ value = @(@{ message = $message }) }
    }

    function Invoke-Redeploy([hashtable]$Parameters = @{}) {
        & $script:ScriptPath -Confirm:$false @Parameters *>&1 | Out-Null
    }
}

AfterAll {
    Remove-Item Function:\az -ErrorAction SilentlyContinue
    Remove-Variable -Name CiAz -Scope Global -ErrorAction SilentlyContinue
}

Describe 'Redeploy-CiRunner.ps1' {
    BeforeEach {
        $global:CiAz = @{ Calls = [System.Collections.Generic.List[string]]::new(); Backup = 'ok'; RedeployExit = 0 }
    }

    It 'backs up, redeploys and restores' {
        Invoke-Redeploy
        $global:CiAz.Calls | Should -Be @('backup', 'redeploy', 'restore')
    }

    It 'passes -Force to the backup only: after the redeploy no job can be running' {
        Invoke-Redeploy @{ Force = $true }
        $global:CiAz.Calls | Should -Be @('backup --force', 'redeploy', 'restore')
    }

    It 'touches nothing more when the VM refuses because a job is running' {
        $global:CiAz.Backup = 'refused'
        { Invoke-Redeploy } | Should -Throw '*did not complete*'
        $global:CiAz.Calls | Should -Be @('backup')
    }

    It 'starts the runners again when the VM gave no answer to the backup' {
        $global:CiAz.Backup = 'no answer'
        { Invoke-Redeploy } | Should -Throw '*run-command failed*'
        $global:CiAz.Calls | Should -Be @('backup', 'restore')
    }

    It 'starts the runners again when the redeploy fails' {
        $global:CiAz.RedeployExit = 1
        { Invoke-Redeploy } | Should -Throw '*redeploy failed*'
        $global:CiAz.Calls | Should -Be @('backup', 'redeploy', 'restore')
    }

    It 'does nothing with -WhatIf' {
        & $script:ScriptPath -WhatIf *>&1 | Out-Null
        $global:CiAz.Calls | Should -BeNullOrEmpty
    }
}
