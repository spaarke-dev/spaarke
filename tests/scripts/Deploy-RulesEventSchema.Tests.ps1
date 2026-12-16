# Pester 5.7.1. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Deploy-RulesEventSchema.Tests.ps1
# Rules Engine R1 task 300: scripts/rules/Deploy-RulesEventSchema.ps1 adds the engine columns, the sprk_intentkey alternate key and the
# sprk_source option Engine = 5 to sprk_event. The script is written only (the live apply is task 700), so it is proved here with no
# environment and no network: the shared module's single request function (Invoke-Dv) is replaced inside the module by an in-memory
# Dataverse, and the real script runs against it end to end. A second -Apply run must create nothing and publish only sprk_event.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:ScriptPath = Join-Path $script:RepoRoot 'scripts' 'rules' 'Deploy-RulesEventSchema.ps1'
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
        function script:Invoke-Dv {
            param([string]$Path, [string]$Method = 'GET', $Body = $null, [hashtable]$ExtraHeaders = @{}, [switch]$NoRetry)
            $f = $global:Fake
            $f.Calls.Add("$Method $Path")
            if ($Method -eq 'GET') {
                # EntityDefinitions(LogicalName='sprk_event')?$select=...
                if ($Path -match "^EntityDefinitions\(LogicalName='(?<t>[a-z_]+)'\)\?") {
                    if ($f.Tables -contains $Matches.t) { return [pscustomobject]@{ LogicalName = $Matches.t } }
                    New-NotFound $Path
                }
                if ($Path -match "^EntityDefinitions\(LogicalName='(?<t>[a-z_]+)'\)/Keys") { return [pscustomobject]@{ value = @($f.Keys) } }
                if ($Path -match "^EntityDefinitions\(LogicalName='(?<t>[a-z_]+)'\)/Attributes\(LogicalName='(?<c>[a-z_]+)'\)(?<rest>.*)$") {
                    $attr = $f.Attrs["$($Matches.t).$($Matches.c)"]
                    if (-not $attr) { New-NotFound $Path }
                    if ($Matches.rest -like '/Microsoft.Dynamics.CRM.PicklistAttributeMetadata*') {
                        # A test can make the options read of one column find nothing (the 404 a metadata read gives after its retries).
                        if (@($f.FailOptionsRead) -contains "$($Matches.t).$($Matches.c)") { New-NotFound $Path }
                        return [pscustomobject]@{ OptionSet = [pscustomobject]@{ IsGlobal = $false; Name = 'x'; Options = @($attr.Options | ForEach-Object {
                                        [pscustomobject]@{ Value = $_.Value; Label = [pscustomobject]@{ UserLocalizedLabel = [pscustomobject]@{ Label = $_.Label } } } }) } }
                    }
                    if ($Matches.rest -like '/Microsoft.Dynamics.CRM.LookupAttributeMetadata*') { return [pscustomobject]@{ Targets = @($attr.Target) } }
                    return [pscustomobject]@{ LogicalName = $Matches.c; AttributeType = $attr.Type; MaxLength = $attr.Max }
                }
                throw "fake: unexpected GET $Path"
            }
            if ($Path -like 'EntityDefinitions(LogicalName=*)/Attributes') {
                $t = ($Path -split "'")[1]
                $c = $Body.SchemaName.ToLowerInvariant()
                $type = ($Body.'@odata.type' -replace '^Microsoft\.Dynamics\.CRM\.', '' -replace 'AttributeMetadata$', '')
                $opts = @(); if ($Body.OptionSet) { $opts = @($Body.OptionSet.Options | ForEach-Object { @{ Value = $_.Value; Label = $_.Label.LocalizedLabels[0].Label } }) }
                $f.Attrs["$t.$c"] = @{ Type = $type; Max = $Body.MaxLength; Options = $opts }
                $f.Writes.Add("attribute $t.$c $type"); return $null
            }
            if ($Path -eq 'RelationshipDefinitions') {
                $c = $Body.Lookup.SchemaName.ToLowerInvariant()
                $f.Attrs["$($Body.ReferencingEntity).$c"] = @{ Type = 'Lookup'; Target = $Body.ReferencedEntity; Options = @() }
                $f.Writes.Add("relationship $($Body.SchemaName) $($Body.ReferencingEntity).$c -> $($Body.ReferencedEntity)"); return $null
            }
            if ($Path -like 'EntityDefinitions(LogicalName=*)/Keys') {
                $f.Keys.Add([pscustomobject]@{ SchemaName = $Body.SchemaName; KeyAttributes = @($Body.KeyAttributes); EntityKeyIndexStatus = 'Active'; MetadataId = 'k' })
                $f.Writes.Add("key $($Body.SchemaName) on $($Body.KeyAttributes -join ',')"); return $null
            }
            if ($Path -eq 'InsertOptionValue') {
                $f.Attrs["$($Body.EntityLogicalName).$($Body.AttributeLogicalName)"].Options += @{ Value = $Body.Value; Label = $Body.Label.LocalizedLabels[0].Label }
                $f.Writes.Add("option $($Body.AttributeLogicalName)=$($Body.Value)"); return $null
            }
            if ($Path -eq 'PublishXml') { $f.Publishes.Add($Body.ParameterXml); return $null }
            throw "fake: unexpected $Method $Path"
        }
        function script:Get-DataverseToken { throw 'fake: a token must never be requested in these tests' }
    }

    function New-Fake([hashtable]$SourceOptions = $null) {
        if (-not $SourceOptions) { $SourceOptions = [ordered]@{ 0 = 'User'; 1 = 'System'; 2 = 'Workflow'; 3 = 'External' } }
        $global:Fake = @{
            Tables = @('sprk_event', 'sprk_document', 'sprk_ipright'); Keys = [System.Collections.Generic.List[object]]::new()
            Calls = [System.Collections.Generic.List[string]]::new(); Writes = [System.Collections.Generic.List[string]]::new()
            Publishes = [System.Collections.Generic.List[string]]::new()
            Attrs = @{ 'sprk_event.sprk_source' = @{ Type = 'Picklist'; Options = @($SourceOptions.Keys | ForEach-Object { @{ Value = [int]$_; Label = $SourceOptions[$_] } }) } }
        }
    }

    # Runs the real script in this process (against the in-memory Dataverse); returns its output text and exit code.
    function Invoke-Script([hashtable]$Arguments) {
        $out = & $script:ScriptPath @Arguments *>&1 | Out-String
        return [pscustomobject]@{ Out = $out; Exit = $LASTEXITCODE }
    }

    $script:ExpectedColumns = [ordered]@{
        sprk_rulekey = 'String'; sprk_ruleversion = 'String'; sprk_releaseid = 'String'; sprk_contenthash = 'String'
        sprk_sourceaction = 'Lookup'; sprk_runid = 'String'; sprk_fieldprovenance = 'Memo'
        sprk_engineversion = 'String'; sprk_calendarversion = 'String'; sprk_familystatus = 'Picklist'
        sprk_sourcedocument = 'Lookup'; sprk_confirmationstate = 'Picklist'
        sprk_blockid = 'String'; sprk_memberkey = 'String'; sprk_closuregroup = 'String'
        sprk_completionoutcome = 'Picklist'; sprk_intentkey = 'String'
        sprk_intakechannel = 'Picklist'; sprk_confidenceband = 'Picklist'; sprk_candidateid = 'String'
        sprk_candidatepayload = 'Memo' # task 500b-1
        sprk_officetimezone = 'String' # task 411-pre
        sprk_engineright = 'Lookup' # task 411c S1 (R3)
    }
}

