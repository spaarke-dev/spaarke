# Pester 5.7.1. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Deploy-RulesPolicyStoreSchema.Tests.ps1
# Rules Engine R1 task 302: scripts/rules/Deploy-RulesPolicyStoreSchema.ps1 adds the sprk_ruleset scope Official, the six field-secured
# release columns (the rules engine's own profile pair) and the sprk_ruletype option DocketingSettings. The script is written only (the
# live apply is task 700), so it is proved here with no environment and no network: the shared module's request function (Invoke-Dv)
# is replaced inside the module by an in-memory Dataverse, and the real script runs against it end to end.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:ScriptPath = Join-Path $script:RepoRoot 'scripts' 'rules' 'Deploy-RulesPolicyStoreSchema.ps1'
    $script:ModulePath = Join-Path $script:RepoRoot 'scripts' 'ebilling' 'EbillingSchema.psm1'

    Import-Module $script:ModulePath -Force
    $script:Module = Get-Module EbillingSchema

    $null = & $script:Module {
        function script:New-NotFound([string]$Path) {
            $e = [System.Exception]::new("API error (GET $Path) HTTP 404: does not exist")
            $e.Data['Status'] = 404
            throw $e
        }
        function script:ConvertTo-Options($attr) {
            return @($attr.Options | ForEach-Object { [pscustomobject]@{ Value = $_.Value; Label = [pscustomobject]@{ UserLocalizedLabel = [pscustomobject]@{ Label = $_.Label } } } })
        }
        function script:Invoke-Dv {
            param([string]$Path, [string]$Method = 'GET', $Body = $null, [hashtable]$ExtraHeaders = @{}, [switch]$NoRetry)
            $f = $global:Fake
            $f.Calls.Add("$Method $Path")
            if ($Method -eq 'GET') {
                if ($Path -match "^EntityDefinitions\(LogicalName='(?<t>[a-z_]+)'\)\?") {
                    if ($f.Tables -contains $Matches.t) { return [pscustomobject]@{ LogicalName = $Matches.t } }
                    New-NotFound $Path
                }
                if ($Path -match "^EntityDefinitions\(LogicalName='(?<t>[a-z_]+)'\)/Attributes\(LogicalName='(?<c>[a-z_]+)'\)(?<rest>.*)$") {
                    $key = "$($Matches.t).$($Matches.c)"; $attr = $f.Attrs[$key]; $rest = $Matches.rest
                    if (-not $attr) { New-NotFound $Path }
                    if ($rest -like '/Microsoft.Dynamics.CRM.PicklistAttributeMetadata*') { return [pscustomobject]@{ OptionSet = [pscustomobject]@{ IsGlobal = $false; Name = 'x'; Options = (ConvertTo-Options $attr) } } }
                    if ($rest -like '/Microsoft.Dynamics.CRM.LookupAttributeMetadata?*') { return [pscustomobject]@{ Targets = @($attr.Target) } }
                    if ($rest -match '^/Microsoft\.Dynamics\.CRM\.\w+AttributeMetadata$') { return [pscustomobject]@{ LogicalName = $Matches.c; IsSecured = [bool]$attr.IsSecured; Key = $key } }
                    return [pscustomobject]@{ LogicalName = $key.Split('.')[1]; AttributeType = $attr.Type; IsSecured = [bool]$attr.IsSecured
                        CanBeSecuredForRead = $true; CanBeSecuredForCreate = $true; CanBeSecuredForUpdate = $true }
                }
                if ($Path -match "^systemusers\?.*applicationid eq (?<a>[0-9a-f-]+)") { return [pscustomobject]@{ value = @($f.Users | Where-Object { $_.applicationid -eq $Matches.a }) } }
                if ($Path -like 'teams?*isdefault eq true*') { return [pscustomobject]@{ value = @($f.Teams) } }
                if ($Path -match "^fieldsecurityprofiles\?.*name eq '(?<n>[^']+)'") { return [pscustomobject]@{ value = @($f.Profiles | Where-Object { $_.name -eq $Matches.n }) } }
                if ($Path -match '^fieldsecurityprofiles\((?<id>[^)]+)\)/systemuserprofiles_association') { return [pscustomobject]@{ value = @($f.UserMembers[$Matches.id]) } }
                if ($Path -match '^fieldsecurityprofiles\((?<id>[^)]+)\)/teamprofiles_association') { return [pscustomobject]@{ value = @($f.TeamMembers[$Matches.id]) } }
                if ($Path -match "^fieldpermissions\?.*_fieldsecurityprofileid_value eq (?<id>\S+) and .*attributelogicalname eq '(?<c>[a-z_]+)'") {
                    return [pscustomobject]@{ value = @($f.Permissions | Where-Object { $_.ProfileId -eq $Matches.id -and $_.Column -eq $Matches.c } | ForEach-Object { [pscustomobject]@{ canread = $_.Read; cancreate = $_.Create; canupdate = $_.Update } }) }
                }
                throw "fake: unexpected GET $Path"
            }
            if ($Path -like 'EntityDefinitions(LogicalName=*)/Attributes' -and $Method -eq 'POST') {
                $t = ($Path -split "'")[1]; $c = $Body.SchemaName.ToLowerInvariant()
                $type = ($Body.'@odata.type' -replace '^Microsoft\.Dynamics\.CRM\.', '' -replace 'AttributeMetadata$', '')
                $f.Attrs["$t.$c"] = @{ Type = $type; Max = $Body.MaxLength; Options = @() }
                $f.Writes.Add("attribute $t.$c $type"); return $null
            }
            if ($Path -eq 'RelationshipDefinitions') {
                $c = $Body.Lookup.SchemaName.ToLowerInvariant()
                $f.Attrs["$($Body.ReferencingEntity).$c"] = @{ Type = 'Lookup'; Target = $Body.ReferencedEntity; Options = @() }
                $f.Writes.Add("relationship $($Body.ReferencingEntity).$c -> $($Body.ReferencedEntity)"); return $null
            }
            if ($Method -eq 'PUT' -and $Path -match "Attributes\(LogicalName='(?<c>[a-z_]+)'\)") {
                $f.Attrs["sprk_ruleset.$($Matches.c)"].IsSecured = [bool]$Body.IsSecured
                $f.Writes.Add("secure sprk_ruleset.$($Matches.c)=$($Body.IsSecured)"); return $null
            }
            if ($Path -eq 'InsertOptionValue') {
                $f.Attrs["$($Body.EntityLogicalName).$($Body.AttributeLogicalName)"].Options += @{ Value = $Body.Value; Label = $Body.Label.LocalizedLabels[0].Label }
                $f.Writes.Add("option $($Body.AttributeLogicalName)=$($Body.Value)"); return $null
            }
            if ($Path -eq 'fieldsecurityprofiles') {
                $id = [guid]::NewGuid().ToString(); $f.Profiles.Add([pscustomobject]@{ fieldsecurityprofileid = $id; name = $Body.name })
                $f.UserMembers[$id] = @(); $f.TeamMembers[$id] = @()
                $f.Writes.Add("profile $($Body.name)"); return [pscustomobject]@{ fieldsecurityprofileid = $id }
            }
            if ($Path -match '^fieldsecurityprofiles\((?<id>[^)]+)\)/(?<nav>systemuserprofiles|teamprofiles)_association/\$ref') {
                $id = $Matches.id; $ref = $Body.'@odata.id'
                if ($Matches.nav -eq 'systemuserprofiles') { $u = $f.Users | Where-Object { $ref -like "*($($_.systemuserid))" }; $f.UserMembers[$id] = @($f.UserMembers[$id]) + @($u) }
                else { $tm = $f.Teams | Where-Object { $ref -like "*($($_.teamid))" }; $f.TeamMembers[$id] = @($f.TeamMembers[$id]) + @($tm) }
                $f.Writes.Add("member $($Matches.nav) $ref"); return $null
            }
            if ($Path -eq 'fieldpermissions') {
                $profileId = ($Body.'fieldsecurityprofileid@odata.bind' -replace '^/fieldsecurityprofiles\(|\)$', '')
                $f.Permissions.Add([pscustomobject]@{ ProfileId = $profileId; Column = $Body.attributelogicalname; Read = $Body.canread; Create = $Body.cancreate; Update = $Body.canupdate })
                $f.Writes.Add("permission $profileId $($Body.attributelogicalname) r=$($Body.canread) c=$($Body.cancreate) u=$($Body.canupdate)"); return $null
            }
            if ($Path -eq 'PublishXml') { $f.Publishes.Add($Body.ParameterXml); return $null }
            throw "fake: unexpected $Method $Path"
        }
        function script:Get-DataverseToken { return 'fake-token' }
    }

    $script:BffApp = '5967251e-171c-46fe-a6c2-ef843c90309d'
    function New-Fake([object[]]$ScopeOptions = $null) {
        if (-not $ScopeOptions) { $ScopeOptions = @(@{ Value = 100000000; Label = 'Client default' }, @{ Value = 100000001; Label = 'Firm' }, @{ Value = 100000002; Label = 'Record' }, @{ Value = 100000003; Label = 'Firm record' }) }
        $global:Fake = @{
            Tables = @('sprk_ruleset', 'sprk_policyversion', 'systemuser')
            Calls = [System.Collections.Generic.List[string]]::new(); Writes = [System.Collections.Generic.List[string]]::new()
            Publishes = [System.Collections.Generic.List[string]]::new()
            Users = @([pscustomobject]@{ systemuserid = 'aaaaaaaa-0000-0000-0000-000000000001'; fullname = 'BFF app'; applicationid = $script:BffApp })
            Teams = @([pscustomobject]@{ teamid = 'bbbbbbbb-0000-0000-0000-000000000001'; name = 'Root BU'; _businessunitid_value = 'cccccccc-0000-0000-0000-000000000001'; businessunitid = [pscustomobject]@{ name = 'Root BU'; isdisabled = $false } })
            Profiles = [System.Collections.Generic.List[object]]::new(); UserMembers = @{}; TeamMembers = @{}
            Permissions = [System.Collections.Generic.List[object]]::new()
            Attrs = @{
                'sprk_ruleset.sprk_scope' = @{ Type = 'Picklist'; Options = $ScopeOptions }
                'sprk_policyversion.sprk_ruletype' = @{ Type = 'Picklist'; Options = @(100000000..100000016 | ForEach-Object { @{ Value = $_; Label = "T$_" } }) }
            }
        }
    }

    # Runs the real script in this process (against the in-memory Dataverse); returns its output text and exit code. Only the BFF app id
    # the fake knows is passed, so the writer-member checks are exact.
    function Invoke-Script([hashtable]$Arguments) {
        $out = & $script:ScriptPath @Arguments -BffApplicationIds $script:BffApp *>&1 | Out-String
        return [pscustomobject]@{ Out = $out; Exit = $LASTEXITCODE }
    }

    $script:Columns = [ordered]@{ sprk_releaseid = 'String'; sprk_versionlabel = 'String'; sprk_contenthash = 'String'; sprk_schemaversion = 'String'; sprk_appliedon = 'DateTime'; sprk_appliedby = 'Lookup' }
}

