# Pester 5.7.1. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Deploy-RulesSimulationTable.Tests.ps1
# Rules Engine R1 task 303: scripts/rules/Deploy-RulesSimulationTable.ps1 creates the sprk_rulesimulation table and, behind -IncludeStoredFile,
# the Rules stored-file purposes and parent lookups on sprk_storedfile. The script is written only (the live apply is task 700), so it is
# proved here with no environment and no network: the shared module's single request function (Invoke-Dv) is replaced inside the module by
# an in-memory Dataverse, and the real script runs against it end to end. A second -Apply run must create nothing.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:ScriptPath = Join-Path $script:RepoRoot 'scripts' 'rules' 'Deploy-RulesSimulationTable.ps1'
    $script:ModulePath = Join-Path $script:RepoRoot 'scripts' 'ebilling' 'EbillingSchema.psm1'
    $script:Text = Get-Content -Raw $script:ScriptPath

    Import-Module $script:ModulePath -Force
    $script:Module = Get-Module EbillingSchema

    # The in-memory Dataverse. $global:Fake is read by the replaced Invoke-Dv.
    $null = & $script:Module {
        function script:New-NotFound([string]$Path) {
            $e = [System.Exception]::new("API error (GET $Path) HTTP 404: does not exist")
            $e.Data['Status'] = 404
            throw $e
        }
        function script:Get-OptionRows($Options) {
            return @($Options | Sort-Object { [int]$_.Value } | ForEach-Object {
                    [pscustomobject]@{ Value = [int]$_.Value; Label = [pscustomobject]@{ UserLocalizedLabel = [pscustomobject]@{ Label = $_.Label } } } })
        }
        function script:Invoke-Dv {
            param([string]$Path, [string]$Method = 'GET', $Body = $null, [hashtable]$ExtraHeaders = @{}, [switch]$NoRetry)
            $f = $global:Fake
            $f.Calls.Add("$Method $Path")
            # A test's fault: called before every write; it throws to refuse the write.
            if ($Method -ne 'GET' -and $f.OnWrite) { & $f.OnWrite $Method $Path $Body }
            if ($Method -eq 'GET') {
                if ($Path -match "^EntityDefinitions\(LogicalName='(?<t>[a-z_]+)'\)\?") {
                    $t = $f.Tables[$Matches.t]
                    if (-not $t) { New-NotFound $Path }
                    return [pscustomobject]@{ LogicalName = $Matches.t; OwnershipType = $t.Ownership; PrimaryNameAttribute = $t.Primary; EntitySetName = $t.EntitySet }
                }
                if ($Path -match "^EntityDefinitions\(LogicalName='(?<t>[a-z_]+)'\)/ManyToOneRelationships\?.*ReferencingAttribute eq '(?<c>[a-z_]+)'") {
                    $r = @($f.Rels.Values | Where-Object { $_.Referencing -eq $Matches.t -and $_.Column -eq $Matches.c })
                    return [pscustomobject]@{ value = @($r | ForEach-Object { [pscustomobject]@{ SchemaName = $_.Name; ReferencedEntity = $_.Referenced; CascadeConfiguration = [pscustomobject]@{ Delete = $_.Delete } } }) }
                }
                if ($Path -match "^EntityDefinitions\(LogicalName='(?<t>[a-z_]+)'\)/Attributes\(LogicalName='(?<c>[a-z_]+)'\)(?<rest>.*)$") {
                    $attr = $f.Attrs["$($Matches.t).$($Matches.c)"]
                    if (-not $attr) { New-NotFound $Path }
                    if ($Matches.rest -like '/Microsoft.Dynamics.CRM.PicklistAttributeMetadata*') {
                        if ($attr.Global) {
                            $gs = $f.GlobalSets[$attr.Global]
                            return [pscustomobject]@{ OptionSet = [pscustomobject]@{ IsGlobal = $true; Name = $attr.Global; Options = @(Get-OptionRows $gs.Options) } }
                        }
                        return [pscustomobject]@{ OptionSet = [pscustomobject]@{ IsGlobal = $false; Name = 'x'; Options = @(Get-OptionRows $attr.Options) } }
                    }
                    if ($Matches.rest -like '/Microsoft.Dynamics.CRM.LookupAttributeMetadata*') {
                        return [pscustomobject]@{ LogicalName = $Matches.c; Targets = @($attr.Target); IsSecured = [bool]$attr.Secured }
                    }
                    if ($Matches.rest -like '/Microsoft.Dynamics.CRM.StringAttributeMetadata*') {
                        return [pscustomobject]@{ LogicalName = $Matches.c; MaxLength = $attr.Max; RequiredLevel = [pscustomobject]@{ Value = $attr.Required } }
                    }
                    return [pscustomobject]@{ LogicalName = $Matches.c; AttributeType = $attr.Type; MaxLength = $attr.Max; IsSecured = [bool]$attr.Secured
                        CanBeSecuredForRead = $true; CanBeSecuredForCreate = $true; CanBeSecuredForUpdate = -not $attr.Unsecurable }
                }
                if ($Path -match "^GlobalOptionSetDefinitions\(Name='(?<n>[a-z_]+)'\)/") {
                    $gs = $f.GlobalSets[$Matches.n]
                    if (-not $gs) { New-NotFound $Path }
                    return [pscustomobject]@{ MetadataId = "gs-$($Matches.n)"; Name = $Matches.n; Options = @(Get-OptionRows $gs.Options) }
                }
                if ($Path -match "^RelationshipDefinitions\(SchemaName='(?<n>[A-Za-z_]+)'\)") {
                    if (-not $f.Rels.ContainsKey($Matches.n)) { New-NotFound $Path }
                    return [pscustomobject]@{ SchemaName = $Matches.n }
                }
                if ($Path -match '^sprk_rulesimulations\?') { return [pscustomobject]@{ '@odata.count' = $f.RowCount } }
                if ($Path -match "^fieldsecurityprofiles\?.*name eq '(?<n>[^']+)'") {
                    return [pscustomobject]@{ value = @($f.Profiles.Values | Where-Object { $_.name -eq $Matches.n } | ForEach-Object { [pscustomobject]@{ fieldsecurityprofileid = $_.id; name = $_.name } }) }
                }
                if ($Path -match '^fieldsecurityprofiles\((?<id>[^)]+)\)/systemuserprofiles_association') {
                    return [pscustomobject]@{ value = @($f.Profiles[$Matches.id].members | ForEach-Object { [pscustomobject]$_ }) }
                }
                if ($Path -match '^fieldsecurityprofiles\((?<id>[^)]+)\)/teamprofiles_association') { return [pscustomobject]@{ value = @($f.Profiles[$Matches.id].teams) } }
                if ($Path -match "^fieldpermissions\?.*_fieldsecurityprofileid_value eq (?<id>\S+) and entityname eq '(?<t>[a-z_]+)' and attributelogicalname eq '(?<c>[a-z_]+)'") {
                    $p = $f.Perms["$($Matches.id)|$($Matches.t).$($Matches.c)"]
                    if (-not $p) { return [pscustomobject]@{ value = @() } }
                    return [pscustomobject]@{ value = @([pscustomobject]@{ fieldpermissionid = 'p'; canread = $p.read; cancreate = $p.create; canupdate = $p.update }) }
                }
                throw "fake: unexpected GET $Path"
            }
            if ($Method -eq 'PUT') {
                if ($Path -match "^EntityDefinitions\(LogicalName='(?<t>[a-z_]+)'\)/Attributes\(LogicalName='(?<c>[a-z_]+)'\)/Microsoft.Dynamics.CRM.(?<k>[A-Za-z]+)AttributeMetadata$") {
                    $attr = $f.Attrs["$($Matches.t).$($Matches.c)"]
                    if ($Matches.k -eq 'String') { $attr.Max = [int]$Body.MaxLength; $attr.Required = [string]$Body.RequiredLevel.Value }
                    if ($Matches.k -eq 'Lookup') { $attr.Secured = [bool]$Body.IsSecured }
                    $f.Writes.Add("put $($Matches.t).$($Matches.c) $($Matches.k)"); return $null
                }
                throw "fake: unexpected PUT $Path"
            }
            if ($Path -eq 'EntityDefinitions') {
                $t = $Body.SchemaName.ToLowerInvariant()
                $f.Tables[$t] = @{ Ownership = $Body.OwnershipType; Primary = $Body.PrimaryNameAttribute; EntitySet = "${t}s" }
                # Dataverse ignores the primary name's MaxLength and RequiredLevel in the create body: it comes back as 850 / None.
                $f.Attrs["$t.$($Body.PrimaryNameAttribute)"] = @{ Type = 'String'; Max = 850; Required = 'None'; Options = @() }
                $f.Writes.Add("table $t $($Body.OwnershipType)"); return $null
            }
            if ($Path -like 'EntityDefinitions(LogicalName=*)/Attributes') {
                $t = ($Path -split "'")[1]
                $c = $Body.SchemaName.ToLowerInvariant()
                $type = ($Body.'@odata.type' -replace '^Microsoft\.Dynamics\.CRM\.', '' -replace 'AttributeMetadata$', '')
                $opts = @(); if ($Body.OptionSet) { $opts = @($Body.OptionSet.Options | ForEach-Object { @{ Value = $_.Value; Label = $_.Label.LocalizedLabels[0].Label } }) }
                $global = $null
                if ($Body.'GlobalOptionSet@odata.bind') { $global = ($Body.'GlobalOptionSet@odata.bind' -replace '^.*\(gs-', '' -replace '\)$', '') }
                $f.Attrs["$t.$c"] = @{ Type = $type; Max = $Body.MaxLength; Options = $opts; Global = $global; Required = 'None' }
                $f.Writes.Add("attribute $t.$c $type"); return $null
            }
            if ($Path -eq 'RelationshipDefinitions') {
                $c = $Body.Lookup.SchemaName.ToLowerInvariant()
                $f.Attrs["$($Body.ReferencingEntity).$c"] = @{ Type = 'Lookup'; Target = $Body.ReferencedEntity; Options = @() }
                $f.Rels[$Body.SchemaName] = @{ Name = $Body.SchemaName; Referencing = $Body.ReferencingEntity; Column = $c; Referenced = $Body.ReferencedEntity; Delete = $Body.CascadeConfiguration.Delete }
                $f.Writes.Add("relationship $($Body.SchemaName) $($Body.ReferencingEntity).$c -> $($Body.ReferencedEntity) delete=$($Body.CascadeConfiguration.Delete) menu=$($Body.AssociatedMenuConfiguration.Behavior)"); return $null
            }
            if ($Path -eq 'InsertOptionValue') {
                $f.GlobalSets[$Body.OptionSetName].Options += @{ Value = $Body.Value; Label = $Body.Label.LocalizedLabels[0].Label }
                $f.Writes.Add("option $($Body.OptionSetName)=$($Body.Value)"); return $null
            }
            if ($Path -eq 'fieldpermissions') {
                $id = ($Body.'fieldsecurityprofileid@odata.bind' -replace '^/fieldsecurityprofiles\(', '' -replace '\)$', '')
                $f.Perms["$id|$($Body.entityname).$($Body.attributelogicalname)"] = @{ read = $Body.canread; create = $Body.cancreate; update = $Body.canupdate }
                $f.Writes.Add("fieldpermission $id $($Body.entityname).$($Body.attributelogicalname) read=$($Body.canread) create=$($Body.cancreate) update=$($Body.canupdate)"); return $null
            }
            if ($Path -eq 'PublishXml') { $f.Publishes.Add($Body.ParameterXml); return $null }
            throw "fake: unexpected $Method $Path"
        }
        function script:Get-DataverseToken { throw 'fake: a token must never be requested in these tests' }
    }

    function New-Fake {
        $global:Fake = @{
            Tables = @{
                sprk_processingjob = @{ Ownership = 'UserOwned'; Primary = 'sprk_name'; EntitySet = 'sprk_processingjobs' }
                sprk_ruleset       = @{ Ownership = 'OrganizationOwned'; Primary = 'sprk_name'; EntitySet = 'sprk_rulesets' }
                sprk_policyversion = @{ Ownership = 'OrganizationOwned'; Primary = 'sprk_name'; EntitySet = 'sprk_policyversions' }
                sprk_storedfile    = @{ Ownership = 'UserOwned'; Primary = 'sprk_name'; EntitySet = 'sprk_storedfiles' }
                systemuser         = @{ Ownership = 'OrganizationOwned'; Primary = 'fullname'; EntitySet = 'systemusers' }
            }
            Attrs = @{}; Rels = @{}
            GlobalSets = @{
                sprk_policydomain      = @{ Options = @(@{ Value = 100000000; Label = 'Ontology' }, @{ Value = 100000001; Label = 'Billing' }, @{ Value = 100000002; Label = 'Docketing' }) }
                sprk_storedfilepurpose = @{ Options = @(
                        @{ Value = 100000000; Label = 'Procedure source' }, @{ Value = 100000001; Label = 'Invoice PDF' }, @{ Value = 100000002; Label = 'Invoice supporting file' },
                        @{ Value = 100000003; Label = 'Export file' }, @{ Value = 100000004; Label = 'Import report' }) }
            }
            Profiles = @{
                'w-1' = @{ id = 'w-1'; name = 'Spaarke BFF-Managed Field Writers'; members = @(@{ systemuserid = 'u1'; fullname = 'BFF'; applicationid = 'app-1' }); teams = @() }
                'r-1' = @{ id = 'r-1'; name = 'Spaarke BFF-Managed Field Readers'; members = @(); teams = @() }
            }
            Perms = @{}; RowCount = 0
            Calls = [System.Collections.Generic.List[string]]::new(); Writes = [System.Collections.Generic.List[string]]::new()
            Publishes = [System.Collections.Generic.List[string]]::new(); OnWrite = $null
        }
    }

    # Runs the real script in this process (against the in-memory Dataverse); returns its output text and exit code.
    function Invoke-Script([hashtable]$Arguments) {
        $out = & $script:ScriptPath @Arguments *>&1 | Out-String
        return [pscustomobject]@{ Out = $out; Exit = $LASTEXITCODE }
    }

    $script:ExpectedColumns = [ordered]@{
        sprk_domain = 'Picklist'; sprk_kind = 'Picklist'; sprk_status = 'Picklist'
        sprk_processingjob = 'Lookup'; sprk_releasefrom = 'Lookup'; sprk_releaseto = 'Lookup'; sprk_settingsversion = 'Lookup'
        sprk_createdcount = 'Integer'; sprk_changedcount = 'Integer'; sprk_supersededcount = 'Integer'
        sprk_unchangedcount = 'Integer'; sprk_heldcount = 'Integer'; sprk_errorcount = 'Integer'
        sprk_reportfile = 'Lookup'; sprk_completedon = 'DateTime'; sprk_createdbyperson = 'Lookup'
    }
}

