#!/usr/bin/env pwsh
#Requires -Version 7
<#
.SYNOPSIS
    Writes sprk_ipfilingtype_ref.sprk_creatingactioncode on the filing types that are already in an environment, from the
    committed seed file. Dry run by default; -Apply writes; -Verify checks.

.DESCRIPTION
    The provisioning seeder creates missing reference rows and never updates one, so an environment whose filing types were
    seeded before the column existed needs this once. It belongs before the first BFF with the IP module
    (projects/spaarke-ip-module-r1/notes/release-order.md).

    Order: Set-IpReferenceSchema.ps1 -Apply and -Verify (the column), then this script.

    It writes that ONE column and no other, matches a row by its primary key AND its code, and creates and deletes nothing.
    Everything is checked before the first write: a seed row without a code, a missing row, or a row whose filing-type code
    (sprk_code) differs from the seed stops the run with nothing written. A second -Apply writes nothing.

    -Apply fills EMPTY codes. A code that is filled and differs from the seed is listed as DIFFERS and stays, unless
    -OverwriteDifferent is given. A filing type that exists only in the environment is never written; without a code it is a
    gap, because its rights can't leave Planned. Both make -Apply and -Verify exit 1.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Default: https://spaarkedev1.crm.dynamics.com (dev). Another environment needs the owner's OK.

.PARAMETER SeedPath
    The seed file. Default: scripts/seed-data/reference/sprk_ipfilingtype_ref.json.

.PARAMETER OverwriteDifferent
    With -Apply (or a dry run): also replace a code that is filled and differs from the seed.

.EXAMPLE
    pwsh scripts/Set-IpFilingTypeCreatingActions.ps1            # dry run
    pwsh scripts/Set-IpFilingTypeCreatingActions.ps1 -Apply
    pwsh scripts/Set-IpFilingTypeCreatingActions.ps1 -Verify
    pwsh scripts/Set-IpFilingTypeCreatingActions.ps1 -Apply -OverwriteDifferent   # also codes that are filled and differ

.NOTES
    Auth: the operator's own az CLI identity. No secrets.
    Exit codes: 0 = dry run complete / applied and read back / VERIFY PASS; 1 = a gap or an error.
#>
[CmdletBinding()]
param(
    [string]$EnvironmentUrl = 'https://spaarkedev1.crm.dynamics.com',
    [string]$SeedPath = (Join-Path $PSScriptRoot 'seed-data/reference/sprk_ipfilingtype_ref.json'),
    [switch]$Apply,
    [switch]$OverwriteDifferent,
    [switch]$Verify
)

$ErrorActionPreference = 'Stop'
if ($Apply -and $Verify) { throw '-Apply and -Verify are separate modes; run -Apply first, then -Verify.' }
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$Api = "$EnvironmentUrl/api/data/v9.2"
$Column = 'sprk_creatingactioncode'

$seed = @((Get-Content -Raw -LiteralPath $SeedPath | ConvertFrom-Json).rows)
if ($seed.Count -eq 0) { throw "No rows in $SeedPath." }
$noCode = @($seed | Where-Object { [string]::IsNullOrWhiteSpace($_.$Column) } | ForEach-Object { $_.sprk_code })
if ($noCode.Count -gt 0) { throw "Seed row(s) without ${Column}: $($noCode -join ', '). Nothing was written." }

$token = az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv 2>$null
if (-not $token) { throw 'No token: run az login first.' }
$headers = @{ Authorization = "Bearer $token"; Accept = 'application/json' }

function Get-Column {
    try { $null = Invoke-RestMethod -Uri "$Api/EntityDefinitions(LogicalName='sprk_ipfilingtype_ref')/Attributes(LogicalName='$Column')?`$select=LogicalName" -Headers $headers -Method Get; return $true }
    catch { if ([int]$_.Exception.Response.StatusCode -eq 404) { return $false }; throw }
}
# Every page, keyed by primary key.
function Read-Rows([bool]$WithColumn) {
    $select = 'sprk_ipfilingtype_refid,sprk_code' + $(if ($WithColumn) { ",$Column" })
    $rows = @{}
    $next = "$Api/sprk_ipfilingtype_refs?`$select=$select"
    while ($next) {
        $page = Invoke-RestMethod -Uri $next -Headers $headers -Method Get
        foreach ($row in @($page.value)) { $rows[[string]$row.sprk_ipfilingtype_refid] = $row }
        $next = $page.'@odata.nextLink'
    }
    $rows
}

