#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Adds the option 10 "IP facts changed" to the sprk_jobtype choice of sprk_processingjob (ProcessingJobType.IpFactsChanged = 10).
    Dry run by default; -Apply writes; -Verify checks.

.DESCRIPTION
    A change of an IP right's filing date, parent or filing type is recorded in a sprk_processingjob row of this job type
    (docs/data-model/sprk_processingjob.md). An environment needs the option BEFORE the first BFF build that writes such rows
    runs in it: without the option the change is refused.

    sprk_jobtype is a LOCAL choice (option set new_sprk_processingjob_sprk_jobtype), so the option is inserted with the Web API
    action InsertOptionValue. A global choice is an escalation (exit 2).

    What each mode does with the options it reads:
      10 absent and the label "IP facts changed" on no value  -> insert 10 "IP facts changed" (the only write), then publish.
      10 present with the label "IP facts changed"             -> nothing is written, nothing is published, exit 0.
      10 present with ANOTHER label                            -> refuse, exit 2, nothing changed (an owner decision).
      the label "IP facts changed" present on ANOTHER value    -> refuse, exit 2, nothing changed (an owner decision).

    The other options are never inserted, relabelled, reordered or deleted, and a missing one is not a gap here. No row is written.
    Publish is entity-scoped (sprk_processingjob only) and runs only after an insert. If it fails after the insert, the run exits 1
    and a re-run finds the option and publishes nothing: publish sprk_processingjob by hand in that case.

    -Verify also checks that sprk_jobtype ships in the solution (scripts/common/DataverseSolutionMembership.ps1), and what the rows
    of this type require, read only:
      - exactly one business unit has the configured name, and exactly one non-default Owner team of the configured name is in it;
      - no user is homed in that business unit, except application users;
      - one of the team's roles holds Read on sprk_processingjob (scripts/Set-SecureRecordOwnerRolePrivileges.ps1 gives it).

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Default: $env:DATAVERSE_URL, else the dev environment. Another environment needs the owner's OK.

.PARAMETER SolutionUniqueName
    Unmanaged solution the option is added to. Default SpaarkeMaster, the solution that holds sprk_processingjob.

.PARAMETER BusinessUnitName
    The value of the BFF setting SecureRecord:BusinessUnitName in the environment. Default: the BFF's own default. Used by -Verify.

.PARAMETER OwnerTeamName
    The value of the BFF setting SecureRecord:OwnerTeamName in the environment. Default: the BFF's own default. Used by -Verify.

.EXAMPLE
    pwsh scripts/Set-IpFactsChangedJobType.ps1            # dry run
    pwsh scripts/Set-IpFactsChangedJobType.ps1 -Apply
    pwsh scripts/Set-IpFactsChangedJobType.ps1 -Verify

.NOTES
    Pattern: scripts/rules/Deploy-RulesProcessingJobType.ps1. Dataverse helpers: scripts/ebilling/EbillingSchema.psm1.
    ADR-002: no plugin, business rule, calculated or rollup column, or flow. No form or view is changed.
    Auth: the operator's own az CLI identity. No secrets.
    Exit codes: 0 = pass / done / nothing to do, 1 = a gap or an error, 2 = escalation (a conflicting existing option).
#>

using module .\ebilling\EbillingSchema.psm1

[CmdletBinding()]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string]$SolutionUniqueName = 'SpaarkeMaster',
    [string]$BusinessUnitName = 'Secure Record',
    [string]$OwnerTeamName = 'Secure Record Owners',
    [switch]$Apply,
    [switch]$Verify
)

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
if ($Apply -and $Verify) { throw '-Apply and -Verify are separate modes; run -Apply first, then -Verify.' }

$Table = 'sprk_processingjob'
$Column = 'sprk_jobtype'
# Must equal ProcessingJobType.IpFactsChanged (src/server/api/Sprk.Bff.Api/Models/ProcessingJob.cs).
$OptionValue = 10
$OptionLabel = 'IP facts changed'

