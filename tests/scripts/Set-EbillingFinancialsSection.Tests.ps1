# Pester 5.7.1. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Set-EbillingFinancialsSection.Tests.ps1
# ebilling-r1 tasks 200 / 206. Set-EbillingFinancialsSection.ps1 places the RecordSection control (Financials) and the editable Accruals
# section on the live Matter and Project main forms and takes the Matter form's SubgridRollup handlers off. The script begins with
# `using module` and runs against an environment,
# so its functions and constants are lifted out of its syntax tree (as Remove-EbillingInvoiceExtractionFormControls.Tests.ps1 does) and run
# against a stateful test double of the Dataverse calls: no environment, no network.
#   T1  the pure transform: the section, the control description, the handlers and library, nothing else; idempotent; the shapes it refuses;
#   T2  the default mode is read-only;
#   T3  -Verify fails until both forms are placed;
#   T4  -Apply: dev only; edits both forms, backs them up, publishes both tables once; idempotent; -WhatIf writes nothing; pending
#       changes on a target form are never overwritten; foreign pending items refuse unless -AllowPendingCollateral;
#   T5  structure: reads through Read-Dv, writes only behind Confirm-Write, no REST call of its own, Consistency: Strong;
#   Task 206 (EB-D-280) cases sit in T1 (layout order, the accruals section, the refusals), T2 / T3 / T4 (column pre-check, old-shape rebuild).
#   T6  the SpaarkeMaster form source (each form and its _managed copy) is in the placed shape.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:ScriptPath = Join-Path $script:RepoRoot 'scripts' 'ebilling' 'Set-EbillingFinancialsSection.ps1'

    $tokens = $null; $errors = $null
    $script:Ast = [System.Management.Automation.Language.Parser]::ParseFile($script:ScriptPath, [ref]$tokens, [ref]$errors)
    if ($errors.Count -gt 0) { throw "The script does not parse: $($errors[0].Message)" }

    $wantedVariables = 'DevHost', 'SectionName', 'ControlName', 'TextClassId', 'PcfClassId', 'FinanceFields', 'RollupFunction', 'RollupLibrary', 'LayoutJson',
        'RefreshApiPath', 'RefreshEntityPathMap', 'ReloadOnChangeColumn', 'ExpectedForms', 'Tables', 'AccrualSectionName', 'MoneyClassId', 'DateClassId', 'AccrualFields', 'AccrualNames', 'ReloadControlId'
    $wantedFunctions = 'Get-PreflightRefusals', 'Set-SortedAttribute', 'ConvertTo-CanonicalXml', 'Get-ControlId', 'Get-ParameterXml', 'Get-ControlDescriptionXml', 'Get-RowsXml',
        'Get-AccrualLabel', 'Get-ReloadCellXml', 'Get-AccrualSectionXml', 'Get-RequiredColumns', 'Import-Fragment', 'Remove-OwnedParts', 'Test-OnlyOwnedPartsChanged', 'ConvertTo-FormWithFinancialsSection', 'Test-Placed',
        'Read-Dv', 'ConvertTo-FormId', 'Get-ColumnReport', 'Write-ColumnReport', 'Get-State', 'Write-State', 'Get-PublishContext',
        'Get-CollateralItemId', 'Get-PendingReport', 'Write-PendingReport', 'Test-AllPlaced', 'Get-ApplyBlockers', 'Get-VerifyProblems',
        'Save-Backup', 'Edit-Forms', 'Publish-Tables', 'Invoke-Placement', 'Get-ErrorTrailer'

    $pieces = [System.Collections.Generic.List[string]]::new()
    $found = [System.Collections.Generic.List[string]]::new()
    foreach ($statement in $script:Ast.EndBlock.Statements) {
        if ($statement -is [System.Management.Automation.Language.AssignmentStatementAst] -and
            $statement.Left -is [System.Management.Automation.Language.VariableExpressionAst] -and
            $statement.Left.VariablePath.UserPath -in $wantedVariables) {
            $pieces.Add($statement.Extent.Text); $found.Add($statement.Left.VariablePath.UserPath)
        }
        elseif ($statement -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $statement.Name -in $wantedFunctions) {
            $pieces.Add($statement.Extent.Text); $found.Add($statement.Name)
        }
    }
    $missing = @($wantedVariables + $wantedFunctions | Where-Object { $_ -notin $found })
    if ($missing.Count -gt 0) { throw "Not found in the script: $($missing -join ', ')" }

    $script:ModulePath = Join-Path $script:RepoRoot 'scripts' 'ebilling' 'EbillingSchema.psm1'
    $moduleAst = [System.Management.Automation.Language.Parser]::ParseFile($script:ModulePath, [ref]$tokens, [ref]$errors)
    if ($errors.Count -gt 0) { throw "The module does not parse: $($errors[0].Message)" }
    foreach ($moduleFunction in 'Invoke-WithTransientRetry', 'Test-Transient', 'Get-StatusCode', 'Get-ErrorText') {
        $hit = @($moduleAst.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $moduleFunction }, $true))
        if ($hit.Count -ne 1) { throw "$moduleFunction not found in EbillingSchema.psm1" }
        $pieces.Add($hit[0].Extent.Text)
    }

    class EscalationException : System.Exception {
        EscalationException([string]$message) : base($message) {}
    }

    $script:MatterId = '4fa382f2-c273-f011-b4cb-6045bdd6a665'
    $script:ProjectId = '5aa00242-5212-f111-8342-7ced8d1dc988'
    $script:DevUrl = 'https://spaarkedev1.crm.dynamics.com'

    # ---- Test doubles over a stateful fake of dev (same layering as the task 194 test: published formxml + a pending layer). ----
    function Start-Sleep { param([int]$Seconds, [int]$Milliseconds) }
    function Confirm-Write { param([string]$Target, [string]$Action) $script:Dev.Asked.Add("$Action | $Target"); return [bool]$script:Allow }
    function Initialize-EbillingSchema { param([string]$EnvironmentUrl, [string]$SolutionUniqueName, [switch]$DryRun, [string]$Entity) $script:Dev.InitCalls.Add($EnvironmentUrl); return $null }
    $EnvironmentUrl = $script:DevUrl
    function Get-DataverseApiContext { param([string]$EnvironmentUrl) $script:Dev.ContextCalls++; return @{ Api = 'https://dev.invalid/api/data/v9.2'; Headers = @{ Authorization = 'Bearer x'; Accept = 'application/json' } } }
    function Get-EntityPublishCollateral {
        param([hashtable]$Context, [string]$Entity, [string[]]$ExcludeIds = @())
        $d = $script:Dev
        $d.CollateralCalls.Add([pscustomobject]@{ Entity = $Entity; ExcludeIds = @($ExcludeIds); Consistency = $Context.Headers['Consistency'] })
        if ($d.MidRun -and -not $d.MidRunDone -and @($d.Writes | Where-Object { $_ -like 'PATCH *' }).Count -ge 2) { $d.MidRunDone = $true; & $d.MidRun }
        $lines = [System.Collections.Generic.List[string]]::new()
        foreach ($f in $d.Forms) { if ($f.table -eq $Entity -and $d.Pending.ContainsKey($f.formid)) { $lines.Add("systemforms: $($f.name) ($($f.formid))") } }
        foreach ($c in @($d.Collateral)) { if ($c.StartsWith("$Entity|")) { $lines.Add($c.Substring($Entity.Length + 1)) } }
        return @($lines)
    }
    function Invoke-PublishXml {
        param([hashtable]$Context, [string]$ParameterXml)
        if ($ParameterXml -notmatch '^<importexportxml>.+</importexportxml>$') { throw 'ParameterXml must be an <importexportxml> document.' }
        $d = $script:Dev
        $d.PublishContexts.Add($Context)
        $d.Writes.Add('POST PublishXml'); $d.Published.Add($ParameterXml)
        foreach ($f in $d.Forms) { if ($d.Pending.ContainsKey($f.formid)) { $f.formxml = $d.Pending[$f.formid] } }
        $d.Pending.Clear()
    }
    function Invoke-Dv {
        param([string]$Path, [string]$Method = 'GET', $Body = $null, [hashtable]$ExtraHeaders = @{}, [switch]$NoRetry)
        $d = $script:Dev
        if ($Method -ne 'GET') {
            $d.Writes.Add("$Method $Path")
            if ($Path -match '^systemforms\((?<id>[^)]+)\)$') {
                $d.Pending[$Matches.id] = $Body.formxml
                # A save by someone else (or a re-serialisation) between this PATCH and the script's read-back.
                if ($d.AfterPatch) { $d.Pending[$Matches.id] = & $d.AfterPatch $Matches.id $Body.formxml }
            }
            return $null
        }
        $d.Gets.Add($Path)
        if ($Path -match '^systemforms\((?<id>[^)]+)\)/Microsoft\.Dynamics\.CRM\.RetrieveUnpublished\(\)') {
            $form = $d.Forms | Where-Object { $_.formid -eq $Matches.id }
            return [pscustomobject]@{ formxml = $(if ($d.Pending.ContainsKey($Matches.id)) { $d.Pending[$Matches.id] } else { $form.formxml }) }
        }
        if ($Path -match '^systemforms\?') { return [pscustomobject]@{ value = @($d.Forms | ForEach-Object { [pscustomobject]$_ }) } }
        # Task 206: the attribute read of the column pre-check (every required column, minus the ones the test removes).
        if ($Path -match "^EntityDefinitions\(LogicalName='(?<t>[^']+)'\)/Attributes\?") {
            $t = $Matches.t
            $d.AttributeReads.Add($Path)
            $rows = foreach ($c in @($script:RequiredColumns + 'sprk_name')) {
                if ("$t.$c" -in @($d.MissingColumns)) { continue }
                $label = if ($d.Labels.ContainsKey("$t.$c")) { $d.Labels["$t.$c"] } else { $f = @($AccrualFields | Where-Object { $_.Name -eq $c }); if ($f.Count) { $f[0].DefaultLabel } else { "Label $c" } }
                [pscustomobject]@{ LogicalName = $c; DisplayName = [pscustomobject]@{ UserLocalizedLabel = [pscustomobject]@{ Label = $label } } }
            }
            return [pscustomobject]@{ value = @($rows) }
        }
        return [pscustomobject]@{ value = @() }
    }

    . ([scriptblock]::Create($pieces -join "`n"))

    # ---- Fixtures: the live shapes, cut down (the nine finance fields in one section; Matter has the roll-up handlers and library) ----
    function New-Cell([string]$Name, [string]$Uid = '') {
        $u = if ($Uid) { " uniqueid=""$Uid""" } else { '' }
        "<cell id=""{c-$Name}""><labels><label description=""$Name"" languagecode=""1033"" /></labels><control id=""$Name"" classid=""{4273EDBD-AC1D-40D3-9FB2-095C621B552D}"" datafieldname=""$Name""$u /></cell>"
    }
    function New-FormXml([string]$Bound, [bool]$Rollup, [string]$ExtraSectionCell = '', [string]$ExtraEnd = '') {
        $fin = ($FinanceFields | ForEach-Object { New-Cell $_ }) -join ''
        $handlers = '<Handler functionName="Spaarke.MatterKpi.onLoad" libraryName="sprk_matter_kpi_refresh.js" handlerUniqueId="{k1}" enabled="true" />'
        $libs = '<Library name="sprk_matter_kpi_refresh.js" libraryUniqueId="{l1}" />'
        if ($Rollup) {
            $handlers += '<Handler functionName="Spaarke.SubgridRollup.onLoad" libraryName="sprk_subgrid_parent_rollup.js" handlerUniqueId="{r1}" enabled="true" parameters="{&quot;subgridName&quot;:&quot;subgrid_invoice&quot;}" />' +
                '<Handler functionName="Spaarke.SubgridRollup.onLoad" libraryName="sprk_subgrid_parent_rollup.js" handlerUniqueId="{r2}" enabled="true" />'
            $libs += '<Library name="sprk_subgrid_parent_rollup.js" libraryUniqueId="{l2}" />'
        }
        return '<form><tabs><tab name="tab_general"><columns><column width="100%"><sections>' +
            "<section name=""general""><rows><row>$(New-Cell $Bound 'hdr-uid')$(New-Cell 'sprk_name')</row></rows></section>" +
            '</sections></column></columns></tab><tab name="tab_billing"><columns><column width="100%"><sections>' +
            "<section name=""tab_billing_section_financials"" id=""sec1"" showlabel=""true"" columns=""11"" layout=""varwidth""><labels><label description=""FINANCIALS"" languagecode=""1033"" /></labels><rows><row>$fin$ExtraSectionCell</row><row /></rows></section>" +
            "<section name=""invoices""><rows><row>$(New-Cell 'sprk_other')</row></rows></section>" +
            '</sections></column></columns></tab></tabs>' +
            "<formLibraries>$libs</formLibraries><events><event name=""onload"" application=""false"" active=""false""><Handlers>$handlers</Handlers></event></events>" +
            "<controlDescriptions><controlDescription forControl=""hdr-uid""><customControl name=""sprk_Spaarke.Records.RecordHeader"" formFactor=""0""><parameters /></customControl></controlDescription></controlDescriptions>$ExtraEnd</form>"
    }
    $script:MatterSpec = $ExpectedForms[0]
    $script:ProjectSpec = $ExpectedForms[1]
    $script:MatterXml = New-FormXml 'sprk_matternumber' $true
    $script:ProjectXml = New-FormXml 'sprk_projectnumber' $false
    $script:MatterPlaced = (ConvertTo-FormWithFinancialsSection $script:MatterXml $script:MatterSpec).Xml
    $script:ProjectPlaced = (ConvertTo-FormWithFinancialsSection $script:ProjectXml $script:ProjectSpec).Xml
    $script:RequiredColumns = @(Get-RequiredColumns)

    # The shape tasks 200 / 204 left on dev: the RecordSection control with the task 204 layout, and no Accruals section.
    $script:OldLayoutJson = '{"_version":"1.0","title":"Financials","columns":3,"fields":[' +
        '{"name":"sprk_totalspendtodate","renderer":"currency"},{"name":"sprk_pendingspend","renderer":"currency"},' +
        '{"name":"sprk_monthlyspendcurrent","renderer":"currency"},{"name":"sprk_invoicecount","renderer":"number"},' +
        '{"name":"sprk_totalbudget","renderer":"currency"},{"name":"sprk_remainingbudget","renderer":"currency"},' +
        '{"name":"sprk_budgetutilizationpercent","renderer":"percent"},{"name":"sprk_averageinvoiceamount","renderer":"currency"},' +
        '{"name":"sprk_monthovermonthvelocity","renderer":"percent"},' +
        '{"name":"sprk_monthlyspendtimeline","renderer":"timeline","span":3}]}'
    function New-OldShape([string]$PlacedXml) {
        $doc = [xml]$PlacedXml
        foreach ($s in @($doc.SelectNodes("//section[@name='tab_billing_section_accruals']"))) { [void]$s.ParentNode.RemoveChild($s) }
        foreach ($n in @($doc.SelectNodes('//layoutJson'))) { $n.InnerText = $script:OldLayoutJson }
        foreach ($n in @($doc.SelectNodes('//reloadOnChange'))) { [void]$n.ParentNode.RemoveChild($n) }
        return $doc.OuterXml
    }
    # The shape the first task 206 commit left (current layout and Accruals section, RecordSection 1.0.1: no reloadOnChange).
    function New-NoReloadShape([string]$PlacedXml) {
        $doc = [xml]$PlacedXml
        foreach ($n in @($doc.SelectNodes('//reloadOnChange'))) { [void]$n.ParentNode.RemoveChild($n) }
        return $doc.OuterXml
    }
    # The shape the second task 206 commit left: current layout, reloadOnChange and the Accruals section, but no hidden Modified On cell.
    function New-NoHiddenShape([string]$PlacedXml) {
        $doc = [xml]$PlacedXml
        foreach ($c in @($doc.SelectNodes("//section[@name='tab_billing_section_accruals']//cell[control/@datafieldname='modifiedon']"))) { [void]$c.ParentNode.ParentNode.RemoveChild($c.ParentNode) }
        return $doc.OuterXml
    }
    $script:MatterNoHidden = New-NoHiddenShape $script:MatterPlaced
    $script:ProjectNoHidden = New-NoHiddenShape $script:ProjectPlaced
    $script:MatterNoReload = New-NoReloadShape $script:MatterPlaced
    $script:ProjectNoReload = New-NoReloadShape $script:ProjectPlaced
    $script:MatterOld = New-OldShape $script:MatterPlaced
    $script:ProjectOld = New-OldShape $script:ProjectPlaced

    function New-Dev([string]$MatterXml = $script:MatterXml, [string]$ProjectXml = $script:ProjectXml) {
        return @{
            Forms = @(
                @{ formid = $script:MatterId; name = 'Matter main form'; type = 2; table = 'sprk_matter'; formxml = $MatterXml }
                @{ formid = $script:ProjectId; name = 'Project main form'; type = 2; table = 'sprk_project'; formxml = $ProjectXml }
            )
            Pending = @{}
            MidRun = $null; MidRunDone = $false
            Writes = [System.Collections.Generic.List[string]]::new()
            Gets = [System.Collections.Generic.List[string]]::new()
            Asked = [System.Collections.Generic.List[string]]::new()
            Published = [System.Collections.Generic.List[string]]::new()
            PublishContexts = [System.Collections.Generic.List[object]]::new()
            InitCalls = [System.Collections.Generic.List[string]]::new()
            ContextCalls = 0
            Collateral = @()
            CollateralCalls = [System.Collections.Generic.List[object]]::new()
            AttributeReads = [System.Collections.Generic.List[string]]::new()
            MissingColumns = @()
            Labels = @{}
        }
    }
    function Invoke-Run([bool]$Apply = $false, [bool]$Verify = $false, [bool]$WhatIf = $false, [bool]$Allow = $false, [string]$Url = $script:DevUrl) {
        $script:PublishContext = $null; $script:WriteStarted = $false
        return (Invoke-Placement $Apply $Verify $WhatIf $Allow $Url 6>&1 | Out-String)
    }
    function Get-Refusal([scriptblock]$Action) {
        $script:PublishContext = $null
        try { & $Action } catch { return $_.Exception }
        return $null
    }
    function Get-FormXml([string]$Id) { return ($script:Dev.Forms | Where-Object { $_.formid -eq $Id }).formxml }
    function Get-Param($Doc, [string]$Name) { return $Doc.SelectSingleNode("//controlDescription/customControl[@name='sprk_Spaarke.Records.RecordSection'][@formFactor='0']/parameters/$Name") }
}