AfterAll {
    Remove-Variable -Name Fake -Scope Global -ErrorAction SilentlyContinue
    Remove-Module EbillingSchema -Force -ErrorAction SilentlyContinue
}

Describe '-PlanOnly: the full plan with no connection' {
    BeforeEach {
        # A metadata read that finds nothing is re-read after 3 s; the fake's 404 is permanent, so never wait.
        Mock Start-Sleep {} -ModuleName EbillingSchema
        Mock Start-Sleep {}
    }
    It 'lists the table, every column, the purposes and the two parent lookups, and never touches the environment' {
        New-Fake
        $r = Invoke-Script @{ PlanOnly = $true; IncludeStoredFile = $true }
        $r.Exit | Should -Be 0
        $r.Out | Should -Match 'table sprk_rulesimulation'
        foreach ($c in $script:ExpectedColumns.Keys) { $r.Out | Should -Match ([regex]::Escape($c)) }
        $r.Out | Should -Match '100000004=Recalculation'
        $r.Out | Should -Match 'add 100000005 = Rules release bundle'
        $r.Out | Should -Match 'add 100000006 = Rules simulation report'
        $r.Out | Should -Match 'sprk_storedfile.sprk_ruleset'
        $r.Out | Should -Match 'sprk_storedfile.sprk_rulesimulation'
        $global:Fake.Calls.Count | Should -Be 0 -Because '-PlanOnly makes no request'
    }
    It 'reports section C as off without -IncludeStoredFile' {
        New-Fake
        $r = Invoke-Script @{ PlanOnly = $true }
        $r.Exit | Should -Be 0
        $r.Out | Should -Match 'section C .* is OFF'
        $r.Out | Should -Not -Match 'add 100000005'
    }
}

