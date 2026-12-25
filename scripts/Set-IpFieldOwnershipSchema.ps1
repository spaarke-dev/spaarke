<#
.SYNOPSIS
    Adds the record of the family's values (sprk_familyvalues) to sprk_ipright, so a later family update can tell which of the
    right's fields were changed on the right. It also still declares sprk_localfields, which no code reads or writes any more
    (DEF-31). DRY RUN by default; -Apply writes; -Verify checks (read-only, exit 0 / 1).

.DESCRIPTION
    spaarke-ip-module-r1 task 035 (FR-13, FR-20; design 5.6 and 8 "Copied fields declare ownership"). Additive and idempotent:
    check-then-create; a second -Apply reports each column as skipped and writes nothing (no publish either). Never deletes,
    renames or changes an existing column. A column that exists with another shape stops the script with exit 2 (escalation);
    nothing further is changed.

    Columns added to sprk_ipright (SpaarkeMaster unless -SolutionUniqueName says otherwise):
      sprk_familyvalues  Text 4000, optional,  One short entry per column that a field-mapping rule of the family fills: a
                         NOT audited           fingerprint of the value the family gave it last (IpFamilyValues has the format).
                                               The BFF, as the application, is the only reader and writer; the column is on no
                                               form or view.
      sprk_localfields   Text 4000, optional   Retired (DEF-31): kept here and in the solution until a separate step removes it.

    ONE column rather than one flag per copied field: the right has about sixty columns, a flag each would be sixty columns and
    a schema change for every field added to a mapping. A party row (inventor link, ownership) already carries its own flag,
    sprk_inheritedfromfamily (task 014); nothing changes there.

    The Dataverse plumbing is the shared scripts/ebilling/EbillingSchema.psm1; this script only declares the column. The
    unpacked SpaarkeMaster source sync and the solution version bump are task 046. DEPLOY ORDER: the column ships to each
    environment BEFORE the BFF build that reads it (the BFF reads it on every push to a right and writes it after a create, a push
    and a repair from the family); run -Verify per environment.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Default: $env:DATAVERSE_URL, else the dev environment.

.PARAMETER SolutionUniqueName
    Unmanaged solution the column is added to (header MSCRM.SolutionUniqueName). Default SpaarkeMaster.

.PARAMETER Apply
    Create each column that is missing, publish, then run the checks. NEEDS THE OWNER'S OK IN CHAT (a live schema write).

.PARAMETER Verify
    Read-only check of both columns (type, length, optional, and auditing off for sprk_familyvalues) and their solution membership.

.EXAMPLE
    pwsh scripts/Set-IpFieldOwnershipSchema.ps1               # dry run
    pwsh scripts/Set-IpFieldOwnershipSchema.ps1 -Apply
    pwsh scripts/Set-IpFieldOwnershipSchema.ps1 -Verify

.NOTES
    OPERATOR-RUN. Auth: the operator's own `az login` (System Administrator in the environment). No secrets.
    Exit codes: 0 = done / nothing to do / dry run / VERIFY PASS; 1 = VERIFY FAIL or an error; 2 = escalation (a conflicting
    existing item; nothing further changed).
#>

using module .\ebilling\EbillingSchema.psm1

[CmdletBinding()]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string]$SolutionUniqueName = 'SpaarkeMaster',
    [switch]$Apply,
    [switch]$Verify
)

$ErrorActionPreference = 'Stop'
if ($Apply -and $Verify) { throw '-Apply and -Verify are separate modes; pass at most one.' }
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$DryRun = -not $Apply
$Table = 'sprk_ipright'
$MaxLength = 4000
$Columns = @(
    @{ Name = 'sprk_familyvalues'; Schema = 'sprk_FamilyValues'; Display = 'Family Values'; Audited = $false
        Description = 'Maintained by Spaarke: a record of the values the family gave this right, so a later update from the family can tell ' +
        'which fields were changed here. Not readable text. Do not edit.' }
    @{ Name = 'sprk_localfields'; Schema = 'sprk_LocalFields'; Display = 'Local Fields'; Audited = $null   # retired; its audit setting is not checked
        Description = 'Maintained by Spaarke: the fields of this right that were edited here and so no longer follow the family or parent ' +
        '(comma-separated). Blank: every copied field is inherited. Do not edit.' }
)

$ModeText = if ($Apply) { 'APPLY' } elseif ($Verify) { 'VERIFY (read-only)' } else { 'DRY RUN (read-only; pass -Apply to write)' }
Write-Host ''
Write-Host "Set-IpFieldOwnershipSchema  -  $ModeText" -ForegroundColor White
Write-Host "Environment: $EnvironmentUrl   Table: $Table   Solution: $SolutionUniqueName"

$State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun:$DryRun -Entity $Table -UnqualifiedTallies

