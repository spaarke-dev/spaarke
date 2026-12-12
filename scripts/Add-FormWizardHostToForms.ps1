#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Places the form-level wizard host PCF (sprk_Spaarke.Wizards.FormWizardHost) on the 12 main forms the owner chose
    (spaarke-mda-darkmode-theme-r3 task 065; notes/decisions.md#form-host-forms). DRY RUN by default; -Apply writes and
    publishes; -Verify checks; -Remove -Apply takes the host off again (rollback).
.DESCRIPTION
    WHY. A ribbon script or VisualHost "+" opens a wizard in-app (SprkModal, dark, one header) only when the form it runs
    on carries the host; otherwise it falls back to navigateTo (ADR-006 revision 2.4). The host renders nothing until a
    launch and never reads or writes its bound column (FormWizardHost/control/index.ts: getOutputs returns {}).
    WHAT, per target form (the procedure of spike A, notes/spikes/spike-a/live/spikeA-go2.ps1, without its form copy and
    OnLoad handler, which the production host does not need):
      - one new row at the end of the first visible section of the first visible tab, skipping sections named sprk_*
        (other scripts own them, and form script can hide them; a host in a hidden section never starts, spike A GO 2c),
        holding one unlabelled cell with one DISABLED control bound to the table's primary name column (String);
      - one <controlDescription> naming the PCF for form factors 0, 1 and 2.
    Nothing else on the form changes. Ids derive from the form id, so a re-run yields the same XML.
    DRAFTS. Edits start from the unpublished form (RetrieveUnpublished). A draft that differs from the published form by
    anything other than this script's own host is someone else's unsaved work: REFUSE. A draft that differs only by the host
    (an earlier -Apply stopped before its publish) is finished by -Apply (publish only) or undone by -Remove -Apply.
    PUBLISH. Through scripts/lib/Publish-SolutionComponents.ps1 (the repo's only allowed publish: Invoke-PublishXml, with a
    timeout), scoped to the changed tables. A table publish publishes every pending form, view and chart of the table, so
    the script REFUSES first when any table holds pending changes other than the target forms (Get-EntityPublishCollateral).
    After the publish every target is read back (-Verify logic).
    REFUSES (exit 2, nothing written): FORM_NOT_FOUND (404, or another table), MANAGED_FORM, BOUND_COLUMN_TYPE (not
    String), NO_VISIBLE_SECTION, DRAFT_PENDING (someone else's unpublished edit on a target form), PENDING_CHANGES (other
    unpublished work on a target table), CONTROL_NOT_IMPORTED (-Apply only), XML_CHANGED (the serialized form lost or
    changed an original element), HOST_NOT_IN_CELL (-Remove found a host control outside a cell).
    A write that fails part-way prints the forms already written and how to finish or roll back; exit 3.
    -Verify (exit 1 on a failure): the PCF is imported, and each target's PUBLISHED form holds exactly one host control in a
    visible, non-sprk_ section of the first visible tab, with its controlDescription.
.EXAMPLE
    pwsh -File scripts/Add-FormWizardHostToForms.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com
    pwsh -File scripts/Add-FormWizardHostToForms.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -Apply
    pwsh -File scripts/Add-FormWizardHostToForms.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -Verify
    pwsh -File scripts/Add-FormWizardHostToForms.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -Remove -Apply
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$EnvironmentUrl,
    [switch]$Apply,
    [switch]$Verify,
    [switch]$Remove
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib' 'Publish-SolutionComponents.ps1')

$ControlName = 'sprk_Spaarke.Wizards.FormWizardHost'
$TextClassId = '{4273EDBD-AC1D-40d3-9FB2-095C621B552D}'
# Owner decision 2026-12-09 (#form-host-forms). Ids from spaarkedev1; another environment needs its own list.
$Targets = @(
    @{ Table = 'sprk_matter';         FormId = '4fa382f2-c273-f011-b4cb-6045bdd6a665'; Name = 'Matter main form' }
    @{ Table = 'sprk_project';        FormId = '5aa00242-5212-f111-8342-7ced8d1dc988'; Name = 'Project main form' }
    @{ Table = 'sprk_workassignment'; FormId = '7e578eef-761d-f111-88b3-7c1e520aa4df'; Name = 'Work Assignment main form' }
    @{ Table = 'sprk_event';          FormId = 'eaf22dcb-9aff-f011-8406-7c1e525abd8b'; Name = 'Event main form' }
    @{ Table = 'sprk_event';          FormId = '835b8ee8-ba1d-f111-88b3-7ced8d1dc988'; Name = 'Event Assign Work main form' }
    @{ Table = 'sprk_invoice';        FormId = '93aa1c69-0406-f111-8406-7c1e525abd8b'; Name = 'Invoice main form' }
    @{ Table = 'sprk_budget';         FormId = '2da25f11-1009-f111-8407-7c1e520aa4df'; Name = 'Budget main form' }
    @{ Table = 'sprk_document';       FormId = '9088d6a4-4cf2-f011-8406-7c1e520aa4df'; Name = 'Document main form' }
    @{ Table = 'sprk_communication';  FormId = 'b58ec3d8-0982-f111-8076-7ced8ddc4cc6'; Name = 'Message main form' }
    @{ Table = 'sprk_reportcard';     FormId = 'a8d2261e-7979-f111-ab0e-7ced8ddc4cc6'; Name = 'Report Card main form' }
    @{ Table = 'sprk_analysis';       FormId = 'd408a721-77d7-f011-8406-7c1e525abd8b'; Name = 'Analysis main form' }
    @{ Table = 'sprk_organization';   FormId = '07000450-aa00-f111-8406-7c1e525abd8b'; Name = 'Organization main form' }
)

function Stop-Refuse([string]$Code, [string]$Message) { Write-Host "REFUSE $Code  $Message" -ForegroundColor Red; exit 2 }

# A GUID derived from the form id and a purpose, so a re-run produces identical XML.
function Get-StableGuid([string]$Seed) {
    $md5 = [System.Security.Cryptography.MD5]::Create()
    try { return '{' + ([guid]::new($md5.ComputeHash([Text.Encoding]::UTF8.GetBytes($Seed)))).ToString() + '}' } finally { $md5.Dispose() }
}

function Read-FormXml([string]$Xml) { $d = [xml]::new(); $d.PreserveWhitespace = $true; $d.LoadXml($Xml); return , $d }

function Test-Visible($Node) { $Node.GetAttribute('visible') -ne 'false' }

# The first visible, non-sprk_ section of the first visible tab, or $null.
function Get-TargetSection([xml]$Doc) {
    $tab = @($Doc.SelectNodes('/form/tabs/tab') | Where-Object { Test-Visible $_ }) | Select-Object -First 1
    if (-not $tab) { return $null }
    return @($tab.SelectNodes('.//section') | Where-Object { (Test-Visible $_) -and -not $_.GetAttribute('name').StartsWith('sprk_') }) | Select-Object -First 1
}

# Callers wrap these in @(): a one-item result is unwrapped by PowerShell.
# The host's controlDescriptions (uniqueid comparison is case-insensitive: Dataverse may re-case GUIDs on save).
function Get-HostDescriptions([xml]$Doc) {
    return @($Doc.SelectNodes("/form/controlDescriptions/controlDescription[customControl/@name='$ControlName']"))
}
function Get-HostControls([xml]$Doc) {
    $ids = @(@(Get-HostDescriptions $Doc) | ForEach-Object { $_.GetAttribute('forControl').ToLowerInvariant() })
    return @($Doc.SelectNodes('//control') | Where-Object { $ids -contains $_.GetAttribute('uniqueid').ToLowerInvariant() })
}

# Takes every host control and its controlDescription off $Doc. Removes only the host's cell, and its row only when the
# row holds nothing else, so a field a maker later put into the same row survives.
function Remove-Host([xml]$Doc, [string]$Label) {
    foreach ($c in @(Get-HostControls $Doc)) {
        $cell = $c.ParentNode
        if ($cell.LocalName -ne 'cell') { Stop-Refuse 'HOST_NOT_IN_CELL' "$Label - host control parent is <$($cell.LocalName)>" }
        $row = $cell.ParentNode
        if (@($row.SelectNodes('cell')).Count -gt 1) { [void]$row.RemoveChild($cell) } else { [void]$row.ParentNode.RemoveChild($row) }
    }
    foreach ($d in @(Get-HostDescriptions $Doc)) { [void]$d.ParentNode.RemoveChild($d) }
}

# Every element, in document order, as "path|attributes|text".
function Get-ElementSignature([xml]$Doc) {
    $out = [System.Collections.Generic.List[string]]::new()
    foreach ($n in $Doc.SelectNodes('//*')) {
        $attrs = ($n.Attributes | Sort-Object Name | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join ';'
        $text = ($n.ChildNodes | Where-Object { $_.NodeType -eq 'Text' } | ForEach-Object { $_.Value }) -join ''
        $out.Add("$($n.Name)|$attrs|$text")
    }
    return , $out
}

# Parse check on the TEXT that will be sent: every element of the original form text is still present, in order, unchanged.
function Test-Preserved([string]$OriginalXml, [string]$NewXml) {
    $before = Get-ElementSignature (Read-FormXml $OriginalXml)
    $after = Get-ElementSignature (Read-FormXml $NewXml)
    $i = 0
    foreach ($s in $after) { if ($i -lt $before.Count -and $s -eq $before[$i]) { $i++ } }
    return $i -eq $before.Count
}

$api = "$($EnvironmentUrl.TrimEnd('/'))/api/data/v9.2"
$token = az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv
if ([string]::IsNullOrEmpty($token)) { throw "No access token for $EnvironmentUrl. Run 'az login' first." }
$h = @{ Authorization = "Bearer $token"; Accept = 'application/json'; 'Content-Type' = 'application/json; charset=utf-8'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0' }
$ctx = @{ Api = $api; Headers = $h }

function Get-Form([hashtable]$T, [switch]$Unpublished) {
    $path = if ($Unpublished) { "systemforms($($T.FormId))/Microsoft.Dynamics.CRM.RetrieveUnpublished()" } else { "systemforms($($T.FormId))" }
    try { return Invoke-RestMethod -Headers $h -Uri "$api/$path`?`$select=name,objecttypecode,ismanaged,formxml" }
    catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 404) { return $null } throw }
}

# Checks the PUBLISHED forms. Returns the number of failures.
function Invoke-Verify {
    $failed = 0
    $control = @((Invoke-RestMethod -Headers $h -Uri "$api/customcontrols?`$select=name,version&`$filter=name eq '$ControlName'").value)
    if ($control.Count -gt 0) { Write-Host "PASS  PCF $ControlName imported (version $($control[0].version))" -ForegroundColor Green }
    else { $failed++; Write-Host "FAIL  PCF $ControlName not imported: the platform would show a plain text box instead" -ForegroundColor Red }
    foreach ($t in $Targets) {
        $f = Get-Form $t
        if (-not $f) { $failed++; Write-Host "FAIL  $($t.Table) $($t.FormId) not found" -ForegroundColor Red; continue }
        $doc = Read-FormXml $f.formxml
        $hosts = @(Get-HostControls $doc)
        $section = Get-TargetSection $doc
        $inSection = $section -and $hosts.Count -eq 1 -and @($section.SelectNodes('.//control') | Where-Object { $_.GetAttribute('uniqueid') -eq $hosts[0].GetAttribute('uniqueid') }).Count -eq 1
        if ($inSection) { Write-Host "PASS  $($t.Table) '$($f.name)' host bound to $($hosts[0].GetAttribute('datafieldname')) in '$($section.GetAttribute('name'))'" -ForegroundColor Green }
        else { $failed++; Write-Host "FAIL  $($t.Table) '$($f.name)' host controls: $($hosts.Count); in first visible section: $([bool]$inSection)" -ForegroundColor Red }
    }
    return $failed
}

$mode = if ($Verify) { 'VERIFY' } elseif ($Remove) { if ($Apply) { 'REMOVE' } else { 'REMOVE dry run' } } elseif ($Apply) { 'APPLY' } else { 'DRY RUN' }
Write-Host "FormWizardHost placement - $mode - $EnvironmentUrl"

if ($Verify) {
    $failed = Invoke-Verify
    Write-Host "$(if ($failed) { "$failed failure(s)." } else { 'All checks pass.' })"
    exit ([int]($failed -gt 0))
}

$control = @((Invoke-RestMethod -Headers $h -Uri "$api/customcontrols?`$select=name,version&`$filter=name eq '$ControlName'").value)
if ($control.Count -gt 0) { Write-Host "PCF $ControlName imported (version $($control[0].version))" }
else {
    Write-Host "PCF $ControlName NOT imported" -ForegroundColor Yellow
    if ($Apply -and -not $Remove) { Stop-Refuse 'CONTROL_NOT_IMPORTED' 'import the SpaarkeFormWizardHost solution first' }
}

# Read and check every form before writing any (fail closed: one refusal writes nothing).
$plan = @(foreach ($t in $Targets) {
    $pub = Get-Form $t
    $draft = Get-Form $t -Unpublished
    if (-not $pub -or -not $draft -or $pub.objecttypecode -ne $t.Table) { Stop-Refuse 'FORM_NOT_FOUND' "$($t.Table) $($t.FormId) '$($t.Name)'" }
    $label = "$($t.Table) '$($pub.name)'"
    # The draft may differ from the published form only by this script's own host (an earlier run that stopped before its publish).
    $draftDoc = Read-FormXml $draft.formxml
    if ($draft.formxml -ne $pub.formxml) {
        $stripped = Read-FormXml $draft.formxml; Remove-Host $stripped $label
        $pubStripped = Read-FormXml $pub.formxml; Remove-Host $pubStripped $label
        if ($stripped.OuterXml -ne $pubStripped.OuterXml) { Stop-Refuse 'DRAFT_PENDING' "$label has unpublished edits by someone else; publish or discard them first" }
    }
    $hasHost = @(Get-HostControls $draftDoc).Count -gt 0
    $pubHasHost = @(Get-HostControls (Read-FormXml $pub.formxml)).Count -gt 0
    $needsWrite = if ($Remove) { $hasHost } else { -not $hasHost }
    $needsPublish = $needsWrite -or ($hasHost -ne $pubHasHost)
    if ($pub.ismanaged -and $needsWrite) { Stop-Refuse 'MANAGED_FORM' $label }
    $bound = (Invoke-RestMethod -Headers $h -Uri "$api/EntityDefinitions(LogicalName='$($t.Table)')?`$select=PrimaryNameAttribute").PrimaryNameAttribute
    $type = (Invoke-RestMethod -Headers $h -Uri "$api/EntityDefinitions(LogicalName='$($t.Table)')/Attributes(LogicalName='$bound')?`$select=AttributeType").AttributeType
    if ($type -ne 'String') { Stop-Refuse 'BOUND_COLUMN_TYPE' "$($t.Table).$bound is $type, not String" }
    [pscustomobject]@{ T = $t; Label = $label; Draft = $draft; Doc = $draftDoc; Bound = $bound; NeedsWrite = $needsWrite; NeedsPublish = $needsPublish }
})

# Build the new XML for every form that needs a write.
foreach ($p in $plan) {
    if (-not $p.NeedsWrite) {
        Write-Host "$(if ($p.NeedsPublish) { 'PLAN ' } else { 'SKIP ' }) $($p.Label) - $(if ($p.NeedsPublish) { 'draft already done, publish only' } else { 'nothing to do' })"
        continue
    }
    $doc = $p.Doc
    if ($Remove) {
        Remove-Host $doc $p.Label
        Write-Host "PLAN  $($p.Label) - remove the host"
    } else {
        $section = Get-TargetSection $doc
        if (-not $section) { Stop-Refuse 'NO_VISIBLE_SECTION' $p.Label }
        $uid = Get-StableGuid "FormWizardHost|$($p.T.FormId)|control"
        $cellId = Get-StableGuid "FormWizardHost|$($p.T.FormId)|cell"
        $frag = $doc.CreateDocumentFragment()
        $frag.InnerXml = "<row><cell id=`"$cellId`" showlabel=`"false`" locklevel=`"0`" colspan=`"1`" rowspan=`"1`"><labels><label description=`"Wizard host`" languagecode=`"1033`" /></labels><control id=`"formwizardhost_$($p.Bound)`" classid=`"$TextClassId`" datafieldname=`"$($p.Bound)`" disabled=`"true`" uniqueid=`"$uid`" /></cell></row>"
        [void]$section.SelectSingleNode('rows').AppendChild($frag)
        $descs = $doc.SelectSingleNode('/form/controlDescriptions')
        if (-not $descs) { $descs = $doc.DocumentElement.AppendChild($doc.CreateElement('controlDescriptions')) }
        $cc = "<customControl id=`"$TextClassId`"><parameters><datafieldname>$($p.Bound)</datafieldname></parameters></customControl>"
        foreach ($ff in 0, 1, 2) { $cc += "<customControl formFactor=`"$ff`" name=`"$ControlName`"><parameters><boundField type=`"SingleLine.Text`">$($p.Bound)</boundField></parameters></customControl>" }
        $frag = $doc.CreateDocumentFragment(); $frag.InnerXml = "<controlDescription forControl=`"$uid`">$cc</controlDescription>"
        [void]$descs.AppendChild($frag)
        if (-not (Test-Preserved $p.Draft.formxml $doc.OuterXml)) { Stop-Refuse 'XML_CHANGED' "$($p.Label) - the serialized form lost or changed an original element" }
        $sectionName = $section.GetAttribute('name'); if (-not $sectionName) { $sectionName = '(unnamed, ' + $section.GetAttribute('id') + ')' }
        Write-Host ("PLAN  {0} - add host bound to {1} in section {2}" -f $p.Label, $p.Bound, $sectionName)
    }
    $p | Add-Member -NotePropertyName Xml -NotePropertyValue $doc.OuterXml
}

$toWrite = @($plan | Where-Object { $_.NeedsWrite })
$tables = @($plan | Where-Object { $_.NeedsPublish } | ForEach-Object { $_.T.Table } | Sort-Object -Unique)

# A table publish publishes ALL its pending forms, views and charts: refuse when anything other than the targets is pending.
$targetIds = @($Targets | ForEach-Object { $_.FormId })
foreach ($tbl in $tables) {
    $pending = @(Get-EntityPublishCollateral -Context $ctx -Entity $tbl -ExcludeIds $targetIds)
    if ($pending.Count -gt 0) { $pending | ForEach-Object { Write-Host "  pending on ${tbl}: $_" }; Stop-Refuse 'PENDING_CHANGES' "$tbl has unpublished changes that a publish would ship" }
}
Write-Host "Pending changes on the $($tables.Count) table(s) to publish: none besides the targets."

if (-not $Apply) { Write-Host "Dry run: $($toWrite.Count) form(s) would be written, $($tables.Count) table(s) published. Nothing sent."; exit 0 }
if ($tables.Count -eq 0) { Write-Host 'Nothing to do.'; exit 0 }

$written = @()
try {
    foreach ($p in $toWrite) {
        $body = @{ formxml = $p.Xml } | ConvertTo-Json -Depth 3
        Invoke-RestMethod -Method Patch -Headers $h -Uri "$api/systemforms($($p.T.FormId))" -Body ([Text.Encoding]::UTF8.GetBytes($body)) -TimeoutSec 300 | Out-Null
        $written += $p.Label
        Write-Host "WROTE $($p.Label) (draft)" -ForegroundColor Cyan
    }
    Invoke-PublishXml -Context $ctx -ParameterXml (New-PublishParameterXml -Entities $tables)
    Write-Host "PUBLISHED $($tables -join ', ')"
} catch {
    Write-Host "FAILED part-way: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "Drafts written but NOT published: $(if ($written) { $written -join '; ' } else { 'none' })" -ForegroundColor Red
    Write-Host 'Re-run with -Apply to finish (it publishes the drafts it finds), or with -Remove -Apply to roll back.' -ForegroundColor Red
    exit 3
}

Write-Host 'Read-back:'
$failed = Invoke-Verify
if ($Remove) {
    Write-Host 'Rollback complete (the read-back above should show 0 host controls per form).'
    exit 0
}
exit ([int]($failed -gt 0))
