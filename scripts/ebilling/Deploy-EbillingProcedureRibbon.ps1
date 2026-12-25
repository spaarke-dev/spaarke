#!/usr/bin/env pwsh
<#
.SYNOPSIS
    ebilling-r1 task 196: adds the "Manage in Procedures page" form command on sprk_procedure (or, with -Table, sprk_procedureversion), which opens the Procedures page on that procedure.
    DRY RUN by default (zero writes); -Apply imports; -Verify checks.

.DESCRIPTION
    WHY. The Procedures page (web resource sprk_procedurespage) opens on a given procedure (data=procedureId). The form command is the way in from the
    Procedure form. It calls
    Spaarke.ApExport.Ribbon.openProceduresPage in the web resource sprk_/scripts/apexport_ribbon.js, so that web resource must be on the environment
    first: the dry run and -Apply refuse while the live copy has no openProceduresPage, and while sprk_procedurespage is not on the environment.
    -Table sprk_procedureversion does the same for the Procedure Version form (step 6): its command calls openProceduresPageFromVersion, which opens
    the page on the version's procedure; its shell is ProcedureVersionRibbons, and its checked-in diff also holds the three Assign hides (task 051).

    WHAT. The checked-in source of truth is src/dataverse/solutions/SpaarkeMaster/Entities/sprk_procedure/RibbonDiff.xml (one CustomAction, one
    command, one display rule, two labels, and the hides of the platform New buttons: the form is locked, so a new record could not be filled in there). This script packs it into the dedicated ribbon-only solution ProcedureRibbons (the shell
    infrastructure/dataverse/ribbon/ProcedureRibbons holds the sprk_procedure root component with behavior 2 = no subcomponents; the RibbonDiff.xml
    is copied in at pack time, so there is one copy). The import REPLACES the table's RibbonDiffXml, so the dry run REFUSES (exit 2) while dev's
    stored ribbon for the table holds anything the checked-in diff does not contain, or holds a different definition of one of its ids. Scoped
    publish only: sprk_procedure, never a tenant-wide publish (scripts/lib/Publish-SolutionComponents.ps1). There is no access change: the command
    opens the page, and the page reads as the signed-in user.

    MODES
      (default)  Dry run. Reads the live EFFECTIVE ribbon (RetrieveEntityRibbon), the stored ribbon customization rows and the two web resources the
                 command names (read-only). Checks that the target group exists on the form ribbon, that apexport_ribbon.js defines openProceduresPage
                 and that the icon exists, refuses on stored drift, saves a rollback copy, packs a scratch zip, runs the import pre-flight
                 (component types, pending collateral on the entity; read-only) and prints the PublishXml ParameterXml.
      -Apply     The same checks, then pac solution import --environment <url> (no publish), then the scoped PublishXml, then the -Verify check with
                 a bounded retry of the effective ribbon only. That is not yet what the app shows; -Verify reads both.
      -Verify    Read-only. Exit 0 when the effective ribbon has the Manage in Procedures page button, its command calls openProceduresPage in apexport_ribbon.js,
                 its display rule is the checked-in one and the platform buttons the diff hides are gone,
                 and the app's own copy (scripts/Test-RibbonAppFeed.ps1) has the checked-in display rule; exit 1 otherwise. The two copies lag
                 separately, by hours. When only the app's copy is old, never import or publish again: a person runs Command checker >
                 Regenerate ribbon metadata (ribbon-edit skill). The app's copy is checked for the display rule, not for the hidden buttons.

    OPERATOR-RUN ONLY for -Apply: the release coordinator session (docs/procedures/release-coordination.md). Needs pac CLI and
    the operator's own az CLI identity. No secrets.

.EXAMPLE
    pwsh -File scripts/ebilling/Deploy-EbillingProcedureRibbon.ps1
    pwsh -File scripts/ebilling/Deploy-EbillingProcedureRibbon.ps1 -Apply
    pwsh -File scripts/ebilling/Deploy-EbillingProcedureRibbon.ps1 -Verify
    pwsh -File scripts/ebilling/Deploy-EbillingProcedureRibbon.ps1 -Table sprk_procedureversion
#>

[CmdletBinding()]
param(
    [string]$EnvironmentUrl = 'https://spaarkedev1.crm.dynamics.com',
    [ValidateSet('sprk_procedure', 'sprk_procedureversion')]
    [string]$Table = 'sprk_procedure',
    [switch]$Apply,
    [switch]$Verify
)