Describe 'ConvertTo-FormWithFinancialsSection (T1)' {
    It 'Matter: the section holds only the RecordSection control, label hidden, one column' {
        $r = ConvertTo-FormWithFinancialsSection $script:MatterXml $script:MatterSpec
        $r.Problems | Should -BeNullOrEmpty
        $doc = [xml]$r.Xml
        $sec = $doc.SelectSingleNode("//section[@name='tab_billing_section_financials']")
        $sec.GetAttribute('showlabel') | Should -Be 'false'
        $sec.GetAttribute('columns') | Should -Be '1'
        $ctls = @($sec.SelectNodes('.//control'))
        $ctls.Count | Should -Be 1
        $ctls[0].GetAttribute('datafieldname') | Should -Be 'sprk_matternumber'
        $ctls[0].GetAttribute('id') | Should -Be 'sprk_matternumber_financials'
        $ctls[0].GetAttribute('uniqueid') | Should -Be $script:MatterSpec.ControlUid
        foreach ($f in $FinanceFields) { $doc.SelectNodes("//control[@datafieldname='$f']").Count | Should -Be 0 -Because $f }
    }

    It 'Matter: the control description has the default control and three RecordSection form factors with the task 200 parameters' {
        $doc = [xml](ConvertTo-FormWithFinancialsSection $script:MatterXml $script:MatterSpec).Xml
        $cd = $doc.SelectSingleNode("//controlDescription[@forControl='$($script:MatterSpec.ControlUid)']")
        $cd | Should -Not -BeNullOrEmpty
        $cd.SelectSingleNode("customControl[@id='{4273EDBD-AC1D-40D3-9FB2-095C621B552D}']/parameters/datafieldname").InnerText | Should -Be 'sprk_matternumber'
        @($cd.SelectNodes("customControl[@name='sprk_Spaarke.Records.RecordSection']") | ForEach-Object { $_.GetAttribute('formFactor') }) | Should -Be @('0', '2', '1')
        (Get-Param $doc 'boundField').InnerText | Should -Be 'sprk_matternumber'
        (Get-Param $doc 'refreshOnSubgrids').InnerText | Should -Be 'subgrid_invoice,subgrid_budgets'
        (Get-Param $doc 'refreshApiPath').InnerText | Should -Be '/api/finance/{entityPath}/{entityId}/recalculate'
        ((Get-Param $doc 'refreshEntityPathMap').InnerText | ConvertFrom-Json).sprk_project | Should -Be 'projects'
        (Get-Param $doc 'collapsible').InnerText | Should -Be 'true'
        (Get-Param $doc 'sectionKey').InnerText | Should -Be 'financials'
        $layout = (Get-Param $doc 'layoutJson').InnerText | ConvertFrom-Json
        @($layout.fields | ForEach-Object { $_.name }) | Should -Be @('sprk_totalspendtodate', 'sprk_pendingspend', 'sprk_pendinginvoicecount', 'sprk_accruedspend',
            'sprk_totalincurredspend', 'sprk_monthlyspendcurrent', 'sprk_invoicecount', 'sprk_totalbudget', 'sprk_remainingbudget',
            'sprk_budgetutilizationpercent', 'sprk_averageinvoiceamount', 'sprk_monthovermonthvelocity', 'sprk_monthlyspendtimeline')
        ($layout.fields | Where-Object { $_.name -eq 'sprk_pendingspend' }).renderer | Should -Be 'currency'
        ($layout.fields | Where-Object { $_.name -eq 'sprk_monthlyspendtimeline' }).renderer | Should -Be 'timeline'
    }

    It 'Matter: the layout renderers (Pending Invoice Count a number, Accrued and Total Incurred currency, budget and utilization as before, timeline last with span 3)' {
        $layout = (Get-Param ([xml]$script:MatterPlaced) 'layoutJson').InnerText | ConvertFrom-Json
        $want = [ordered]@{ sprk_totalspendtodate = 'currency'; sprk_pendingspend = 'currency'; sprk_pendinginvoicecount = 'number'; sprk_accruedspend = 'currency'
            sprk_totalincurredspend = 'currency'; sprk_monthlyspendcurrent = 'currency'; sprk_invoicecount = 'number'; sprk_totalbudget = 'currency'
            sprk_remainingbudget = 'currency'; sprk_budgetutilizationpercent = 'percent'; sprk_averageinvoiceamount = 'currency'
            sprk_monthovermonthvelocity = 'percent'; sprk_monthlyspendtimeline = 'timeline' }
        foreach ($k in $want.Keys) { ($layout.fields | Where-Object { $_.name -eq $k }).renderer | Should -Be $want[$k] -Because $k }
        @($layout.fields).Count | Should -Be $want.Count
        ($layout.fields | Select-Object -Last 1).span | Should -Be 3
        $layout.columns | Should -Be 3
    }

    It 'the timeline stacks approved and pending from the stored rows and accrued from the record, with an empty text (task 207)' {
        foreach ($placed in @($script:MatterPlaced, $script:ProjectPlaced)) {
            $timeline = (((Get-Param ([xml]$placed) 'layoutJson').InnerText | ConvertFrom-Json).fields |
                Where-Object { $_.name -eq 'sprk_monthlyspendtimeline' }).timeline
            @($timeline.series | ForEach-Object { "$($_.key)=$($_.label)" }) | Should -Be @('spend=Approved', 'pending=Pending')
            @($timeline.fieldSeries).Count | Should -Be 1
            $timeline.fieldSeries[0].label | Should -Be 'Accrued'
            $timeline.fieldSeries[0].valueField | Should -Be 'sprk_accruedspend'
            $timeline.fieldSeries[0].dateField | Should -Be 'sprk_accruedreportingdate'
            $timeline.emptyText | Should -Be 'No spend in the last 12 months'
        }
        Get-RequiredColumns | Should -Contain 'sprk_accruedreportingdate' -Because 'the record-based series reads it, so -Apply checks it exists'
    }

    It 'a form in the task 200 / 204 shape (old layout, no Accruals section) is not placed and is rebuilt to the 206 shape' {
        foreach ($c in @(@($script:MatterOld, $script:MatterSpec, $script:MatterPlaced), @($script:ProjectOld, $script:ProjectSpec, $script:ProjectPlaced))) {
            Test-Placed $c[0] $c[1] | Should -BeFalse
            $r = ConvertTo-FormWithFinancialsSection $c[0] $c[1]
            $r.Problems | Should -BeNullOrEmpty
            $r.Changes | Should -Contain 'update the Financials control description (layout, parameters)'
            @($r.Changes | Where-Object { $_ -like 'build section tab_billing_section_accruals*' }).Count | Should -Be 1
            (ConvertTo-CanonicalXml $r.Xml) | Should -BeExactly (ConvertTo-CanonicalXml $c[2])
            Test-Placed $r.Xml $c[1] | Should -BeTrue
        }
    }

    It 'the control description binds reloadOnChange to modifiedon as a bound DateAndTime property (no static attribute), in every form factor, and writes no other bound column of its own' {
        foreach ($c in @(@($script:MatterPlaced, $script:MatterSpec), @($script:ProjectPlaced, $script:ProjectSpec))) {
            $doc = [xml]$c[0]
            $custom = @($doc.SelectNodes("//controlDescription[@forControl='$($c[1].ControlUid)']/customControl[@name='sprk_Spaarke.Records.RecordSection']"))
            $custom.Count | Should -Be 3
            foreach ($cc in $custom) {
                $p = @($cc.SelectNodes('parameters/reloadOnChange'))
                $p.Count | Should -Be 1
                $p[0].GetAttribute('type') | Should -Be 'DateAndTime.DateAndTime'
                $p[0].HasAttribute('static') | Should -BeFalse
                $p[0].InnerText | Should -Be 'modifiedon'
                # The same bound shape as boundField.
                $cc.SelectSingleNode('parameters/boundField').HasAttribute('static') | Should -BeFalse
            }
            $ReloadOnChangeColumn | Should -Be 'modifiedon'
        }
    }

    It 'a form placed by the first task 206 commit (no reloadOnChange) is not placed and is rebuilt; the rebuild is idempotent' {
        foreach ($c in @(@($script:MatterNoReload, $script:MatterSpec, $script:MatterPlaced), @($script:ProjectNoReload, $script:ProjectSpec, $script:ProjectPlaced))) {
            Test-Placed $c[0] $c[1] | Should -BeFalse
            $r = ConvertTo-FormWithFinancialsSection $c[0] $c[1]
            $r.Problems | Should -BeNullOrEmpty
            @($r.Changes) | Should -Be @('place the Financials section control', 'update the Financials control description (layout, parameters)')
            (ConvertTo-CanonicalXml $r.Xml) | Should -BeExactly (ConvertTo-CanonicalXml $c[2])
            Test-Placed $r.Xml $c[1] | Should -BeTrue
            $again = ConvertTo-FormWithFinancialsSection $r.Xml $c[1]
            @($again.Changes) | Should -BeNullOrEmpty
            $again.Xml | Should -BeExactly $r.Xml
        }
    }

    It 'both forms get one hidden, read-only Modified On cell in its own row after the accrual fields (fixed ids, the Date classid, no uniqueid)' {
        foreach ($c in @(@($script:MatterPlaced, $script:MatterSpec), @($script:ProjectPlaced, $script:ProjectSpec))) {
            $doc = [xml]$c[0]; $spec = $c[1]
            $acc = $doc.SelectSingleNode("//section[@name='tab_billing_section_accruals']")
            $hidden = @($acc.SelectNodes("rows/row[2]/cell"))
            $hidden.Count | Should -Be 1
            @($acc.SelectNodes("//control[@datafieldname='modifiedon']") | Where-Object { $_.SelectSingleNode("ancestor::section[@name='tab_billing_section_accruals']") }).Count | Should -Be 1
            $hidden[0].GetAttribute('id') | Should -Be $spec.ReloadCellId
            $hidden[0].GetAttribute('visible') | Should -Be 'false'
            $ctl = $hidden[0].SelectSingleNode('control')
            $ctl.GetAttribute('id') | Should -Be 'modifiedon_financials_reload'
            $ctl.GetAttribute('datafieldname') | Should -Be 'modifiedon'
            $ctl.GetAttribute('disabled') | Should -Be 'true'
            $ctl.GetAttribute('classid') | Should -Be '{5B773807-9FB2-42DB-97C3-7A91EFF8ADFF}'
            $ctl.HasAttribute('uniqueid') | Should -BeFalse
            # The visible cells are the same two accrual cells, in the same row; no other cell is hidden.
            @($acc.SelectNodes('rows/row[1]/cell') | ForEach-Object { $_.HasAttribute('visible') }) | Should -Be @($false, $false)
            @($acc.SelectNodes('.//cell[@visible="false"]')).Count | Should -Be 1
        }
    }

    It 'a modifiedon control elsewhere on the form (the Matter header_modifiedon) is not a refusal; the owned hidden cell is still built and the form is idempotent' {
        $doc = [xml]$script:MatterXml
        $hdr = $doc.CreateElement('control'); $hdr.SetAttribute('id', 'header_modifiedon'); $hdr.SetAttribute('datafieldname', 'modifiedon')
        [void]$doc.SelectSingleNode("//section[@name='invoices']/rows/row").AppendChild($hdr)
        $r = ConvertTo-FormWithFinancialsSection $doc.OuterXml $script:MatterSpec
        $r.Problems | Should -BeNullOrEmpty
        $d = [xml]$r.Xml
        $d.SelectNodes("//control[@datafieldname='modifiedon']").Count | Should -Be 2
        $d.SelectNodes("//section[@name='invoices']//control[@id='header_modifiedon']").Count | Should -Be 1
        $d.SelectNodes("//section[@name='tab_billing_section_accruals']//control[@id='modifiedon_financials_reload']").Count | Should -Be 1
        Test-Placed $r.Xml $script:MatterSpec | Should -BeTrue
        $again = ConvertTo-FormWithFinancialsSection $r.Xml $script:MatterSpec
        @($again.Changes) | Should -BeNullOrEmpty
        $again.Xml | Should -BeExactly $r.Xml
    }

    It 'a form placed by the second task 206 commit (Accruals section without the hidden Modified On cell) is not placed and is rebuilt; the rebuild is idempotent' {
        foreach ($c in @(@($script:MatterNoHidden, $script:MatterSpec, $script:MatterPlaced), @($script:ProjectNoHidden, $script:ProjectSpec, $script:ProjectPlaced))) {
            Test-Placed $c[0] $c[1] | Should -BeFalse
            $r = ConvertTo-FormWithFinancialsSection $c[0] $c[1]
            $r.Problems | Should -BeNullOrEmpty
            @($r.Changes) | Should -Be @('place the Financials section control', 'build section tab_billing_section_accruals (Accrued Spend, Accrued Reporting Date: editable; hidden Modified On for the reload) directly after tab_billing_section_financials')
            (ConvertTo-CanonicalXml $r.Xml) | Should -BeExactly (ConvertTo-CanonicalXml $c[2])
            Test-Placed $r.Xml $c[1] | Should -BeTrue
            @((ConvertTo-FormWithFinancialsSection $r.Xml $c[1]).Changes) | Should -BeNullOrEmpty
        }
    }
    It 'a form with the new layout but no Accruals section builds only the section (the layout is left alone)' {
        $doc = [xml]$script:MatterPlaced
        foreach ($s in @($doc.SelectNodes("//section[@name='tab_billing_section_accruals']"))) { [void]$s.ParentNode.RemoveChild($s) }
        $r = ConvertTo-FormWithFinancialsSection $doc.OuterXml $script:MatterSpec
        @($r.Changes) | Should -Be @('place the Financials section control', 'build section tab_billing_section_accruals (Accrued Spend, Accrued Reporting Date: editable; hidden Modified On for the reload) directly after tab_billing_section_financials')
    }

    It 'the Accruals section is built directly after the Financials section, with both fields as editable controls and fixed ids' {
        foreach ($c in @(@($script:MatterPlaced, $script:MatterSpec), @($script:ProjectPlaced, $script:ProjectSpec))) {
            $doc = [xml]$c[0]; $spec = $c[1]
            $fin = $doc.SelectSingleNode("//section[@name='tab_billing_section_financials']")
            $acc = $doc.SelectSingleNode("//section[@name='tab_billing_section_accruals']")
            $acc | Should -Not -BeNullOrEmpty
            $acc.PreviousSibling.GetAttribute('name') | Should -Be 'tab_billing_section_financials'
            $acc.ParentNode | Should -Be $fin.ParentNode
            @($doc.SelectNodes("//section[@name='tab_billing_section_accruals']")).Count | Should -Be 1
            $acc.GetAttribute('id') | Should -Be $spec.AccrualSectionId
            $acc.GetAttribute('showlabel') | Should -Be 'true'
            $acc.GetAttribute('columns') | Should -Be '2'
            $acc.SelectSingleNode('labels/label').GetAttribute('description') | Should -Be 'Accruals'
            $acc.SelectNodes('rows/row').Count | Should -Be 2 -Because 'the visible row of two accrual fields, then the hidden cell in a row of its own'
            $cells = @($acc.SelectNodes('rows/row[1]/cell'))
            $cells.Count | Should -Be 2
            @($cells | ForEach-Object { $_.GetAttribute('id') }) | Should -Be $spec.AccrualCellIds
            $ctls = @($acc.SelectNodes('rows/row[1]//control'))
            @($ctls | ForEach-Object { $_.GetAttribute('datafieldname') }) | Should -Be @('sprk_accruedspend', 'sprk_accruedreportingdate')
            # Plain field controls carry no uniqueid on these forms (Dataverse may drop one on save): the cell ids are the fixed ids.
            @($ctls | ForEach-Object { $_.HasAttribute('uniqueid') }) | Should -Be @($false, $false)
            @($ctls | ForEach-Object { $_.GetAttribute('disabled') }) | Should -Be @('false', 'false')
            @($ctls | ForEach-Object { $_.GetAttribute('classid') }) | Should -Be @('{533B9E00-756B-4312-95A0-DC888637AC78}', '{5B773807-9FB2-42DB-97C3-7A91EFF8ADFF}')
            @($cells | ForEach-Object { $_.SelectSingleNode('labels/label').GetAttribute('description') }) | Should -Be @('Accrued Spend', 'Accrued Reporting Date')
            # No control description: they are ordinary field controls, and the Financials section holds none of them.
            $acc.SelectNodes('.//controlDescription').Count | Should -Be 0
            $doc.SelectNodes('//controlDescription').Count | Should -Be 2 -Because 'only the RecordSection control and the fixture header control have one'
            $fin.SelectNodes(".//control[@datafieldname='sprk_accruedspend' or @datafieldname='sprk_accruedreportingdate']").Count | Should -Be 0
        }
    }

    It 'the accrual labels come from the attribute display names (and the form is rebuilt when one changes)' {
        $spec = $script:MatterSpec.Clone(); $spec.AccrualLabels = @{ sprk_accruedspend = 'Accrued & Unbilled'; sprk_accruedreportingdate = 'Reported On' }
        $r = ConvertTo-FormWithFinancialsSection $script:MatterPlaced $spec
        $r.Changes | Should -Not -BeNullOrEmpty
        @(([xml]$r.Xml).SelectNodes("//section[@name='tab_billing_section_accruals']/rows/row[1]//label[@languagecode='1033']") | ForEach-Object { $_.GetAttribute('description') }) | Should -Be @('Accrued & Unbilled', 'Reported On')
    }

    It 'Matter: both SubgridRollup handlers and their library go; the other handlers, libraries and control descriptions stay' {
        $r = ConvertTo-FormWithFinancialsSection $script:MatterXml $script:MatterSpec
        $doc = [xml]$r.Xml
        $doc.SelectNodes("//Handler[@functionName='Spaarke.SubgridRollup.onLoad']").Count | Should -Be 0
        $doc.SelectNodes("//Library[@name='sprk_subgrid_parent_rollup.js']").Count | Should -Be 0
        $doc.SelectNodes("//Handler[@functionName='Spaarke.MatterKpi.onLoad']").Count | Should -Be 1
        $doc.SelectNodes("//Library[@name='sprk_matter_kpi_refresh.js']").Count | Should -Be 1
        $doc.SelectNodes("//controlDescription[@forControl='hdr-uid']").Count | Should -Be 1
        $r.Changes | Should -Contain 'remove form library sprk_subgrid_parent_rollup.js'
        @($r.Changes | Where-Object { $_ -like 'remove form handler*' }).Count | Should -Be 2
    }

    It 'Project: same placement with its own subgrid names, and no handler or library change' {
        $r = ConvertTo-FormWithFinancialsSection $script:ProjectXml $script:ProjectSpec
        $r.Problems | Should -BeNullOrEmpty
        $doc = [xml]$r.Xml
        (Get-Param $doc 'boundField').InnerText | Should -Be 'sprk_projectnumber'
        (Get-Param $doc 'refreshOnSubgrids').InnerText | Should -Be 'Subgrid_invoices,Subgrid_budgets'
        @($r.Changes | Where-Object { $_ -like 'remove form handler*' -or $_ -like 'remove form library*' }).Count | Should -Be 0
        $doc.SelectNodes("//Handler").Count | Should -Be 1
    }

    It 'leaves everything outside the section, the control description and the roll-up handlers as it was' {
        $before = [xml]$script:MatterXml; $after = [xml]$script:MatterPlaced
        foreach ($name in 'general', 'invoices') {
            $after.SelectSingleNode("//section[@name='$name']").OuterXml | Should -Be $before.SelectSingleNode("//section[@name='$name']").OuterXml
        }
        $after.SelectSingleNode("//section[@name='tab_billing_section_financials']").GetAttribute('layout') | Should -Be 'varwidth'
        $after.SelectSingleNode("//section[@name='tab_billing_section_financials']/labels").OuterXml | Should -Be $before.SelectSingleNode("//section[@name='tab_billing_section_financials']/labels").OuterXml
    }

    It 'is idempotent: a placed form rebuilds to the same text with no changes, and Test-Placed tells the two apart' {
        foreach ($c in @(@($script:MatterPlaced, $script:MatterSpec), @($script:ProjectPlaced, $script:ProjectSpec))) {
            $again = ConvertTo-FormWithFinancialsSection $c[0] $c[1]
            $again.Problems | Should -BeNullOrEmpty
            $again.Changes | Should -BeNullOrEmpty
            (ConvertTo-CanonicalXml $again.Xml) | Should -BeExactly (ConvertTo-CanonicalXml $c[0])
            Test-Placed $c[0] $c[1] | Should -BeTrue
        }
        Test-Placed $script:MatterXml $script:MatterSpec | Should -BeFalse
        Test-Placed $script:ProjectXml $script:ProjectSpec | Should -BeFalse
    }

    It 'refuses a control in the section that is neither a finance field nor this control (someone else''s)' {
        $r = ConvertTo-FormWithFinancialsSection (New-FormXml 'sprk_matternumber' $true (New-Cell 'sprk_newfield')) $script:MatterSpec
        $r.Problems -join ';' | Should -Match "sprk_newfield.*neither a finance field"
    }

    It 'refuses a finance field cell that carries event handlers or has a control description' {
        $withEvents = "<cell id=""{x}""><labels /><control id=""sprk_invoicecount"" classid=""{4273EDBD-AC1D-40D3-9FB2-095C621B552D}"" datafieldname=""sprk_invoicecount"" uniqueid=""u-x"" /><events><event name=""onchange""><Handlers><Handler functionName=""f"" libraryName=""l"" /></Handlers></event></events></cell>"
        $r = ConvertTo-FormWithFinancialsSection (New-FormXml 'sprk_matternumber' $true $withEvents) $script:MatterSpec
        $r.Problems -join ';' | Should -Match 'carries event handlers'
        $withCd = New-FormXml 'sprk_matternumber' $true "<cell id=""{y}""><control id=""c2"" datafieldname=""sprk_totalbudget"" uniqueid=""u-y"" /></cell>" ''
        $withCd = $withCd -replace '</controlDescriptions>', '<controlDescription forControl="u-y" /></controlDescriptions>'
        (ConvertTo-FormWithFinancialsSection $withCd $script:MatterSpec).Problems -join ';' | Should -Match 'has a control description'
    }

    It 'refuses when the section is missing or not unique, and when the form xml does not parse' {
        (ConvertTo-FormWithFinancialsSection ($script:MatterXml -replace 'tab_billing_section_financials', 'renamed') $script:MatterSpec).Problems | Should -Match 'found 0'
        $dup = $script:MatterXml -replace '<section name="invoices">', '<section name="tab_billing_section_financials">'
        (ConvertTo-FormWithFinancialsSection $dup $script:MatterSpec).Problems | Should -Match 'found 2'
        (ConvertTo-FormWithFinancialsSection '<form><broken' $script:MatterSpec).Problems | Should -Match 'does not parse'
    }

    It 'refuses a cell in the section without a control that carries a handler (it would be lost silently)' {
        $handlerOnly = $script:MatterXml -replace '<row />', '<row><cell id="{h}"><events><event name="onchange"><Handlers><Handler functionName="f" libraryName="l" /></Handlers></event></events></cell></row>'
        (ConvertTo-FormWithFinancialsSection $handlerOnly $script:MatterSpec).Problems -join ';' | Should -Match 'carries event handlers'
    }

    It 'refuses a roll-up handler outside the form events (a control event elsewhere), and keeps the library while another handler still uses it' {
        $stray = $script:MatterXml -replace '<section name="invoices"><rows>', '<section name="invoices"><rows><row><cell><events><event name="onchange"><Handlers><Handler functionName="Spaarke.SubgridRollup.onLoad" libraryName="sprk_subgrid_parent_rollup.js" /></Handlers></event></events></cell></row>'
        (ConvertTo-FormWithFinancialsSection $stray $script:MatterSpec).Problems -join ';' | Should -Match 'outside the form events'
        $shared = $script:MatterXml -replace '</Handlers>', '<Handler functionName="Spaarke.SubgridRollup.other" libraryName="sprk_subgrid_parent_rollup.js" handlerUniqueId="{r3}" /></Handlers>'
        $r = ConvertTo-FormWithFinancialsSection $shared $script:MatterSpec
        $r.Problems | Should -BeNullOrEmpty
        ([xml]$r.Xml).SelectNodes("//Library[@name='sprk_subgrid_parent_rollup.js']").Count | Should -Be 1
    }

    It 'refuses when another control already uses the control id' {
        $taken = $script:MatterXml -replace '<control id="sprk_name"', '<control id="sprk_matternumber_financials"'
        (ConvertTo-FormWithFinancialsSection $taken $script:MatterSpec).Problems -join ';' | Should -Match 'already uses the id'
    }

    It 'refuses an accrual field that already sits elsewhere on the form (any section, either field), never moving it' {
        foreach ($name in 'sprk_accruedspend', 'sprk_accruedreportingdate') {
            $elsewhere = $script:MatterXml -replace '<section name="invoices"><rows><row>', "<section name=""invoices""><rows><row>$(New-Cell $name)"
            $r = ConvertTo-FormWithFinancialsSection $elsewhere $script:MatterSpec
            $r.Problems -join ';' | Should -Match "accrual field $name already sits on the form outside section tab_billing_section_accruals"
            # The foreign control is left where it is (the caller refuses on the problem, so nothing is written either way).
            @(([xml]$r.Xml).SelectNodes("//section[@name='invoices']//control[@datafieldname='$name']")).Count | Should -Be 1
        }
        # also when it sits in the Financials section itself or in an old-shape form, and when only the control id matches
        $inFin = New-FormXml 'sprk_matternumber' $true (New-Cell 'sprk_accruedspend')
        (ConvertTo-FormWithFinancialsSection $inFin $script:MatterSpec).Problems -join ';' | Should -Match 'accrual field sprk_accruedspend already sits'
        $byId = $script:MatterXml -replace '<control id="sprk_name"', '<control id="sprk_accruedreportingdate"'
        (ConvertTo-FormWithFinancialsSection $byId $script:MatterSpec).Problems -join ';' | Should -Match 'accrual field sprk_accruedreportingdate already sits'
        $outsideOnPlaced = $script:MatterPlaced -replace '<section name="invoices"><rows><row>', "<section name=""invoices""><rows><row>$(New-Cell 'sprk_accruedspend')"
        (ConvertTo-FormWithFinancialsSection $outsideOnPlaced $script:MatterSpec).Problems -join ';' | Should -Match 'accrual field sprk_accruedspend already sits'
    }

    It 'refuses a section named tab_billing_section_accruals that holds anything else, or event handlers, or exists twice' {
        $foreign = $script:MatterPlaced -replace '(<section name="tab_billing_section_accruals"[^>]*>.*?<row>)', "`$1$(New-Cell 'sprk_other')"
        (ConvertTo-FormWithFinancialsSection $foreign $script:MatterSpec).Problems -join ';' | Should -Match "section tab_billing_section_accruals holds control 'sprk_other' \(sprk_other\), which is not an accrual field"
        $otherModified = $script:MatterPlaced -replace '(<section name="tab_billing_section_accruals"[^>]*>.*?<row>)', '$1<cell id="{m}"><control id="modifiedon" datafieldname="modifiedon" /></cell>'
        (ConvertTo-FormWithFinancialsSection $otherModified $script:MatterSpec).Problems -join ';' | Should -Match "section tab_billing_section_accruals holds control 'modifiedon' \(modifiedon\), which is not an accrual field"
        $noField = $script:MatterPlaced -replace '(<section name="tab_billing_section_accruals"[^>]*>.*?<row>)', '$1<cell id="{s}"><control id="sg" classid="{E7A81278-8635-4D9E-8D4D-59480B391C5B}" /></cell>'
        (ConvertTo-FormWithFinancialsSection $noField $script:MatterSpec).Problems -join ';' | Should -Match 'not an accrual field'
        $withHandler = $script:MatterPlaced -replace '(<section name="tab_billing_section_accruals"[^>]*>.*?<row>)', '$1<cell id="{h}"><events><event name="onchange"><Handlers><Handler functionName="f" libraryName="l" /></Handlers></event></events></cell>'
        (ConvertTo-FormWithFinancialsSection $withHandler $script:MatterSpec).Problems -join ';' | Should -Match 'tab_billing_section_accruals carries event handlers'
        $twice = $script:MatterPlaced -replace '<section name="invoices">', '<section name="tab_billing_section_accruals"><rows /></section><section name="invoices">'
        (ConvertTo-FormWithFinancialsSection $twice $script:MatterSpec).Problems -join ';' | Should -Match 'at most one section tab_billing_section_accruals, found 2'
    }

    It 'rebuilds an existing Accruals section that holds only the two accrual fields (other ids, wrong place) without a problem' {
        $doc = [xml]$script:MatterPlaced
        $acc = $doc.SelectSingleNode("//section[@name='tab_billing_section_accruals']")
        $acc.SetAttribute('id', 'someone-elses-id')
        foreach ($cell in @($acc.SelectNodes('.//cell'))) { $cell.SetAttribute('id', '{moved}') }
        [void]$acc.ParentNode.RemoveChild($acc)
        [void]$doc.SelectSingleNode("//section[@name='invoices']").ParentNode.AppendChild($acc)
        $r = ConvertTo-FormWithFinancialsSection $doc.OuterXml $script:MatterSpec
        $r.Problems | Should -BeNullOrEmpty
        (ConvertTo-CanonicalXml $r.Xml) | Should -BeExactly (ConvertTo-CanonicalXml $script:MatterPlaced)
    }

    It 'puts the control in a cell with the PCF classid, as the RecordHeader placement on the same forms does' {
        $ctl = ([xml]$script:MatterPlaced).SelectSingleNode("//control[@uniqueid='$($script:MatterSpec.ControlUid)']")
        $ctl.GetAttribute('classid') | Should -Be '{F9A8A302-114E-466A-B582-6771B2AE0D92}'
    }

    It 'refuses a removed field that has a form-level event (onchange handlers live at /form/events), but not one kept elsewhere on the form' {
        $evt = '<event name="onchange" application="false" active="false" attribute="sprk_totalbudget"><Handlers><Handler functionName="f" libraryName="l" /></Handlers></event>'
        $withEvent = $script:MatterXml -replace '</events>', "$evt</events>"
        (ConvertTo-FormWithFinancialsSection $withEvent $script:MatterSpec).Problems -join ';' | Should -Match 'sprk_totalbudget has a form-level event'
        $keptElsewhere = $withEvent -replace '<section name="invoices"><rows><row>', "<section name=""invoices""><rows><row>$(New-Cell 'sprk_totalbudget')"
        (ConvertTo-FormWithFinancialsSection $keptElsewhere $script:MatterSpec).Problems | Should -BeNullOrEmpty
    }

    It 'refuses a form without a controlDescriptions element' {
        $none = $script:MatterXml -replace '<controlDescriptions>.*</controlDescriptions>', ''
        (ConvertTo-FormWithFinancialsSection $none $script:MatterSpec).Problems -join ';' | Should -Match 'no controlDescriptions'
    }

    It 'refuses when the Financials control already sits outside the section (moved by hand)' {
        $moved = $script:MatterPlaced -replace '<section name="invoices"><rows><row>', "<section name=""invoices""><rows><row><cell><control id=""sprk_matternumber_financials"" datafieldname=""sprk_matternumber"" uniqueid=""$($script:MatterSpec.ControlUid)"" /></cell>"
        (ConvertTo-FormWithFinancialsSection $moved $script:MatterSpec).Problems -join ';' | Should -Match 'already sits outside the section'
    }

    It 'Test-OnlyOwnedPartsChanged: true when only the owned parts differ, false on any other difference (the guard behind refusal d)' {
        Test-OnlyOwnedPartsChanged $script:MatterXml $script:MatterPlaced $script:MatterSpec | Should -BeTrue
        Test-OnlyOwnedPartsChanged $script:MatterXml ($script:MatterPlaced -replace 'sprk_other', 'sprk_changed') $script:MatterSpec | Should -BeFalse
        Test-OnlyOwnedPartsChanged $script:MatterXml ($script:MatterPlaced -replace 'sprk_matter_kpi_refresh.js" libraryUniqueId="\{l1\}"', 'x.js" libraryUniqueId="{l1}"') $script:MatterSpec | Should -BeFalse
        Test-OnlyOwnedPartsChanged $script:MatterXml '<form><broken' $script:MatterSpec | Should -BeFalse
    }

    It 'Test-OnlyOwnedPartsChanged: the Accruals section is an owned part (any difference inside it, or its absence, is allowed); a difference next to it is not' {
        Test-OnlyOwnedPartsChanged $script:MatterOld $script:MatterPlaced $script:MatterSpec | Should -BeTrue
        Test-OnlyOwnedPartsChanged $script:MatterPlaced ($script:MatterPlaced -replace 'description="Accrued Spend"', 'description="Other"') $script:MatterSpec | Should -BeTrue
        Test-OnlyOwnedPartsChanged $script:MatterOld ($script:MatterPlaced -replace 'sprk_other', 'sprk_changed') $script:MatterSpec | Should -BeFalse
        Test-OnlyOwnedPartsChanged $script:MatterOld ($script:MatterPlaced -replace 'name="general"', 'name="generalx"') $script:MatterSpec | Should -BeFalse
    }
}

