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
                       and kinds only are printed). Merge it into the checked-in RibbonDiff.xml first.
                   (c) reports whether the Decisions button is in the EFFECTIVE form ribbon now (RetrieveEntityRibbon,
                       read-only).
                   (d) packs the solution into a temp file to prove it packs, then deletes it.
      -Apply     The same checks, then pac solution pack + pac solution import --environment <url> (not published
                 tenant-wide), then a scoped PublishXml of exactly this solution's components
                 (scripts/lib/Publish-SolutionComponents.ps1), then the -Verify check with a bounded retry (the effective
                 ribbon lags the publish; Set-AccessRibbon.ps1 measured up to about 75 s on spaarkedev1).
      -Verify    Read-only. Exit 0 when the Decisions button IS in the effective form ribbon of sprk_servicerequest, exit 1
                 otherwise.
    Exit codes: 0 ok / nothing to do, 1 verify failed, 2 refused (checks (a) or (b)).

    ORDER. OPERATOR-RUN ONLY (the main session). Run it AFTER the sprk_recorddecisions page and the
    sprk_recorddecisions_launcher.js web resource are deployed to the environment (task 029 step 6): a button that points at a
    missing web resource does nothing when clicked. Needs pac CLI and the operator's own az CLI identity. No secrets.

.EXAMPLE
    pwsh -File scripts/Deploy-RecordDecisionsRibbon.ps1
    pwsh -File scripts/Deploy-RecordDecisionsRibbon.ps1 -Apply
    pwsh -File scripts/Deploy-RecordDecisionsRibbon.ps1 -Verify
#>

[CmdletBinding()]
param(
    [string]$EnvironmentUrl = 'https://spaarkedev1.crm.dynamics.com',
    [switch]$Apply,
    [switch]$Verify,
    [string]$SolutionFolder = (Join-Path $PSScriptRoot '..' 'infrastructure' 'dataverse' 'ribbon' 'ServiceRequestRibbons')
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib' 'Publish-SolutionComponents.ps1')
if ($Apply -and $Verify) { throw '-Apply and -Verify are separate modes (-Apply verifies itself).' }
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

function Test-ButtonPresent([xml]$Ribbon) { [bool]$Ribbon.SelectSingleNode("//Button[@Id='$ButtonId']") }

$mode = if ($Verify) { 'VERIFY (read-only)' } elseif ($Apply) { 'APPLY' } else { 'DRY RUN (no writes)' }
Write-Host "Deploy-RecordDecisionsRibbon (task 018)  env: $BaseUrl  mode: $mode"

if ($Verify) {
    if (Test-ButtonPresent (Get-EffectiveRibbon)) { Write-Host 'VERIFY PASS: the Decisions button is in the effective form ribbon of sprk_servicerequest.' -ForegroundColor Green; exit 0 }
    Write-Host 'VERIFY FAIL: the Decisions button is not in the effective ribbon. Run again in a few minutes if an import just ran.' -ForegroundColor Red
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
if ($stale.Count -gt 0) {
    Write-Host "REFUSED (b): $Table already carries ribbon customizations that are not exactly the checked-in diff, and this import would replace them:" -ForegroundColor Red
    foreach ($line in $stale) { Write-Host "  - $line" -ForegroundColor Red }
    Write-Host "Merge them into $diff first. Nothing was changed." -ForegroundColor Red
    exit 2
}
Write-Host '(b) every stored unmanaged customization is in the checked-in diff with the same content.' -ForegroundColor Green

# (c) Effective ribbon now (read-only).
$present = Test-ButtonPresent (Get-EffectiveRibbon)
if ($present) { Write-Host '(c) the Decisions button is already in the effective form ribbon.' -ForegroundColor Green }
else { Write-Host '(c) the Decisions button is NOT in the effective form ribbon yet.' -ForegroundColor Yellow }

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
    if (Test-ButtonPresent (Get-EffectiveRibbon)) { Write-Host 'APPLIED and VERIFIED: the Decisions button is in the effective form ribbon. Add the live-gate check (open a service request, click Decisions).' -ForegroundColor Green; exit 0 }
}
Write-Host 'APPLIED, but the Decisions button is still not in the effective ribbon after about 3 minutes. Run -Verify later; if it still fails, inspect the import.' -ForegroundColor Red
exit 1