$ErrorActionPreference = 'Stop'
$repo = Join-Path $PSScriptRoot '..' '..'
. (Join-Path $repo 'scripts' 'lib' 'Publish-SolutionComponents.ps1')
if ($Apply -and $Verify) { throw '-Apply and -Verify are separate modes (-Apply verifies itself).' }
$BaseUrl = $EnvironmentUrl.TrimEnd('/')
# One entry per form that carries the command: its ribbon-only shell and the function its command calls.
$Targets = @{
    sprk_procedure        = @{ Solution = 'ProcedureRibbons'; Function = 'openProceduresPage' }
    sprk_procedureversion = @{ Solution = 'ProcedureVersionRibbons'; Function = 'openProceduresPageFromVersion' }
}
$SolutionName = $Targets[$Table].Solution
$FunctionShort = $Targets[$Table].Function
$ShellFolder = Join-Path $repo 'infrastructure' 'dataverse' 'ribbon' $SolutionName
$SourceDiff = Join-Path $repo 'src' 'dataverse' 'solutions' 'SpaarkeMaster' 'Entities' $Table 'RibbonDiff.xml'

$ButtonId = "sprk.$Table.Form.ManageProcedures.Button"
$CommandId = "sprk.$Table.Form.ManageProcedures.Command"
$TargetGroup = "Mscrm.Form.$Table.MainTab.Actions.Controls"
$Library = 'sprk_/scripts/apexport_ribbon.js'
$FunctionName = "Spaarke.ApExport.Ribbon.$FunctionShort"
$Icon = 'sprk_/icons/cmd/document-viewer.svg'
$Page = 'sprk_procedurespage'

$api = "$BaseUrl/api/data/v9.2"
$token = az account get-access-token --resource $BaseUrl --query accessToken -o tsv 2>$null
if (-not $token) { throw "No Dataverse token for $BaseUrl. Run 'az login' and retry." }
# Strongly consistent reads (scripts/ebilling rule, #2833): metadata is cached per server and a plain read soon after a change can be stale.
$headers = @{ Authorization = "Bearer $token"; Accept = 'application/json'; 'OData-Version' = '4.0'; Consistency = 'Strong' }

function Get-EffectiveRibbon {
    $r = Invoke-RestMethod -Headers $headers -Uri "$api/RetrieveEntityRibbon(EntityName='$Table',RibbonLocationFilter=Microsoft.Dynamics.CRM.RibbonLocationFilters'All')"
    $bytes = [Convert]::FromBase64String($r.CompressedEntityXml)
    $zip = [System.IO.Compression.ZipArchive]::new([System.IO.MemoryStream]::new($bytes))
    $reader = [System.IO.StreamReader]::new($zip.Entries[0].Open())
    try { [xml]$reader.ReadToEnd() } finally { $reader.Dispose(); $zip.Dispose() }
}

[xml]$diffXml = Get-Content -LiteralPath $SourceDiff -Raw
if (-not $diffXml.SelectSingleNode("//CustomActions/CustomAction//Button[@Id='$ButtonId']")) { throw "$SourceDiff has no button $ButtonId." }
$sourceFn = $diffXml.SelectSingleNode("//CommandDefinitions/CommandDefinition[@Id='$CommandId']/Actions/JavaScriptFunction")
if (-not $sourceFn -or $sourceFn.GetAttribute('FunctionName') -ne $FunctionName -or $sourceFn.GetAttribute('Library') -ne "`$webresource:$Library") {
    throw "$SourceDiff command $CommandId does not call $FunctionName in $Library."
}

