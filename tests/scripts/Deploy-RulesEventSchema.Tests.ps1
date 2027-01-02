# Pester 5.7.1. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Deploy-RulesEventSchema.Tests.ps1
# Rules Engine R1 task 300: scripts/rules/Deploy-RulesEventSchema.ps1 adds the engine columns, the sprk_intentkey alternate key and the
# sprk_source option Engine = 5 to sprk_event. The script is written only (the live apply is task 700), so it is proved here with no
# environment and no network: the shared module's single request function (Invoke-Dv) is replaced inside the module by an in-memory
# Dataverse, and the real script runs against it end to end. A second -Apply run must create nothing and publish only sprk_event.
# Task 405h slice 1: the field-secured column sprk_engineseal, its grant, and the start of sealing (sprk_RulesSealStartedOn).
# Task 405as: the start of finishing closes (sprk_RulesCloseFinishStartedOn), by the same rule.
# Task 405h slice 6: -SecureChangingValues, the field security of the five values that change, a part of its own and off by default.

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
        # The whole definition of a column, as a typed read gives it; a choice's options only when they are asked for.
        function script:Get-FakeDefinition($Attr, [string]$Kind, [bool]$WithOptions) {
            if ($Attr.Type -ne $Kind) { throw "fake: the column is $($Attr.Type), not $Kind" }
            $d = [ordered]@{ AttributeType = $Attr.Type; MaxLength = $Attr.Max; IsSecured = [bool]$Attr.IsSecured; IsAuditEnabled = [ordered]@{ Value = [bool]$Attr.IsAuditEnabled }; DisplayName = 'a label' }
            # A late answer: the definition as it was before the column was secured.
            if ($global:Fake.LateDefinitions -gt 0) { $global:Fake.LateDefinitions--; $d.IsSecured = $false }
            if ($WithOptions) { $d.OptionSet = [ordered]@{ Options = @($Attr.Options | ForEach-Object { [ordered]@{ Value = $_.Value; Label = $_.Label } }) } }
            return [pscustomobject]$d
        }
        function script:Invoke-Dv {
            param([string]$Path, [string]$Method = 'GET', $Body = $null, [hashtable]$ExtraHeaders = @{}, [switch]$NoRetry)
            $f = $global:Fake
            $f.Calls.Add("$Method $Path")
            # A test can make one request fail: a regex on "METHOD path" and the error text.
            foreach ($k in @($f.Fail.Keys)) { if ("$Method $Path" -match $k) { throw [System.Exception]::new("API error ($Method $Path) HTTP 400: $($f.Fail[$k])") } }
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
                    # The full definition of one column, as -SecureChangingValues reads it before it sends it back.
                    if ($Matches.rest -match '^/Microsoft\.Dynamics\.CRM\.(?<k>\w+)AttributeMetadata(?<x>\?\$expand=OptionSet)?$') { return Get-FakeDefinition $attr $Matches.k ([bool]$Matches.x) }
                    if ($Matches.rest -like '/Microsoft.Dynamics.CRM.PicklistAttributeMetadata*') {
                        # A test can make the options read of one column find nothing (the 404 a metadata read gives after its retries).
                        if (@($f.FailOptionsRead) -contains "$($Matches.t).$($Matches.c)") { New-NotFound $Path }
                        return [pscustomobject]@{ OptionSet = [pscustomobject]@{ IsGlobal = $false; Name = 'x'; Options = @($attr.Options | ForEach-Object {
                                        [pscustomobject]@{ Value = $_.Value; Label = [pscustomobject]@{ UserLocalizedLabel = [pscustomobject]@{ Label = $_.Label } } } }) } }
                    }
                    if ($Matches.rest -like '/Microsoft.Dynamics.CRM.LookupAttributeMetadata*') { return [pscustomobject]@{ Targets = @($attr.Target) } }
                    return [pscustomobject]@{ LogicalName = $Matches.c; AttributeType = $attr.Type; MaxLength = $attr.Max; DefaultValue = $attr.Default
                        IsSecured = [bool]$attr.IsSecured; IsAuditEnabled = [pscustomobject]@{ Value = $(if (-not $attr.AuditUnread) { [bool]$attr.IsAuditEnabled }); CanBeChanged = -not $attr.AuditFixed }
                        MetadataId = $(if (-not $f.NoMetadataId) { "id-of-$($Matches.t).$($Matches.c)" })
                        CanBeSecuredForRead = $attr.CannotSecure -ne 'Read'; CanBeSecuredForCreate = $attr.CannotSecure -ne 'Create'; CanBeSecuredForUpdate = $attr.CannotSecure -ne 'Update' }
                }
                # What names the columns: only the columns asked for, in pages, as Dataverse answers.
                if ($Path -match '^(https://fake/)?(?<set>savedqueries|userqueries|systemforms|savedqueryvisualizations|userqueryvisualizations|workflows)\?\$select=(?<cols>[^&]+)(?<filter>&\$filter=type eq 1)?(&page=(?<page>\d+))?$') {
                    if ($f.NoList -eq $Matches.set) { return [pscustomobject]@{ error = 'not a list' } }
                    $set = $Matches.set; $cols = $Matches.cols -split ','; $page = [int]$Matches.page; $base = $Path -replace '^https://fake/' -replace '&page=\d+$'
                    $rows = @($f.Uses | Where-Object { $_.Set -eq $set -and (-not $Matches.filter -or $_.Row.type -eq 1) } | ForEach-Object { $_.Row })
                    $answer = [ordered]@{ value = @($rows | Select-Object -Skip ($page * 2) -First 2 | Select-Object -Property $cols) }
                    if ($rows.Count -gt ($page + 1) * 2) { $answer['@odata.nextLink'] = "https://fake/$base&page=$($page + 1)" }
                    return [pscustomobject]$answer
                }
                # The rows that hold a payload, or Yes in the finished column, asked for by id only (task 500b).
                if ($Path -eq 'sprk_events?$select=sprk_eventid&$filter=sprk_candidatefinished eq true') { return [pscustomobject]@{ value = @($f.FinishedRows | ForEach-Object { [pscustomobject]@{ sprk_eventid = $_ } }) } }
                if ($Path -eq 'sprk_events?$select=sprk_eventid&$filter=sprk_candidatepayload ne null') { return [pscustomobject]@{ value = @($f.PayloadRows | ForEach-Object { [pscustomobject]@{ sprk_eventid = $_ } }) } }
                if ($Path -match "^fieldsecurityprofiles\?.*name eq '(?<n>[^']+)'") { return [pscustomobject]@{ value = @($f.Profiles | Where-Object { $_.name -eq $Matches.n }) } }
                if ($Path -match '^fieldsecurityprofiles\((?<id>[^)]+)\)/systemuserprofiles_association') { return [pscustomobject]@{ value = @($f.UserMembers) } }
                if ($Path -match '^fieldsecurityprofiles\((?<id>[^)]+)\)/teamprofiles_association') { return [pscustomobject]@{ value = @($f.TeamMembers) } }
                if ($Path -match "^fieldpermissions\?.*entityname eq 'sprk_event' and attributelogicalname eq '(?<c>[a-z_]+)'") { return [pscustomobject]@{ value = @($f.Permissions | Where-Object { $_.Column -eq $Matches.c }) } }
                if ($Path -match '^principalobjectattributeaccessset\?.*\$filter=attributeid eq (?<id>\S+)$') { return [pscustomobject]@{ value = @($f.Shares | Where-Object { $_.attributeid -eq $Matches.id }) } }
                if ($Path -match "^environmentvariabledefinitions\?.*schemaname eq '(?<n>sprk_RulesSealStartedOn|sprk_RulesCloseFinishStartedOn)'") { return [pscustomobject]@{ value = @($f.Definitions | Where-Object { $_.schemaname -eq $Matches.n }) } }
                throw "fake: unexpected GET $Path"
            }
            if ($Method -eq 'PUT' -and $Path -match "^EntityDefinitions\(LogicalName='(?<t>[a-z_]+)'\)/Attributes\(LogicalName='(?<c>[a-z_]+)'\)/Microsoft\.Dynamics\.CRM\.(?<k>\w+)AttributeMetadata$") {
                $name = "$($Matches.t).$($Matches.c)"; $attr = $f.Attrs[$name]; $withOptions = [bool]$Body.PSObject.Properties['OptionSet']
                if ($ExtraHeaders['MSCRM.MergeLabels'] -ne 'true') { throw 'fake: a definition must be sent with MSCRM.MergeLabels' }
                if ($f.ChoiceNeedsOptions -and $attr.Type -in 'Picklist', 'Boolean' -and -not $withOptions) { throw [System.Exception]::new("API error (PUT $Path) HTTP 400: OptionSet is required") }
                if ($f.SetBackFails -and -not $Body.IsSecured) { throw [System.Exception]::new("API error (PUT $Path) HTTP 400: set back refused") }
                # One setting may differ from what the column has now: IsSecured, or the auditing of the candidate payload. Anything else is a fault of the script.
                $audits = $name -eq 'sprk_event.sprk_candidatepayload' -and $Body.IsAuditEnabled.Value -ne [bool]$attr.IsAuditEnabled
                $wanted = Get-FakeDefinition $attr $Matches.k $withOptions
                if ($audits) { $wanted.IsAuditEnabled.Value = $Body.IsAuditEnabled.Value } else { $wanted.IsSecured = $Body.IsSecured }
                if (($wanted | ConvertTo-Json -Depth 10) -cne ($Body | ConvertTo-Json -Depth 10)) { throw "fake: the PUT of $name changes more than one setting" }
                if ($audits) {
                    if (-not $f.AuditIgnored) { $attr.IsAuditEnabled = $Body.IsAuditEnabled.Value }
                    if ($f.AuditUnsecures) { $attr.IsSecured = $false }
                    $f.Writes.Add("audited $name=$($Body.IsAuditEnabled.Value)"); return $null
                }
                if (-not $f.SecureIgnored) { $attr.IsSecured = $Body.IsSecured }
                $f.Writes.Add("secured $name=$($Body.IsSecured)"); return $null
            }
            if ($Path -like 'EntityDefinitions(LogicalName=*)/Attributes') {
                $t = ($Path -split "'")[1]
                $c = $Body.SchemaName.ToLowerInvariant()
                $type = ($Body.'@odata.type' -replace '^Microsoft\.Dynamics\.CRM\.', '' -replace 'AttributeMetadata$', '')
                $opts = @(); if ($Body.OptionSet.Options) { $opts = @($Body.OptionSet.Options | ForEach-Object { @{ Value = $_.Value; Label = $_.Label.LocalizedLabels[0].Label } }) }
                # IsSecured counts only when the create request itself carries it. CreatesUnsecured: a platform that drops it. A column is audited unless the
                # create request says that it is not.
                $f.Attrs["$t.$c"] = @{ Type = $type; Max = $Body.MaxLength; Default = $Body.DefaultValue; Options = $opts; IsSecured = ($Body.IsSecured -eq $true -and -not $f.CreatesUnsecured); IsAuditEnabled = -not ($Body.IsAuditEnabled -and $Body.IsAuditEnabled.Value -eq $false) }
                $f.Writes.Add("attribute $t.$c $type"); return $null
            }
            if ($Path -eq 'fieldpermissions') {
                if ($f.GrantRefusals -gt 0 -and $f.GrantRefusedColumn -in '', $Body.attributelogicalname) { $f.GrantRefusals--; throw [System.Exception]::new("API error (POST $Path) HTTP 400: $($f.GrantRefusal)") }
                $id = $Body.'fieldsecurityprofileid@odata.bind' -replace '^/fieldsecurityprofiles\(|\)$', ''
                $f.Permissions.Add([pscustomobject]@{ Column = $Body.attributelogicalname; canread = $Body.canread; cancreate = $Body.cancreate; canupdate = $Body.canupdate
                        _fieldsecurityprofileid_value = $id; fieldsecurityprofileid = [pscustomobject]@{ name = 'granted by the script' } })
                $f.Writes.Add("permission $($Body.entityname).$($Body.attributelogicalname) $id r=$($Body.canread) c=$($Body.cancreate) u=$($Body.canupdate)"); return $null
            }
            if ($Path -eq 'environmentvariabledefinitions') {
                $f.Definitions.Add([pscustomobject]@{ environmentvariabledefinitionid = $(if ($Body.schemaname -eq 'sprk_RulesSealStartedOn') { 'def-1' } else { 'def-close' }); schemaname = $Body.schemaname; type = $Body.type; defaultvalue = $Body.defaultvalue })
                $f.Writes.Add("definition $($Body.schemaname) solution=$($ExtraHeaders['MSCRM.SolutionUniqueName'])"); return $null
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
        # Only -Verify and the two that record a start ask for one, for the requests that Invoke-WebRequest (below) answers: the rest is Invoke-Dv.
        function script:Get-DataverseToken { if ($global:Fake.AllowToken) { return 'fake-token' }; throw 'fake: a token must never be requested in these tests' }
    }

    # Dataverse's answer as it is sent: the Date header (an array of text, as Invoke-WebRequest gives it) and the body as JSON text.
    Mock Invoke-WebRequest {
        $f = $global:Fake
        $path = "$Uri" -replace '^.*/api/data/v9\.2/', ''
        $f.Calls.Add("$Method $path")
        foreach ($k in @($f.Fail.Keys)) { if ("$Method $path" -match $k) { throw [System.Exception]::new("HTTP 400: $($f.Fail[$k])") } }
        $answer = '{}'
        if ("$Method $path" -eq 'POST environmentvariablevalues') {
            $row = $Body | ConvertFrom-Json -AsHashtable
            $text = [System.Text.Json.JsonDocument]::Parse($Body).RootElement.GetProperty('value').GetString()
            $definition = $row.'EnvironmentVariableDefinitionId@odata.bind' -replace '^/environmentvariabledefinitions\(|\)$', ''
            if ($f.OtherRunRecords) { $f.Values.Add([pscustomobject]@{ Id = $row.environmentvariablevalueid; DefinitionId = $definition; Value = $f.OtherRunRecords; CreatedOn = $f.OtherRunRecords; ModifiedOn = $f.OtherRunRecords }); $f.OtherRunRecords = $null }
            if (@($f.Values | Where-Object { $_.Id -eq $row.environmentvariablevalueid }).Count -gt 0) {
                # The code is in the body of the answer, not in the exception's own message, as Invoke-WebRequest gives it.
                $refusal = [System.Management.Automation.ErrorRecord]::new([System.Exception]::new('Response status code does not indicate success: 412 (Precondition Failed).'), 'fake', 'InvalidOperation', $null)
                $refusal.ErrorDetails = [System.Management.Automation.ErrorDetails]::new('{"error":{"code":"0x80040237","message":"Operation failed due to a SQL integrity violation."}}')
                throw $refusal
            }
            $f.Values.Add([pscustomobject]@{ Id = $row.environmentvariablevalueid; DefinitionId = $definition; Value = $text; CreatedOn = $f.RowCreatedOn; ModifiedOn = $f.RowCreatedOn })
            $f.Writes.Add("value $text solution=$($Headers['MSCRM.SolutionUniqueName'])")
        }
        elseif ($path -match '^environmentvariablevalues\?.*_environmentvariabledefinitionid_value eq (?<id>\S+)$') {
            $rows = @($f.Values | Where-Object { $_.DefinitionId -eq $Matches.id } | ForEach-Object { @{ environmentvariablevalueid = $_.Id; value = $_.Value; createdon = $_.CreatedOn; modifiedon = $_.ModifiedOn; overriddencreatedon = $_.OverriddenCreatedOn } })
            if ($path -notmatch 'select=[^&]*overriddencreatedon' -or $f.HideOverriddenCreatedOn) { $rows | ForEach-Object { $_.Remove('overriddencreatedon') } }
            $answer = @{ value = $rows } | ConvertTo-Json -Depth 5
        }
        elseif ($path -ne 'WhoAmI') { throw "fake: unexpected web request $path" }
        return [pscustomobject]@{ Headers = @{ Date = [string[]]@($f.Date) }; Content = $answer }
    }

    $script:SealStartValueId = '405b5ea1-0000-4000-8000-000000000001' # the script's fixed id of the value row
    $script:WriterId = '00000000-0000-0000-0000-0000000000f1'
    $script:SystemAdminProfileId = '572329c1-a042-4e22-be47-367c6374ea45'
    $script:BffApps = @('5967251e-171c-46fe-a6c2-ef843c90309d', '1e40baad-e065-4aea-a8d4-4b7ab273458c')
    $script:FirstStart = '2027-01-05T09:30:15Z'

    # Adds a permission (on sprk_engineseal, or the column given) to the fake, as another script or an administrator would have.
    function Add-FakePermission([string]$ProfileId, [string]$Name, [int]$Read, [int]$Create, [int]$Update, [string]$Column = 'sprk_engineseal') {
        $global:Fake.Permissions.Add([pscustomobject]@{ Column = $Column; canread = $Read; cancreate = $Create; canupdate = $Update
                _fieldsecurityprofileid_value = $ProfileId; fieldsecurityprofileid = [pscustomobject]@{ name = $Name } })
    }

    # The writer profile as Deploy-RulesPolicyStoreSchema.ps1 leaves it. The start of sealing is already recorded unless -NoStart, so
    # a test that is not about it can expect -Verify to pass in full.
    function New-Fake([hashtable]$SourceOptions = $null, [switch]$NoStart) {
        if (-not $SourceOptions) { $SourceOptions = [ordered]@{ 0 = 'User'; 1 = 'System'; 2 = 'Workflow'; 3 = 'External' } }
        $global:Fake = @{
            Tables = @('sprk_event', 'sprk_document', 'sprk_ipright'); Keys = [System.Collections.Generic.List[object]]::new()
            Calls = [System.Collections.Generic.List[string]]::new(); Writes = [System.Collections.Generic.List[string]]::new()
            Publishes = [System.Collections.Generic.List[string]]::new(); Fail = @{}
            Profiles = @([pscustomobject]@{ fieldsecurityprofileid = $script:WriterId; name = 'Spaarke Rules Engine Field Writers' })
            UserMembers = @($script:BffApps | ForEach-Object { [pscustomobject]@{ systemuserid = "user-$_"; fullname = "BFF app $_"; applicationid = $_ } }); TeamMembers = @()
            Permissions = [System.Collections.Generic.List[object]]::new(); GrantRefusals = 0; GrantRefusal = ''; GrantRefusedColumn = ''; CreatesUnsecured = $false
            Definitions = [System.Collections.Generic.List[object]]::new(); Values = [System.Collections.Generic.List[object]]::new(); OtherRunRecords = $null; AllowToken = $false
            Shares = [System.Collections.Generic.List[object]]::new(); NoMetadataId = $false; HideOverriddenCreatedOn = $false; Date = 'Wed, 06 Jan 2027 12:00:00 GMT'; RowCreatedOn = '2027-01-05T09:30:16Z'
            PayloadRows = @(); FinishedRows = @(); ChoiceNeedsOptions = $false; SetBackFails = $false; SecureIgnored = $false; NoList = $null
            # Two definitions of sprk_event that name none of the five, as every environment has some.
            Uses = [System.Collections.Generic.List[object]]::new(@(
                    @{ Set = 'savedqueries'; Row = [pscustomobject]@{ savedqueryid = 'v0'; name = 'All Events'; returnedtypecode = 'sprk_event'; fetchxml = '<fetch><entity name="sprk_event"><attribute name="sprk_eventname"/></entity></fetch>'; layoutxml = '<grid/>' } }
                    @{ Set = 'systemforms'; Row = [pscustomobject]@{ formid = 'f0'; name = 'Main'; objecttypecode = 'sprk_event'; formxml = '<form><control datafieldname="sprk_eventname"/></form>' } }))
            Attrs = @{ 'sprk_event.sprk_source' = @{ Type = 'Picklist'; Options = @($SourceOptions.Keys | ForEach-Object { @{ Value = [int]$_; Label = $SourceOptions[$_] } }) } }
        }
        if (-not $NoStart) {
            $global:Fake.Definitions.Add([pscustomobject]@{ environmentvariabledefinitionid = 'def-1'; schemaname = 'sprk_RulesSealStartedOn'; type = 100000000; defaultvalue = $null })
            $global:Fake.Values.Add([pscustomobject]@{ Id = $script:SealStartValueId; DefinitionId = 'def-1'; Value = $script:FirstStart; CreatedOn = '2027-01-05T09:30:16Z'; ModifiedOn = '2027-01-05T09:30:16Z'; OverriddenCreatedOn = $null })
        }
    }

    # Runs the real script in this process (against the in-memory Dataverse); returns its output text and exit code.
    function Invoke-Script([hashtable]$Arguments) {
        $global:Fake.AllowToken = [bool]($Arguments.Verify -or $Arguments.RecordSealStart -or $Arguments.RecordCloseFinishStart)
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
        sprk_candidatefinished = 'Boolean' # task 500b
        sprk_officetimezone = 'String' # task 411-pre
        sprk_engineright = 'Lookup' # task 411c S1 (R3)
        sprk_engineseal = 'String' # task 405h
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
        { & $script:ScriptPath -RecordSealStart -Apply } | Should -Throw '*separate modes*'
        { & $script:ScriptPath -RecordSealStart -WhatIf } | Should -Throw '*separate modes*'
        { & $script:ScriptPath -RecordCloseFinishStart -Apply } | Should -Throw '*separate modes*'
        { & $script:ScriptPath -RecordCloseFinishStart -WhatIf } | Should -Throw '*separate modes*'
        { & $script:ScriptPath -RecordCloseFinishStart -RecordSealStart } | Should -Throw '*separate modes*'
        { & $script:ScriptPath -RecordCloseFinishStart -SecureChangingValues } | Should -Throw '*never with -RecordCloseFinishStart*'
        { & $script:ScriptPath -RecordCloseFinishStart -SecureCandidatePayload } | Should -Throw '*-SecureCandidatePayload is used with*'
    }
}

