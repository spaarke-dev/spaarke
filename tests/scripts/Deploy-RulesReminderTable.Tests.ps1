# Pester 5.7.1. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Deploy-RulesReminderTable.Tests.ps1
# Rules Engine R1 task 306: scripts/rules/Deploy-RulesReminderTable.ps1 creates the sprk_docketreminder table (reminder overrides, snoozes,
# suppressions and the delivery log) with the unique alternate key on (task, offset, due date). The script is written only (the live apply
# is task 700), so it is proved here with no environment and no network: the shared module's single request function (Invoke-Dv) is
# replaced inside the module by an in-memory Dataverse, and the real script runs against it end to end. A second -Apply run must create
# nothing. The fake is the task 303 suite's (Deploy-RulesSimulationTable.Tests.ps1) plus alternate keys.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:ScriptPath = Join-Path $script:RepoRoot 'scripts' 'rules' 'Deploy-RulesReminderTable.ps1'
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
            if ($Method -eq 'GET') {
                if ($Path -match "^EntityDefinitions\(LogicalName='(?<t>[a-z_]+)'\)/Keys\?") {
                    if (-not $f.Tables[$Matches.t]) { New-NotFound $Path }
                    return [pscustomobject]@{ value = @($f.Keys | Where-Object { $_.Table -eq $Matches.t } | ForEach-Object {
                                [pscustomobject]@{ SchemaName = $_.Name; KeyAttributes = @($_.Attrs); EntityKeyIndexStatus = $_.Status; MetadataId = 'k' } }) }
                }
                if ($Path -match "^EntityDefinitions\(LogicalName='(?<t>[a-z_]+)'\)\?") {
                    $t = $f.Tables[$Matches.t]
                    if (-not $t) { New-NotFound $Path }
                    return [pscustomobject]@{ LogicalName = $Matches.t; OwnershipType = $t.Ownership; PrimaryNameAttribute = $t.Primary; EntitySetName = $t.EntitySet }
                }
                if ($Path -match "^EntityDefinitions\(LogicalName='(?<t>[a-z_]+)'\)/ManyToOneRelationships\?.*ReferencingAttribute eq '(?<c>[a-z_]+)'") {
                    $r = @($f.Rels.Values | Where-Object { $_.Referencing -eq $Matches.t -and $_.Column -eq $Matches.c })
                    return [pscustomobject]@{ value = @($r | ForEach-Object { [pscustomobject]@{ SchemaName = $_.Name; ReferencedEntity = $_.Referenced; CascadeConfiguration = [pscustomobject]@{
                                    Assign = $_.Assign; Delete = $_.Delete; Merge = $_.Merge; Reparent = $_.Reparent; Share = $_.Share; Unshare = $_.Unshare } } }) }
                }
                if ($Path -match "^EntityDefinitions\(LogicalName='(?<t>[a-z_]+)'\)/Attributes\(LogicalName='(?<c>[a-z_]+)'\)(?<rest>.*)$") {
                    $attr = $f.Attrs["$($Matches.t).$($Matches.c)"]
                    if (-not $attr) { New-NotFound $Path }
                    if ($Matches.rest -like '/Microsoft.Dynamics.CRM.PicklistAttributeMetadata*') {
                        return [pscustomobject]@{ OptionSet = [pscustomobject]@{ IsGlobal = $false; Name = 'x'; Options = @(Get-OptionRows $attr.Options) } }
                    }
                    if ($Matches.rest -like '/Microsoft.Dynamics.CRM.LookupAttributeMetadata*') {
                        return [pscustomobject]@{ LogicalName = $Matches.c; Targets = @($attr.Target); RequiredLevel = [pscustomobject]@{ Value = $attr.Required } }
                    }
                    if ($Matches.rest -like '/Microsoft.Dynamics.CRM.DateTimeAttributeMetadata*') {
                        return [pscustomobject]@{ LogicalName = $Matches.c; Format = $attr.Format; DateTimeBehavior = [pscustomobject]@{ Value = $attr.Behavior }
                            RequiredLevel = [pscustomobject]@{ Value = $attr.Required } }
                    }
                    if ($Matches.rest -like '/Microsoft.Dynamics.CRM.StringAttributeMetadata*') {
                        return [pscustomobject]@{ LogicalName = $Matches.c; MaxLength = $attr.Max; RequiredLevel = [pscustomobject]@{ Value = $attr.Required } }
                    }
                    return [pscustomobject]@{ LogicalName = $Matches.c; AttributeType = $attr.Type; MaxLength = $attr.Max }
                }
                if ($Path -match '^sprk_docketreminders\?') { return [pscustomobject]@{ '@odata.count' = 0 } }
                if ($Path -match "^RelationshipDefinitions\(SchemaName='(?<n>[A-Za-z_]+)'\)") {
                    if (-not $f.Rels.ContainsKey($Matches.n)) { New-NotFound $Path }
                    return [pscustomobject]@{ SchemaName = $Matches.n }
                }
                throw "fake: unexpected GET $Path"
            }
            if ($Method -eq 'PUT') {
                if ($Path -match "^EntityDefinitions\(LogicalName='(?<t>[a-z_]+)'\)/Attributes\(LogicalName='(?<c>[a-z_]+)'\)/Microsoft.Dynamics.CRM.(?<k>[A-Za-z]+)AttributeMetadata$") {
                    $attr = $f.Attrs["$($Matches.t).$($Matches.c)"]
                    if ($Matches.k -eq 'String') { $attr.Max = [int]$Body.MaxLength }
                    $attr.Required = [string]$Body.RequiredLevel.Value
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
            if ($Path -match "^EntityDefinitions\(LogicalName='(?<t>[a-z_]+)'\)/Keys$") {
                $f.Keys += @{ Table = $Matches.t; Name = $Body.SchemaName; Attrs = @($Body.KeyAttributes | Sort-Object); Status = $f.NewKeyStatus }
                $f.Writes.Add("key $($Matches.t) $($Body.SchemaName) ($((@($Body.KeyAttributes | Sort-Object)) -join ','))"); return $null
            }
            if ($Path -like 'EntityDefinitions(LogicalName=*)/Attributes') {
                $t = ($Path -split "'")[1]
                $c = $Body.SchemaName.ToLowerInvariant()
                $type = ($Body.'@odata.type' -replace '^Microsoft\.Dynamics\.CRM\.', '' -replace 'AttributeMetadata$', '')
                $opts = @(); if ($Body.OptionSet) { $opts = @($Body.OptionSet.Options | ForEach-Object { @{ Value = $_.Value; Label = $_.Label.LocalizedLabels[0].Label } }) }
                $f.Attrs["$t.$c"] = @{ Type = $type; Max = $Body.MaxLength; Options = $opts; Required = [string]$Body.RequiredLevel.Value; Format = [string]$Body.Format
                    Behavior = [string]$Body.DateTimeBehavior.Value }
                $f.Writes.Add("attribute $t.$c $type"); return $null
            }
            if ($Path -eq 'RelationshipDefinitions') {
                $c = $Body.Lookup.SchemaName.ToLowerInvariant()
                $f.Attrs["$($Body.ReferencingEntity).$c"] = @{ Type = 'Lookup'; Target = $Body.ReferencedEntity; Options = @(); Required = [string]$Body.Lookup.RequiredLevel.Value }
                $cc = $Body.CascadeConfiguration
                $f.Rels[$Body.SchemaName] = @{ Name = $Body.SchemaName; Referencing = $Body.ReferencingEntity; Column = $c; Referenced = $Body.ReferencedEntity; Delete = $cc.Delete
                    Assign = $cc.Assign; Merge = $cc.Merge; Share = $cc.Share; Unshare = $cc.Unshare; Reparent = $cc.Reparent }
                $f.Writes.Add("relationship $($Body.SchemaName) $($Body.ReferencingEntity).$c -> $($Body.ReferencedEntity) delete=$($cc.Delete) menu=$($Body.AssociatedMenuConfiguration.Behavior)"); return $null
            }
            if ($Path -eq 'PublishXml') { $f.Publishes.Add($Body.ParameterXml); return $null }
            throw "fake: unexpected $Method $Path"
        }
        function script:Get-DataverseToken { throw 'fake: a token must never be requested in these tests' }
    }

    function New-Fake {
        $global:Fake = @{
            Tables = @{
                sprk_event = @{ Ownership = 'UserOwned'; Primary = 'sprk_eventname'; EntitySet = 'sprk_events' }
                systemuser = @{ Ownership = 'OrganizationOwned'; Primary = 'fullname'; EntitySet = 'systemusers' }
            }
            Attrs = @{}; Rels = @{}; Keys = @(); NewKeyStatus = 'Active'
            Calls = [System.Collections.Generic.List[string]]::new(); Writes = [System.Collections.Generic.List[string]]::new()
            Publishes = [System.Collections.Generic.List[string]]::new()
        }
    }

    # Runs the real script in this process (against the in-memory Dataverse); returns its output text and exit code.
    function Invoke-Script([hashtable]$Arguments) {
        $out = & $script:ScriptPath @Arguments *>&1 | Out-String
        return [pscustomobject]@{ Out = $out; Exit = $LASTEXITCODE }
    }

    $script:ExpectedColumns = [ordered]@{
        sprk_event = 'Lookup'; sprk_offset = 'String'; sprk_duedate = 'DateTime'; sprk_recipientkey = 'String'
        sprk_kind = 'Picklist'; sprk_recipientrole = 'String'; sprk_snoozeuntil = 'DateTime'
        sprk_deliveredon = 'DateTime'; sprk_deliveryjobid = 'String'; sprk_channel = 'Picklist'; sprk_createdbyperson = 'Lookup'
    }
    $script:Key = 'sprk_docketreminder_event_offset_due_recipient'
}

