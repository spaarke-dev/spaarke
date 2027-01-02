<#
.SYNOPSIS
    Seeds the ONE active Firm-layer agent profile on DEV (specialist-legal-agents-contracts-r2 task 042).

.DESCRIPTION
    The BFF profile writer never creates or activates a Firm row (AgentProfileWriter, task 030), so the firm layer is seeded out of band,
    once, by this script. Plan by default (read-only); -Apply writes after the owner's go. -NewVersion adds the next version to the one
    active Firm row instead (after a change to the baselines or the builder) and makes it active; the versions before it stay as they are.

    What it writes (docs/data-model/sprk_agentprofile.md):
      1. sprk_agentprofile: sprk_name, sprk_layer = Firm (100000000); sprk_practicekey left empty (one firm row for every practice, owner
         decision 2026-12-07).
      2. sprk_agentprofileversion v1: sprk_layerjson = the layer body from build_firm_layer.py (the accelerator baselines of the five
         contract practices plus the four authority members), sprk_modeltier = the default model tier.
      3. sprk_activeversion on the row -> that version.
      4. ownerid of both rows -> the BFF application user ("Firm, Role and Matter rows stay owned by the BFF", data model doc), so no user
         can read them directly at Basic depth.
    sprk_compiledjson and sprk_ratchetresult are left empty: the store compiles from sprk_layerjson (AgentProfileStore); the writer fills
    those two only on the versions it writes.

    Safety: refuses any environment but spaarkedev1; refuses when ANY active Firm row exists (a second one would refuse every profile,
    PROFILE_INVALID); refuses when the BFF application user is not found. With -NewVersion: refuses unless exactly ONE active Firm row with
    an active version exists, when an authority member (gate floor, tools, model tiers, default tier) would change (the default tier may change
    when -DefaultModelTier is passed explicitly, a firm decision), when a position is locked
    (the builder writes no locks, so the new version would drop it), and when the new body equals the active one. The stored version is
    checked before it is made active. Roll back by pointing sprk_activeversion at the version before; the script prints its id.

.EXAMPLE
    pwsh scripts/specialist-legal-agents/Seed-FirmProfile.ps1            # plan
    pwsh scripts/specialist-legal-agents/Seed-FirmProfile.ps1 -Apply     # write, after the owner's go
    pwsh scripts/specialist-legal-agents/Seed-FirmProfile.ps1 -NewVersion          # plan the next version: what would change
    pwsh scripts/specialist-legal-agents/Seed-FirmProfile.ps1 -NewVersion -Apply   # write it, after the owner's go
    pwsh scripts/specialist-legal-agents/Seed-FirmProfile.ps1 -NewVersion -DefaultModelTier Reasoning   # plan a change of the default tier
#>
[CmdletBinding()]
param(
    [string]$EnvironmentUrl = 'https://spaarkedev1.crm.dynamics.com',
    [string]$ProfileName = 'Spaarke firm profile',
    [ValidateSet('Tier0', 'Tier1', 'Tier2a', 'Tier2b', 'Tier2c', 'Tier3', 'Tier4')][string]$GateFloor = 'Tier0',
    [string[]]$AllowedTools = @('spaarke_review_agreement', 'spaarke_summarize_redline', 'spaarke_get_agreement_review'),
    [ValidateSet('Fast', 'Standard', 'Reasoning')][string[]]$AllowedModelTiers = @('Fast', 'Standard', 'Reasoning'),
    [ValidateSet('Fast', 'Standard', 'Reasoning')][string]$DefaultModelTier = 'Reasoning',   # owner decision 2026-12-30
    # The BFF API app registration's application (client) id; its application user owns the firm rows.
    [string]$BffApplicationId = '1e40baad-e065-4aea-a8d4-4b7ab273458c',
    [switch]$NewVersion,
    [switch]$Apply
)

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
if ($EnvironmentUrl -ne 'https://spaarkedev1.crm.dynamics.com') { throw "This script targets DEV (spaarkedev1) only; got $EnvironmentUrl." }

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$modelTierValue = @{ Fast = 100000000; Standard = 100000001; Reasoning = 100000002 }   # global sprk_aimodeltier = AiModelTier
$firmLayerValue = 100000000