Describe 'modes' {
    BeforeEach {
        # A metadata read that finds nothing is re-read after 3 s; the fake's 404 is permanent, so never wait.
        Mock Start-Sleep {} -ModuleName EbillingSchema
        Mock Start-Sleep {}
    }
    It 'refuses to run without a mode (must fire)' {
        New-Fake
        { & $script:ScriptPath } | Should -Throw '*Choose a mode*'
    }
    It 'refuses two modes together (must fire)' {
        New-Fake
        { & $script:ScriptPath -Apply -Verify } | Should -Throw '*separate modes*'
        { & $script:ScriptPath -PlanOnly -Apply } | Should -Throw '*separate modes*'
    }
    It '-Apply is refused for any environment but DEV (must fire)' {
        New-Fake
        $r = Invoke-Script @{ Apply = $true; EnvironmentUrl = 'https://other.crm.dynamics.com' }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'runs only against'
        $global:Fake.Writes.Count | Should -Be 0
    }
}

Describe '-WhatIf: read only, lists what it would create' {
    BeforeEach {
        # A metadata read that finds nothing is re-read after 3 s; the fake's 404 is permanent, so never wait.
        Mock Start-Sleep {} -ModuleName EbillingSchema
        Mock Start-Sleep {}
    }
    It 'lists the table and every column as WOULD, and writes nothing' {
        New-Fake
        $r = Invoke-Script @{ WhatIf = $true }
        $r.Exit | Should -Be 0
        $r.Out | Should -Match 'WOULD CREATE table sprk_rulesimulation \(user-owned\)'
        foreach ($c in $script:ExpectedColumns.Keys) { $r.Out | Should -Match "WOULD CREATE $c \($($script:ExpectedColumns[$c])" }
        $r.Out | Should -Match 'SKIPPED  section C is off'
        $global:Fake.Writes.Count | Should -Be 0
        $global:Fake.Publishes.Count | Should -Be 0
        @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }).Count | Should -Be 0 -Because 'a dry run issues no write request of any kind'
    }
    It 'with -IncludeStoredFile also lists the purposes, the lookups and the field security as WOULD, and writes nothing' {
        New-Fake
        $r = Invoke-Script @{ WhatIf = $true; IncludeStoredFile = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $r.Out | Should -Match "WOULD INSERT option 100000005 'Rules release bundle'"
        $r.Out | Should -Match "WOULD INSERT option 100000006 'Rules simulation report'"
        $r.Out | Should -Match 'WOULD CREATE sprk_ruleset \(Lookup -> sprk_ruleset\)'
        $r.Out | Should -Match 'WOULD CREATE sprk_rulesimulation \(Lookup -> sprk_rulesimulation\)'
        $r.Out | Should -Match 'WOULD SECURE sprk_storedfile.sprk_ruleset'
        $r.Out | Should -Match 'WOULD SECURE sprk_storedfile.sprk_rulesimulation'
        $global:Fake.Writes.Count | Should -Be 0
        @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }).Count | Should -Be 0
    }
}

