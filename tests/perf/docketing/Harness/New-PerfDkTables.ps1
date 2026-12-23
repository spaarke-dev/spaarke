<#
.SYNOPSIS
    Creates the two THROWAWAY M8 tables for the docketing perf harness: sprk_perfdk_elastic (elastic) and sprk_perfdk_standard (standard).

.DESCRIPTION
    spaarke-rules-engine-r1 task 016, M8 (elastic or standard for the reminder delivery log and the import staging table).
    Both tables have the SAME shape (delivery-log and staging columns in one), so the table type is the only difference:
      sprk_name (primary, 200), sprk_runkey (100), sprk_assetkey (100), sprk_itemkey (200), sprk_channel (int), sprk_status (int),
      sprk_deliveredon (date and time), sprk_payload (memo 2000).
    The elastic table also carries the platform's ttlinseconds and partitionid columns (added by the platform, not by this script).

    DEFAULT SOLUTION ONLY: no MSCRM.SolutionUniqueName header is sent, so the tables are created in the default solution and are in no
    Spaarke solution (never SpaarkeMaster), so no solution export carries them. The two names are fixed in this script; it creates nothing else.
    Remove them with Remove-PerfDkTables.ps1 (the m8 command runs it for you and verifies the drop).

    Idempotent: a second run reports each item as already present and changes nothing. -DryRun makes read-only GET calls and prints WOULD
    lines for every write.

    LIVE USE NEEDS THE OWNER'S OK for each environment. Authentication: Azure CLI token (az login). No secret.

.PARAMETER EnvironmentUrl
    Dataverse environment URL, for example https://<org>.crm.dynamics.com. No default: the script never guesses an environment.

.PARAMETER DryRun
    Read-only preview. Prints WOULD lines; makes no write call.

.EXAMPLE
    ./New-PerfDkTables.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -DryRun
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$EnvironmentUrl,

    [Parameter(Mandatory = $false)]
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$Tables = @(
    @{ Name = 'sprk_perfdk_elastic';  Type = 'Elastic';  Label = 'Perf DK Elastic (throwaway)' },
    @{ Name = 'sprk_perfdk_standard'; Type = 'Standard'; Label = 'Perf DK Standard (throwaway)' }
)
$script:Wrote = 0

function Get-DataverseToken {
    $token = az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Failed to get a token from Azure CLI ($token). Run 'az login' first." }
    return $token.Trim()
}

