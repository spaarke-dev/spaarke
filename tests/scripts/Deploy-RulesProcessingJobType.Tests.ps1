# Pester 5.7.1. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Deploy-RulesProcessingJobType.Tests.ps1
# Rules Engine R1 task 700 prerequisite: scripts/rules/Deploy-RulesProcessingJobType.ps1 adds the option 9 "Rules evaluation" to the local
# choice sprk_processingjob.sprk_jobtype (ProcessingJobType.RulesEvaluation = 9). The script is written only (the live apply is task 700),
# so it is proved here with no environment and no network: the shared module's single request function (Invoke-Dv) is replaced inside the
# module by an in-memory Dataverse, and the real script runs against it end to end.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:ScriptPath = Join-Path $script:RepoRoot 'scripts' 'rules' 'Deploy-RulesProcessingJobType.ps1'
    $script:ModulePath = Join-Path $script:RepoRoot 'scripts' 'ebilling' 'EbillingSchema.psm1'
    $script:LintTestPath = Join-Path $PSScriptRoot 'Publish-SolutionComponents.Tests.ps1'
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
                        $opts = @($attr.Options)
                        # A stale metadata read: until an insert has been attempted, an option listed in HiddenUntilInsert is not shown.
                        if (-not $f.InsertAttempted) { $opts = @($opts | Where-Object { @($f.HiddenUntilInsert) -notcontains $_.Value }) }
                        return [pscustomobject]@{ OptionSet = [pscustomobject]@{ IsGlobal = [bool]$attr.Global; Name = 'new_sprk_processingjob_sprk_jobtype'; Options = @($opts | ForEach-Object {
                                        [pscustomobject]@{ Value = $_.Value; Label = [pscustomobject]@{ UserLocalizedLabel = [pscustomobject]@{ Label = $_.Label } } } }) } }
                    }
                    return [pscustomobject]@{ LogicalName = $Matches.c; AttributeType = $attr.Type }
                }
                throw "fake: unexpected GET $Path"
            }
            if ($Path -eq 'InsertOptionValue') {
                $f.InsertAttempted = $true
                if ($f.InsertError) { throw [System.Exception]::new($f.InsertError) }
                $f.Attrs["$($Body.EntityLogicalName).$($Body.AttributeLogicalName)"].Options += @{ Value = $Body.Value; Label = $Body.Label.LocalizedLabels[0].Label }
                $f.Inserts.Add([pscustomobject]@{ Body = $Body; Headers = $ExtraHeaders })
                $f.Writes.Add("option $($Body.AttributeLogicalName)=$($Body.Value)"); return $null
            }
            if ($Path -eq 'PublishXml') {
                if ($f.PublishError) { throw [System.Exception]::new($f.PublishError) }
                $f.Publishes.Add($Body.ParameterXml); return $null
            }
            throw "fake: unexpected $Method $Path"
        }
        function script:Get-DataverseToken { throw 'fake: a token must never be requested in these tests' }
    }

    # Observed on DEV 2026-12-09: 0..8, with 8 = onboarding's "Onboarding stage".
    function Get-DevOptions {
        return @(
            @{ Value = 0; Label = 'Document Save' }, @{ Value = 1; Label = 'Email Save' }, @{ Value = 2; Label = 'Share Links' }
            @{ Value = 3; Label = 'Quick Create' }, @{ Value = 4; Label = 'Profile Summary' }, @{ Value = 5; Label = 'Indexing' }
            @{ Value = 6; Label = 'Deep Analysis' }, @{ Value = 7; Label = 'Intake run' }, @{ Value = 8; Label = 'Onboarding stage' })
    }

    function New-Fake([object[]]$Options = $null, [bool]$Global = $false) {
        if ($null -eq $Options) { $Options = Get-DevOptions }
        $global:Fake = @{
            Tables = @('sprk_processingjob')
            Calls = [System.Collections.Generic.List[string]]::new(); Writes = [System.Collections.Generic.List[string]]::new()
            Publishes = [System.Collections.Generic.List[string]]::new(); Inserts = [System.Collections.Generic.List[object]]::new()
            Attrs = @{ 'sprk_processingjob.sprk_jobtype' = @{ Type = 'Picklist'; Global = $Global; Options = @($Options) } }
        }
    }

    function Get-OptionPairs {
        return @($global:Fake.Attrs['sprk_processingjob.sprk_jobtype'].Options | Sort-Object { [int]$_.Value } | ForEach-Object { "$($_.Value)=$($_.Label)" })
    }

    # Runs the real script in this process (against the in-memory Dataverse); returns its output text and exit code.
    function Invoke-Script([hashtable]$Arguments) {
        $out = & $script:ScriptPath @Arguments *>&1 | Out-String
        return [pscustomobject]@{ Out = $out; Exit = $LASTEXITCODE }
    }
}

