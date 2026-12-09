<#
.SYNOPSIS
    eBilling R1 task 200 - places the Financials section control (RecordSection PCF) on the live Matter and Project main forms.
    Guarded, idempotent, dev only.

.DESCRIPTION
    Today both forms show the finance figures in the section tab_billing_section_financials as nine plain field controls (the
    monthly timeline as raw JSON). Task 200 built the RecordSection control (solution RecordSectionPcf, imported on dev
    2026-12-09) to show them read only, with a timeline chart, a toolbar (AI summary, to-dos, Notepad, Refresh) and a collapsible
    title. This script makes the control the ONLY content of that section, with the section label hidden (the control's own title
    bar is the section header), and takes the Matter form's two Spaarke.SubgridRollup.onLoad handlers off the form: the control's
    refreshOnSubgrids does their job (design notes/200-record-section-pcf.md section 5; acceptance criterion 7: the handlers go only
    together with the placement).

    What changes, per form, and nothing else (a built-in check refuses any other difference):
      - the section's rows: the nine finance field cells are replaced by one cell holding the control (bound to the record number
        column, whose value the control never reads); the section gets showlabel="false" and columns="1";
      - one controlDescription for that control (the RecordSection parameters);
      - every Spaarke.SubgridRollup.onLoad handler on the form's events, and its library sprk_subgrid_parent_rollup.js once no
        handler names it.
    The COLUMNS are not touched. The control reads the values through the Web API, not from the form, so removing the field
    controls loses nothing (and no form script reads those nine fields).

    EXPECTED FORMS, pinned by form id and type 2 (main); an unexpected shape refuses, it is never guessed around:
      sprk_matter   4fa382f2-c273-f011-b4cb-6045bdd6a665  'Matter main form'
      sprk_project  5aa00242-5212-f111-8342-7ced8d1dc988  'Project main form'

    MODES
      (none)       READ-ONLY report per form: what would change, problems, pending (unpublished) items on both tables; then the
                   verdict (READY, BLOCKED with the reasons, or ALREADY PLACED). Nothing is written.
      -Apply       Edits the form(s) that need it, then publishes sprk_matter and sprk_project (one entity-scoped PublishXml through
                   scripts/lib/Publish-SolutionComponents.ps1, never tenant-wide), then verifies. Every refusal happens before the
                   first write (exit 2, nothing changed):
                     (a) the environment is not dev (before any Dataverse call);
                     (b) an expected form is missing, or the section is missing or not unique;
                     (c) the section holds a control that is neither a finance field nor this control (someone else's), or a removed
                         cell carries its own event handlers;
                     (d) the edit would change anything outside the section, the control description and the roll-up handlers;
                     (e) a target form has UNPUBLISHED changes that are not exactly the edit this run would write
                         (-AllowPendingCollateral does NOT override this);
                     (f) another pending (unpublished) form or view of either table would go live with the publish (D-83), unless
                         -AllowPendingCollateral is given.
      -Apply -WhatIf   The same refusals (read-only GETs) and "What if:" lines for every write; nothing is written.
      -Verify      READ-ONLY. Exit 0 only when both published forms are in the target shape; exit 1 otherwise.
      -UpdateSource  No Dataverse call: applies the same placement to the SpaarkeMaster form source (each form and its _managed
                   copy), so other environments get it through a SpaarkeMaster import. Only the <form> element changes.

    IDEMPOTENT. The target shape is built deterministically (fixed cell and control ids), so a placed form rebuilds to the same
    text: a second -Apply writes nothing. A run stopped between the edit and the publish is re-run to continue (the pending text
    equals this run's text: a resume, not foreign work).

    ROLLBACK. Before the first PATCH the published formxml of each edited form is saved to -BackupDirectory (path printed); PATCH it
    back and publish the table to undo.

    Web API calls: reads and edits through EbillingSchema.psm1 (Consistency: Strong, #2833); the pending-collateral reads and
    PublishXml through the shared procedure, whose context gets Consistency: Strong here (Get-PublishContext).

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Defaults to $env:DATAVERSE_URL, else dev. -Apply refuses anything but spaarkedev1.crm.dynamics.com.
.PARAMETER Apply
    Edit and publish. Without it the script only reports.
.PARAMETER Verify
    Read-only check of the published forms (exit 1 while one is not placed).
.PARAMETER AllowPendingCollateral
    With -Apply: publish although other pending forms or views of sprk_matter / sprk_project go live with it. Only after their
    owner agrees.
.PARAMETER BackupDirectory
    Where -Apply saves the published formxml of each edited form before the PATCH. Default: the system temp folder.
.PARAMETER UpdateSource
    Update the SpaarkeMaster form source files instead of Dataverse.

.EXAMPLE
    pwsh scripts/ebilling/Set-EbillingFinancialsSection.ps1
    pwsh scripts/ebilling/Set-EbillingFinancialsSection.ps1 -Apply -WhatIf
    pwsh scripts/ebilling/Set-EbillingFinancialsSection.ps1 -Apply
    pwsh scripts/ebilling/Set-EbillingFinancialsSection.ps1 -Verify
    pwsh scripts/ebilling/Set-EbillingFinancialsSection.ps1 -UpdateSource

.NOTES
    Project: ebilling-r1, task 200 (owner's go for the dev placement, 2026-12-09). Exit codes: 0 = done / report / verified,
    1 = error, verification failed, or stopped after the first write (re-run), 2 = refused before the first write. Other
    environments get the forms through a SpaarkeMaster import (the same change is in the SpaarkeMaster form source).
#>

using module .\EbillingSchema.psm1

[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [switch]$Apply,
    [switch]$Verify,
    [switch]$AllowPendingCollateral,
    [string]$BackupDirectory = [System.IO.Path]::GetTempPath(),
    [switch]$UpdateSource
)

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
. (Join-Path $PSScriptRoot '..' 'lib' 'Publish-SolutionComponents.ps1')
$DryRun = [bool]$WhatIfPreference
$DevHost = 'spaarkedev1.crm.dynamics.com'
$script:WriteStarted = $false

$SectionName = 'tab_billing_section_financials'
$ControlName = 'sprk_Spaarke.Records.RecordSection'
# The classic single-line text control: the default customControl of a text-bound PCF control.
$TextClassId = '{4273EDBD-AC1D-40D3-9FB2-095C621B552D}'
$FinanceFields = @('sprk_totalspendtodate', 'sprk_invoicecount', 'sprk_monthlyspendcurrent', 'sprk_totalbudget', 'sprk_monthovermonthvelocity',
    'sprk_remainingbudget', 'sprk_monthlyspendtimeline', 'sprk_budgetutilizationpercent', 'sprk_averageinvoiceamount')
$RollupFunction = 'Spaarke.SubgridRollup.onLoad'
$RollupLibrary = 'sprk_subgrid_parent_rollup.js'

# The section layout (notes/200-record-section-pcf.md section 3.3). Labels come from the attribute display names.
$LayoutJson = '{"_version":"1.0","title":"Financials","columns":3,"fields":[' +
    '{"name":"sprk_totalspendtodate","renderer":"currency"},{"name":"sprk_monthlyspendcurrent","renderer":"currency"},' +
    '{"name":"sprk_invoicecount","renderer":"number"},{"name":"sprk_totalbudget","renderer":"currency"},' +
    '{"name":"sprk_remainingbudget","renderer":"currency"},{"name":"sprk_budgetutilizationpercent","renderer":"percent"},' +
    '{"name":"sprk_averageinvoiceamount","renderer":"currency"},{"name":"sprk_monthovermonthvelocity","renderer":"percent"},' +
    '{"name":"sprk_monthlyspendtimeline","renderer":"timeline","span":3}]}'
$RefreshApiPath = '/api/finance/{entityPath}/{entityId}/recalculate'
$RefreshEntityPathMap = '{"sprk_matter":"matters","sprk_project":"projects"}'

# The two forms, pinned by id and type. CellId / ControlUid are fixed so the target shape is deterministic (idempotent rebuild).
$ExpectedForms = @(
    @{ Table = 'sprk_matter'; SourceFolder = 'sprk_Matter'; Id = '4fa382f2-c273-f011-b4cb-6045bdd6a665'; Name = 'Matter main form'; Type = 2
        BoundField = 'sprk_matternumber'; Subgrids = 'subgrid_invoice,subgrid_budgets'
        CellId = '{bac54d78-ff10-460e-9e2b-168317d437ac}'; ControlUid = '{8171ad87-7bd6-45a8-87a5-6ce6615ad4dc}' }
    @{ Table = 'sprk_project'; SourceFolder = 'sprk_Project'; Id = '5aa00242-5212-f111-8342-7ced8d1dc988'; Name = 'Project main form'; Type = 2
        BoundField = 'sprk_projectnumber'; Subgrids = 'Subgrid_invoices,Subgrid_budgets'
        CellId = '{69ce54fd-185d-44f1-911c-09a78436a75c}'; ControlUid = '{b44ea4cf-cc31-42b8-af32-21151aeed414}' }
)
$Tables = @($ExpectedForms | ForEach-Object { $_.Table })

# ---------------------------------------------------------------------------------------------------------------
# Pre-flight (pure)
# ---------------------------------------------------------------------------------------------------------------

function Get-PreflightRefusals([bool]$ApplyRequested, [string]$Url) {
    $r = [System.Collections.Generic.List[string]]::new()
    if (-not $ApplyRequested) { return $r.ToArray() }
    $hostName = try { ([uri]$Url).Host } catch { '' }
    if ($hostName -ne $DevHost) { $r.Add("-Apply is for dev only ($DevHost), not '$Url'") }
    return $r.ToArray()
}

# ---------------------------------------------------------------------------------------------------------------
# Pure transforms (XML text in, text out)
# ---------------------------------------------------------------------------------------------------------------

function ConvertTo-CanonicalXml([string]$Text) {
    if ([string]::IsNullOrWhiteSpace($Text)) { return '' }
    try { return ([xml]$Text).OuterXml } catch { return $Text }
}

function Get-ControlId($Spec) { return "$($Spec.BoundField)_financials" }

# The RecordSection parameters, the same for every form factor.
function Get-ParameterXml($Spec) {
    $e = { param($s) [System.Security.SecurityElement]::Escape($s) }
    return "<boundField type=`"SingleLine.Text`">$($Spec.BoundField)</boundField>" +
        '<title type="SingleLine.Text" static="true">FINANCIALS</title>' +
        "<layoutJson type=`"Multiple`" static=`"true`">$(& $e $LayoutJson)</layoutJson>" +
        '<collapsible type="TwoOptions" static="true">true</collapsible>' +
        '<initiallyCollapsed type="TwoOptions" static="true">false</initiallyCollapsed>' +
        '<sectionKey type="SingleLine.Text" static="true">financials</sectionKey>' +
        "<refreshApiPath type=`"SingleLine.Text`" static=`"true`">$(& $e $RefreshApiPath)</refreshApiPath>" +
        "<refreshEntityPathMap type=`"Multiple`" static=`"true`">$(& $e $RefreshEntityPathMap)</refreshEntityPathMap>" +
        "<refreshOnSubgrids type=`"SingleLine.Text`" static=`"true`">$(& $e $Spec.Subgrids)</refreshOnSubgrids>"
}

function Get-ControlDescriptionXml($Spec) {
    $p = Get-ParameterXml $Spec
    $x = "<controlDescription forControl=`"$($Spec.ControlUid)`">" +
        "<customControl id=`"$TextClassId`"><parameters><datafieldname>$($Spec.BoundField)</datafieldname></parameters></customControl>"
    foreach ($ff in 0, 2, 1) { $x += "<customControl name=`"$ControlName`" formFactor=`"$ff`"><parameters>$p</parameters></customControl>" }
    return $x + '</controlDescription>'
}

function Get-RowsXml($Spec) {
    return "<rows><row><cell id=`"$($Spec.CellId)`" locklevel=`"0`" colspan=`"1`" rowspan=`"1`" showlabel=`"false`">" +
        '<labels><label description="Financials" languagecode="1033" /></labels>' +
        "<control id=`"$(Get-ControlId $Spec)`" classid=`"$TextClassId`" datafieldname=`"$($Spec.BoundField)`" uniqueid=`"$($Spec.ControlUid)`" />" +
        '</cell></row></rows>'
}

# Removes a node and the indentation in front of it (a whitespace node; there is none in the live text).
function Remove-NodeWithIndent($Node) {
    $parent = $Node.ParentNode
    if ($Node.PreviousSibling -is [System.Xml.XmlWhitespace]) { [void]$parent.RemoveChild($Node.PreviousSibling) }
    [void]$parent.RemoveChild($Node)
}

function Import-Fragment($Doc, [string]$Xml) {
    $frag = [xml]$Xml
    return $Doc.ImportNode($frag.DocumentElement, $true)
}

# Removes, in place, what this script owns or replaces, so that two documents can be compared on everything else: the section's
# rows and the two attributes it sets, the control description of this control, the roll-up handlers and their library.
function Remove-OwnedParts($Doc, $Spec) {
    $sec = $Doc.SelectSingleNode("//section[@name='$SectionName']")
    if ($sec) {
        foreach ($r in @($sec.SelectNodes('rows'))) { [void]$sec.RemoveChild($r) }
        [void]$sec.RemoveAttribute('showlabel'); [void]$sec.RemoveAttribute('columns')
    }
    foreach ($cd in @($Doc.SelectNodes("/form/controlDescriptions/controlDescription[@forControl='$($Spec.ControlUid)']"))) { [void]$cd.ParentNode.RemoveChild($cd) }
    foreach ($h in @($Doc.SelectNodes("/form/events/event/Handlers/Handler[@functionName='$RollupFunction']"))) { [void]$h.ParentNode.RemoveChild($h) }
    foreach ($l in @($Doc.SelectNodes("/form/formLibraries/Library[@name='$RollupLibrary']"))) { [void]$l.ParentNode.RemoveChild($l) }
}

# The placement. Returns Xml (the target text), Changes (what differs from the input), Problems (the caller refuses on any).
function ConvertTo-FormWithFinancialsSection([string]$FormXml, $Spec) {
    $changes = [System.Collections.Generic.List[string]]::new()
    $problems = [System.Collections.Generic.List[string]]::new()
    # Whitespace is kept, so the same transform also serves the pretty-printed SpaarkeMaster form source (the live text has none).
    try { $doc = [System.Xml.XmlDocument]::new(); $doc.PreserveWhitespace = $true; $doc.LoadXml($FormXml) }
    catch { return [pscustomobject]@{ Xml = $FormXml; Changes = @(); Problems = @("the form xml does not parse: $($_.Exception.Message)") } }
    if ($doc.DocumentElement.LocalName -ne 'form') { $problems.Add("the form xml root is <$($doc.DocumentElement.LocalName)>, not <form>") }
    $sections = @($doc.SelectNodes("//section[@name='$SectionName']"))
    if ($sections.Count -ne 1) {
        $problems.Add("expected exactly one section $SectionName, found $($sections.Count)")
        return [pscustomobject]@{ Xml = $FormXml; Changes = @(); Problems = $problems.ToArray() }
    }
    $sec = $sections[0]

    # What the section holds today: only the nine finance fields, this control, or empty cells may go.
    foreach ($cell in @($sec.SelectNodes('rows/row/cell'))) {
        $ctl = $cell.SelectSingleNode('control')
        $isOurs = $ctl -and ($ctl.GetAttribute('uniqueid') -eq $Spec.ControlUid) -and ($ctl.GetAttribute('datafieldname') -eq $Spec.BoundField)
        # Any handler in a cell that goes (with or without a control) would be lost silently: refuse.
        if (-not $isOurs -and $cell.SelectSingleNode('.//Handler')) { $problems.Add("a cell in the section ($($cell.GetAttribute('id'))) carries event handlers: edit it by hand") }
        if (-not $ctl) { continue }
        $field = $ctl.GetAttribute('datafieldname'); $uid = $ctl.GetAttribute('uniqueid')
        if (-not $isOurs -and $field -notin $FinanceFields) { $problems.Add("the section holds control '$($ctl.GetAttribute('id'))' ($field), which is neither a finance field nor this control: edit it by hand") }
        if (-not $isOurs -and $uid -and $doc.SelectSingleNode("/form/controlDescriptions/controlDescription[@forControl='$uid']")) { $problems.Add("control '$($ctl.GetAttribute('id'))' has a control description: edit it by hand") }
        if (-not $isOurs) { $changes.Add("remove field control $field") }
    }
    $otherId = @($doc.SelectNodes("//control[@id='$(Get-ControlId $Spec)']") | Where-Object { $_.GetAttribute('uniqueid') -ne $Spec.ControlUid })
    if ($otherId.Count -gt 0) { $problems.Add("another control already uses the id '$(Get-ControlId $Spec)'") }

    # Rebuild the owned parts deterministically.
    # The new rows take the place of the first old <rows> (so the source keeps its indentation); any further <rows> go.
    $rows = Import-Fragment $doc (Get-RowsXml $Spec)
    $oldRows = @($sec.SelectNodes('rows'))
    if ($oldRows.Count -gt 0) { [void]$sec.ReplaceChild($rows, $oldRows[0]); foreach ($r in @($oldRows | Select-Object -Skip 1)) { Remove-NodeWithIndent $r } }
    else {
        $labels = $sec.SelectSingleNode('labels')
        if ($labels) { [void]$sec.InsertAfter($rows, $labels) } else { [void]$sec.PrependChild($rows) }
    }
    $sec.SetAttribute('showlabel', 'false'); $sec.SetAttribute('columns', '1')

    $cds = $doc.SelectSingleNode('/form/controlDescriptions')
    if (-not $cds) { $cds = $doc.DocumentElement.AppendChild($doc.CreateElement('controlDescriptions')) }
    $newCd = Import-Fragment $doc (Get-ControlDescriptionXml $Spec)
    $oldCd = $cds.SelectSingleNode("controlDescription[@forControl='$($Spec.ControlUid)']")
    if ($oldCd) { [void]$cds.ReplaceChild($newCd, $oldCd) }
    elseif ($cds.LastChild -is [System.Xml.XmlWhitespace]) {
        # Pretty-printed source: indent the new element like its siblings, before the closing tag's indentation.
        $end = $cds.LastChild
        [void]$cds.InsertBefore($doc.CreateWhitespace($end.Value + '  '), $end); [void]$cds.InsertBefore($newCd, $end)
    }
    else { [void]$cds.AppendChild($newCd) }

    $handlers = @($doc.SelectNodes("/form/events/event/Handlers/Handler[@functionName='$RollupFunction']"))
    foreach ($h in $handlers) { Remove-NodeWithIndent $h; $changes.Add("remove form handler $RollupFunction ($($h.GetAttribute('handlerUniqueId')))") }
    $stray = @($doc.SelectNodes("//Handler[@functionName='$RollupFunction']"))
    if ($stray.Count -gt 0) { $problems.Add("$($stray.Count) $RollupFunction handler(s) outside the form events: edit them by hand") }
    if (@($doc.SelectNodes("//Handler[@libraryName='$RollupLibrary']")).Count -eq 0) {
        foreach ($l in @($doc.SelectNodes("/form/formLibraries/Library[@name='$RollupLibrary']"))) { Remove-NodeWithIndent $l; $changes.Add("remove form library $RollupLibrary") }
    }
    $xml = $doc.OuterXml

    # Nothing outside the owned parts may differ (refuse on any difference: a script bug or a shape this script does not know).
    $a = [xml]$FormXml; Remove-OwnedParts $a $Spec
    $b = [xml]$xml; Remove-OwnedParts $b $Spec
    if ($a.OuterXml -cne $b.OuterXml) { $problems.Add('the edit would change the form outside the section, the control description and the roll-up handlers') }

    if ((ConvertTo-CanonicalXml $FormXml) -cne (ConvertTo-CanonicalXml $xml) -and $changes.Count -eq 0) { $changes.Add('place the Financials section control') }
    elseif ((ConvertTo-CanonicalXml $FormXml) -cne (ConvertTo-CanonicalXml $xml)) { $changes.Insert(0, 'place the Financials section control') }
    return [pscustomobject]@{ Xml = $xml; Changes = $changes.ToArray(); Problems = $problems.ToArray() }
}

# True when the text is already the target shape (rebuilding it changes nothing).
function Test-Placed([string]$FormXml, $Spec) {
    $r = ConvertTo-FormWithFinancialsSection $FormXml $Spec
    return (@($r.Problems).Count -eq 0) -and ((ConvertTo-CanonicalXml $FormXml) -ceq (ConvertTo-CanonicalXml $r.Xml))
}

# The SpaarkeMaster form source (solution packager layout: <forms><systemform><form>, pretty-printed, CRLF) with the same placement applied
# to its <form> element. Only the text of that element changes; the rest of the file stays byte for byte. Returns Text and Problems.
function ConvertTo-SourceFormWithFinancialsSection([string]$SourceText, $Spec) {
    $lf = $SourceText -replace "`r`n", "`n"
    $doc = [System.Xml.XmlDocument]::new(); $doc.PreserveWhitespace = $true
    try { $doc.LoadXml($lf) } catch { return [pscustomobject]@{ Text = $SourceText; Problems = @("the source does not parse: $($_.Exception.Message)") } }
    $form = $doc.SelectSingleNode('/forms/systemform/form')
    if (-not $form) { return [pscustomobject]@{ Text = $SourceText; Problems = @('the source has no /forms/systemform/form element') } }
    $old = $form.OuterXml
    $opens = [regex]::Matches($lf, '<form(?=[\s/>])')
    $start = if ($opens.Count -eq 1) { $opens[0].Index } else { -1 }
    $end = $lf.LastIndexOf('</form>')
    if ($start -lt 0 -or $end -lt $start -or $lf.Substring($start, $end + 7 - $start) -cne $old) {
        return [pscustomobject]@{ Text = $SourceText; Problems = @('the <form> element text is not where the script expects it (one <form>, written as Dataverse serialises it)') }
    }
    $r = ConvertTo-FormWithFinancialsSection $old $Spec
    if (@($r.Problems).Count -gt 0) { return [pscustomobject]@{ Text = $SourceText; Problems = $r.Problems } }
    $new = $lf.Substring(0, $start) + $r.Xml + $lf.Substring($end + 7)
    if ($SourceText.Contains("`r`n")) { $new = $new -replace "`n", "`r`n" }
    return [pscustomobject]@{ Text = $new; Problems = @() }
}

# ---------------------------------------------------------------------------------------------------------------
# Census (read-only)
# ---------------------------------------------------------------------------------------------------------------

function Read-Dv([string]$Path) { return Invoke-Dv -Path $Path }
function ConvertTo-FormId([string]$Id) { return ([string]$Id).Trim('{', '}').ToLowerInvariant() }

function Get-State {
    $forms = foreach ($e in $ExpectedForms) {
        $rows = @((Read-Dv "systemforms?`$select=name,formid,type,formxml&`$filter=formid eq $($e.Id)").value | Where-Object { (ConvertTo-FormId $_.formid) -eq $e.Id -and [int]$_.type -eq $e.Type })
        if ($rows.Count -ne 1) { [pscustomobject]@{ Spec = $e; Found = $false; Placed = $false; NewXml = $null; Changes = @(); Problems = @("form '$($e.Name)' ($($e.Id), type $($e.Type)) was not found") }; continue }
        $res = ConvertTo-FormWithFinancialsSection $rows[0].formxml $e
        [pscustomobject]@{
            Spec = $e; Found = $true; OldXml = $rows[0].formxml; NewXml = $res.Xml; Changes = $res.Changes; Problems = $res.Problems
            Placed = (@($res.Problems).Count -eq 0) -and ((ConvertTo-CanonicalXml $rows[0].formxml) -ceq (ConvertTo-CanonicalXml $res.Xml))
        }
    }
    return @($forms)
}

function Write-State($State) {
    foreach ($f in $State) {
        $s = $f.Spec
        $status = if (-not $f.Found) { 'NOT FOUND' } elseif ($f.Placed) { 'placed' } else { 'needs the placement' }
        Write-Host "$($s.Table) '$($s.Name)' ($($s.Id)): $status" -ForegroundColor $(if (-not $f.Found) { 'Red' } elseif ($f.Placed) { 'Yellow' } else { 'Cyan' })
        if ($f.Found -and -not $f.Placed) { foreach ($c in @($f.Changes)) { Write-Host "    $c" } }
        foreach ($p in @($f.Problems)) { Write-Host "    problem: $p" -ForegroundColor Red }
    }
}

# ---------------------------------------------------------------------------------------------------------------
# Pending (unpublished) changes of both tables (D-83)
# ---------------------------------------------------------------------------------------------------------------

function Get-PublishContext {
    if (-not $script:PublishContext) {
        $script:PublishContext = Get-DataverseApiContext -EnvironmentUrl $EnvironmentUrl
        $script:PublishContext.Headers['Consistency'] = 'Strong'
    }
    return $script:PublishContext
}

function Get-CollateralItemId([string]$Line) {
    if ($Line -match '\(([^()]+)\)\s*$') { return (ConvertTo-FormId $Matches[1]) }
    return ''
}

# Own = a target form to be edited whose pending text is NOT this run's text (never overridable). Foreign = anything else pending.
function Get-PendingReport($State) {
    $own = [System.Collections.Generic.List[string]]::new()
    $foreign = [System.Collections.Generic.List[string]]::new()
    $targets = @{}
    foreach ($f in @($State | Where-Object { $_.Found -and -not $_.Placed })) { $targets[(ConvertTo-FormId $f.Spec.Id)] = $f }
    foreach ($t in $Tables) {
        foreach ($line in @(Get-EntityPublishCollateral -Context (Get-PublishContext) -Entity $t)) {
            $id = Get-CollateralItemId $line
            if (-not $targets.ContainsKey($id)) { $foreign.Add("$t | $line"); continue }
            $f = $targets[$id]
            $unpublished = Read-Dv "systemforms($($f.Spec.Id))/Microsoft.Dynamics.CRM.RetrieveUnpublished()?`$select=formxml"
            $expected = if ($f.PSObject.Properties['WrittenXml']) { $f.WrittenXml } else { $f.NewXml }
            if ((ConvertTo-CanonicalXml $unpublished.formxml) -cne (ConvertTo-CanonicalXml $expected)) {
                $own.Add("form '$($f.Spec.Name)' ($($f.Spec.Id)) has unpublished changes that are not the edit this script would write (publishing would overwrite them): $line")
            }
        }
    }
    return [pscustomobject]@{ Own = $own.ToArray(); Foreign = $foreign.ToArray() }
}

function Write-PendingReport($Pending) {
    $n = @($Pending.Own).Count + @($Pending.Foreign).Count
    Write-Host "pending (unpublished) items on $($Tables -join ', '): $(if ($n -eq 0) { 'none' } else { $n })" -ForegroundColor $(if ($n -eq 0) { 'Cyan' } else { 'Yellow' })
    foreach ($x in @($Pending.Own)) { Write-Host "  OVERWRITE RISK  $x" -ForegroundColor Red }
    foreach ($x in @($Pending.Foreign)) { Write-Host "  would go live   $x" -ForegroundColor Yellow }
}

# ---------------------------------------------------------------------------------------------------------------
# Verdicts (pure)
# ---------------------------------------------------------------------------------------------------------------

function Test-AllPlaced($State) { return @($State | Where-Object { -not $_.Found -or -not $_.Placed }).Count -eq 0 }

function Get-ApplyBlockers($State, $Pending = $null, [bool]$AllowPending = $false) {
    $b = [System.Collections.Generic.List[string]]::new()
    foreach ($f in $State) { foreach ($p in @($f.Problems)) { $b.Add("$($f.Spec.Table) '$($f.Spec.Name)': $p") } }
    if ($Pending) {
        foreach ($x in @($Pending.Own)) { $b.Add($x) }
        if (-not $AllowPending) { foreach ($x in @($Pending.Foreign)) { $b.Add("pending (unpublished) item would go live with the publish (D-83; -AllowPendingCollateral after the owner agrees): $x") } }
    }
    return $b.ToArray()
}

function Get-VerifyProblems($State) {
    $p = [System.Collections.Generic.List[string]]::new()
    foreach ($f in $State) {
        if (-not $f.Found) { $p.Add("form '$($f.Spec.Name)' ($($f.Spec.Id)) was not found"); continue }
        if (-not $f.Placed) { $p.Add("form '$($f.Spec.Name)' is not in the target shape: $((@($f.Changes) + @($f.Problems)) -join '; ')") }
    }
    return $p.ToArray()
}

# ---------------------------------------------------------------------------------------------------------------
# Writes (only through -Apply after the refusals are empty; each asks Confirm-Write first)
# ---------------------------------------------------------------------------------------------------------------

function Confirm-Write([string]$Target, [string]$Action) { return $PSCmdlet.ShouldProcess($Target, $Action) }

function Save-Backup($Form) {
    $stamp = (Get-Date).ToUniversalTime().ToString('yyyyMMddTHHmmssZ')
    $path = Join-Path $BackupDirectory "financials-placement-$($Form.Spec.Table)-$($Form.Spec.Id)-$stamp.xml"
    [System.IO.File]::WriteAllText($path, $Form.OldXml, [System.Text.UTF8Encoding]::new($false))
    Write-Host "  backup of the published formxml: $path" -ForegroundColor DarkGray
}

function Edit-Forms($State) {
    $edited = 0
    foreach ($f in @($State | Where-Object { $_.Found -and -not $_.Placed })) {
        if (-not (Confirm-Write "form '$($f.Spec.Name)' ($($f.Spec.Id))" "PATCH formxml: $($f.Changes -join '; ')")) { continue }
        Save-Backup $f
        $script:WriteStarted = $true
        Invoke-Dv -Path "systemforms($($f.Spec.Id))" -Method PATCH -Body @{ formxml = $f.NewXml } | Out-Null
        $edited++; Write-Host "  EDITED   $($f.Spec.Table) '$($f.Spec.Name)'" -ForegroundColor Green
        $back = Read-Dv "systemforms($($f.Spec.Id))/Microsoft.Dynamics.CRM.RetrieveUnpublished()?`$select=formxml"
        if (-not [string]::IsNullOrWhiteSpace($back.formxml)) { $f | Add-Member -NotePropertyName WrittenXml -NotePropertyValue $back.formxml -Force }
    }
    return $edited
}

function Publish-Tables($State, [bool]$AllowPending) {
    if (-not (Confirm-Write ($Tables -join ', ') 'PublishXml (entity-scoped, through scripts/lib/Publish-SolutionComponents.ps1, never tenant-wide)')) { return }
    $pending = Get-PendingReport $State
    if (@($pending.Own).Count -gt 0) {
        throw "Refusing to publish: a target form changed during the run and publishing would overwrite it: $(@($pending.Own) -join '; '). Nothing was published by this step; the form edit is applied, so check the form and re-run to resume."
    }
    if (@($pending.Foreign).Count -gt 0 -and -not $AllowPending) {
        throw "Refusing to publish: $(@($pending.Foreign).Count) other pending form(s) / view(s) appeared and would go live too: $(@($pending.Foreign) -join '; '). Nothing was published by this step; re-run after the owner of those changes agrees (-AllowPendingCollateral)."
    }
    $script:WriteStarted = $true
    $entities = ($Tables | ForEach-Object { "<entity>$_</entity>" }) -join ''
    Invoke-WithTransientRetry { Invoke-PublishXml -Context (Get-PublishContext) -ParameterXml "<importexportxml><entities>$entities</entities></importexportxml>" }
    Write-Host "  published $($Tables -join ', ')" -ForegroundColor Green
}

# ---------------------------------------------------------------------------------------------------------------
# Run
# ---------------------------------------------------------------------------------------------------------------

function Invoke-Placement([bool]$ApplyRequested, [bool]$VerifyRequested, [bool]$DryRunMode, [bool]$AllowPending, [string]$Url) {
    $refusals = @(Get-PreflightRefusals $ApplyRequested $Url)
    if ($refusals.Count -gt 0) { throw [EscalationException]::new("Refusing to apply: $($refusals -join '; '). Nothing was changed.") }
    $null = Initialize-EbillingSchema -EnvironmentUrl $Url -SolutionUniqueName 'SpaarkeMaster' -DryRun:$DryRunMode

    $state = Get-State
    Write-State $state
    $needsEdit = @($state | Where-Object { $_.Found -and -not $_.Placed }).Count -gt 0
    $pending = [pscustomobject]@{ Own = @(); Foreign = @() }
    if ($needsEdit) { $pending = Get-PendingReport $state; Write-PendingReport $pending }
    $blockers = @(Get-ApplyBlockers $state $pending $AllowPending)
    $placed = Test-AllPlaced $state
    Write-Host ''
    if ($placed) { Write-Host 'VERDICT: ALREADY PLACED - both forms show the Financials section control' -ForegroundColor Yellow }
    elseif ($blockers.Count -eq 0) { Write-Host 'VERDICT: READY' -ForegroundColor Green }
    else { Write-Host 'VERDICT: BLOCKED' -ForegroundColor Red; foreach ($x in $blockers) { Write-Host "  - $x" -ForegroundColor Red } }

    if (-not $ApplyRequested -and -not $VerifyRequested) {
        Write-Host ''
        Write-Host 'Report only. Nothing was changed. To place the control: -Apply (add -WhatIf for a dry run).' -ForegroundColor Cyan
        return
    }

    if ($ApplyRequested) {
        Write-Host ''
        Write-Host 'Apply' -ForegroundColor Cyan
        if ($placed) { Write-Host '  nothing to do: already placed' -ForegroundColor Yellow }
        else {
            if ($blockers.Count -gt 0) { throw [EscalationException]::new("Refusing to apply: $($blockers.Count) reason(s): $($blockers -join '; '). Nothing was changed.") }
            Write-Host '1. Forms' -ForegroundColor Cyan
            $null = Edit-Forms $state
            Write-Host '2. Publish' -ForegroundColor Cyan
            Publish-Tables $state $AllowPending
        }
    }

    if ($VerifyRequested -or ($ApplyRequested -and -not $DryRunMode)) {
        Write-Host ''
        Write-Host 'Verify' -ForegroundColor Cyan
        $problems = @()
        for ($i = 0; $i -lt 4; $i++) {
            $problems = @(Get-VerifyProblems (Get-State))
            if ($problems.Count -eq 0) { break }
            if ($ApplyRequested) { Start-Sleep -Seconds 5 } else { break }
        }
        if ($problems.Count -gt 0) { throw "Verification failed: $($problems -join '; ')" }
        Write-Host '  both published forms show the Financials section control; the roll-up handlers are gone' -ForegroundColor Green
    }
}

# -UpdateSource: the same placement on the SpaarkeMaster form source (each form and its _managed copy). No Dataverse call. A file
# already placed is left as it is. Throws on a file it cannot place, before writing any file.
function Get-SourceFormPaths($Spec, [string]$RepoRoot) {
    $dir = Join-Path $RepoRoot 'src' 'dataverse' 'solutions' 'SpaarkeMaster' 'Entities' $Spec.SourceFolder 'FormXml' 'main'
    return @("{$($Spec.Id)}.xml", "{$($Spec.Id)}_managed.xml" | ForEach-Object { Join-Path $dir $_ })
}

function Update-SourceForms([string]$RepoRoot) {
    $planned = [System.Collections.Generic.List[object]]::new()
    foreach ($e in $ExpectedForms) {
        foreach ($path in Get-SourceFormPaths $e $RepoRoot) {
            if (-not (Test-Path -LiteralPath $path)) { throw "source form not found: $path" }
            $text = [System.IO.File]::ReadAllText($path)
            $r = ConvertTo-SourceFormWithFinancialsSection $text $e
            if (@($r.Problems).Count -gt 0) { throw "cannot place the control in ${path}: $($r.Problems -join '; ')" }
            if ($r.Text -ceq $text) { Write-Host "  unchanged $path" -ForegroundColor Yellow; continue }
            $planned.Add([pscustomobject]@{ Path = $path; Text = $r.Text })
        }
    }
    foreach ($p in $planned) {
        # The source files are UTF-8 with a BOM.
        [System.IO.File]::WriteAllText($p.Path, $p.Text, [System.Text.UTF8Encoding]::new($true))
        Write-Host "  updated $($p.Path)" -ForegroundColor Green
    }
}

function Get-ErrorTrailer {
    if ($script:WriteStarted) { return 'Steps already done stay done; re-run to continue (every step skips work already done).' }
    return 'Nothing was written (the error happened before the first write).'
}

# ---------------------------------------------------------------------------------------------------------------
# Entry
# ---------------------------------------------------------------------------------------------------------------

Write-Host ''
Write-Host 'eBilling task 200 - place the Financials section control on the Matter and Project main forms' -ForegroundColor Cyan
Write-Host "Environment: $EnvironmentUrl   Mode: $(if ($UpdateSource) { 'UPDATE SOURCE (SpaarkeMaster form files only; no Dataverse call)' } elseif ($Apply -and $DryRun) { 'APPLY -WhatIf (no writes; read-only GETs still run)' } elseif ($Apply) { 'APPLY' } elseif ($Verify) { 'VERIFY (read-only)' } else { 'REPORT (read-only)' })"
Write-Host ''

try {
    if ($UpdateSource) { Update-SourceForms (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path }
    else { Invoke-Placement ([bool]$Apply) ([bool]$Verify) $DryRun ([bool]$AllowPendingCollateral) $EnvironmentUrl }
}
catch [EscalationException] {
    Write-Host ''
    Write-Host "ESCALATION - REFUSED: $($_.Exception.Message)" -ForegroundColor Red
    exit 2
}
catch {
    Write-Host ''
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host (Get-ErrorTrailer) -ForegroundColor Red
    exit 1
}

Write-Host ''
if ($Apply -and $DryRun) { Write-Host 'WhatIf run: nothing was written (read-only GETs against Dataverse did run).' -ForegroundColor Cyan }
exit 0
