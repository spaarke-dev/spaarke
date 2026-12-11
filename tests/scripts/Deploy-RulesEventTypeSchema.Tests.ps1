# Pester 5.7.1. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Deploy-RulesEventTypeSchema.Tests.ps1
# Rules Engine R1 task 301: scripts/rules/Deploy-RulesEventTypeSchema.ps1 adds the catalog identity columns to sprk_eventtype_ref. The
# script is written only (the live apply is task 700), so it is proved here with no environment and no network: the shared module's single
# request function (Invoke-Dv) is replaced inside the module by an in-memory Dataverse, and the real script runs against it end to end.
# A second -Apply run must create nothing and publish only sprk_eventtype_ref.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:ScriptPath = Join-Path $script:RepoRoot 'scripts' 'rules' 'Deploy-RulesEventTypeSchema.ps1'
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
                if ($Path -match "^EntityDefinitions\(LogicalName='(?<t>[a-z_]+)'\)\?") {
                    if ($f.Tables -contains $Matches.t) { return [pscustomobject]@{ LogicalName = $Matches.t } }
                    New-NotFound $Path
                }
                if ($Path -match "^EntityDefinitions\(LogicalName='(?<t>[a-z_]+)'\)/Attributes\(LogicalName='(?<c>[a-z_]+)'\)(?<rest>.*)$") {
                    $attr = $f.Attrs["$($Matches.t).$($Matches.c)"]
                    if (-not $attr) { New-NotFound $Path }
                    if ($Matches.rest -like '/Microsoft.Dynamics.CRM.PicklistAttributeMetadata*') {
                        if (@($f.FailOptionsRead) -contains "$($Matches.t).$($Matches.c)") { New-NotFound $Path }
                        return [pscustomobject]@{ OptionSet = [pscustomobject]@{ IsGlobal = $false; Name = 'x'; Options = @($attr.Options | ForEach-Object {
                                        [pscustomobject]@{ Value = $_.Value; Label = [pscustomobject]@{ UserLocalizedLabel = [pscustomobject]@{ Label = $_.Label } } } }) } }
                    }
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
            if ($Path -eq 'PublishXml') { $f.Publishes.Add($Body.ParameterXml); return $null }
            throw "fake: unexpected $Method $Path"
        }
        function script:Get-DataverseToken { throw 'fake: a token must never be requested in these tests' }
    }

    function New-Fake {
        $global:Fake = @{
            Tables = @('sprk_eventtype_ref')
            Calls = [System.Collections.Generic.List[string]]::new(); Writes = [System.Collections.Generic.List[string]]::new()
            Publishes = [System.Collections.Generic.List[string]]::new()
            # The columns the table already has (the hand-maintained model): the sync's own columns are not among them.
            Attrs = @{
                'sprk_eventtype_ref.sprk_eventtypecode' = @{ Type = 'String'; Max = 100; Options = @() }
                'sprk_eventtype_ref.sprk_name' = @{ Type = 'String'; Max = 850; Options = @() }
            }
        }
    }

    # Runs the real script in this process (against the in-memory Dataverse); returns its output text and exit code.
    function Invoke-Script([hashtable]$Arguments) {
        $out = & $script:ScriptPath @Arguments *>&1 | Out-String
        return [pscustomobject]@{ Out = $out; Exit = $LASTEXITCODE }
    }

    $script:ExpectedColumns = [ordered]@{
        sprk_catalogkind = 'Picklist'; sprk_catalogclass = 'String'; sprk_completionoutcomes = 'Memo'
        sprk_cataloglabel = 'String'; sprk_catalogreleaseid = 'String'; sprk_catalogremovedin = 'String'
    }
}

AfterAll {
    Remove-Variable -Name Fake -Scope Global -ErrorAction SilentlyContinue
    Remove-Module EbillingSchema -Force -ErrorAction SilentlyContinue
}

Describe '-PlanOnly: the full plan with no connection' {
    It 'lists every column with its type and the entity-scoped publish, and never touches the environment' {
        New-Fake
        $r = Invoke-Script @{ PlanOnly = $true }
        $r.Exit | Should -Be 0
        foreach ($c in $script:ExpectedColumns.Keys) { $r.Out | Should -Match ([regex]::Escape($c)) }
        $r.Out | Should -Match '100000000=Action type, 100000001=Task type'
        $r.Out | Should -Match 'PublishXml for sprk_eventtype_ref only'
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
    It 'lists every column as WOULD CREATE, and writes nothing' {
        New-Fake
        $r = Invoke-Script @{ WhatIf = $true }
        $r.Exit | Should -Be 0
        foreach ($c in $script:ExpectedColumns.Keys) { $r.Out | Should -Match "WOULD CREATE $c \($($script:ExpectedColumns[$c])" }
        $global:Fake.Writes.Count | Should -Be 0
        $global:Fake.Publishes.Count | Should -Be 0
        @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }).Count | Should -Be 0
    }
}

