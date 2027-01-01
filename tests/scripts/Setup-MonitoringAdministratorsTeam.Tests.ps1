# tests/scripts/Setup-MonitoringAdministratorsTeam.Tests.ps1
# ---------------------------------------------------------------------------
# spaarke-data-onboarding-r1 task 043: scripts/dataverse/Setup-MonitoringAdministratorsTeam.ps1 against a fake, stateful Dataverse
# (tests/scripts/fixtures/Invoke-MonitoringAdministratorsTeamAgainstFake.ps1, a child process, no network). They prove:
#   - a dry run and -Verify write nothing; -Apply twice creates one team, an owner team with no role;
#   - -Verify fails on a missing, duplicated or non-owner team, and prints the id, the type and the member count;
#   - no run adds or removes a member, or reads the name of one.
#
# Pester 3.4 under pwsh 7:  Import-Module Pester -RequiredVersion 3.4.0 ; Invoke-Pester tests/scripts/Setup-MonitoringAdministratorsTeam.Tests.ps1
# ---------------------------------------------------------------------------

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
$script:ScriptPath = Join-Path $repoRoot 'scripts/dataverse/Setup-MonitoringAdministratorsTeam.ps1'
$script:Fixture = Join-Path $PSScriptRoot 'fixtures/Invoke-MonitoringAdministratorsTeamAgainstFake.ps1'
$script:Root = '00000000-0000-4000-8000-0000000000b0'
$script:Unit = '00000000-0000-4000-8000-0000000000b1'
$script:Good = "team-1|0|false|$($script:Unit)|2"

function Invoke-Pwsh([string]$Path, [string[]]$ArgList) {
    $raw = & pwsh -NoProfile -NonInteractive -File $Path @ArgList 2>&1 | Out-String -Width 4000
    $text = [regex]::Replace($raw, "\x1b\[[0-9;]*m", '') -replace "`r", ''
    return [pscustomobject]@{
        Text = $text; ExitCode = $LASTEXITCODE
        Exits = @([regex]::Matches($text, 'RUNNER-RUN-\d+-EXIT: (-?\d+)') | ForEach-Object { $_.Groups[1].Value }) -join ','
        Writes = @($text -split "`n" | Where-Object { $_ -like 'RUNNER-WRITE: *' })
        Teams = [regex]::Match($text, 'RUNNER-TEAMS: (\d+)').Groups[1].Value
    }
}
function Invoke-AgainstFake([string]$Teams, [string[]]$More = @()) {
    return Invoke-Pwsh $script:Fixture (@('-ScriptPath', $script:ScriptPath) + $(if ($Teams) { @('-Teams', $Teams) }) + $More)
}

$bad = @(
    @{ Case = 'duplicated'; Teams = "$($script:Good);team-2|0|false|$($script:Unit)|0"; Why = '2 teams have this name.*team-1, team-2' }
    @{ Case = 'an access team'; Teams = "team-1|1|false|$($script:Unit)|0"; Why = 'no owner team \(teamtype 1\)' }
    @{ Case = 'an Entra group team'; Teams = "team-1|2|false|$($script:Unit)|0"; Why = 'no owner team \(teamtype 2\)' }
    @{ Case = 'the default team'; Teams = "team-1|0|true|$($script:Unit)|0"; Why = 'default team' }
)

Describe 'dry run (the default)' {
    It 'prints the plan and writes nothing when the team is missing' {
        $r = Invoke-AgainstFake ''
        $r.Exits | Should Be '0'
        $r.Text | Should Match "WOULD CREATE the owner team 'Monitoring administrators'"
        $r.Text | Should Match 'DRY RUN: nothing was written'
        $r.Writes.Count | Should Be 0
    }
    It 'reports no change when the team is there' {
        $r = Invoke-AgainstFake $script:Good
        $r.Exits | Should Be '0'
        $r.Text | Should Match 'No change'
        $r.Text | Should Not Match 'WOULD'
        $r.Writes.Count | Should Be 0
    }
}