# Canonical form: attributes sorted, whitespace-only text dropped, so formatting and attribute order never count as a difference.
function ConvertTo-Canonical([System.Xml.XmlNode]$Node) {
    if ($Node.NodeType -eq [System.Xml.XmlNodeType]::Text) { return [System.Security.SecurityElement]::Escape($Node.Value.Trim()) }
    if ($Node.NodeType -ne [System.Xml.XmlNodeType]::Element) { return '' }
    $attrs = @($Node.Attributes | Where-Object { $_.Name -notlike 'xmlns*' } | Sort-Object Name | ForEach-Object { "$($_.Name)=`"$($_.Value)`"" }) -join ' '
    $kids = @($Node.ChildNodes | ForEach-Object { ConvertTo-Canonical $_ }) -join ''
    "<$($Node.LocalName) $attrs>$kids</$($Node.LocalName)>"
}
# What the checked-in diff owns beside the button: the display rule (which form states show it) and the platform buttons it hides.
$RuleId = "sprk.$Table.FormExisting.DisplayRule"
$sourceRule = $diffXml.SelectSingleNode("//RuleDefinitions/DisplayRules/DisplayRule[@Id='$RuleId']")
if (-not $sourceRule) { throw "$SourceDiff has no display rule $RuleId." }
$HiddenIds = @($diffXml.SelectNodes('//CustomActions/HideCustomAction') | ForEach-Object { $_.GetAttribute('Location') })
# Our own earlier definitions of an id, which an import may replace. State="Existing" (first release, 2026-12-23) is false on a form the user can
# only read, so nobody saw the button on a version.
$Superseded = @{ $RuleId = @("<DisplayRule Id=`"$RuleId`"><FormStateRule State=`"Existing`"></FormStateRule></DisplayRule>") }

# The button is in the effective ribbon, its command calls the function in the library, its display rule is the checked-in one, and every platform
# button the diff hides is gone. An empty or wrong payload never passes.
function Test-Applied([xml]$Ribbon) {
    if (-not $Ribbon.SelectSingleNode("//*[@Id='$ButtonId']")) { return "button $ButtonId not in the effective ribbon" }
    $fn = $Ribbon.SelectSingleNode("//CommandDefinition[@Id='$CommandId']//JavaScriptFunction")
    if (-not $fn) { return "command $CommandId not in the effective ribbon" }
    if ($fn.GetAttribute('FunctionName') -ne $FunctionName -or $fn.GetAttribute('Library') -notlike "*$Library") { return "command $CommandId calls $($fn.GetAttribute('FunctionName')) in $($fn.GetAttribute('Library'))" }
    $rule = $Ribbon.SelectSingleNode("//RuleDefinitions/DisplayRules/DisplayRule[@Id='$RuleId']")
    if (-not $rule -or (ConvertTo-Canonical $rule) -ne (ConvertTo-Canonical $sourceRule)) { return "display rule $RuleId in the effective ribbon is not the checked-in one" }
    $shown = @($HiddenIds | Where-Object { $Ribbon.SelectSingleNode("//Button[@Id='$_']") })
    if ($shown.Count -gt 0) { return "still in the effective ribbon, though the checked-in diff hides it: $($shown -join ', ')" }
    $null
}

$mode = if ($Verify) { 'VERIFY (read-only)' } elseif ($Apply) { 'APPLY' } else { 'DRY RUN (no writes)' }
Write-Host "Deploy-EbillingProcedureRibbon  env: $BaseUrl  mode: $mode"

$ribbon = Get-EffectiveRibbon
$problem = Test-Applied $ribbon

if ($Verify) {
    if ($problem) { Write-Host "VERIFY FAIL: $problem. The effective ribbon can lag an import by hours." -ForegroundColor Red; exit 1 }
    # The app serves its own copy of the ribbon, which lags separately, so the effective ribbon alone never passes.
    $invert = $sourceRule.SelectSingleNode('FormStateRule').GetAttribute('InvertResult') -eq 'true'
    & (Join-Path $repo 'scripts' 'Test-RibbonAppFeed.ps1') -Entity $Table -Rules @{ $RuleId = $invert } -EnvironmentUrl $BaseUrl
    if ($LASTEXITCODE -ne 0) {
        Write-Host "VERIFY FAIL: the effective ribbon of $Table is right, but the app still serves an older copy. Do not import or publish again: a person runs Command checker > Regenerate ribbon metadata (ribbon-edit skill)." -ForegroundColor Red
        exit 1
    }
    Write-Host "VERIFY PASS: the Manage in Procedures page button is in the effective ribbon of $Table and calls $FunctionName, and the app serves the checked-in display rule." -ForegroundColor Green
    exit 0
}

# The web resources the command names (the library and the icon) and the page it opens must be on the environment, and the library must define the function.
function Get-WebResource([string]$Name) {
    $r = Invoke-RestMethod -Headers $headers -Uri "$api/webresourceset?`$filter=name eq '$Name'&`$select=name,content,modifiedon"
    @($r.value) | Select-Object -First 1
}
$lib = Get-WebResource $Library
$libText = if ($lib -and $lib.content) { [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($lib.content)) } else { '' }
if ($libText -notmatch "\b$FunctionShort\b") {
    Write-Host "REFUSED: the web resource $Library on $BaseUrl does not define $FunctionShort (modified $($lib.modifiedon)). Deploy it from master first (through the release coordinator: sprk_/scripts/apexport_ribbon.js, web resource id a20517ef-dd2a-4461-822b-f80c1d735e69), then run this again. Nothing was changed." -ForegroundColor Red
    exit 2
}
Write-Host "Web resource ${Library}: defines ${FunctionShort} (modified $($lib.modifiedon))."
if (-not (Get-WebResource $Icon)) {
    Write-Host "REFUSED: the icon web resource $Icon is not on $BaseUrl. Nothing was changed." -ForegroundColor Red
    exit 2
}

# The page the button opens must be on the environment, so the button never opens nothing.
if (-not (Get-WebResource $Page)) {
    Write-Host "REFUSED: the Procedures page web resource $Page is not on $BaseUrl, so the button would open nothing. Deploy the page first (through the release coordinator). Nothing was changed." -ForegroundColor Red
    exit 2
}
Write-Host "Web resource ${Page}: on the environment."

if (-not $ribbon.SelectSingleNode("//*[@Id='$TargetGroup']")) {
    Write-Host "REFUSED: the target group $TargetGroup is not in the effective ribbon of $Table, so the button would have nowhere to go. Nothing was changed." -ForegroundColor Red
    exit 2
}

# Stored definitions (diff rows, commands, rules): saved for rollback, and compared with the checked-in diff by CONTENT, so the import (which
# replaces them) loses nothing on dev (ribbon-edit skill: export first).
function Get-All([string]$Url) {
    $all = @(); $n = $Url
    while ($n) { $p = Invoke-RestMethod -Headers $headers -Uri $n; $all += $p.value; $n = $p.'@odata.nextLink' }
    $all
}
$storedDiffs = Get-All "$api/ribbondiffs?`$filter=entity eq '$Table'&`$select=diffid,difftype,rdx"
$storedCommands = Get-All "$api/ribboncommands?`$filter=entity eq '$Table'&`$select=command,commanddefinition"
$storedRules = Get-All "$api/ribbonrules?`$filter=entity eq '$Table'&`$select=ruleid,ruledefinition"
$storedIds = @($storedDiffs | ForEach-Object { "$($_.diffid)" })

$rollbackDir = Join-Path ([System.IO.Path]::GetTempPath()) ("$SolutionName-rollback-{0}" -f (Get-Date -Format 'yyyyMMddHHmmss'))
New-Item -ItemType Directory -Path $rollbackDir -Force | Out-Null
$ribbon.Save((Join-Path $rollbackDir "$Table-effective-ribbon.xml"))
[pscustomobject]@{ environment = $BaseUrl; table = $Table; savedAt = (Get-Date).ToUniversalTime().ToString('o')
    ribbondiffs = $storedDiffs; ribboncommands = $storedCommands; ribbonrules = $storedRules } |
    ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $rollbackDir "$Table-stored-ribbon.json") -Encoding utf8