AfterAll {
    Remove-Variable -Name Fake -Scope Global -ErrorAction SilentlyContinue
    Remove-Module EbillingSchema -Force -ErrorAction SilentlyContinue
}

Describe '-PlanOnly: the full plan with no connection' {
    BeforeEach {
        Mock Start-Sleep {} -ModuleName EbillingSchema
        Mock Start-Sleep {}
    }
    It 'lists the standard table, every column and the alternate key, and never touches the environment' {
        New-Fake
        $r = Invoke-Script @{ PlanOnly = $true }
        $r.Exit | Should -Be 0
        $r.Out | Should -Match 'table sprk_docketreminder .*STANDARD table, user-owned'
        foreach ($c in $script:ExpectedColumns.Keys) { $r.Out | Should -Match ([regex]::Escape($c)) }
        $r.Out | Should -Match 'alternate key sprk_docketreminder_event_offset_due_recipient on \(sprk_event, sprk_offset, sprk_duedate, sprk_recipientkey\)'
        $r.Out | Should -Match '100000002=Suppress'
        $r.Out | Should -Match '100000002=Digest'
        $global:Fake.Calls.Count | Should -Be 0 -Because '-PlanOnly makes no request'
    }
}

Describe 'modes' {
    BeforeEach {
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
        Mock Start-Sleep {} -ModuleName EbillingSchema
        Mock Start-Sleep {}
    }
    It 'lists the table, every column and the alternate key as WOULD, and writes nothing' {
        New-Fake
        $r = Invoke-Script @{ WhatIf = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $r.Out | Should -Match 'WOULD CREATE table sprk_docketreminder \(user-owned\)'
        foreach ($c in $script:ExpectedColumns.Keys) { $r.Out | Should -Match "WOULD CREATE $c \($($script:ExpectedColumns[$c])" }
        $r.Out | Should -Match 'WOULD CREATE alternate key sprk_docketreminder_event_offset_due_recipient on \(sprk_duedate,sprk_event,sprk_offset,sprk_recipientkey\)'
        $global:Fake.Writes.Count | Should -Be 0
        $global:Fake.Publishes.Count | Should -Be 0
        @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }).Count | Should -Be 0 -Because 'a dry run issues no write request of any kind'
    }
}

