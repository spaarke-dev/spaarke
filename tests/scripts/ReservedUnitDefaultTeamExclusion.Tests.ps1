# Pester 5. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/ReservedUnitDefaultTeamExclusion.Tests.ps1
# unified-access-control-r2 191d, owner decision OQ-1 (a), 2026-12-06: the External Collaborators business unit's default team holds
# NO field-security profile. scripts/common/OntologyWriterUnit.ps1 keeps a RESERVED set of units out of every "all default teams"
# profile: the ontology writer unit (task 267) and the External Collaborators unit (its name from config/external-collaborator-role.json).
# These tests run the helper against a test double of the Dataverse reads (businessunits by name, a profile's teams): no environment,
# no network. The script-level apply/verify paths are covered in Set-ChildRecordCreatorPersonSchema.Tests.ps1,
# Set-AccessMarkerFieldSecurity.Tests.ps1, Set-ThreadFlagFieldSecurity.Tests.ps1 and EbillingDefaultTeamExclusion.Tests.ps1.
# Must-fire : the External Collaborators team is in WriterUnitTeams (never added, never demanded); found on a profile it is reported;
#             two units of the name throw; a failed read of the unit throws; a missing config throws.
# Must-not-fire: the other teams stay ReaderTeams; no External Collaborators unit -> nothing left out for it; the ontology writer
#             unit behaves as before; the override name is used instead of the config.

BeforeAll {
    $script:Repo = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    . (Join-Path $script:Repo 'scripts' 'common' 'OntologyWriterUnit.ps1')

    $script:Api = 'https://example.invalid/api/data/v9.2'
    $script:Headers = @{ Authorization = 'Bearer x' }
    $script:ExternalName = (Get-Content -LiteralPath (Join-Path $script:Repo 'config' 'external-collaborator-role.json') -Raw | ConvertFrom-Json).businessUnit.name
    $script:WriterUnitId = '11111111-1111-1111-1111-111111111111'
    $script:WriterTeamId = '22222222-2222-2222-2222-222222222222'
    $script:ExternalUnitId = '33333333-3333-3333-3333-333333333333'
    $script:ExternalTeamId = '44444444-4444-4444-4444-444444444444'
    $script:ProfileId = '55555555-5555-5555-5555-555555555555'

    # World: Units (name -> ids), UnitErrors (name -> message), OnProfile (team ids), Reads.
    $script:World = $null
    function Invoke-RestMethod {
        param([string]$Uri, $Headers, $Method)
        $u = [uri]::UnescapeDataString($Uri)
        $script:World.Reads.Add($u)
        if ($u -match "/businessunits\?.*name eq '((?:[^']|'')+)'") {
            $name = $Matches[1].Replace("''", "'")
            if ($script:World.UnitErrors.ContainsKey($name)) { throw $script:World.UnitErrors[$name] }
            $ids = @($script:World.Units[$name])
            return [pscustomobject]@{ value = @($ids | Where-Object { $_ } | ForEach-Object { [pscustomobject]@{ businessunitid = $_; name = $name } }) }
        }
        if ($u -like '*/fieldsecurityprofiles(*)/teamprofiles_association?*') {
            return [pscustomobject]@{ value = @($script:World.OnProfile | ForEach-Object { [pscustomobject]@{ teamid = $_ } }) }
        }
        throw "unexpected REST read $u"
    }

    function script:New-World([bool]$WithWriter = $true, [bool]$WithExternal = $true, [string[]]$OnProfile = @()) {
        $units = @{}
        if ($WithWriter) { $units['Spaarke Ontology Writer'] = @($script:WriterUnitId) }
        if ($WithExternal) { $units[$script:ExternalName] = @($script:ExternalUnitId) }
        $script:World = @{ Units = $units; UnitErrors = @{}; OnProfile = $OnProfile; Reads = [System.Collections.Generic.List[string]]::new() }
    }
    # Default teams as the Web API returns them (PSCustomObject), plus the reserved units' teams.
    function script:Get-TeamSet([bool]$WithWriter = $true, [bool]$WithExternal = $true) {
        $teams = @(
            [pscustomobject]@{ teamid = 'a0000000-0000-0000-0000-00000000000a'; name = 'Spaarke'; _businessunitid_value = 'b0000000-0000-0000-0000-00000000000a' }
            [pscustomobject]@{ teamid = 'a0000000-0000-0000-0000-00000000000b'; name = 'Secure Record'; _businessunitid_value = 'b0000000-0000-0000-0000-00000000000b' }
        )
        if ($WithWriter) { $teams += [pscustomobject]@{ teamid = $script:WriterTeamId; name = 'Spaarke Ontology Writer'; _businessunitid_value = $script:WriterUnitId } }
        # Upper case on purpose: the helper compares ids case-insensitively.
        if ($WithExternal) { $teams += [pscustomobject]@{ teamid = $script:ExternalTeamId; name = 'External Collaborators'; _businessunitid_value = $script:ExternalUnitId.ToUpperInvariant() } }
        return $teams
    }
    function script:Split-TeamSet($Teams, [string]$Override) {
        $p = @{ Api = $script:Api; Headers = $script:Headers; DefaultTeams = @($Teams) }
        if ($Override) { $p.ExternalCollaboratorsBusinessUnitName = $Override }
        Split-DvDefaultTeamsByOntologyWriterUnit @p
    }
}

