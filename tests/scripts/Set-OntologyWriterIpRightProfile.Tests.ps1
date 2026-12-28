# Run: Invoke-Pester tests/scripts/Set-OntologyWriterIpRightProfile.Tests.ps1
# spaarke-ip-module-r1 DEF-40: scripts/Set-OntologyWriterIpRightProfile.ps1 over a mocked Dataverse. Each refusal is a must-fire case; the
# clean environment beside it is the must-not-fire case.

BeforeAll {
    $script:ScriptPath = (Resolve-Path (Join-Path $PSScriptRoot '../../scripts/Set-OntologyWriterIpRightProfile.ps1')).Path
    if (-not (Get-Command az -ErrorAction SilentlyContinue)) { function global:az { throw 'Test: az is never called unmocked.' } }
    $script:ProfileId = '7d0c1c52-6c0b-4b6e-9a53-4f16d93f6c7f'
    $script:ProfileName = 'Spaarke Ontology Writer IP Right Writers'
    $script:WriterId = '00000000-0000-4000-8000-000000000022'
    $script:OtherId = '00000000-0000-4000-8000-000000000099'

    function script:New-World([switch]$Complete) {
        $global:IpProfileWorld = @{
            Solutions = @(@{ solutionid = '00000000-0000-4000-8000-000000000001'; ismanaged = $false })
            Profiles = @(); InSolution = $false; Users = @(@{ systemuserid = $script:WriterId; isdisabled = $false }); Roles = @('Spaarke Ontology Service')
            Members = @(); Teams = @(); Rows = 0; Ignore = $null; Writes = [System.Collections.Generic.List[string]]::new(); Created = $null
        }
        if ($Complete) {
            $global:IpProfileWorld.Profiles = @(@{ fieldsecurityprofileid = $script:ProfileId; name = $script:ProfileName })
            $global:IpProfileWorld.InSolution = $true
            $global:IpProfileWorld.Members = @($script:WriterId)
        }
        $global:IpProfileWorld
    }
    function script:Invoke-It([hashtable]$Mode = @{}, [string]$Writer = 'aaaaaaaa-0000-4000-8000-000000000002') {
        $global:LASTEXITCODE = 0
        $out = & $script:ScriptPath -EnvironmentUrl 'https://example.crm.dynamics.com' -OntologyWriterApplicationId $Writer -BffApplicationIds 'aaaaaaaa-0000-4000-8000-000000000001', 'aaaaaaaa-0000-4000-8000-000000000003' @Mode 6>&1 | Out-String -Width 4000
        [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = $out }
    }
}

AfterAll { Remove-Variable -Scope Global -Name IpProfileWorld -ErrorAction SilentlyContinue }

