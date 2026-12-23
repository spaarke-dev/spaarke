# Pester 5.7.1 (6.x does not load the containers here). Run: Invoke-Pester tests/scripts/Set-IpFieldSecurity.Tests.ps1
# spaarke-ip-module-r1 DEF-40: scripts/Set-IpFieldSecurity.ps1 -> scripts/Set-DocumentPointerFieldSecurity.ps1 -Target Ip... over a mocked
# Dataverse, and the pure text checks of scripts/common/Find-IpColumnWriter.ps1. Every refusal has a must-fire case and the clean
# environment beside it as the must-not-fire case; the output names no person, team or business unit.

BeforeDiscovery {
    $script:TargetCases = @(
        @{ Name = 'IpRenewalRow'; Switch = 'BffWritesRenewalRowAsApp'; Count = 14; Writer = $false }
        @{ Name = 'IpRenewalInstruction'; Switch = 'BffRefusesGenericInstructionWrites'; Count = 12; Writer = $false }
        @{ Name = 'IpRightStatus'; Switch = 'BffStageChangeWritesAsApp'; Count = 3; Writer = $true }
        @{ Name = 'IpRightLastChangedBy'; Switch = 'BffWritesKeyChangePersonAsApp'; Count = 1; Writer = $true }
    )
}

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:EntryPoint = Join-Path $script:RepoRoot 'scripts' 'Set-IpFieldSecurity.ps1'
    if (-not (Get-Command az -ErrorAction SilentlyContinue)) { function global:az { throw 'Test: az is never called unmocked.' } }
    $script:List = Import-PowerShellDataFile -LiteralPath (Join-Path $script:RepoRoot 'scripts' 'common' 'IpRenewalExpectedSecuredColumns.psd1')
    $script:Switches = @{ IpRenewalRow = 'BffWritesRenewalRowAsApp'; IpRenewalInstruction = 'BffRefusesGenericInstructionWrites'; IpRightStatus = 'BffStageChangeWritesAsApp'; IpRightLastChangedBy = 'BffWritesKeyChangePersonAsApp' }
    $script:BffAppId = 'aaaaaaaa-0000-4000-8000-000000000001'
    $script:OntologyAppId = 'aaaaaaaa-0000-4000-8000-000000000002'
    # Every person, team, unit and identity of the mocked environment. None may appear in any output.
    $script:Identities = @('Alice Admin', 'Uma User', 'Ada Administrator', 'BFF App', 'Ontology App', 'Mallory', 'Team Root', 'Team One', 'Unit Root', 'Unit One', 'Ops Team', 'Maker Name', $script:BffAppId, $script:OntologyAppId)

    function script:Get-Pair([string]$Target) { $b = $script:List[$Target]; @($b.Keys | Sort-Object | ForEach-Object { $t = $_; $b[$t] | ForEach-Object { "$t.$_" } }) }

    function script:Reset-World([string]$Target, [ValidateSet('Before', 'Locked')][string]$State) {
        $id = { param($n) '00000000-0000-4000-8000-{0:d12}' -f $n }
        $w = @{
            Target = $Target; Pairs = @(Get-Pair $Target); BffAppId = $script:BffAppId; OntologyAppId = $script:OntologyAppId
            RootTeam = & $id 11; UnitTeam = & $id 12; Bff = & $id 21; Ontology = & $id 22; User = & $id 23; Admin = & $id 24; IpAdmin = & $id 25; Stranger = & $id 26
            Reader = & $id 31; Writer = & $id 32
            Secured = @{}; Perms = @{}; OtherGrants = @{}; Masked = @{}
            AllowWrites = $false; FailGrant = $null; Writes = [System.Collections.Generic.List[string]]::new(); PublishXml = @()
            Keys = @('sprk_iprenewal_source'); RowCheck = @{ Exit = 0; Out = 'Renewal rows: 7. With another id than the computed one: 0.' }
            Config = @{}; WebResources = @(@{ name = 'sprk_clean.js'; text = 'var x = 1;' }); FormXml = @{}; FormType = 2; EditableGrid = $false; Processes = @()
            IpUsers = $null
        }
        $w.ReaderTeams = [System.Collections.Generic.List[string]]@($w.RootTeam, $w.UnitTeam)
        $w.WriterUsers = [System.Collections.Generic.List[string]]@($w.Bff)
        if ($Target -in 'IpRightStatus', 'IpRightLastChangedBy') { $w.WriterUsers.Add($w.Ontology) }
        $w.WriterTeams = @()
        $w.IpUsers = @(@{ systemuserid = $w.User; fullname = 'Uma User'; isdisabled = $false }, @{ systemuserid = $w.Admin; fullname = 'Alice Admin'; isdisabled = $false })
        foreach ($p in $w.Pairs) {
            $w.Secured[$p] = $State -eq 'Locked'
            if ($State -eq 'Locked') {
                $w.Perms["$($w.Reader)|$p"] = @{ canread = 4; cancreate = 0; canupdate = 0 }
                $w.Perms["$($w.Writer)|$p"] = @{ canread = 4; cancreate = 4; canupdate = 4 }
            }
        }
        $global:IpFieldSecurityTestWorld = $w
        $w
    }

    function script:Invoke-Script([string]$Target, [hashtable]$Extra = @{}, [switch]$NoOntologyWriter) {
        $arguments = @{ EnvironmentUrl = 'https://example.crm.dynamics.com'; BffApplicationIds = @($script:BffAppId); Target = $Target }
        if ($Target -in 'IpRightStatus', 'IpRightLastChangedBy' -and -not $NoOntologyWriter) { $arguments.OntologyWriterApplicationId = $script:OntologyAppId }
        foreach ($k in $Extra.Keys) { $arguments[$k] = $Extra[$k] }
        $global:LASTEXITCODE = 0
        $stream = [System.Collections.Generic.List[object]]::new()
        $failure = $null
        try { & $script:EntryPoint @arguments 6>&1 2>&1 | ForEach-Object { $stream.Add($_) }; $code = $LASTEXITCODE } catch { $failure = $_.Exception.Message; $code = -1 }
        $output = $stream | Out-String -Width 4000
        foreach ($name in $script:Identities) { $output | Should -Not -Match ([regex]::Escape($name)) -Because 'the output holds counts, never identities' }
        [pscustomobject]@{ ExitCode = $code; Output = $output; Error = $failure }
    }
    function script:Invoke-Apply([string]$Target) { $global:IpFieldSecurityTestWorld.AllowWrites = $true; Invoke-Script $Target @{ Apply = $true; $script:Switches[$Target] = $true } }
    function script:Assert-Refused($Result, [string]$Pattern) {
        $Result.Output | Should -Match $Pattern
        $Result.Output | Should -Match 'REFUSED: -Apply needs every precondition to pass'
        $Result.ExitCode | Should -Be 1
        $global:IpFieldSecurityTestWorld.Writes.Count | Should -Be 0
    }
}