AfterAll {
    Remove-Variable -Name Fake -Scope Global -ErrorAction SilentlyContinue
    Remove-Module EbillingSchema -Force -ErrorAction SilentlyContinue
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
        { & $script:ScriptPath -PlanOnly -Verify } | Should -Throw '*separate modes*'
    }
}

Describe '-PlanOnly: reads and reports, writes nothing' {
    It 'prints the plan and reports WOULD INSERT for a new option, with metadata reads only' {
        New-Fake
        $r = Invoke-Script @{ PlanOnly = $true }
        $r.Exit | Should -Be 0
        $r.Out | Should -Match "add 9 = 'Rules evaluation'"
        $r.Out | Should -Match 'PublishXml for sprk_processingjob only'
        $r.Out | Should -Match 'WOULD INSERT sprk_jobtype option 9 Rules evaluation'
        $r.Out | Should -Match '8=Onboarding stage'
        $global:Fake.Calls.Count | Should -BeGreaterThan 0 -Because 'it reads the environment'
        @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }).Count | Should -Be 0
        $global:Fake.Writes.Count | Should -Be 0
        $global:Fake.Publishes.Count | Should -Be 0
        Get-OptionPairs | Should -Not -Contain '9=Rules evaluation'
    }

    It '-WhatIf is the same read-only run' {
        New-Fake
        $r = Invoke-Script @{ WhatIf = $true }
        $r.Exit | Should -Be 0
        $r.Out | Should -Match 'WOULD INSERT'
        @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }).Count | Should -Be 0
        $global:Fake.Publishes.Count | Should -Be 0
    }

    It 'reports skipped (and writes nothing) when the option already exists' {
        New-Fake ((Get-DevOptions) + @(@{ Value = 9; Label = 'Rules evaluation' }))
        $r = Invoke-Script @{ PlanOnly = $true }
        $r.Exit | Should -Be 0
        $r.Out | Should -Match 'skipped  sprk_jobtype 9 Rules evaluation \(exists\)'
        $r.Out | Should -Not -Match 'WOULD INSERT'
        @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }).Count | Should -Be 0
    }

    It 'reports a conflict as an escalation (exit 2) and writes nothing (must fire)' {
        New-Fake ((Get-DevOptions) + @(@{ Value = 9; Label = 'Other' }))
        $r = Invoke-Script @{ PlanOnly = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'ESCALATION'
        @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }).Count | Should -Be 0
    }

    It 'exits 1, not 0, when the options cannot be read (must fire)' {
        New-Fake
        $global:Fake.Attrs.Clear()
        Mock Start-Sleep {} -ModuleName EbillingSchema
        $r = Invoke-Script @{ PlanOnly = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'ERROR'
        $global:Fake.Writes.Count | Should -Be 0
    }
}