Describe '-Apply: creates once, then is idempotent' {
    BeforeEach {
        Mock Start-Sleep {} -ModuleName EbillingSchema
        Mock Start-Sleep {}
    }
    It 'first run creates the table, its columns and the unique key, then publishes sprk_docketreminder only' {
        New-Fake
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $global:Fake.Tables['sprk_docketreminder'].Ownership | Should -Be 'UserOwned'
        $global:Fake.Tables['sprk_docketreminder'].Primary | Should -Be 'sprk_name'
        $global:Fake.Attrs['sprk_docketreminder.sprk_name'].Max | Should -Be 200 -Because 'the primary name is shortened from the 850 Dataverse gives it'
        foreach ($c in $script:ExpectedColumns.Keys) { $global:Fake.Attrs["sprk_docketreminder.$c"].Type | Should -Be $script:ExpectedColumns[$c] -Because $c }
        $global:Fake.Attrs['sprk_docketreminder.sprk_offset'].Max | Should -Be 16
        $global:Fake.Attrs['sprk_docketreminder.sprk_deliveryjobid'].Max | Should -Be 36
        $global:Fake.Attrs['sprk_docketreminder.sprk_duedate'].Format | Should -Be 'DateOnly' -Because 'the key compares the Task due date, a date only'
        $global:Fake.Attrs['sprk_docketreminder.sprk_duedate'].Behavior | Should -Be 'DateOnly'
        foreach ($c in 'sprk_event', 'sprk_offset', 'sprk_duedate', 'sprk_recipientkey') {
            $global:Fake.Attrs["sprk_docketreminder.$c"].Required | Should -Be 'SystemRequired' -Because "$c is a key column: a null would escape the unique key"
        }
        ($global:Fake.Attrs['sprk_docketreminder.sprk_kind'].Options | ForEach-Object { "$($_.Value)=$($_.Label)" }) |
            Should -Be @('100000000=Override', '100000001=Snooze', '100000002=Suppress')
        ($global:Fake.Attrs['sprk_docketreminder.sprk_channel'].Options | ForEach-Object { "$($_.Value)=$($_.Label)" }) |
            Should -Be @('100000000=In app', '100000001=Email', '100000002=Digest')
        $global:Fake.Attrs['sprk_docketreminder.sprk_event'].Target | Should -Be 'sprk_event'
        $global:Fake.Attrs['sprk_docketreminder.sprk_createdbyperson'].Target | Should -Be 'systemuser'
        $global:Fake.Keys.Count | Should -Be 1
        $global:Fake.Keys[0].Name | Should -Be $script:Key
        ($global:Fake.Keys[0].Attrs -join ',') | Should -Be 'sprk_duedate,sprk_event,sprk_offset,sprk_recipientkey'
        @($global:Fake.Writes | Where-Object { $_ -like 'relationship *' -and $_ -notlike '*menu=DoNotDisplay' }).Count | Should -Be 0 -Because 'no lookup adds an entry to the target Related menu'
        $global:Fake.Publishes.Count | Should -Be 1
        $global:Fake.Publishes[0] | Should -Be '<importexportxml><entities><entity>sprk_docketreminder</entity></entities></importexportxml>'
    }

    It 'the Task lookup cascades delete only; the person lookup is RemoveLink' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $ev = $global:Fake.Rels['sprk_docketreminder_event']
        $ev.Delete | Should -Be 'Cascade' -Because 'a reminder row means nothing without its Task'
        foreach ($k in 'Assign', 'Merge', 'Share', 'Unshare', 'Reparent') { $ev[$k] | Should -Be 'NoCascade' -Because "the BFF sets the owner from the Task; $k must not cascade" }
        $global:Fake.Rels['sprk_systemuser_sprk_docketreminder_createdbyperson'].Delete | Should -Be 'RemoveLink'
    }

    It 'never writes a row, never deletes and never relabels (negative)' {
        $script:Text | Should -Not -Match "-Method\s+'?(DELETE|PATCH)"
        $script:Text | Should -Not -Match 'UpdateOptionValue|DeleteOptionValue'
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        @($global:Fake.Calls | Where-Object { $_ -match '^(DELETE|PATCH) ' }).Count | Should -Be 0
        @($global:Fake.Calls | Where-Object { $_ -match '^POST sprk_docketreminders' }).Count | Should -Be 0 -Because 'no row is created'
    }

    It 'a second run creates nothing and changes nothing (idempotent)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Writes.Clear()
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $global:Fake.Writes.Count | Should -Be 0 -Because 'every item exists'
        $global:Fake.Keys.Count | Should -Be 1 -Because 'the key is not created twice'
        $r.Out | Should -Match 'created : 0'
        $global:Fake.Publishes.Count | Should -Be 2 -Because 'a re-run publishes again so a first run whose publish did not finish is healed'
    }

    It 'a key index that fails to build stops the run with an error (must fire)' {
        New-Fake
        $global:Fake.NewKeyStatus = 'Failed'
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'index FAILED'
        $global:Fake.Publishes.Count | Should -Be 0
    }
}

