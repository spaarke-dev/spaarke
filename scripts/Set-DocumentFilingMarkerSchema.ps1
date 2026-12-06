#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Adds the email-document filing retry marker sprk_communication.sprk_documentfilingunfinishedon (DateTime, not required,
    time zone independent) on an environment that does NOT take it from the SpaarkeMaster import
    (spaarkeai-word-add-in-r1 task 154). Dry run by default; -Apply writes; -Verify checks. Idempotent.

.DESCRIPTION
    The marker is written by the BFF (EmailDocumentFilingMirror) when a communication's email documents could not all be
    re-filed with it after a re-file; only the alignment pass (task 158) clears it. While it is set the BFF hides that
    communication's email documents from every external caller, so it is an access-model column. WITHOUT THE COLUMN the
    external document narrowing's read of the communication (it selects the marker) throws: external callers lose every
    communication-linked document, and the BFF's marker write fails CRITICAL. Every environment that runs a BFF build
    containing task 154 therefore needs it first.

    WHERE IT COMES FROM
      customer stamp  SpaarkeMaster 1.3.7.0 or later creates it (Entity.xml, secured, with both BFF-managed profiles' rows).
                      NEVER run this script on a stamp: it would add an UNMANAGED column under the managed import.
      dev             unmanaged and never imports SpaarkeMaster: THIS script creates the column.
    The script therefore REFUSES a dry run or -Apply on an environment where the SpaarkeMaster solution is installed MANAGED
    (the same ADR-027 rule as scripts/Set-RecordNumberingSchema.ps1: no direct customisation of a managed component).
    -Verify is read-only and always allowed.

    The script provisions, in order:
      (a) COLUMN    on sprk_communication: DateTime, format DateAndTime, behaviour TimeZoneIndependent, not required, display
                    name "Document Filing Unfinished On". An existing column with another format, behaviour or requirement
                    level is REPORTED as a FAIL and never rewritten (a DateTime behaviour cannot be changed in place).
      (b) SOLUTION  the column is in -SolutionUniqueName (default SpaarkeCore).
      (c) PUBLISH   sprk_communication.

    NOT done here, by design: field-level security and the field-security profiles. This script never secures the column,
    never adds or removes a member of a profile and never writes a field-permission row. scripts/Set-ThreadFlagFieldSecurity.ps1
    owns the lock and the profiles' membership (it refuses until this column exists).

    LIVE ORDER (the owner's go for each environment, dev only): THIS SCRIPT (-Apply, then -Verify) ->
    scripts/Set-ThreadFlagFieldSecurity.ps1 (-Apply, then -Verify) -> the BFF build that writes the marker.

.PARAMETER EnvironmentUrl
    e.g. https://spaarkedev1.crm.dynamics.com

.PARAMETER SolutionUniqueName
    The unmanaged solution that carries the column. Default SpaarkeCore.

.PARAMETER Apply
    Write mode. Without it the script never writes.

.PARAMETER Verify
    Read-only check with a pass/fail exit code (1 names each gap). Cannot be combined with -Apply.

.EXAMPLE
    .\Set-DocumentFilingMarkerSchema.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com
    Dry run: the column's present / missing / wrong state; zero writes.

.EXAMPLE
    .\Set-DocumentFilingMarkerSchema.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -Apply

.EXAMPLE
    .\Set-DocumentFilingMarkerSchema.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -Verify

.NOTES
    spaarkeai-word-add-in-r1 task 154. Modelled on scripts/Set-PrivateContextSchema.ps1. Auth: the operator's own az CLI
    identity. No secrets.
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$EnvironmentUrl,
    [string]$SolutionUniqueName = 'SpaarkeCore',
    [switch]$Apply,
    [switch]$Verify
)

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
if ($Apply -and $Verify) { throw '-Apply and -Verify are separate modes; run -Apply first, then -Verify.' }
$Api = "$EnvironmentUrl/api/data/v9.2"

# ── Constants ───────────────────────────────────────────────────────────────────────────────────────────────
$Table = 'sprk_communication'
$Column = 'sprk_documentfilingunfinishedon'
$SchemaName = 'sprk_DocumentFilingUnfinishedOn'
$Display = 'Document Filing Unfinished On'
$Description = "Retry marker: when the BFF could not re-file all of this email's documents to its filing after the email was re-filed (UTC, time zone independent). Set by the BFF only; cleared only by the alignment pass once a read-back shows the documents aligned. Empty on every other message. spaarkeai-word-add-in-r1 task 154."
$ManagedSolutionName = 'SpaarkeMaster'

# ── Auth + helpers ──────────────────────────────────────────────────────────────────────────────────────────
$token = az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv 2>$null
if (-not $token) { throw "No Dataverse token for $EnvironmentUrl. Run 'az login' and retry." }
$headers = @{
    Authorization      = "Bearer $token"
    Accept             = 'application/json'
    'OData-MaxVersion' = '4.0'
    'OData-Version'    = '4.0'
    'Content-Type'     = 'application/json; charset=utf-8'
}
function Invoke-DvGet([string]$Path) { Invoke-RestMethod -Uri "$Api/$Path" -Headers $headers -Method Get }
function Invoke-DvWrite([string]$Method, [string]$Path, $Body, [hashtable]$Extra = @{}) {
    $h = $headers.Clone(); foreach ($k in $Extra.Keys) { $h[$k] = $Extra[$k] }
    $json = if ($null -eq $Body) { $null } else { $Body | ConvertTo-Json -Depth 20 -Compress }
    Invoke-RestMethod -Uri "$Api/$Path" -Headers $h -Method $Method -Body $json
}
function Try-DvGet([string]$Path) { try { Invoke-DvGet $Path } catch { $null } }
# Metadata writes propagate asynchronously: poll a read until it answers, or give up loudly.
function Wait-DvRead([string]$Path, [string]$What, [int]$Attempts = 12, [int]$DelaySeconds = 10) {
    for ($i = 1; $i -le $Attempts; $i++) {
        $r = Try-DvGet $Path
        if ($r) { return $r }
        Write-Host "    waiting for $What to become readable ($i/$Attempts)..."
        Start-Sleep -Seconds $DelaySeconds
    }
    throw "$What was created but is still not readable after $($Attempts * $DelaySeconds)s; re-run the script (it is idempotent)."
}
function New-Label([string]$Text) {
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.Label'; LocalizedLabels = @(@{ '@odata.type' = 'Microsoft.Dynamics.CRM.LocalizedLabel'; Label = $Text; LanguageCode = 1033 }) }
}

$IsDryRun = -not $Apply.IsPresent
. (Join-Path $PSScriptRoot 'common/DataverseSolutionMembership.ps1')
$gaps = [System.Collections.Generic.List[string]]::new()
function Report([string]$State, [string]$What) {
    $color = switch ($State) { 'OK' { 'Green' } 'MISSING' { 'Yellow' } 'WOULD' { 'Cyan' } 'DONE' { 'Green' } 'INFO' { 'Gray' } default { 'Red' } }
    Write-Host ("  {0,-8} {1}" -f $State, $What) -ForegroundColor $color
    if ($State -in 'MISSING', 'FAIL') { $gaps.Add($What) }
}

$org = (Invoke-DvGet 'organizations?$select=name').value[0].name
Write-Host "Environment : $EnvironmentUrl (org '$org')"
Write-Host ("Mode        : {0}" -f $(if ($Verify) { 'VERIFY (read-only)' } elseif ($IsDryRun) { 'DRY RUN (no writes)' } else { 'APPLY' }))
Write-Host "Solution    : $SolutionUniqueName"

# ── GUARD: never on an environment that imports SpaarkeMaster managed ──────────────────────────────────────────
# A stamp gets the column from SpaarkeMaster 1.3.7.0 or later. Creating it here would add an UNMANAGED column under the
# managed import (ADR-027). Read-only -Verify is allowed anywhere.
$managedMaster = @((Invoke-DvGet "solutions?`$select=uniquename,ismanaged,version&`$filter=uniquename eq '$ManagedSolutionName' and ismanaged eq true").value) | Select-Object -First 1
if ($managedMaster) {
    if ($Verify) { Report 'INFO' "the managed $ManagedSolutionName $($managedMaster.version) is installed here: the column comes from its import (1.3.7.0 or later); this script only checks it" }
    else {
        Write-Host "`nREFUSED: the managed $ManagedSolutionName $($managedMaster.version) solution is installed on $EnvironmentUrl. The column comes from the SpaarkeMaster 1.3.7.0 or later import; creating it here would add an unmanaged column under the managed import (ADR-027). Import SpaarkeMaster 1.3.7.0 or later, then run scripts/Set-ThreadFlagFieldSecurity.ps1. Nothing was written." -ForegroundColor Red
        exit 1
    }
}

$attrPath = "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.DateTimeAttributeMetadata?`$select=LogicalName,SchemaName,Format,DateTimeBehavior,RequiredLevel,MetadataId"

# ── (a) COLUMN ──────────────────────────────────────────────────────────────────────────────────────────────
Write-Host "`n(a) $Table.$Column"
$attr = Try-DvGet $attrPath
if ($attr) {
    $faults = [System.Collections.Generic.List[string]]::new()
    if ($attr.Format -ne 'DateAndTime') { $faults.Add("format is $($attr.Format), expected DateAndTime") }
    if ($attr.DateTimeBehavior.Value -ne 'TimeZoneIndependent') { $faults.Add("behaviour is $($attr.DateTimeBehavior.Value), expected TimeZoneIndependent") }
    if ($attr.RequiredLevel.Value -ne 'None') { $faults.Add("required level is $($attr.RequiredLevel.Value), expected None") }
    if ($faults.Count -eq 0) { Report 'OK' "$Table.$Column (DateTime, DateAndTime, TimeZoneIndependent, not required)" }
    else { Report 'FAIL' "$Table.$Column exists but $($faults -join '; '); a DateTime column's behaviour cannot be changed in place, resolve it by hand" }
}
elseif ($Verify) { Report 'MISSING' "$Table.$Column" }
elseif ($IsDryRun) { Report 'WOULD' "create $Table.$Column (DateTime, DateAndTime, TimeZoneIndependent, not required)" }
else {
    Invoke-DvWrite POST "EntityDefinitions(LogicalName='$Table')/Attributes" @{
        '@odata.type'    = 'Microsoft.Dynamics.CRM.DateTimeAttributeMetadata'
        SchemaName       = $SchemaName
        DisplayName      = (New-Label $Display)
        Description      = (New-Label $Description)
        RequiredLevel    = @{ Value = 'None' }
        Format           = 'DateAndTime'
        DateTimeBehavior = @{ Value = 'TimeZoneIndependent' }
    } @{ 'MSCRM.SolutionUniqueName' = $SolutionUniqueName } | Out-Null
    Report 'DONE' "created $Table.$Column"
    $attr = Wait-DvRead $attrPath "$Table.$Column metadata"
    $set = (Invoke-DvGet "EntityDefinitions(LogicalName='$Table')?`$select=EntitySetName").EntitySetName
    Wait-DvRead "$set`?`$select=$Column&`$top=1" "$Table.$Column in data queries" | Out-Null
}

# ── (b) SOLUTION ────────────────────────────────────────────────────────────────────────────────────────────
Write-Host "`n(b) Solution component"
$solution = @((Invoke-DvGet "solutions?`$select=solutionid,uniquename&`$filter=uniquename eq '$SolutionUniqueName'").value) | Select-Object -First 1
if (-not $solution) { Report 'FAIL' "solution '$SolutionUniqueName' not found" }
elseif (-not $attr) { Report $(if ($Verify) { 'MISSING' } else { 'WOULD' }) "add $Table.$Column to $SolutionUniqueName (after it exists)" }
else {
    $tableId = (Invoke-DvGet "EntityDefinitions(LogicalName='$Table')?`$select=MetadataId").MetadataId
    $membership = Get-DvSolutionMembership -Api $Api -Headers $headers -SolutionId $solution.solutionid
    $how = Test-DvInSolution -Membership $membership -ComponentId $attr.MetadataId -TableMetadataId $tableId
    if ($how -eq 'Direct') { Report 'OK' "$Table.$Column in $SolutionUniqueName" }
    elseif ($how -eq 'ViaTable') { Report 'OK' "$Table.$Column in $SolutionUniqueName (its table includes subcomponents)" }
    elseif ($Verify) { Report 'MISSING' "$Table.$Column in $SolutionUniqueName" }
    elseif ($IsDryRun) { Report 'WOULD' "add $Table.$Column to $SolutionUniqueName" }
    else {
        Invoke-DvWrite POST 'AddSolutionComponent' @{ ComponentId = $attr.MetadataId; ComponentType = 2; SolutionUniqueName = $SolutionUniqueName; AddRequiredComponents = $false } | Out-Null
        Report 'DONE' "added $Table.$Column to $SolutionUniqueName"
    }
}

# ── (c) PUBLISH ─────────────────────────────────────────────────────────────────────────────────────────────
if ($Apply) {
    Invoke-DvWrite POST 'PublishXml' @{ ParameterXml = "<importexportxml><entities><entity>$Table</entity></entities></importexportxml>" } | Out-Null
    Write-Host "`nPublished $Table." -ForegroundColor Green
}

if ($Verify -or $Apply) {
    if ($gaps.Count -eq 0) {
        Write-Host "`n$(if ($Verify) { 'VERIFY' } else { 'APPLY' }) PASS: $Table carries $Column. Next: scripts/Set-ThreadFlagFieldSecurity.ps1 locks it." -ForegroundColor Green
        exit 0
    }
    Write-Host "`n$(if ($Verify) { 'VERIFY' } else { 'APPLY' }) FAIL ($($gaps.Count)):" -ForegroundColor Red
    $gaps | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
    exit 1
}
if ($gaps.Count -gt 0) {
    Write-Host "`nDRY RUN found $($gaps.Count) problem(s) -Apply cannot fix; nothing was written:" -ForegroundColor Red
    $gaps | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
    exit 1
}
Write-Host "`nDRY RUN complete; nothing was written. Re-run with -Apply." -ForegroundColor Cyan