Describe 'the default mode (T2): read-only' {
    BeforeEach { $script:Dev = New-Dev; $script:Allow = $true }

    It 'reports READY, reads the pending items of both tables, and writes, publishes and asks for nothing' {
        $out = Invoke-Run
        $out | Should -Match 'VERDICT: READY'
        $out | Should -Match 'Report only'
        $script:Dev.Writes.Count | Should -Be 0
        $script:Dev.Asked.Count | Should -Be 0
        @($script:Dev.CollateralCalls | ForEach-Object { $_.Entity }) | Should -Be @('sprk_matter', 'sprk_project')
        (Get-FormXml $script:MatterId) | Should -Be $script:MatterXml
    }

    It 'reports ALREADY PLACED on placed forms and reads no pending items' {
        $script:Dev = New-Dev $script:MatterPlaced $script:ProjectPlaced
        $out = Invoke-Run
        $out | Should -Match 'VERDICT: ALREADY PLACED'
        $script:Dev.CollateralCalls.Count | Should -Be 0
    }

    It 'reads the attributes of both tables, reports the columns present, and says READY for forms in the task 200 / 204 shape' {
        $script:Dev = New-Dev $script:MatterOld $script:ProjectOld
        $out = Invoke-Run
        @($script:Dev.AttributeReads | ForEach-Object { $_ -replace '^EntityDefinitions\(LogicalName=''([^'']+)''\).*$', '$1' }) | Should -Be @('sprk_matter', 'sprk_project')
        $out | Should -Match 'columns: all 14 layout and accrual columns exist on sprk_matter, sprk_project'
        $out | Should -Match 'VERDICT: READY'
        $out | Should -Match 'update the Financials control description \(layout, parameters\)'
        $out | Should -Not -Match 'note:'
        $out | Should -Match 'build section tab_billing_section_accruals'
        $script:Dev.Writes.Count | Should -Be 0
    }

    It 'reports the missing columns and BLOCKED, and writes nothing' {
        $script:Dev = New-Dev
        $script:Dev.MissingColumns = @('sprk_matter.sprk_totalincurredspend', 'sprk_project.sprk_totalincurredspend', 'sprk_project.sprk_accruedreportingdate')
        $out = Invoke-Run
        $out | Should -Match 'missing columns: sprk_matter\.sprk_totalincurredspend, sprk_project\.sprk_totalincurredspend, sprk_project\.sprk_accruedreportingdate'
        $out | Should -Match 'VERDICT: BLOCKED'
        $out | Should -Not -Match 'VERDICT: READY'
        $script:Dev.Writes.Count | Should -Be 0
    }

    It 'reports BLOCKED on an unexpected shape, and writes nothing' {
        $script:Dev = New-Dev (New-FormXml 'sprk_matternumber' $true (New-Cell 'sprk_newfield'))
        $out = Invoke-Run
        $out | Should -Match 'VERDICT: BLOCKED'
        $script:Dev.Writes.Count | Should -Be 0
    }
}