Describe 'Set-OntologyWriterIpRightProfile.ps1 (mocked Dataverse)' {
    BeforeEach {
        Mock az { 'test-token' }
        Mock Invoke-RestMethod {
            $w = $global:IpProfileWorld
            $path = ([string]$Uri) -replace '^https://example\.crm\.dynamics\.com/api/data/v9\.2/', ''
            $list = { param($items) [pscustomobject]@{ value = @($items | Where-Object { $null -ne $_ } | ForEach-Object { [pscustomobject]$_ }) } }
            if ("$Method" -eq 'Post') {
                $sent = $Body | ConvertFrom-Json
                $kind = switch -Regex ($path) { '^fieldsecurityprofiles$' { 'Profile' } '^AddSolutionComponent$' { 'Solution' } '/systemuserprofiles_association/\$ref$' { 'Member' } default { throw "unexpected write $path" } }
                $w.Writes.Add($kind)
                if ($w.Ignore -eq $kind) { return }
                switch ($kind) {
                    'Profile' {
                        $w.Created = $sent
                        $w.Profiles += @{ fieldsecurityprofileid = $sent.fieldsecurityprofileid; name = $sent.name }
                        $w.InSolution = $Headers['MSCRM.SolutionUniqueName'] -eq 'SpaarkeMaster'
                    }
                    'Solution' { if ($sent.ComponentType -eq 70 -and $sent.ComponentId -eq '7d0c1c52-6c0b-4b6e-9a53-4f16d93f6c7f') { $w.InSolution = $true } }
                    'Member' { $w.Members += [regex]::Match($sent.'@odata.id', 'systemusers\((.+)\)$').Groups[1].Value }
                }
                return
            }
            switch -Regex ($path) {
                '^solutions\?' { return & $list $w.Solutions }
                '^solutioncomponents\?' { return & $list $(if ($w.InSolution) { @{ objectid = '7d0c1c52-6c0b-4b6e-9a53-4f16d93f6c7f'; componenttype = 70; rootcomponentbehavior = 0 } } else { @() }) }
                '^fieldsecurityprofiles\?' { return & $list $w.Profiles }
                '^systemusers\?' { return & $list $w.Users }
                'systemuserroles_association' { return & $list @($w.Roles | ForEach-Object { @{ name = $_ } }) }
                'systemuserprofiles_association' { return & $list @($w.Members | ForEach-Object { @{ systemuserid = $_ } }) }
                'teamprofiles_association' { return & $list @($w.Teams | ForEach-Object { @{ teamid = $_ } }) }
                '^fieldpermissions\?' { return & $list @(1..5 | Select-Object -First $w.Rows | ForEach-Object { @{ fieldpermissionid = "$_" } }) }
                default { throw "unexpected read $path" }
            }
        }
    }

    It 'says in a dry run what is missing, and writes nothing' {
        $w = New-World
        $r = Invoke-It
        $r.ExitCode | Should -Be 0
        ([regex]::Matches($r.Output, '(?m)^WOULD ')).Count | Should -Be 3
        $w.Writes.Count | Should -Be 0
    }

    It 'creates the profile of the source under its fixed id, in the solution, with its one member and no permissions' {
        $w = New-World
        $r = Invoke-It @{ Apply = $true }
        $r.ExitCode | Should -Be 0
        $w.Writes | Should -Be @('Profile', 'Member')
        ($w.Created.fieldsecurityprofileid, $w.Created.name) | Should -Be @($script:ProfileId, $script:ProfileName)
        $w.Created.description | Should -Match '^Read/Update, no Create, on sprk_ipright'
        $w.Members | Should -Be @($script:WriterId)
        (Invoke-It @{ Verify = $true }).ExitCode | Should -Be 0
    }

    It 'writes nothing when everything is there, also once the profile has permissions' {
        $w = New-World -Complete
        $w.Rows = 3
        (Invoke-It @{ Apply = $true }).ExitCode | Should -Be 0
        (Invoke-It @{ Verify = $true }).ExitCode | Should -Be 0
        $w.Writes.Count | Should -Be 0
    }

    It 'writes only what is missing: <Missing>' -ForEach @(@{ Missing = 'Solution' }, @{ Missing = 'Member' }) {
        $w = New-World -Complete
        if ($Missing -eq 'Solution') { $w.InSolution = $false } else { $w.Members = @() }
        (Invoke-It @{ Verify = $true }).ExitCode | Should -Be 1
        (Invoke-It @{ Apply = $true }).ExitCode | Should -Be 0
        $w.Writes | Should -Be @($Missing)
    }

    It 'refuses, with nothing written: <Why>' -ForEach @(
        @{ Why = 'no such solution'; Code = 'p2'; Break = { param($w) $w.Solutions = @() } }
        @{ Why = 'a managed solution'; Code = 'p2'; Break = { param($w) $w.Solutions[0].ismanaged = $true } }
        @{ Why = 'another profile with the name'; Code = 'p3'; Break = { param($w) $w.Profiles = @(@{ fieldsecurityprofileid = '00000000-0000-4000-8000-000000000099'; name = 'Spaarke Ontology Writer IP Right Writers' }) } }
        @{ Why = 'another profile with the id'; Code = 'p3'; Break = { param($w) $w.Profiles = @(@{ fieldsecurityprofileid = '7d0c1c52-6c0b-4b6e-9a53-4f16d93f6c7f'; name = 'Another' }) } }
        @{ Why = 'the right profile and a second one with its name'; Code = 'p3'; Break = { param($w) $w.Profiles = @(@{ fieldsecurityprofileid = '7d0c1c52-6c0b-4b6e-9a53-4f16d93f6c7f'; name = 'Spaarke Ontology Writer IP Right Writers' }, @{ fieldsecurityprofileid = '00000000-0000-4000-8000-000000000099'; name = 'Spaarke Ontology Writer IP Right Writers' }) } }
        @{ Why = 'no application user'; Code = 'p4'; Break = { param($w) $w.Users = @() } }
        @{ Why = 'two application users'; Code = 'p4'; Break = { param($w) $w.Users += @{ systemuserid = '00000000-0000-4000-8000-000000000099'; isdisabled = $false } } }
        @{ Why = 'a disabled application user'; Code = 'p4'; Break = { param($w) $w.Users[0].isdisabled = $true } }
        @{ Why = 'an application user without the writer role'; Code = 'p4'; Break = { param($w) $w.Roles = @('System Administrator') } }
        @{ Why = 'another user in the profile'; Code = 'p5'; Break = { param($w) $w.Profiles = @(@{ fieldsecurityprofileid = '7d0c1c52-6c0b-4b6e-9a53-4f16d93f6c7f'; name = 'Spaarke Ontology Writer IP Right Writers' }); $w.Members = @('00000000-0000-4000-8000-000000000099') } }
        @{ Why = 'a team in the profile'; Code = 'p5'; Break = { param($w) $w.Profiles = @(@{ fieldsecurityprofileid = '7d0c1c52-6c0b-4b6e-9a53-4f16d93f6c7f'; name = 'Spaarke Ontology Writer IP Right Writers' }); $w.Teams = @('00000000-0000-4000-8000-000000000098') } }
        @{ Why = 'permissions without the member'; Code = 'p6'; Break = { param($w) $w.Profiles = @(@{ fieldsecurityprofileid = '7d0c1c52-6c0b-4b6e-9a53-4f16d93f6c7f'; name = 'Spaarke Ontology Writer IP Right Writers' }); $w.Rows = 2 } }
    ) {
        $w = New-World
        & $Break $w
        $r = Invoke-It @{ Apply = $true }
        $r.ExitCode | Should -Be 1
        $r.Output | Should -Match "(?m)^FAIL\s+\($Code\)"
        ([regex]::Matches($r.Output, '(?m)^FAIL ')).Count | Should -Be 1
        $r.Output | Should -Match 'REFUSED'
        $w.Writes.Count | Should -Be 0
        (Invoke-It).ExitCode | Should -Be 1
    }

    It 'does not report success when a write did not take: <Ignore>' -ForEach @(@{ Ignore = 'Profile' }, @{ Ignore = 'Member' }) {
        $w = New-World
        $w.Ignore = $Ignore
        $r = Invoke-It @{ Apply = $true }
        $r.ExitCode | Should -Be 1
        $r.Output | Should -Match 'NOT COMPLETE'
    }

    It 'stops when a read answers without a list' {
        New-World | Out-Null
        Mock Invoke-RestMethod { [pscustomobject]@{ } }
        { Invoke-It } | Should -Throw '*without a list*'
    }

    It 'refuses the BFF as the Ontology writer, before it reads anything' {
        New-World | Out-Null
        { Invoke-It @{ Apply = $true } -Writer 'aaaaaaaa-0000-4000-8000-000000000003' } | Should -Throw '*two identities*'
        Should -Invoke Invoke-RestMethod -Times 0 -Exactly
    }

    It 'takes one mode at a time' {
        New-World | Out-Null
        { Invoke-It @{ Apply = $true; Verify = $true } } | Should -Throw '*separate modes*'
    }
}