AfterAll { Remove-Variable -Scope Global -Name IpFieldSecurityTestWorld -ErrorAction SilentlyContinue }

Describe 'Set-IpFieldSecurity.ps1 (mocked Dataverse)' {
    BeforeEach {
        Mock az { 'test-token' }
        Mock pwsh { $c = $global:IpFieldSecurityTestWorld.RowCheck; $global:LASTEXITCODE = $c.Exit; $c.Out }
        Mock Start-Sleep { }
        Mock Invoke-RestMethod {
            $w = $global:IpFieldSecurityTestWorld
            $u = [uri]::UnescapeDataString([string]$Uri)
            $path = $u -replace '^https://[^/]+/api/data/v9\.2/', ''
            $row = { param($h) [pscustomobject]$h }

            if ($Method -ne 'Get') {
                if (-not $w.AllowWrites) { throw "Test: the script wrote ($Method $u)." }
                $w.Writes.Add("$Method $path")
                $b = $Body | ConvertFrom-Json -AsHashtable
                if ($Method -eq 'Put' -and $path -match "EntityDefinitions\(LogicalName='([^']+)'\)/Attributes\(LogicalName='([^']+)'\)") { $w.Secured["$($Matches[1]).$($Matches[2])"] = [bool]$b.IsSecured; return }
                if ($path -eq 'fieldpermissions') {
                    $key = "$($b.entityname).$($b.attributelogicalname)"
                    if ($w.FailGrant -eq $key) { throw 'grant refused' }
                    $profileId = $b['fieldsecurityprofileid@odata.bind'] -replace '.*\(([^)]+)\)$', '$1'
                    $w.Perms["$profileId|$key"] = @{ canread = $b.canread; cancreate = $b.cancreate; canupdate = $b.canupdate }; return
                }
                if ($path -eq 'PublishXml') { $w.PublishXml += $b.ParameterXml; return }
                throw "Test: unexpected write ($Method $path)."
            }

            $userName = { param($id) switch ($id) { $w.Bff { 'BFF App' } $w.Ontology { 'Ontology App' } default { 'Mallory' } } }
            switch -Regex ($path) {
                '^organizations\?' { return @{ value = @(& $row @{ name = 'test' }) } }
                "^fieldsecurityprofiles\?.*name eq '([^']+)'" {
                    $isReader = $Matches[1] -eq 'Spaarke BFF-Managed Field Readers'
                    $teams = if ($isReader) { @($w.ReaderTeams) } else { @($w.WriterTeams) }
                    $users = if ($isReader) { @() } else { @($w.WriterUsers) }
                    return @{ value = @(& $row @{ fieldsecurityprofileid = $(if ($isReader) { $w.Reader } else { $w.Writer }); name = $Matches[1]
                                teamprofiles_association = @($teams | ForEach-Object { & $row @{ teamid = $_; name = 'Team One'; isdefault = $true } })
                                systemuserprofiles_association = @($users | ForEach-Object { & $row @{ systemuserid = $_; fullname = (& $userName $_); applicationid = 'x' } }) }) }
                }
                '^solutions\?' { return @{ value = @(& $row @{ solutionid = '00000000-0000-4000-8000-000000000041' }) } }
                '^solutioncomponents\?' {
                    return @{ value = @($w.Reader, $w.Writer | ForEach-Object { & $row @{ objectid = $_; componenttype = 70; rootcomponentbehavior = $null } }) +
                        @('sprk_iprenewal', 'sprk_ipright', 'sprk_ipfamily' | ForEach-Object { & $row @{ objectid = "meta-$_"; componenttype = 1; rootcomponentbehavior = 0 } }) }
                }
                '^teams\?' {
                    return @{ value = @(
                            & $row @{ teamid = $w.RootTeam; name = 'Team Root'; _businessunitid_value = 'unit-root'; businessunitid = (& $row @{ name = 'Unit Root' }) }
                            & $row @{ teamid = $w.UnitTeam; name = 'Team One'; _businessunitid_value = 'unit-one'; businessunitid = (& $row @{ name = 'Unit One' }) }) }
                }
                '^businessunits\?' { return @{ value = @() } }
                '^systemusers\?.*applicationid eq ([0-9a-f-]+)' {
                    $found = switch ($Matches[1]) { $w.BffAppId { $w.Bff } $w.OntologyAppId { $w.Ontology } }
                    return @{ value = @(if ($found) { & $row @{ systemuserid = $found; fullname = (& $userName $found) } }) }
                }
                "^roles\?.*name eq '([^']+)'" { return @{ value = @(& $row @{ roleid = $Matches[1] }) } }
                '^roles\(System Administrator\)/systemuserroles_association' { return @{ value = @(& $row @{ systemuserid = $w.Admin; fullname = 'Alice Admin'; applicationid = $null; isdisabled = $false }) } }
                '^roles\(Spaarke IP User\)/systemuserroles_association' { return @{ value = @($w.IpUsers | ForEach-Object { & $row $_ }) } }
                '^roles\(Spaarke IP Administrator\)/systemuserroles_association' { return @{ value = @() } }
                '^roles\(Spaarke IP Administrator\)/teamroles_association' { return @{ value = @(& $row @{ teamid = 'ops'; name = 'Ops Team' }) } }   # held through a team
                '^roles\(.*/teamroles_association' { return @{ value = @() } }
                '^teams\(ops\)/teammembership_association' { return @{ value = @(& $row @{ systemuserid = $w.IpAdmin; fullname = 'Ada Administrator'; isdisabled = $false }) } }
                '^systemusers\(([0-9a-f-]+)\)/Microsoft\.Dynamics\.CRM\.RetrievePrincipalAttributePrivileges\(\)' {
                    $who = $Matches[1]
                    return & $row @{ AttributePrivileges = @($w.Pairs | ForEach-Object { & $row @{ AttributeId = "id-$_"; CanRead = $(if ($w.Masked[$who] -eq $_) { 0 } else { 4 }) } }) }
                }
                '^sprk_recordtype_refs\?' { return @{ value = @('sprk_iprenewal', 'sprk_ipright', 'sprk_ipfamily', 'sprk_event' | ForEach-Object { & $row @{ sprk_recordtype_refid = "type-$_"; sprk_recordlogicalname = $_ } }) } }
                '^sprk_fieldmappingprofiles\?' { return @{ value = @('sprk_iprenewal', 'sprk_ipright', 'sprk_ipfamily', 'sprk_event' | ForEach-Object { & $row @{ sprk_fieldmappingprofileid = "profile-$_"; _sprk_targetrecordtype_value = "type-$_" } }) } }
                "^(sprk_fieldmappingrules|sprk_emailupdatefields|sprk_aitopicregistries)\?.*eq '([^']+)'" { return @{ value = @($w.Config["$($Matches[1])|$($Matches[2])"] | Where-Object { $_ } | ForEach-Object { & $row $_ }) } }
                "^EntityDefinitions\(LogicalName='([^']+)'\)/ManyToOneRelationships" {
                    $t = $Matches[1]
                    return @{ value = @($w.Pairs | Where-Object { $_ -like "$t.*id" } | ForEach-Object { & $row @{ ReferencingAttribute = ($_ -split '\.')[1]; ReferencingEntityNavigationPropertyName = ($_ -split '\.')[1] } }) }
                }
                "^EntityDefinitions\(LogicalName='sprk_iprenewal'\)/Keys" { return @{ value = @($w.Keys | ForEach-Object { & $row @{ SchemaName = $_ } }) } }
                "^EntityDefinitions\(LogicalName='([^']+)'\)/Attributes\(LogicalName='([^']+)'\)" {
                    $key = "$($Matches[1]).$($Matches[2])"
                    return & $row @{ '@odata.type' = '#Microsoft.Dynamics.CRM.PicklistAttributeMetadata'; LogicalName = $Matches[2]; MetadataId = "id-$key"; IsSecured = [bool]$w.Secured[$key] }
                }
                "^EntityDefinitions\(LogicalName='([^']+)'\)\?" { return & $row @{ MetadataId = "meta-$($Matches[1])"; EntitySetName = @{ sprk_iprenewal = 'sprk_iprenewals'; sprk_ipright = 'sprk_iprights'; sprk_ipfamily = 'sprk_ipfamilies' }[$Matches[1]] } }
                "^systemforms\?.*objecttypecode eq '([^']+)'" { return @{ value = @(& $row @{ formid = "form-$($Matches[1])"; type = $w.FormType; name = 'Maker Name'; formxml = $(if ($w.FormXml[$Matches[1]]) { $w.FormXml[$Matches[1]] } else { '<form/>' }) }) } }
                "^savedqueries\?.*returnedtypecode eq '([^']+)'" {
                    $t = $Matches[1]
                    $cells = @($w.Pairs | Where-Object { $_ -like "$t.*" } | ForEach-Object { '<cell name="' + ($_ -split '\.')[1] + '"/>' }) -join ''
                    return @{ value = @(& $row @{ savedqueryid = "view-$t"; layoutxml = "<grid><row>$cells</row></grid>" }) }
                }
                '^customcontroldefaultconfigs\?' { return @{ value = @(if ($w.EditableGrid) { & $row @{ controldescriptionxml = '<x><EnableEditing static="true" type="Enum">yes</EnableEditing></x>' } }) } }
                '^webresourceset\?' { return @{ value = @($w.WebResources | ForEach-Object { & $row @{ name = $_.name; webresourcetype = 3; content = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($_.text)) } }) } }
                '^workflows\?' { return @{ value = @($w.Processes | ForEach-Object { & $row $_ }) } }
                "^fieldpermissions\?.*expand=fieldsecurityprofileid.*entityname eq '([^']+)' and attributelogicalname eq '([^']+)'" {
                    $name = $w.OtherGrants["$($Matches[1]).$($Matches[2])"]
                    return @{ value = @(if ($name) { & $row @{ canupdate = 4; cancreate = 0; fieldsecurityprofileid = (& $row @{ name = $name }) } }) }
                }
                "^fieldpermissions\?.*_fieldsecurityprofileid_value eq ([0-9a-f-]+) and entityname eq '([^']+)' and attributelogicalname eq '([^']+)'" {
                    $perm = $w.Perms["$($Matches[1])|$($Matches[2]).$($Matches[3])"]
                    return @{ value = @(if ($perm) { & $row $perm }) }
                }
            }
            throw "Test: unexpected read $u"
        }
    }

    Context '<Name>' -ForEach $script:TargetCases {
        It 'the dry run names every column, asks for its confirmation switch, and writes nothing' {
            $w = Reset-World $Name 'Before'
            $w.Pairs.Count | Should -Be $Count
            $r = Invoke-Script $Name
            $r.Error | Should -BeNullOrEmpty
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'DRY RUN complete'
            $r.Output | Should -Not -Match '(?m)^\s+(FAIL|MISSING)\s'
            foreach ($p in $w.Pairs) { $r.Output | Should -Match ('WOULD\s+secure ' + [regex]::Escape($p) + ',') }
            $r.Output | Should -Match "INFO\s+\(p4\) -$Switch is required for -Apply"
            $w.Writes.Count | Should -Be 0
        }
        It '-Apply refuses without its confirmation switch and writes nothing (must fire)' {
            $w = Reset-World $Name 'Before'; $w.AllowWrites = $true
            Assert-Refused (Invoke-Script $Name @{ Apply = $true }) "FAIL\s+\(p4\) -$Switch not passed"
        }
        It 'refuses the confirmation switch of another target' {
            [void](Reset-World $Name 'Before')
            $other = @($script:Switches.Keys | Where-Object { $_ -ne $Name } | Sort-Object)[0]
            (Invoke-Script $Name @{ $script:Switches[$other] = $true }).Error | Should -Match "-$($script:Switches[$other]) applies to -Target $other only"
        }
        It '-Apply secures exactly its columns, grants both profiles and publishes (must not fire)' {
            $w = Reset-World $Name 'Before'
            $r = Invoke-Apply $Name
            $r.Error | Should -BeNullOrEmpty
            $r.Output | Should -Match 'PASS: '
            $r.ExitCode | Should -Be 0
            @($w.Writes | Where-Object { $_ -like 'Put *' }).Count | Should -Be $Count
            foreach ($p in $w.Pairs) {
                $w.Secured[$p] | Should -BeTrue
                $w.Perms["$($w.Reader)|$p"].canread | Should -Be 4
                $w.Perms["$($w.Reader)|$p"].canupdate | Should -Be 0
                $w.Perms["$($w.Writer)|$p"].cancreate | Should -Be 4
                $w.Perms["$($w.Writer)|$p"].canupdate | Should -Be 4
            }
            foreach ($t in @($script:List[$Name].Keys)) { "$($w.PublishXml)" | Should -Match "<entity>$t</entity>" }
        }
        It '-Verify passes on a conforming environment and fails while one column is unsecured' {
            $w = Reset-World $Name 'Locked'
            $r = Invoke-Script $Name @{ Verify = $true }
            $r.Output | Should -Match 'PASS: '
            $r.ExitCode | Should -Be 0
            $w.Secured[$w.Pairs[0]] = $false
            $r = Invoke-Script $Name @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match ('MISSING\s+' + [regex]::Escape($w.Pairs[0]) + ' is NOT field-secured')
            $w.Writes.Count | Should -Be 0
        }
        It '-Revert is a dry run; -Revert -Apply takes back exactly this target and publishes' {
            $w = Reset-World $Name 'Locked'
            $w.Secured['sprk_matter.sprk_accesspermission'] = $true
            $r = Invoke-Script $Name @{ Revert = $true }
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'DRY RUN complete'
            $w.Writes.Count | Should -Be 0
            $w.AllowWrites = $true
            $r = Invoke-Script $Name @{ Revert = $true; Apply = $true }
            $r.ExitCode | Should -Be 0
            foreach ($p in $w.Pairs) { $w.Secured[$p] | Should -BeFalse }
            $w.Secured['sprk_matter.sprk_accesspermission'] | Should -BeTrue
            @($w.Writes | Where-Object { $_ -like 'Put *' }).Count | Should -Be $Count
            @($w.Writes | Where-Object { $_ -notlike 'Put *' }) | Should -Be @('Post PublishXml')
        }
    }

    Context 'the renewal row''s own preconditions' {
        It '-Apply refuses while the retired key exists; -Verify fails on it (must fire)' {
            $w = Reset-World 'IpRenewalRow' 'Before'; $w.Keys = @('sprk_iprenewal_source', 'sprk_iprenewal_rightperiod')
            Assert-Refused (Invoke-Apply 'IpRenewalRow') 'FAIL\s+\(p8\) the retired alternate key sprk_iprenewal_rightperiod exists'
            $w = Reset-World 'IpRenewalRow' 'Locked'; $w.Keys = @('sprk_iprenewal_rightperiod')
            (Invoke-Script 'IpRenewalRow' @{ Verify = $true }).ExitCode | Should -Be 1
        }
        It '-Apply refuses unless the row-id check answers 0: <Case> (must fire)' -ForEach @(
            @{ Case = 'two rows with another id'; Exit = 1; Out = 'Renewal rows: 7. With another id than the computed one: 2.'; Pattern = 'FAIL\s+\(p9\) 2 of 7 renewal rows' }
            @{ Case = 'the check failed'; Exit = 1; Out = 'no answer'; Pattern = 'FAIL\s+\(p9\) the renewal row ids could not be checked' }
            @{ Case = 'counts of 0 with a failing exit code'; Exit = 1; Out = 'Renewal rows: 7. With another id than the computed one: 0.'; Pattern = 'FAIL\s+\(p9\) 0 of 7 renewal rows' }
        ) {
            $w = Reset-World 'IpRenewalRow' 'Before'; $w.RowCheck = @{ Exit = $Exit; Out = $Out }
            Assert-Refused (Invoke-Apply 'IpRenewalRow') $Pattern
        }
        It 'asks for the key and the row ids for the renewal row only' {
            $w = Reset-World 'IpRightStatus' 'Before'; $w.Keys = @('sprk_iprenewal_rightperiod'); $w.RowCheck = @{ Exit = 1; Out = '' }
            (Invoke-Script 'IpRightStatus').Output | Should -Not -Match '\(p8\)|\(p9\)'
            Should -Invoke pwsh -Times 0 -Exactly
        }
    }

    It 'the instruction target says that nobody can set a renewal instruction until 064c ships; no other target says it' {
        [void](Reset-World 'IpRenewalInstruction' 'Before')
        (Invoke-Script 'IpRenewalInstruction').Output | Should -Match 'nobody can set a renewal instruction in this environment until the typed instruction path \(task 064c\) ships'
        [void](Reset-World 'IpRightStatus' 'Before')
        (Invoke-Script 'IpRightStatus').Output | Should -Not -Match 'nobody can set'
    }

    Context 'writers and readers' {
        It '-Apply refuses, before anything is secured, while another profile grants update (must fire); -Verify fails on it' {
            $w = Reset-World 'IpRightStatus' 'Before'; $w.OtherGrants['sprk_ipright.sprk_lifecycle'] = 'Another profile'
            Assert-Refused (Invoke-Apply 'IpRightStatus') "FAIL\s+\(p11\) profile 'Another profile' already grants create or update on sprk_ipright\.sprk_lifecycle"
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.OtherGrants['sprk_ipright.sprk_lifecycle'] = 'Another profile'
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match "FAIL\s+profile 'Another profile' can also write sprk_ipright\.sprk_lifecycle"
        }
        It '-Verify fails on a missing writer grant, a writer without update, and a reader with update (must fire)' {
            $w = Reset-World 'IpRenewalRow' 'Locked'
            $w.Perms.Remove("$($w.Writer)|sprk_iprenewal.sprk_outcome")
            $w.Perms["$($w.Writer)|sprk_iprenewal.sprk_paidon"].canupdate = 0
            $w.Perms["$($w.Reader)|sprk_iprenewal.sprk_pipeline"].canupdate = 4
            $r = Invoke-Script 'IpRenewalRow' @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'MISSING\s+Spaarke BFF-Managed Field Writers on sprk_iprenewal\.sprk_outcome'
            $r.Output | Should -Match 'FAIL\s+Spaarke BFF-Managed Field Writers on sprk_iprenewal\.sprk_paidon is read=4 create=4 update=0'
            $r.Output | Should -Match 'FAIL\s+Spaarke BFF-Managed Field Readers on sprk_iprenewal\.sprk_pipeline is read=4 create=0 update=4'
        }
        It 'needs the Ontology writer named, and holding the writer profile, where it writes the columns: <_> (must fire)' -ForEach 'IpRightStatus', 'IpRightLastChangedBy' {
            [void](Reset-World $_ 'Locked')
            $r = Invoke-Script $_ @{ Verify = $true } -NoOntologyWriter
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+\(p3\) -OntologyWriterApplicationId is required'
            $w = Reset-World $_ 'Before'; [void]$w.WriterUsers.Remove($w.Ontology)
            Assert-Refused (Invoke-Apply $_) 'FAIL\s+\(p3\) 1 of 2 named writer application user\(s\) hold the writer profile'
        }
        It 'fails on any other member of the writer profile: a user, a team (must fire)' {
            $w = Reset-World 'IpRenewalRow' 'Before'; $w.WriterUsers.Add($w.Stranger); $w.WriterTeams = @($w.UnitTeam)
            Assert-Refused (Invoke-Apply 'IpRenewalRow') 'FAIL\s+\(p3\) 1 other user\(s\) and 1 team\(s\) hold the writer profile'
        }
        It 'fails while a business unit''s default team is not on the reader profile (must fire)' {
            $w = Reset-World 'IpRightStatus' 'Before'; [void]$w.ReaderTeams.Remove($w.UnitTeam)
            Assert-Refused (Invoke-Apply 'IpRightStatus') 'FAIL\s+\(p2\) the reader profile is on 1 of 2 business units'' default teams'
        }
        It '-Verify proves Read for the application, IP User and IP Administrator, and fails for a masked reader (must fire)' {
            $w = Reset-World 'IpRightStatus' 'Locked'
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            foreach ($p in $w.Pairs) {
                $r.Output | Should -Match ('OK\s+' + [regex]::Escape($p) + ' read by 2 of 2 writer application users: yes')
                $r.Output | Should -Match ('OK\s+' + [regex]::Escape($p) + ' read by 1 of 1 Spaarke IP User holders without System Administrator: yes')
                $r.Output | Should -Match ('OK\s+' + [regex]::Escape($p) + ' read by 1 of 1 Spaarke IP Administrator holders without System Administrator: yes')
            }
            foreach ($who in $w.User, $w.IpAdmin, $w.Bff) {
                $w.Masked = @{ $who = 'sprk_ipright.sprk_stageid' }
                $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
                $r.ExitCode | Should -Be 1
                $r.Output | Should -Match 'FAIL\s+sprk_ipright\.sprk_stageid read by \d of \d .*: no'
                $r.Output | Should -Not -Match 'FAIL\s+sprk_ipright\.sprk_lifecycle'
            }
        }
        It '-Verify fails when nobody but administrators holds an IP role: Read is not proved' {
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.IpUsers = @($w.IpUsers[1])
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+Spaarke IP User holders without System Administrator: none'
        }
        It '-Verify names a secured column that is compared on the caller''s own read: <_> (must fire)' -ForEach @(
            'sprk_st27state', 'sprk_st27stage', 'sprk_approvedbyuserid', 'sprk_approvedbycontactid', 'sprk_approvedtofileon', 'sprk_filingdate', 'sprk_nationalphaseentrydate') {
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.Secured["sprk_ipright.$_"] = $true
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match "FAIL\s+sprk_ipright\.$_ is field-secured"
            $r.Output | Should -Match 'FAIL \(1\):'
        }
        It 'a failed grant leaves its column unsecured, and the run stops' {
            $w = Reset-World 'IpRightStatus' 'Before'; $w.FailGrant = 'sprk_ipright.sprk_lifecycle'
            (Invoke-Apply 'IpRightStatus').Error | Should -Match 'grant refused'
            $w.Secured['sprk_ipright.sprk_lifecycle'] | Should -BeFalse
            $w.Secured['sprk_ipright.sprk_stageid'] | Should -BeFalse
        }
    }

    Context 'what writes the columns' {
        It 'lists every form, view, flow and web resource; the active flow and the web resources refuse -Apply (must fire)' {
            $build = {
                $w = Reset-World 'IpRightStatus' 'Before'
                $w.WebResources = @(
                    @{ name = 'sprk_page.html'; text = 'await x.updateRecord("sprk_ipright",i,{sprk_lifecycle:1})' }
                    @{ name = 'sprk_ipright_form.js'; text = 'ctx.getAttribute("sprk_stageid").setValue(null)' }
                    @{ name = 'sprk_other.js'; text = 'ctx.getAttribute("sprk_stageid").setValue(null)' }
                )
                $w.FormXml = @{ sprk_ipright = '<form><formLibraries><Library name="sprk_ipright_form.js"/></formLibraries><control id="a" datafieldname="sprk_stageid"/><control id="b" datafieldname="sprk_lifecycle" disabled="true"/></form>' }
                $w.EditableGrid = $true
                $w.Processes = @(
                    @{ workflowid = 'flow-1'; name = 'Maker Name'; category = 5; primaryentity = 'none'; statecode = 1; xaml = ''; clientdata = '{"entityName":"sprk_iprights","item/sprk_StageId@odata.bind":"x"}' }
                    @{ workflowid = 'flow-2'; name = 'Maker Name'; category = 5; primaryentity = 'none'; statecode = 0; xaml = ''; clientdata = '{"entityName":"sprk_iprights","item/sprk_lifecycle":1}' }
                    @{ workflowid = 'flow-3'; name = 'Maker Name'; category = 5; primaryentity = 'none'; statecode = 1; xaml = ''; clientdata = '{"entityName":"sprk_events","item/sprk_lifecycle":1}' }
                )
                $w
            }
            $w = & $build
            $r = Invoke-Script 'IpRightStatus'
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'INFO\s+\(p4\) form form-sprk_ipright on sprk_ipright can edit sprk_stageid;'
            $r.Output | Should -Match 'INFO\s+\(p4\) view view-sprk_ipright on sprk_ipright can edit sprk_closedreasonid, sprk_lifecycle, sprk_stageid;'
            $r.Output | Should -Match 'FAIL\s+\(p4\) active cloud flow flow-1 WRITES sprk_ipright\.sprk_stageid'
            $r.Output | Should -Match 'INFO\s+\(p4\) inactive cloud flow flow-2 WRITES sprk_ipright\.sprk_lifecycle'
            $r.Output | Should -Match "FAIL\s+\(p4\) web resource 'sprk_page\.html' WRITES sprk_ipright"
            $r.Output | Should -Match "FAIL\s+\(p4\) web resource 'sprk_ipright_form\.js' WRITES a column of its form"
            $r.Output | Should -Not -Match 'flow-3|sprk_other\.js'
            $w.Writes.Count | Should -Be 0
            [void](& $build)
            Assert-Refused (Invoke-Apply 'IpRightStatus') 'active cloud flow flow-1'
        }
        It 'a form with the column disabled, a quick view form and a read-only grid are not writers (must not fire)' {
            $w = Reset-World 'IpRightStatus' 'Before'
            $w.FormXml = @{ sprk_ipright = '<form><control id="a" datafieldname="sprk_stageid" disabled="true"/></form>' }
            $r = Invoke-Script 'IpRightStatus'
            $r.Output | Should -Match 'forms on sprk_ipright: 0 of 1 can edit'
            $r.Output | Should -Match 'views on sprk_ipright: 0 of 1 can edit one of the columns \(1 show one'
            $w.FormType = 6; $w.FormXml = @{ sprk_ipright = '<form><control id="a" datafieldname="sprk_stageid"/></form>' }
            (Invoke-Script 'IpRightStatus').Output | Should -Match 'forms on sprk_ipright: 0 of 1 can edit'
        }
        It 'fails when no web resource was read: an empty scan proves nothing (must fire)' {
            $w = Reset-World 'IpRightStatus' 'Before'; $w.WebResources = @()
            Assert-Refused (Invoke-Apply 'IpRightStatus') 'FAIL\s+\(p4\) no web resource was read'
        }
        It 'a configuration row counts on a table of the target, or on a table that cannot be read, and not on another table' {
            $w = Reset-World 'IpRenewalRow' 'Before'
            $w.Config = @{
                'sprk_fieldmappingrules|sprk_duedate'     = @(@{ _sprk_fieldmappingprofile_value = 'profile-sprk_event' })
                'sprk_emailupdatefields|sprk_duedate'     = @(@{ _sprk_targetentity_value = 'type-sprk_event' })
                'sprk_aitopicregistries|sprk_duedate'     = @(@{ sprk_hostentity = 'sprk_event' })
            }
            $r = Invoke-Script 'IpRenewalRow'
            $r.Output | Should -Match 'OK\s+\(p5\) no field mapping rule'
            $w.Config = @{
                'sprk_fieldmappingrules|sprk_duedate'  = @(@{ _sprk_fieldmappingprofile_value = 'profile-sprk_iprenewal' })
                'sprk_emailupdatefields|sprk_paidon'   = @(@{ _sprk_targetentity_value = $null })
                'sprk_aitopicregistries|sprk_decision' = @(@{ sprk_hostentity = 'sprk_iprenewal' })
            }
            $r = Invoke-Apply 'IpRenewalRow'
            Assert-Refused $r 'FAIL\s+\(p5\) 1 field mapping rule\(s\) target sprk_iprenewal\.sprk_duedate'
            $r.Output | Should -Match 'FAIL\s+\(p5\) 1 email update field\(s\) target sprk_paidon on a table that could not be read'
            $r.Output | Should -Match 'FAIL\s+\(p5\) 1 AI topic registry row\(s\) target sprk_iprenewal\.sprk_decision'
        }
    }

    It 'the engine keeps -Revert and names from the other targets, and names out of the IP targets' {
        $engine = Join-Path $script:RepoRoot 'scripts' 'Set-DocumentPointerFieldSecurity.ps1'
        $common = @{ EnvironmentUrl = 'https://example.crm.dynamics.com'; BffApplicationIds = @($script:BffAppId) }
        { & $engine @common -Target InvoiceFamilyLinks -Revert } | Should -Throw '*apply to the IP targets only*'
        { & $engine @common -Target IpRightStatus -ListSystemAdministrators } | Should -Throw '*never names*'
        { & $engine @common -Target IpRightStatus -Revert -Verify } | Should -Throw '*separate modes*'
    }
}