AfterAll {
    Remove-Variable -Name Fake -Scope Global -ErrorAction SilentlyContinue
    Remove-Module EbillingSchema -Force -ErrorAction SilentlyContinue
}

Describe '-PlanOnly: the full plan with no connection' {
    It 'lists every column with its type, the alternate key and the Engine option, and never touches the environment' {
        New-Fake
        $r = Invoke-Script @{ PlanOnly = $true }
        $r.Exit | Should -Be 0
        foreach ($c in $script:ExpectedColumns.Keys) { $r.Out | Should -Match ([regex]::Escape($c)) }
        $r.Out | Should -Match 'alternate key sprk_event_intentkey on \(sprk_intentkey\)'
        $r.Out | Should -Match 'add 5 = Engine'
        $global:Fake.Calls.Count | Should -Be 0 -Because '-PlanOnly makes no request'
    }
}

Describe 'modes' {
    It 'refuses to run without a mode (must fire)' {
        New-Fake
        { & $script:ScriptPath } | Should -Throw '*Choose a mode*'
    }
    It 'refuses two modes together (must fire)' {
        New-Fake
        { & $script:ScriptPath -Apply -Verify } | Should -Throw '*separate modes*'
        { & $script:ScriptPath -PlanOnly -Apply } | Should -Throw '*separate modes*'
    }
}

