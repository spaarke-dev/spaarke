# Pester 5.7.1. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Deploy-RenewalCheckTable.Tests.ps1
# Rules Engine R1 task 405l: scripts/rules/Deploy-RenewalCheckTable.ps1 creates the sprk_renewalcheck table. It is proved here with no environment
# and no network: the shared module's single request function (Invoke-Dv) is replaced inside the module by an in-memory Dataverse, and the real
# script runs against it end to end. The fake is the task 306 suite's (Deploy-RulesReminderTable.Tests.ps1), with whole numbers and the solution
# header, and without keys and lookups.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:ScriptPath = Join-Path $script:RepoRoot 'scripts' 'rules' 'Deploy-RenewalCheckTable.ps1'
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
                if ($Path -match "^EntityDefinitions\(LogicalName='(?<t>[a-z_]+)'\)\?") {
                    $t = $f.Tables[$Matches.t]
                    if (-not $t) { New-NotFound $Path }
                    return [pscustomobject]@{ LogicalName = $Matches.t; OwnershipType = $t.Ownership; PrimaryNameAttribute = $t.Primary; EntitySetName = $t.EntitySet }
                }
                if ($Path -match "^EntityDefinitions\(LogicalName='(?<t>[a-z_]+)'\)/Attributes\(LogicalName='(?<c>[a-z_]+)'\)(?<rest>.*)$") {
                    $attr = $f.Attrs["$($Matches.t).$($Matches.c)"]
                    if (-not $attr) { New-NotFound $Path }
                    if ($Matches.rest -like '/Microsoft.Dynamics.CRM.PicklistAttributeMetadata*') {
                        return [pscustomobject]@{ OptionSet = [pscustomobject]@{ IsGlobal = $false; Name = 'x'; Options = @(Get-OptionRows $attr.Options) } }
                    }
                    if ($Matches.rest -like '/Microsoft.Dynamics.CRM.IntegerAttributeMetadata*') {
                        return [pscustomobject]@{ LogicalName = $Matches.c; MinValue = $attr.Min; MaxValue = $attr.MaxValue }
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
                if ($Path -match '^sprk_renewalchecks\?') { return [pscustomobject]@{ '@odata.count' = 0 } }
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
            if ($Path -like 'EntityDefinitions*') { $f.Solutions.Add([string]$ExtraHeaders['MSCRM.SolutionUniqueName']) }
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
                $f.Attrs["$t.$c"] = @{ Type = $type; Max = $Body.MaxLength; Options = $opts; Required = [string]$Body.RequiredLevel.Value; Format = [string]$Body.Format
                    Behavior = [string]$Body.DateTimeBehavior.Value; Min = $Body.MinValue; MaxValue = $Body.MaxValue }
                $f.Writes.Add("attribute $t.$c $type"); return $null
            }
            if ($Path -eq 'PublishXml') { $f.Publishes.Add($Body.ParameterXml); return $null }
            throw "fake: unexpected $Method $Path"
        }
        function script:Get-DataverseToken { throw 'fake: a token must never be requested in these tests' }
    }

    function New-Fake {
        $global:Fake = @{
            Tables = @{}; Attrs = @{}; Solutions = [System.Collections.Generic.List[string]]::new()
            Calls = [System.Collections.Generic.List[string]]::new(); Writes = [System.Collections.Generic.List[string]]::new()
            Publishes = [System.Collections.Generic.List[string]]::new()
        }
    }

    # Runs the real script in this process (against the in-memory Dataverse); returns its output text and exit code.
    function Invoke-Script([hashtable]$Arguments) {
        $out = & $script:ScriptPath @Arguments *>&1 | Out-String
        return [pscustomobject]@{ Out = $out; Exit = $LASTEXITCODE }
    }

    $script:T = 'sprk_renewalcheck'
    $script:Ids = @('rightid', 'designitemid', 'taskid', 'findingtaskid', 'findingassignee', 'findingasked', 'ackby', 'replacedcreator', 'replacedmodifier', 'rightposition', 'taskposition',
        'actionposition', 'oldestuncheckedright', 'startrunid', 'lastrunid')
    $script:Codes = [ordered]@{
        slot = 100; findingcode = 64; member = 32; checkstate = 64; reasoncode = 100; fingerprint = 32; replacedversion = 32
        replacedstate = 64; replacedfinding = 64; release = 100; officecode = 20; attemptsof = 100; startkind = 16; startcode = 100
    }
    $script:Wholes = @('period', 'throughperiod', 'storedthroughperiod', 'expectedthroughperiod', 'passesseen', 'fingerprintplanner',
        'attempts', 'findinggeneration', 'ackperiod', 'countplanned', 'countequal', 'counttostart', 'counttoshow',
        'countcouldnotplan', 'countcouldnotcheck', 'countnorule', 'countignored', 'countreplaced', 'countnative', 'countacknowledged', 'countsealmismatch',
        'countbeforeseal', 'countnoseal', 'countsealduesoon', 'countsealnoperiod', 'countfindingmade', 'countfindingreopened', 'countfindingclosed', 'countfindingnotown', 'countfindingnoowner',
        'countfindingnotdone', 'countlinesquiet', 'countassigneenone', 'countassigneerefused', 'countassigneenotanswered', 'countfindingunassigned')
    $script:DateOnlys = @('duedate', 'storeddate', 'ackgracedate', 'quietuntil', 'sealearliestdue')
    $script:DateTimes = @('firstseenon', 'lastattempton', 'ackon', 'passstartedon', 'passendedon', 'firsttryon', 'rightwalkdoneon', 'taskwalkdoneon', 'actionwalkdoneon')
    $script:Choices = [ordered]@{
        kind      = 'Slot', 'Finding', 'Accepted date', 'Task finding', 'Run state', 'Office count', 'Identity alert', 'Finding Task', 'Finding line'
        sealcheck = 'Not checked', 'Checked'
        sealalert = 'Not raised', 'Raised'
        mode      = 'Off', 'Report only', 'Raise'
    }
    $script:AllColumns = @($script:Ids) + @($script:Codes.Keys) + @($script:Wholes) + @($script:DateOnlys) + @($script:DateTimes) + @($script:Choices.Keys) | ForEach-Object { "sprk_$_" }

    # What the table may hold: ids, codes, dates and counts. Every column of the created table that is something else, by name.
    function Get-KindProblems($Attrs) {
        foreach ($e in $Attrs.GetEnumerator()) {
            $c = ($e.Key -split '\.')[1]; $a = $e.Value; $n = $c -replace '^sprk_', ''
            if ($c -eq 'sprk_name') { if ($a.Type -ne 'String' -or $a.Max -ne 100) { "$c is not the short name built from the id" }; continue }
            switch ($a.Type) {
                'String' {
                    $max = if ($n -in $script:Ids) { 36 } elseif ($script:Codes.Contains($n)) { $script:Codes[$n] } else { 0 }
                    if ($max -eq 0) { "$c is text that is not listed as an id or a code" }
                    elseif ([int]$a.Max -ne $max) { "$c holds $($a.Max) characters, not $max" }
                }
                'Picklist' { if (-not $script:Choices.Contains($n)) { "$c is a choice that is not listed" } }
                'Integer' { if ($n -notin $script:Wholes) { "$c is a number that is not listed as a count" } }
                'DateTime' { if ($n -notin $script:DateOnlys + $script:DateTimes) { "$c is a date that is not listed" } }
                default { "$c is a $($a.Type) column: only ids, codes, dates and counts are kept" }
            }
            if ($n -match 'name|note|comment|description|amount|fee|cost|price|currency|email|title|remark|text' -or ($n -match 'reason' -and $n -ne 'reasoncode')) { "$c is named for something the table does not hold" }
        }
    }
}