Describe '-Apply: inserts once, then is idempotent' {
    It 'inserts 9 Rules evaluation into the SpaarkeMaster solution, then publishes sprk_processingjob only' {
        New-Fake
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0
        $r.Out | Should -Match 'INSERTED sprk_jobtype option 9 Rules evaluation'
        $r.Out | Should -Match 'created : 1'
        $global:Fake.Inserts.Count | Should -Be 1
        $ins = $global:Fake.Inserts[0]
        $ins.Body.EntityLogicalName | Should -Be 'sprk_processingjob'
        $ins.Body.AttributeLogicalName | Should -Be 'sprk_jobtype'
        $ins.Body.Value | Should -Be 9
        $ins.Body.Label.LocalizedLabels[0].Label | Should -Be 'Rules evaluation'
        $ins.Body.SolutionUniqueName | Should -Be 'SpaarkeMaster'
        $ins.Headers['MSCRM.SolutionUniqueName'] | Should -Be 'SpaarkeMaster'
        $global:Fake.Publishes.Count | Should -Be 1
        $global:Fake.Publishes[0] | Should -Be '<importexportxml><entities><entity>sprk_processingjob</entity></entities></importexportxml>'
    }

    It 'passes a different solution through the same way the siblings do' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true; SolutionUniqueName = 'OtherSolution' }
        $global:Fake.Inserts[0].Body.SolutionUniqueName | Should -Be 'OtherSolution'
        $global:Fake.Inserts[0].Headers['MSCRM.SolutionUniqueName'] | Should -Be 'OtherSolution'
    }

    It 'adds exactly one option and leaves every existing option (including 8) as it was (negative)' {
        New-Fake
        $before = Get-OptionPairs
        $null = Invoke-Script @{ Apply = $true }
        $after = Get-OptionPairs
        $after.Count | Should -Be ($before.Count + 1)
        $after | Should -Be @($before + '9=Rules evaluation')
        $global:Fake.Writes.Count | Should -Be 1
    }

    It 'does not define value 8 when onboarding has not (must not fire)' {
        New-Fake @((Get-DevOptions | Where-Object { $_.Value -lt 8 }))
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0
        Get-OptionPairs | Should -Not -Contain '8=Onboarding stage'
        @($global:Fake.Attrs['sprk_processingjob.sprk_jobtype'].Options | Where-Object { $_.Value -eq 8 }).Count | Should -Be 0
        @($global:Fake.Attrs['sprk_processingjob.sprk_jobtype'].Options | Where-Object { $_.Value -eq 9 }).Count | Should -Be 1
    }

    It 'a second run writes nothing and publishes nothing, and exits 0 (idempotent)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Writes.Clear(); $global:Fake.Publishes.Clear(); $global:Fake.Inserts.Clear()
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0
        $global:Fake.Writes.Count | Should -Be 0
        $global:Fake.Publishes.Count | Should -Be 0
        $r.Out | Should -Match 'created : 0'
        $r.Out | Should -Match 'skipped : 1'
    }

    It 'already present with the same label: does nothing and exits 0' {
        New-Fake ((Get-DevOptions) + @(@{ Value = 9; Label = 'Rules evaluation' }))
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0
        @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }).Count | Should -Be 0 -Because 'no insert and no publish'
        $r.Out | Should -Match 'nothing to publish'
    }

    It 'treats a create refusal ("already exists") after a stale read as present, without publishing' {
        New-Fake ((Get-DevOptions) + @(@{ Value = 9; Label = 'Rules evaluation' }))
        $global:Fake.HiddenUntilInsert = @(9)
        $global:Fake.InsertError = 'API error (POST InsertOptionValue) HTTP 400: 0x80048403 option already exists'
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0
        $r.Out | Should -Match 'found via create refusal'
        $global:Fake.Writes.Count | Should -Be 0
        $global:Fake.Publishes.Count | Should -Be 0
    }

    It 'a failed insert exits 1 and publishes nothing (must fire)' {
        New-Fake
        $global:Fake.InsertError = 'API error (POST InsertOptionValue) HTTP 403: privilege missing'
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'ERROR'
        $global:Fake.Publishes.Count | Should -Be 0
    }

    It 'a failed publish after the insert exits 1 and says the option is in (must fire)' {
        New-Fake
        $global:Fake.PublishError = 'API error (POST PublishXml) HTTP 500: boom'
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'was inserted, but publishing sprk_processingjob failed'
        $global:Fake.Inserts.Count | Should -Be 1
    }
}

Describe 'conflicts stop with exit 2 and change nothing (must fire)' {
    It 'value 9 already labelled something else' {
        New-Fake ((Get-DevOptions) + @(@{ Value = 9; Label = 'Other' }))
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'ESCALATION'
        $r.Out | Should -Match "value 9 is labelled 'Other'"
        $global:Fake.Writes.Count | Should -Be 0
        $global:Fake.Publishes.Count | Should -Be 0
        Get-OptionPairs | Should -Contain '9=Other'
    }

    It 'value 9 labelled with the same words in another case is a different label' {
        New-Fake ((Get-DevOptions) + @(@{ Value = 9; Label = 'Rules Evaluation' }))
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $global:Fake.Writes.Count | Should -Be 0
        $global:Fake.Publishes.Count | Should -Be 0
    }

    It 'the label Rules evaluation already sits on another value (10)' {
        New-Fake ((Get-DevOptions) + @(@{ Value = 10; Label = 'Rules evaluation' }))
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match "label 'Rules evaluation' as value 10"
        $global:Fake.Writes.Count | Should -Be 0
        $global:Fake.Publishes.Count | Should -Be 0
    }

    It 'the label sits on onboarding value 8: refused, and 8 is not relabelled' {
        $opts = @(Get-DevOptions | Where-Object { $_.Value -lt 8 }) + @(@{ Value = 8; Label = 'Rules evaluation' })
        New-Fake $opts
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $global:Fake.Writes.Count | Should -Be 0
        Get-OptionPairs | Should -Contain '8=Rules evaluation'
    }

    It 'the choice is a global one: refused, nothing written' {
        New-Fake -Global $true
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'GLOBAL choice'
        $global:Fake.Writes.Count | Should -Be 0
        $global:Fake.Publishes.Count | Should -Be 0
    }
}