Describe '-WhatIf: read only, lists what it would create' {
    It 'lists every column, the key and the option as WOULD, and writes nothing' {
        New-Fake
        $r = Invoke-Script @{ WhatIf = $true }
        $r.Exit | Should -Be 0
        foreach ($c in $script:ExpectedColumns.Keys) { $r.Out | Should -Match "WOULD CREATE $c \($($script:ExpectedColumns[$c])" }
        $r.Out | Should -Match 'WOULD CREATE alternate key sprk_event_intentkey on \(sprk_intentkey\)'
        $r.Out | Should -Match 'WOULD INSERT sprk_source option 5 Engine'
        $global:Fake.Writes.Count | Should -Be 0
        $global:Fake.Publishes.Count | Should -Be 0
        @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }).Count | Should -Be 0
    }
}

Describe '-Apply: creates once, then is idempotent' {
    It 'first run creates every column, the key and Engine = 5, then publishes sprk_event only' {
        New-Fake
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0
        foreach ($c in $script:ExpectedColumns.Keys) { $global:Fake.Attrs["sprk_event.$c"].Type | Should -Be $script:ExpectedColumns[$c] -Because $c }
        $global:Fake.Keys.Count | Should -Be 1
        $global:Fake.Keys[0].SchemaName | Should -Be 'sprk_event_intentkey'
        $global:Fake.Keys[0].KeyAttributes | Should -Be @('sprk_intentkey')
        $global:Fake.Attrs['sprk_event.sprk_sourceaction'].Target | Should -Be 'sprk_event'
        $global:Fake.Attrs['sprk_event.sprk_sourcedocument'].Target | Should -Be 'sprk_document' -Because 'intake records reference documents through sprk_document, as sprk_ruleset.sprk_sourcedocument does'
        ($global:Fake.Attrs['sprk_event.sprk_familystatus'].Options | ForEach-Object { $_.Label }) | Should -Be @('Active', 'Dormant', 'Superseded')
        ($global:Fake.Attrs['sprk_event.sprk_confirmationstate'].Options | ForEach-Object { $_.Label }) | Should -Be @('Pending', 'Confirmed', 'Corrected', 'Auto-created', 'Dismissed')
        $global:Fake.Attrs['sprk_event.sprk_engineversion'].Max | Should -Be 50
        $global:Fake.Attrs['sprk_event.sprk_calendarversion'].Max | Should -Be 50
        $global:Fake.Attrs['sprk_event.sprk_candidatepayload'].Max | Should -Be 100000 -Because 'CandidatePayload.MaxLength is the column width (task 500b-1)'
        $global:Fake.Attrs['sprk_event.sprk_officetimezone'].Max | Should -Be 64 -Because 'EngineEventColumns.OfficeTimeZoneMaxLength is the column width (task 411-pre)'
        $global:Fake.Attrs['sprk_event.sprk_engineright'].Target | Should -Be 'sprk_ipright' -Because 'the engine links a row to the RIGHT its run evaluated (task 411c, R3)'
        $global:Fake.Publishes.Count | Should -Be 1
        $global:Fake.Publishes[0] | Should -Be '<importexportxml><entities><entity>sprk_event</entity></entities></importexportxml>'
    }

    It 'adds only value 5 to sprk_source and never defines or reuses 4 (negative)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $opts = @($global:Fake.Attrs['sprk_event.sprk_source'].Options | ForEach-Object { [int]$_.Value } | Sort-Object)
        $opts | Should -Be @(0, 1, 2, 3, 5)
        @($global:Fake.Writes | Where-Object { $_ -like 'option *' }) | Should -Be @('option sprk_source=5')
    }

    It 'a second run creates nothing and changes nothing (idempotent)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Writes.Clear()
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0
        $global:Fake.Writes.Count | Should -Be 0 -Because 'every item exists'
        $r.Out | Should -Match 'created : 0'
        $r.Out | Should -Match 'skipped : 25' # 23 columns (task 500b-1 added sprk_candidatepayload, task 411-pre sprk_officetimezone, task 411c sprk_engineright), the key and the option
        $global:Fake.Publishes.Count | Should -Be 2 -Because 'a re-run publishes again so a first run whose publish did not finish is healed'
    }

    It 'leaves value 4 alone when onboarding has already defined it (must not fire)' {
        New-Fake ([ordered]@{ 0 = 'User'; 1 = 'System'; 2 = 'Workflow'; 3 = 'External'; 4 = 'Migration' })
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0
        $opts = @($global:Fake.Attrs['sprk_event.sprk_source'].Options | ForEach-Object { [int]$_.Value } | Sort-Object)
        $opts | Should -Be @(0, 1, 2, 3, 4, 5)
        ($global:Fake.Attrs['sprk_event.sprk_source'].Options | Where-Object { $_.Value -eq 4 }).Label | Should -Be 'Migration'
    }

    It 'the script never deletes, retypes or relabels (text check)' {
        $script:Text | Should -Not -Match "-Method\s+'?(PUT|PATCH|DELETE)"
        # The tenant-wide publish is banned repo-wide by the scoped-publish lint (Publish-SolutionComponents.Tests.ps1), which
        # also scans this script; naming it here would trip that lint.
        $script:Text | Should -Not -Match 'UpdateOptionValue|DeleteOptionValue'
    }
}

