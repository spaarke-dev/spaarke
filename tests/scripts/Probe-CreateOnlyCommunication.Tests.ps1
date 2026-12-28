# Pester 5.7.1. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Probe-CreateOnlyCommunication.Tests.ps1
# spaarke-rules-engine-r1 task 407b, uac-r2 pass 1 F1-a: scripts/Probe-CreateOnlyCommunication.ps1 probes the create-only write
# (If-None-Match: *) on sprk_communication in DEV. The live -Apply run is the coordinator's; this proves the DRY RUN ONLY: it prints the four
# steps, requests no token and makes no call (az and Invoke-WebRequest are shadowed to fail the test if touched), and refuses bad arguments.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:ScriptPath = Join-Path $script:RepoRoot 'scripts' 'Probe-CreateOnlyCommunication.ps1'
    . $script:ScriptPath   # dot-sourced: the functions only

    $script:Url = 'https://spaarkedev1.crm.dynamics.com'
    function script:Invoke-DryRun([string]$Url, [string]$Sdk) {
        $script:Exit = $null
        $script:Out = (& { $script:Exit = Invoke-CreateOnlyProbe -EnvironmentUrl $Url -SdkWhoAmIUserId $Sdk } *>&1 | Out-String)
        return $script:Exit
    }
}

Describe 'Probe-CreateOnlyCommunication dry run (no -Apply)' {
    BeforeEach {
        Mock Invoke-ProbeAz { throw 'the dry run must not request a token' }
        Mock Invoke-ProbeDv { throw 'the dry run must not call Dataverse' }
        Mock Invoke-WebRequest { throw 'the dry run must not call the network' }
    }

    It 'prints the four steps in order and exits 0' {
        Invoke-DryRun $script:Url | Should -Be 0
        $script:Out | Should -Match 'DRY RUN'
        $lines = $script:Out -split "`r?`n" | Where-Object { $_ -match '^Step \d' }
        $lines.Count | Should -Be 4
        $lines[0] | Should -Match '^Step 1: PATCH https://spaarkedev1\.crm\.dynamics\.com/api/data/v9\.2/sprk_communications\([0-9a-f-]{36}\)  If-None-Match: \*.*expect 204'
        $lines[1] | Should -Match '^Step 2: PATCH .*If-None-Match: \*.*expect 412.*error\.code'
        $lines[2] | Should -Match '^Step 3: GET .*\?\$select=_createdby_value.*WhoAmI'
        $lines[3] | Should -Match '^Step 4 \(finally\): DELETE .*only when step 1 created it'
    }

    It 'names one probe id across every step' {
        Invoke-DryRun $script:Url | Out-Null
        $ids = [regex]::Matches($script:Out, 'sprk_communications\(([0-9a-f-]{36})\)') | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique
        @($ids).Count | Should -Be 1
    }

    It 'requests no token and makes no call' {
        Invoke-DryRun $script:Url | Should -Be 0
        Should -Invoke Invoke-ProbeAz -Times 0 -Exactly
        Should -Invoke Invoke-ProbeDv -Times 0 -Exactly
        Should -Invoke Invoke-WebRequest -Times 0 -Exactly
    }

    It 'trims a trailing slash from the environment URL' {
        Invoke-DryRun "$($script:Url)/" | Should -Be 0
        $script:Out | Should -Match 'https://spaarkedev1\.crm\.dynamics\.com/api/data/v9\.2/sprk_communications\('
        $script:Out | Should -Not -Match '\.com//api'
    }

    It 'refuses a non-https, pathed or empty URL with exit 2 and no call' -TestCases @(
        @{ Bad = 'http://spaarkedev1.crm.dynamics.com' }
        @{ Bad = 'https://spaarkedev1.crm.dynamics.com/main.aspx' }
        @{ Bad = 'spaarkedev1' }
        @{ Bad = '' }
    ) {
        Invoke-DryRun $Bad | Should -Be 2
        $script:Out | Should -Match 'Refused: -EnvironmentUrl'
        Should -Invoke Invoke-ProbeAz -Times 0 -Exactly
    }

    It 'refuses a -SdkWhoAmIUserId that is not a Guid with exit 2' {
        Invoke-DryRun $script:Url 'not-a-guid' | Should -Be 2
        $script:Out | Should -Match 'Refused: -SdkWhoAmIUserId'
    }

    It 'runs end to end as a child pwsh without -Apply and prints the plan' {
        $out = & pwsh -NoProfile -File $script:ScriptPath -EnvironmentUrl $script:Url 2>&1 | Out-String
        $LASTEXITCODE | Should -Be 0
        $out | Should -Match 'DRY RUN'
        $out | Should -Match 'Step 4 \(finally\)'
    }
}