Describe 'the reserved set' {
    It 'the External Collaborators name comes from config/external-collaborator-role.json' {
        $script:ExternalName | Should -Not -BeNullOrEmpty
        Get-DvExternalCollaboratorsBusinessUnitName | Should -Be $script:ExternalName
    }

    It 'the External Collaborators team is left out of the reader teams: never added, never demanded (must-fire)' {
        New-World
        $split = Split-TeamSet (Get-TeamSet)
        @($split.ReaderTeams | ForEach-Object { $_.teamid }) | Should -Not -Contain $script:ExternalTeamId
        @($split.WriterUnitTeams | ForEach-Object { $_.teamid }) | Should -Contain $script:ExternalTeamId
        $split.ExternalCollaboratorsBusinessUnitId | Should -Be $script:ExternalUnitId
        @($script:World.Reads | Where-Object { $_ -match "businessunits\?.*name eq '$([regex]::Escape($script:ExternalName))'" }) | Should -HaveCount 1
    }

    It 'the other teams are unchanged: both ordinary teams stay reader teams (must-not-fire)' {
        New-World
        $split = Split-TeamSet (Get-TeamSet)
        @($split.ReaderTeams | ForEach-Object { $_.name }) | Should -Be @('Spaarke', 'Secure Record')
        @($split.WriterUnitTeams | ForEach-Object { $_.name }) | Should -Be @('Spaarke Ontology Writer', 'External Collaborators')
    }

    It 'the ontology writer unit behaves as before (A4)' {
        New-World -WithExternal $false
        $split = Split-TeamSet (Get-TeamSet -WithExternal $false)
        $split.WriterBusinessUnitId | Should -Be $script:WriterUnitId
        @($split.WriterUnitTeams | ForEach-Object { $_.teamid }) | Should -Be @($script:WriterTeamId)
        (Get-DvReservedUnitOfTeam -Split $split -Team $split.WriterUnitTeams[0]).Reason | Should -Be "the ontology writer's unit team must be in NO field-security profile (H7b S24 refuses it)"
    }

    It 'no External Collaborators unit: nothing is left out for it, and a team of that NAME in another unit is a reader team (must-not-fire)' {
        New-World -WithExternal $false
        $teams = @(Get-TeamSet -WithWriter $false -WithExternal $false) + [pscustomobject]@{ teamid = 'a0000000-0000-0000-0000-0000000000ee'; name = 'External Collaborators'; _businessunitid_value = 'b0000000-0000-0000-0000-0000000000ee' }
        $split = Split-TeamSet $teams
        $split.ExternalCollaboratorsBusinessUnitId | Should -BeNullOrEmpty
        @($split.WriterUnitTeams) | Should -HaveCount 0
        @($split.ReaderTeams) | Should -HaveCount 3
    }

    It 'names the unit and the owner decision for the FAIL line' {
        New-World
        $split = Split-TeamSet (Get-TeamSet)
        $external = $split.WriterUnitTeams | Where-Object { $_.teamid -eq $script:ExternalTeamId }
        $unit = Get-DvReservedUnitOfTeam -Split $split -Team $external
        $unit.Name | Should -Be $script:ExternalName
        $unit.Label | Should -Be 'External Collaborators business unit'
        $unit.Reason | Should -Match 'OQ-1 \(a\), 2026-12-06'
    }

    It 'the override name is used instead of the config (a caller''s -ExternalBusinessUnitName)' {
        New-World -WithExternal $false
        $script:World.Units['Partners'] = @($script:ExternalUnitId)
        $split = Split-TeamSet (Get-TeamSet) 'Partners'
        @($split.WriterUnitTeams | ForEach-Object { $_.teamid }) | Should -Contain $script:ExternalTeamId
        @($script:World.Reads | Where-Object { $_ -match "name eq 'Partners'" }) | Should -HaveCount 1
        @($script:World.Reads | Where-Object { $_ -match "name eq '$([regex]::Escape($script:ExternalName))'" }) | Should -HaveCount 0
    }
}