Describe 'conflicts stop with exit 2 and write nothing further (must fire)' {
    It 'Engine = 5 already labelled something else' {
        New-Fake ([ordered]@{ 0 = 'User'; 1 = 'System'; 2 = 'Workflow'; 3 = 'External'; 5 = 'Other' })
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'ESCALATION'
        @($global:Fake.Writes | Where-Object { $_ -like 'option *' }).Count | Should -Be 0
    }
    It 'the label Engine already sits on another value (for example 4)' {
        New-Fake ([ordered]@{ 0 = 'User'; 1 = 'System'; 2 = 'Workflow'; 3 = 'External'; 4 = 'Engine' })
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match "label 'Engine' as value 4"
    }
    It 'a same-name column of another type' {
        New-Fake
        $global:Fake.Attrs['sprk_event.sprk_blockid'] = @{ Type = 'Integer'; Options = @() }
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'sprk_blockid already exists with type'
    }
    It 'sprk_officetimezone already there as another type (task 411-pre)' {
        New-Fake
        $global:Fake.Attrs['sprk_event.sprk_officetimezone'] = @{ Type = 'Memo'; Max = 2000; Options = @() }
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'sprk_officetimezone already exists with type'
    }
    It 'an alternate key of the same name on other columns' {
        New-Fake
        $global:Fake.Keys.Add([pscustomobject]@{ SchemaName = 'sprk_event_intentkey'; KeyAttributes = @('sprk_rulekey'); EntityKeyIndexStatus = 'Active'; MetadataId = 'k' })
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
    }
}

