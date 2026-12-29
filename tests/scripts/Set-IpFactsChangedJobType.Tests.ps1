#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0.0' }
<#
    Set-IpFactsChangedJobType.ps1 against an in-memory Dataverse: what it writes, what it refuses, and what -Verify checks.
    Runs offline: the shared module's request function (Invoke-Dv) and its token function are replaced inside the module, and the
    membership helper's Invoke-RestMethod is mocked.
#>
BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:ScriptPath = Join-Path $script:RepoRoot 'scripts' 'Set-IpFactsChangedJobType.ps1'
    $script:Text = Get-Content -Raw $script:ScriptPath
    Import-Module (Join-Path $script:RepoRoot 'scripts' 'ebilling' 'EbillingSchema.psm1') -Force

    $null = & (Get-Module EbillingSchema) {
        function script:Invoke-Dv {
            param([string]$Path, [string]$Method = 'GET', $Body = $null, [hashtable]$ExtraHeaders = @{}, [switch]$NoRetry)
            $f = $global:IpJt
            $f.Calls.Add("$Method $Path")
            if ($Method -ne 'GET') { $f.Writes.Add($Path) }
            if ($Path -eq 'InsertOptionValue') {
                $f.InsertTried = $true
                if ($f.InsertError) { throw [System.Exception]::new($f.InsertError) }
                $f.Options += @{ Value = $Body.Value; Label = $Body.Label.LocalizedLabels[0].Label }
                $f.Insert = @{ Body = $Body; Headers = $ExtraHeaders }
                return
            }
            if ($Path -eq 'PublishXml') {
                if ($f.PublishError) { throw [System.Exception]::new($f.PublishError) }
                $f.Publish = $Body.ParameterXml
                return
            }
            if ($Method -ne 'GET') { throw "fake: unexpected $Method $Path" }
            switch -Wildcard ($Path) {
                '*PicklistAttributeMetadata*' {
                    if ($null -eq $f.Options) { $e = [System.Exception]::new('HTTP 404: does not exist'); $e.Data['Status'] = 404; throw $e }
                    $seen = @($f.Options | Where-Object { $f.InsertTried -or $_.Value -notin @($f.HiddenUntilInsert) })
                    return [pscustomobject]@{ OptionSet = [pscustomobject]@{ IsGlobal = $f.Global; Name = 'choice'; Options = @($seen | ForEach-Object {
                                    [pscustomobject]@{ Value = $_.Value; Label = [pscustomobject]@{ UserLocalizedLabel = [pscustomobject]@{ Label = $_.Label } } } }) } }
                }
                '*/Privileges' { return [pscustomobject]@{ value = @(
                            [pscustomobject]@{ PrivilegeType = 'Write'; PrivilegeId = 'p-write'; Name = 'prvWritesprk_ProcessingJob' }
                            [pscustomobject]@{ PrivilegeType = 'Read'; PrivilegeId = 'p-read'; Name = 'prvReadsprk_ProcessingJob' }) } }
                '*/Attributes(*' { return [pscustomobject]@{ MetadataId = 'column-1' } }
                'EntityDefinitions*' { return [pscustomobject]@{ LogicalName = 'sprk_processingjob'; MetadataId = 'table-1' } }
                'solutions*' {
                    if ($Path -notlike "*uniquename eq 'SpaarkeMaster'*") { throw "fake: another solution was asked for: $Path" }
                    return [pscustomobject]@{ value = @($f.Solutions | ForEach-Object { [pscustomobject]@{ solutionid = $_ } }) }
                }
                'businessunits*' {
                    if ($f.UnitError) { throw [System.Exception]::new($f.UnitError) }
                    if ($Path -notlike "*name eq 'Secure Record'*") { throw "fake: another unit was asked for: $Path" }
                    return [pscustomobject]@{ value = @($f.Units | ForEach-Object { [pscustomobject]@{ businessunitid = $_ } }) }
                }
                'systemusers*' {
                    if ($Path -notlike '*_businessunitid_value eq unit-1*') { throw "fake: users of another unit: $Path" }
                    $users = if ($Path -like '*applicationid eq null*') { @($f.Users | Where-Object { -not $_.App }) } else { $f.Users }
                    return [pscustomobject]@{ value = @($users) }
                }
                'teams[?]*' {
                    foreach ($part in '_businessunitid_value eq unit-1', "name eq 'Secure Record Owners'", 'teamtype eq 0', 'isdefault eq false') {
                        if (-not $Path.Contains($part)) { throw "fake: the team filter misses '$part': $Path" }
                    }
                    return [pscustomobject]@{ value = @($f.Teams | ForEach-Object { [pscustomobject]@{ teamid = $_ } }) }
                }
                'teams(team-1)/teamroles_association*' { return [pscustomobject]@{ value = @($f.Roles.Keys | ForEach-Object { [pscustomobject]@{ roleid = $_ } }) } }
                'RetrieveRolePrivilegesRole*' {
                    $role = $Path.Substring($Path.IndexOf('@p=') + 3)
                    return [pscustomobject]@{ RolePrivileges = @($f.Roles[$role] | ForEach-Object { [pscustomobject]@{ PrivilegeId = $_ } }) }
                }
            }
            throw "fake: unexpected GET $Path"
        }
        function script:Get-DataverseToken { 'fake-token' }
    }

    $script:Labels = 'Document Save', 'Email Save', 'Share Links', 'Quick Create', 'Profile Summary', 'Indexing', 'Deep Analysis',
        'Intake run', 'Onboarding stage', 'Rules evaluation'
    function script:Options([object[]]$More = @()) { @(for ($i = 0; $i -lt $Labels.Count; $i++) { @{ Value = $i; Label = $Labels[$i] } }) + $More }
    $script:Ours = @{ Value = 10; Label = 'IP facts changed' }
    function script:Run([hashtable]$Mode = @{}) {
        $out = & $script:ScriptPath -EnvironmentUrl 'https://x' @Mode 6>&1 | Out-String
        @{ Exit = $LASTEXITCODE; Out = $out }
    }
    function script:Pairs { @($global:IpJt.Options | ForEach-Object { "$($_.Value)=$($_.Label)" }) }
}
AfterAll {
    Remove-Variable IpJt -Scope Global -ErrorAction SilentlyContinue
    Remove-Module EbillingSchema -Force -ErrorAction SilentlyContinue
}