$mode = if ($Verify) { 'VERIFY (read-only)' } elseif ($Apply) { 'APPLY' } else { 'DRY RUN (no writes)' }
Write-Host "Set-IpFilingTypeCreatingActions  -  $mode"
$hasColumn = Get-Column
if (-not $hasColumn -and ($Apply -or $Verify)) {
    Write-Host "  FAIL     the column $Column is not in this environment: run Set-IpReferenceSchema.ps1 -Apply first. Nothing was written."
    exit 1
}
if (-not $hasColumn) { Write-Host "  INFO     the column $Column is not there yet; every filing type counts as empty" }

$rows = Read-Rows $hasColumn
$gaps = @(foreach ($s in $seed) {
        $row = $rows[[string]$s.sprk_ipfilingtype_refid]
        if (-not $row) { "$($s.sprk_code) is not in this environment under its seed id" }
        elseif ($row.sprk_code -cne $s.sprk_code) { "the row with the seed id of $($s.sprk_code) has the code '$($row.sprk_code)'" }
    })
if ($gaps.Count -gt 0) {
    $gaps | ForEach-Object { Write-Host "  FAIL     $_" }
    Write-Host "FAIL: $($gaps.Count) filing type(s) do not match the seed. Nothing was written."
    exit 1
}
$seedIds = @($seed | ForEach-Object { [string]$_.sprk_ipfilingtype_refid })
# Only in this environment: never written. Without a code it is a gap of its own.
$ownGaps = 0
foreach ($id in @($rows.Keys | Where-Object { $_ -notin $seedIds })) {
    if ([string]::IsNullOrWhiteSpace($rows[$id].$Column)) { $ownGaps++; Write-Host "  GAP      $($rows[$id].sprk_code) is not in the seed file and has no code: its rights can't leave Planned. Not written; decide its code" }
    else { Write-Host "  INFO     $($rows[$id].sprk_code) is not in the seed file; it has the code '$($rows[$id].$Column)'" }
}

function Get-Unequal($Current) { @($seed | Where-Object { $Current[[string]$_.sprk_ipfilingtype_refid].$Column -cne $_.$Column }) }
$unequal = Get-Unequal $rows
$write = $headers + @{ 'If-Match' = '*'; 'Content-Type' = 'application/json; charset=utf-8' }   # If-Match: update an existing row, never create one
$would = 0
foreach ($s in $unequal) {
    $now = $rows[[string]$s.sprk_ipfilingtype_refid].$Column
    $filled = -not [string]::IsNullOrWhiteSpace($now)
    $line = "$($s.sprk_code): '$now' -> '$($s.$Column)'"
    if ($filled -and ($Verify -or -not $OverwriteDifferent)) { Write-Host "  DIFFERS  $line (left as it is; -Apply -OverwriteDifferent replaces it)" }
    elseif ($Verify) { Write-Host "  EMPTY    $line" }
    elseif (-not $Apply) { $would++; Write-Host "  WOULD    $line" }
    else {
        $null = Invoke-RestMethod -Uri "$Api/sprk_ipfilingtype_refs($($s.sprk_ipfilingtype_refid))" -Headers $write -Method Patch -Body (@{ $Column = $s.$Column } | ConvertTo-Json -Compress)
        Write-Host "  DONE     $line"
    }
}
if ($Apply) { $unequal = Get-Unequal (Read-Rows $true) }

$own = if ($ownGaps) { " $ownGaps filing type(s) that are not in the seed have no code." }
if ($Verify -or $Apply) {
    $failed = $unequal.Count -gt 0 -or $ownGaps -gt 0
    Write-Host "$(if ($failed) { 'FAIL' } else { 'PASS' }): $($seed.Count - $unequal.Count) of $($seed.Count) filing types have the seed's code.$own"
    exit $(if ($failed) { 1 } else { 0 })
}
Write-Host "Dry run complete: $would of $($seed.Count) filing types would change, $($unequal.Count - $would) differ and would stay, $($seed.Count - $unequal.Count) are right.$own Nothing was written."
exit 0
