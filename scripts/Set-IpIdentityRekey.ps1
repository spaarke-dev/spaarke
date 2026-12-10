<#
.SYNOPSIS
    Re-keys every sprk_ipright's identity number (sprk_identitynumbernorm) to the office-canonical form (DEF-27, #4057). DRY RUN by
    default; -Apply writes; -Rollback re-keys back to the old office-blind form (also a dry run unless -Apply is passed too).

.DESCRIPTION
    spaarke-ip-module-r1 DEF-27 (#4057; FR-10). The identity number was the office-blind normalised number, so one application
    number typed two ways (EP23123456.7 and 23123456.7 at EP; PCT/US2023/050012 and US2023/050012 at WO) keyed two rights. The BFF
    now writes the office-canonical form (IpNumberNormalizer.IdentityNumber). This script brings the rows written before that
    change into line.

    For every right that has an application or international number (active and inactive; both hold the identity key) it computes
    the target identity number from the printed numbers and the office's ST.3 code, and lists:
      - the rows whose stored identity number would change;
      - the rows that would COLLIDE: two or more rights with the same office, IP type, target identity number and discriminator.
        These are duplicates that need a person's decision (which right stays, which is closed or corrected). The script never
        merges, closes or deletes a right, and never re-keys a row in a collision group; the alternate key would refuse it anyway.

    THE ONE NORMALISER. The target is computed by the BFF's own public function (Sprk.Bff.Api.Services.Ip.IpNumberNormalizer),
    loaded from a built Sprk.Bff.Api.dll, never by a copy in PowerShell. -Rollback uses IpNumberNormalizer.Normalise (the form
    before DEF-27), so a rollback needs no saved list of numbers. Build the BFF first: dotnet build src/server/api/Sprk.Bff.Api/

    ADR-015: the output carries counts and right ids only, never a number or a title.

    -Apply writes only sprk_identitynumbernorm, by id with If-Match: * (an update, never a create). A row whose write is refused
    because the key is held by a row not re-keyed yet is retried after the others (rows that swap keys settle in a later pass);
    a row still refused at the end is reported. Re-runnable: a second run finds nothing to change.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Default: $env:DATAVERSE_URL, else the dev environment.

.PARAMETER BffAssemblyPath
    The built Sprk.Bff.Api.dll to load the normaliser from. Default: the newest one under src/server/api/Sprk.Bff.Api/bin.

.PARAMETER Apply
    Write the re-key. NEEDS THE OWNER'S OK IN CHAT (a live data write).

.PARAMETER Rollback
    Target the office-blind form (IpNumberNormalizer.Normalise) instead: the rollback of an applied re-key. Run it only together
    with a BFF build from before DEF-27, or the BFF re-derives the canonical form on the next save of each right.

.EXAMPLE
    pwsh scripts/Set-IpIdentityRekey.ps1                       # dry run
    pwsh scripts/Set-IpIdentityRekey.ps1 -Apply
    pwsh scripts/Set-IpIdentityRekey.ps1 -Rollback             # dry run of the rollback
    pwsh scripts/Set-IpIdentityRekey.ps1 -Rollback -Apply

.NOTES
    OPERATOR-RUN. Auth: the operator's own `az login` (System Administrator in the environment). No secrets. Needs PowerShell 7.5+
    (.NET 9+ runtime) to load the BFF assembly.
    Exit codes: 0 = done / dry run; 1 = an error, or rows left refused after -Apply; 2 = collisions found (dry run or apply: listed
    for a person's decision; the rest was re-keyed under -Apply).
#>

using module .\ebilling\EbillingSchema.psm1

[CmdletBinding()]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string]$BffAssemblyPath,
    [switch]$Apply,
    [switch]$Rollback
)

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$DryRun = -not $Apply

$Target = if ($Rollback) { 'office-blind (rollback)' } else { 'office-canonical' }
$ModeText = if ($Apply) { 'APPLY' } else { 'DRY RUN (read-only; pass -Apply to write)' }
Write-Host ''
Write-Host "Set-IpIdentityRekey  -  $ModeText  -  target: $Target" -ForegroundColor White
Write-Host "Environment: $EnvironmentUrl"

# ── The ONE normaliser, from the built BFF ───────────────────────────────────────────────────────────────────────────
if (-not $BffAssemblyPath) {
    $bin = Join-Path $PSScriptRoot '..\src\server\api\Sprk.Bff.Api\bin'
    $BffAssemblyPath = Get-ChildItem $bin -Recurse -Filter 'Sprk.Bff.Api.dll' -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $BffAssemblyPath -or -not (Test-Path $BffAssemblyPath)) {
    Write-Host 'ERROR: no built Sprk.Bff.Api.dll found. Run: dotnet build src/server/api/Sprk.Bff.Api/' -ForegroundColor Red
    exit 1
}
$normaliser = [Reflection.Assembly]::LoadFrom((Resolve-Path $BffAssemblyPath).Path).GetType('Sprk.Bff.Api.Services.Ip.IpNumberNormalizer')
$identityMethod = if ($normaliser) { $normaliser.GetMethod('IdentityNumber', [type[]]@([string], [string])) } else { $null }
$normaliseMethod = if ($normaliser) { $normaliser.GetMethod('Normalise', [type[]]@([string])) } else { $null }
if (-not $identityMethod -or -not $normaliseMethod) {
    Write-Host "ERROR: $BffAssemblyPath has no IpNumberNormalizer.IdentityNumber (a build from before DEF-27). Rebuild the BFF." -ForegroundColor Red
    exit 1
}
Write-Host "Normaliser: $BffAssemblyPath"