Describe 'conflicts stop with exit 2 and write nothing further (must fire)' {
    BeforeEach {
        Mock Start-Sleep {} -ModuleName EbillingSchema
        Mock Start-Sleep {}
    }
    It 'an existing table with another ownership' {
        New-Fake
        $global:Fake.Tables['sprk_docketreminder'] = @{ Ownership = 'OrganizationOwned'; Primary = 'sprk_name'; EntitySet = 'sprk_docketreminders' }
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'ESCALATION'
        $global:Fake.Writes.Count | Should -Be 0
    }
    It 'a same-name column of another type' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Attrs['sprk_docketreminder.sprk_offset'].Type = 'Integer'
        $global:Fake.Writes.Clear()
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'sprk_offset exists as Integer, expected String'
        $global:Fake.Writes.Count | Should -Be 0
    }
    It 'an offset column of another length' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Attrs['sprk_docketreminder.sprk_offset'].Max = 100
        $global:Fake.Writes.Clear()
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'sprk_offset has MaxLength 100, expected 16'
    }
    It 'a kind choice with other options' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Attrs['sprk_docketreminder.sprk_kind'].Options = @(@{ Value = 100000000; Label = 'Override' })
        $global:Fake.Writes.Clear()
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'sprk_kind has options'
        $global:Fake.Writes.Count | Should -Be 0
    }
    It 'a Task lookup whose delete behaviour is not Cascade' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Rels['sprk_docketreminder_event'].Delete = 'RemoveLink'
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'expected Cascade'
    }
    It 'a parental Task relationship (assign cascades: a Task reassign would re-own the rows past the resolver)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        foreach ($k in 'Assign', 'Share', 'Unshare', 'Reparent') { $global:Fake.Rels['sprk_docketreminder_event'][$k] = 'Cascade' }
        $global:Fake.Writes.Clear()
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match "Assign 'Cascade', expected NoCascade"
        $global:Fake.Writes.Count | Should -Be 0
    }
    It 'an existing due date column with a UserLocal behaviour' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Attrs['sprk_docketreminder.sprk_duedate'].Behavior = 'UserLocal'
        $global:Fake.Writes.Clear()
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match "sprk_duedate is format 'DateOnly' behaviour 'UserLocal'"
        $global:Fake.Writes.Count | Should -Be 0
    }
    It 'a key of this name on other columns' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Keys[0].Attrs = @('sprk_event', 'sprk_offset')
        $global:Fake.Writes.Clear()
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'exists on \(sprk_event,sprk_offset\)'
        $global:Fake.Writes.Count | Should -Be 0
    }
    It 'a key of another name on the key columns' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Keys[0].Name = 'sprk_other_key'
        $global:Fake.Writes.Clear()
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'sprk_other_key already covers'
        $global:Fake.Writes.Count | Should -Be 0
    }
}

