#!/usr/bin/env pwsh
<#
.SYNOPSIS
    spaarke-intake-pipeline-r1 task 018 (Record Decisions dialog): adds the "Decisions" button to the sprk_servicerequest
    form command bar. DRY RUN by default; -Apply imports; -Verify checks.

.DESCRIPTION
    WHY. Task 018 builds the Record Decisions dialog (the sprk_recorddecisions code page). The form needs one button that
    opens it. The button only INVOKES the launcher web resource (sprk_recorddecisions_launcher.js,
    Spaarke.RecordDecisions.open, which calls navigateTo on the code page and refreshes the form when it closes). It holds no
    decision logic and writes nothing itself (ADR-006: UI invokes, the BFF decides).

    HOW. The button lives in a dedicated ribbon-only solution checked in UNPACKED at
    infrastructure/dataverse/ribbon/ServiceRequestRibbons, the same shape as NoAccessEntryRibbons (the table is a shell root
    component, behavior 2, so the import touches nothing but this table's ribbon; .claude/skills/ribbon-edit). Its
    RibbonDiff.xml is the table's checked-in SpaarkeMaster diff (the three Assign hides plus the Decisions button). The
    import REPLACES the table's whole unmanaged RibbonDiffXml, which is why the dry run refuses on anything it would lose.

    MODES
      (default)  Dry run, zero writes. In order:
                   (a) the web resources sprk_recorddecisions_launcher.js and sprk_recorddecisions exist on the environment
                       (read webresourceset by name). Either missing -> REFUSE: the button would call a missing library.
                   (b) the stored ribbon customizations of sprk_servicerequest are read (ribboncommands, ribbonrules,
                       ribbondiffs, unmanaged: infrastructure/dataverse/ribbon/Test-RibbonExportCurrent.ps1). REFUSE when
                       the table carries any customization that is not in the checked-in diff with the same content (ids
                       and kinds only are printed). Merge it into the checked-in RibbonDiff.xml first. Exception: an id
                       named in -AllowReplace (only sprk.RecordDecisions.Form.*: this script's own earlier version) is
                       reported and allowed.
                   (c) reports whether the EFFECTIVE form ribbon (RetrieveEntityRibbon, read-only) holds the button, its
                       command AND its enable rule on every one of several calls. Servers can disagree after an import, and a
                       button without its command does not render.
                   (d) packs the solution into a temp file to prove it packs, then deletes it.
      -Apply     The same checks, then pac solution pack + pac solution import --environment <url> (not published
                 tenant-wide), then a scoped PublishXml of exactly this solution's components
                 (scripts/lib/Publish-SolutionComponents.ps1), then the -Verify check with a bounded retry (the effective
                 ribbon lags the publish; Set-AccessRibbon.ps1 measured up to about 75 s on spaarkedev1).
      -Verify    Read-only. Exit 0 when the button, its command and its enable rule are in the effective form ribbon of
                 sprk_servicerequest on every sampled call, exit 1 otherwise.
    Exit codes: 0 ok / nothing to do, 1 verify failed, 2 refused (checks (a) or (b)).

    ORDER. OPERATOR-RUN ONLY (the main session). Run it AFTER the sprk_recorddecisions page and the
    sprk_recorddecisions_launcher.js web resource are deployed to the environment (task 029 step 6): a button that points at a
    missing web resource does nothing when clicked. Needs pac CLI and the operator's own az CLI identity. No secrets.

.EXAMPLE
    pwsh -File scripts/Deploy-RecordDecisionsRibbon.ps1
    pwsh -File scripts/Deploy-RecordDecisionsRibbon.ps1 -Apply
    pwsh -File scripts/Deploy-RecordDecisionsRibbon.ps1 -Verify
    pwsh -File scripts/Deploy-RecordDecisionsRibbon.ps1 -Apply -AllowReplace "sprk.RecordDecisions.Form.Command,sprk.RecordDecisions.Form.Saved.EnableRule,sprk.RecordDecisions.Form.CustomAction"
        (2026-11-30 on spaarkedev1: replaces the first version's command and rule ids and re-sequences the button)
#>

# No positional binding: under `pwsh -File` a comma list is not an array, and a stray value would silently become -EnvironmentUrl.
[CmdletBinding(PositionalBinding = $false)]
param(
    [string]$EnvironmentUrl = 'https://spaarkedev1.crm.dynamics.com',
    [switch]$Apply,
    [switch]$Verify,
    # Ids of THIS script's own earlier customizations that check (b) may let the import replace or remove (an earlier version of
    # the Decisions button, its command or its rule). Only ids under sprk.RecordDecisions.Form. are accepted: anything else on the
    # table still refuses.
    [string[]]$AllowReplace = @(),
    [string]$SolutionFolder = (Join-Path $PSScriptRoot '..' 'infrastructure' 'dataverse' 'ribbon' 'ServiceRequestRibbons')
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib' 'Publish-SolutionComponents.ps1')
if ($Apply -and $Verify) { throw '-Apply and -Verify are separate modes (-Apply verifies itself).' }
# Accept "a,b,c" as one argument too (the form that survives `pwsh -File`).
$AllowReplace = @($AllowReplace | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
foreach ($id in $AllowReplace) {
    if ($id -notlike 'sprk.RecordDecisions.Form.*') { throw "-AllowReplace takes only this script's own ids (sprk.RecordDecisions.Form.*), not '$id'." }
}
$BaseUrl = $EnvironmentUrl.TrimEnd('/')
$Table = 'sprk_servicerequest'
$ButtonId = 'sprk.RecordDecisions.Form.Button'
$RequiredWebResources = @('sprk_recorddecisions_launcher.js', 'sprk_recorddecisions')

$token = az account get-access-token --resource $BaseUrl --query accessToken -o tsv 2>$null
if (-not $token) { throw "No Dataverse token for $BaseUrl. Run 'az login' and retry." }
$headers = @{ Authorization = "Bearer $token"; Accept = 'application/json'; 'OData-Version' = '4.0' }
$api = "$BaseUrl/api/data/v9.2"

function Get-EffectiveRibbon {
    $uri = "$api/RetrieveEntityRibbon(EntityName='$Table',RibbonLocationFilter=Microsoft.Dynamics.CRM.RibbonLocationFilters'All')"
    $r = Invoke-RestMethod -Headers $headers -Uri $uri
    $bytes = [Convert]::FromBase64String($r.CompressedEntityXml)
    $zip = [System.IO.Compression.ZipArchive]::new([System.IO.MemoryStream]::new($bytes))
    $reader = [System.IO.StreamReader]::new($zip.Entries[0].Open())
    try { [xml]$reader.ReadToEnd() } finally { $reader.Dispose(); $zip.Dispose() }
}

# The button renders only with its command (a button whose command is not defined is dropped, not even listed as hidden in the
# Command Checker) and the command's enable rule. So "present" means all three ids.
$CommandId = 'sprk.RecordDecisions.Form.Open.Command'
$EnableRuleId = 'sprk.RecordDecisions.Form.NotCreate.EnableRule'
function Test-RibbonComplete([xml]$Ribbon) {
    [bool]$Ribbon.SelectSingleNode("//Button[@Id='$ButtonId']") -and
    [bool]$Ribbon.SelectSingleNode("//CommandDefinition[@Id='$CommandId']") -and
    [bool]$Ribbon.SelectSingleNode("//EnableRule[@Id='$EnableRuleId']")
}

# Dataverse answers from several servers, and after an import their ribbon caches can disagree: on spaarkedev1 (2026-11-30) four
# calls in six returned the button WITHOUT its command and rule, the app's form showed no button, and a single-call check passed.
# So one call proves nothing: the ribbon counts as complete only when every one of $Samples calls is complete.
$Samples = 8
function Test-RibbonCompleteEverywhere {
    $complete = 0
    for ($i = 0; $i -lt $Samples; $i++) { if (Test-RibbonComplete (Get-EffectiveRibbon)) { $complete++ } }
    Write-Host "    effective ribbon complete (button + command + enable rule) on $complete of $Samples calls"
    $complete -eq $Samples
}

$mode = if ($Verify) { 'VERIFY (read-only)' } elseif ($Apply) { 'APPLY' } else { 'DRY RUN (no writes)' }
Write-Host "Deploy-RecordDecisionsRibbon (task 018)  env: $BaseUrl  mode: $mode"

if ($Verify) {
    if (Test-RibbonCompleteEverywhere) { Write-Host 'VERIFY PASS: the Decisions button, its command and its enable rule are in the effective form ribbon of sprk_servicerequest on every call.' -ForegroundColor Green; exit 0 }
    Write-Host 'VERIFY FAIL: the effective ribbon is missing the button, its command or its rule on at least one call. Run again in a few minutes if an import just ran; if it persists, re-run -Apply.' -ForegroundColor Red
    exit 1
}

# (a) The button calls sprk_recorddecisions_launcher.js, which opens the sprk_recorddecisions page: both must be on the environment.
$missing = @(foreach ($name in $RequiredWebResources) {
        $found = @((Invoke-RestMethod -Headers $headers -Uri "$api/webresourceset?`$select=name&`$filter=name eq '$name'").value)
        if ($found.Count -eq 0) { $name }
    })
if ($missing.Count -gt 0) {
    Write-Host "REFUSED (a): web resource(s) missing on ${BaseUrl}: $($missing -join ', '). Deploy the page and launcher first (task 029 step 6), then re-run. Nothing was changed." -ForegroundColor Red
    exit 2
}
Write-Host "(a) web resources present: $($RequiredWebResources -join ', ')" -ForegroundColor Green

# (b) The import REPLACES the table's RibbonDiffXml, so any customization already on the table would be lost unless it is in the
# checked-in diff. Test-RibbonExportCurrent reads the stored unmanaged rows (ribboncommands, ribbonrules, ribbondiffs: also
# hide-only diffs and other prefixes, which leave no trace in the effective ribbon) and prints one line per id the diff lacks or
# holds with different content.
$diff = Join-Path $SolutionFolder 'Entities' 'sprk_ServiceRequest' 'RibbonDiff.xml'
if (-not (Test-Path -LiteralPath $diff)) { throw "Checked-in diff not found: $diff" }
$customizations = @((Invoke-RestMethod -Headers $headers -Uri "$api/ribboncustomizations?`$filter=entity eq '$Table'&`$select=ribboncustomizationid").value)
$stale = @(& (Join-Path $PSScriptRoot '..' 'infrastructure' 'dataverse' 'ribbon' 'Test-RibbonExportCurrent.ps1') -EnvironmentUrl $BaseUrl -Token $token -UnpackedDir $SolutionFolder)
Write-Host "(b) stored ribbon customization rows for ${Table}: $($customizations.Count)"
# Lines read "<table>: <kind> <id> missing|changed ...": an -AllowReplace id must match the id token exactly.
$stale = @(foreach ($line in $stale) {
        $allowed = @($AllowReplace | Where-Object { $line -match ('\s' + [regex]::Escape($_) + '(\s|$)') })
        if ($allowed.Count -gt 0) { Write-Host "(b) allowed to replace (-AllowReplace): $line" -ForegroundColor Yellow } else { $line }
    })
if ($stale.Count -gt 0) {
    Write-Host "REFUSED (b): $Table already carries ribbon customizations that are not exactly the checked-in diff, and this import would replace them:" -ForegroundColor Red
    foreach ($line in $stale) { Write-Host "  - $line" -ForegroundColor Red }
    Write-Host "Merge them into $diff first. Nothing was changed." -ForegroundColor Red
    exit 2
}
Write-Host '(b) every stored unmanaged customization is in the checked-in diff with the same content.' -ForegroundColor Green

# (c) Effective ribbon now (read-only).
$present = Test-RibbonCompleteEverywhere
if ($present) { Write-Host '(c) the Decisions button, its command and its rule are already in the effective form ribbon on every call.' -ForegroundColor Green }
else { Write-Host '(c) the effective form ribbon is NOT complete on every call (button, command or rule missing); -Apply imports again.' -ForegroundColor Yellow }

# Information only (read-only): an entity publish also publishes pending views, forms and charts of the table. Invoke-ScopedSolutionImport
# stops on them under -Apply (D-103); naming them here lets the operator clear them first.
try {
    $ctx = @{ Api = $api; Headers = ($headers + @{ 'Content-Type' = 'application/json' }) }
    $pending = @(Get-EntityPublishCollateral -Context $ctx -Entity $Table)
    if ($pending.Count -gt 0) { Write-Host "NOTE: -Apply would stop on pending (unpublished) changes of $Table that the scoped publish would also publish: $($pending -join '; ')" -ForegroundColor Yellow }
}
catch { Write-Host "NOTE: pending-collateral check could not run ($($_.Exception.Message)); -Apply repeats it before any import." -ForegroundColor Yellow }

if ($Apply -and $present) { Write-Host 'The Decisions button is already present; nothing to import.' -ForegroundColor Green; exit 0 }

# (d) Pack. `pac` must resolve to the Power Platform CLI executable. Under Git Bash the PATH can put a bash shim named `pac`
# first; PowerShell cannot run it and leaves $LASTEXITCODE untouched, so a pack/import that never ran looked successful
# (task 154 dev apply, 2026-10-08).
$zip = Join-Path ([System.IO.Path]::GetTempPath()) ("ServiceRequestRibbons-{0}.zip" -f (Get-Date -Format 'yyyyMMddHHmmss'))
$pacExe = (Get-Command pac -CommandType Application -ErrorAction SilentlyContinue |
    Where-Object { $_.Extension -in '.cmd', '.exe', '.bat' } | Select-Object -First 1).Source
if (-not $pacExe) { throw 'pac CLI not found: need pac.cmd or pac.exe on PATH.' }
& $pacExe solution pack --zipfile $zip --folder $SolutionFolder --packagetype Unmanaged
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $zip)) { throw "pac solution pack failed ($LASTEXITCODE)." }
Write-Host "(d) packs: $zip"

if (-not $Apply) {
    Remove-Item -LiteralPath $zip -Force
    Write-Host 'DRY RUN: would import ServiceRequestRibbons (adds the Decisions button to the sprk_servicerequest form). Re-run with -Apply.' -ForegroundColor Cyan
    exit 0
}

try {
    $publishContext = @{ Api = $api; Headers = ($headers + @{ 'Content-Type' = 'application/json' }) }
    Invoke-ScopedSolutionImport -EnvironmentUrl $BaseUrl -ZipPath $zip -SolutionUniqueName 'ServiceRequestRibbons' -PacExe $pacExe -Context $publishContext | Out-Null
}
finally { Remove-Item -LiteralPath $zip -Force -ErrorAction SilentlyContinue }

foreach ($delay in @(0, 15, 30, 45, 60, 30)) {
    if ($delay -gt 0) { Write-Host "The effective ribbon can lag the publish; re-checking in $delay s."; Start-Sleep -Seconds $delay }
    if (Test-RibbonCompleteEverywhere) { Write-Host 'APPLIED and VERIFIED: the Decisions button, its command and its rule are in the effective form ribbon on every call. Add the live-gate check (open a service request, click Decisions).' -ForegroundColor Green; exit 0 }
}
Write-Host 'APPLIED, but the effective ribbon is still incomplete on at least one call after about 3 minutes. Run -Verify later; if it still fails, inspect the import.' -ForegroundColor Red
exit 1