# ---- 1. The layer body (local, no I/O against DEV) -------------------------------------------------------------------------------
$layerFile = Join-Path ([IO.Path]::GetTempPath()) "sprk-firm-layer-$([guid]::NewGuid().ToString('N')).json"
$pyArgs = @('scripts/specialist-legal-agents/build_firm_layer.py', '--gate-floor', $GateFloor, '--default-model-tier', $DefaultModelTier, '--out', $layerFile)
foreach ($t in $AllowedTools) { $pyArgs += @('--tool', $t) }
foreach ($t in $AllowedModelTiers) { $pyArgs += @('--model-tier', $t) }
Push-Location $repoRoot
try { $summary = & py -3 @pyArgs; if ($LASTEXITCODE -ne 0) { throw "build_firm_layer.py refused the layer (exit $LASTEXITCODE)." } }
finally { Pop-Location }
$layerJson = Get-Content $layerFile -Raw -Encoding UTF8
Remove-Item $layerFile -Force
$counts = $summary | ConvertFrom-Json

# ---- 2. DEV reads ------------------------------------------------------------------------------------------------------------------
$token = az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv
if (-not $token) { throw 'No access token (az login).' }
$api = "$EnvironmentUrl/api/data/v9.2"
$headers = @{ Authorization = "Bearer $token"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'; 'Content-Type' = 'application/json; charset=utf-8' }
function Invoke-Dv([string]$Path, [string]$Method = 'GET', $Body, [switch]$ReturnId) {
    $p = @{ Uri = "$api/$Path"; Method = $Method; Headers = $headers }
    if ($null -ne $Body) { $p.Body = [Text.Encoding]::UTF8.GetBytes(($Body | ConvertTo-Json -Depth 5 -Compress)) }
    if ($ReturnId) {
        $r = Invoke-WebRequest @p
        return [guid](($r.Headers['OData-EntityId'] | Select-Object -First 1) -replace '.*\(([0-9a-fA-F-]{36})\).*', '$1')
    }
    return Invoke-RestMethod @p
}

$activeFirm = @((Invoke-Dv "sprk_agentprofiles?`$filter=sprk_layer eq $firmLayerValue and statecode eq 0&`$select=sprk_agentprofileid,sprk_name").value)
$bffUser = @((Invoke-Dv "systemusers?`$filter=applicationid eq $BffApplicationId&`$select=systemuserid,fullname").value)
$navProfile = (Invoke-Dv "EntityDefinitions(LogicalName='sprk_agentprofileversion')/ManyToOneRelationships?`$filter=ReferencingAttribute eq 'sprk_agentprofile'&`$select=ReferencingEntityNavigationPropertyName").value[0].ReferencingEntityNavigationPropertyName
$navActive = (Invoke-Dv "EntityDefinitions(LogicalName='sprk_agentprofile')/ManyToOneRelationships?`$filter=ReferencingAttribute eq 'sprk_activeversion'&`$select=ReferencingEntityNavigationPropertyName").value[0].ReferencingEntityNavigationPropertyName

Write-Host "Firm profile seed - $EnvironmentUrl - $(if ($Apply) { 'APPLY' } else { 'PLAN (read-only, no writes)' })" -ForegroundColor Cyan
Write-Host "  Row:        '$ProfileName' (Firm layer, practice key empty)"
Write-Host "  Version:    $($counts.positions) positions $(($counts.perType.PSObject.Properties | ForEach-Object { "$($_.Name) $($_.Value)" }) -join ', ')"
Write-Host "  Authority:  gate floor $GateFloor; tools $($AllowedTools -join ', '); model tiers $($AllowedModelTiers -join ', '); default $DefaultModelTier"
Write-Host "  Layer body: $([Text.Encoding]::UTF8.GetByteCount($layerJson)) bytes (schema-valid; built from the accelerator baselines)"
Write-Host "  Owner:      $(if ($bffUser.Count -eq 1) { "$($bffUser[0].fullname) ($($bffUser[0].systemuserid))" } else { 'NOT FOUND' })"
Write-Host "  Lookups:    version -> profile via '$navProfile'; profile -> active version via '$navActive'"

$stop = @()
$previous = $null; $versionNumber = 1
if ($NewVersion) {
    if ($activeFirm.Count -ne 1) { $stop += "-NewVersion needs exactly one active Firm row, found $($activeFirm.Count)" }
    else {
        $ProfileName = $activeFirm[0].sprk_name
        $activeId = (Invoke-Dv "sprk_agentprofiles($($activeFirm[0].sprk_agentprofileid))?`$select=_sprk_activeversion_value")._sprk_activeversion_value
        if (-not $activeId) { $stop += 'the active Firm row has no active version' }
        else {
            $previous = Invoke-Dv "sprk_agentprofileversions($activeId)?`$select=sprk_agentprofileversionid,sprk_versionnumber,sprk_layerjson"
            $latest = (Invoke-Dv "sprk_agentprofileversions?`$filter=_sprk_agentprofile_value eq $($activeFirm[0].sprk_agentprofileid)&`$select=sprk_versionnumber&`$orderby=sprk_versionnumber desc&`$top=1").value[0].sprk_versionnumber
            $versionNumber = [int]$latest + 1
            $old = $previous.sprk_layerjson | ConvertFrom-Json; $new = $layerJson | ConvertFrom-Json
            foreach ($m in 'layer', 'gateFloor', 'allowedTools', 'allowedModelTiers', 'defaultModelTier') {
                $was = @($old.$m | Sort-Object) -join ','; $is = @($new.$m | Sort-Object) -join ','
                if ($was -ceq $is) { continue }
                if ($m -eq 'defaultModelTier' -and $PSBoundParameters.ContainsKey('DefaultModelTier')) { Write-Host "  Default:    model tier $was -> $is (stated with -DefaultModelTier)" -ForegroundColor Yellow }
                else { $stop += "the authority member $m would change from '$was' to '$is'; only the default model tier can change, and only when -DefaultModelTier is passed" }
            }
            $oldText = @{}; foreach ($p in $old.positions) { $oldText["$($p.topicId)|$($p.onBehalfOf)"] = $p.text }
            $newText = @{}; foreach ($p in $new.positions) { $newText["$($p.topicId)|$($p.onBehalfOf)"] = $p.text }
            $added = @($newText.Keys | Where-Object { -not $oldText.ContainsKey($_) }); $removed = @($oldText.Keys | Where-Object { -not $newText.ContainsKey($_) })
            $changed = @($newText.Keys | Where-Object { $oldText.ContainsKey($_) -and $oldText[$_] -cne $newText[$_] })
            $extended = @($changed | Where-Object { $newText[$_].StartsWith("$($oldText[$_]) Acceptable fallback: ", [StringComparison]::Ordinal) })
            Write-Host "  Change:     version $($previous.sprk_versionnumber) ($activeId) -> $versionNumber`: $($changed.Count) texts changed ($($extended.Count) of them only gain a fallback), $($added.Count) added, $($removed.Count) removed"
            $locked = @($old.positions | Where-Object { $_.locked } | ForEach-Object { "$($_.topicId)/$($_.onBehalfOf)" })
            if ($locked) { $stop += "the active version locks $($locked -join ', '); the new version would drop the lock" }
            if ($previous.sprk_layerjson -ceq $layerJson) { $stop += 'the new layer body equals the active version' }
        }
    }
}
elseif ($activeFirm.Count -gt 0) { $stop += "an active Firm row already exists: $(($activeFirm | ForEach-Object { "$($_.sprk_name) ($($_.sprk_agentprofileid))" }) -join '; ')" }
if ($bffUser.Count -ne 1) { $stop += "BFF application user for $BffApplicationId found $($bffUser.Count) times (need exactly 1)" }
if (-not $navProfile -or -not $navActive) { $stop += 'a lookup navigation property was not found in metadata' }
if ($stop) { Write-Host "REFUSED:`n  $($stop -join "`n  ")" -ForegroundColor Red; exit 1 }

if (-not $Apply) { Write-Host 'Plan only: nothing was written. Re-run with -Apply after the owner''s go.' -ForegroundColor Yellow; exit 0 }

# ---- 3. Writes ---------------------------------------------------------------------------------------------------------------------
$owner = "/systemusers($($bffUser[0].systemuserid))"
if ($NewVersion) { $profileId = [guid]$activeFirm[0].sprk_agentprofileid }
else {
    $profileId = Invoke-Dv 'sprk_agentprofiles' 'POST' @{ sprk_name = $ProfileName; sprk_layer = $firmLayerValue; 'ownerid@odata.bind' = $owner } -ReturnId
    Write-Host "  CREATED sprk_agentprofile $profileId" -ForegroundColor Green
}
$versionId = Invoke-Dv 'sprk_agentprofileversions' 'POST' @{
    sprk_name = "$ProfileName v$versionNumber"; sprk_versionnumber = $versionNumber; sprk_layerjson = $layerJson; sprk_modeltier = $modelTierValue[$DefaultModelTier]
    "$navProfile@odata.bind" = "/sprk_agentprofiles($profileId)"; 'ownerid@odata.bind' = $owner
} -ReturnId
Write-Host "  CREATED sprk_agentprofileversion $versionId (v$versionNumber)" -ForegroundColor Green
# Checked before it is made active: a bad body on the firm row refuses every profile.
$ver = Invoke-Dv "sprk_agentprofileversions($versionId)?`$select=sprk_versionnumber,sprk_layerjson,_sprk_agentprofile_value,_ownerid_value"
if ($ver.sprk_versionnumber -ne $versionNumber -or $ver._sprk_agentprofile_value -ne $profileId -or $ver.sprk_layerjson -cne $layerJson -or
    $ver._ownerid_value -ne $bffUser[0].systemuserid) { Write-Host "VERIFY FAILED before activation: version $versionId is not what was sent. It is NOT active." -ForegroundColor Red; exit 1 }
Invoke-Dv "sprk_agentprofiles($profileId)" 'PATCH' @{ "$navActive@odata.bind" = "/sprk_agentprofileversions($versionId)" } | Out-Null
Write-Host "  ACTIVATED version $versionNumber on the firm row" -ForegroundColor Green
if ($previous) { Write-Host "  Roll back:  set sprk_activeversion of $profileId to $($previous.sprk_agentprofileversionid) (v$($previous.sprk_versionnumber))" }

# ---- 4. Verify -----------------------------------------------------------------------------------------------------------------
$row = Invoke-Dv "sprk_agentprofiles($profileId)?`$select=sprk_layer,statecode,_sprk_activeversion_value,_ownerid_value"
$ok = $row.sprk_layer -eq $firmLayerValue -and $row.statecode -eq 0 -and $row._sprk_activeversion_value -eq $versionId -and
      $row._ownerid_value -eq $bffUser[0].systemuserid
$firmNow = @((Invoke-Dv "sprk_agentprofiles?`$filter=sprk_layer eq $firmLayerValue and statecode eq 0&`$select=sprk_agentprofileid").value).Count
if (-not $ok -or $firmNow -ne 1) { Write-Host "VERIFY FAILED (active firm rows: $firmNow). Inspect $profileId / $versionId." -ForegroundColor Red; exit 1 }
Write-Host "Verified: one active Firm row, version $versionNumber active, layer body stored byte for byte, both rows owned by the BFF application user." -ForegroundColor Green
