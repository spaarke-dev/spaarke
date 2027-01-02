#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0.0' }
<#
    Add-DocketingRequestType.ps1 against an in-memory Dataverse: what it writes, what it refuses, and what -Verify checks.
    Runs offline: the shared module's request function (Invoke-Dv) and its token function are replaced inside the module.
#>
BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:ScriptPath = Join-Path $script:RepoRoot 'scripts' 'Add-DocketingRequestType.ps1'
    Import-Module (Join-Path $script:RepoRoot 'scripts' 'ebilling' 'EbillingSchema.psm1') -Force

    $null = & (Get-Module EbillingSchema) {
        function script:Invoke-Dv {
            param([string]$Path, [string]$Method = 'GET', $Body = $null, [hashtable]$ExtraHeaders = @{}, [switch]$NoRetry)
            $f = $global:Dkt
            if ($Method -ne 'GET') { $f.Writes.Add("$Path $(if ($Body.ParameterXml) { $Body.ParameterXml } else { $Body.EntityLogicalName })") }
            if ($Path -eq 'InsertOptionValue') {
                $f.InsertTried = $true
                if ($f.InsertError) { throw [System.Exception]::new($f.InsertError) }
                $f.Choices[$Body.AttributeLogicalName] += @{ Value = $Body.Value; Label = $Body.Label.LocalizedLabels[0].Label }
                $f.Solutions.Add("$($Body.SolutionUniqueName)/$($ExtraHeaders['MSCRM.SolutionUniqueName'])")
                return
            }
            if ($Path -eq 'PublishXml') {
                if ($f.PublishError) { throw [System.Exception]::new($f.PublishError) }
                return
            }
            if ($Method -eq 'GET' -and $Path -match "Attributes\(LogicalName='(?<c>\w+)'\)/Microsoft.Dynamics.CRM.PicklistAttributeMetadata") {
                $column = $Matches.c
                if ($f.ReadError -eq $column) { throw [System.Exception]::new('HTTP 403: x') }
                if (-not $f.Choices.ContainsKey($column)) { $e = [System.Exception]::new('HTTP 404: does not exist'); $e.Data['Status'] = 404; throw $e }
                $seen = @($f.Choices[$column] | Where-Object { $f.InsertTried -or -not $f.Stale -or $_.Value -ne 100000004 })
                return [pscustomobject]@{ OptionSet = [pscustomobject]@{ IsGlobal = ($f.Global -eq $column); Name = 'choice'; Options = @($seen | ForEach-Object {
                                [pscustomobject]@{ Value = $_.Value; Label = [pscustomobject]@{ UserLocalizedLabel = [pscustomobject]@{ Label = $_.Label } } } }) } }
            }
            throw "fake: unexpected $Method $Path"
        }
        function script:Get-DataverseToken { throw 'fake: a token must never be requested in these tests' }
    }

    $script:Request = 'sprk_requesttype'
    $script:Mailbox = 'sprk_intakedefaultrequesttype'
    $script:Ours = @{ Value = 100000004; Label = 'Docketing' }
    function script:Four {
        @(@{ Value = 100000000; Label = 'NDA Assessment' }, @{ Value = 100000001; Label = 'Invention Submission' },
            @{ Value = 100000002; Label = 'Policy Question' }, @{ Value = 100000003; Label = 'Trademark Search' })
    }
    function script:Run([hashtable]$Mode = @{}) {
        $out = & $script:ScriptPath -EnvironmentUrl 'https://x' @Mode 6>&1 | Out-String
        @{ Exit = $LASTEXITCODE; Out = $out }
    }
    function script:Pairs([string]$Column) { @($global:Dkt.Choices[$Column] | ForEach-Object { "$($_.Value)=$($_.Label)" }) }
}
AfterAll {
    Remove-Variable Dkt -Scope Global -ErrorAction SilentlyContinue
    Remove-Module EbillingSchema -Force -ErrorAction SilentlyContinue
}