Describe '-Verify' {
    It 'names every gap on an empty environment and passes after -Apply' {
        New-Fake
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'sprk_event.sprk_rulekey does not exist'
        $r.Out | Should -Match 'alternate key sprk_event_intentkey does not exist'
        $r.Out | Should -Match 'has no option 5'
        $null = Invoke-Script @{ Apply = $true }
        $r2 = Invoke-Script @{ Verify = $true }
        $r2.Exit | Should -Be 0
        $r2.Out | Should -Match 'PASS'
    }
}

Describe 'sprk_engineright (task 411c S1, R3): an environment applied before it' {
    It '-Verify names only the missing sprk_engineright, -Apply then creates only it, and -Verify passes (must fire, then must not fire)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Attrs.Remove('sprk_event.sprk_engineright')
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1 -Because 'DEV was applied before the column, so -Verify reports it missing until the owner''s go'
        $r.Out | Should -Match 'sprk_event.sprk_engineright does not exist'
        $r.Out | Should -Not -Match 'sprk_event.sprk_rulekey does not exist'
        $writes = $global:Fake.Writes.Count
        $a = Invoke-Script @{ Apply = $true }
        $a.Exit | Should -Be 0
        $global:Fake.Writes.Count - $writes | Should -Be 1 -Because 'only the new lookup is created'
        $global:Fake.Attrs['sprk_event.sprk_engineright'].Target | Should -Be 'sprk_ipright'
        (Invoke-Script @{ Verify = $true }).Exit | Should -Be 0
    }
    It '-Apply refuses to create sprk_engineright where sprk_ipright does not exist (must fire)' {
        New-Fake
        $global:Fake.Tables = @('sprk_event', 'sprk_document')
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match "Lookup target table 'sprk_ipright' for sprk_engineright does not exist"
        $global:Fake.Attrs.ContainsKey('sprk_event.sprk_engineright') | Should -BeFalse
    }
    It '-Verify reports an sprk_engineright that targets another table (must fire)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Attrs['sprk_event.sprk_engineright'].Target = 'sprk_event'
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'sprk_event.sprk_engineright does not target sprk_ipright'
    }
}

Describe '-Verify agrees with what -Apply does (review K8)' {
    It 'accepts an alternate key already on sprk_intentkey under another name, because -Apply skips it (must not fire)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Keys[0].SchemaName = 'sprk_event_somebody_elses_key'
        $applyAgain = Invoke-Script @{ Apply = $true }
        $applyAgain.Exit | Should -Be 0
        $global:Fake.Keys.Count | Should -Be 1 -Because '-Apply creates no second key'
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $r.Out | Should -Match 'PASS'
    }

    It 'still reports a key that is not there, and a key of the planned name on other columns (must fire)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Keys.Clear()
        (Invoke-Script @{ Verify = $true }).Out | Should -Match 'alternate key sprk_event_intentkey does not exist'
        $global:Fake.Keys.Add([pscustomobject]@{ SchemaName = 'sprk_event_intentkey'; KeyAttributes = @('sprk_rulekey'); EntityKeyIndexStatus = 'Active'; MetadataId = 'k' })
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'alternate key sprk_event_intentkey is on \[sprk_rulekey\]'
    }

    It 'reports a choice whose labels are right but whose values are not (must fire)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Attrs['sprk_event.sprk_familystatus'].Options = @(
            @{ Value = 1; Label = 'Active' }, @{ Value = 2; Label = 'Dormant' }, @{ Value = 3; Label = 'Superseded' })
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'sprk_familystatus has options \[1=Active, 2=Dormant, 3=Superseded\], expected \[100000000=Active, 100000001=Dormant, 100000002=Superseded\]'
    }

    It 'reports a choice whose values are right but whose labels are swapped (must fire)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Attrs['sprk_event.sprk_familystatus'].Options = @(
            @{ Value = 100000000; Label = 'Dormant' }, @{ Value = 100000001; Label = 'Active' }, @{ Value = 100000002; Label = 'Superseded' })
        (Invoke-Script @{ Verify = $true }).Exit | Should -Be 1
    }

    It 'passes a choice with exactly the planned value and label pairs (must not fire)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Attrs['sprk_event.sprk_familystatus'].Options = @(
            @{ Value = 100000002; Label = 'Superseded' }, @{ Value = 100000000; Label = 'Active' }, @{ Value = 100000001; Label = 'Dormant' })
        (Invoke-Script @{ Verify = $true }).Exit | Should -Be 0
    }
}