Write-Host "Rollback copy of dev's ribbon for ${Table}: $rollbackDir (effective ribbon XML + stored diff, command and rule rows)."

# The DEFINITION of an id, never a reference to it (a command names its rules by Id too).
function Find-SourceNode([string]$Id, [string]$Kind) {
    switch ($Kind) {
        'command' { $diffXml.SelectSingleNode("//CommandDefinitions/CommandDefinition[@Id='$Id']") }
        'rule'    { $diffXml.SelectSingleNode("//RuleDefinitions/*/*[@Id='$Id']") }
        default   { $diffXml.SelectSingleNode("//CustomActions/*[@Id='$Id' or @HideActionId='$Id'] | //LocLabels/LocLabel[@Id='$Id']") }
    }
}
$drift = @()
foreach ($d in $storedDiffs) { $s = Find-SourceNode $d.diffid 'diff'; if ($s) { [xml]$x = $d.rdx; if ((ConvertTo-Canonical $x.DocumentElement) -ne (ConvertTo-Canonical $s)) { $drift += "ribbondiff $($d.diffid)" } } }
foreach ($c in $storedCommands) { $s = Find-SourceNode $c.command 'command'; if (-not $s) { $drift += "command $($c.command) (not in the checked-in diff)" } else { [xml]$x = $c.commanddefinition; if ((ConvertTo-Canonical $x.DocumentElement) -ne (ConvertTo-Canonical $s)) { $drift += "command $($c.command)" } } }
foreach ($r in $storedRules) { $s = Find-SourceNode $r.ruleid 'rule'; if (-not $s) { $drift += "rule $($r.ruleid) (not in the checked-in diff)" } else { [xml]$x = $r.ruledefinition; $stored = ConvertTo-Canonical $x.DocumentElement; if ($stored -ne (ConvertTo-Canonical $s) -and $Superseded[$r.ruleid] -notcontains $stored) { $drift += "rule $($r.ruleid)" } } }
Write-Host "Stored definitions compared by content: $($storedDiffs.Count) diff rows, $($storedCommands.Count) commands, $($storedRules.Count) rules; differing from the checked-in diff: $($drift.Count)"
if ($drift.Count -gt 0) {
    Write-Host "REFUSED: dev's stored ribbon for $Table differs from the checked-in diff, and the import would replace it: $($drift -join '; '). Merge dev's version into $SourceDiff first (the rollback copy has it). Nothing was changed." -ForegroundColor Red
    exit 2
}