function Get-TargetNumber([string]$OfficeCode, [string]$Number) {
    if ($Rollback) { return $normaliseMethod.Invoke($null, @(, $Number)) }
    return $identityMethod.Invoke($null, @($OfficeCode, $Number))
}

$null = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName 'SpaarkeMaster' -DryRun:$DryRun -Entity 'sprk_ipright'

function Get-AllRows([string]$Path) {
    $rows = [System.Collections.Generic.List[object]]::new()
    $next = $Path
    while ($next) {
        $page = Invoke-Dv -Path $next -ExtraHeaders @{ Prefer = 'odata.maxpagesize=5000' }
        foreach ($r in @($page.value)) { $rows.Add($r) }
        $next = $page.'@odata.nextLink'
    }
    return , $rows
}

try {
    # ── Read ────────────────────────────────────────────────────────────────────────────────────────────────────────
    $officeCodes = @{}
    foreach ($o in (Get-AllRows 'sprk_countryregion_refs?$select=sprk_countryregion_refid,sprk_st3code')) {
        $officeCodes["$($o.sprk_countryregion_refid)".ToLowerInvariant()] = "$($o.sprk_st3code)"
    }

    $rights = Get-AllRows ('sprk_iprights?$select=sprk_iprightid,sprk_applicationnumber,sprk_internationalnumber,sprk_identitynumbernorm,' +
        'sprk_identitydiscriminator,_sprk_officeid_value,sprk_iptype,statecode' +
        '&$filter=sprk_applicationnumber ne null or sprk_internationalnumber ne null or sprk_identitynumbernorm ne null')

    $plan = foreach ($r in $rights) {
        $office = if ($r._sprk_officeid_value) { $officeCodes["$($r._sprk_officeid_value)".ToLowerInvariant()] } else { $null }
        $target = Get-TargetNumber $office $r.sprk_applicationnumber
        if ($null -eq $target) { $target = Get-TargetNumber $office $r.sprk_internationalnumber }
        [pscustomobject]@{
            Id      = "$($r.sprk_iprightid)"
            Stored  = $r.sprk_identitynumbernorm
            Target  = $target
            Key     = if ($null -ne $target) { "$($r._sprk_officeid_value)|$($r.sprk_iptype)|$target|$($r.sprk_identitydiscriminator)" } else { $null }
        }
    }
    $plan = @($plan)

    $groups = @($plan | Where-Object Key | Group-Object Key | Where-Object Count -gt 1)
    $colliding = [System.Collections.Generic.HashSet[string]]::new()
    foreach ($g in $groups) { foreach ($p in $g.Group) { $null = $colliding.Add($p.Id) } }

    $changes = @($plan | Where-Object { [string]$_.Stored -cne [string]$_.Target })
    $toWrite = @($changes | Where-Object { -not $colliding.Contains($_.Id) })
    $heldBack = @($changes | Where-Object { $colliding.Contains($_.Id) })

    Write-Host ''
    Write-Host '1. Plan' -ForegroundColor Cyan
    Write-Host ("  rights read                        : {0}" -f $rights.Count)
    Write-Host ("  rights with an identity (target)   : {0}" -f @($plan | Where-Object Key).Count)
    Write-Host ("  identity number would change       : {0}" -f $changes.Count)
    Write-Host ("    of which re-keyable              : {0}" -f $toWrite.Count)
    Write-Host ("    of which held back (collision)   : {0}" -f $heldBack.Count)
    Write-Host ("  identity would be cleared (no number): {0}" -f @($changes | Where-Object { $null -eq $_.Target }).Count)
    Write-Host ("  collision groups (need a decision) : {0}  ({1} rights)" -f $groups.Count, $colliding.Count)
    foreach ($row in $toWrite) { Write-Host "    would re-key  $($row.Id)" }
    $n = 0
    foreach ($g in $groups) {
        $n++
        Write-Host ("    collision {0}: {1}" -f $n, (($g.Group | ForEach-Object Id) -join ', ')) -ForegroundColor Yellow
    }

    if ($DryRun) {
        Write-Host ''
        Write-Host 'DRY RUN: nothing was written. Re-run with -Apply (owner OK first).' -ForegroundColor Cyan
        exit $(if ($groups.Count -gt 0) { 2 } else { 0 })
    }

    # ── Apply: rows that swap keys settle in a later pass ───────────────────────────────────────────────────────────
    Write-Host ''
    Write-Host '2. Apply' -ForegroundColor Cyan
    $pending = [System.Collections.Generic.List[object]]::new()
    foreach ($row in $toWrite) { $pending.Add($row) }
    $written = 0
    $lastError = @{}
    while ($pending.Count -gt 0) {
        $left = [System.Collections.Generic.List[object]]::new()
        foreach ($row in $pending) {
            try {
                Invoke-Dv -Path "sprk_iprights($($row.Id))" -Method PATCH -Body @{ sprk_identitynumbernorm = $row.Target } `
                    -ExtraHeaders @{ 'If-Match' = '*' } | Out-Null
                $written++
            }
            catch {
                $lastError[$row.Id] = "HTTP $($_.Exception.Data['Status'])"
                $left.Add($row)
            }
        }
        if ($left.Count -eq $pending.Count) { break }   # no progress: what is left is refused for good
        $pending = $left
    }

    Write-Host ("  re-keyed : {0}" -f $written) -ForegroundColor Green
    if ($pending.Count -gt 0) {
        Write-Host ("  refused  : {0}" -f $pending.Count) -ForegroundColor Red
        foreach ($row in $pending) { Write-Host "    $($row.Id)  $($lastError[$row.Id])" -ForegroundColor Red }
        exit 1
    }
    exit $(if ($groups.Count -gt 0) { 2 } else { 0 })
}
catch {
    Write-Host ''
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
