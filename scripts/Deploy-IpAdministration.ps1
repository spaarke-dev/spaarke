<#
.SYNOPSIS
    Puts the IP Administration code page into the Spaarke Administration app in DEV (spaarke-ip-module-r1 task 044, FR-27): the web
    resource sprk_ipadministration (the built page) and one site map area, "IP Administration", that opens it. DRY RUN by default;
    -Apply writes; -Verify checks (read-only, exit 0 / 1).

.DESCRIPTION
    What it writes (each item is compared with the live copy and written only when it differs):
      1. Web resource  sprk_ipadministration (HTML) from src/solutions/IpAdministration/dist/sprk_ipadministration.html
         (run `npm run build` in src/solutions/IpAdministration first), added to SpaarkeMaster.
      2. Site map of sprk_SpaarkeAdministration: one Area (area_ip_administration) with one sub area that opens the web resource,
         added after the last existing area. Existing areas are not touched (proved by comparing their XML before and after).
         The sub area carries no privilege check: the page's own gate (the BFF's 403 for a non-administrator) decides, and the page
         then shows only a refusal.
      3. PublishXml scoped to exactly the web resource, the site map and the app module. Never a tenant-wide publish (D-83).

    What it never does: write an IP record, import a solution ZIP, touch another environment, delete a component, or change a table.
    The source sync of the site map and web resource into the unpacked SpaarkeMaster solution is task 046 (ADR-027); this script is the
    dev-side authoring step, and its live run needs the owner's OK in chat (project rule).

    Rollback: remove the area by id (area_ip_administration) from the site map, restore the saved copy the script wrote to -BackupPath,
    and delete the web resource by name.

.PARAMETER EnvironmentUrl
    Must be the DEV environment (spaarkedev1). Any other host is refused: another environment needs the owner's OK.

.PARAMETER SolutionUniqueName
    Unmanaged solution the web resource is added to. Default SpaarkeMaster.

.PARAMETER Apply
    Write what differs, publish the scoped plan, then run the checks.

.PARAMETER Verify
    Read-only: the web resource, the site map area and the published state.

.PARAMETER BackupPath
    Folder for the saved copy of the site map taken before the first write (default: a temp folder, printed).

.EXAMPLE
    pwsh scripts/Deploy-IpAdministration.ps1            # dry run
    pwsh scripts/Deploy-IpAdministration.ps1 -Apply     # only with the owner's OK
    pwsh scripts/Deploy-IpAdministration.ps1 -Verify

.NOTES
    OPERATOR-RUN. Auth: the operator's own `az login`. No secrets. Exit codes: 0 = done / dry run / VERIFY PASS; 1 = VERIFY FAIL
    or an error.
#>

[CmdletBinding()]
param(
    [string]$EnvironmentUrl = 'https://spaarkedev1.crm.dynamics.com',
    [ValidatePattern('^[A-Za-z0-9_]+$')][string]$SolutionUniqueName = 'SpaarkeMaster',
    [switch]$Apply,
    [switch]$Verify,
    [string]$BackupPath = (Join-Path ([IO.Path]::GetTempPath()) 'ip-administration-sitemap-backup')
)

$ErrorActionPreference = 'Stop'
if ($Apply -and $Verify) { throw '-Apply and -Verify are separate modes; pass at most one.' }
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
if (([uri]$EnvironmentUrl).Host -ne 'spaarkedev1.crm.dynamics.com') {
    throw "Refusing $EnvironmentUrl : task 044 is authorised for DEV (spaarkedev1) only. Another environment needs the owner's OK."
}
. (Join-Path $PSScriptRoot 'lib/Publish-SolutionComponents.ps1')
. (Join-Path $PSScriptRoot 'common/DataverseSolutionMembership.ps1')
$RepoRoot = Split-Path $PSScriptRoot -Parent
$PageFile = Join-Path $RepoRoot 'src/solutions/IpAdministration/dist/sprk_ipadministration.html'

$AppUniqueName = 'sprk_SpaarkeAdministration'
$WebResourceName = 'sprk_ipadministration'
$AreaId = 'area_ip_administration'
$script:Problems = New-Object System.Collections.Generic.List[string]
$script:Changed = New-Object System.Collections.Generic.List[string]