AfterAll {
    Remove-Variable -Name Fake -Scope Global -ErrorAction SilentlyContinue
    Remove-Module EbillingSchema -Force -ErrorAction SilentlyContinue
}

Describe 'the plan and the modes' {
    BeforeEach { Mock Start-Sleep {} -ModuleName EbillingSchema; Mock Start-Sleep {}; New-Fake }
    It '-PlanOnly lists the organization-owned table and every column, and makes no request' {
        $r = Invoke-Script @{ PlanOnly = $true }
        $r.Exit | Should -Be 0
        $r.Out | Should -Match 'table sprk_renewalcheck .*STANDARD table, organization-owned'
        foreach ($c in $script:AllColumns) { $r.Out | Should -Match "\b$c\b" }
        $global:Fake.Calls.Count | Should -Be 0
    }
    It 'refuses to run without a mode, and with two (must fire)' {
        { & $script:ScriptPath } | Should -Throw '*Choose a mode*'
        { & $script:ScriptPath -Apply -Verify } | Should -Throw '*separate modes*'
    }
    It '-Apply is refused for any environment but DEV (must fire)' {
        $r = Invoke-Script @{ Apply = $true; EnvironmentUrl = 'https://other.crm.dynamics.com' }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'runs only against'
        $global:Fake.Writes.Count | Should -Be 0
    }
    It '-WhatIf lists the table and every column as WOULD CREATE, and sends no write' {
        $r = Invoke-Script @{ WhatIf = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $r.Out | Should -Match 'WOULD CREATE table sprk_renewalcheck \(organization-owned\)'
        foreach ($c in $script:AllColumns) { $r.Out | Should -Match "WOULD CREATE $c \(" }
        @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }).Count | Should -Be 0
    }
}