Describe 'Set-IpFactsChangedJobType' {
    BeforeEach {
        Mock Invoke-RestMethod {
            if ($Method -ne 'Get' -or "$Uri" -notlike 'https://x/api/data/v9.2/solutioncomponents*0b430000-0000-4000-8000-0000000000f1*') { throw "fake: unexpected $Method $Uri" }
            [pscustomobject]@{ value = @($global:IpJt.Components) }
        }
        $global:IpJt = @{
            Solutions = @('0b430000-0000-4000-8000-0000000000f1')
            Components = @([pscustomobject]@{ objectid = 'table-1'; componenttype = 1; rootcomponentbehavior = 0 })
            Calls = [System.Collections.Generic.List[string]]::new(); Writes = [System.Collections.Generic.List[string]]::new()
            Options = (Options); Global = $false; HiddenUntilInsert = @(); InsertTried = $false
            Units = @('unit-1'); Teams = @('team-1'); Users = @(@{ App = $true }); Roles = @{ 'role-1' = @('p-other'); 'role-2' = @('p-read') }
        }
    }

    Context 'dry run (the default)' {
        It 'names the insert and writes nothing' {
            $r = Run
            $r.Exit | Should -Be 0
            $r.Out | Should -Match "WOULD\s+insert sprk_jobtype 10 'IP facts changed'"
            $global:IpJt.Writes.Count | Should -Be 0
        }
        It 'writes nothing when the option is there' {
            $global:IpJt.Options = Options @($Ours)
            $r = Run
            $r.Exit | Should -Be 0
            $r.Out | Should -Match 'EXISTS'
            $r.Out | Should -Not -Match 'WOULD'
            $global:IpJt.Writes.Count | Should -Be 0
        }
        It 'refuses -Apply together with -Verify' { { & $script:ScriptPath -Apply -Verify } | Should -Throw '*separate modes*' }
    }

    Context '-Apply' {
        It 'inserts the one option in the solution, publishes the one table and leaves the other options' {
            $before = Pairs
            $r = Run @{ Apply = $true }
            $r.Exit | Should -Be 0
            Pairs | Should -Be @($before + '10=IP facts changed')
            $global:IpJt.Insert.Body.EntityLogicalName | Should -Be 'sprk_processingjob'
            $global:IpJt.Insert.Body.AttributeLogicalName | Should -Be 'sprk_jobtype'
            $global:IpJt.Insert.Body.SolutionUniqueName | Should -Be 'SpaarkeMaster'
            $global:IpJt.Insert.Headers['MSCRM.SolutionUniqueName'] | Should -Be 'SpaarkeMaster'
            $global:IpJt.Publish | Should -Be '<importexportxml><entities><entity>sprk_processingjob</entity></entities></importexportxml>'
            $global:IpJt.Writes | Should -Be @('InsertOptionValue', 'PublishXml')
        }
        It 'writes nothing the second time' {
            $null = Run @{ Apply = $true }
            $global:IpJt.Writes.Clear()
            (Run @{ Apply = $true }).Exit | Should -Be 0
            $global:IpJt.Writes.Count | Should -Be 0
        }
        It 'does not add an option of someone else that is missing' {
            $global:IpJt.Options = @(Options | Where-Object { $_.Value -lt 9 })
            (Run @{ Apply = $true }).Exit | Should -Be 0
            Pairs | Should -Not -Contain '9=Rules evaluation'
            Pairs | Should -Contain '10=IP facts changed'
        }
        It 'accepts an insert refused as a duplicate after a stale read, and publishes nothing' {
            $global:IpJt.Options = Options @($Ours)
            $global:IpJt.HiddenUntilInsert = @(10)
            $global:IpJt.InsertError = 'HTTP 400: 0x80048403 option already exists'
            (Run @{ Apply = $true }).Exit | Should -Be 0
            $global:IpJt.Writes | Should -Be @('InsertOptionValue')
        }
        It 'exits 1 and publishes nothing when the insert fails' {
            $global:IpJt.InsertError = 'HTTP 403: privilege missing'
            (Run @{ Apply = $true }).Exit | Should -Be 1
            $global:IpJt.Writes | Should -Be @('InsertOptionValue')
        }
        It 'exits 1 and says the option is in when the publish fails' {
            $global:IpJt.PublishError = 'HTTP 500: x'
            $r = Run @{ Apply = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match 'was inserted, but publishing sprk_processingjob failed'
        }
    }

    Context 'a conflict is refused with exit 2 and nothing changed, in a dry run and with -Apply' {
        It '<Name>' -ForEach @(
            @{ Name = 'value 10 under another label'; More = @{ Value = 10; Label = 'Other' }; Says = "value 10 is labelled 'Other'" }
            @{ Name = 'value 10 under the label in another case'; More = @{ Value = 10; Label = 'IP Facts Changed' }; Says = 'value 10 is labelled' }
            @{ Name = 'the label on another value'; More = @{ Value = 11; Label = 'IP facts changed' }; Says = "label 'IP facts changed' as value 11" }
        ) {
            $global:IpJt.Options = Options @($More)
            foreach ($mode in @{}, @{ Apply = $true }) {
                $r = Run $mode
                $r.Exit | Should -Be 2
                $r.Out | Should -Match ([regex]::Escape($Says))
            }
            $global:IpJt.Writes.Count | Should -Be 0
            (Run @{ Verify = $true }).Exit | Should -Be 1
        }
        It 'a global choice' {
            $global:IpJt.Global = $true
            (Run @{ Apply = $true }).Exit | Should -Be 2
            $global:IpJt.Writes.Count | Should -Be 0
        }
    }

    Context '-Verify' {
        It 'fails before the option and passes after it, writing nothing itself' {
            $r = Run @{ Verify = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match "has no option 10 'IP facts changed'"
            $global:IpJt.Options = Options @($Ours)
            $r = Run @{ Verify = $true }
            $r.Exit | Should -Be 0
            $r.Out | Should -Match 'PASS'
            $global:IpJt.Writes.Count | Should -Be 0
        }
        It 'fails when <Name>' -ForEach @(
            @{ Name = 'there is no unit'; Set = @{ Units = @() }; Says = 'exactly one business unit' }
            @{ Name = 'there are two units'; Set = @{ Units = @('unit-1', 'unit-2') }; Says = 'found more than one' }
            @{ Name = 'there is no team'; Set = @{ Teams = @() }; Says = 'exactly one non-default Owner team' }
            @{ Name = 'there are two teams'; Set = @{ Teams = @('team-1', 'team-2') }; Says = 'found more than one' }
            @{ Name = 'a person is homed in the unit'; Set = @{ Users = @(@{ App = $true }, @{ App = $false }) }; Says = '1 user\(s\) who are not application users' }
            @{ Name = 'no role of the team holds Read on the table'; Set = @{ Roles = @{ 'role-1' = @('p-write') } }; Says = "holds prvReadsprk_ProcessingJob" }
            @{ Name = 'the team has no role'; Set = @{ Roles = @{} }; Says = "can't own sprk_processingjob rows" }
            @{ Name = 'the solution does not exist'; Set = @{ Solutions = @() }; Says = "solution 'SpaarkeMaster' not found" }
            @{ Name = 'the solution holds neither the choice nor the whole table'; Says = 'sprk_jobtype is not in solution'
                Set = @{ Components = @([pscustomobject]@{ objectid = 'table-1'; componenttype = 1; rootcomponentbehavior = 1 }) } }
            @{ Name = 'the unit cannot be read'; Set = @{ UnitError = 'HTTP 500: x' }; Says = 'ERROR' }
        ) {
            $global:IpJt.Options = Options @($Ours)
            foreach ($k in $Set.Keys) { $global:IpJt[$k] = $Set[$k] }
            $r = Run @{ Verify = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match $Says
            $r.Out | Should -Not -Match 'PASS'
        }
        It 'passes when the choice is in the solution by its own row' {
            $global:IpJt.Options = Options @($Ours)
            $global:IpJt.Components = @([pscustomobject]@{ objectid = 'column-1'; componenttype = 2; rootcomponentbehavior = $null })
            (Run @{ Verify = $true }).Exit | Should -Be 0
        }
        It 'fails, not passes, when the options cannot be read' {
            Mock Start-Sleep {} -ModuleName EbillingSchema
            $global:IpJt.Options = $null
            $r = Run @{ Verify = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match 'options could not be read'
        }
    }

    Context 'agreement with the code and the solution source' {
        It 'the value and label are the ones of the enum, the solution source and the data model document' {
            Get-Content -Raw (Join-Path $RepoRoot 'src/server/api/Sprk.Bff.Api/Models/ProcessingJob.cs') | Should -Match 'IpFactsChanged = 10\b'
            [xml]$xml = Get-Content -Raw (Join-Path $RepoRoot 'src/dataverse/solutions/SpaarkeMaster/Entities/sprk_ProcessingJob/Entity.xml')
            $option = $xml.SelectSingleNode("//optionset[@Name='new_sprk_processingjob_sprk_jobtype']/options/option[@value='10']/labels/label")
            $option.description | Should -BeExactly 'IP facts changed'
            Get-Content -Raw (Join-Path $RepoRoot 'docs/data-model/sprk_processingjob.md') | Should -Match '\| \*\*10\*\* \| \*\*IP facts changed\*\* \|'
        }
        It 'never deletes, updates or relabels an option, and publishes one table' {
            $script:Text | Should -Not -Match ('UpdateOptionValue|DeleteOptionValue|OrderOption|Publish' + "AllXml|-Method\s+'?(PUT|PATCH|DELETE)")
            $script:Text | Should -Match '<entity>\$Table</entity>'
        }
    }
}