Describe '-Verify (T3)' {
    BeforeEach { $script:Allow = $true }

    It 'fails while either form is not placed, and passes when both are' {
        $script:Dev = New-Dev
        { Invoke-Run $false $true } | Should -Throw '*Verification failed*Matter main form*'
        $script:Dev = New-Dev $script:MatterPlaced $script:ProjectXml
        { Invoke-Run $false $true } | Should -Throw '*Verification failed*Project main form*'
        $script:Dev = New-Dev $script:MatterPlaced $script:ProjectPlaced
        Invoke-Run $false $true | Should -Match 'both published forms show the Financials section control'
        $script:Dev.Writes.Count | Should -Be 0
    }

    It 'fails for forms in the task 200 / 204 shape (the layout and the Accruals section are checked), and for a missing column' {
        $script:Dev = New-Dev $script:MatterOld $script:ProjectPlaced
        { Invoke-Run $false $true } | Should -Throw '*Verification failed*Matter main form*not in the target shape*Accruals*'
        $script:Dev = New-Dev $script:MatterPlaced $script:ProjectNoHidden
        { Invoke-Run $false $true } | Should -Throw '*Verification failed*Project main form*not in the target shape*hidden Modified On*'
        $script:Dev = New-Dev $script:MatterPlaced $script:ProjectPlaced
        $script:Dev.MissingColumns = @('sprk_matter.sprk_pendinginvoicecount')
        { Invoke-Run $false $true } | Should -Throw '*Verification failed*missing columns: sprk_matter.sprk_pendinginvoicecount*'
        $script:Dev.Writes.Count | Should -Be 0
    }

    It 'fails when an expected form is missing (pinned by id and type)' {
        $script:Dev = New-Dev $script:MatterPlaced $script:ProjectPlaced
        $script:Dev.Forms[1].type = 7
        { Invoke-Run $false $true } | Should -Throw '*Project main form*was not found*'
    }
}