Describe '-Apply' {
    BeforeEach { Mock Start-Sleep {} -ModuleName EbillingSchema; Mock Start-Sleep {}; New-Fake }
    It 'creates the organization-owned table with exactly the planned columns, and publishes it alone' {
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $global:Fake.Tables[$script:T].Ownership | Should -Be 'OrganizationOwned'
        $global:Fake.Tables[$script:T].Primary | Should -Be 'sprk_name'
        $global:Fake.Attrs["$script:T.sprk_name"].Max | Should -Be 100 -Because 'the primary name is shortened from the 850 Dataverse gives it'
        $have = @($global:Fake.Attrs.Keys | ForEach-Object { ($_ -split '\.')[1] } | Where-Object { $_ -ne 'sprk_name' } | Sort-Object)
        ($have -join ',') | Should -Be ((@($script:AllColumns) | Sort-Object) -join ',')
        foreach ($c in $script:DateOnlys) { $global:Fake.Attrs["$script:T.sprk_$c"].Behavior | Should -Be 'DateOnly' -Because $c }
        foreach ($c in $script:DateTimes) { $global:Fake.Attrs["$script:T.sprk_$c"].Behavior | Should -Be 'UserLocal' -Because $c }
        foreach ($c in $script:Wholes) { $global:Fake.Attrs["$script:T.sprk_$c"].Min | Should -Be 0 -Because $c }
        foreach ($c in $script:Choices.Keys) {
            $want = for ($i = 0; $i -lt $script:Choices[$c].Count; $i++) { "$(100000000 + $i)=$($script:Choices[$c][$i])" }
            ($global:Fake.Attrs["$script:T.sprk_$c"].Options | ForEach-Object { "$($_.Value)=$($_.Label)" }) | Should -Be $want -Because $c
        }
        $global:Fake.Publishes | Should -Be @('<importexportxml><entities><entity>sprk_renewalcheck</entity></entities></importexportxml>')
    }
    It 'adds the table and every column to the solution' {
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Solutions.Count | Should -Be ($script:AllColumns.Count + 1) -Because 'one create for the table and one for each column'
        @($global:Fake.Solutions | Where-Object { $_ -ne 'SpaarkeMaster' }).Count | Should -Be 0
    }
    It 'a second run creates nothing and changes nothing' {
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Writes.Clear()
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $global:Fake.Writes.Count | Should -Be 0
        $r.Out | Should -Match 'created : 0'
        $global:Fake.Publishes.Count | Should -Be 2 -Because 'a re-run publishes again'
    }
    It 'completes a table that has only some of the columns' {
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Attrs.Remove("$script:T.sprk_release"); $global:Fake.Writes.Clear()
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $global:Fake.Writes | Should -Be @("attribute $script:T.sprk_release String")
    }
    It 'reads and changes no security role, and writes and deletes no row' {
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        @($global:Fake.Calls | Where-Object { $_ -match '(?i)role|privilege|^POST sprk_renewalchecks|^(DELETE|PATCH) ' }).Count | Should -Be 0
        $script:Text | Should -Not -Match '(?i)AddPrivilegesRole|ReplacePrivilegesRole|RolePrivileges|roles\('
        $script:Text | Should -Not -Match "-Method\s+'?(DELETE|PATCH)"
    }
}