Describe 'the PowerShell version (task 405h)' {
    It 'the script requires PowerShell 7 before it runs anything' {
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($script:ScriptPath, [ref]$null, [ref]$null)
        $ast.ScriptRequirements.RequiredPSVersion.Major | Should -Be 7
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
        $r.Out | Should -Match 'skipped : 32' # with the permissions of the payload and the finished column (task 500b); 25 columns (task 500b-1 added sprk_candidatepayload, task 500b sprk_candidatefinished, task 411-pre sprk_officetimezone, task 411c sprk_engineright, task 405h sprk_engineseal), the key, the option, the seal's permission and the two environment variable definitions (task 405as added the second)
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
        $script:Text | Should -Not -Match "-Method\s+'?(PATCH|DELETE)"
        # Task 405h slice 6: the one PUT is Set-ColumnSetting. That it changes one setting only is checked by the fake on every PUT.
        $puts = [regex]::Matches($script:Text, "-Method\s+'?PUT")
        $puts.Count | Should -Be 1
        $body = [System.Management.Automation.Language.Parser]::ParseFile($script:ScriptPath, [ref]$null, [ref]$null).Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Set-ColumnSetting' }, $true)
        $puts[0].Index | Should -BeGreaterThan $body.Extent.StartOffset
        $puts[0].Index | Should -BeLessThan $body.Extent.EndOffset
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

# -- Task 405h slice 1 ----------------------------------------------------------------------------------------------------------

Describe 'sprk_engineseal is created secured and granted to the writers only (task 405h)' {
    BeforeEach { Mock Start-Sleep {} }

    It 'the create request itself secures and audits the column, and the grant follows it (must fire)' {
        New-Fake -NoStart
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $seal = $global:Fake.Attrs['sprk_event.sprk_engineseal']
        $seal.Type | Should -Be 'String'
        $seal.Max | Should -Be 100
        $seal.IsSecured | Should -BeTrue -Because 'the fake reads IsSecured from the create request only'
        $seal.IsAuditEnabled | Should -BeTrue
        $writes = @($global:Fake.Writes)
        $create = $writes.IndexOf('attribute sprk_event.sprk_engineseal String')
        $writes[$create + 1] | Should -Be "permission sprk_event.sprk_engineseal $($script:WriterId) r=4 c=4 u=4"
        @($writes | Where-Object { $_ -like 'permission *' }).Count | Should -Be 3 -Because 'the payload and the finished column (task 500b) and the seal, and no other profile is granted'
        @($global:Fake.Attrs.Keys | Where-Object { $global:Fake.Attrs[$_].IsSecured } | Sort-Object) | Should -Be @('sprk_event.sprk_candidatefinished', 'sprk_event.sprk_candidatepayload', 'sprk_event.sprk_engineseal')
    }

    It 'a failed grant stops with exit 1 and leaves the column secured, and a re-run grants what is missing (must fire)' {
        New-Fake -NoStart
        $global:Fake.GrantRefusals = 99; $global:Fake.GrantRefusedColumn = 'sprk_engineseal'; $global:Fake.GrantRefusal = '0x80040220: refused'
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'the grant failed'
        $r.Out | Should -Match 'left field-secured on purpose'
        $global:Fake.Attrs['sprk_event.sprk_engineseal'].IsSecured | Should -BeTrue
        @($global:Fake.Calls | Where-Object { $_ -match '^(PUT|PATCH|DELETE) ' }).Count | Should -Be 0 -Because 'nothing sets the column back'
        $global:Fake.GrantRefusals = 0
        $global:Fake.Writes.Clear()
        (Invoke-Script @{ Apply = $true }).Exit | Should -Be 0
        @($global:Fake.Writes | Where-Object { $_ -like 'attribute *' }).Count | Should -Be 0
        @($global:Fake.Writes | Where-Object { $_ -like 'permission *' }).Count | Should -Be 1
    }

    It 'retries a grant the platform refuses because it does not see the new column yet: <Refusal>' -TestCases @(
        @{ Refusal = "0x8004f508: The sprk_engineseal attribute is NOT secured" }
        @{ Refusal = "The entity sprk_event doesn't contain attribute sprk_engineseal" }
    ) {
        New-Fake -NoStart
        $global:Fake.GrantRefusals = 3
        $global:Fake.GrantRefusal = $Refusal; $global:Fake.GrantRefusedColumn = 'sprk_engineseal'
        (Invoke-Script @{ Apply = $true }).Exit | Should -Be 0
        @($global:Fake.Permissions | Where-Object { $_.Column -eq 'sprk_engineseal' }).Count | Should -Be 1
    }

    It 'stops with exit 2 and grants nothing when the created column does not read as secured (must fire)' {
        New-Fake -NoStart
        $global:Fake.CreatesUnsecured = $true
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'does not read as field-secured'
        $global:Fake.Permissions.Count | Should -Be 0
    }

    It 'checks the field security before the first write: <Case> stops with exit 2 and writes nothing (must fire)' -TestCases @(
        @{ Case = 'no writer profile'; Change = { $global:Fake.Profiles = @() }; Says = '0 found, expected 1' }
        @{ Case = 'two writer profiles with the same name'; Change = { $global:Fake.Profiles += [pscustomobject]@{ fieldsecurityprofileid = 'second'; name = 'Spaarke Rules Engine Field Writers' } }; Says = "'Spaarke Rules Engine Field Writers': 2 found, expected 1" }
        @{ Case = 'a member that is not a BFF application user'; Change = { $global:Fake.UserMembers += [pscustomobject]@{ systemuserid = 'p'; fullname = 'A Person'; applicationid = $null } }; Says = "member 'p', which is not one" }
        @{ Case = 'a team as a member'; Change = { $global:Fake.TeamMembers = @([pscustomobject]@{ teamid = 't'; name = 'A Team' }) }; Says = "team 't' as a member" }
        @{ Case = 'a BFF application user that is not a member'; Change = { $global:Fake.UserMembers = @($global:Fake.UserMembers[0]) }; Says = '1e40baad-e065-4aea-a8d4-4b7ab273458c is not a member' }
        @{ Case = 'the column there but not secured'; Change = { $global:Fake.Attrs['sprk_event.sprk_engineseal'] = @{ Type = 'String'; Max = 100; IsSecured = $false; IsAuditEnabled = $true } }; Says = 'exists and is not field-secured' }
        @{ Case = 'an incomplete permission of the writers'; Change = { Add-FakePermission $script:WriterId 'Spaarke Rules Engine Field Writers' 4 0 0 }; Says = 'read=4 create=0 update=0, expected' }
        @{ Case = 'another profile with a permission'; Change = { Add-FakePermission 'other' 'Another Profile' 4 0 0 }; Says = "profile 'Another Profile'" }
        @{ Case = 'the column there and shared on a record'; Change = { $global:Fake.Attrs['sprk_event.sprk_engineseal'] = @{ Type = 'String'; Max = 100; IsSecured = $true; IsAuditEnabled = $true }; $global:Fake.Shares.Add([pscustomobject]@{ attributeid = 'id-of-sprk_event.sprk_engineseal' }) }; Says = 'is shared on single records' }
        @{ Case = 'a definition with a default value'; Change = { $global:Fake.Definitions.Add([pscustomobject]@{ environmentvariabledefinitionid = 'def-1'; schemaname = 'sprk_RulesSealStartedOn'; type = 100000000; defaultvalue = '2020-01-01T00:00:00Z' }) }; Says = 'has a default value' }
        @{ Case = 'a definition of another type'; Change = { $global:Fake.Definitions.Add([pscustomobject]@{ environmentvariabledefinitionid = 'def-1'; schemaname = 'sprk_RulesSealStartedOn'; type = 100000001; defaultvalue = $null }) }; Says = 'has type 100000001' }
    ) {
        foreach ($mode in 'WhatIf', 'Apply') {
            New-Fake -NoStart
            & $Change
            $r = Invoke-Script @{ $mode = $true }
            $r.Exit | Should -Be 2 -Because "$mode : $($r.Out)"
            $r.Out | Should -Match ([regex]::Escape($Says))
            $r.Out | Should -Not -MatchExactly 'A Person|A Team' -Because 'a member of the profile is named by its id only'
            $global:Fake.Writes.Count | Should -Be 0
        }
    }

    It 'asks for shares before the first write only when the column exists, and a failed read stops it (must fire)' {
        New-Fake -NoStart
        $global:Fake.Fail['^GET principalobjectattributeaccessset'] = 'denied'
        (Invoke-Script @{ Apply = $true }).Exit | Should -Be 0 -Because 'a column that does not exist has no shares to ask for'
        $global:Fake.Writes.Clear()
        (Invoke-Script @{ Apply = $true }).Exit | Should -Be 1
        $global:Fake.Writes.Count | Should -Be 0
    }

    It '-WhatIf lists the secured create, the grant and the definition, and writes nothing' {
        New-Fake -NoStart
        $r = Invoke-Script @{ WhatIf = $true }
        $r.Exit | Should -Be 0
        $r.Out | Should -Match 'sprk_engineseal: text, max length 100, audited, field-secured at create'
        $r.Out | Should -Match "WOULD GRANT permission of 'Spaarke Rules Engine Field Writers' on sprk_event.sprk_engineseal"
        $r.Out | Should -Match 'WOULD CREATE environment variable definition sprk_RulesSealStartedOn'
        $r.Out | Should -Match 'WOULD CREATE environment variable definition sprk_RulesCloseFinishStartedOn'
        $global:Fake.Writes.Count | Should -Be 0
    }
}

Describe '-Verify part 1, column checks of the seal (task 405h)' {
    BeforeEach {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
    }

    It 'passes on a correct setup, with the System Administrator profile holding its own permission (must not fire)' {
        Add-FakePermission $script:SystemAdminProfileId 'System Administrator' 4 4 4
        $global:Fake.Writes.Clear()
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $r.Out | Should -Match 'Part 1, column checks: PASS'
        $r.Out | Should -Match 'Part 2, start of sealing: PASS. Recorded: 2027-01-05T09:30:15Z'
        $global:Fake.Writes.Count | Should -Be 0
    }

    It 'accepts BFF application ids passed as one comma list, in any case (pwsh -File)' {
        (Invoke-Script @{ Verify = $true; BffApplicationIds = ($script:BffApps -join ', ').ToUpperInvariant() }).Exit | Should -Be 0
        (Invoke-Script @{ Verify = $true; BffApplicationIds = $script:BffApps[0] }).Exit | Should -Be 1 -Because 'the second member is then not one of the BFF application users passed in'
    }

    It 'a profile that holds a row with no access is not a grant (must not fire)' {
        Add-FakePermission 'other' 'Another Profile' 0 0 0
        (Invoke-Script @{ Verify = $true }).Exit | Should -Be 0
    }

    It 'a share of another column is not a share of the seal (must not fire)' {
        $global:Fake.Shares.Add([pscustomobject]@{ attributeid = 'id-of-sprk_event.sprk_other' })
        (Invoke-Script @{ Verify = $true }).Exit | Should -Be 0
    }

    It 'fails in part 1 only, and names it: <Case> (must fire)' -TestCases @(
        @{ Case = 'wrong type'; Change = { $global:Fake.Attrs['sprk_event.sprk_engineseal'].Type = 'Memo' }; Says = "sprk_engineseal is 'Memo', expected String" }
        @{ Case = 'wrong length'; Change = { $global:Fake.Attrs['sprk_event.sprk_engineseal'].Max = 50 }; Says = 'sprk_engineseal has MaxLength 50, expected 100' }
        @{ Case = 'not secured'; Change = { $global:Fake.Attrs['sprk_event.sprk_engineseal'].IsSecured = $false }; Says = 'sprk_engineseal is not field-secured' }
        @{ Case = 'not audited'; Change = { $global:Fake.Attrs['sprk_event.sprk_engineseal'].IsAuditEnabled = $false }; Says = 'sprk_engineseal is not audited' }
        @{ Case = 'no grant to the writers'; Change = { $global:Fake.Permissions.Clear() }; Says = "'Spaarke Rules Engine Field Writers' has no permission on sprk_event.sprk_engineseal" }
        @{ Case = 'writers without read'; Change = { $global:Fake.Permissions[0].canread = 0 }; Says = 'read=0 create=4 update=4, expected' }
        @{ Case = 'writers without create'; Change = { $global:Fake.Permissions[0].cancreate = 0 }; Says = 'read=4 create=0 update=4, expected' }
        @{ Case = 'writers without update'; Change = { $global:Fake.Permissions[0].canupdate = 0 }; Says = 'read=4 create=4 update=0, expected' }
        @{ Case = 'another profile may read'; Change = { Add-FakePermission 'other' 'Another Profile' 4 0 0 }; Says = "profile 'Another Profile' (other) is granted" }
        @{ Case = 'another profile may update'; Change = { Add-FakePermission 'other' 'Another Profile' 0 0 4 }; Says = "profile 'Another Profile' (other) is granted" }
        @{ Case = 'a custom profile that is only named System Administrator'; Change = { Add-FakePermission 'other' 'System Administrator' 4 4 4 }; Says = "profile 'System Administrator' (other) is granted" }
        @{ Case = 'a person in the profile'; Change = { $global:Fake.UserMembers += [pscustomobject]@{ systemuserid = 'p'; fullname = 'A Person'; applicationid = $null } }; Says = "member 'p', which is not one of the BFF application users" }
        @{ Case = 'another application in the profile'; Change = { $global:Fake.UserMembers += [pscustomobject]@{ systemuserid = 'a'; fullname = 'Other App'; applicationid = '00000000-0000-0000-0000-00000000000a' } }; Says = "member 'a', which is not one of the BFF application users" }
        @{ Case = 'a team in the profile'; Change = { $global:Fake.TeamMembers = @([pscustomobject]@{ teamid = 't'; name = 'A Team' }) }; Says = "team 't' as a member" }
        @{ Case = 'a BFF application user missing from the profile'; Change = { $global:Fake.UserMembers = @($global:Fake.UserMembers[1]) }; Says = 'BFF application 5967251e-171c-46fe-a6c2-ef843c90309d is not a member' }
        @{ Case = 'no writer profile'; Change = { $global:Fake.Profiles = @() }; Says = "'Spaarke Rules Engine Field Writers': 0 found" }
        @{ Case = 'two writer profiles with the same name'; Change = { $global:Fake.Profiles += [pscustomobject]@{ fieldsecurityprofileid = 'second'; name = 'Spaarke Rules Engine Field Writers' } }; Says = "'Spaarke Rules Engine Field Writers': 2 found, expected 1" }
        @{ Case = 'the column shared on a record'; Change = { $global:Fake.Shares.Add([pscustomobject]@{ attributeid = 'id-of-sprk_event.sprk_engineseal' }) }; Says = 'sprk_event.sprk_engineseal is shared on single records (1 ' }
        @{ Case = 'shares that cannot be read'; Change = { $global:Fake.Fail['^GET principalobjectattributeaccessset'] = 'denied' }; Says = 'column checks: FAIL. ERROR' }
        @{ Case = 'no metadata id to ask for shares with'; Change = { $global:Fake.NoMetadataId = $true }; Says = 'the metadata id of sprk_event.sprk_candidatepayload could not be read' }
        @{ Case = 'permissions that cannot be read'; Change = { $global:Fake.Fail['^GET fieldpermissions'] = 'denied' }; Says = 'column checks: FAIL. ERROR' }
    ) {
        & $Change
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'Part 1, column checks: FAIL'
        $r.Out | Should -Match ([regex]::Escape($Says))
        $r.Out | Should -Not -MatchExactly 'A Person|Other App|A Team' -Because 'a member of the profile is named by its id only'
        $r.Out | Should -Match 'Part 2, start of sealing: PASS'
    }

    It 'says for which account the answer counts, whatever the answer is, and a PASS is what that account reads' {
        $condition = 'counts only when the signed-in account is a System Administrator of this environment'
        $pass = Invoke-Script @{ Verify = $true }
        $pass.Exit | Should -Be 0 -Because $pass.Out
        $pass.Out | Should -Match $condition
        $pass.Out | Should -Match 'Part 1, column checks: PASS\. .*, as the signed-in account reads them\.'
        $pass.Out | Should -Match 'Part 2, start of sealing: PASS\. .*, as the signed-in account reads it\.'
        (Invoke-Script @{ RecordSealStart = $true }).Out | Should -Match $condition
        $global:Fake.Permissions.Clear()
        (Invoke-Script @{ Verify = $true }).Out | Should -Match $condition
        (Invoke-Script @{ RecordSealStart = $true }).Out | Should -Match $condition
    }

    It 'fails when the column is missing, and does not judge the start then (must fire)' {
        $global:Fake.Attrs.Remove('sprk_event.sprk_engineseal')
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'sprk_event.sprk_engineseal does not exist'
        $r.Out | Should -Match 'Part 2, start of sealing: NOT JUDGED'
    }
}

Describe '-Verify part 2, the start of sealing (task 405h)' {
    BeforeEach {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Writes.Clear()
    }

    It 'fails while part 1 passes, and changes nothing: <Case> (must fire)' -TestCases @(
        @{ Case = 'no value'; Change = { $global:Fake.Values.Clear() }; Says = 'the start of sealing is not recorded' }
        @{ Case = 'no definition'; Change = { $global:Fake.Values.Clear(); $global:Fake.Definitions.Clear() }; Says = 'has no value and no definition' }
        @{ Case = 'a blank value'; Change = { $global:Fake.Values[0].Value = '' }; Says = 'is not a valid UTC instant' }
        @{ Case = 'text that is no date'; Change = { $global:Fake.Values[0].Value = 'yes' }; Says = 'is not a valid UTC instant' }
        @{ Case = 'a date without a time'; Change = { $global:Fake.Values[0].Value = '2027-01-05' }; Says = 'is not a valid UTC instant' }
        @{ Case = 'a time without a zone'; Change = { $global:Fake.Values[0].Value = '2027-01-05T09:30:15' }; Says = 'is not a valid UTC instant' }
        @{ Case = 'a time in another zone'; Change = { $global:Fake.Values[0].Value = '2027-01-05T09:30:15+02:00' }; Says = 'is not a valid UTC instant' }
        @{ Case = 'a day that does not exist'; Change = { $global:Fake.Values[0].Value = '2027-02-30T09:30:15Z' }; Says = 'is not a valid UTC instant' }
        @{ Case = 'two values'; Change = { $global:Fake.Values.Add([pscustomobject]@{ Id = 'v2'; DefinitionId = 'def-1'; Value = '2027-01-06T00:00:00Z'; CreatedOn = '2027-01-06T00:00:00Z'; ModifiedOn = '2027-01-06T00:00:00Z' }) }; Says = 'has 2 values, expected 1' }
        @{ Case = 'two definitions'; Change = { $global:Fake.Definitions.Add([pscustomobject]@{ environmentvariabledefinitionid = 'def-2'; schemaname = 'sprk_RulesSealStartedOn'; type = 100000000; defaultvalue = $null }) }; Says = '2 environment variable definitions are named sprk_RulesSealStartedOn' }
        @{ Case = 'a value with parts of a second'; Change = { $global:Fake.Values[0].Value = '2027-01-05T09:30:15.0Z' }; Says = 'is not a valid UTC instant' }
        @{ Case = 'a value row with another id'; Change = { $global:Fake.Values[0].Id = '00000000-0000-0000-0000-0000000000f2' }; Says = 'does not have the id -RecordSealStart gives it' }
        @{ Case = 'a row modified after it was created'; Change = { $global:Fake.Values[0].ModifiedOn = '2027-01-05T09:30:17Z' }; Says = 'was modified after it was created' }
        @{ Case = 'a row without createdon'; Change = { $global:Fake.Values[0].CreatedOn = $null }; Says = 'has no readable createdon' }
        @{ Case = 'a row without modifiedon'; Change = { $global:Fake.Values[0].ModifiedOn = $null }; Says = 'has no readable modifiedon' }
        @{ Case = 'a row with an overriddencreatedon'; Change = { $global:Fake.Values[0].OverriddenCreatedOn = '2027-01-05T09:30:16Z' }; Says = 'has an overriddencreatedon, expected none' }
        @{ Case = 'an overriddencreatedon that is not in the answer'; Change = { $global:Fake.HideOverriddenCreatedOn = $true }; Says = 'the overriddencreatedon of the value row' }
        @{ Case = 'a start one second in the future'; Change = { $global:Fake.Date = 'Tue, 05 Jan 2027 09:30:14 GMT' }; Says = 'is in the future' }
        @{ Case = 'a start 61 seconds before its row'; Change = { $global:Fake.Values[0].Value = '2027-01-05T09:29:15Z' }; Says = 'is more than one minute from the time its row was created' }
        @{ Case = 'a start 61 seconds after its row'; Change = { $global:Fake.Values[0].Value = '2027-01-05T09:31:17Z' }; Says = 'is more than one minute from the time its row was created' }
        @{ Case = 'no time of Dataverse to compare with'; Change = { $global:Fake.Date = '' }; Says = 'It could not be read' }
        @{ Case = 'a default value'; Change = { $global:Fake.Definitions[0].defaultvalue = '2027-01-05T09:30:15Z' }; Says = 'has a default value' }
        @{ Case = 'a value that cannot be read'; Change = { $global:Fake.Fail['^GET environmentvariablevalues'] = 'denied' }; Says = 'It could not be read' }
        @{ Case = 'a definition that cannot be read'; Change = { $global:Fake.Fail['^GET environmentvariabledefinitions'] = 'denied' }; Says = 'It could not be read' }
    ) {
        & $Change
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'Part 1, column checks: PASS'
        $r.Out | Should -Match 'Part 2, start of sealing: FAIL'
        $r.Out | Should -Match ([regex]::Escape($Says))
        [regex]::Matches($r.Out, 'start of sealing: FAIL').Count | Should -Be 1 -Because 'each gap has its own name and nothing else is reported'
        $global:Fake.Writes.Count | Should -Be 0

        # -RecordSealStart uses the same rule: with a start that is not valid it reports no success and changes nothing.
        if (@($global:Fake.Values).Count -gt 0) {
            $record = Invoke-Script @{ RecordSealStart = $true }
            $record.Exit | Should -Be 1
            $record.Out | Should -Not -Match 'RECORDED'
            if ($Says -ne 'It could not be read') { $record.Out | Should -Match ([regex]::Escape($Says)) }
            $global:Fake.Writes.Count | Should -Be 0
        }
    }

    It 'passes a start exactly one minute from its row, or exactly at Dataverse''s time: <Case> (must not fire)' -TestCases @(
        @{ Case = 'one minute before'; Start = '2027-01-05T09:29:16Z'; Date = 'Wed, 06 Jan 2027 12:00:00 GMT' }
        @{ Case = 'one minute after'; Start = '2027-01-05T09:31:16Z'; Date = 'Wed, 06 Jan 2027 12:00:00 GMT' }
        @{ Case = 'at the time of the read'; Start = '2027-01-05T09:30:15Z'; Date = 'Tue, 05 Jan 2027 09:30:15 GMT' }
    ) {
        $global:Fake.Values[0].Value = $Start
        $global:Fake.Date = $Date
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $r = Invoke-Script @{ RecordSealStart = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $r.Out | Should -Match "ALREADY RECORDED: sealing started on $Start"
    }

    It 'names every gap of one row, not only the first (must fire)' {
        $global:Fake.Values[0].Id = '00000000-0000-0000-0000-0000000000f2'
        $global:Fake.Values[0].ModifiedOn = '2027-01-05T10:00:00Z'
        $r = Invoke-Script @{ Verify = $true }
        [regex]::Matches($r.Out, 'start of sealing: FAIL').Count | Should -Be 2
    }
}

Describe '-RecordSealStart records the start once per environment (task 405h)' {
    BeforeEach {
        New-Fake -NoStart
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Writes.Clear()
        $global:Fake.Date = 'Tue, 05 Jan 2027 09:30:15 GMT'
    }

    It '-Apply creates the two definitions in the solution, with no default and no value' {
        New-Fake -NoStart
        $null = Invoke-Script @{ Apply = $true }
        @($global:Fake.Writes | Where-Object { $_ -like 'definition *' }) | Should -Be @('definition sprk_RulesSealStartedOn solution=SpaarkeMaster', 'definition sprk_RulesCloseFinishStartedOn solution=SpaarkeMaster')
        $global:Fake.Definitions.Count | Should -Be 2
        foreach ($definition in $global:Fake.Definitions) {
            $definition.type | Should -Be 100000000
            $definition.defaultvalue | Should -BeNullOrEmpty
        }
        $global:Fake.Values.Count | Should -Be 0
    }

    It 'runs when the missing start is the only thing -Verify reports, writes the time of Dataverse''s answer, and -Verify then passes in full' {
        $before = Invoke-Script @{ Verify = $true }
        $before.Exit | Should -Be 1
        $before.Out | Should -Match 'Part 1, column checks: PASS'
        $r = Invoke-Script @{ RecordSealStart = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $r.Out | Should -Match 'RECORDED: sealing started on 2027-01-05T09:30:15Z'
        @($global:Fake.Writes) | Should -Be @('value 2027-01-05T09:30:15Z solution=') -Because 'one write, and the value is never put in a solution'
        Should -Invoke Invoke-WebRequest -Times 1 -Exactly -ParameterFilter { "$Uri" -like '*/api/data/v9.2/WhoAmI' }
        (Invoke-Script @{ Verify = $true }).Exit | Should -Be 0
    }

    It 'a second run keeps the first time, also after a rollback and a redeploy' {
        $null = Invoke-Script @{ RecordSealStart = $true }
        $global:Fake.Date = 'Fri, 05 Mar 2027 12:00:00 GMT'
        $global:Fake.Writes.Clear()
        # A redeploy runs the schema script again; neither it nor a rollback of the build touches the value.
        (Invoke-Script @{ Apply = $true }).Exit | Should -Be 0
        $r = Invoke-Script @{ RecordSealStart = $true }
        $r.Exit | Should -Be 0
        $r.Out | Should -Match 'ALREADY RECORDED: sealing started on 2027-01-05T09:30:15Z'
        $global:Fake.Writes.Count | Should -Be 0
        @($global:Fake.Values | ForEach-Object { $_.Value }) | Should -Be @($script:FirstStart)
    }

    It 'is refused until the column checks pass, and writes nothing (must fire)' {
        $global:Fake.Permissions.Clear()
        $global:Fake.Calls.Clear()
        $r = Invoke-Script @{ RecordSealStart = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'REFUSED'
        $r.Out | Should -Match 'has no permission on sprk_event.sprk_engineseal'
        $global:Fake.Writes.Count | Should -Be 0
        @($global:Fake.Calls | Where-Object { $_ -match 'WhoAmI|environmentvariablevalues' }).Count | Should -Be 0
    }

    It 'is refused when the column does not exist or the checks cannot be read (must fire)' {
        $global:Fake.Fail['^GET fieldsecurityprofiles'] = 'denied'
        (Invoke-Script @{ RecordSealStart = $true }).Exit | Should -Be 1
        $global:Fake.Fail.Clear()
        $global:Fake.Attrs.Remove('sprk_event.sprk_engineseal')
        (Invoke-Script @{ RecordSealStart = $true }).Exit | Should -Be 1
        $global:Fake.Writes.Count | Should -Be 0
    }

    It 'writes nothing while the definition is not as required and there is no value row: <Case> (must fire)' -TestCases @(
        @{ Case = 'a default value'; Change = { $global:Fake.Definitions[0].defaultvalue = '2027-01-05T09:30:15Z' }; Says = 'has a default value' }
        @{ Case = 'another type'; Change = { $global:Fake.Definitions[0].type = 100000001 }; Says = 'has type 100000001' }
        @{ Case = 'two definitions'; Change = { $global:Fake.Definitions.Add([pscustomobject]@{ environmentvariabledefinitionid = 'def-2'; schemaname = 'sprk_RulesSealStartedOn'; type = 100000000; defaultvalue = $null }) }; Says = '2 environment variable definitions' }
    ) {
        & $Change
        $r = Invoke-Script @{ RecordSealStart = $true }
        $r.Exit | Should -Be 1
        @($global:Fake.Calls | Where-Object { $_ -eq 'POST environmentvariablevalues' }).Count | Should -Be 0
        $r.Out | Should -Match ([regex]::Escape($Says))
        $r.Out | Should -Match 'Nothing was written'
    }

    It 'never replaces a value that is there but not valid (must fire)' {
        $global:Fake.Values.Add([pscustomobject]@{ Id = 'typed'; DefinitionId = 'def-1'; Value = 'yes'; CreatedOn = '2027-01-01T00:00:00Z'; ModifiedOn = '2027-01-01T00:00:00Z' })
        $r = Invoke-Script @{ RecordSealStart = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'never replaces or deletes a value'
        $global:Fake.Writes.Count | Should -Be 0
        $global:Fake.Values[0].Value | Should -Be 'yes'
    }

    It 'reports no success for its own write when the stored start is not valid, and does not replace it (must fire)' {
        $global:Fake.RowCreatedOn = '2027-01-05T09:31:16Z'
        $r = Invoke-Script @{ RecordSealStart = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Not -Match 'RECORDED'
        $r.Out | Should -Match 'is more than one minute from the time its row was created'
        $r.Out | Should -Not -Match 'Nothing was written'
        $global:Fake.Writes.Count | Should -Be 1
        $global:Fake.Values.Count | Should -Be 1
    }

    It 'sends the create once: a failed one is reported, not repeated later with an old time, and a re-run records the time of then (must fire)' {
        $global:Fake.Fail['^POST environmentvariablevalues$'] = 'try again later'
        $r = Invoke-Script @{ RecordSealStart = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'try again later'
        @($global:Fake.Calls | Where-Object { $_ -eq 'POST environmentvariablevalues' }).Count | Should -Be 1
        $global:Fake.Values.Count | Should -Be 0
        $global:Fake.Fail.Clear()
        $global:Fake.Date = 'Tue, 05 Jan 2027 09:50:00 GMT'
        $global:Fake.RowCreatedOn = '2027-01-05T09:50:01Z'
        (Invoke-Script @{ RecordSealStart = $true }).Out | Should -Match 'RECORDED: sealing started on 2027-01-05T09:50:00Z'
    }

    It 'two runs at once record one time: the refused one reports the stored time' {
        $global:Fake.OtherRunRecords = '2027-01-05T09:30:10Z'
        $r = Invoke-Script @{ RecordSealStart = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $r.Out | Should -Match 'ALREADY RECORDED: sealing started on 2027-01-05T09:30:10Z'
        $global:Fake.Values.Count | Should -Be 1
    }

    It 'writes nothing when Dataverse gives no readable time, or its current values cannot be read (must fire)' {
        $global:Fake.Date = ''
        $r = Invoke-Script @{ RecordSealStart = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'no readable Date header'
        $global:Fake.Date = 'Tue, 05 Jan 2027 09:30:15 GMT'
        $global:Fake.Fail['^GET environmentvariablevalues'] = 'denied'
        (Invoke-Script @{ RecordSealStart = $true }).Exit | Should -Be 1
        $global:Fake.Writes.Count | Should -Be 0
    }

    It 'needs the definition, which -Apply creates (must fire)' {
        $global:Fake.Definitions.Clear()
        $r = Invoke-Script @{ RecordSealStart = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'Run -Apply first'
        $global:Fake.Writes.Count | Should -Be 0
    }
}

Describe 'the start of finishing closes (task 405as)' {
    BeforeEach {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Writes.Clear()
        $global:Fake.Date = 'Tue, 05 Jan 2027 09:30:15 GMT'
        $script:CloseStartValueId = '405a5c10-0000-4000-8000-000000000001'
        function Add-CloseStart([string]$Id = $script:CloseStartValueId, [string]$ModifiedOn = '2027-01-05T09:30:16Z') {
            $global:Fake.Values.Add([pscustomobject]@{ Id = $Id; DefinitionId = 'def-close'; Value = $script:FirstStart; CreatedOn = '2027-01-05T09:30:16Z'; ModifiedOn = $ModifiedOn; OverriddenCreatedOn = $null })
        }
    }

    It '-PlanOnly names both definitions' {
        $r = Invoke-Script @{ PlanOnly = $true }
        $r.Out | Should -Match 'environment variable definition sprk_RulesSealStartedOn'
        $r.Out | Should -Match 'environment variable definition sprk_RulesCloseFinishStartedOn'
    }

    It '-Verify reads NOT RECORDED while there is none, with or without the definition, and still passes (must not fire)' {
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $r.Out | Should -Match 'Part 4, start of finishing closes: NOT RECORDED'
        $null = $global:Fake.Definitions.Remove(($global:Fake.Definitions | Where-Object { $_.schemaname -eq 'sprk_RulesCloseFinishStartedOn' }))
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $r.Out | Should -Match 'Part 4, start of finishing closes: NOT RECORDED\. .*no value and no definition'
        $global:Fake.Writes.Count | Should -Be 0
    }

    It 'writes the time of Dataverse''s answer once, in a value row of its own, and -Verify then reports it; a second run keeps it' {
        $r = Invoke-Script @{ RecordCloseFinishStart = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $r.Out | Should -Match 'RECORDED: finishing closes started on 2027-01-05T09:30:15Z'
        @($global:Fake.Writes) | Should -Be @('value 2027-01-05T09:30:15Z solution=') -Because 'one write, and the value is never put in a solution'
        $row = @($global:Fake.Values | Where-Object { $_.DefinitionId -eq 'def-close' })
        $row.Count | Should -Be 1
        $row[0].Id | Should -Be $script:CloseStartValueId
        $verify = Invoke-Script @{ Verify = $true }
        $verify.Exit | Should -Be 0 -Because $verify.Out
        $verify.Out | Should -Match 'Part 4, start of finishing closes: PASS\. Recorded: 2027-01-05T09:30:15Z'

        $global:Fake.Date = 'Fri, 05 Mar 2027 12:00:00 GMT'
        $global:Fake.Writes.Clear()
        (Invoke-Script @{ RecordCloseFinishStart = $true }).Out | Should -Match 'ALREADY RECORDED: finishing closes started on 2027-01-05T09:30:15Z'
        $global:Fake.Writes.Count | Should -Be 0
    }

    It 'the two starts are apart: recording one leaves the other as it is' {
        New-Fake -NoStart
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Date = 'Tue, 05 Jan 2027 09:30:15 GMT'
        (Invoke-Script @{ RecordCloseFinishStart = $true }).Exit | Should -Be 0
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'Part 2, start of sealing: FAIL\. the start of sealing is not recorded'
        $r.Out | Should -Match 'Part 4, start of finishing closes: PASS'
    }

    It '-Verify fails for a start that is not valid, and the record switch does not replace it: <Case> (must fire)' -TestCases @(
        @{ Case = 'another id'; Change = { Add-CloseStart -Id '405b5ea1-0000-4000-8000-000000000001' }; Says = 'does not have the id -RecordCloseFinishStart gives it' }
        @{ Case = 'modified'; Change = { Add-CloseStart -ModifiedOn '2027-01-05T10:00:00Z' }; Says = 'the value row of sprk_RulesCloseFinishStartedOn was modified after it was created' }
        @{ Case = 'two values'; Change = { Add-CloseStart; Add-CloseStart -Id 'v2' }; Says = 'sprk_RulesCloseFinishStartedOn has 2 values, expected 1' }
    ) {
        & $Change
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'Part 2, start of sealing: PASS'
        $r.Out | Should -Match 'Part 4, start of finishing closes: FAIL'
        $r.Out | Should -Match ([regex]::Escape($Says))
        $record = Invoke-Script @{ RecordCloseFinishStart = $true }
        $record.Exit | Should -Be 1
        $record.Out | Should -Match 'never replaces or deletes a value'
        $global:Fake.Writes.Count | Should -Be 0
    }

    It '-Verify fails when the definition has a default value or the value cannot be read (must fire)' {
        $global:Fake.Definitions[1].defaultvalue = '2027-01-05T09:30:15Z'
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'Part 4, start of finishing closes: FAIL\. environment variable sprk_RulesCloseFinishStartedOn has a default value'
        $global:Fake.Definitions[1].defaultvalue = $null
        $global:Fake.Fail['^GET environmentvariablevalues.*def-close'] = 'denied'
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'Part 4, start of finishing closes: FAIL\. It could not be read'
    }

    It 'is refused until the column checks pass, and writes nothing (must fire)' {
        $global:Fake.Permissions.Clear()
        $r = Invoke-Script @{ RecordCloseFinishStart = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'REFUSED: the start of finishing closes is recorded only when the column checks pass'
        $global:Fake.Writes.Count | Should -Be 0
    }
}

Describe '-SecureChangingValues: a part of its own, off by default (task 405h slice 6)' {
    BeforeAll {
        $script:Five = [ordered]@{ sprk_runid = 'String'; sprk_fieldprovenance = 'Memo'; sprk_completionoutcome = 'Picklist'; sprk_confidenceband = 'Picklist'; sprk_confirmationstate = 'Picklist' }
        $script:ListingSets = '^GET (https://fake/)?(savedqueries|userqueries|systemforms|savedqueryvisualizations|userqueryvisualizations|workflows)\?'
        $script:NotApplied = 'Part 3, field security of the five changing values: NOT APPLIED\. Not applied yet: '
        function Get-SecuredFive { return @($script:Five.Keys | Where-Object { $global:Fake.Attrs["sprk_event.$_"].IsSecured }) }
        function Add-FakeUse([string]$Set, [hashtable]$Row) { $global:Fake.Uses.Add(@{ Set = $Set; Row = [pscustomobject]$Row }) }
        # One of each kind on sprk_event, each naming another of the five.
        function Add-EveryUse {
            Add-FakeUse 'savedqueries' @{ savedqueryid = 'v1'; name = 'By run'; returnedtypecode = 'sprk_event'; fetchxml = '<attribute name="sprk_runid"/>'; layoutxml = '<grid/>' }
            Add-FakeUse 'savedqueries' @{ savedqueryid = 'v2'; name = 'By outcome'; returnedtypecode = 'sprk_event'; fetchxml = '<fetch/>'; layoutxml = '<cell name="sprk_completionoutcome"/>' }
            Add-FakeUse 'userqueries' @{ userqueryid = 'p1'; name = 'Mine'; returnedtypecode = 'sprk_event'; fetchxml = '<condition attribute="sprk_confirmationstate"/>'; layoutxml = '<grid/>' }
            Add-FakeUse 'systemforms' @{ formid = 'f1'; name = 'Review'; objecttypecode = 'sprk_event'; formxml = '<control datafieldname="sprk_confidenceband"/>' }
            Add-FakeUse 'savedqueryvisualizations' @{ savedqueryvisualizationid = 'c1'; name = 'Bands'; primaryentitytypecode = 'sprk_event'; datadescription = '<attribute name="sprk_confidenceband"/>'; presentationdescription = '<Chart/>' }
            Add-FakeUse 'userqueryvisualizations' @{ userqueryvisualizationid = 'c2'; name = 'My chart'; primaryentitytypecode = 'sprk_event'; datadescription = '<x/>'; presentationdescription = '<y name="sprk_fieldprovenance"/>' }
            Add-FakeUse 'workflows' @{ workflowid = 'w1'; name = 'Notify'; primaryentity = 'none'; type = 1; clientdata = '{"entityName":"sprk_events","$select":"sprk_confirmationstate"}'; xaml = $null }
            Add-FakeUse 'workflows' @{ workflowid = 'w2'; name = 'A running copy'; primaryentity = 'sprk_event'; type = 2; clientdata = $null; xaml = 'sprk_runid' }
        }
    }
    BeforeEach {
        Mock Start-Sleep {}
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Writes.Clear(); $global:Fake.Calls.Clear(); $global:Fake.Publishes.Clear()
    }

    Context 'the run without the switch' {
        It '-Apply and -WhatIf secure and grant none of the five, send no PUT and read no listing (must not fire)' {
            foreach ($mode in 'Apply', 'WhatIf') {
                New-Fake -NoStart
                $r = Invoke-Script @{ $mode = $true }
                $r.Exit | Should -Be 0 -Because $r.Out
                @($global:Fake.Calls | Where-Object { $_ -match $script:ListingSets -or $_ -like 'PUT *' }) | Should -BeNullOrEmpty
                @($global:Fake.Permissions | Where-Object { $_.Column -notin 'sprk_engineseal', 'sprk_candidatepayload', 'sprk_candidatefinished' }) | Should -BeNullOrEmpty
                Get-SecuredFive | Should -BeNullOrEmpty
                $r.Out | Should -Not -Match 'What names'
            }
        }
        It 'the plan says that the part is not in it, and the plan of the part holds only the part' {
            $global:Fake.Calls.Clear()
            (Invoke-Script @{ PlanOnly = $true }).Out | Should -Match 'not in this plan: field security of sprk_runid, .*add -SecureChangingValues'
            $plan = Invoke-Script @{ PlanOnly = $true; SecureChangingValues = $true }
            $plan.Exit | Should -Be 0
            foreach ($c in $script:Five.Keys) { $plan.Out | Should -Match "$c\s+field-secured, then 'Spaarke Rules Engine Field Writers' read=4 create=4 update=4" }
            $plan.Out | Should -Match 'saved views, personal views, forms, charts, personal charts, flows and processes'
            $plan.Out | Should -Not -Match 'sprk_engineseal|sprk_rulekey|alternate key'
            $global:Fake.Calls.Count | Should -Be 0
        }
        It 'the switch is not a mode of its own and never goes with -RecordSealStart (must fire)' {
            { & $script:ScriptPath -SecureChangingValues } | Should -Throw '*Choose a mode*'
            { & $script:ScriptPath -RecordSealStart -SecureChangingValues } | Should -Throw '*never with -RecordSealStart*'
        }
    }

    Context '-Apply -SecureChangingValues' {
        It 'secures and grants exactly the five, one after the other, and publishes sprk_event only (must fire)' {
            $r = Invoke-Script @{ Apply = $true; SecureChangingValues = $true }
            $r.Exit | Should -Be 0 -Because $r.Out
            @($global:Fake.Writes) | Should -Be @($script:Five.Keys | ForEach-Object { "secured sprk_event.$_=True"; "permission sprk_event.$_ $($script:WriterId) r=4 c=4 u=4" })
            $global:Fake.Publishes | Should -Be @('<importexportxml><entities><entity>sprk_event</entity></entities></importexportxml>')
            foreach ($c in $script:Five.Keys) { $global:Fake.Attrs["sprk_event.$c"].Type | Should -Be $script:Five[$c] }
        }
        It 'reads the whole listing before its first write (must fire)' {
            $null = Invoke-Script @{ Apply = $true; SecureChangingValues = $true }
            $calls = @($global:Fake.Calls)
            $firstWrite = [array]::FindIndex([string[]]$calls, [Predicate[string]] { param($c) $c -notlike 'GET *' })
            $lastListing = [array]::FindLastIndex([string[]]$calls, [Predicate[string]] { param($c) $c -match $script:ListingSets })
            $lastListing | Should -BeGreaterThan 0
            $firstWrite | Should -BeGreaterThan $lastListing
            @($calls | Where-Object { $_ -match $script:ListingSets }).Count | Should -BeGreaterOrEqual 6
        }
        It 'does nothing of the other parts: a missing column of the plan stays missing (must not fire)' {
            $global:Fake.Attrs.Remove('sprk_event.sprk_rulekey')
            (Invoke-Script @{ Apply = $true; SecureChangingValues = $true }).Exit | Should -Be 0
            $global:Fake.Attrs.ContainsKey('sprk_event.sprk_rulekey') | Should -BeFalse
        }
        It 'a second run changes nothing and says so' {
            $null = Invoke-Script @{ Apply = $true; SecureChangingValues = $true }
            $global:Fake.Writes.Clear()
            $r = Invoke-Script @{ Apply = $true; SecureChangingValues = $true }
            $r.Exit | Should -Be 0
            $global:Fake.Writes.Count | Should -Be 0
            $r.Out | Should -Match 'created : 0'
            $r.Out | Should -Match 'changed : 0'
            $r.Out | Should -Match 'skipped : 10'
        }
        It 'a choice that is refused without its options is sent once more with them' {
            $global:Fake.ChoiceNeedsOptions = $true
            $r = Invoke-Script @{ Apply = $true; SecureChangingValues = $true }
            $r.Exit | Should -Be 0 -Because $r.Out
            (Get-SecuredFive).Count | Should -Be 5
            @($global:Fake.Calls | Where-Object { $_ -like 'PUT *' }).Count | Should -Be 8 -Because 'the three choices are sent twice, the two text columns once'
        }
        It 'the default -Apply still works after it, and changes nothing' {
            $null = Invoke-Script @{ Apply = $true; SecureChangingValues = $true }
            $global:Fake.Writes.Clear()
            (Invoke-Script @{ Apply = $true }).Exit | Should -Be 0
            $global:Fake.Writes.Count | Should -Be 0
            (Get-SecuredFive).Count | Should -Be 5
        }
    }

    Context 'refusals before the first write' {
        It '<Case> stops with exit 2 and writes nothing (must fire)' -TestCases @(
            @{ Case = 'the last column does not exist'; Change = { $global:Fake.Attrs.Remove('sprk_event.sprk_confidenceband') }; Says = 'sprk_event.sprk_confidenceband does not exist' }
            @{ Case = 'a column of another type'; Change = { $global:Fake.Attrs['sprk_event.sprk_runid'].Type = 'Integer' }; Says = "sprk_event.sprk_runid is 'Integer', expected String" }
            @{ Case = 'a column that cannot be secured for read'; Change = { $global:Fake.Attrs['sprk_event.sprk_confidenceband'].CannotSecure = 'Read' }; Says = 'sprk_event.sprk_confidenceband cannot be field-secured' }
            @{ Case = 'a column that cannot be secured for create'; Change = { $global:Fake.Attrs['sprk_event.sprk_confidenceband'].CannotSecure = 'Create' }; Says = 'sprk_event.sprk_confidenceband cannot be field-secured' }
            @{ Case = 'a column that cannot be secured for update'; Change = { $global:Fake.Attrs['sprk_event.sprk_confidenceband'].CannotSecure = 'Update' }; Says = 'sprk_event.sprk_confidenceband cannot be field-secured' }
            @{ Case = 'no writer profile'; Change = { $global:Fake.Profiles = @() }; Says = '0 found, expected 1' }
            @{ Case = 'a member that is not a BFF application user'; Change = { $global:Fake.UserMembers += [pscustomobject]@{ systemuserid = 'p'; fullname = 'A Person'; applicationid = $null } }; Says = "member 'p', which is not one" }
            @{ Case = 'another profile with a permission'; Change = { Add-FakePermission 'other' 'Another Profile' 4 0 0 'sprk_confidenceband' }; Says = "profile 'Another Profile'" }
            @{ Case = 'an incomplete permission of the writers'; Change = { Add-FakePermission $script:WriterId 'Spaarke Rules Engine Field Writers' 4 0 4 'sprk_confidenceband' }; Says = 'read=4 create=0 update=4, expected' }
            @{ Case = 'a column shared on a record'; Change = { $global:Fake.Shares.Add([pscustomobject]@{ attributeid = 'id-of-sprk_event.sprk_confidenceband' }) }; Says = 'sprk_event.sprk_confidenceband is shared on single records' }
        ) {
            & $Change
            foreach ($mode in 'WhatIf', 'Apply') {
                $r = Invoke-Script @{ $mode = $true; SecureChangingValues = $true }
                $r.Exit | Should -Be 2 -Because "$mode : $($r.Out)"
                $r.Out | Should -Match ([regex]::Escape($Says))
                $r.Out | Should -Not -MatchExactly 'A Person'
                $global:Fake.Writes.Count | Should -Be 0
                @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }) | Should -BeNullOrEmpty
            }
        }
        It 'a listing that cannot be read is never reported as empty: <Case> stops with exit 1 and writes nothing (must fire)' -TestCases @(
            @{ Case = 'saved views refused'; Change = { $global:Fake.Fail['^GET savedqueries\?'] = 'denied' }; Says = 'the saved views could not be read' }
            @{ Case = 'personal views refused'; Change = { $global:Fake.Fail['^GET userqueries\?'] = 'denied' }; Says = 'the personal views could not be read' }
            @{ Case = 'forms refused'; Change = { $global:Fake.Fail['^GET systemforms\?'] = 'denied' }; Says = 'the forms could not be read' }
            @{ Case = 'charts refused'; Change = { $global:Fake.Fail['^GET savedqueryvisualizations\?'] = 'denied' }; Says = 'the charts could not be read' }
            @{ Case = 'personal charts refused'; Change = { $global:Fake.Fail['^GET userqueryvisualizations\?'] = 'denied' }; Says = 'the personal charts could not be read' }
            @{ Case = 'flows refused'; Change = { $global:Fake.Fail['^GET workflows\?'] = 'denied' }; Says = 'the flows and processes could not be read' }
            @{ Case = 'an answer with no list in it'; Change = { $global:Fake.NoList = 'workflows' }; Says = 'the flows and processes could not be read: the answer to workflows' }
            @{ Case = 'a second page refused'; Change = { Add-EveryUse; $global:Fake.Fail['^GET https://fake/savedqueries'] = 'denied' }; Says = 'the saved views could not be read' }
            @{ Case = 'no saved view of sprk_event in the answer'; Change = { $global:Fake.Uses.RemoveAt(0) }; Says = 'no saved view of sprk_event was in the answer' }
            @{ Case = 'no form of sprk_event in the answer'; Change = { $global:Fake.Uses.RemoveAt(1) }; Says = 'no form of sprk_event was in the answer' }
            @{ Case = 'flows without any definition'; Change = { Add-FakeUse 'workflows' @{ workflowid = 'w9'; name = 'Hidden'; primaryentity = 'none'; type = 1; clientdata = $null; xaml = $null } }; Says = '1 flow or process(s) were in the answer, none with its definition' }
        ) {
            & $Change
            foreach ($mode in 'WhatIf', 'Apply') {
                $r = Invoke-Script @{ $mode = $true; SecureChangingValues = $true }
                $r.Exit | Should -Be 1 -Because "$mode : $($r.Out)"
                $r.Out | Should -Match 'THE LIST COULD NOT BE READ'
                $r.Out | Should -Match ([regex]::Escape($Says))
                $r.Out | Should -Not -Match 'NAMED BY'
                $global:Fake.Writes.Count | Should -Be 0
                Get-SecuredFive | Should -BeNullOrEmpty
            }
        }
    }

    Context 'the listing (-WhatIf -SecureChangingValues)' {
        It 'names every definition that holds one of the five, over all pages, then what it would do, and writes nothing (must fire)' {
            Add-EveryUse
            $r = Invoke-Script @{ WhatIf = $true; SecureChangingValues = $true }
            $r.Exit | Should -Be 0 -Because $r.Out
            $r.Out | Should -Match 'NAMED BY 7\.'
            foreach ($line in "saved view 'By run' (v1) on sprk_event: sprk_runid", "saved view 'By outcome' (v2) on sprk_event: sprk_completionoutcome",
                "personal view 'Mine' (p1) on sprk_event: sprk_confirmationstate", "form 'Review' (f1) on sprk_event: sprk_confidenceband",
                "chart 'Bands' (c1) on sprk_event: sprk_confidenceband", "personal chart 'My chart' (c2) on sprk_event: sprk_fieldprovenance",
                "flow or process 'Notify' (w1) on none: sprk_confirmationstate") { $r.Out | Should -Match ([regex]::Escape($line)) }
            $r.Out | Should -Match 'read: saved view 3, personal view 1, form 2, chart 1, personal chart 1, flow or process 1'
            $r.Out | Should -Not -Match 'All Events|A running copy'
            $r.Out | Should -Match 'counts only when the signed-in account is a System Administrator'
            foreach ($c in $script:Five.Keys) { $r.Out | Should -Match "WOULD SET sprk_event.$c field-secured"; $r.Out | Should -Match "WOULD GRANT permission of 'Spaarke Rules Engine Field Writers' on sprk_event.$c " }
            @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }) | Should -BeNullOrEmpty
        }
        It 'says that nothing names them only after it read definitions of sprk_event (must not fire)' {
            $r = Invoke-Script @{ WhatIf = $true; SecureChangingValues = $true }
            $r.Exit | Should -Be 0
            $r.Out | Should -Match 'NAMED BY: none of the definitions read'
            $r.Out | Should -Match 'read: saved view 1, personal view 0, form 1'
        }
        It 'a same-named column of another table is set apart, a longer name of another column is not one of the five, and a missing definition is named' {
            Add-FakeUse 'savedqueries' @{ savedqueryid = 'v5'; name = 'Jobs'; returnedtypecode = 'sprk_other'; fetchxml = '<attribute name="sprk_runid"/>'; layoutxml = '<grid/>' }
            Add-FakeUse 'savedqueries' @{ savedqueryid = 'v6'; name = 'Types'; returnedtypecode = 'sprk_eventtype_ref'; fetchxml = '<attribute name="sprk_completionoutcomes"/>'; layoutxml = '<grid/>' }
            Add-FakeUse 'savedqueries' @{ savedqueryid = 'v7'; name = 'Joined'; returnedtypecode = 'sprk_other'; fetchxml = '<link-entity name="sprk_event"><attribute name="sprk_runid"/></link-entity>'; layoutxml = '<grid/>' }
            Add-FakeUse 'savedqueries' @{ savedqueryid = 'v8'; name = 'Hidden'; returnedtypecode = 'sprk_event'; fetchxml = $null; layoutxml = $null }
            Add-FakeUse 'savedqueries' @{ savedqueryid = 'v9'; name = 'By label'; returnedtypecode = 'sprk_event'; fetchxml = '<fetch/>'; layoutxml = '<cell name="sprk_confidencebandname"/>' }
            $r = Invoke-Script @{ WhatIf = $true; SecureChangingValues = $true }
            $r.Exit | Should -Be 0 -Because $r.Out
            $r.Out | Should -Match 'NAMED BY 2\.'
            $r.Out | Should -Match "(?s)NAMED BY 2.*'Joined' \(v7\).*'By label' \(v9\).*The same column name, without sprk_event in the definition \(1\).*'Jobs' \(v5\).*No definition in the answer, to be checked by hand \(1\).*'Hidden' \(v8\)"
            $r.Out | Should -Not -Match "'Types'"
        }
    }

    Context 'a failure while it applies' {
        It 'a refused grant sets that column back, publishes it, and leaves the finished ones done; a re-run does the rest (must fire)' {
            # The first is done already; the grant of the next one is refused once.
            $global:Fake.Attrs['sprk_event.sprk_runid'].IsSecured = $true
            Add-FakePermission $script:WriterId 'Spaarke Rules Engine Field Writers' 4 4 4 'sprk_runid'
            $global:Fake.GrantRefusals = 1
            $global:Fake.GrantRefusal = '0x80040220: refused'
            $r = Invoke-Script @{ Apply = $true; SecureChangingValues = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match 'the grant of sprk_event.sprk_fieldprovenance failed: .*0x80040220'
            $r.Out | Should -Match 'SET BACK sprk_event.sprk_fieldprovenance as it was before this run'
            $r.Out | Should -Not -Match 'RECOVERY REQUIRED|on purpose'
            Get-SecuredFive | Should -Be @('sprk_runid') -Because 'this run did not secure that one, so it does not set it back'
            @($global:Fake.Writes) | Should -Be @('secured sprk_event.sprk_fieldprovenance=True', 'secured sprk_event.sprk_fieldprovenance=False')
            $global:Fake.Publishes.Count | Should -Be 1
            $again = Invoke-Script @{ Apply = $true; SecureChangingValues = $true }
            $again.Exit | Should -Be 0 -Because $again.Out
            (Get-SecuredFive).Count | Should -Be 5
            $global:Fake.Permissions.Count | Should -Be 8 -Because 'the payload, the finished column, the seal and the five, each once'
        }
        It 'a column secured before the run is not set back when its grant is refused (must not fire)' {
            $global:Fake.Attrs['sprk_event.sprk_runid'].IsSecured = $true
            $global:Fake.Fail['^POST fieldpermissions$'] = '0x80040220: refused'
            (Invoke-Script @{ Apply = $true; SecureChangingValues = $true }).Exit | Should -Be 1
            Get-SecuredFive | Should -Be @('sprk_runid')
            $global:Fake.Writes.Count | Should -Be 0
        }
        It 'says that recovery is required when the column cannot be set back (must fire)' {
            $global:Fake.Fail['^POST fieldpermissions$'] = '0x80040220: refused'
            $global:Fake.SetBackFails = $true
            $r = Invoke-Script @{ Apply = $true; SecureChangingValues = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match 'RECOVERY REQUIRED: sprk_event.sprk_runid could not be set back as it was \(.*set back refused'
            $r.Out | Should -Not -MatchExactly 'SET BACK '
            # What it says to do then works.
            $global:Fake.Fail.Clear()
            (Invoke-Script @{ Apply = $true; SecureChangingValues = $true }).Exit | Should -Be 0
            (Invoke-Script @{ Verify = $true; SecureChangingValues = $true }).Exit | Should -Be 0
        }
        It 'a refused securing stops with exit 1, grants nothing and leaves the column as it was (must fire)' {
            $global:Fake.Fail["^PUT .*'sprk_runid'"] = 'refused'
            $r = Invoke-Script @{ Apply = $true; SecureChangingValues = $true }
            $r.Exit | Should -Be 1
            Get-SecuredFive | Should -BeNullOrEmpty
            @($global:Fake.Writes) | Should -BeNullOrEmpty
        }
        It 'stops with exit 2 and grants nothing when the column does not read as secured afterwards (must fire)' {
            $global:Fake.SecureIgnored = $true
            $r = Invoke-Script @{ Apply = $true; SecureChangingValues = $true }
            $r.Exit | Should -Be 2
            $r.Out | Should -Match 'sprk_event.sprk_runid was set to field-secured but does not read as field-secured'
            @($global:Fake.Writes | Where-Object { $_ -like 'permission *' }) | Should -BeNullOrEmpty
        }
    }

    Context '-Verify part 3' {
        It 'none applied: says so, names the five, and only fails when the part is asked for' {
            $r = Invoke-Script @{ Verify = $true }
            $r.Exit | Should -Be 0 -Because 'the start of sealing is recorded before this step'
            $r.Out | Should -Match $script:NotApplied
            foreach ($c in $script:Five.Keys) { $r.Out | Should -Match "Not applied yet: .*$c" }
            $asked = Invoke-Script @{ Verify = $true; SecureChangingValues = $true }
            $asked.Exit | Should -Be 1
            $asked.Out | Should -Match 'Part 3, .*: FAIL\. NOT APPLIED'
            @($global:Fake.Calls | Where-Object { $_ -match $script:ListingSets -or $_ -notlike 'GET *' }) | Should -BeNullOrEmpty
        }
        It 'all applied: passes with and without the switch (must not fire)' {
            $null = Invoke-Script @{ Apply = $true; SecureChangingValues = $true }
            foreach ($a in @{ Verify = $true }, @{ Verify = $true; SecureChangingValues = $true }) {
                $r = Invoke-Script $a
                $r.Exit | Should -Be 0 -Because $r.Out
                $r.Out | Should -Match 'Part 3, field security of the five changing values: PASS\. Applied: sprk_runid, .*, as the signed-in account reads them\.'
            }
        }
        It 'fails in part 3 only, and says which is applied and which is not: <Case> (must fire)' -TestCases @(
            @{ Case = 'one not secured'; Change = { $global:Fake.Attrs['sprk_event.sprk_confidenceband'].IsSecured = $false }; Says = 'sprk_confidenceband is not field-secured' }
            @{ Case = 'one not granted'; Change = { $global:Fake.Permissions.RemoveAll({ param($p) $p.Column -eq 'sprk_confidenceband' }) }; Says = 'has no permission on sprk_event.sprk_confidenceband' }
            @{ Case = 'one granted in part'; Change = { ($global:Fake.Permissions | Where-Object { $_.Column -eq 'sprk_confidenceband' }).canupdate = 0 }; Says = 'read=4 create=4 update=0, expected' }
            @{ Case = 'one granted to another profile'; Change = { Add-FakePermission 'other' 'Another Profile' 4 0 0 'sprk_confidenceband' }; Says = "profile 'Another Profile' (other) is granted" }
            @{ Case = 'one shared on a record'; Change = { $global:Fake.Shares.Add([pscustomobject]@{ attributeid = 'id-of-sprk_event.sprk_confidenceband' }) }; Says = 'sprk_event.sprk_confidenceband is shared on single records' }
        ) {
            $null = Invoke-Script @{ Apply = $true; SecureChangingValues = $true }
            & $Change
            $r = Invoke-Script @{ Verify = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match 'Part 1, column checks: PASS'
            $r.Out | Should -Match 'Part 2, start of sealing: PASS'
            $r.Out | Should -Match 'Part 3, .*: FAIL\. As required: (sprk_[a-z]+(, )?){4}\. Not as required: sprk_confidenceband\.'
            $r.Out | Should -Match ([regex]::Escape($Says))
        }
        It 'a missing column fails part 1 and is named as to be resolved before the step (must fire)' {
            $global:Fake.Attrs.Remove('sprk_event.sprk_runid')
            $r = Invoke-Script @{ Verify = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match $script:NotApplied
            $r.Out | Should -Match 'to be resolved before that step: sprk_event.sprk_runid does not exist'
        }
        It 'a failed read is a failure of part 3, never "not applied" (must fire)' {
            $global:Fake.Fail["^GET fieldpermissions.*'sprk_runid'"] = 'denied'
            $r = Invoke-Script @{ Verify = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match 'Part 1, column checks: PASS'
            $r.Out | Should -Match 'Part 3, .*: FAIL\. It could not be read: .*denied'
            $r.Out | Should -Not -Match 'NOT APPLIED'
        }
        It '-RecordSealStart does not depend on part 3, applied in part or not (must not fire)' {
            $global:Fake.Values.Clear()
            $global:Fake.Date = 'Tue, 05 Jan 2027 09:30:15 GMT'
            $global:Fake.Attrs['sprk_event.sprk_runid'].IsSecured = $true
            (Invoke-Script @{ RecordSealStart = $true }).Exit | Should -Be 0
        }
    }
}

Describe 'sprk_candidatefinished is field-secured, with the payload (task 500b)' {
    BeforeAll {
        # The environment holds the finished column without field security; the payload too, unless it is said otherwise.
        function Clear-CandidateSecurity([string[]]$Columns = @('sprk_candidatepayload', 'sprk_candidatefinished')) {
            foreach ($c in $Columns) {
                $global:Fake.Attrs["sprk_event.$c"].IsSecured = $false
                $p = $global:Fake.Permissions | Where-Object { $_.Column -eq $c }
                $null = $global:Fake.Permissions.Remove($p)
            }
            $global:Fake.Writes.Clear(); $global:Fake.Publishes.Clear(); $global:Fake.Calls.Clear()
        }
    }
    BeforeEach {
        Mock Start-Sleep { }
        New-Fake
        (Invoke-Script @{ Apply = $true }).Exit | Should -Be 0
    }

    It '-Apply creates it as Yes/No with the default No, secured, and grants it to the writers only (must fire)' {
        $column = $global:Fake.Attrs['sprk_event.sprk_candidatefinished']
        $column.Type | Should -Be 'Boolean'
        $column.Default | Should -Be $false
        $column.Default | Should -Not -BeNullOrEmpty
        $column.IsSecured | Should -BeTrue
        $writes = @($global:Fake.Writes)
        $writes[$writes.IndexOf('attribute sprk_event.sprk_candidatefinished Boolean') + 1] | Should -Be "permission sprk_event.sprk_candidatefinished $($script:WriterId) r=4 c=4 u=4"
        (Invoke-Script @{ Verify = $true }).Exit | Should -Be 0
    }

    It '-Verify part 1 fails and names it: <Case> (must fire)' -TestCases @(
        @{ Case = 'missing'; Change = { $global:Fake.Attrs.Remove('sprk_event.sprk_candidatefinished') }; Says = 'sprk_candidatefinished does not exist' }
        @{ Case = 'not secured'; Change = { $global:Fake.Attrs['sprk_event.sprk_candidatefinished'].IsSecured = $false }; Says = 'sprk_candidatefinished is not field-secured' }
        @{ Case = 'the default Yes'; Change = { $global:Fake.Attrs['sprk_event.sprk_candidatefinished'].Default = $true }; Says = "sprk_candidatefinished has the default 'True', expected No" }
        @{ Case = 'another type'; Change = { $global:Fake.Attrs['sprk_event.sprk_candidatefinished'].Type = 'Picklist' }; Says = "sprk_candidatefinished is 'Picklist', expected Boolean" }
        @{ Case = 'no grant to the writers'; Change = { $p = $global:Fake.Permissions | Where-Object { $_.Column -eq 'sprk_candidatefinished' }; $null = $global:Fake.Permissions.Remove($p) }; Says = 'has no permission on sprk_event.sprk_candidatefinished' }
        @{ Case = 'another profile'; Change = { Add-FakePermission 'other' 'Readers' 4 0 0 'sprk_candidatefinished' }; Says = "profile 'Readers' \(other\) is granted sprk_event.sprk_candidatefinished" }
    ) {
        & $Change
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'Part 1, column checks: FAIL'
        $r.Out | Should -Match $Says
    }

    It '-Apply without the switch stops with exit 2 while only this one is not secured, names the switch and writes nothing (must fire)' {
        Clear-CandidateSecurity 'sprk_candidatefinished'
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'sprk_candidatefinished exists and is not field-secured; run -Apply -SecureCandidatePayload first'
        $global:Fake.Writes.Count | Should -Be 0
    }

    It '-SecureCandidatePayload covers both columns: one list in -WhatIf and -PlanOnly, both in one -Apply, and -Verify passes (must fire)' {
        Clear-CandidateSecurity
        $w = Invoke-Script @{ WhatIf = $true; SecureCandidatePayload = $true }
        $w.Exit | Should -Be 0 -Because $w.Out
        foreach ($c in 'sprk_candidatepayload', 'sprk_candidatefinished') { $w.Out | Should -Match "WOULD SET sprk_event.$c field-secured" }
        $global:Fake.Writes.Count | Should -Be 0
        $p = Invoke-Script @{ PlanOnly = $true; SecureCandidatePayload = $true }
        foreach ($c in 'sprk_candidatepayload', 'sprk_candidatefinished') { $p.Out | Should -Match "\d\. $c field-secured" }

        (Invoke-Script @{ Apply = $true; SecureCandidatePayload = $true }).Exit | Should -Be 0
        @($global:Fake.Writes) | Should -Be @(
            'secured sprk_event.sprk_candidatepayload=True', "permission sprk_event.sprk_candidatepayload $($script:WriterId) r=4 c=4 u=4"
            'secured sprk_event.sprk_candidatefinished=True', "permission sprk_event.sprk_candidatefinished $($script:WriterId) r=4 c=4 u=4")
        (Invoke-Script @{ Verify = $true }).Exit | Should -Be 0
    }

    It '-SecureCandidatePayload sends the yes/no with its options when the platform asks for them' {
        Clear-CandidateSecurity 'sprk_candidatefinished'
        $global:Fake.ChoiceNeedsOptions = $true
        $r = Invoke-Script @{ Apply = $true; SecureCandidatePayload = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $global:Fake.Attrs['sprk_event.sprk_candidatefinished'].IsSecured | Should -BeTrue
    }

    It 'a row that holds Yes stops the run before any write, with the payload column empty (must fire)' {
        Clear-CandidateSecurity
        $global:Fake.FinishedRows = @('row-3')
        $r = Invoke-Script @{ Apply = $true; SecureCandidatePayload = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'sprk_event row-3'
        $global:Fake.Writes.Count | Should -Be 0
    }

    It 'an environment without the finished column: -SecureCandidatePayload secures the payload and says what is missing, then -Apply creates it secured (must fire)' {
        Clear-CandidateSecurity
        $global:Fake.Attrs.Remove('sprk_event.sprk_candidatefinished')
        (Invoke-Script @{ Apply = $true }).Exit | Should -Be 2 -Because 'the payload comes first'
        foreach ($mode in 'WhatIf', 'Apply') {
            $r = Invoke-Script @{ $mode = $true; SecureCandidatePayload = $true }
            $r.Exit | Should -Be 0 -Because $r.Out
            $r.Out | Should -Match 'sprk_candidatefinished does not exist: the next -Apply without -SecureCandidatePayload creates it field-secured'
        }
        $global:Fake.Attrs.ContainsKey('sprk_event.sprk_candidatefinished') | Should -BeFalse
        (Invoke-Script @{ Apply = $true }).Exit | Should -Be 0
        $global:Fake.Attrs['sprk_event.sprk_candidatefinished'].IsSecured | Should -BeTrue
        (Invoke-Script @{ Verify = $true }).Exit | Should -Be 0
    }
}

Describe 'sprk_candidatepayload is field-secured (task 500b)' {
    BeforeEach { Mock Start-Sleep { } }

    It '-Apply creates it secured and grants it to the writers only (must fire)' {
        New-Fake
        (Invoke-Script @{ Apply = $true }).Exit | Should -Be 0
        $global:Fake.Attrs['sprk_event.sprk_candidatepayload'].IsSecured | Should -BeTrue
        $writes = @($global:Fake.Writes)
        $writes[$writes.IndexOf('attribute sprk_event.sprk_candidatepayload Memo') + 1] | Should -Be "permission sprk_event.sprk_candidatepayload $($script:WriterId) r=4 c=4 u=4"
        $v = Invoke-Script @{ Verify = $true }
        $v.Out | Should -Match 'Part 1, column checks: PASS'
    }

    It '-Verify part 1 fails and names it: <Case> (must fire)' -TestCases @(
        @{ Case = 'not secured'; Change = { $global:Fake.Attrs['sprk_event.sprk_candidatepayload'].IsSecured = $false }; Says = 'sprk_candidatepayload is not field-secured' }
        @{ Case = 'no grant to the writers'; Change = { $p = $global:Fake.Permissions | Where-Object { $_.Column -eq 'sprk_candidatepayload' }; $null = $global:Fake.Permissions.Remove($p) }; Says = 'has no permission on sprk_event.sprk_candidatepayload' }
        @{ Case = 'another profile'; Change = { Add-FakePermission 'other' 'Readers' 4 0 0 'sprk_candidatepayload' }; Says = "profile 'Readers' \(other\) is granted sprk_event.sprk_candidatepayload" }
        @{ Case = 'a share'; Change = { $global:Fake.Shares.Add([pscustomobject]@{ attributeid = 'id-of-sprk_event.sprk_candidatepayload' }) }; Says = 'sprk_event.sprk_candidatepayload is shared on single records' }
    ) {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        & $Change
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'Part 1, column checks: FAIL'
        $r.Out | Should -Match $Says
    }

    Context 'an environment that has it without field security' {
        BeforeEach {
            New-Fake
            $null = Invoke-Script @{ Apply = $true }
            $global:Fake.Attrs['sprk_event.sprk_candidatepayload'].IsSecured = $false
            $p = $global:Fake.Permissions | Where-Object { $_.Column -eq 'sprk_candidatepayload' }
            $null = $global:Fake.Permissions.Remove($p)
            $global:Fake.Writes.Clear(); $global:Fake.Publishes.Clear(); $global:Fake.Calls.Clear()
        }

        It '-Apply without the switch stops with exit 2, names the switch and writes nothing (must fire)' {
            $r = Invoke-Script @{ Apply = $true }
            $r.Exit | Should -Be 2
            $r.Out | Should -Match 'run -Apply -SecureCandidatePayload first'
            $global:Fake.Writes.Count | Should -Be 0
        }

        It '-Apply -SecureCandidatePayload secures and grants that one column, publishes sprk_event, and -Verify passes; a second run changes nothing' {
            $r = Invoke-Script @{ Apply = $true; SecureCandidatePayload = $true }
            $r.Exit | Should -Be 0
            @($global:Fake.Writes) | Should -Be @('secured sprk_event.sprk_candidatepayload=True', "permission sprk_event.sprk_candidatepayload $($script:WriterId) r=4 c=4 u=4")
            $global:Fake.Publishes.Count | Should -Be 1
            (Invoke-Script @{ Verify = $true }).Exit | Should -Be 0
            $global:Fake.Writes.Clear()
            (Invoke-Script @{ Apply = $true; SecureCandidatePayload = $true }).Exit | Should -Be 0
            $global:Fake.Writes.Count | Should -Be 0
            (Invoke-Script @{ Apply = $true }).Exit | Should -Be 0
        }

        It 'lists the rows that hold a value and writes nothing, in <Mode> (must fire)' -TestCases @(@{ Mode = 'Apply' }, @{ Mode = 'WhatIf' }) {
            $global:Fake.PayloadRows = @('row-1', 'row-2')
            $r = Invoke-Script @{ $Mode = $true; SecureCandidatePayload = $true }
            $r.Exit | Should -Be 2
            $r.Out | Should -Match 'sprk_event row-1'
            $r.Out | Should -Match 'sprk_event row-2'
            $global:Fake.Writes.Count | Should -Be 0
        }

        It 'a failed read of the rows is not "empty": exit 1, nothing written (must fire)' {
            $global:Fake.Fail['^GET sprk_events\?'] = 'no'
            (Invoke-Script @{ Apply = $true; SecureCandidatePayload = $true }).Exit | Should -Be 1
            $global:Fake.Writes.Count | Should -Be 0
        }

        It 'a refused grant leaves the column secured, and a re-run grants it (must fire)' {
            $global:Fake.GrantRefusals = 1; $global:Fake.GrantRefusal = 'refused'
            $r = Invoke-Script @{ Apply = $true; SecureCandidatePayload = $true }
            $r.Exit | Should -Be 1
            $r.Out | Should -Match 'left field-secured on purpose'
            $global:Fake.Attrs['sprk_event.sprk_candidatepayload'].IsSecured | Should -BeTrue
            (Invoke-Script @{ Apply = $true; SecureCandidatePayload = $true }).Exit | Should -Be 0
            (Invoke-Script @{ Verify = $true }).Exit | Should -Be 0
        }

        It 'refuses before the first write: <Case> (must fire)' -TestCases @(
            @{ Case = 'the column does not exist'; Change = { $global:Fake.Attrs.Remove('sprk_event.sprk_candidatepayload') }; Says = 'does not exist \(-Apply without -SecureCandidatePayload creates it\)' }
            @{ Case = 'another type'; Change = { $global:Fake.Attrs['sprk_event.sprk_candidatepayload'].Type = 'String' }; Says = "is 'String', expected Memo" }
            @{ Case = 'cannot be secured'; Change = { $global:Fake.Attrs['sprk_event.sprk_candidatepayload'].CannotSecure = 'Update' }; Says = 'cannot be field-secured' }
            @{ Case = 'a person in the writer profile'; Change = { $global:Fake.UserMembers += [pscustomobject]@{ systemuserid = 'person'; applicationid = $null } }; Says = "has member 'person'" }
            @{ Case = 'the column shared on a record'; Change = { $global:Fake.Shares.Add([pscustomobject]@{ attributeid = 'id-of-sprk_event.sprk_candidatepayload' }) }; Says = 'is shared on single records' }
        ) {
            & $Change
            $r = Invoke-Script @{ Apply = $true; SecureCandidatePayload = $true }
            $r.Exit | Should -Be 2
            $r.Out | Should -Match $Says
            $global:Fake.Writes.Count | Should -Be 0
        }

        It '-WhatIf and -PlanOnly write nothing and hold only this part' {
            $w = Invoke-Script @{ WhatIf = $true; SecureCandidatePayload = $true }
            $w.Exit | Should -Be 0
            $w.Out | Should -Match 'WOULD SET sprk_event.sprk_candidatepayload field-secured'
            $global:Fake.Writes.Count | Should -Be 0
            $global:Fake.Calls.Clear()
            $p = Invoke-Script @{ PlanOnly = $true; SecureCandidatePayload = $true }
            $p.Out | Should -Match 'sprk_candidatepayload field-secured'
            $p.Out | Should -Not -Match 'sprk_engineseal|sprk_rulekey'
            $global:Fake.Calls.Count | Should -Be 0
        }
    }

    Context 'it is not audited (task 408b-2)' {
        BeforeEach {
            New-Fake
            $null = Invoke-Script @{ Apply = $true }
            $global:Fake.Writes.Clear(); $global:Fake.Publishes.Clear(); $global:Fake.Calls.Clear()
            $script:Payload = $global:Fake.Attrs['sprk_event.sprk_candidatepayload']
            function Get-OtherSettings { return ($global:Fake.Attrs.Keys | Where-Object { $_ -ne 'sprk_event.sprk_candidatepayload' } | Sort-Object | ForEach-Object { "$_ $($global:Fake.Attrs[$_].IsSecured) $($global:Fake.Attrs[$_].IsAuditEnabled)" }) -join "`n" }
        }

        It 'the create request turns the auditing of this one column off, and -Verify passes (must fire)' {
            $script:Payload.IsAuditEnabled | Should -BeFalse -Because 'the fake audits a column unless its create request says that it does not'
            @($global:Fake.Attrs.Keys | Where-Object { $_ -like 'sprk_event.*' -and $global:Fake.Attrs[$_].IsAuditEnabled -eq $false }) | Should -Be @('sprk_event.sprk_candidatepayload')
            (Invoke-Script @{ Verify = $true }).Exit | Should -Be 0
            (Invoke-Script @{ PlanOnly = $true }).Out | Should -Match 'sprk_candidatepayload +Memo +multiline text, max length 100000, field-secured at create, not audited'
        }

        It '-Verify part 1 fails when <Case>, and the start of sealing is not recorded then (must fire)' -TestCases @(
            @{ Case = 'the column is audited'; Change = { $script:Payload.IsAuditEnabled = $true }; Says = 'sprk_event.sprk_candidatepayload is audited, expected not audited \(-Apply -SecureCandidatePayload turns it off\)' }
            @{ Case = 'the setting cannot be read'; Change = { $script:Payload.AuditUnread = $true }; Says = 'the audit setting of sprk_event.sprk_candidatepayload could not be read' }
        ) {
            & $Change
            foreach ($mode in 'Verify', 'RecordSealStart') {
                $r = Invoke-Script @{ $mode = $true }
                $r.Exit | Should -Be 1
                $r.Out | Should -Match 'Part 1, column checks: FAIL'
                $r.Out | Should -Match $Says
            }
            $global:Fake.Writes.Count | Should -Be 0
        }

        It '-Apply -SecureCandidatePayload turns it off where the column is audited: this one write, whether or not rows hold a value; the field security and every other column stay; a second run changes nothing (must fire)' {
            $script:Payload.IsAuditEnabled = $true
            $global:Fake.PayloadRows = @('row-1')
            $others = Get-OtherSettings
            $w = Invoke-Script @{ WhatIf = $true; SecureCandidatePayload = $true }
            $w.Exit | Should -Be 0 -Because $w.Out
            $w.Out | Should -Match 'WOULD SET sprk_event.sprk_candidatepayload not audited'
            $global:Fake.Writes.Count | Should -Be 0

            $r = Invoke-Script @{ Apply = $true; SecureCandidatePayload = $true }

            $r.Exit | Should -Be 0 -Because $r.Out
            @($global:Fake.Writes) | Should -Be @('audited sprk_event.sprk_candidatepayload=False')
            ($script:Payload.IsSecured, $script:Payload.IsAuditEnabled) | Should -Be @($true, $false)
            Get-OtherSettings | Should -Be $others
            $global:Fake.Publishes | Should -Be @('<importexportxml><entities><entity>sprk_event</entity></entities></importexportxml>')
            (Invoke-Script @{ Verify = $true }).Exit | Should -Be 0
            $global:Fake.Writes.Clear()
            $again = Invoke-Script @{ Apply = $true; SecureCandidatePayload = $true }
            $again.Exit | Should -Be 0
            $again.Out | Should -Match 'skipped  sprk_event.sprk_candidatepayload not audited'
            $global:Fake.Writes.Count | Should -Be 0
        }

        It 'a column that has neither is secured and granted first, then not audited (must fire)' {
            $script:Payload.IsAuditEnabled = $true; $script:Payload.IsSecured = $false
            $null = $global:Fake.Permissions.Remove(($global:Fake.Permissions | Where-Object { $_.Column -eq 'sprk_candidatepayload' }))
            (Invoke-Script @{ Apply = $true; SecureCandidatePayload = $true }).Exit | Should -Be 0
            @($global:Fake.Writes) | Should -Be @('secured sprk_event.sprk_candidatepayload=True', "permission sprk_event.sprk_candidatepayload $($script:WriterId) r=4 c=4 u=4", 'audited sprk_event.sprk_candidatepayload=False')
        }

        It 'a late answer without the field security is never sent back: <Case> (must fire)' -TestCases @(@{ Case = 'it comes in time'; Late = 3; Exit = 0 }, @{ Case = 'it does not come'; Late = 99; Exit = 1 }) {
            $script:Payload.IsAuditEnabled = $true
            $global:Fake.LateDefinitions = $Late
            $r = Invoke-Script @{ Apply = $true; SecureCandidatePayload = $true }
            $r.Exit | Should -Be $Exit -Because $r.Out
            $script:Payload.IsSecured | Should -BeTrue
            $script:Payload.IsAuditEnabled | Should -Be ($Exit -ne 0)
            if ($Exit) { $r.Out | Should -Match 'its audit setting was not changed'; $global:Fake.Writes.Count | Should -Be 0 }
        }

        It 'stops with exit <Exit> when <Case> (must fire)' -TestCases @(
            @{ Case = 'the setting is not read back as off'; Change = { $global:Fake.AuditIgnored = $true }; Exit = 2; Writes = 1; Says = 'does not read as field-secured and not audited' }
            @{ Case = 'the column does not read as field-secured afterwards'; Change = { $global:Fake.AuditUnsecures = $true }; Exit = 2; Writes = 1; Says = 'does not read as field-secured and not audited' }
            @{ Case = 'the setting cannot be changed'; Change = { $script:Payload.AuditFixed = $true }; Exit = 2; Writes = 0; Says = 'the audit setting of sprk_event.sprk_candidatepayload cannot be changed' }
            @{ Case = 'the setting cannot be read'; Change = { $script:Payload.AuditUnread = $true }; Exit = 1; Writes = 0; Says = 'the audit setting of sprk_event.sprk_candidatepayload could not be read. Nothing was written' }
            @{ Case = 'the write is refused'; Change = { $global:Fake.Fail['^PUT '] = 'no' }; Exit = 1; Writes = 0; Says = 'Finished before this, and stays \(the script is re-runnable\): nothing' }
        ) {
            $script:Payload.IsAuditEnabled = $true
            & $Change
            $r = Invoke-Script @{ Apply = $true; SecureCandidatePayload = $true }
            $r.Exit | Should -Be $Exit -Because $r.Out
            $r.Out | Should -Match $Says
            $global:Fake.Writes.Count | Should -Be $Writes
        }

        It '-Apply without the switch leaves the setting of an existing column as it is, and -Verify says so' {
            $script:Payload.IsAuditEnabled = $true
            (Invoke-Script @{ Apply = $true }).Exit | Should -Be 0
            $global:Fake.Writes.Count | Should -Be 0
            (Invoke-Script @{ Verify = $true }).Exit | Should -Be 1
        }

        It 'the plan of the part names it, with no connection' {
            $p = Invoke-Script @{ PlanOnly = $true; SecureCandidatePayload = $true }
            $p.Out | Should -Match '4\. sprk_candidatepayload not audited'
            $global:Fake.Calls.Count | Should -Be 0
        }
    }

    It 'the switch never goes with -Verify, -RecordSealStart or -SecureChangingValues (must fire)' {
        New-Fake
        { & $script:ScriptPath -Verify -SecureCandidatePayload } | Should -Throw '*-SecureCandidatePayload is used with*'
        { & $script:ScriptPath -RecordSealStart -SecureCandidatePayload } | Should -Throw '*-SecureCandidatePayload is used with*'
        { & $script:ScriptPath -Apply -SecureChangingValues -SecureCandidatePayload } | Should -Throw '*-SecureCandidatePayload is used with*'
    }
}

Describe 'the recorded starts in the repository (tasks 405h and 405as)' {
    BeforeAll {
        # Files that name the variable and also hold a write call. Textual: a name built at run time is not seen.
        function Get-SealStartWriter([string[]]$Files) {
            return @($Files | Where-Object { $_ } | Where-Object { $t = Get-Content -Raw -LiteralPath $_; $t -match 'Rules(Seal|CloseFinish)StartedOn' -and $t -match '\b(Create|Update|Upsert|Delete|Execute)\w*\s*\(|HttpMethod\.(Post|Patch|Put|Delete)|-Method\s+\W?(POST|PATCH|PUT|DELETE)' })
        }
        function Get-FilesNamingIt([string[]]$Paths) {
            return @(git -C $script:RepoRoot grep -l --untracked -E 'Rules(Seal|CloseFinish)StartedOn' -- @Paths | ForEach-Object { Join-Path $script:RepoRoot $_ })
        }
    }

    It 'the solution folder holds the definition <Name> with no default and no value' -TestCases @(@{ Name = 'sprk_RulesSealStartedOn' }, @{ Name = 'sprk_RulesCloseFinishStartedOn' }) {
        $folder = Join-Path $script:RepoRoot 'src' 'dataverse' 'solutions' 'SpaarkeMaster' 'environmentvariabledefinitions' $Name
        @(Get-ChildItem $folder -Recurse -File | ForEach-Object Name) | Should -Be @('environmentvariabledefinition.xml')
        $definition = ([xml](Get-Content -Raw (Join-Path $folder 'environmentvariabledefinition.xml'))).environmentvariabledefinition
        $definition.schemaname | Should -Be $Name
        $definition.type | Should -Be '100000000'
        $definition.SelectNodes('defaultvalue').Count | Should -Be 0
    }

    It 'no BFF, provisioning or script code but this script writes one (must not fire)' {
        Get-SealStartWriter (Get-FilesNamingIt @('src/server/*.cs')) | Should -BeNullOrEmpty
        Get-FilesNamingIt @('scripts/*') | Should -Be @(Join-Path $script:RepoRoot 'scripts/rules/Deploy-RulesEventSchema.ps1')
    }

    It 'the scan reports a file that writes it, and not one that only reads it (controls)' {
        $writes = Join-Path $TestDrive 'Writes.cs'
        $reads = Join-Path $TestDrive 'Reads.cs'
        Set-Content $writes 'const string V = "sprk_RulesCloseFinishStartedOn"; await service.CreateAsync(row, ct);'
        Set-Content $reads 'const string V = "sprk_RulesSealStartedOn"; await service.RetrieveMultipleAsync(query, ct);'
        Get-SealStartWriter @($writes, $reads) | Should -Be @($writes)
    }
}
