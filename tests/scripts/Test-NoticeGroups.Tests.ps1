# tests/scripts/Test-NoticeGroups.Tests.ps1
# ---------------------------------------------------------------------------
# spaarke-rules-engine-r1 task 407c (owner decision 2026-12-13; uac-r2 round 2 item 9 amended). Proves, with no live call, that the
# -InputJson judge of scripts/Test-NoticeGroups.ps1:
#   1. passes a team that grants nothing (an Access team, not default, not system-managed, zero roles, zero owned rows, zero shares);
#   2. FAILS and names a team that holds a role, owns a row, is shared a record, is not an Access team, is a business unit's default
#      team, is system-managed, carries a uac-r2 security team's name (default or passed), or is missing (must-fire, one per check);
#   3. reports UNKNOWN (and fails) for a value it could not read and a table whose owned rows it could not read, never a pass;
#   4. exits 1 when there is no team to check, and 2 on a usage error;
#   5. uac-r2 407c pass 1 K3: the share read -Verify makes counts only a row that grants a right (accessrightsmask or
#      inheritedaccessrightsmask > 0), so a revoked zero-mask principalobjectaccess row does not FAIL a team (-ShowQueries, offline).
# Pester 5+. Run:  Invoke-Pester tests/scripts/Test-NoticeGroups.Tests.ps1
# ---------------------------------------------------------------------------

BeforeAll {
    $script:repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:verify = Join-Path $repoRoot 'scripts/Test-NoticeGroups.ps1'
    $script:teamId = '4070c000-0000-4000-8000-0000000000b1'

    function New-Team([hashtable] $Change = @{}) {
        $t = [ordered]@{ exists = $true; name = 'Annuity Notices'; teamtype = 1; isdefault = $false; systemmanaged = $false; roles = 0; ownedRows = 0; ownedUnread = @(); shares = 0 }
        foreach ($k in $Change.Keys) { $t[$k] = $Change[$k] }
        return $t
    }

    function Invoke-Judge([hashtable] $Change = @{}, [string[]] $Extra = @()) {
        $path = Join-Path $TestDrive ([guid]::NewGuid().ToString('N') + '.json')
        @{ teams = @{ $teamId = (New-Team $Change) } } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $path -Encoding utf8
        $out = & pwsh -NoProfile -File $verify -InputJson $path @Extra 2>&1 | Out-String
        return [pscustomobject]@{ Exit = $LASTEXITCODE; Out = $out }
    }
}

Describe 'Test-NoticeGroups -InputJson' {
    It 'passes a team that grants nothing (must not fire)' {
        $r = Invoke-Judge
        $r.Exit | Should -Be 0
        $r.Out | Should -Match 'VERIFY notice groups: PASS \(1 team'
    }

    It 'fails and names the team for <case> (must fire)' -ForEach @(
        @{ case = 'a role'; change = @{ roles = 1 }; expect = 'security role' }
        @{ case = 'an owned row'; change = @{ ownedRows = 2 }; expect = 'owns rows in 2' }
        @{ case = 'a share'; change = @{ shares = 1 }; expect = 'shared with it' }
        @{ case = 'an owner team'; change = @{ teamtype = 0 }; expect = 'not an Access team' }
        @{ case = 'an Entra group team'; change = @{ teamtype = 2 }; expect = 'not an Access team' }
        @{ case = 'a default team'; change = @{ isdefault = $true }; expect = 'default team' }
        @{ case = 'a system-managed team'; change = @{ systemmanaged = $true }; expect = 'system-managed' }
        @{ case = 'Secure Record Owners'; change = @{ name = 'secure record owners' }; expect = 'uac-r2 security team' }
        @{ case = 'Restricted Content Owners'; change = @{ name = 'Spaarke Restricted Content Owners' }; expect = 'uac-r2 security team' }
        @{ case = 'Product Content Owners'; change = @{ name = 'Spaarke Product Content Owners' }; expect = 'uac-r2 security team' }
        @{ case = 'a missing team'; change = @{ exists = $false }; expect = 'missing' }
    ) {
        $r = Invoke-Judge $change
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'FAIL'
        $r.Out | Should -Match $teamId
        $r.Out | Should -Match ([regex]::Escape($expect))
    }

    It 'fails a team carrying a configured security team name passed by the operator' {
        $r = Invoke-Judge @{ name = 'Acme Secure Owners' } @('-SecurityTeamNames', 'Acme Secure Owners')
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'uac-r2 security team'
    }

    It 'reports UNKNOWN, never PASS, for <case>' -ForEach @(
        @{ case = 'roles not read'; change = @{ roles = $null } }
        @{ case = 'shares not read'; change = @{ shares = $null } }
        @{ case = 'owned rows not read'; change = @{ ownedRows = $null } }
        @{ case = 'a table not read'; change = @{ ownedUnread = @('sprk_matter') } }
        @{ case = 'teamtype not read'; change = @{ teamtype = $null } }
    ) {
        $r = Invoke-Judge $change
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'UNKNOWN'
        $r.Out | Should -Not -Match 'VERIFY notice groups: PASS'
    }

    It 'fails a team passed with -TeamId that was not observed' {
        $r = Invoke-Judge @{} @('-TeamId', '4070c000-0000-4000-8000-0000000000b2')
        $r.Exit | Should -Be 1
        $r.Out | Should -Match '4070c000-0000-4000-8000-0000000000b2'
    }

    It 'reads only shares that grant a right: the share read filters a revoked zero-mask row out (uac-r2 K3)' {
        $out = & pwsh -NoProfile -File $verify -ShowQueries -TeamId $teamId 2>&1 | Out-String
        $LASTEXITCODE | Should -Be 0
        $shares = ($out -split "`r?`n" | Where-Object { $_ -like 'SHARES *' })
        $shares | Should -HaveCount 1
        $shares | Should -BeLike "*principalobjectaccessset?*`$filter=principalid eq $teamId and (accessrightsmask gt 0 or inheritedaccessrightsmask gt 0)&`$top=1*"
    }

    It 'shows the team, role and owned-row reads it makes, owned rows on UserOwned tables only' {
        $out = & pwsh -NoProfile -File $verify -ShowQueries -TeamId $teamId 2>&1 | Out-String
        $out | Should -Match ([regex]::Escape("teams($teamId)/teamroles_association?`$select=roleid&`$top=1"))
        $out | Should -Match ([regex]::Escape("_owningteam_value eq $teamId"))
        $out | Should -Match 'UserOwned'
        & pwsh -NoProfile -File $verify -ShowQueries *> $null
        $LASTEXITCODE | Should -Be 2
    }

    It 'exits 1 with no team to check, and 2 on a usage error' {
        $path = Join-Path $TestDrive 'empty.json'
        '{ "teams": {} }' | Set-Content -LiteralPath $path -Encoding utf8
        & pwsh -NoProfile -File $verify -InputJson $path *> $null
        $LASTEXITCODE | Should -Be 1
        & pwsh -NoProfile -File $verify *> $null
        $LASTEXITCODE | Should -Be 2
    }
}