Describe '-Apply (T4)' {
    BeforeEach {
        $script:Dev = New-Dev; $script:Allow = $true
        $BackupDirectory = (New-Item -ItemType Directory -Path (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))).FullName
    }

    It 'backs up and edits both forms, publishes both tables once (entity-scoped), and verifies' {
        $out = Invoke-Run $true
        $script:Dev.Writes | Should -Be @("PATCH systemforms($($script:MatterId))", "PATCH systemforms($($script:ProjectId))", 'POST PublishXml')
        $script:Dev.Published[0] | Should -Be '<importexportxml><entities><entity>sprk_matter</entity><entity>sprk_project</entity></entities></importexportxml>'
        Test-Placed (Get-FormXml $script:MatterId) $script:MatterSpec | Should -BeTrue
        Test-Placed (Get-FormXml $script:ProjectId) $script:ProjectSpec | Should -BeTrue
        $out | Should -Match 'roll-up handlers are gone'
        $backups = @(Get-ChildItem -Path $BackupDirectory -Filter 'financials-placement-*.xml')
        $backups.Count | Should -Be 2
        [System.IO.File]::ReadAllText(($backups | Where-Object { $_.Name -like '*sprk_matter*' }).FullName) | Should -BeExactly $script:MatterXml
    }

    It 'is idempotent: a second -Apply writes nothing and verifies' {
        Invoke-Run $true | Out-Null
        $script:Dev.Writes.Clear()
        Invoke-Run $true | Should -Match 'already placed'
        $script:Dev.Writes.Count | Should -Be 0
    }

    It 'rebuilds both forms found in the task 200 / 204 shape, publishes once, and a second -Apply on the 206 shape writes nothing (task 206)' {
        $script:Dev = New-Dev $script:MatterOld $script:ProjectOld
        $out = Invoke-Run $true
        $script:Dev.Writes | Should -Be @("PATCH systemforms($($script:MatterId))", "PATCH systemforms($($script:ProjectId))", 'POST PublishXml')
        (ConvertTo-CanonicalXml (Get-FormXml $script:MatterId)) | Should -BeExactly (ConvertTo-CanonicalXml $script:MatterPlaced)
        (ConvertTo-CanonicalXml (Get-FormXml $script:ProjectId)) | Should -BeExactly (ConvertTo-CanonicalXml $script:ProjectPlaced)
        $out | Should -Match 'Accruals section'
        $script:Dev.Writes.Clear()
        Invoke-Run $true | Should -Match 'already placed'
        $script:Dev.Writes.Count | Should -Be 0
    }

    It 'a missing column refuses -Apply before the first write and lists it (exit 2 class)' {
        $script:Dev = New-Dev $script:MatterOld $script:ProjectOld
        $script:Dev.MissingColumns = @('sprk_matter.sprk_totalincurredspend', 'sprk_project.sprk_pendinginvoicecount')
        $e = Get-Refusal { Invoke-Run $true | Out-Null }
        $e | Should -BeOfType ([EscalationException])
        $e.Message | Should -Match 'missing columns: sprk_matter\.sprk_totalincurredspend, sprk_project\.sprk_pendinginvoicecount'
        $script:Dev.Writes.Count | Should -Be 0
        $script:Dev.Asked.Count | Should -Be 0
        @(Get-ChildItem -Path $BackupDirectory -Filter 'financials-placement-*.xml').Count | Should -Be 0
    }

    It 'a missing column refuses -Apply even when the forms are already placed, and -Apply -WhatIf too' {
        $script:Dev = New-Dev $script:MatterPlaced $script:ProjectPlaced
        $script:Dev.MissingColumns = @('sprk_project.sprk_accruedspend')
        (Get-Refusal { Invoke-Run $true | Out-Null }) | Should -BeOfType ([EscalationException])
        (Get-Refusal { Invoke-Run $true $false $true | Out-Null }) | Should -BeOfType ([EscalationException])
        $script:Dev.Writes.Count | Should -Be 0
    }

    It 'an accrual field found elsewhere on either form refuses -Apply before the first write (exit 2 class), naming the field' {
        $matterWith = $script:MatterXml -replace '<section name="invoices"><rows><row>', "<section name=""invoices""><rows><row>$(New-Cell 'sprk_accruedspend')"
        $script:Dev = New-Dev $matterWith
        $e = Get-Refusal { Invoke-Run $true | Out-Null }
        $e | Should -BeOfType ([EscalationException])
        $e.Message | Should -Match 'sprk_accruedspend already sits on the form outside section tab_billing_section_accruals'
        $script:Dev.Writes.Count | Should -Be 0
        $projectWith = $script:ProjectOld -replace '<section name="invoices"><rows><row>', "<section name=""invoices""><rows><row>$(New-Cell 'sprk_accruedreportingdate')"
        $script:Dev = New-Dev $script:MatterOld $projectWith
        $e = Get-Refusal { Invoke-Run $true | Out-Null }
        $e | Should -BeOfType ([EscalationException])
        $e.Message | Should -Match 'Project main form.*sprk_accruedreportingdate already sits'
        $script:Dev.Writes.Count | Should -Be 0
    }

    It 'the accrual labels written to the form are the display names read from each table' {
        $script:Dev = New-Dev $script:MatterOld $script:ProjectOld
        $script:Dev.Labels = @{ 'sprk_matter.sprk_accruedspend' = 'Accrued Spend (Matter)' }
        Invoke-Run $true | Out-Null
        (Get-FormXml $script:MatterId) | Should -Match 'description="Accrued Spend \(Matter\)"'
        (Get-FormXml $script:ProjectId) | Should -Match 'description="Accrued Spend"'
    }

    It 'edits only the form that still needs it' {
        $script:Dev = New-Dev $script:MatterPlaced $script:ProjectXml
        Invoke-Run $true | Out-Null
        $script:Dev.Writes | Should -Be @("PATCH systemforms($($script:ProjectId))", 'POST PublishXml')
    }

    It '-Apply -WhatIf asks for every write and writes nothing (no backup either)' {
        $script:Allow = $false
        Invoke-Run $true $false $true | Out-Null
        $script:Dev.Writes.Count | Should -Be 0
        $script:Dev.Asked.Count | Should -Be 3
        @(Get-ChildItem -Path $BackupDirectory -Filter 'financials-placement-*.xml').Count | Should -Be 0
        $script:WriteStarted | Should -BeFalse
    }

    It 'refuses on an unexpected shape before the first write (exit 2 class)' {
        $script:Dev = New-Dev (New-FormXml 'sprk_matternumber' $true (New-Cell 'sprk_newfield'))
        $e = Get-Refusal { Invoke-Run $true | Out-Null }
        $e | Should -BeOfType ([EscalationException])
        $script:Dev.Writes.Count | Should -Be 0
    }

    It 'refuses when a target form has unpublished changes that are not this run''s edit, even with -AllowPendingCollateral' {
        $script:Dev.Pending[$script:ProjectId] = $script:ProjectXml -replace 'sprk_other', 'sprk_someoneelse'
        $e = Get-Refusal { Invoke-Run $true $false $false $true | Out-Null }
        $e | Should -BeOfType ([EscalationException])
        $e.Message | Should -Match 'unpublished changes that are not the edit'
        $script:Dev.Writes.Count | Should -Be 0
    }

    It 'resumes when the pending text of a target form is exactly this run''s edit' {
        $script:Dev.Pending[$script:MatterId] = $script:MatterPlaced
        Invoke-Run $true | Out-Null
        $script:Dev.Published.Count | Should -Be 1
        Test-Placed (Get-FormXml $script:MatterId) $script:MatterSpec | Should -BeTrue
    }

    It 'resumes when the pending text is this run''s edit re-serialised by Dataverse (attribute order differs)' {
        # The same placed form with its attributes in another order (a re-serialisation): not this run's text byte for byte, but its edit.
        $script:Dev.Pending[$script:MatterId] = $script:MatterPlaced -replace '<section name="tab_billing_section_financials" id="sec1"', '<section id="sec1" name="tab_billing_section_financials"'
        Invoke-Run $true | Out-Null
        $script:Dev.Published.Count | Should -Be 1
    }

    It 'refuses a placed pending text that also changes something outside the owned parts (someone else''s edit on top)' {
        $script:Dev.Pending[$script:MatterId] = $script:MatterPlaced -replace 'sprk_other', 'sprk_someoneelse'
        $e = Get-Refusal { Invoke-Run $true | Out-Null }
        $e | Should -BeOfType ([EscalationException])
        $script:Dev.Writes.Count | Should -Be 0
    }

    It 'refuses when another pending item of either table would go live, unless -AllowPendingCollateral' {
        $script:Dev.Collateral = @('sprk_project|savedqueries: Active Projects (v1)')
        $e = Get-Refusal { Invoke-Run $true | Out-Null }
        $e | Should -BeOfType ([EscalationException])
        $e.Message | Should -Match 'Active Projects'
        $script:Dev.Writes.Count | Should -Be 0
        Invoke-Run $true $false $false $true | Out-Null
        $script:Dev.Published.Count | Should -Be 1
    }

    It 'stops before the publish when a pending item appears during the run (exit 1 class, after the edits)' {
        $script:Dev.MidRun = { $script:Dev.Collateral = @('sprk_matter|systemforms: Other (f-1)') }
        $e = Get-Refusal { Invoke-Run $true | Out-Null }
        $e | Should -Not -BeOfType ([EscalationException])
        $e.Message | Should -Match 'appeared'
        $script:Dev.Published.Count | Should -Be 0
        Get-ErrorTrailer | Should -Match 're-run to continue'
    }

    It 'stops before the publish when someone saves a target form between this run''s PATCH and its read-back (PR #3983 review)' {
        $script:Dev.AfterPatch = { param($id, $written) $written -replace 'sprk_other', 'sprk_someoneelse' }
        $e = Get-Refusal { Invoke-Run $true | Out-Null }
        $e | Should -Not -BeOfType ([EscalationException])
        $e.Message | Should -Match 'not this run''s edit'
        $script:Dev.Published.Count | Should -Be 0
        Get-ErrorTrailer | Should -Match 're-run to continue'
    }

    It 'publishes when the read-back is this run''s edit re-serialised by Dataverse (must-not-fire for the read-back check)' {
        $script:Dev.AfterPatch = { param($id, $written) $written -replace '<section name="tab_billing_section_financials" id="sec1"', '<section id="sec1" name="tab_billing_section_financials"' }
        Invoke-Run $true | Out-Null
        $script:Dev.Published.Count | Should -Be 1
    }

    It 'refuses -Apply on a host that is not dev before anything is initialised, read or written' {
        $e = Get-Refusal { Invoke-Run $true $false $false $false 'https://spaarke-prod.crm.dynamics.com' | Out-Null }
        $e | Should -BeOfType ([EscalationException])
        $e.Message | Should -Match 'dev only'
        $script:Dev.InitCalls.Count | Should -Be 0
        $script:Dev.Gets.Count | Should -Be 0
        (Get-PreflightRefusals $false 'https://spaarke-prod.crm.dynamics.com') | Should -BeNullOrEmpty
    }

    It 'carries Consistency: Strong on the context of the pending reads and the publish' {
        Invoke-Run $true | Out-Null
        foreach ($c in $script:Dev.CollateralCalls) { $c.Consistency | Should -Be 'Strong' }
        $script:Dev.PublishContexts[0].Headers['Consistency'] | Should -Be 'Strong'
    }
}