# Returns @{ Status; Body }. Never throws on an HTTP error status: callers decide (404 is a normal answer).
function Invoke-Dv {
    param([string]$Endpoint, [string]$Method = 'GET', [object]$Body = $null)
    if ($Method -ne 'GET' -and $DryRun) { throw "Internal error: write call attempted in -DryRun ($Method $Endpoint)." }
    $headers = @{ Authorization = "Bearer $script:Token"; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'; Accept = 'application/json'; Consistency = 'Strong' } # Strong: a plain metadata read can return a stale 404 for minutes after a create
    $params = @{ Uri = "$EnvironmentUrl/api/data/v9.2/$Endpoint"; Method = $Method; Headers = $headers; SkipHttpErrorCheck = $true }
    if ($Body) { $params.Body = ($Body | ConvertTo-Json -Depth 20); $params.ContentType = 'application/json; charset=utf-8' }
    $response = Invoke-WebRequest @params
    $parsed = $null
    if ($response.Content) { try { $parsed = $response.Content | ConvertFrom-Json } catch { $parsed = $null } }
    return @{ Status = [int]$response.StatusCode; Body = $parsed }
}

function Assert-Ok {
    param($Result, [string]$What)
    if ($Result.Status -lt 200 -or $Result.Status -ge 300) {
        $msg = if ($Result.Body.error.message) { $Result.Body.error.message } else { "HTTP $($Result.Status)" }
        throw "$What failed: $msg"
    }
}

function New-Label {
    param([string]$Text)
    return @{
        '@odata.type'   = 'Microsoft.Dynamics.CRM.Label'
        LocalizedLabels = @(@{ '@odata.type' = 'Microsoft.Dynamics.CRM.LocalizedLabel'; Label = $Text; LanguageCode = 1033 })
    }
}

function Write-Would { param([string]$Text) Write-Host "  WOULD: $Text" -ForegroundColor Yellow }

function New-StringAttr { param($Name, $Max, $Label) @{ '@odata.type' = 'Microsoft.Dynamics.CRM.StringAttributeMetadata'; SchemaName = $Name; RequiredLevel = @{ Value = 'None' }; MaxLength = $Max; DisplayName = New-Label $Label; Description = New-Label "Perf column $Name" } }

Write-Host ''
Write-Host "Perf DK M8 tables on $EnvironmentUrl" -ForegroundColor Cyan
if ($DryRun) { Write-Host 'MODE: DRY RUN (read-only GET calls; no write call is made)' -ForegroundColor Yellow }
Write-Host 'THROWAWAY tables, DEFAULT solution only (no solution header). Remove with Remove-PerfDkTables.ps1.' -ForegroundColor DarkYellow

$script:Token = Get-DataverseToken

foreach ($t in $Tables) {
    $table = $t.Name
    Write-Host "`n$table ($($t.Type))" -ForegroundColor Cyan
    $existing = Invoke-Dv "EntityDefinitions(LogicalName='$table')?`$select=MetadataId,TableType,OwnershipType"
    if ($existing.Status -ne 200 -and $existing.Status -ne 404) { Assert-Ok $existing "Reading $table" }
    $exists = ($existing.Status -eq 200)

    if ($exists) {
        Write-Host "  already present (type $($existing.Body.TableType), ownership $($existing.Body.OwnershipType)); nothing to change." -ForegroundColor Gray
    }
    elseif ($DryRun) {
        Write-Would "create $($t.Type) table $table (user-owned, primary name sprk_name text 200, no solution header)"
    }
    else {
        # Same property order as Microsoft's elastic sample (TableType straight after SchemaName).
        $entity = [ordered]@{
            '@odata.type'         = 'Microsoft.Dynamics.CRM.EntityMetadata'
            SchemaName            = $table
            TableType             = $t.Type
            DisplayName           = New-Label $t.Label
            DisplayCollectionName = New-Label "$($t.Label)s"
            Description           = New-Label 'THROWAWAY table for the docketing perf harness (task 016, M8). Not product schema. Dropped when the measurement is done.'
            OwnershipType         = 'UserOwned'
            IsActivity            = $false
            HasNotes              = $false
            HasActivities         = $false
            Attributes            = @(@{
                    '@odata.type' = 'Microsoft.Dynamics.CRM.StringAttributeMetadata'
                    SchemaName    = 'sprk_name'
                    RequiredLevel = @{ Value = 'ApplicationRequired' }
                    MaxLength     = 200
                    DisplayName   = New-Label 'Name'
                    Description   = New-Label 'Primary name (carries the run tag).'
                    IsPrimaryName = $true
                })
        }
        Assert-Ok (Invoke-Dv 'EntityDefinitions' 'POST' $entity) "Creating $table"
        $script:Wrote++
        Write-Host "  created $table" -ForegroundColor Green
        $exists = $true
        # The definition must be readable before a column can be added (an elastic table is provisioned after the create returns).
        $deadline = (Get-Date).AddMinutes(3)
        while ((Invoke-Dv "EntityDefinitions(LogicalName='$table')?`$select=LogicalName").Status -ne 200) {
            if ((Get-Date) -ge $deadline) { throw "$table was created but its definition is not readable after 3 minutes." }
            Start-Sleep -Seconds 3
        }
        # Dataverse can ignore TableType without an error, which would make the comparison Standard against Standard.
        $actual = (Invoke-Dv "EntityDefinitions(LogicalName='$table')?`$select=TableType").Body.TableType
        if ($actual -ne $t.Type) { throw "$table was created as '$actual', not '$($t.Type)'. Stop: the two tables would not differ." }
    }

    $attributes = @(
        (New-StringAttr 'sprk_runkey' 100 'Run Key'),
        (New-StringAttr 'sprk_assetkey' 100 'Asset Key'),
        (New-StringAttr 'sprk_itemkey' 200 'Item Key'),
        @{ '@odata.type' = 'Microsoft.Dynamics.CRM.IntegerAttributeMetadata'; SchemaName = 'sprk_channel'; RequiredLevel = @{ Value = 'None' }; Format = 'None'; MinValue = 0; MaxValue = 1000000; DisplayName = New-Label 'Channel'; Description = New-Label 'Perf column sprk_channel' },
        @{ '@odata.type' = 'Microsoft.Dynamics.CRM.IntegerAttributeMetadata'; SchemaName = 'sprk_status'; RequiredLevel = @{ Value = 'None' }; Format = 'None'; MinValue = 0; MaxValue = 1000000; DisplayName = New-Label 'Status'; Description = New-Label 'Perf column sprk_status' },
        @{ '@odata.type' = 'Microsoft.Dynamics.CRM.DateTimeAttributeMetadata'; SchemaName = 'sprk_deliveredon'; RequiredLevel = @{ Value = 'None' }; Format = 'DateAndTime'; DateTimeBehavior = @{ Value = 'UserLocal' }; DisplayName = New-Label 'Delivered On'; Description = New-Label 'Perf column sprk_deliveredon' },
        @{ '@odata.type' = 'Microsoft.Dynamics.CRM.MemoAttributeMetadata'; SchemaName = 'sprk_payload'; RequiredLevel = @{ Value = 'None' }; MaxLength = 2000; DisplayName = New-Label 'Payload'; Description = New-Label 'Perf column sprk_payload' }
    )
    foreach ($attr in $attributes) {
        $name = $attr.SchemaName
        $found = $false
        if ($exists) { $found = ((Invoke-Dv "EntityDefinitions(LogicalName='$table')/Attributes(LogicalName='$name')?`$select=LogicalName").Status -eq 200) }
        if ($found) { Write-Host "  $name already present" -ForegroundColor Gray }
        elseif ($DryRun) { Write-Would "add column $name to $table" }
        else {
            # Up to 5 tries: a new table can refuse its first column with "An unexpected error occurred". A try that did land is not repeated.
            for ($try = 1; ; $try++) {
                $added = Invoke-Dv "EntityDefinitions(LogicalName='$table')/Attributes" 'POST' $attr
                if ($added.Status -ge 200 -and $added.Status -lt 300) { break }
                if ((Invoke-Dv "EntityDefinitions(LogicalName='$table')/Attributes(LogicalName='$name')?`$select=LogicalName").Status -eq 200) { break }
                if ($try -ge 5) { Assert-Ok $added "Adding column $name to $table" }
                Write-Host "  $name try $try failed: $($added.Body.error.message); waiting 10 s" -ForegroundColor Yellow
                Start-Sleep -Seconds 10
            }
            $script:Wrote++
            Write-Host "  added $name" -ForegroundColor Green
        }
    }
}

Write-Host "`nPublish" -ForegroundColor Cyan
if ($DryRun) { Write-Would 'publish customizations for both tables (only if something was written)' }
elseif ($script:Wrote -eq 0) { Write-Host '  nothing changed, not publishing.' -ForegroundColor Gray }
else {
    $xml = "<importexportxml><entities><entity>sprk_perfdk_elastic</entity><entity>sprk_perfdk_standard</entity></entities></importexportxml>"
    $publish = Invoke-Dv 'PublishXml' 'POST' @{ ParameterXml = $xml }
    if ($publish.Status -ge 200 -and $publish.Status -lt 300) { Write-Host '  published' -ForegroundColor Green }
    else { Write-Host "  publish returned HTTP $($publish.Status); the tables are usually usable anyway (re-run to verify)" -ForegroundColor Yellow }
}

Write-Host ''
if ($DryRun) { Write-Host 'DRY RUN complete: nothing was written.' -ForegroundColor Cyan }
else { Write-Host "Done. Writes made: $script:Wrote (0 means everything was already present)." -ForegroundColor Green }
exit 0