Describe 'found on a profile' {
    It 'the External Collaborators team on the profile is reported (each one is a FAIL for the caller) (must-fire)' {
        New-World -OnProfile @('a0000000-0000-0000-0000-00000000000a', $script:ExternalTeamId)
        $split = Split-TeamSet (Get-TeamSet)
        $on = @(Get-DvOntologyWriterUnitTeamsOnProfile -Api $script:Api -Headers $script:Headers -ProfileId $script:ProfileId -WriterUnitTeams $split.WriterUnitTeams)
        @($on | ForEach-Object { $_.teamid }) | Should -Be @($script:ExternalTeamId)
    }

    It 'nothing is reported when no reserved team is on the profile (must-not-fire)' {
        New-World -OnProfile @('a0000000-0000-0000-0000-00000000000a', 'a0000000-0000-0000-0000-00000000000b')
        $split = Split-TeamSet (Get-TeamSet)
        @(Get-DvOntologyWriterUnitTeamsOnProfile -Api $script:Api -Headers $script:Headers -ProfileId $script:ProfileId -WriterUnitTeams $split.WriterUnitTeams) | Should -HaveCount 0
    }
}

Describe 'fail closed' {
    It 'two business units named External Collaborators throw (A5, must-fire)' {
        New-World
        $script:World.Units[$script:ExternalName] = @('c0000000-0000-0000-0000-000000000001', 'c0000000-0000-0000-0000-000000000002')
        { Split-TeamSet (Get-TeamSet) } | Should -Throw "*Found 2 business units named '$($script:ExternalName)'*every flagged external user*"
    }

    It 'two business units named Spaarke Ontology Writer still throw (A4)' {
        New-World
        $script:World.Units['Spaarke Ontology Writer'] = @('c0000000-0000-0000-0000-000000000001', 'c0000000-0000-0000-0000-000000000002')
        { Split-TeamSet (Get-TeamSet) } | Should -Throw "*Found 2 business units named 'Spaarke Ontology Writer'*the ontology writer alone*"
    }

    It 'a failed read of the External Collaborators unit throws; it is not "no such unit" (must-fire)' {
        New-World
        $script:World.UnitErrors[$script:ExternalName] = 'HTTP 403 Forbidden'
        { Split-TeamSet (Get-TeamSet) } | Should -Throw '*403*'
    }

    It 'a missing External Collaborators definition throws (must-fire)' {
        { Get-DvExternalCollaboratorsBusinessUnitName -ConfigPath (Join-Path $TestDrive 'absent.json') } | Should -Throw '*External Collaborators definition*is missing*'
    }

    It 'a definition without businessUnit.name throws (must-fire)' {
        $config = Join-Path $TestDrive 'nameless.json'
        '{ "businessUnit": { "parent": "root" } }' | Set-Content -LiteralPath $config
        { Get-DvExternalCollaboratorsBusinessUnitName -ConfigPath $config } | Should -Throw '*names no businessUnit.name*'
    }
}