function Write-Step([string]$Text) { Write-Host "`n== $Text" -ForegroundColor Cyan }
function Write-Ok([string]$Text) { Write-Host "  OK       $Text" -ForegroundColor Green }
function Write-Would([string]$Text) { Write-Host "  WOULD    $Text" -ForegroundColor Yellow }
function Write-Did([string]$Text) { Write-Host "  CHANGED  $Text" -ForegroundColor Magenta; $script:Changed.Add($Text) }
function Add-Problem([string]$Text) { Write-Host "  FAIL     $Text" -ForegroundColor Red; $script:Problems.Add($Text) }

$ctx = Get-DataverseApiContext -EnvironmentUrl $EnvironmentUrl
$Api = $ctx.Api

function Invoke-Dv {
    param([string]$Method = 'GET', [string]$Path, $Body = $null, [hashtable]$Extra = @{})
    $h = @{} + $ctx.Headers
    foreach ($k in $Extra.Keys) { $h[$k] = $Extra[$k] }
    $p = @{ Method = $Method; Headers = $h; Uri = "$Api/$Path" }
    if ($null -ne $Body) { $p.Body = ($Body | ConvertTo-Json -Depth 20 -Compress); $p.ContentType = 'application/json; charset=utf-8' }
    try { return Invoke-RestMethod @p }
    catch {
        $msg = $_.Exception.Message
        if ($_.ErrorDetails.Message) { $msg = "$msg :: $($_.ErrorDetails.Message)" }
        throw "Dataverse $Method $Path failed: $msg"
    }
}

function Esc([string]$s) { return [System.Security.SecurityElement]::Escape($s) }

function New-AreaXml {
    $client = 'Client="All,Outlook,OutlookLaptopClient,OutlookWorkstationClient,Web" AvailableOffline="false" PassParams="false" Sku="All,OnPremise,Live,SPLA"'
    $sub = "<SubArea Id=`"subarea_ip_administration`" Icon=`"/_imgs/imagestrips/transparent_spacer.gif`" Url=`"`$webresource:$WebResourceName`" $client><Titles><Title LCID=`"1033`" Title=`"$(Esc 'IP Administration')`" /></Titles></SubArea>"
    return "<Area Id=`"$AreaId`" ResourceId=`"SitemapDesigner.NewArea`" ShowGroups=`"true`" IntroducedVersion=`"7.0.0.0`"><Titles><Title LCID=`"1033`" Title=`"$(Esc 'IP')`" /></Titles>" +
    "<Group Id=`"group_$AreaId`" ResourceId=`"SitemapDesigner.NewGroup`" DescriptionResourceId=`"SitemapDesigner.NewGroup`" IntroducedVersion=`"7.0.0.0`" IsProfile=`"false`" ToolTipResourseId=`"SitemapDesigner.Unknown`"><Titles><Title LCID=`"1033`" Title=`"$(Esc 'Administration')`" /></Titles>$sub</Group></Area>"
}

function Get-MergedSiteMap([string]$CurrentXml) {
    $doc = New-Object System.Xml.XmlDocument
    $doc.PreserveWhitespace = $true
    $doc.LoadXml($CurrentXml)
    $root = $doc.DocumentElement
    foreach ($old in @($root.SelectNodes('Area') | Where-Object { $_.GetAttribute('Id') -eq $AreaId })) { [void]$root.RemoveChild($old) }
    $frag = $doc.CreateDocumentFragment()
    $frag.InnerXml = New-AreaXml
    [void]$root.AppendChild($frag.FirstChild)
    return $doc.OuterXml
}

Write-Host "Task 044 IP Administration  |  environment $EnvironmentUrl  |  mode: $(if ($Apply) { 'APPLY' } elseif ($Verify) { 'VERIFY' } else { 'DRY RUN' })" -ForegroundColor White