Describe '-Apply' {
    It 'twice creates one owner team, with no role and no member' {
        $r = Invoke-AgainstFake '' @('-Apply', '-Runs', '2')
        $r.Exits | Should Be '0,0'
        $r.Teams | Should Be '1'
        $r.Writes.Count | Should Be 1
        $r.Writes[0] | Should Match '^RUNNER-WRITE: POST teams \{'
        $body = $r.Writes[0].Substring('RUNNER-WRITE: POST teams '.Length) | ConvertFrom-Json
        $body.name | Should Be 'Monitoring administrators'
        $body.teamtype | Should Be 0
        $body.'businessunitid@odata.bind' | Should Be "/businessunits($($script:Unit))"
        (@($body.PSObject.Properties.Name) | Sort-Object) -join ',' | Should Be 'administratorid@odata.bind,businessunitid@odata.bind,description,name,teamtype'
        $r.Text | Should Match 'team new-0 +type: owner team +members: 0'
        $r.Text | Should Match 'MonitoringAdmin__TeamId = new-0'
    }
    It 'a team of that name in another unit does not count' {
        $r = Invoke-AgainstFake "team-9|0|false|$($script:Root)|0" @('-Apply')
        $r.Exits | Should Be '0'
        $r.Teams | Should Be '2'
    }
    It 'a name with an apostrophe is found again' {
        $r = Invoke-AgainstFake '' @('-Apply', '-Runs', '2', '-TeamName', "Owner's & monitors")
        $r.Exits | Should Be '0,0'
        $r.Teams | Should Be '1'
    }
    It 'fails, and removes nobody, when Dataverse made the caller a member at the create' {
        $r = Invoke-AgainstFake '' @('-Apply', '-AddsCaller')
        $r.Exits | Should Be '1'
        $r.Text | Should Match 'already has 1 member\(s\)'
        $r.Writes.Count | Should Be 1
    }
    It 'still says so at the next run, for as long as that account is a member' {
        $r = Invoke-AgainstFake '' @('-Apply', '-AddsCaller', '-Runs', '2')
        $r.Exits | Should Be '1,0'
        ([regex]::Matches($r.Text, 'the account running this script is a member')).Count | Should Be 2
        $r.Writes.Count | Should Be 1
    }
    It 'refuses and writes nothing when the team is <Case>' -TestCases $bad {
        param($Case, $Teams, $Why)
        $r = Invoke-AgainstFake $Teams @('-Apply')
        $r.Exits | Should Be '2'
        $r.Text | Should Match $Why
        $r.Writes.Count | Should Be 0
    }
    It 'writes nothing when the teams cannot be read' {
        $r = Invoke-AgainstFake '' @('-Apply', '-FailRead', '^teams')
        $r.Exits | Should Be '1'
        $r.Writes.Count | Should Be 0
    }
    It 'refuses <Case>' -TestCases @(
        @{ Case = 'a business unit that does not exist'; Id = '00000000-0000-4000-8000-0000000000ff'; Code = 'monitoring\.business_unit\.missing' }
        @{ Case = 'the root business unit'; Id = '00000000-0000-4000-8000-0000000000b0'; Code = 'monitoring\.business_unit\.root' }
    ) {
        param($Case, $Id, $Code)
        $r = Invoke-AgainstFake '' @('-Apply', '-Unit', $Id)
        $r.Exits | Should Be '2'
        $r.Text | Should Match $Code
        $r.Writes.Count | Should Be 0
    }
}

Describe '-Verify' {
    It 'passes on the one owner team and prints its id, type and member count, all pages' {
        $r = Invoke-AgainstFake $script:Good @('-Verify')
        $r.Exits | Should Be '0'
        $r.Text | Should Match 'team team-1 +type: owner team +members: 2'
        $r.Text | Should Match 'VERIFY PASS'
        $r.Text | Should Not Match 'member-1'
        $r.Text | Should Not Match 'ATTENTION'
        $r.Writes.Count | Should Be 0
    }
    It 'fails when the team is <Case>' -TestCases ($bad + @{ Case = 'missing'; Teams = ''; Why = 'the team is missing' }) {
        param($Case, $Teams, $Why)
        $r = Invoke-AgainstFake $Teams @('-Verify')
        $r.Exits | Should Be '1'
        $r.Text | Should Match 'VERIFY FAIL'
        $r.Text | Should Match $Why
        $r.Writes.Count | Should Be 0
    }
    It 'fails when the members cannot be counted' {
        $r = Invoke-AgainstFake $script:Good @('-Verify', '-FailRead', 'teammembership')
        $r.Exits | Should Be '1'
        $r.Text | Should Not Match 'VERIFY PASS'
    }
}

Describe 'refused before any call (no network)' {
    It '<Case> exits 2' -TestCases @(
        @{ Case = '-Apply with -Verify'; More = @('-BusinessUnitId', '00000000-0000-4000-8000-0000000000b1', '-Apply', '-Verify'); Code = 'onboarding\.args\.modes' }
        @{ Case = 'a business unit that is no id'; More = @('-BusinessUnitId', 'my-unit'); Code = 'monitoring\.args\.business_unit' }
        @{ Case = 'a blank team name'; More = @('-BusinessUnitId', '00000000-0000-4000-8000-0000000000b1', '-TeamName', ' '); Code = 'monitoring\.args\.team_name' }
        @{ Case = '-Apply outside DEV without -Environment'; More = @('-BusinessUnitId', '00000000-0000-4000-8000-0000000000b1', '-EnvironmentUrl', 'https://contoso.crm.dynamics.com', '-Apply'); Code = 'onboarding\.env\.guard' }
    ) {
        param($Case, $More, $Code)
        $r = Invoke-Pwsh $script:ScriptPath $More
        $r.ExitCode | Should Be 2
        $r.Text | Should Match $Code
        $r.Text | Should Match 'nothing was read or written'
    }
}

Describe 'the script text' {
    It 'has no call that changes membership or gives a role' {
        $text = Get-Content -Raw -LiteralPath $script:ScriptPath
        $text | Should Not Match 'AddMembersTeam|RemoveMembersTeam|teamroles_association|/\$ref'
        ([regex]::Matches($text, '-Method ')).Count | Should Be 1
    }
}