Describe '-Apply refuses an existing choice whose value+label pairs differ from the plan (follow-up to review K8)' {
    It 'stops with exit 2 when the labels are right but the values are not, and writes nothing (must fire)' {
        New-Fake
        $global:Fake.Attrs['sprk_event.sprk_familystatus'] = @{ Type = 'Picklist'; Options = @(
                @{ Value = 1; Label = 'Active' }, @{ Value = 2; Label = 'Dormant' }, @{ Value = 3; Label = 'Superseded' }) }
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'ESCALATION'
        $r.Out | Should -Match 'sprk_familystatus has options \[1=Active, 2=Dormant, 3=Superseded\], expected \[100000000=Active, 100000001=Dormant, 100000002=Superseded\]'
        $global:Fake.Writes.Count | Should -Be 0
        $global:Fake.Publishes.Count | Should -Be 0
    }

    It 'stops with exit 2 when a value carries a different label (must fire)' {
        New-Fake
        $global:Fake.Attrs['sprk_event.sprk_familystatus'] = @{ Type = 'Picklist'; Options = @(
                @{ Value = 100000000; Label = 'Dormant' }, @{ Value = 100000001; Label = 'Active' }, @{ Value = 100000002; Label = 'Superseded' }) }
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'sprk_familystatus has options'
    }

    It 'also stops in -WhatIf, which reads the same state (must fire)' {
        New-Fake
        $global:Fake.Attrs['sprk_event.sprk_familystatus'] = @{ Type = 'Picklist'; Options = @(
                @{ Value = 1; Label = 'Active' }, @{ Value = 2; Label = 'Dormant' }, @{ Value = 3; Label = 'Superseded' }) }
        (Invoke-Script @{ WhatIf = $true }).Exit | Should -Be 2
    }

    It 'accepts an existing choice with exactly the planned pairs, in any order, and creates nothing for it (must not fire)' {
        New-Fake
        $global:Fake.Attrs['sprk_event.sprk_familystatus'] = @{ Type = 'Picklist'; Options = @(
                @{ Value = 100000002; Label = 'Superseded' }, @{ Value = 100000000; Label = 'Active' }, @{ Value = 100000001; Label = 'Dormant' }) }
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0
        @($global:Fake.Writes | Where-Object { $_ -like '*sprk_familystatus*' }).Count | Should -Be 0
    }

    It 'does not change the shared helper (the ebilling scripts keep its behaviour)' {
        $module = Get-Content -Raw (Join-Path $script:RepoRoot 'scripts' 'ebilling' 'EbillingSchema.psm1')
        $module | Should -Not -Match 'Get-ChoiceGap'
    }
}

