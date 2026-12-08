<#
.SYNOPSIS
    Creates the TEMPORARY Dataverse table sprk_onboardingspike and its alternate key for the throughput spike.

.DESCRIPTION
    THROWAWAY (spaarke-data-onboarding-r1 task 003). Not product schema. The table is created OUTSIDE any
    Spaarke solution (no MSCRM.SolutionUniqueName header), so no solution export carries it, and it is removed
    by Remove-ThroughputSpikeTable.ps1 when the spike is done.

    Shape (Create-BackgroundJobEntity.ps1 pattern):
      sprk_onboardingspike (user-owned)
        sprk_name           primary name, text 200
        sprk_sourcesystem   text 50
        sprk_sourceid       text 100
        sprk_sourceetag     text 100
        sprk_sourceasof     date and time
        sprk_event          text 250
        sprk_notes          memo 2000
        sprk_eventon        date and time
        sprk_count          whole number
        sprk_status         choice (local, 1..4)
        sprk_parentspike    self-lookup (delete: remove link)
      Alternate key sprk_onboardingspike_sourcekey on sprk_sourcesystem + sprk_sourceid.

    The key is created on the EMPTY table, then the script waits until EntityKeyIndexStatus is Active and prints how
    long that took (FR-13: keys are Active before any load).

    Idempotent: a second live run reports each item as already present and changes nothing (and does not publish).
    -DryRun makes read-only GET calls to see what exists, prints WOULD lines for every write, and writes nothing.

    LIVE USE NEEDS THE OWNER'S OK for each environment. Authentication: Azure CLI token (az login). No secret.

.PARAMETER EnvironmentUrl
    Dataverse environment URL, for example https://<org>.crm.dynamics.com. No default: the script never guesses an environment.

.PARAMETER DryRun
    Read-only preview. Prints WOULD lines; makes no write call.

.PARAMETER KeyTimeoutMinutes
    How long to wait for the key index to become Active (default 30; an empty table normally takes seconds).

.EXAMPLE
    ./New-ThroughputSpikeTable.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -DryRun

.EXAMPLE
    ./New-ThroughputSpikeTable.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$EnvironmentUrl,

    [Parameter(Mandatory = $false)]
    [switch]$DryRun,

    [Parameter(Mandatory = $false)]
    [int]$KeyTimeoutMinutes = 30
)

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$Table = 'sprk_onboardingspike'
$KeyName = 'sprk_onboardingspike_sourcekey'
$RelationshipName = 'sprk_onboardingspike_parentspike'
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
    $headers = @{
        Authorization    = "Bearer $script:Token"
        'OData-MaxVersion' = '4.0'
        'OData-Version'  = '4.0'
        Accept           = 'application/json'
    }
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

Write-Host ''
Write-Host "Throughput spike table: $Table on $EnvironmentUrl" -ForegroundColor Cyan
if ($DryRun) { Write-Host 'MODE: DRY RUN (read-only GET calls; no write call is made)' -ForegroundColor Yellow }
Write-Host 'THROWAWAY table, outside any Spaarke solution. Remove with Remove-ThroughputSpikeTable.ps1.' -ForegroundColor DarkYellow

$script:Token = Get-DataverseToken

# ---- Step 1: table ---------------------------------------------------------------------------
Write-Host "`nStep 1: table" -ForegroundColor Cyan
$existing = Invoke-Dv "EntityDefinitions(LogicalName='$Table')?`$select=MetadataId,OwnershipType"
$tableExists = ($existing.Status -eq 200)
if ($existing.Status -ne 200 -and $existing.Status -ne 404) { Assert-Ok $existing "Reading the table definition" }
if ($tableExists) {
    Write-Host "  $Table already present (ownership $($existing.Body.OwnershipType)); nothing to change." -ForegroundColor Gray
}
elseif ($DryRun) {
    Write-Would "create table $Table (user-owned, primary name sprk_name text 200, no solution header)"
}
else {
    $entity = @{
        '@odata.type'         = 'Microsoft.Dynamics.CRM.EntityMetadata'
        SchemaName            = $Table
        DisplayName           = New-Label 'Onboarding Throughput Spike'
        DisplayCollectionName = New-Label 'Onboarding Throughput Spikes'
        Description           = New-Label 'THROWAWAY table for the spaarke-data-onboarding-r1 throughput spike (task 003). Not product schema. Deleted when the spike is done.'
        OwnershipType         = 'UserOwned'
        IsActivity            = $false
        HasNotes              = $false
        HasActivities         = $false
        PrimaryNameAttribute  = 'sprk_name'
        Attributes            = @(@{
                '@odata.type'   = 'Microsoft.Dynamics.CRM.StringAttributeMetadata'
                SchemaName      = 'sprk_name'
                RequiredLevel   = @{ Value = 'ApplicationRequired' }
                MaxLength       = 200
                DisplayName     = New-Label 'Name'
                Description     = New-Label 'Primary name of the spike row.'
                IsPrimaryName   = $true
            })
    }
    Assert-Ok (Invoke-Dv 'EntityDefinitions' 'POST' $entity) "Creating $Table"
    $script:Wrote++
    Write-Host "  created $Table" -ForegroundColor Green
    $tableExists = $true
}