function Read-Checks {
    # Read-only: each column is present, Text, its length, optional, not audited where that is asked, and ships in the solution.
    $bad = [System.Collections.Generic.List[string]]::new()
    $ent = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')?`$select=MetadataId,LogicalName" -Retries 2
    if (-not $ent) { $bad.Add("$Table does not exist"); return , $bad }

    $found = @()
    foreach ($spec in $Columns) {
        $column = $spec.Name
        $a = Get-Attr $Table $column 'LogicalName,AttributeType,MetadataId,RequiredLevel,IsAuditEnabled'
        if (-not $a) { $bad.Add("$column is missing"); Write-Host "  MISSING  $column" -ForegroundColor Yellow; continue }
        if ("$($a.AttributeType)" -ne 'String') { $bad.Add("$column is $($a.AttributeType), expected String"); continue }
        $before = $bad.Count
        $s = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$column')/Microsoft.Dynamics.CRM.StringAttributeMetadata?`$select=MaxLength"
        if (-not $s -or [int]$s.MaxLength -ne $MaxLength) { $bad.Add("$column max length is $($s.MaxLength), expected $MaxLength") }
        if ("$($a.RequiredLevel.Value)" -ne 'None') { $bad.Add("$column is required ($($a.RequiredLevel.Value)), expected optional") }
        # Only an explicit "false" passes: an answer without the setting is not "off".
        if ($spec.Audited -eq $false -and $a.IsAuditEnabled.Value -isnot [bool]) { $bad.Add("$column auditing could not be read") }
        elseif ($spec.Audited -eq $false -and $a.IsAuditEnabled.Value) { $bad.Add("$column is audited, expected auditing off") }
        if ($bad.Count -eq $before) { Write-Host "  OK       $column (String $MaxLength, optional$(if ($spec.Audited -eq $false) { ', not audited' }))" -ForegroundColor Green }
        $found += $a
    }

    . (Join-Path $PSScriptRoot 'common/DataverseSolutionMembership.ps1')
    $api = "$EnvironmentUrl/api/data/v9.2"
    $headers = @{ Authorization = "Bearer $(Get-DataverseToken)"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'; Consistency = 'Strong' }
    $sol = Invoke-RestMethod -Uri "$api/solutions?`$select=solutionid&`$filter=uniquename eq '$SolutionUniqueName'" -Headers $headers
    if (@($sol.value).Count -eq 0) { $bad.Add("solution $SolutionUniqueName not found"); return , $bad }
    $membership = Get-DvSolutionMembership -Api $api -Headers $headers -SolutionId $sol.value[0].solutionid
    foreach ($a in $found) {
        if (-not (Test-DvInSolution -Membership $membership -ComponentId $a.MetadataId -TableMetadataId $ent.MetadataId)) {
            $bad.Add("$($a.LogicalName) is not in $SolutionUniqueName"); Write-Host "  FAIL     $($a.LogicalName) not in $SolutionUniqueName" -ForegroundColor Red
        }
        else { Write-Host "  OK       $($a.LogicalName) ships in $SolutionUniqueName" -ForegroundColor Green }
    }
    return , $bad
}

try {
    if (-not (Get-DvOrNull "EntityDefinitions(LogicalName='$Table')?`$select=LogicalName" -Retries 4)) { throw "$Table does not exist in $EnvironmentUrl." }

    if (-not $Verify) {
        Write-Host ''
        Write-Host '1. Columns' -ForegroundColor Cyan
        foreach ($spec in $Columns) {
            $def = New-StringDef $spec.Schema $spec.Display $spec.Description $MaxLength
            if ($null -ne $spec.Audited) { $def.IsAuditEnabled = @{ Value = $spec.Audited; CanBeChanged = $true; ManagedPropertyLogicalName = 'canmodifyauditsettings' } }
            Add-Column $spec.Name $def 'String'
        }

        Write-Host ''
        Write-Host '2. Publish' -ForegroundColor Cyan
        if ($DryRun) { Write-Host '  dry run: publish skipped' -ForegroundColor Cyan }
        elseif (($State.Created.Count + $State.Changed.Count) -eq 0) { Write-Host '  nothing changed - no publish' -ForegroundColor Yellow }
        else {
            Invoke-Dv -Path 'PublishXml' -Method POST -Body @{ ParameterXml = "<importexportxml><entities><entity>$Table</entity></entities></importexportxml>" } | Out-Null
            Write-Host '  customizations published' -ForegroundColor Green
        }
    }

    if ($Apply -or $Verify) {
        Write-Host ''
        Write-Host 'Checks' -ForegroundColor Cyan
        $bad = Read-Checks
        if ($bad.Count -gt 0) {
            Write-Host ''
            Write-Host "FAIL ($($bad.Count)):" -ForegroundColor Red
            $bad | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
            exit 1
        }
        Write-Host ''
        Write-Host "PASS: $($Columns.Name -join ' and ') are on $Table as declared and ship in $SolutionUniqueName." -ForegroundColor Green
    }
}
catch [EscalationException] {
    Write-Host ''
    Write-Host "ESCALATION - STOPPED, nothing further was changed: $($_.Exception.Message)" -ForegroundColor Red
    exit 2
}
catch {
    Write-Host ''
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    if ($Apply) { Write-Host 'Items already created stay (the script is re-runnable).' -ForegroundColor Red }
    exit 1
}

if (-not $Verify) {
    Write-Host ''
    Write-Host '================ Summary ================' -ForegroundColor Cyan
    Write-Host ("created : {0}  {1}" -f $State.Created.Count, ($State.Created -join ', '))
    Write-Host ("skipped : {0}" -f $State.Skipped.Count)
    if ($DryRun) { Write-Host 'DRY RUN: nothing was written. Re-run with -Apply.' -ForegroundColor Cyan }
}
exit 0