Write-Step 'Preconditions'
if (-not (Test-Path $PageFile)) { throw "The built page is missing: $PageFile. Run 'npm run build' in src/solutions/IpAdministration." }
Write-Ok "built page $([math]::Round((Get-Item $PageFile).Length / 1MB, 2)) MB"
$solution = (Invoke-Dv -Path "solutions?`$select=solutionid,uniquename&`$filter=uniquename eq '$SolutionUniqueName'").value | Select-Object -First 1
if (-not $solution) { throw "Solution $SolutionUniqueName not found." }
$membership = Get-DvSolutionMembership -Api $Api -Headers $ctx.Headers -SolutionId ([guid]$solution.solutionid)
$app = (Invoke-Dv -Path "appmodules?`$select=appmoduleid,name&`$filter=uniquename eq '$AppUniqueName'").value | Select-Object -First 1
if (-not $app) { throw "App $AppUniqueName not found." }
$siteMap = (Invoke-Dv -Path "sitemaps?`$select=sitemapid,sitemapxml&`$filter=sitemapnameunique eq '$AppUniqueName'").value | Select-Object -First 1
if (-not $siteMap) { throw "Site map $AppUniqueName not found." }

# ---- 1. web resource -------------------------------------------------------------------------------------------
Write-Step "1. Web resource $WebResourceName"
$wantContent = [Convert]::ToBase64String([IO.File]::ReadAllBytes($PageFile))
$wr = (Invoke-Dv -Path "webresourceset?`$select=webresourceid,content&`$filter=name eq '$WebResourceName'").value | Select-Object -First 1
$wrId = $null
if ($wr) { $wrId = $wr.webresourceid }
if ($wr -and $wr.content -eq $wantContent) { Write-Ok "web resource up to date ($wrId)" }
elseif ($Apply) {
    if ($wr) { Invoke-Dv -Method PATCH -Path "webresourceset($wrId)" -Body @{ content = $wantContent } | Out-Null; Write-Did "web resource $WebResourceName updated ($wrId)" }
    else {
        $created = Invoke-Dv -Method POST -Path 'webresourceset' -Body @{ name = $WebResourceName; displayname = 'IP Administration'; webresourcetype = 1; content = $wantContent; description = 'IP administration code page (spaarke-ip-module-r1 task 044)' } `
            -Extra @{ 'MSCRM.SolutionUniqueName' = $SolutionUniqueName; Prefer = 'return=representation' }
        $wrId = $created.webresourceid
        Write-Did "web resource $WebResourceName created ($wrId)"
    }
}
elseif ($Verify) { Add-Problem "web resource $WebResourceName $(if ($wr) { 'differs from the built page' } else { 'is missing' })" }
else { Write-Would "web resource $WebResourceName $(if ($wr) { 'update' } else { 'create' })" }
if ($wrId -and -not $Verify) {
    $inSol = Test-DvInSolution -Membership $membership -ComponentId $wrId
    if (-not $inSol -and $Apply) { Invoke-Dv -Method POST -Path 'AddSolutionComponent' -Body @{ ComponentId = $wrId; ComponentType = 61; SolutionUniqueName = $SolutionUniqueName; AddRequiredComponents = $false } | Out-Null; Write-Did "web resource added to $SolutionUniqueName" }
}

# ---- 2. site map -----------------------------------------------------------------------------------------------
Write-Step '2. Site map (area)'
$currentXml = $siteMap.sitemapxml
$merged = Get-MergedSiteMap -CurrentXml $currentXml
$beforeDoc = New-Object System.Xml.XmlDocument; $beforeDoc.PreserveWhitespace = $true; $beforeDoc.LoadXml($currentXml)
$afterDoc = New-Object System.Xml.XmlDocument; $afterDoc.PreserveWhitespace = $true; $afterDoc.LoadXml($merged)
$beforeOthers = @($beforeDoc.DocumentElement.SelectNodes('Area') | Where-Object { $_.GetAttribute('Id') -ne $AreaId } | ForEach-Object { $_.OuterXml })
$afterOthers = @($afterDoc.DocumentElement.SelectNodes('Area') | Where-Object { $_.GetAttribute('Id') -ne $AreaId } | ForEach-Object { $_.OuterXml })
if (($beforeOthers -join "`n") -ne ($afterOthers -join "`n")) { throw 'Internal check failed: the merge would change an existing area. Nothing written.' }
Write-Ok "existing areas untouched ($($beforeOthers.Count) areas compared)"
if ($merged -eq $currentXml) { Write-Ok "area $AreaId already in the site map" }
elseif ($Verify) { Add-Problem "the site map does not carry area $AreaId as specified" }
elseif (-not $Apply) { Write-Would "site map: add or replace area $AreaId" }
else {
    New-Item -ItemType Directory -Force -Path $BackupPath | Out-Null
    $sb = Join-Path $BackupPath "sitemap-$($siteMap.sitemapid).xml"
    if (-not (Test-Path $sb)) { [IO.File]::WriteAllText($sb, $currentXml); Write-Host "  saved the previous site map to $sb" }
    # Re-read right before the write so a concurrent edit by someone else is merged, not overwritten.
    $fresh = (Invoke-Dv -Path "sitemaps($($siteMap.sitemapid))?`$select=sitemapxml").sitemapxml
    if ($fresh -ne $currentXml) { $merged = Get-MergedSiteMap -CurrentXml $fresh; Write-Host '  the site map changed since the first read; merged into the fresh copy' }
    Invoke-Dv -Method PATCH -Path "sitemaps($($siteMap.sitemapid))" -Body @{ sitemapxml = $merged } | Out-Null
    Write-Did "site map: area $AreaId written ($($siteMap.sitemapid))"
}

# ---- 3. publish ------------------------------------------------------------------------------------------------
Write-Step '3. Scoped publish'
if ($Apply -and $script:Changed.Count -gt 0) {
    if (-not $wrId) { $wrId = (Invoke-Dv -Path "webresourceset?`$select=webresourceid&`$filter=name eq '$WebResourceName'").value[0].webresourceid }
    $xml = New-PublishParameterXml -WebResources @($wrId) -SiteMaps @($siteMap.sitemapid) -AppModules @($app.appmoduleid)
    Write-Host "  $xml"
    Invoke-PublishXml -Context $ctx -ParameterXml $xml
    Write-Did 'published (web resource, site map, app module)'
}
elseif ($Apply) { Write-Ok 'nothing changed, nothing to publish' }
else { Write-Host '  (not in this mode)' }

# ---- 4. checks -------------------------------------------------------------------------------------------------
if ($Apply -or $Verify) {
    Write-Step '4. Read-back'
    $smNow = (Invoke-Dv -Path "sitemaps($($siteMap.sitemapid))?`$select=sitemapxml").sitemapxml
    if ($smNow -match "<Area Id=`"$AreaId`"" -and $smNow -match [regex]::Escape("`$webresource:$WebResourceName")) { Write-Ok "site map has $AreaId opening $WebResourceName" } else { Add-Problem "site map lacks $AreaId" }
    $webResourceIds = @((Invoke-Dv -Path "webresourceset?`$select=webresourceid&`$filter=name eq '$WebResourceName'").value | ForEach-Object { $_.webresourceid })
    $planNow = [pscustomobject]@{ WebResources = $webResourceIds; AppModules = @($app.appmoduleid); SiteMaps = @($siteMap.sitemapid); Entities = @(); AppSettings = @(); Dashboards = @() }
    $pending = @(Test-PublishedReadBack -Context $ctx -Plan $planNow)
    if ($pending.Count -gt 0) { Add-Problem "still unpublished: $($pending -join '; ')" } else { Write-Ok 'published copies equal the saved copies (web resource, site map, app module)' }
}

Write-Host ''
if ($script:Problems.Count -gt 0) {
    Write-Host "RESULT: FAIL ($($script:Problems.Count) problem(s))" -ForegroundColor Red
    exit 1
}
if ($Apply) { Write-Host "RESULT: APPLIED ($($script:Changed.Count) change(s)); read-back clean." -ForegroundColor Green }
elseif ($Verify) { Write-Host 'RESULT: VERIFY PASS' -ForegroundColor Green }
else { Write-Host 'RESULT: DRY RUN (nothing written). Re-run with -Apply, with the owner OK.' -ForegroundColor Green }
exit 0