Describe 'Find-IpColumnWriter.ps1: what a process sets' {
    BeforeAll {
        . (Join-Path $script:RepoRoot 'scripts' 'common' 'Find-IpColumnWriter.ps1')
        $script:IpList = New-IpColumnList -Columns @{ sprk_ipright = @('sprk_stageid') } -EntitySets @{ sprk_ipright = 'sprk_iprights' }
    }
    It 'a form script that sets the column fires; one that sets a column whose name starts the same, or only reads it, does not' {
        [bool](Find-IpFormScriptWrite -Text 'c.getAttribute("sprk_stageid").setValue(null)' -List $script:IpList) | Should -BeTrue
        [bool](Find-IpFormScriptWrite -Text 'c.getAttribute("sprk_stageidold").setValue(null)' -List $script:IpList) | Should -BeFalse
        [bool](Find-IpFormScriptWrite -Text 'var v = c.getAttribute("sprk_stageid").getValue();' -List $script:IpList) | Should -BeFalse
    }
    It '<Case>' -ForEach @(
        @{ Case = 'a classic workflow that sets the column fires'; Category = 0; Primary = 'sprk_event'; Xaml = '<mxswa:SetEntityProperty Attribute="sprk_stageid" Entity="[e]" EntityName="sprk_ipright" Value="[v]" />'; Data = ''; Want = 1 }
        @{ Case = 'a workflow that sets the same column of another table does not fire'; Category = 0; Primary = 'sprk_ipright'; Xaml = '<mxswa:SetEntityProperty Attribute="sprk_stageid" Entity="[e]" EntityName="sprk_event" Value="[v]" />'; Data = ''; Want = 0 }
        @{ Case = 'a workflow that reads the column does not fire'; Category = 0; Primary = 'sprk_ipright'; Xaml = '<mxswa:GetEntityProperty Attribute="sprk_stageid" Entity="[e]" EntityName="sprk_ipright" Value="[v]" />'; Data = ''; Want = 0 }
        @{ Case = 'a flow that only filters on the column does not fire'; Category = 5; Primary = 'none'; Xaml = ''; Data = '{"entityName":"sprk_iprights","$filter":"sprk_stageid eq null"}'; Want = 0 }
        @{ Case = 'a flow on a table whose name starts the same does not fire'; Category = 5; Primary = 'none'; Xaml = ''; Data = '{"entityName":"sprk_iprightlinks","item/sprk_stageid":1}'; Want = 0 }
        @{ Case = 'a business process flow with the column on a step is listed'; Category = 4; Primary = 'sprk_ipright'; Xaml = '<Control DataFieldName="sprk_stageid" />'; Data = ''; Want = 1 }
    ) {
        @(Find-IpProcessWrite -Category $Category -PrimaryEntity $Primary -Xaml $Xaml -ClientData $Data -List $script:IpList).Count | Should -Be $Want
    }
}