Describe 'the script is read-only except behind Confirm-Write (T5)' {
    BeforeAll {
        $script:Text = Get-Content -LiteralPath $script:ScriptPath -Raw
        $script:Fns = @($script:Ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false))
    }

    It 'has no REST call of its own' {
        $script:Text | Should -Not -Match '(?i)Invoke-RestMethod|Invoke-WebRequest|\bcurl\b|\baz\s+rest'
        $script:Text | Should -Match '(?m)^using module \.\\EbillingSchema\.psm1'
    }

    It 'sends the Dataverse writes only from functions that ask Confirm-Write first' {
        foreach ($fn in $script:Fns) {
            $body = $fn.Extent.Text
            if ($body -match '-Method\s+(PATCH|POST|PUT|DELETE)' -or $body -match 'Invoke-PublishXml -Context') {
                $fn.Name | Should -BeIn @('Edit-Forms', 'Publish-Tables')
                $body | Should -Match 'Confirm-Write'
            }
        }
    }

    It 'reads the attributes through Read-Dv (EbillingSchema.psm1, Consistency: Strong), never through a call of its own' {
        $fn = $script:Fns | Where-Object { $_.Name -eq 'Get-ColumnReport' }
        $fn.Extent.Text | Should -Match 'Read-Dv "EntityDefinitions\(LogicalName='
        $fn.Extent.Text | Should -Not -Match 'Invoke-RestMethod|Invoke-WebRequest'
        (Get-Content -LiteralPath $script:ModulePath -Raw) | Should -Match "Consistency\s*=\s*'Strong'"
    }

    It 'is dev only and starts in report mode' {
        $script:Text | Should -Match "DevHost = 'spaarkedev1\.crm\.dynamics\.com'"
        $script:Text | Should -Match 'if \(-not \$ApplyRequested -and -not \$VerifyRequested\)'
    }
}