Describe '-Apply: creates once, then is idempotent' {
    It 'first run creates every column with the planned shape, then publishes sprk_eventtype_ref only' {
        New-Fake
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0
        foreach ($c in $script:ExpectedColumns.Keys) { $global:Fake.Attrs["sprk_eventtype_ref.$c"].Type | Should -Be $script:ExpectedColumns[$c] -Because $c }
        ($global:Fake.Attrs['sprk_eventtype_ref.sprk_catalogkind'].Options | ForEach-Object { "$($_.Value)=$($_.Label)" }) | Should -Be @('100000000=Action type', '100000001=Task type')
        $global:Fake.Attrs['sprk_eventtype_ref.sprk_cataloglabel'].Max | Should -Be 850 -Because 'as wide as sprk_name, which it mirrors'
        $global:Fake.Attrs['sprk_eventtype_ref.sprk_catalogreleaseid'].Max | Should -Be 100 -Because 'the release id column of the rule set holds 100'
        $global:Fake.Publishes.Count | Should -Be 1
        $global:Fake.Publishes[0] | Should -Be '<importexportxml><entities><entity>sprk_eventtype_ref</entity></entities></importexportxml>'
    }

    It 'creates only the six columns: no key, no option on an existing column, no relationship (negative)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        @($global:Fake.Writes | Where-Object { $_ -notlike 'attribute sprk_eventtype_ref.sprk_catalog*' -and $_ -notlike 'attribute sprk_eventtype_ref.sprk_completionoutcomes *' }).Count | Should -Be 0
        $global:Fake.Writes.Count | Should -Be 6
        $global:Fake.Attrs['sprk_eventtype_ref.sprk_eventtypecode'].Max | Should -Be 100 -Because 'the existing code column is not widened or retyped'
    }

    It 'a second run creates nothing and changes nothing (idempotent)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Writes.Clear()
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0
        $global:Fake.Writes.Count | Should -Be 0 -Because 'every item exists'
        $r.Out | Should -Match 'created : 0'
        $r.Out | Should -Match 'skipped : 6'
        $global:Fake.Publishes.Count | Should -Be 2 -Because 'a re-run publishes again so a first run whose publish did not finish is healed'
    }

    It 'the script never deletes, retypes or relabels, and writes no row (text check)' {
        $script:Text | Should -Not -Match "-Method\s+'?(PUT|PATCH|DELETE)"
        $script:Text | Should -Not -Match 'UpdateOptionValue|DeleteOptionValue|InsertOptionValue'
        $script:Text | Should -Not -Match 'sprk_eventtype_refs\b'
    }
}

Describe 'conflicts stop with exit 2 and write nothing further (must fire)' {
    It 'a same-name column of another type' {
        New-Fake
        $global:Fake.Attrs['sprk_eventtype_ref.sprk_catalogclass'] = @{ Type = 'Integer'; Options = @() }
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'sprk_catalogclass already exists with type'
    }

    It 'a kind choice with the labels right and the values wrong stops before anything is created' {
        New-Fake
        $global:Fake.Attrs['sprk_eventtype_ref.sprk_catalogkind'] = @{ Type = 'Picklist'; Options = @(
                @{ Value = 1; Label = 'Action type' }, @{ Value = 2; Label = 'Task type' }) }
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'sprk_catalogkind has options \[1=Action type, 2=Task type\], expected \[100000000=Action type, 100000001=Task type\]'
        $global:Fake.Writes.Count | Should -Be 0
        $global:Fake.Publishes.Count | Should -Be 0
    }
}

Describe '-Verify' {
    It 'names every gap on an empty environment and passes after -Apply' {
        New-Fake
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        foreach ($c in $script:ExpectedColumns.Keys) { $r.Out | Should -Match "sprk_eventtype_ref.$c does not exist" }
        $null = Invoke-Script @{ Apply = $true }
        $r2 = Invoke-Script @{ Verify = $true }
        $r2.Exit | Should -Be 0
        $r2.Out | Should -Match 'PASS'
    }

    It 'reports a text column of another length (must fire)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Attrs['sprk_eventtype_ref.sprk_catalogreleaseid'].Max = 50
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'sprk_catalogreleaseid has MaxLength 50, expected 100'
    }

    It 'reports a choice whose labels are right but whose values are not (must fire)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Attrs['sprk_eventtype_ref.sprk_catalogkind'].Options = @(@{ Value = 1; Label = 'Action type' }, @{ Value = 2; Label = 'Task type' })
        (Invoke-Script @{ Verify = $true }).Exit | Should -Be 1
    }

    It 'says the options could not be read, not that the column has none, when the read fails (must fire)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.FailOptionsRead = @('sprk_eventtype_ref.sprk_catalogkind')
        Mock Start-Sleep {} -ModuleName EbillingSchema
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'sprk_catalogkind options could not be read'
        $r.Out | Should -Not -Match 'has options \[\]'
    }

    It 'passes a choice with exactly the planned value and label pairs, in any order (must not fire)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Attrs['sprk_eventtype_ref.sprk_catalogkind'].Options = @(@{ Value = 100000001; Label = 'Task type' }, @{ Value = 100000000; Label = 'Action type' })
        (Invoke-Script @{ Verify = $true }).Exit | Should -Be 0
    }
}

Describe 'column list' {
    It 'matches the task 301 design: kind, class, outcomes and the three sync bookkeeping columns' {
        $names = @([regex]::Matches($script:Text, "Kind = '\w+'; Column = '(sprk_[a-z]+)'") | ForEach-Object { $_.Groups[1].Value })
        @($names | Sort-Object) | Should -Be @(@($script:ExpectedColumns.Keys) | Sort-Object)
    }
}