# The ids the checked-in diff owns: custom actions, buttons, labels, commands, rules.
$owned = @($diffXml.SelectNodes('//*[@Id or @HideActionId]') | ForEach-Object { if ($_.GetAttribute('HideActionId')) { $_.GetAttribute('HideActionId') } else { $_.GetAttribute('Id') } })
$lost = @($storedIds | Where-Object { $owned -notcontains $_ })
Write-Host "Stored ribbon diff rows for ${Table}: $($storedDiffs.Count); not in the checked-in diff: $($lost.Count)"
if ($lost.Count -gt 0) {
    Write-Host "REFUSED: $Table carries stored ribbon customizations the checked-in diff does not contain, and the import would replace them: $($lost -join ', '). Merge them into $SourceDiff first. Nothing was changed." -ForegroundColor Red
    exit 2
}
$state = if ($problem) { "not applied yet ($problem)" } else { 'already applied (the import is a no-op re-apply)' }
Write-Host "Manage in Procedures page button on ${Table}: $state"

# Stage the shell with the one RibbonDiff.xml, pack it.
$stage = Join-Path ([System.IO.Path]::GetTempPath()) ("$SolutionName-{0}" -f (Get-Date -Format 'yyyyMMddHHmmss'))
Copy-Item -LiteralPath $ShellFolder -Destination $stage -Recurse
Copy-Item -LiteralPath $SourceDiff -Destination (Join-Path $stage 'Entities' $Table 'RibbonDiff.xml') -Force
$zip = "$stage.zip"
# `pac` must resolve to the Power Platform CLI executable, not a bash shim (task 154, 2026-10-08).
$pacExe = (Get-Command pac -CommandType Application -ErrorAction SilentlyContinue |
    Where-Object { $_.Extension -in '.cmd', '.exe', '.bat' } | Select-Object -First 1).Source
if (-not $pacExe) { throw 'pac CLI not found: need pac.cmd or pac.exe on PATH.' }
& $pacExe solution pack --zipfile $zip --folder $stage --packagetype Unmanaged
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $zip)) { throw "pac solution pack failed ($LASTEXITCODE)." }
Write-Host "Packed: $zip"

$context = Get-DataverseApiContext -EnvironmentUrl $BaseUrl
if (-not $Apply) {
    # Read-only: the component-type check and the pending-collateral check the import would run, and the publish it would send.
    $info = Invoke-ImportPreflight -Context $context -ZipPath $zip -SolutionUniqueName $SolutionName -RerunCommand "pwsh scripts/ebilling/Deploy-EbillingProcedureRibbon.ps1 -Table $Table -Apply"
    Write-Host "Zip: unique name $($info.UniqueName); root entities: $($info.RootEntities -join ', '); fully owned entities: $(@($info.FullEntities).Count); unknown parts: $(@($info.UnknownParts).Count)"
    Write-Host "PublishXml ParameterXml that -Apply would send (scoped to this entity, never a tenant-wide publish):"
    Write-Host (New-PublishParameterXml -Entities $info.RootEntities)
    Write-Host "DRY RUN: would import $SolutionName and add the Manage in Procedures page button. Nothing was written. Re-run with -Apply." -ForegroundColor Cyan
    exit 0
}

Invoke-ScopedSolutionImport -EnvironmentUrl $BaseUrl -ZipPath $zip -SolutionUniqueName $SolutionName -PacExe $pacExe -Context $context | Out-Null

foreach ($delay in @(0, 15, 30, 45, 60, 30)) {
    if ($delay -gt 0) { Write-Host "The effective ribbon can lag the publish; re-checking in $delay s."; Start-Sleep -Seconds $delay }
    $problem = Test-Applied (Get-EffectiveRibbon)
    if (-not $problem) { Write-Host "APPLIED: the effective ribbon of $Table has the Manage in Procedures page button and it calls $FunctionName. The app may still serve an older copy: run -Verify before calling it live." -ForegroundColor Green; exit 0 }
}
Write-Host "APPLIED, but after about 3 minutes: $problem. Run -Verify later; if it still fails, inspect the import." -ForegroundColor Red
exit 1
