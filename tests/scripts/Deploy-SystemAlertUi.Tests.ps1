#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0.0' }
# scripts/Deploy-SystemAlertUi.ps1 stops when a view or the form it would rewrite has an unpublished change (admin-monitoring-list-r1).
# The script runs in dry-run mode against a test double of az and Invoke-RestMethod: no network, no token.

Describe 'Deploy-SystemAlertUi: unpublished changes on the table' {
    BeforeAll {
        $script:Target = Join-Path $PSScriptRoot '../../scripts/Deploy-SystemAlertUi.ps1'
        $script:TableId = '11111111-1111-1111-1111-111111111111'
        $script:ViewId = '22222222-2222-2222-2222-222222222222'
        $script:FormId = '33333333-3333-3333-3333-333333333333'
        $source = Join-Path $PSScriptRoot '../../src/dataverse/solutions/SpaarkeMaster/Entities/sprk_systemalert/FormXml/main/{9bbe5f20-b2fe-4c12-a8ec-0496ea128492}.xml'
        $script:SourceForm = ([xml](Get-Content -LiteralPath $source -Raw)).SelectSingleNode('/forms/systemform/form').OuterXml

        # Dataverse as it is right after the table was created: its generated view and form, which the script rewrites.
        function Invoke-DryRun([hashtable]$Saved = @{}, [hashtable]$Mode = @{}) {
            $global:AlertUiFake = @{ TableId = $TableId; ViewId = $ViewId; FormId = $FormId; Saved = $Saved; Writes = 0 }
            function global:az { 'test-token' }
            function global:Invoke-RestMethod {
                param($Method, $Uri, $Headers, $Body, $ContentType, $TimeoutSec)
                $f = $global:AlertUiFake
                if ("$Method" -ne 'Get') { $f.Writes++; return }
                if ($Uri -match "LogicalName='(\w+)'\)/Microsoft.Dynamics.CRM.StringAttributeMetadata") {
                    $format = if ($f.Saved.TextColumn -eq $Matches[1]) { 'Text' } else { @{ sprk_link = 'Url'; sprk_whattodo = 'TextArea' }[$Matches[1]] }
                    return [pscustomobject]@{ FormatName = [pscustomobject]@{ Value = $format } }
                }
                $unpublished = $Uri -match 'RetrieveUnpublished'
                $columns = 'sprk_name', 'sprk_severity', 'sprk_area', 'sprk_whattodo', 'sprk_link', 'sprk_alertstatus', 'sprk_handledby', 'sprk_note', 'sprk_firstseen',
                    'sprk_lastseen', 'sprk_timesseen', 'sprk_affected', 'sprk_reasoncode', 'sprk_correlationid', 'sprk_key'
                $rows = switch -Regex ($Uri) {
                    '/Attributes\?' { $columns | ForEach-Object { [pscustomobject]@{ LogicalName = $_ } }; break }
                    '/EntityDefinitions\?' { [pscustomobject]@{ LogicalName = 'sprk_systemalert'; MetadataId = $f.TableId; ObjectTypeCode = 10999 }; break }
                    '/solutions\?' { [pscustomobject]@{ solutionid = [guid]::NewGuid() }; break }
                    '/appmodules\?' { [pscustomobject]@{ appmoduleid = [guid]::NewGuid(); name = 'App' }; break }
                    '/RetrieveAppComponents' { [pscustomobject]@{ componenttype = 1; objectid = $f.TableId }; break }
                    '/sitemaps' { [pscustomobject]@{ sitemapid = [guid]::NewGuid(); sitemapxml = '<SiteMap><Area Id="a"><Group Id="group_admin"><SubArea Id="x" Entity="account" /></Group></Area></SiteMap>' }; break }
                    '/savedqueries' {
                        [pscustomobject]@{
                            savedqueryid = $f.ViewId; name = 'Active System Alerts'; isdefault = $true; statecode = 0; layoutxml = '<grid><row /></grid>'
                            fetchxml = '<fetch><entity name="sprk_systemalert" /></fetch>'; modifiedon = $(if ($unpublished -and $f.Saved.View) { '2026-01-02' } else { '2026-01-01' })
                        }
                        if ($f.Saved.OtherHeldView) {
                            [pscustomobject]@{ savedqueryid = [guid]::NewGuid(); name = 'Held e-mails'; isdefault = $false; statecode = 0; layoutxml = '<grid><row /></grid>'; fetchxml = '<fetch><entity name="sprk_systemalert" /></fetch>'; modifiedon = '2026-01-01' }
                        }
                        break
                    }
                    '/systemforms' {
                        if ($f.Saved.FormXml) { [pscustomobject]@{ formid = $f.FormId; name = 'System Alert'; formxml = $f.Saved.FormXml }; break }
                        [pscustomobject]@{ formid = $f.FormId; name = 'Information'; formxml = $(if ($unpublished -and $f.Saved.Form) { '<form><tabs><tab /></tabs></form>' } else { '<form><tabs /></form>' }) }; break }
                    '/savedqueryvisualizations' { break }
                    default { throw "the test double has no answer for $Uri" }
                }
                return [pscustomobject]@{ value = @($rows) }
            }
            try { $output = & $Target -EnvironmentUrl 'https://example.test' @Mode *>&1 | Out-String; return @{ Exit = $LASTEXITCODE; Output = $output } }
            finally { Remove-Item function:global:az, function:global:Invoke-RestMethod }
        }
    }
    AfterAll { Remove-Variable AlertUiFake -Scope Global -ErrorAction SilentlyContinue }

    It 'plans the rewrite when nothing is pending' {
        $run = Invoke-DryRun
        $run.Output | Should -Match "view 'Active system alerts': update"
        $run.Output | Should -Match 'DRY RUN \(nothing written\)'
        $run.Exit | Should -Be 0
    }

    It 'plans the view of held e-mails, and leaves those rows out of the default view' {
        $run = Invoke-DryRun
        $run.Output | Should -Match "view 'Held e-mails': create"
        $run.Output | Should -Match "'Active system alerts': update .*'Key not-like communications:held-email:%'"
        $global:AlertUiFake.Writes | Should -Be 0
    }

    # The alert's link opens the view by its id, and the views filter by the key: both also stand in the BFF.
    It 'uses the view id and the key of the BFF' {
        $codes = Get-Content (Join-Path $PSScriptRoot '../../src/server/api/Sprk.Bff.Api/Services/SystemAlerts/SystemAlertCodes.cs') -Raw
        $codes -match 'HeldEmailsViewId = "([0-9a-f-]{36})"' | Should -BeTrue
        $inCode = $Matches[1]
        $codes | Should -Match 'SystemAlertArea\.Communications,\s+kind: "held-email"'
        $source = Get-Content $Target -Raw
        $source | Should -Match "\`$HeldEmailKeys = 'communications:held-email:%'"
        $source | Should -Match "Key = 'held-emails'; Name = 'Held e-mails'.*FixedId = \`$true"
        [regex]::Match($source, '(?s)function New-StableGuid.*?\n\}').Value | Invoke-Expression
        New-StableGuid 'view/held-emails' | Should -Be $inCode
    }

    It 'needs the column <Column> to have the format <Format>' -ForEach @(
        @{ Column = 'sprk_link'; Format = 'Url' }
        @{ Column = 'sprk_whattodo'; Format = 'TextArea' }
    ) {
        $dry = Invoke-DryRun @{ TextColumn = $Column }
        $dry.Output | Should -Match "$Column is 'Text', expected $Format"
        $dry.Exit | Should -Be 0
        $global:AlertUiFake.Writes | Should -Be 0
        $verify = Invoke-DryRun @{ TextColumn = $Column } @{ Verify = $true }
        $verify.Output | Should -Match "FAIL .*$Column is 'Text', expected $Format"
        $verify.Exit | Should -Be 1
        (Invoke-DryRun).Output | Should -Not -Match "expected $Format"
    }

    It 'writes the form of the solution source' {
        $ast = [System.Management.Automation.Language.Parser]::ParseFile((Resolve-Path $Target), [ref]$null, [ref]$null)
        $ast.EndBlock.Statements | Where-Object {
            ($_ -is [System.Management.Automation.Language.AssignmentStatementAst] -and "$($_.Left)" -in '$NoteText', '$AffectedText', '$EditableFields', '$ClassId', '$FormFields', '$FormSections') -or
            ($_ -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $_.Name -in 'New-StableGuid', 'Format-Xml', 'New-FormXml')
        } | ForEach-Object { . ([scriptblock]::Create($_.Extent.Text)) }
        ([xml](New-FormXml)).OuterXml | Should -BeExactly $SourceForm
    }

    # The script's own check has to pass on it, and on nothing less.
    It 'accepts the form of the solution source' {
        $run = Invoke-DryRun @{ FormXml = $SourceForm }
        $run.Output | Should -Match "OK +form 'System Alert'"
        $run.Output | Should -Not -Match 'rewrite as'
    }

    It 'rewrites a form whose <Case>' -ForEach @(
        @{ Case = 'note label lacks the text'; Old = "Note (don't enter client or matter names)"; New = 'Note'; Expected = 'the label of the field sprk_note does not say' }
        @{ Case = '"affected" label lacks the text'; Old = "Affected (may include records you can't open)"; New = 'Affected'; Expected = 'the label of the field sprk_affected does not say' }
        @{ Case = '"what to do" has the control of one line'; Old = '{E0DECE4B-6FC8-4A8F-A065-082708572369}" datafieldname="sprk_whattodo"'; New = '{4273EDBD-AC1D-40D3-9FB2-095C621B552D}" datafieldname="sprk_whattodo"'; Expected = 'sprk_whattodo has one line' }
        @{ Case = '"what to do" has one row'; Old = '{0dc53fc9-dd77-ea63-6738-12bd22f32af1}" showlabel="true" rowspan="4"'; New = '{0dc53fc9-dd77-ea63-6738-12bd22f32af1}" showlabel="true" rowspan="1"'; Expected = 'sprk_whattodo has one line' }
    ) {
        $SourceForm.Contains($Old) | Should -BeTrue
        $run = Invoke-DryRun @{ FormXml = $SourceForm.Replace($Old, $New) }
        $run.Output | Should -Match "rewrite as 'System Alert' \(.*$Expected"
    }

    It 'stops when another view has the name of the view the link opens' {
        $run = Invoke-DryRun @{ OtherHeldView = $true }
        $run.Exit | Should -Be 2
        $run.Output | Should -Match "another view of sprk_systemalert is named 'Held e-mails'"
    }

    It 'stops when the <What> it would rewrite has an unpublished change' -ForEach @(
        @{ What = 'view'; Id = '22222222-2222-2222-2222-222222222222' }
        @{ What = 'form'; Id = '33333333-3333-3333-3333-333333333333' }
    ) {
        $run = Invoke-DryRun @{ $What = $true }
        $run.Exit | Should -Be 2
        $run.Output | Should -Match "STOPPED: sprk_systemalert has unpublished changes .*$Id"
        $global:AlertUiFake.Writes | Should -Be 0
    }
}