AfterAll {
    Remove-Variable -Name Fake -Scope Global -ErrorAction SilentlyContinue
    Remove-Module EbillingSchema -Force -ErrorAction SilentlyContinue
}

Describe 'rules engine policy store schema (task 302)' {
    BeforeEach {
        # scripts/common/OntologyWriterUnit.ps1 reads business units with Invoke-RestMethod: no reserved unit exists in the fake.
        Mock Invoke-RestMethod { [pscustomobject]@{ value = @() } }
    }

    It '-PlanOnly lists the Official option, DocketingSettings, the six columns and the two grants, and makes no request' {
        New-Fake
        $r = Invoke-Script @{ PlanOnly = $true }
        $r.Exit | Should -Be 0
        $r.Out | Should -Match 'sprk_ruleset\.sprk_scope: add 100000004 = Official'
        $r.Out | Should -Match 'sprk_policyversion\.sprk_ruletype: add 100000022 = DocketingSettings'
        foreach ($c in $script:Columns.Keys) { $r.Out | Should -Match ([regex]::Escape("sprk_ruleset.$c")) }
        $r.Out | Should -Match "'Spaarke Rules Engine Field Writers' read=4 create=4 update=4"
        $r.Out | Should -Match "'Spaarke Rules Engine Field Readers' read=4 create=0 update=0"
        $global:Fake.Calls.Count | Should -Be 0
    }

    It 'refuses no mode and two modes (must fire)' {
        New-Fake
        { & $script:ScriptPath } | Should -Throw '*Choose a mode*'
        { & $script:ScriptPath -Apply -Verify } | Should -Throw '*separate modes*'
    }

    It '-WhatIf lists the Official option, the three release columns (and the rest), the profiles and the grants as WOULD, and writes nothing' {
        New-Fake
        $r = Invoke-Script @{ WhatIf = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $r.Out | Should -Match 'WOULD INSERT sprk_ruleset\.sprk_scope option 100000004 Official'
        $r.Out | Should -Match 'WOULD INSERT sprk_policyversion\.sprk_ruletype option 100000022 DocketingSettings'
        foreach ($c in $script:Columns.Keys) { $r.Out | Should -Match "WOULD CREATE $c \($($script:Columns[$c])" }
        $r.Out | Should -Match "WOULD +create 'Spaarke Rules Engine Field Writers'"
        $r.Out | Should -Match "WOULD +create 'Spaarke Rules Engine Field Readers'"
        $r.Out | Should -Match "WOULD GRANT 'Spaarke Rules Engine Field Writers' on sprk_ruleset\.sprk_contenthash \(read=4 create=4 update=4\)"
        @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }).Count | Should -Be 0
    }

    It '-Apply creates everything once, -Verify then passes, and a second -Apply creates nothing' {
        New-Fake
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        foreach ($c in $script:Columns.Keys) {
            $global:Fake.Attrs["sprk_ruleset.$c"].Type | Should -Be $script:Columns[$c]
            $global:Fake.Attrs["sprk_ruleset.$c"].IsSecured | Should -BeTrue -Because "$c is BFF-write-only"
        }
        $global:Fake.Attrs['sprk_ruleset.sprk_appliedby'].Target | Should -Be 'systemuser'
        $global:Fake.Attrs['sprk_ruleset.sprk_releaseid'].Max | Should -Be 100
        @($global:Fake.Attrs['sprk_ruleset.sprk_scope'].Options | ForEach-Object { [int]$_.Value }) | Should -Contain 100000004
        @($global:Fake.Attrs['sprk_policyversion.sprk_ruletype'].Options | ForEach-Object { [int]$_.Value }) | Should -Contain 100000022
        @($global:Fake.Attrs['sprk_policyversion.sprk_ruletype'].Options | Where-Object { $_.Value -ge 100000017 -and $_.Value -le 100000021 }).Count | Should -Be 0 -Because 'R1 reserves 100000017-21 and never inserts them'
        $global:Fake.ContainsKey('sprk_ruleset.sprk_domain') | Should -BeFalse
        @($global:Fake.Writes | Where-Object { $_ -like 'secure sprk_ruleset.sprk_domain*' }).Count | Should -Be 0 -Because 'sprk_domain is never field-secured (ontology-r1 review)'
        $global:Fake.Publishes[-1] | Should -Be '<importexportxml><entities><entity>sprk_ruleset</entity><entity>sprk_policyversion</entity></entities></importexportxml>'

        $writer = $global:Fake.Profiles | Where-Object { $_.name -eq 'Spaarke Rules Engine Field Writers' }
        @($global:Fake.UserMembers[$writer.fieldsecurityprofileid]).applicationid | Should -Be @($script:BffApp)
        @($global:Fake.TeamMembers[$writer.fieldsecurityprofileid]).Count | Should -Be 0

        $v = Invoke-Script @{ Verify = $true }
        $v.Exit | Should -Be 0 -Because $v.Out
        $v.Out | Should -Match 'PASS'

        $before = $global:Fake.Writes.Count
        $again = Invoke-Script @{ Apply = $true }
        $again.Exit | Should -Be 0 -Because $again.Out
        $global:Fake.Writes.Count | Should -Be $before -Because 'a second run creates, secures and grants nothing'
    }

    It 'the engine identity''s read grant: -Verify fails when the writer profile cannot read a release column (must fire)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $writer = $global:Fake.Profiles | Where-Object { $_.name -eq 'Spaarke Rules Engine Field Writers' }
        ($global:Fake.Permissions | Where-Object { $_.ProfileId -eq $writer.fieldsecurityprofileid -and $_.Column -eq 'sprk_contenthash' }).Read = 0
        $v = Invoke-Script @{ Verify = $true }
        $v.Exit | Should -Be 1
        $v.Out | Should -Match "read on sprk_ruleset\.sprk_contenthash is 0, expected 4 \(the engine identity's read grant\)"
    }

    It 'stops (exit 2, nothing written) when 100000004 already carries another label (must fire)' {
        New-Fake -ScopeOptions @(@{ Value = 100000000; Label = 'Client default' }, @{ Value = 100000004; Label = 'Something else' })
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match "value 100000004 is labelled 'Something else', expected 'Official'"
        $global:Fake.Writes.Count | Should -Be 0
    }

    It 'stops (exit 2, nothing written) when the writer profile exists with a human member (must fire)' {
        New-Fake
        $global:Fake.Profiles.Add([pscustomobject]@{ fieldsecurityprofileid = 'p-w'; name = 'Spaarke Rules Engine Field Writers' })
        $global:Fake.UserMembers['p-w'] = @($global:Fake.Users[0], [pscustomobject]@{ systemuserid = 'dddddddd-0000-0000-0000-000000000001'; fullname = 'A Person'; applicationid = $null })
        $global:Fake.TeamMembers['p-w'] = @()
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match "has member 'dddddddd-0000-0000-0000-000000000001'"
        $r.Out | Should -Not -MatchExactly 'A Person' -Because 'a member is named by its id only'
        $global:Fake.Writes.Count | Should -Be 0
    }

    It 'stops (exit 2, nothing written) when the writer profile exists with a team member (must fire)' {
        New-Fake
        $global:Fake.Profiles.Add([pscustomobject]@{ fieldsecurityprofileid = 'p-w'; name = 'Spaarke Rules Engine Field Writers' })
        $global:Fake.UserMembers['p-w'] = @($global:Fake.Users[0])
        $global:Fake.TeamMembers['p-w'] = @([pscustomobject]@{ teamid = 'eeeeeeee-0000-0000-0000-000000000001'; name = 'A Team' })
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match "has TEAM 'eeeeeeee-0000-0000-0000-000000000001' as a member"
        $r.Out | Should -Not -MatchExactly 'A Team' -Because 'a member is named by its id only'
        $global:Fake.Writes.Count | Should -Be 0
    }
}