Describe '-Verify' {
    It 'names the gap before -Apply and passes after it, writing nothing itself' {
        New-Fake
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match "sprk_processingjob.sprk_jobtype has no option 9 'Rules evaluation'"
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Calls.Clear()
        $r2 = Invoke-Script @{ Verify = $true }
        $r2.Exit | Should -Be 0
        $r2.Out | Should -Match 'PASS'
        @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }).Count | Should -Be 0
    }

    It 'reports value 9 under another label (must fire)' {
        New-Fake ((Get-DevOptions) + @(@{ Value = 9; Label = 'Other' }))
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match "value 9 is labelled 'Other'"
    }

    It 'reports the label on another value (must fire)' {
        New-Fake ((Get-DevOptions) + @(@{ Value = 10; Label = 'Rules evaluation' }))
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'as value 10'
    }

    It 'says the options could not be read, rather than passing, when the read fails (must fire)' {
        New-Fake
        $global:Fake.Attrs.Clear()
        Mock Start-Sleep {} -ModuleName EbillingSchema
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'options could not be read'
        $r.Out | Should -Not -Match 'PASS'
    }

    It 'does not require onboarding value 8 (must not fire)' {
        New-Fake ((Get-DevOptions | Where-Object { $_.Value -lt 8 }) + @(@{ Value = 9; Label = 'Rules evaluation' }))
        (Invoke-Script @{ Verify = $true }).Exit | Should -Be 0
    }
}

Describe 'script text' {
    It 'never deletes, updates or relabels an option, and writes no row' {
        $script:Text | Should -Not -Match 'UpdateOptionValue|DeleteOptionValue|OrderOption'
        $script:Text | Should -Not -Match "-Method\s+'?(PUT|PATCH|DELETE)"
        $script:Text | Should -Not -Match 'sprk_processingjobs\b'
    }

    It 'uses InsertOptionValue and the entity-scoped publish, and prints no secret' {
        $script:Text | Should -Match "Invoke-Dv -Path 'InsertOptionValue'"
        $script:Text | Should -Match '<entity>\$Table</entity>'
        $script:Text | Should -Not -Match '(?i)client_?secret|password|apikey|accountkey|SharedAccessKey'
        $script:Text | Should -Not -Match '(?i)Write-Host[^\r\n]*(token|bearer)'
    }

    It 'passes the scoped-publish lint (the banned forms of Publish-SolutionComponents.Tests.ps1, D-83)' {
        # Read the live list from the lint test, so a form added there is applied here too.
        $lint = Get-Content -Raw $script:LintTestPath
        $block = [regex]::Match($lint, '(?s)\$script:BannedPatterns = @\((?<b>.*?)\r?\n    \)').Groups['b'].Value
        $patterns = @([regex]::Matches($block, "(?m)^\s*'(?<p>[^']+)'") | ForEach-Object { $_.Groups['p'].Value })
        $patterns.Count | Should -BeGreaterOrEqual 10 -Because 'the banned list must have been read, or this lint proves nothing'
        foreach ($pt in $patterns) {
            $script:Text | Should -Not -Match "(?im)$pt" -Because "banned form '$pt'"
        }
        # And the one publish it does make is the scoped one.
        $script:Text | Should -Match "'PublishXml'"
    }

    It 'fires the lint on a tenant-wide publish (must fire: the check is not vacuous)' {
        $lint = Get-Content -Raw $script:LintTestPath
        $block = [regex]::Match($lint, '(?s)\$script:BannedPatterns = @\((?<b>.*?)\r?\n    \)').Groups['b'].Value
        $patterns = @([regex]::Matches($block, "(?m)^\s*'(?<p>[^']+)'") | ForEach-Object { $_.Groups['p'].Value })
        $bad = 'Invoke-Dv -Path ''Publish' + 'AllXml'' -Method POST'
        @($patterns | Where-Object { $bad -match "(?im)$_" }).Count | Should -BeGreaterThan 0
    }
}