Describe 'Set-SystemAlertSchema: the format of a text column' {
    BeforeAll {
        $path = Join-Path $PSScriptRoot '../../scripts/Set-SystemAlertSchema.ps1'
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($path, [ref]$null, [ref]$null)
        # Only the functions under test and the column list; the script itself is not run.
        $wanted = 'S', 'Mm', 'Dtm', 'I', 'C', 'L', 'Format-OnOff', 'Get-SettingDifference', 'Set-ColumnSettings'
        $ast.FindAll({ $args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true) |
            Where-Object { $wanted -contains $_.Name } | ForEach-Object { . ([scriptblock]::Create($_.Extent.Text)) }
        $ast.EndBlock.Statements | Where-Object { $_ -is [System.Management.Automation.Language.AssignmentStatementAst] -and "$($_.Left)" -in '$Table', '$PrimaryColumn', '$AreaLabels', '$SeverityLabels', '$StatusLabels', '$Columns', '$Cast' } |
            ForEach-Object { . ([scriptblock]::Create($_.Extent.Text)) }
        function Get-DvOrNull($Path, $Retries) { $script:Live }
        function Invoke-WhilePropagating([scriptblock]$Action) { & $Action }
        function Invoke-Dv($Path, $Method, $Body, $ExtraHeaders) { $script:Sent += "$Method $($Body.FormatName.Value)"; $script:Live = [pscustomobject]$Body }
    }

    It 'sets <Format> on <Column> once' -ForEach @(
        @{ Column = 'sprk_whattodo'; Format = 'TextArea' }
        @{ Column = 'sprk_link'; Format = 'Url' }
    ) {
        $spec = $Columns | Where-Object { $_.N -eq $Column }
        $State = @{ Changed = [System.Collections.Generic.List[string]]::new() }
        $DryRun = $false
        $script:Sent = @()
        $script:Live = [pscustomobject]@{ IsAuditEnabled = [pscustomobject]@{ Value = $true }; MaxLength = $spec.Max; Format = 'Text'; FormatName = [pscustomobject]@{ Value = 'Text' } }
        Set-ColumnSettings $spec
        Set-ColumnSettings $spec
        $Sent | Should -Be @("PUT $Format")
        $State.Changed | Should -Be @("sprk_systemalert.$Column format $Format")
    }

    It 'leaves the format of the other text columns alone' {
        @($Columns | Where-Object { $_.Format } | ForEach-Object { $_.N }) | Should -Be @('sprk_whattodo', 'sprk_link')
    }
}