Describe 'a failed options read is reported as such, and labels are compared case-sensitively (review of wave 3a)' {
    BeforeEach {
        # Get-DvOrNull re-reads a 404 three times, 3 s apart; the fake's 404 is permanent, so do not wait.
        Mock Start-Sleep {} -ModuleName EbillingSchema
    }

    It '-Verify says the options could not be read, not that the column has none (must fire)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.FailOptionsRead = @('sprk_event.sprk_familystatus')
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'sprk_event.sprk_familystatus options could not be read'
        $r.Out | Should -Not -Match 'has options \[\]'
    }

    It '-Apply stops with an error (exit 1, not an owner-decision escalation) and writes nothing when the options read fails (must fire)' {
        New-Fake
        $global:Fake.Attrs['sprk_event.sprk_familystatus'] = @{ Type = 'Picklist'; Options = @(
                @{ Value = 100000000; Label = 'Active' }, @{ Value = 100000001; Label = 'Dormant' }, @{ Value = 100000002; Label = 'Superseded' }) }
        $global:Fake.FailOptionsRead = @('sprk_event.sprk_familystatus')
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'sprk_event.sprk_familystatus options could not be read'
        $r.Out | Should -Not -Match 'ESCALATION'
        $r.Out | Should -Not -Match 'has options \[\]'
        $global:Fake.Writes.Count | Should -Be 0
        $global:Fake.Publishes.Count | Should -Be 0
    }

    It 'still reports a column that really has no options as having none (must fire)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Attrs['sprk_event.sprk_familystatus'].Options = @()
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'sprk_familystatus has options \[\], expected \[100000000=Active, 100000001=Dormant, 100000002=Superseded\]'
        $r.Out | Should -Not -Match 'could not be read'
    }

    It '-Verify reports labels that differ from the plan only in case (must fire)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Attrs['sprk_event.sprk_familystatus'].Options = @(
            @{ Value = 100000000; Label = 'active' }, @{ Value = 100000001; Label = 'DORMANT' }, @{ Value = 100000002; Label = 'Superseded' })
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'sprk_familystatus has options \[100000000=active, 100000001=DORMANT, 100000002=Superseded\]'
    }

    It '-Apply stops with exit 2 on labels that differ only in case, and writes nothing (must fire)' {
        New-Fake
        $global:Fake.Attrs['sprk_event.sprk_familystatus'] = @{ Type = 'Picklist'; Options = @(
                @{ Value = 100000000; Label = 'active' }, @{ Value = 100000001; Label = 'Dormant' }, @{ Value = 100000002; Label = 'Superseded' }) }
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'ESCALATION'
        $global:Fake.Writes.Count | Should -Be 0
    }

    It 'passes exactly the planned labels, with the same case (must not fire)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        (Invoke-Script @{ Verify = $true }).Exit | Should -Be 0
    }
}

Describe 'column list' {
    It 'matches the task 300 brief and the task 010 block-id decision (a column, not an event set)' {
        $names = @([regex]::Matches($script:Text, "Kind = '\w+'; Column = '(sprk_[a-z]+)'") | ForEach-Object { $_.Groups[1].Value }) + 'sprk_intentkey'
        @($names | Sort-Object) | Should -Be @(@($script:ExpectedColumns.Keys) | Sort-Object)
        $script:Text | Should -Match 'sprk_blockid'
    }
}

Describe 'the completion outcome a user sees never says missed (owner decision 2026-12-14, task 411e)' {
    It 'plans 100000004 as Date passed and no label says missed (must fire on the old label)' {
        New-Fake
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0
        $options = @($global:Fake.Attrs['sprk_event.sprk_completionoutcome'].Options)
        ($options | Where-Object { [int]$_.Value -eq 100000004 }).Label | Should -Be 'Date passed' -Because 'the value stays 100000004; only its label changed'
        ($options | ForEach-Object { $_.Label }) | Should -Be @('Completed', 'Extended', 'Waived', 'Abandoned', 'Date passed', 'Closed by block', 'Not applicable')
        @($options | Where-Object { $_.Label -match 'missed' }).Count | Should -Be 0
        $script:Text | Should -Not -Match "'Missed'" -Because 'the script plans no label Missed'
    }

    It 'an environment still labelled Missed is reported by -Verify and stops -Apply with exit 2 (the script never relabels; DEV needs the owner''s go)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Attrs['sprk_event.sprk_completionoutcome'].Options = @(
            @($global:Fake.Attrs['sprk_event.sprk_completionoutcome'].Options) | ForEach-Object {
                if ([int]$_.Value -eq 100000004) { @{ Value = 100000004; Label = 'Missed' } } else { $_ } })
        $verify = Invoke-Script @{ Verify = $true }
        $verify.Exit | Should -Be 1
        $verify.Out | Should -Match 'sprk_completionoutcome has options'
        $writes = $global:Fake.Writes.Count
        $apply = Invoke-Script @{ Apply = $true }
        $apply.Exit | Should -Be 2
        $global:Fake.Writes.Count | Should -Be $writes
    }
}