Describe 'Add-DocketingRequestType' {
    BeforeEach {
        Mock Start-Sleep {} -ModuleName EbillingSchema
        $global:Dkt = @{
            Choices = @{ $Request = (Four); $Mailbox = (Four) }
            Writes = [System.Collections.Generic.List[string]]::new(); Solutions = [System.Collections.Generic.List[string]]::new()
        }
    }

    It 'without a mode names both inserts and writes nothing' {
        $r = Run
        $r.Exit | Should -Be 0
        [regex]::Matches($r.Out, 'WOULD').Count | Should -Be 2
        $global:Dkt.Writes.Count | Should -Be 0
    }

    It 'refuses -Apply together with -Verify, and has no default environment' {
        { & $script:ScriptPath -EnvironmentUrl 'https://x' -Apply -Verify } | Should -Throw '*separate modes*'
        $url = (Get-Command $script:ScriptPath).Parameters['EnvironmentUrl']
        @($url.Attributes | Where-Object { $_ -is [System.Management.Automation.ParameterAttribute] -and $_.Mandatory }).Count | Should -Be 1
    }

    It '-Apply adds the one option to both choices, publishes each table, and writes nothing the second time' {
        (Run @{ Apply = $true }).Exit | Should -Be 0
        foreach ($column in $Request, $Mailbox) {
            Pairs $column | Should -Be @('100000000=NDA Assessment', '100000001=Invention Submission', '100000002=Policy Question', '100000003=Trademark Search', '100000004=Docketing')
        }
        $global:Dkt.Solutions | Should -Be @('SpaarkeMaster/SpaarkeMaster', 'SpaarkeMaster/SpaarkeMaster')
        $global:Dkt.Writes | Should -Be @(
            'InsertOptionValue sprk_servicerequest'
            'PublishXml <importexportxml><entities><entity>sprk_servicerequest</entity></entities></importexportxml>'
            'InsertOptionValue sprk_communicationaccount'
            'PublishXml <importexportxml><entities><entity>sprk_communicationaccount</entity></entities></importexportxml>')
        $global:Dkt.Writes.Clear()
        (Run @{ Apply = $true }).Exit | Should -Be 0
        $global:Dkt.Writes.Count | Should -Be 0
    }

    It '-Apply adds only the one that is missing' {
        $global:Dkt.Choices[$Request] += $Ours
        (Run @{ Apply = $true }).Exit | Should -Be 0
        $global:Dkt.Writes[0] | Should -Be 'InsertOptionValue sprk_communicationaccount'
        $global:Dkt.Writes.Count | Should -Be 2
    }

    It 'goes on without the mailbox choice, and -Verify passes without it' {
        $global:Dkt.Choices.Remove($Mailbox)
        $r = Run @{ Apply = $true }
        $r.Exit | Should -Be 0
        $r.Out | Should -Match 'Add-IntakeMailboxColumns'
        $global:Dkt.Writes.Count | Should -Be 2
        (Run @{ Verify = $true }).Exit | Should -Be 0
    }

    It 'refuses a conflict in either choice before it writes to any: <Name>' -ForEach @(
        @{ Name = 'another label at the value'; More = @{ Value = 100000004; Label = 'Other' } }
        @{ Name = 'the label in another case at the value'; More = @{ Value = 100000004; Label = 'docketing' } }
        @{ Name = 'the label on another value'; More = @{ Value = 100000005; Label = 'Docketing' } }
    ) {
        foreach ($column in $Request, $Mailbox) {
            $global:Dkt.Choices = @{ $Request = (Four); $Mailbox = (Four) }
            $global:Dkt.Choices[$column] += $More
            foreach ($mode in @{}, @{ Apply = $true }, @{ Verify = $true }) { (Run $mode).Exit | Should -Be 2 }
        }
        $global:Dkt.Writes.Count | Should -Be 0
    }

    It 'refuses a global choice before it writes to any' {
        $global:Dkt.Global = $Mailbox
        (Run @{ Apply = $true }).Exit | Should -Be 2
        $global:Dkt.Writes.Count | Should -Be 0
    }

    It 'exits 1 and writes nothing when <Name>' -ForEach @(
        @{ Name = 'the request type does not exist'; Missing = $true }
        @{ Name = 'the mailbox choice cannot be read'; Missing = $false }
    ) {
        if ($Missing) { $global:Dkt.Choices.Remove($Request) } else { $global:Dkt.ReadError = $Mailbox }
        foreach ($mode in @{ Apply = $true }, @{ Verify = $true }) { (Run $mode).Exit | Should -Be 1 }
        $global:Dkt.Writes.Count | Should -Be 0
    }

    It 'stops at a failed insert' {
        $global:Dkt.InsertError = 'HTTP 403: privilege missing'
        (Run @{ Apply = $true }).Exit | Should -Be 1
        $global:Dkt.Writes | Should -Be @('InsertOptionValue sprk_servicerequest')
    }

    It 'says which table to publish by hand when a publish fails' {
        $global:Dkt.PublishError = 'HTTP 500: x'
        $r = Run @{ Apply = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'publish sprk_servicerequest by hand'
    }

    It 'accepts an insert refused as a duplicate after a stale read' {
        foreach ($column in $Request, $Mailbox) { $global:Dkt.Choices[$column] += $Ours }
        $global:Dkt.Stale = $true
        $global:Dkt.InsertError = 'HTTP 400: 0x80048403 option already exists'
        (Run @{ Apply = $true }).Exit | Should -Be 0
        @($global:Dkt.Writes | Where-Object { $_ -like 'Publish*' }).Count | Should -Be 0
    }

    It '-Verify fails until both have the option, and writes nothing' {
        (Run @{ Verify = $true }).Exit | Should -Be 1
        $global:Dkt.Choices[$Request] += $Ours
        $r = Run @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'GAP\s+sprk_communicationaccount'
        $global:Dkt.Choices[$Mailbox] += $Ours
        (Run @{ Verify = $true }).Exit | Should -Be 0
        $global:Dkt.Writes.Count | Should -Be 0
    }

    It 'agrees with the run handler, and both choices of the solution source have the same options' {
        Get-Content -Raw (Join-Path $RepoRoot 'src/server/api/Sprk.Bff.Api/Services/Intake/IntakeRunJobHandler.cs') | Should -Match '\[100000004\] = '
        $options = foreach ($choice in @(@('sprk_ServiceRequest', 'sprk_servicerequest_sprk_requesttype'), @('sprk_CommunicationAccount', 'sprk_communicationaccount_sprk_intakedefaultrequesttype'))) {
            [xml]$xml = Get-Content -Raw (Join-Path $RepoRoot "src/dataverse/solutions/SpaarkeMaster/Entities/$($choice[0])/Entity.xml")
            (@($xml.SelectNodes("//optionset[@Name='$($choice[1])']/options/option") | ForEach-Object { "$($_.value)=$($_.labels.label.description)" }) -join '|')
        }
        $options[0] | Should -BeLike '*|100000004=Docketing'
        $options[1] | Should -BeExactly $options[0]
    }

    It 'Set-ChildRecordCreatorContactSchema.ps1 accepts the request type with and without Docketing, and nothing else' {
        # The real comparison of that script, with its reads replaced.
        $tree = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $RepoRoot 'scripts/Set-ChildRecordCreatorContactSchema.ps1'), [ref]$null, [ref]$null)
        $function = $tree.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Get-Column' }, $true)
        $map = $tree.Find({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and "$($n.Left)" -eq '$RequestTypeOptions' }, $true)
        function AttrBase { 'x' }
        function TypedAttrPath { 'x' }
        function Try-DvGet { [pscustomobject]@{ AttributeType = 'Picklist' } }
        function Invoke-DvGet {
            [pscustomobject]@{ OptionSet = [pscustomobject]@{ IsGlobal = $false; Options = @($found | ForEach-Object {
                            [pscustomobject]@{ Value = $_.Value; Label = [pscustomobject]@{ UserLocalizedLabel = [pscustomobject]@{ Label = $_.Label } } } }) } }
        }
        $AttributeTypeOf = @{ Picklist = 'Picklist' }
        . ([scriptblock]::Create($map.Extent.Text))
        . ([scriptblock]::Create($function.Extent.Text))
        $spec = @{ Kind = 'Picklist' }

        foreach ($found in @((Four), ((Four) + $Ours))) { @((Get-Column $spec).Problems).Count | Should -Be 0 }
        foreach ($found in @(@((Four) | Select-Object -Skip 1), ((Four) + @{ Value = 100000004; Label = 'Other' }), ((Four) + $Ours + @{ Value = 100000005; Label = 'New' }))) {
            @((Get-Column $spec).Problems).Count | Should -Be 1
        }
    }
}
