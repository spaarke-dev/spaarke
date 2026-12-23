<#
.SYNOPSIS
    Drops the two THROWAWAY M8 tables sprk_perfdk_elastic and sprk_perfdk_standard and confirms each is gone (metadata 404).

.DESCRIPTION
    spaarke-rules-engine-r1 task 016, M8. The two table names are fixed in this script; it will not delete anything else.
    Dropping a table removes its rows, columns and keys. Idempotent: a table that does not exist is reported and skipped (exit 0).
    -DryRun makes read-only GET calls, prints WOULD lines and deletes nothing.

    If a delete is refused (dependency, solution layer or permission error) the script STOPS with exit code 2 and leaves that table as it
    was. Report to the owner: do not rename the table and do not leave it. Never archive it.

    LIVE USE NEEDS THE OWNER'S OK for each environment. Deleting is permanent. Authentication: Azure CLI token. No secret.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. No default: the script never guesses an environment.

.PARAMETER DryRun
    Read-only preview. Prints WOULD lines; makes no write call.

.PARAMETER TimeoutMinutes
    How long to wait for each definition to disappear after the delete (default 30).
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
$Tables = @('sprk_perfdk_elastic', 'sprk_perfdk_standard')

function Get-DataverseToken {
    $token = az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Failed to get a token from Azure CLI ($token). Run 'az login' first." }
    return $token.Trim()
}

function Invoke-Dv {
    param([string]$Endpoint, [string]$Method = 'GET')
    if ($Method -ne 'GET' -and $DryRun) { throw "Internal error: write call attempted in -DryRun ($Method $Endpoint)." }
    $headers = @{ Authorization = "Bearer $script:Token"; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'; Accept = 'application/json'; Consistency = 'Strong' } # Strong: a plain metadata read can return a stale 404 for minutes after a create
    $response = Invoke-WebRequest -Uri "$EnvironmentUrl/api/data/v9.2/$Endpoint" -Method $Method -Headers $headers -SkipHttpErrorCheck
    $parsed = $null
    if ($response.Content) { try { $parsed = $response.Content | ConvertFrom-Json } catch { $parsed = $null } }
    return @{ Status = [int]$response.StatusCode; Body = $parsed }
}

Write-Host ''
Write-Host "Remove perf DK tables on $EnvironmentUrl" -ForegroundColor Cyan
if ($DryRun) { Write-Host 'MODE: DRY RUN (read-only GET calls; nothing is deleted)' -ForegroundColor Yellow }
$script:Token = Get-DataverseToken
$failed = $false

foreach ($Table in $Tables) {
    $def = Invoke-Dv "EntityDefinitions(LogicalName='$Table')?`$select=MetadataId,LogicalName"
    if ($def.Status -eq 404) { Write-Host "  $Table does not exist; nothing to remove." -ForegroundColor Green; continue }
    if ($def.Status -ne 200) { throw "Reading the definition of $Table failed: HTTP $($def.Status) $($def.Body.error.message)" }
    if ($def.Body.LogicalName -ne $Table) { throw "Refusing to continue: definition logical name '$($def.Body.LogicalName)' is not '$Table'." }
    $metadataId = $def.Body.MetadataId
    Write-Host "  found $Table (MetadataId $metadataId)" -ForegroundColor Gray

    if ($DryRun) { Write-Host "  WOULD: delete table $Table ($metadataId) with all its rows, then wait up to $TimeoutMinutes min until the definition returns 404" -ForegroundColor Yellow; continue }

    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    $del = Invoke-Dv "EntityDefinitions($metadataId)" 'DELETE'
    if ($del.Status -lt 200 -or $del.Status -ge 300) {
        Write-Host "ESCALATION - $Table was NOT deleted: HTTP $($del.Status) $($del.Body.error.message)" -ForegroundColor Red
        $failed = $true
        continue
    }
    $deadline = (Get-Date).AddMinutes($TimeoutMinutes)
    do {
        Start-Sleep -Seconds 3
        $check = Invoke-Dv "EntityDefinitions(LogicalName='$Table')?`$select=MetadataId"
    } while ($check.Status -ne 404 -and (Get-Date) -lt $deadline)
    $clock.Stop()
    if ($check.Status -ne 404) {
        Write-Host "ESCALATION - $Table definition is still readable (HTTP $($check.Status)) after $TimeoutMinutes minutes." -ForegroundColor Red
        $failed = $true
        continue
    }
    Write-Host ("  $Table confirmed gone (HTTP 404) after {0:N1} s" -f $clock.Elapsed.TotalSeconds) -ForegroundColor Green
    Write-Host ("DROP-SECONDS[$Table]={0:N1}" -f $clock.Elapsed.TotalSeconds)
}

if ($failed) { exit 2 }
exit 0