# ---- Step 2: columns -------------------------------------------------------------------------
Write-Host "`nStep 2: columns" -ForegroundColor Cyan
function New-StringAttr { param($Name, $Max, $Label) @{ '@odata.type' = 'Microsoft.Dynamics.CRM.StringAttributeMetadata'; SchemaName = $Name; RequiredLevel = @{ Value = 'None' }; MaxLength = $Max; DisplayName = New-Label $Label; Description = New-Label "Spike column $Name" } }
function New-DateAttr { param($Name, $Label) @{ '@odata.type' = 'Microsoft.Dynamics.CRM.DateTimeAttributeMetadata'; SchemaName = $Name; RequiredLevel = @{ Value = 'None' }; Format = 'DateAndTime'; DateTimeBehavior = @{ Value = 'UserLocal' }; DisplayName = New-Label $Label; Description = New-Label "Spike column $Name" } }

$attributes = @(
    (New-StringAttr 'sprk_sourcesystem' 50 'Source System'),
    (New-StringAttr 'sprk_sourceid' 100 'Source Id'),
    (New-StringAttr 'sprk_sourceetag' 100 'Source ETag'),
    (New-DateAttr 'sprk_sourceasof' 'Source As Of'),
    (New-StringAttr 'sprk_event' 250 'Event'),
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.MemoAttributeMetadata'; SchemaName = 'sprk_notes'; RequiredLevel = @{ Value = 'None' }; MaxLength = 2000; DisplayName = New-Label 'Notes'; Description = New-Label 'Spike column sprk_notes' },
    (New-DateAttr 'sprk_eventon' 'Event On'),
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.IntegerAttributeMetadata'; SchemaName = 'sprk_count'; RequiredLevel = @{ Value = 'None' }; Format = 'None'; MinValue = 0; MaxValue = 1000000; DisplayName = New-Label 'Count'; Description = New-Label 'Spike column sprk_count' },
    @{
        '@odata.type' = 'Microsoft.Dynamics.CRM.PicklistAttributeMetadata'; SchemaName = 'sprk_status'; RequiredLevel = @{ Value = 'None' }
        DisplayName = New-Label 'Status'; Description = New-Label 'Spike column sprk_status'
        OptionSet = @{
            '@odata.type' = 'Microsoft.Dynamics.CRM.OptionSetMetadata'; OptionSetType = 'Picklist'; IsGlobal = $false
            Options = @(1..4 | ForEach-Object { @{ Value = $_; Label = New-Label "Status $_" } })
        }
    }
)
foreach ($attr in $attributes) {
    $name = $attr.SchemaName
    $found = $false
    if ($tableExists) { $found = ((Invoke-Dv "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$name')?`$select=LogicalName").Status -eq 200) }
    if ($found) { Write-Host "  $name already present" -ForegroundColor Gray }
    elseif ($DryRun) { Write-Would "add column $name" }
    else {
        Assert-Ok (Invoke-Dv "EntityDefinitions(LogicalName='$Table')/Attributes" 'POST' $attr) "Adding column $name"
        $script:Wrote++
        Write-Host "  added $name" -ForegroundColor Green
    }
}

# ---- Step 3: self-lookup ---------------------------------------------------------------------
Write-Host "`nStep 3: self-lookup sprk_parentspike" -ForegroundColor Cyan
$relFound = $false
if ($tableExists) { $relFound = ((Invoke-Dv "RelationshipDefinitions(SchemaName='$RelationshipName')?`$select=SchemaName").Status -eq 200) }
if ($relFound) { Write-Host "  $RelationshipName already present" -ForegroundColor Gray }
elseif ($DryRun) { Write-Would "create self-referencing 1:N relationship $RelationshipName (lookup sprk_parentspike, delete: remove link)" }
else {
    $rel = @{
        '@odata.type'        = 'Microsoft.Dynamics.CRM.OneToManyRelationshipMetadata'
        SchemaName           = $RelationshipName
        ReferencedEntity     = $Table
        ReferencedAttribute  = 'sprk_onboardingspikeid'
        ReferencingEntity    = $Table
        CascadeConfiguration = @{ Assign = 'NoCascade'; Delete = 'RemoveLink'; Merge = 'NoCascade'; Reparent = 'NoCascade'; Share = 'NoCascade'; Unshare = 'NoCascade'; RollupView = 'NoCascade' }
        Lookup               = @{
            '@odata.type' = 'Microsoft.Dynamics.CRM.LookupAttributeMetadata'
            AttributeType = 'Lookup'
            AttributeTypeName = @{ Value = 'LookupType' }
            SchemaName    = 'sprk_parentspike'
            RequiredLevel = @{ Value = 'None' }
            DisplayName   = New-Label 'Parent Spike'
            Description   = New-Label 'Self-lookup used to measure parent binding by alternate key versus by id.'
        }
    }
    Assert-Ok (Invoke-Dv 'RelationshipDefinitions' 'POST' $rel) "Creating relationship $RelationshipName"
    $script:Wrote++
    Write-Host "  created $RelationshipName" -ForegroundColor Green
}