Describe '-Apply: creates once, then is idempotent' {
    BeforeEach {
        # A metadata read that finds nothing is re-read after 3 s; the fake's 404 is permanent, so never wait.
        Mock Start-Sleep {} -ModuleName EbillingSchema
        Mock Start-Sleep {}
    }
    It 'first run creates the table with every column, the right ownership, option lists and delete behaviour, then publishes sprk_rulesimulation only' {
        New-Fake
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $global:Fake.Tables['sprk_rulesimulation'].Ownership | Should -Be 'UserOwned'
        $global:Fake.Tables['sprk_rulesimulation'].Primary | Should -Be 'sprk_name'
        $global:Fake.Attrs['sprk_rulesimulation.sprk_name'].Max | Should -Be 200 -Because 'the primary name is shortened from the 850 Dataverse gives it'
        $global:Fake.Attrs['sprk_rulesimulation.sprk_name'].Required | Should -Be 'ApplicationRequired'
        foreach ($c in $script:ExpectedColumns.Keys) { $global:Fake.Attrs["sprk_rulesimulation.$c"].Type | Should -Be $script:ExpectedColumns[$c] -Because $c }
        $global:Fake.Attrs['sprk_rulesimulation.sprk_domain'].Global | Should -Be 'sprk_policydomain' -Because 'the domain column binds to the shared global choice'
        ($global:Fake.Attrs['sprk_rulesimulation.sprk_kind'].Options | ForEach-Object { "$($_.Value)=$($_.Label)" }) |
            Should -Be @('100000000=Release apply', '100000001=Calendar change', '100000002=Settings change', '100000003=Rule version', '100000004=Recalculation')
        ($global:Fake.Attrs['sprk_rulesimulation.sprk_status'].Options | ForEach-Object { $_.Label }) | Should -Be @('Queued', 'Running', 'Completed', 'Failed', 'Cancelled')
        $targets = [ordered]@{ sprk_processingjob = 'sprk_processingjob'; sprk_releasefrom = 'sprk_ruleset'; sprk_releaseto = 'sprk_ruleset'
            sprk_settingsversion = 'sprk_policyversion'; sprk_reportfile = 'sprk_storedfile'; sprk_createdbyperson = 'systemuser' }
        foreach ($c in $targets.Keys) {
            $global:Fake.Attrs["sprk_rulesimulation.$c"].Target | Should -Be $targets[$c] -Because $c
            $rel = @($global:Fake.Rels.Values | Where-Object { $_.Referencing -eq 'sprk_rulesimulation' -and $_.Column -eq $c })
            $rel.Count | Should -Be 1
            $rel[0].Delete | Should -Be 'RemoveLink' -Because "$c must not cascade"
        }
        @($global:Fake.Writes | Where-Object { $_ -like 'relationship *' -and $_ -notlike '*menu=DoNotDisplay' }).Count | Should -Be 0 -Because 'no lookup adds an entry to the target Related menu'
        $global:Fake.Publishes.Count | Should -Be 1
        $global:Fake.Publishes[0] | Should -Be '<importexportxml><entities><entity>sprk_rulesimulation</entity></entities></importexportxml>'
    }

    It 'writes nothing to sprk_storedfile, the purpose choice or its field security without -IncludeStoredFile (must not fire)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        @($global:Fake.Writes | Where-Object { $_ -match '^(attribute|put) sprk_storedfile|^relationship \S+ sprk_storedfile\.|^option |^fieldpermission \S+ sprk_storedfile\.' }).Count | Should -Be 0
        $global:Fake.GlobalSets['sprk_storedfilepurpose'].Options.Count | Should -Be 5
    }

    It 'never writes a row, never deletes and never relabels (negative)' {
        $script:Text | Should -Not -Match "-Method\s+'?(DELETE|PATCH)"
        $script:Text | Should -Not -Match 'UpdateOptionValue|DeleteOptionValue'
        New-Fake
        $null = Invoke-Script @{ Apply = $true; IncludeStoredFile = $true }
        @($global:Fake.Calls | Where-Object { $_ -match '^(DELETE|PATCH) ' }).Count | Should -Be 0
        @($global:Fake.Calls | Where-Object { $_ -match '^POST sprk_rulesimulations|^POST sprk_storedfiles' }).Count | Should -Be 0 -Because 'no row is created'
    }

    It 'a second run creates nothing and changes nothing (idempotent)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Writes.Clear()
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $global:Fake.Writes.Count | Should -Be 0 -Because 'every item exists'
        $r.Out | Should -Match 'created : 0'
        $global:Fake.Publishes.Count | Should -Be 2 -Because 'a re-run publishes again so a first run whose publish did not finish is healed'
    }

    It 'with -IncludeStoredFile adds exactly the two purposes and two secured parent lookups, then a second run changes nothing' {
        New-Fake
        $r = Invoke-Script @{ Apply = $true; IncludeStoredFile = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        ($global:Fake.GlobalSets['sprk_storedfilepurpose'].Options | Sort-Object { $_.Value } | ForEach-Object { "$($_.Value)=$($_.Label)" }) |
            Should -Be @('100000000=Procedure source', '100000001=Invoice PDF', '100000002=Invoice supporting file', '100000003=Export file', '100000004=Import report',
                '100000005=Rules release bundle', '100000006=Rules simulation report')
        @($global:Fake.Writes | Where-Object { $_ -like 'option *' }) | Should -Be @('option sprk_storedfilepurpose=100000005', 'option sprk_storedfilepurpose=100000006')
        $global:Fake.Attrs['sprk_storedfile.sprk_ruleset'].Target | Should -Be 'sprk_ruleset'
        $global:Fake.Attrs['sprk_storedfile.sprk_rulesimulation'].Target | Should -Be 'sprk_rulesimulation'
        foreach ($c in 'sprk_ruleset', 'sprk_rulesimulation') {
            $global:Fake.Attrs["sprk_storedfile.$c"].Secured | Should -BeTrue -Because "$c is field-secured like every other stored-file parent"
            $global:Fake.Perms["w-1|sprk_storedfile.$c"].create | Should -Be 4
            $global:Fake.Perms["w-1|sprk_storedfile.$c"].update | Should -Be 4
            $global:Fake.Perms["r-1|sprk_storedfile.$c"].read | Should -Be 4
            $global:Fake.Perms["r-1|sprk_storedfile.$c"].create | Should -Be 0 -Because 'the reader profile never writes'
            $global:Fake.Perms["r-1|sprk_storedfile.$c"].update | Should -Be 0
        }
        $global:Fake.Publishes[0] | Should -Match '<entity>sprk_storedfile</entity>'
        $global:Fake.Publishes[0] | Should -Match '<optionset>sprk_storedfilepurpose</optionset>'
        $global:Fake.Writes.Clear()
        $r2 = Invoke-Script @{ Apply = $true; IncludeStoredFile = $true }
        $r2.Exit | Should -Be 0 -Because $r2.Out
        $global:Fake.Writes.Count | Should -Be 0 -Because 'every item exists'
        $r2.Out | Should -Match 'created : 0'
    }

    It 'leaves a purpose that is already there alone (must not fire)' {
        New-Fake
        $global:Fake.GlobalSets['sprk_storedfilepurpose'].Options += @{ Value = 100000005; Label = 'Rules release bundle' }
        $r = Invoke-Script @{ Apply = $true; IncludeStoredFile = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        @($global:Fake.Writes | Where-Object { $_ -like 'option *' }) | Should -Be @('option sprk_storedfilepurpose=100000006')
    }
}

Describe 'conflicts stop with exit 2 and write nothing further (must fire)' {
    BeforeEach {
        # A metadata read that finds nothing is re-read after 3 s; the fake's 404 is permanent, so never wait.
        Mock Start-Sleep {} -ModuleName EbillingSchema
        Mock Start-Sleep {}
    }
    It 'an existing table with another ownership' {
        New-Fake
        $global:Fake.Tables['sprk_rulesimulation'] = @{ Ownership = 'OrganizationOwned'; Primary = 'sprk_name'; EntitySet = 'sprk_rulesimulations' }
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'ESCALATION'
        $global:Fake.Writes.Count | Should -Be 0
    }
    It 'an existing table with another primary name' {
        New-Fake
        $global:Fake.Tables['sprk_rulesimulation'] = @{ Ownership = 'UserOwned'; Primary = 'sprk_title'; EntitySet = 'sprk_rulesimulations' }
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $global:Fake.Writes.Count | Should -Be 0
    }
    It 'a same-name column of another type' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Attrs['sprk_rulesimulation.sprk_heldcount'].Type = 'String'
        $global:Fake.Writes.Clear()
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'sprk_heldcount exists as String, expected Integer'
        $global:Fake.Writes.Count | Should -Be 0
    }
    It 'a kind choice with other options' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Attrs['sprk_rulesimulation.sprk_kind'].Options = @(@{ Value = 100000000; Label = 'Release apply' })
        $global:Fake.Writes.Clear()
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'sprk_kind has options'
        $global:Fake.Writes.Count | Should -Be 0
    }
    It 'a lookup whose delete behaviour is not RemoveLink' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Rels['sprk_rulesimulation_releaseto'].Delete = 'Cascade'
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'expected RemoveLink'
    }
    It 'a lookup to another table' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Attrs['sprk_rulesimulation.sprk_releaseto'].Target = 'account'
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match "expected 'sprk_ruleset'"
    }
    It 'an entity set name other than the one the BFF pins' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Tables['sprk_rulesimulation'].EntitySet = 'sprk_rulesimulationes'
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match "entity set is 'sprk_rulesimulationes'"
    }
    It 'the domain choice missing in the environment' {
        New-Fake
        $global:Fake.GlobalSets.Remove('sprk_policydomain')
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'sprk_policydomain does not exist'
        $global:Fake.Writes.Count | Should -Be 0
    }
    It 'a purpose value already taken by another label, and nothing is written' {
        New-Fake
        $global:Fake.GlobalSets['sprk_storedfilepurpose'].Options += @{ Value = 100000005; Label = 'Something else' }
        $r = Invoke-Script @{ Apply = $true; IncludeStoredFile = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match "value 100000005 is already taken by 'Something else'"
        $global:Fake.Writes.Count | Should -Be 0 -Because 'the table is not created either: pre-flight runs first'
    }
    It 'a new purpose label already at another value' {
        New-Fake
        $global:Fake.GlobalSets['sprk_storedfilepurpose'].Options += @{ Value = 100000009; Label = 'Rules simulation report' }
        $r = Invoke-Script @{ Apply = $true; IncludeStoredFile = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match "label 'Rules simulation report' at value 100000009"
    }
    It 'data-onboarding Import report (100000004) missing: the values must keep the order ebilling lists them in' {
        New-Fake
        $global:Fake.GlobalSets['sprk_storedfilepurpose'].Options = @($global:Fake.GlobalSets['sprk_storedfilepurpose'].Options | Where-Object { $_.Value -ne 100000004 })
        $r = Invoke-Script @{ Apply = $true; IncludeStoredFile = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match '100000004 .Import report. is missing'
        $global:Fake.Writes.Count | Should -Be 0
    }
    It 'a purpose value this task does not know' {
        New-Fake
        $global:Fake.GlobalSets['sprk_storedfilepurpose'].Options += @{ Value = 100000007; Label = 'Brand new' }
        $r = Invoke-Script @{ Apply = $true; IncludeStoredFile = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'values this task does not know'
    }
    It 'a human in the writer profile (the membership is the lock)' {
        New-Fake
        $global:Fake.Profiles['w-1'].members += @{ systemuserid = 'u2'; fullname = 'A Person'; applicationid = $null }
        $r = Invoke-Script @{ Apply = $true; IncludeStoredFile = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match "HUMAN member 'u2'"
        $r.Out | Should -Not -MatchExactly 'A Person' -Because 'a member is named by its id only'
        $global:Fake.Writes.Count | Should -Be 0
    }
    It 'a team in the writer profile' {
        New-Fake
        $global:Fake.Profiles['w-1'].teams += @{ teamid = 't2'; name = 'A Team' }
        $r = Invoke-Script @{ Apply = $true; IncludeStoredFile = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match "has TEAM 't2' as a member"
        $r.Out | Should -Not -MatchExactly 'A Team' -Because 'a member is named by its id only'
        $global:Fake.Writes.Count | Should -Be 0
    }
    It 'a missing reader profile' {
        New-Fake
        $global:Fake.Profiles.Remove('r-1')
        $r = Invoke-Script @{ Apply = $true; IncludeStoredFile = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match '0 profiles are named'
    }
}

Describe '-Verify' {
    BeforeEach {
        # A metadata read that finds nothing is re-read after 3 s; the fake's 404 is permanent, so never wait.
        Mock Start-Sleep {} -ModuleName EbillingSchema
        Mock Start-Sleep {}
    }
    It 'names every gap on an empty environment and passes after -Apply' {
        New-Fake
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'table sprk_rulesimulation does not exist'
        $null = Invoke-Script @{ Apply = $true }
        $r2 = Invoke-Script @{ Verify = $true }
        $r2.Exit | Should -Be 0 -Because $r2.Out
        $r2.Out | Should -Match 'PASS'
        @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }).Count | Should -BeGreaterThan 0
    }
    It 'writes nothing' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true; IncludeStoredFile = $true }
        $global:Fake.Writes.Clear(); $global:Fake.Calls.Clear(); $global:Fake.Publishes.Clear()
        $r = Invoke-Script @{ Verify = $true; IncludeStoredFile = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }).Count | Should -Be 0
        $global:Fake.Publishes.Count | Should -Be 0
    }
    It 'with -IncludeStoredFile reports the purposes, an unsecured lookup and a missing grant (must fire)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $r = Invoke-Script @{ Verify = $true; IncludeStoredFile = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'sprk_storedfilepurpose lacks 100000005=Rules release bundle'
        $r.Out | Should -Match 'sprk_storedfile.sprk_ruleset does not exist'
        $null = Invoke-Script @{ Apply = $true; IncludeStoredFile = $true }
        (Invoke-Script @{ Verify = $true; IncludeStoredFile = $true }).Exit | Should -Be 0
        $global:Fake.Attrs['sprk_storedfile.sprk_rulesimulation'].Secured = $false
        $r2 = Invoke-Script @{ Verify = $true; IncludeStoredFile = $true }
        $r2.Exit | Should -Be 1
        $r2.Out | Should -Match 'sprk_storedfile.sprk_rulesimulation is not IsSecured'
        $global:Fake.Attrs['sprk_storedfile.sprk_rulesimulation'].Secured = $true
        $global:Fake.Perms.Remove('r-1|sprk_storedfile.sprk_ruleset')
        $r3 = Invoke-Script @{ Verify = $true; IncludeStoredFile = $true }
        $r3.Exit | Should -Be 1
        $r3.Out | Should -Match 'Readers has no permission row on sprk_storedfile.sprk_ruleset'
    }
    It 'reports a choice whose values are right but whose labels are swapped, and a wrong ownership (must fire)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Attrs['sprk_rulesimulation.sprk_status'].Options = @(
            @{ Value = 100000000; Label = 'Running' }, @{ Value = 100000001; Label = 'Queued' }, @{ Value = 100000002; Label = 'Completed' },
            @{ Value = 100000003; Label = 'Failed' }, @{ Value = 100000004; Label = 'Cancelled' })
        $global:Fake.Tables['sprk_rulesimulation'].Ownership = 'OrganizationOwned'
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'sprk_status has options'
        $r.Out | Should -Match 'is OrganizationOwned, expected UserOwned'
    }
}

