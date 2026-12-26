<#
.SYNOPSIS
    Deletes the TEMPORARY Dataverse table sprk_onboardingspike created by New-ThroughputSpikeTable.ps1.

.DESCRIPTION
    THROWAWAY (spaarke-data-onboarding-r1 task 003). Removes the table (and with it its alternate key, columns and
    rows) and then confirms it is gone (the Web API returns 404 for the definition).

    Idempotent: if the table does not exist it says so and exits 0. -DryRun makes read-only GET calls, prints WOULD
    lines and deletes nothing.

    The table name is fixed in the script. It will not delete anything else.

    If the delete is refused (dependency, solution layer or permission error) the script STOPS with exit code 2 and
    leaves the table exactly as it was. Escalate to the owner: do not rename the table and do not leave it (POML
    escalation trigger 3). Never archive it.

    LIVE USE NEEDS THE OWNER'S OK for each environment. Deleting rows is permanent. Authentication: Azure CLI token.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. No default: the script never guesses an environment.

.PARAMETER DryRun
    Read-only preview. Prints WOULD lines; makes no write call.

.PARAMETER TimeoutMinutes
    How long to wait for the definition to disappear after the delete (default 30).

.EXAMPLE
    ./Remove-ThroughputSpikeTable.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -DryRun
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$EnvironmentUrl,

    [Parameter(Mandatory = $false)]
    [switch]$DryRun,

    [Parameter(Mandatory = $false)]
    [int]$TimeoutMinutes = 30
)

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$Table = 'sprk_onboardingspike'

function Get-DataverseToken {
    $token = az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Failed to get a token from Azure CLI ($token). Run 'az login' first." }
    return $token.Trim()
}

function Invoke-Dv {
    param([string]$Endpoint, [string]$Method = 'GET')
    if ($Method -ne 'GET' -and $DryRun) { throw "Internal error: write call attempted in -DryRun ($Method $Endpoint)." }
    $headers = @{ Authorization = "Bearer $script:Token"; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'; Accept = 'application/json' }
    $response = Invoke-WebRequest -Uri "$EnvironmentUrl/api/data/v9.2/$Endpoint" -Method $Method -Headers $headers -SkipHttpErrorCheck
    $parsed = $null
    if ($response.Content) { try { $parsed = $response.Content | ConvertFrom-Json } catch { $parsed = $null } }
    return @{ Status = [int]$response.StatusCode; Body = $parsed }
}

Write-Host ''
Write-Host "Remove throughput spike table: $Table on $EnvironmentUrl" -ForegroundColor Cyan
if ($DryRun) { Write-Host 'MODE: DRY RUN (read-only GET calls; nothing is deleted)' -ForegroundColor Yellow }

$script:Token = Get-DataverseToken

$def = Invoke-Dv "EntityDefinitions(LogicalName='$Table')?`$select=MetadataId,LogicalName"
if ($def.Status -eq 404) {
    Write-Host "  $Table does not exist; nothing to remove." -ForegroundColor Green
    exit 0
}
if ($def.Status -ne 200) { throw "Reading the definition failed: HTTP $($def.Status) $($def.Body.error.message)" }
if ($def.Body.LogicalName -ne $Table) { throw "Refusing to continue: definition logical name '$($def.Body.LogicalName)' is not '$Table'." }
$metadataId = $def.Body.MetadataId

$rows = Invoke-Dv "$($Table)s?`$count=true&`$top=1&`$select=sprk_onboardingspikeid"
$rowNote = if ($rows.Status -eq 200) { "about $($rows.Body.'@odata.count') rows (the count is capped at 5,000)" } else { 'row count unavailable' }
Write-Host "  found $Table (MetadataId $metadataId), $rowNote" -ForegroundColor Gray

if ($DryRun) {
    Write-Host "  WOULD: delete table $Table ($metadataId) with all its rows, then wait up to $TimeoutMinutes min until the definition returns 404" -ForegroundColor Yellow
    Write-Host ''
    Write-Host 'DRY RUN complete: nothing was deleted.' -ForegroundColor Cyan
    exit 0
}

$clock = [System.Diagnostics.Stopwatch]::StartNew()
$del = Invoke-Dv "EntityDefinitions($metadataId)" 'DELETE'
if ($del.Status -lt 200 -or $del.Status -ge 300) {
    Write-Host ''
    Write-Host "ESCALATION - the table was NOT deleted: HTTP $($del.Status) $($del.Body.error.message)" -ForegroundColor Red
    Write-Host 'Do not rename or abandon the table. Report to the owner (POML escalation trigger 3).' -ForegroundColor Red
    exit 2
}
Write-Host '  delete accepted; waiting for the definition to disappear...' -ForegroundColor Gray

$deadline = (Get-Date).AddMinutes($TimeoutMinutes)
do {
    Start-Sleep -Seconds 3
    $check = Invoke-Dv "EntityDefinitions(LogicalName='$Table')?`$select=MetadataId"
} while ($check.Status -ne 404 -and (Get-Date) -lt $deadline)
$clock.Stop()

if ($check.Status -ne 404) {
    Write-Host "ESCALATION - the definition is still readable (HTTP $($check.Status)) after $TimeoutMinutes minutes." -ForegroundColor Red
    exit 2
}
Write-Host ("  confirmed gone (HTTP 404) after {0:N1} s" -f $clock.Elapsed.TotalSeconds) -ForegroundColor Green
Write-Host ("DELETE-SECONDS={0:N1}" -f $clock.Elapsed.TotalSeconds)
exit 0