Describe 'the SpaarkeMaster source (T6)' {
    BeforeAll {
        $script:Master = Join-Path $script:RepoRoot 'src' 'dataverse' 'solutions' 'SpaarkeMaster'
        # The label text of a field cell is blank in a _managed file (the platform shows the column's display name), so cell labels are left out.
        function Get-SourceShape([string]$FormXml) {
            $d = [xml]$FormXml
            foreach ($l in @($d.SelectNodes('//cell/labels/label'))) { $l.SetAttribute('description', '') }
            return ConvertTo-CanonicalXml $d.OuterXml
        }
        function Get-SourceForm($Spec, [string]$Suffix) {
            $path = Join-Path $script:Master 'Entities' $Spec.Table 'FormXml' 'main' "{$($Spec.Id)}$Suffix.xml"
            if (-not (Test-Path -LiteralPath $path)) {
                # The entity folder is spelled with the schema name (sprk_Matter); a case-sensitive file system needs the exact spelling.
                $dir = Get-ChildItem -LiteralPath (Join-Path $script:Master 'Entities') -Directory | Where-Object { $_.Name -ieq $Spec.Table }
                $path = Join-Path $dir.FullName 'FormXml' 'main' "{$($Spec.Id)}$Suffix.xml"
            }
            return ([xml][System.IO.File]::ReadAllText($path)).SelectSingleNode('/forms/systemform/form').OuterXml
        }
    }

    It 'contains the RecordSection control, registered and with its files (a form that names a missing control fails to import)' {
        $dir = Join-Path $script:Master 'Controls' $ControlName
        foreach ($f in 'ControlManifest.xml', 'ControlManifest.xml.data.xml', 'bundle.js') { Join-Path $dir $f | Should -Exist }
        $solution = [xml][System.IO.File]::ReadAllText((Join-Path $script:Master 'Other' 'Solution.xml'))
        @($solution.SelectNodes("//RootComponent[@type='66'][@schemaName='$ControlName']")).Count | Should -Be 1
    }

    It 'holds the Matter and Project main forms and their _managed copies in the placed shape' {
        foreach ($spec in $ExpectedForms) {
            foreach ($suffix in '', '_managed') {
                $form = Get-SourceForm $spec $suffix
                $built = ConvertTo-FormWithFinancialsSection $form $spec
                $built.Problems | Should -BeNullOrEmpty -Because "$($spec.Table)$suffix"
                (Get-SourceShape $form) -ceq (Get-SourceShape $built.Xml) | Should -BeTrue -Because "$($spec.Table)$suffix must be what the placement script builds"
            }
        }
    }

    It 'the shape check fires when a source form loses the control (control of the check above)' {
        $spec = $ExpectedForms[0]
        $doc = [xml](Get-SourceForm $spec '')
        $cell = $doc.SelectSingleNode("//section[@name='$SectionName']/rows/row/cell")
        [void]$cell.ParentNode.RemoveChild($cell)
        (Get-SourceShape $doc.OuterXml) -ceq (Get-SourceShape (ConvertTo-FormWithFinancialsSection $doc.OuterXml $spec).Xml) | Should -BeFalse
    }

    It 'opens the Procedures page from the Spaarke Administration menu, in the plain and the _managed site map' {
        foreach ($f in 'AppModuleSiteMap.xml', 'AppModuleSiteMap_managed.xml') {
            $map = [xml][System.IO.File]::ReadAllText((Join-Path $script:Master 'AppModuleSiteMaps' 'sprk_SpaarkeAdministration' $f))
            $entry = @($map.SelectNodes("//Group[SubArea[@Id='subarea_eb_rulereview']]/SubArea[@Id='subarea_eb_procedures']"))
            $entry.Count | Should -Be 1 -Because $f
            $entry[0].GetAttribute('Url') | Should -BeExactly '$webresource:sprk_procedurespage'
        }
    }

    It 'the script no longer edits the solution source' {
        $text = Get-Content -LiteralPath $script:ScriptPath -Raw
        $text | Should -Not -Match 'UpdateSource|SpaarkeMaster.+FormXml'
    }
}