Describe '-Verify' {
    BeforeEach {
        Mock Start-Sleep {} -ModuleName EbillingSchema
        Mock Start-Sleep {}
    }
    It 'names the missing table on an empty environment and passes after -Apply, writing nothing itself' {
        New-Fake
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'table sprk_docketreminder does not exist'
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Writes.Clear(); $global:Fake.Calls.Clear(); $global:Fake.Publishes.Clear()
        $r2 = Invoke-Script @{ Verify = $true }
        $r2.Exit | Should -Be 0 -Because $r2.Out
        $r2.Out | Should -Match 'PASS'
        @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }).Count | Should -Be 0
        $global:Fake.Publishes.Count | Should -Be 0
    }
    It 'reports a key index that is not Active, a missing key and a wrong delete behaviour (must fire)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Keys[0].Status = 'Pending'
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match "index is 'Pending', expected Active"
        $global:Fake.Keys = @()
        $global:Fake.Rels['sprk_docketreminder_event'].Delete = 'RemoveLink'
        $r2 = Invoke-Script @{ Verify = $true }
        $r2.Exit | Should -Be 1
        $r2.Out | Should -Match 'alternate key sprk_docketreminder_event_offset_due_recipient does not exist'
        $r2.Out | Should -Match "sprk_event \(sprk_docketreminder_event\) cascade differs: Delete 'RemoveLink', expected Cascade"
    }
    It 'reports a key column that is not SystemRequired and a due date with another behaviour (must fire)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        (Invoke-Script @{ Verify = $true }).Exit | Should -Be 0
        $global:Fake.Attrs['sprk_docketreminder.sprk_offset'].Required = 'ApplicationRequired'
        $global:Fake.Attrs['sprk_docketreminder.sprk_duedate'].Behavior = 'UserLocal'
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match "sprk_offset required level is 'ApplicationRequired', expected SystemRequired"
        $r.Out | Should -Match "sprk_duedate is format 'DateOnly' behaviour 'UserLocal', expected DateOnly / DateOnly"
    }
}

Describe 'the script stays inside its scope' {
    It 'creates no plugin, flow, form, view or ribbon, and uses the entity-scoped publish only (text check)' {
        $script:Text | Should -Not -Match '(?i)SystemForm|savedquery|RibbonDiff|sdkmessageprocessingstep|workflows'
        $script:Text | Should -Match 'PublishXml'
    }
}
