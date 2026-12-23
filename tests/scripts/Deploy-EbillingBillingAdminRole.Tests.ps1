# Pester 5.7.1. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Deploy-EbillingBillingAdminRole.Tests.ps1
# ebilling-r1 ISS-084 (uac-r2 ruling 2026-12-22): the rateCardGrants list of config/billing-admin-role-grants.json. The whole script runs in a
# child pwsh over a fake Dataverse (tests/scripts/fixtures/Invoke-BillingAdminRoleAgainstFake.ps1): no network, no token. Pins: a plain run
# adds exactly the three Create markers at Basic, -WhatIf only prints them, -Verify reports a missing one, and any other privilege of the role
# on the three tables fails -Verify and stops a plain run; a grants file without the list stops the run before anything is read.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:Script = Join-Path $script:RepoRoot 'scripts' 'ebilling' 'Deploy-EbillingBillingAdminRole.ps1'
    $script:Fixture = Join-Path $PSScriptRoot 'fixtures' 'Invoke-BillingAdminRoleAgainstFake.ps1'
    $script:Markers = 'prvCreatesprk_ratecard', 'prvCreatesprk_ratecardrate', 'prvCreatesprk_Timekeeper'
    $script:WithoutMarkers = ($script:Markers | ForEach-Object { "$_=" }) -join ','

    function Invoke-AgainstFake([string]$Mode, [string]$Change = '', [string]$ScriptPath = $script:Script, [string[]]$More = @()) {
        $lines = @(& pwsh -NoProfile -File $script:Fixture -ScriptPath $ScriptPath -Mode $Mode -Change $Change @More 2>&1 | ForEach-Object { "$_" })
        [pscustomobject]@{
            Exit   = [int]((@($lines -match '^RUNNER-EXIT: ')[0]) -replace '^RUNNER-EXIT: ', '')
            Added  = @($lines -match '^RUNNER-ADD: ' -replace '^RUNNER-ADD: ', '' | Sort-Object)
            Holds  = @($lines -match '^RUNNER-HOLDS: ' -replace '^RUNNER-HOLDS: ', '' | Sort-Object)
            Output = $lines -join "`n"
        }
    }
    $script:AtBasic = @($script:Markers | ForEach-Object { "$_ Basic" } | Sort-Object)
}

Describe 'Deploy-EbillingBillingAdminRole.ps1 rate card grants (ISS-084)' {
    It 'a plain run adds exactly the three Create markers at Basic' {
        $r = Invoke-AgainstFake Apply $script:WithoutMarkers
        $r.Exit | Should -Be 0 -Because $r.Output
        $r.Added | Should -Be $script:AtBasic
        $r.Holds | Should -Be $script:AtBasic
    }

    It 'a plain run over a role that holds them writes nothing' {
        $r = Invoke-AgainstFake Apply
        $r.Exit | Should -Be 0 -Because $r.Output
        $r.Added | Should -BeNullOrEmpty
    }

    It '-WhatIf prints the three markers and writes nothing' {
        $r = Invoke-AgainstFake WhatIf $script:WithoutMarkers
        $r.Exit | Should -Be 0 -Because $r.Output
        $r.Added | Should -BeNullOrEmpty
        foreach ($m in $script:Markers) { $r.Output | Should -Match "WOULD ADD $m\s+Basic" }
    }

    It '-Verify passes when the role holds them (must-not-fire control)' {
        $r = Invoke-AgainstFake Verify
        $r.Exit | Should -Be 0 -Because $r.Output
        $r.Output | Should -Match 'VERIFY PASS'
    }

    It '-Verify fails when <_> is missing' -ForEach 'prvCreatesprk_ratecard', 'prvCreatesprk_ratecardrate', 'prvCreatesprk_Timekeeper' {
        $r = Invoke-AgainstFake Verify "$_="
        $r.Exit | Should -Be 1
        $r.Output | Should -Match "GAP  .* lacks $_ at Basic"
    }

    It '-Verify fails, and a plain run stops with nothing written, when the role also holds <_>' -ForEach @(
        'prvWritesprk_ratecard', 'prvWritesprk_ratecardrate', 'prvWritesprk_Timekeeper', 'prvAppendsprk_ratecardrate',
        'prvAppendTosprk_ratecard', 'prvAssignsprk_Timekeeper', 'prvSharesprk_ratecard', 'prvDeletesprk_ratecardrate', 'prvReadsprk_ratecard') {
        $verify = Invoke-AgainstFake Verify "$_=Basic"
        $verify.Exit | Should -Be 1
        $verify.Output | Should -Match "GAP  .* holds $_ \(Basic\)"

        $apply = Invoke-AgainstFake Apply "$($script:WithoutMarkers),$_=Basic"
        $apply.Exit | Should -Be 2 -Because $apply.Output
        $apply.Added | Should -BeNullOrEmpty
    }

    It '-Verify fails when a marker is held deeper than Basic' {
        $r = Invoke-AgainstFake Verify 'prvCreatesprk_ratecard=Deep'
        $r.Exit | Should -Be 1
        $r.Output | Should -Match 'prvCreatesprk_ratecard at Deep \(wanted Basic\)'
    }

    It 'stops when the live schema name is not the one the file gives (the casing the routes ask for)' {
        $r = Invoke-AgainstFake Apply $script:WithoutMarkers -More '-TimekeeperSchema', 'sprk_timekeeper'
        $r.Exit | Should -Be 2 -Because $r.Output
        $r.Output | Should -Match "sprk_timekeeper has schema name 'sprk_timekeeper', not 'sprk_Timekeeper'"
        $r.Added | Should -BeNullOrEmpty
    }

    It 'fails closed (exit 1, nothing read) in every mode when the list is <_>' -ForEach 'missing', 'empty', 'without a schema name' {
        $copy = Join-Path $TestDrive ($_ -replace ' ', '-')
        foreach ($d in 'scripts/ebilling', 'scripts/common', 'config') { New-Item -ItemType Directory -Force (Join-Path $copy $d) | Out-Null }
        Copy-Item (Join-Path $script:RepoRoot 'scripts/ebilling/*.ps*1') (Join-Path $copy 'scripts/ebilling')
        Copy-Item (Join-Path $script:RepoRoot 'scripts/common/*.ps1') (Join-Path $copy 'scripts/common')
        $grants = Get-Content -Raw (Join-Path $script:RepoRoot 'config/billing-admin-role-grants.json') | ConvertFrom-Json
        switch ($_) {
            'missing' { $grants.PSObject.Properties.Remove('rateCardGrants') }
            'empty' { $grants.rateCardGrants = @() }
            'without a schema name' { $grants.rateCardGrants[2].PSObject.Properties.Remove('schemaName') }
        }
        $grants | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $copy 'config/billing-admin-role-grants.json')

        foreach ($mode in 'Apply', 'WhatIf', 'Verify') {
            $r = Invoke-AgainstFake $mode '' (Join-Path $copy 'scripts/ebilling/Deploy-EbillingBillingAdminRole.ps1')
            $r.Exit | Should -Be 1 -Because $r.Output
            $r.Output | Should -Match "cannot read the grants file .*(rateCardGrants|schemaName).*Nothing was read or changed"
        }
    }
}