# ---- Step 4: alternate key on the EMPTY table, then wait for Active --------------------------
Write-Host "`nStep 4: alternate key $KeyName" -ForegroundColor Cyan
function Get-KeyStatus {
    $r = Invoke-Dv "EntityDefinitions(LogicalName='$Table')/Keys?`$select=SchemaName,EntityKeyIndexStatus&`$filter=SchemaName eq '$KeyName'"
    if ($r.Status -ne 200) { return $null }
    return ($r.Body.value | Select-Object -First 1)
}
$key = $null
if ($tableExists) { $key = Get-KeyStatus }
if ($key) { Write-Host "  $KeyName already present, index status $($key.EntityKeyIndexStatus)" -ForegroundColor Gray }
elseif ($DryRun) { Write-Would "create alternate key $KeyName on (sprk_sourcesystem, sprk_sourceid), then wait up to $KeyTimeoutMinutes min for index status Active and print the elapsed time" }
else {
    $rowCheck = Invoke-Dv "$($Table)s?`$top=1&`$select=sprk_onboardingspikeid"
    if ($rowCheck.Status -eq 200 -and @($rowCheck.Body.value).Count -gt 0) {
        Write-Host '  NOTE: the table already holds rows, so this is not the empty-table key build time.' -ForegroundColor Yellow
    }
    $keyDef = @{
        '@odata.type'  = 'Microsoft.Dynamics.CRM.EntityKeyMetadata'
        SchemaName     = $KeyName
        DisplayName    = New-Label 'Source Key'
        KeyAttributes  = @('sprk_sourcesystem', 'sprk_sourceid')
    }
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    Assert-Ok (Invoke-Dv "EntityDefinitions(LogicalName='$Table')/Keys" 'POST' $keyDef) "Creating key $KeyName"
    $script:Wrote++
    Write-Host '  key created; waiting for the index to become Active...' -ForegroundColor Gray
    $deadline = (Get-Date).AddMinutes($KeyTimeoutMinutes)
    $status = $null
    do {
        Start-Sleep -Seconds 3
        $status = (Get-KeyStatus).EntityKeyIndexStatus
        if ($status -eq 'Failed') { throw "Key $KeyName index status is Failed. Fix the cause, then call ReactivateEntityKey (Learn define-alternate-keys-entity)." }
    } while ($status -ne 'Active' -and (Get-Date) -lt $deadline)
    $clock.Stop()
    if ($status -ne 'Active') { throw "Key $KeyName is still $status after $KeyTimeoutMinutes minutes." }
    Write-Host ("  key index Active after {0:N1} s (empty table)" -f $clock.Elapsed.TotalSeconds) -ForegroundColor Green
    Write-Host ("KEY-BUILD-SECONDS={0:N1}" -f $clock.Elapsed.TotalSeconds)
}
if ($key -and $key.EntityKeyIndexStatus -ne 'Active') {
    throw "Key $KeyName exists but its index status is $($key.EntityKeyIndexStatus), not Active. Do not load until it is Active."
}

# ---- Step 5: publish (only when something was written) ----------------------------------------
Write-Host "`nStep 5: publish" -ForegroundColor Cyan
if ($DryRun) { Write-Would "publish customizations for $Table (only if something was written)" }
elseif ($script:Wrote -eq 0) { Write-Host '  nothing changed, not publishing.' -ForegroundColor Gray }
else {
    $publish = Invoke-Dv 'PublishXml' 'POST' @{ ParameterXml = "<importexportxml><entities><entity>$Table</entity></entities></importexportxml>" }
    if ($publish.Status -ge 200 -and $publish.Status -lt 300) { Write-Host '  published' -ForegroundColor Green }
    else { Write-Host "  publish returned HTTP $($publish.Status); the table is usually usable anyway (re-run to verify)" -ForegroundColor Yellow }
}

Write-Host ''
if ($DryRun) { Write-Host 'DRY RUN complete: nothing was written.' -ForegroundColor Cyan }
else { Write-Host "Done. Writes made: $script:Wrote (0 means everything was already present)." -ForegroundColor Green }
exit 0