Describe 'the table holds ids, codes, dates and counts only' {
    BeforeEach { Mock Start-Sleep {} -ModuleName EbillingSchema; Mock Start-Sleep {}; New-Fake; $null = Invoke-Script @{ Apply = $true } }
    It 'every created column is one of them' {
        $global:Fake.Attrs.Count | Should -Be ($script:AllColumns.Count + 1)
        @(Get-KindProblems $global:Fake.Attrs) | Should -BeNullOrEmpty
    }
    It 'a <Kind> column named <Name> is refused (must fire)' -ForEach @(
        @{ Name = 'sprk_rightname'; Kind = 'String'; Max = 100 }
        @{ Name = 'sprk_reason'; Kind = 'String'; Max = 100 }
        @{ Name = 'sprk_details'; Kind = 'Memo'; Max = 4000 }
        @{ Name = 'sprk_total'; Kind = 'Money'; Max = $null }
        @{ Name = 'sprk_rate'; Kind = 'Decimal'; Max = $null }
        @{ Name = 'sprk_right'; Kind = 'Lookup'; Max = $null }
        @{ Name = 'sprk_feecount'; Kind = 'Integer'; Max = $null }
        @{ Name = 'sprk_reasoncode'; Kind = 'String'; Max = 2000 }
    ) {
        $global:Fake.Attrs["$script:T.$Name"] = @{ Type = $Kind; Max = $Max; Options = @() }
        @(Get-KindProblems $global:Fake.Attrs | Where-Object { $_ -like "$Name *" }).Count | Should -BeGreaterThan 0
    }
}

Describe 'an existing item that does not match stops the run with exit 2 and writes nothing (must fire)' {
    BeforeEach { Mock Start-Sleep {} -ModuleName EbillingSchema; Mock Start-Sleep {}; New-Fake }
    It 'a table with another ownership' {
        $global:Fake.Tables[$script:T] = @{ Ownership = 'UserOwned'; Primary = 'sprk_name'; EntitySet = 'sprk_renewalchecks' }
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'ESCALATION.*UserOwned'
        $global:Fake.Writes.Count | Should -Be 0
    }
    It 'a <Column> whose <Property> is <Value>' -ForEach @(
        @{ Column = 'sprk_slot'; Property = 'Type'; Value = 'Memo'; Says = 'sprk_slot exists as Memo, expected String' }
        @{ Column = 'sprk_period'; Property = 'Type'; Value = 'String'; Says = 'sprk_period exists as String, expected Integer' }
        @{ Column = 'sprk_rightid'; Property = 'Max'; Value = 200; Says = 'sprk_rightid has MaxLength 200, expected 36' }
        @{ Column = 'sprk_findingcode'; Property = 'Max'; Value = 4000; Says = 'sprk_findingcode has MaxLength 4000, expected 64' }
        @{ Column = 'sprk_duedate'; Property = 'Behavior'; Value = 'UserLocal'; Says = "sprk_duedate is format 'DateOnly' behaviour 'UserLocal'" }
        @{ Column = 'sprk_attempts'; Property = 'Min'; Value = -5; Says = 'sprk_attempts has range -5 to 2147483647' }
        @{ Column = 'sprk_mode'; Property = 'Options'; Value = @(@{ Value = 100000000; Label = 'Off' }); Says = 'sprk_mode has options' }
    ) {
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Attrs["$script:T.$Column"][$Property] = $Value
        $global:Fake.Writes.Clear()
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match ([regex]::Escape($Says))
        $global:Fake.Writes.Count | Should -Be 0
        (Invoke-Script @{ Verify = $true }).Exit | Should -Be 1 -Because '-Verify names it too'
    }
}

Describe '-Verify' {
    BeforeEach { Mock Start-Sleep {} -ModuleName EbillingSchema; Mock Start-Sleep {}; New-Fake }
    It 'names the missing table, passes after -Apply, names a missing column, and writes nothing' {
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'table sprk_renewalcheck does not exist'
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Calls.Clear()
        $ok = Invoke-Script @{ Verify = $true }
        $ok.Exit | Should -Be 0 -Because $ok.Out
        $global:Fake.Attrs.Remove("$script:T.sprk_taskposition")
        $gap = Invoke-Script @{ Verify = $true }
        $gap.Exit | Should -Be 1
        $gap.Out | Should -Match 'sprk_taskposition does not exist'
        @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }).Count | Should -Be 0
    }
}