Describe 'sprk_createdbyperson is field-secured, with and without -IncludeStoredFile' {
    BeforeAll {
        $script:Person = 'sprk_rulesimulation.sprk_createdbyperson'

        # Puts the table and its columns in the fake, then the person column in the given state.
        function Set-PersonColumn([bool]$Secured, [string[]]$Rows) {
            $null = Invoke-Script @{ Apply = $true }
            $global:Fake.Attrs[$script:Person].Secured = $Secured
            foreach ($id in 'w-1', 'r-1') { if ($Rows -notcontains $id) { $global:Fake.Perms.Remove("$id|$($script:Person)") } }
            $global:Fake.Writes.Clear(); $global:Fake.Calls.Clear(); $global:Fake.Publishes.Clear()
        }

        function Assert-PersonLocked {
            $global:Fake.Attrs[$script:Person].Secured | Should -BeTrue
            $w = $global:Fake.Perms["w-1|$($script:Person)"]; $r = $global:Fake.Perms["r-1|$($script:Person)"]
            "$($w.read)$($w.create)$($w.update)" | Should -Be '444' -Because 'the writer profile reads, creates and updates'
            "$($r.read)$($r.create)$($r.update)" | Should -Be '400' -Because 'the reader profile reads only'
        }
    }
    BeforeEach {
        Mock Start-Sleep {} -ModuleName EbillingSchema
        Mock Start-Sleep {}
        New-Fake
    }

    It '-PlanOnly names it as the one secured column of the table, and makes no request' {
        $r = Invoke-Script @{ PlanOnly = $true }
        $r.Exit | Should -Be 0
        $secured = @($r.Out -split "`r?`n" | Where-Object { $_ -match 'field-secured' })
        $secured.Count | Should -Be 1
        $secured[0] | Should -Match 'sprk_createdbyperson .*writer read/create/update, reader read'
        $global:Fake.Calls.Count | Should -Be 0
    }
    It '-WhatIf lists the lock on a new table and writes nothing' {
        $r = Invoke-Script @{ WhatIf = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $r.Out | Should -Match 'WOULD SECURE sprk_rulesimulation.sprk_createdbyperson after it is created'
        $r.Out | Should -Match 'Field Writers \(read=4 create=4 update=4\); .*Field Readers \(read=4 create=0 update=0\)'
        @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }).Count | Should -Be 0
    }
    It '-WhatIf lists only what an existing column lacks, and writes nothing' {
        Set-PersonColumn $false @('w-1')
        $r = Invoke-Script @{ WhatIf = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $r.Out | Should -Match 'WOULD SECURE sprk_rulesimulation.sprk_createdbyperson'
        $r.Out | Should -Match 'WOULD GRANT .*Field Readers on sprk_rulesimulation.sprk_createdbyperson'
        $r.Out | Should -Not -Match 'WOULD GRANT .*Field Writers'
        $global:Fake.Writes.Count | Should -Be 0
    }
    It '-Apply creates it, secures it, then grants both rows; no other column of the table is secured' {
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        Assert-PersonLocked
        @($global:Fake.Attrs.Keys | Where-Object { $global:Fake.Attrs[$_].Secured }) | Should -Be @($script:Person)
        @($global:Fake.Perms.Keys).Count | Should -Be 2
        @($global:Fake.Writes | Where-Object { $_ -match 'createdbyperson' }) | Should -Be @(
            'relationship sprk_systemuser_sprk_rulesimulation_createdbyperson sprk_rulesimulation.sprk_createdbyperson -> systemuser delete=RemoveLink menu=DoNotDisplay',
            'put sprk_rulesimulation.sprk_createdbyperson Lookup',
            'fieldpermission w-1 sprk_rulesimulation.sprk_createdbyperson read=4 create=4 update=4',
            'fieldpermission r-1 sprk_rulesimulation.sprk_createdbyperson read=4 create=0 update=0')
    }
    It '-Apply secures an existing unsecured column and writes nothing else' {
        Set-PersonColumn $false @()
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        Assert-PersonLocked
        @($global:Fake.Writes) | Should -Be @(
            'put sprk_rulesimulation.sprk_createdbyperson Lookup',
            'fieldpermission w-1 sprk_rulesimulation.sprk_createdbyperson read=4 create=4 update=4',
            'fieldpermission r-1 sprk_rulesimulation.sprk_createdbyperson read=4 create=0 update=0')
    }
    It '-Apply adds the row a secured column lacks and nothing else' {
        Set-PersonColumn $true @('w-1')
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        Assert-PersonLocked
        @($global:Fake.Writes) | Should -Be @('fieldpermission r-1 sprk_rulesimulation.sprk_createdbyperson read=4 create=0 update=0')
    }
    It 'retries a grant while the field-permission service does not see the column as secured yet' {
        $global:Fake.Refusals = 2
        $global:Fake.OnWrite = { param($Method, $Path) if ($Path -eq 'fieldpermissions' -and $global:Fake.Refusals-- -gt 0) { throw 'HTTP 400: 0x8004f508 the attribute is NOT secured' } }
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $r.Out | Should -Match 'retrying \(2/12\)'
        Assert-PersonLocked
    }
    It 'a failed <Which> grant sets the column this run secured back, says so, exits 1; a re-run heals it' -ForEach @(@{ Which = 'writer'; Id = 'w-1' }, @{ Which = 'reader'; Id = 'r-1' }) {
        $global:Fake.FailId = $Id
        $global:Fake.OnWrite = { param($Method, $Path, $Body) if ($Path -eq 'fieldpermissions' -and $Body.'fieldsecurityprofileid@odata.bind' -like "*$($global:Fake.FailId)*") { throw 'HTTP 403: refused' } }
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'REVERTED sprk_rulesimulation.sprk_createdbyperson is NOT field-secured again'
        $global:Fake.Attrs[$script:Person].Secured | Should -BeFalse -Because 'a secured column never stays without its rows'
        (Invoke-Script @{ Verify = $true }).Exit | Should -Be 1
        $global:Fake.OnWrite = $null
        (Invoke-Script @{ Apply = $true }).Exit | Should -Be 0
        Assert-PersonLocked
        (Invoke-Script @{ Verify = $true }).Exit | Should -Be 0
    }
    It 'names the column and exits 1 when setting it back fails too; a re-run heals it' {
        $global:Fake.OnWrite = { param($Method, $Path, $Body)
            if ($Path -eq 'fieldpermissions') { throw 'HTTP 403: refused' }
            if ($Method -eq 'PUT' -and $Path -like '*sprk_createdbyperson*' -and -not $Body.IsSecured) { throw 'HTTP 500: refused' } }
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'RECOVERY REQUIRED NOW - sprk_rulesimulation.sprk_createdbyperson may be secured WITHOUT its grants'
        $global:Fake.Attrs[$script:Person].Secured | Should -BeTrue
        $global:Fake.OnWrite = $null
        (Invoke-Script @{ Apply = $true }).Exit | Should -Be 0
        Assert-PersonLocked
    }
    It 'a secure request that fails after it took effect is set back too' {
        $global:Fake.OnWrite = { param($Method, $Path, $Body)
            if ($Method -eq 'PUT' -and $Path -like '*sprk_createdbyperson*' -and $Body.IsSecured) {
                $global:Fake.Attrs['sprk_rulesimulation.sprk_createdbyperson'].Secured = $true
                throw 'the request timed out'
            } }
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'REVERTED sprk_rulesimulation.sprk_createdbyperson'
        $global:Fake.Attrs[$script:Person].Secured | Should -BeFalse
    }
    It 'a column that was already secured without its rows stays named and exits 1 while the grant fails; a re-run heals it' {
        Set-PersonColumn $true @()
        $global:Fake.OnWrite = { param($Method, $Path) if ($Path -eq 'fieldpermissions') { throw 'HTTP 403: refused' } }
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'sprk_rulesimulation.sprk_createdbyperson is field-secured WITHOUT all its profile rows'
        $global:Fake.OnWrite = $null
        (Invoke-Script @{ Apply = $true }).Exit | Should -Be 0
        Assert-PersonLocked
    }
    It 'refuses with exit 2 before anything is written when <Case> (<Mode>)' -ForEach @(
        foreach ($mode in 'Apply', 'WhatIf') {
            @{ Mode = $mode; Case = 'the reader profile is missing'; Say = '0 profiles are named'; Break = { $global:Fake.Profiles.Remove('r-1') } }
            @{ Mode = $mode; Case = 'the writer profile is missing'; Say = '0 profiles are named'; Break = { $global:Fake.Profiles.Remove('w-1') } }
            @{ Mode = $mode; Case = 'the writer profile holds a human'; Say = "HUMAN member 'u2'"; Break = { $global:Fake.Profiles['w-1'].members += @{ systemuserid = 'u2'; applicationid = $null } } }
            @{ Mode = $mode; Case = 'the writer profile holds a team'; Say = "has TEAM 't2'"; Break = { $global:Fake.Profiles['w-1'].teams += @{ teamid = 't2' } } }
            @{ Mode = $mode; Case = 'the writer profile holds no application user'; Say = 'holds no BFF application user'; Break = { $global:Fake.Profiles['w-1'].members = @() } }
        }
    ) {
        & $Break
        $r = Invoke-Script @{ $Mode = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match $Say
        @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }).Count | Should -Be 0 -Because 'the table is not created either'
    }
    It 'refuses with exit 2 before anything is written when an existing row has other rights, or the column cannot be secured' {
        Set-PersonColumn $true @('w-1', 'r-1')
        $global:Fake.Perms["r-1|$($script:Person)"].update = 4
        $global:Fake.Attrs.Remove('sprk_rulesimulation.sprk_heldcount')
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'Field Readers on sprk_rulesimulation.sprk_createdbyperson is read=4 create=0 update=4'
        $global:Fake.Writes.Count | Should -Be 0 -Because 'the missing column is not created either: pre-flight runs first'
        $global:Fake.Perms["r-1|$($script:Person)"].update = 0
        $global:Fake.Attrs[$script:Person].Unsecurable = $true
        $r2 = Invoke-Script @{ Apply = $true }
        $r2.Exit | Should -Be 2
        $r2.Out | Should -Match 'sprk_createdbyperson cannot be secured'
        $global:Fake.Writes.Count | Should -Be 0
    }
    It '-Verify reports an unsecured column, a missing row and a row with other rights, and passes when they are right' {
        Set-PersonColumn $true @('w-1', 'r-1')
        $ok = Invoke-Script @{ Verify = $true }
        $ok.Exit | Should -Be 0 -Because $ok.Out
        $global:Fake.Attrs[$script:Person].Secured = $false
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'sprk_rulesimulation.sprk_createdbyperson is not IsSecured'
        $global:Fake.Attrs[$script:Person].Secured = $true
        $global:Fake.Perms.Remove("w-1|$($script:Person)")
        $global:Fake.Perms["r-1|$($script:Person)"].create = 4
        $r2 = Invoke-Script @{ Verify = $true }
        $r2.Exit | Should -Be 1
        $r2.Out | Should -Match 'Field Writers has no permission row on sprk_rulesimulation.sprk_createdbyperson'
        $r2.Out | Should -Match 'Field Readers on sprk_rulesimulation.sprk_createdbyperson is read=4 create=4 update=0'
        @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }).Count | Should -Be 0
    }
    It '-Verify fails when the profile pair is not as required' {
        Set-PersonColumn $true @('w-1', 'r-1')
        $global:Fake.Profiles['w-1'].teams += @{ teamid = 't2' }
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match "has TEAM 't2'"
    }
}

Describe 'the script stays inside its scope' {
    BeforeEach {
        # A metadata read that finds nothing is re-read after 3 s; the fake's 404 is permanent, so never wait.
        Mock Start-Sleep {} -ModuleName EbillingSchema
        Mock Start-Sleep {}
    }
    It 'creates no plugin, flow, form, view or ribbon, and uses the entity-scoped publish only (text check)' {
        # The tenant-wide publish is banned repo-wide by the scoped-publish lint; naming it here would trip that lint.
        $script:Text | Should -Not -Match '(?i)SystemForm|savedquery|RibbonDiff|sdkmessageprocessingstep|workflows'
        $script:Text | Should -Match 'PublishXml'
    }
    It 'does not edit the files owned by task 302 (git guard: the script names none of them as a write target)' {
        $script:Text | Should -Not -Match 'Deploy-RulesPolicyStoreSchema|Deploy-EbillingProcedureSchema|PolicyRuleDomains'
    }
}