# The options of the choice, sorted. Read only. A failed read is an error, not "no options".
function Get-JobTypeOptions {
    $pk = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata?`$select=LogicalName&`$expand=OptionSet(`$select=Options,IsGlobal,Name)" -Retries 3
    if (-not $pk -or -not $pk.OptionSet) { throw "$Table.$Column options could not be read. Nothing was written; re-run when the metadata is readable." }
    if ($pk.OptionSet.IsGlobal) { throw [EscalationException]::new("$Table.$Column is bound to a GLOBAL choice ($($pk.OptionSet.Name)); expected a local choice. Owner decision needed.") }
    return , @($pk.OptionSet.Options | Sort-Object Value | ForEach-Object {
            [pscustomobject]@{ Value = [int]$_.Value; Label = [string]$_.Label.UserLocalizedLabel.Label }
        })
}

# Pure: 'insert', 'skip', or an EscalationException. The label on ANOTHER value is compared ignoring case (a second one under any
# casing is a duplicate); the label AT the value must match exactly.
function Get-OptionStep($Options) {
    foreach ($o in @($Options | Where-Object { $_.Label -eq $OptionLabel -and $_.Value -ne $OptionValue })) {
        throw [EscalationException]::new("$Table.$Column already has the label '$OptionLabel' as value $($o.Value), but $OptionValue is required. Owner decision needed; no second option was created.")
    }
    $atValue = @($Options | Where-Object { $_.Value -eq $OptionValue })
    if ($atValue.Count -eq 0) { return 'insert' }
    if ($atValue[0].Label -cne $OptionLabel) {
        throw [EscalationException]::new("$Table.$Column value $OptionValue is labelled '$($atValue[0].Label)', expected '$OptionLabel'. Owner decision needed; the value was not changed.")
    }
    return 'skip'
}

# $true when this run inserted the option.
function Add-Option {
    $have = Get-JobTypeOptions
    Write-Host ("  current options: {0}" -f (($have | ForEach-Object { "$($_.Value)=$($_.Label)" }) -join ', '))
    if ((Get-OptionStep $have) -eq 'skip') {
        Write-Host "  EXISTS   $Column $OptionValue '$OptionLabel'" -ForegroundColor Yellow
        return $false
    }
    if (-not $Apply) {
        Write-Host "  WOULD    insert $Column $OptionValue '$OptionLabel', then publish $Table only" -ForegroundColor Cyan
        return $false
    }
    try {
        Invoke-Dv -Path 'InsertOptionValue' -Method POST -ExtraHeaders @{ 'MSCRM.SolutionUniqueName' = $SolutionUniqueName } -Body @{
            EntityLogicalName = $Table; AttributeLogicalName = $Column; Value = $OptionValue; Label = (New-Label $OptionLabel)
            SolutionUniqueName = $SolutionUniqueName
        } | Out-Null
    } catch {
        # A stale read hid an option that is already there: confirm it on a settled read.
        if (-not (Test-DuplicateRefusal $_.Exception.Message -Loose)) { throw }
        for ($i = 0; $i -lt 12; $i++) {
            if ((Get-OptionStep (Get-JobTypeOptions)) -eq 'skip') {
                Write-Host "  EXISTS   $Column $OptionValue '$OptionLabel' (found after the insert was refused)" -ForegroundColor Yellow
                return $false
            }
            Start-Sleep -Seconds 5
        }
        throw
    }
    Write-Host "  DONE     inserted $Column $OptionValue '$OptionLabel'" -ForegroundColor Green
    return $true
}

# What the rows of this type require of the environment beside the option. Read only; one line per gap.
function Get-OwnerGaps {
    $unitName = $BusinessUnitName.Replace("'", "''")
    $units = @((Invoke-Dv "businessunits?`$select=businessunitid&`$filter=name eq '$unitName'&`$top=2").value)
    if ($units.Count -ne 1) { return , @("expected exactly one business unit named '$BusinessUnitName', found $(if ($units.Count -gt 1) { 'more than one' } else { 'none' })") }
    $unitId = $units[0].businessunitid

    $gaps = [System.Collections.Generic.List[string]]::new()
    # An application user has an applicationid; any other user counts, enabled or disabled.
    $people = @((Invoke-Dv "systemusers?`$select=systemuserid&`$filter=_businessunitid_value eq $unitId and applicationid eq null&`$top=5").value)
    if ($people.Count -gt 0) { $gaps.Add("$($people.Count)$(if ($people.Count -eq 5) { ' or more' }) user(s) who are not application users are homed in '$BusinessUnitName'; none is allowed") }

    $teamName = $OwnerTeamName.Replace("'", "''")
    $teams = @((Invoke-Dv "teams?`$select=teamid&`$filter=_businessunitid_value eq $unitId and name eq '$teamName' and teamtype eq 0 and isdefault eq false&`$top=2").value)
    if ($teams.Count -ne 1) {
        $gaps.Add("expected exactly one non-default Owner team named '$OwnerTeamName' in '$BusinessUnitName', found $(if ($teams.Count -gt 1) { 'more than one' } else { 'none' })")
        return , $gaps.ToArray()
    }

    $read = @((Invoke-Dv "EntityDefinitions(LogicalName='$Table')/Privileges").value | Where-Object { $_.PrivilegeType -eq 'Read' })
    if ($read.Count -ne 1) { throw "The Read privilege of $Table could not be read from its metadata." }
    $held = $false
    foreach ($role in @((Invoke-Dv "teams($($teams[0].teamid))/teamroles_association?`$select=roleid").value)) {
        $privileges = @((Invoke-Dv "RetrieveRolePrivilegesRole(RoleId=@p)?@p=$($role.roleid)").RolePrivileges)
        if (@($privileges | Where-Object { [string]$_.PrivilegeId -eq [string]$read[0].PrivilegeId }).Count -gt 0) { $held = $true; break }
    }
    if (-not $held) { $gaps.Add("no role of '$OwnerTeamName' holds $($read[0].Name), so the team can't own $Table rows: run scripts/Set-SecureRecordOwnerRolePrivileges.ps1") }
    return , $gaps.ToArray()
}

# The choice is a column of the table: it is in the solution by its own row, or with its table. Read only; one line per gap.
function Get-SolutionGaps {
    . (Join-Path $PSScriptRoot 'common/DataverseSolutionMembership.ps1')
    $tableId = (Invoke-Dv "EntityDefinitions(LogicalName='$Table')?`$select=MetadataId").MetadataId
    $columnId = (Invoke-Dv "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')?`$select=MetadataId").MetadataId
    if (-not $tableId -or -not $columnId) { throw "The ids of $Table and $Column could not be read from their metadata." }
    $solutionName = $SolutionUniqueName.Replace("'", "''")
    $solutions = @((Invoke-Dv "solutions?`$select=solutionid&`$filter=uniquename eq '$solutionName'").value)
    if ($solutions.Count -ne 1) { return , @("solution '$SolutionUniqueName' not found") }
    $headers = @{ Authorization = "Bearer $(Get-DataverseToken)"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0' }
    $membership = Get-DvSolutionMembership -Api "$EnvironmentUrl/api/data/v9.2" -Headers $headers -SolutionId $solutions[0].solutionid
    if (Test-DvInSolution -Membership $membership -ComponentId $columnId -TableMetadataId $tableId) { return , @() }
    return , @("$Table.$Column is not in solution '$SolutionUniqueName'")
}

$mode = if ($Verify) { 'VERIFY (read-only)' } elseif ($Apply) { 'APPLY' } else { 'DRY RUN (no writes)' }
Write-Host "Set-IpFactsChangedJobType  -  $mode"
Write-Host "Environment: $EnvironmentUrl   Choice: $Table.$Column"

try {
    $null = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun:(-not $Apply) -Entity $Table
    if (-not (Get-DvOrNull "EntityDefinitions(LogicalName='$Table')?`$select=LogicalName" -Retries 4)) { throw "$Table does not exist in $EnvironmentUrl." }

    if ($Verify) {
        $gaps = [System.Collections.Generic.List[string]]::new()
        try { if ((Get-OptionStep (Get-JobTypeOptions)) -eq 'insert') { $gaps.Add("$Table.$Column has no option $OptionValue '$OptionLabel'") } }
        catch [EscalationException] { $gaps.Add($_.Exception.Message) }
        foreach ($g in (Get-SolutionGaps)) { $gaps.Add($g) }
        foreach ($g in (Get-OwnerGaps)) { $gaps.Add($g) }
        foreach ($g in $gaps) { Write-Host "  GAP      $g" -ForegroundColor Red }
        if ($gaps.Count -gt 0) { Write-Host "FAIL: $($gaps.Count) gap(s)." -ForegroundColor Red; exit 1 }
        Write-Host "PASS: option $OptionValue '$OptionLabel' in '$SolutionUniqueName', one owner team in '$BusinessUnitName', no person homed there, and the team can own $Table." -ForegroundColor Green
        exit 0
    }

    if (Add-Option) {
        try {
            Invoke-Dv -Path 'PublishXml' -Method POST -Body @{ ParameterXml = "<importexportxml><entities><entity>$Table</entity></entities></importexportxml>" } | Out-Null
        } catch {
            throw "The option $OptionValue '$OptionLabel' was inserted, but publishing $Table failed ($($_.Exception.Message)). A re-run publishes nothing: publish $Table by hand (entity-scoped)."
        }
        Write-Host "  DONE     published $Table" -ForegroundColor Green
    }
}
catch [EscalationException] {
    Write-Host "ESCALATION - nothing was changed: $($_.Exception.Message)" -ForegroundColor Red
    exit 2
}
catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
if (-not $Apply) { Write-Host 'Dry run: nothing was written. -Apply writes.' }
exit 0
