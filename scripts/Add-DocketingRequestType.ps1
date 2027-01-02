#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Adds the request type 100000004 "Docketing" to the two choices that carry request types (spaarke-rules-engine-r1 task 511).
    Dry run by default; -Apply writes; -Verify checks.

.DESCRIPTION
    Both choices are local, so each gets the option of its own (Web API action InsertOptionValue), in this order:
      sprk_servicerequest.sprk_requesttype                     the type of a request
      sprk_communicationaccount.sprk_intakedefaultrequesttype  the type an email to an intake mailbox gets

    Both are read and judged before anything is written. What is done with each:
      100000004 absent and the label "Docketing" on no value  -> insert it, then publish that table only.
      100000004 present with the label "Docketing"             -> nothing is written.
      100000004 with another label, or "Docketing" on another value, or a global choice -> refuse, exit 2, nothing is changed in
                                                                  either column (an owner decision).
    The mailbox choice may be missing: scripts/Add-IntakeMailboxColumns.ps1 creates it with the options of the request type. That is
    reported and is not a gap. No other option is added, relabelled, reordered or deleted, and no row is written.

    The option alone starts nothing: the docketing harness runs only with its enabled sprk_playbookconsumer row.

    If a publish fails after an insert, the run exits 1 and a re-run finds the option and publishes nothing: publish that table by hand.

.PARAMETER EnvironmentUrl
    The Dataverse environment URL. Required: there is no default, so the target is always named.

.PARAMETER SolutionUniqueName
    Unmanaged solution the option is added to. Default SpaarkeMaster, the solution that holds both tables.

.EXAMPLE
    pwsh scripts/Add-DocketingRequestType.ps1 -EnvironmentUrl https://<org>.crm.dynamics.com            # dry run
    pwsh scripts/Add-DocketingRequestType.ps1 -EnvironmentUrl https://<org>.crm.dynamics.com -Apply
    pwsh scripts/Add-DocketingRequestType.ps1 -EnvironmentUrl https://<org>.crm.dynamics.com -Verify

.NOTES
    Running -Apply on any environment needs the owner's OK.
    Pattern: scripts/Set-IpFactsChangedJobType.ps1. Dataverse helpers: scripts/ebilling/EbillingSchema.psm1.
    Auth: the operator's own az CLI identity. No secrets.
    Exit codes: 0 = pass / done / nothing to do, 1 = a gap or an error, 2 = escalation (a conflicting existing option).
#>

using module .\ebilling\EbillingSchema.psm1

[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^https://[^/]+/?$')]
    [string]$EnvironmentUrl,
    [string]$SolutionUniqueName = 'SpaarkeMaster',
    [switch]$Apply,
    [switch]$Verify
)

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
if ($Apply -and $Verify) { throw '-Apply and -Verify are separate modes; run -Apply first, then -Verify.' }

# Must equal the docketing entry of IntakeRunJobHandler.RequestTypeTokens.
$OptionValue = 100000004
$OptionLabel = 'Docketing'
$Choices = @(
    [pscustomobject]@{ Table = 'sprk_servicerequest'; Column = 'sprk_requesttype'; MayBeMissing = $false }
    [pscustomobject]@{ Table = 'sprk_communicationaccount'; Column = 'sprk_intakedefaultrequesttype'; MayBeMissing = $true }
)

# 'insert', 'skip' or 'missing', or an EscalationException. Read only. A failed read is an error, not "no options".
function Get-Step($Choice) {
    $name = "$($Choice.Table).$($Choice.Column)"
    $pk = Get-DvOrNull "EntityDefinitions(LogicalName='$($Choice.Table)')/Attributes(LogicalName='$($Choice.Column)')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata?`$select=LogicalName&`$expand=OptionSet(`$select=Options,IsGlobal,Name)" -Retries 3
    if (-not $pk -and $Choice.MayBeMissing) { return 'missing' }
    if (-not $pk -or -not $pk.OptionSet) { throw "$name could not be read." }
    if ($pk.OptionSet.IsGlobal) { throw [EscalationException]::new("$name is bound to a global choice ($($pk.OptionSet.Name)); expected a local one.") }

    $options = @($pk.OptionSet.Options | ForEach-Object { [pscustomobject]@{ Value = [int]$_.Value; Label = [string]$_.Label.UserLocalizedLabel.Label } })
    # The label on another value is compared ignoring case; the label at the value must match exactly.
    foreach ($o in @($options | Where-Object { $_.Label -eq $OptionLabel -and $_.Value -ne $OptionValue })) {
        throw [EscalationException]::new("$name has the label '$OptionLabel' as value $($o.Value), but $OptionValue is required.")
    }
    $atValue = @($options | Where-Object { $_.Value -eq $OptionValue })
    if ($atValue.Count -eq 0) { return 'insert' }
    if ($atValue[0].Label -cne $OptionLabel) {
        throw [EscalationException]::new("$name value $OptionValue is labelled '$($atValue[0].Label)', expected '$OptionLabel'.")
    }
    return 'skip'
}

function Add-Option($Choice) {
    try {
        Invoke-Dv -Path 'InsertOptionValue' -Method POST -ExtraHeaders @{ 'MSCRM.SolutionUniqueName' = $SolutionUniqueName } -Body @{
            EntityLogicalName = $Choice.Table; AttributeLogicalName = $Choice.Column; Value = $OptionValue; Label = (New-Label $OptionLabel)
            SolutionUniqueName = $SolutionUniqueName
        } | Out-Null
    } catch {
        # A stale read hid an option that is already there: confirm it on a settled read.
        if (-not (Test-DuplicateRefusal $_.Exception.Message -Loose)) { throw }
        for ($i = 0; $i -lt 12; $i++) {
            if ((Get-Step $Choice) -eq 'skip') {
                Write-Host "  EXISTS   $($Choice.Column) $OptionValue '$OptionLabel' (found after the insert was refused)" -ForegroundColor Yellow
                return
            }
            Start-Sleep -Seconds 5
        }
        throw
    }
    Write-Host "  DONE     inserted $($Choice.Column) $OptionValue '$OptionLabel'" -ForegroundColor Green
    try {
        Invoke-Dv -Path 'PublishXml' -Method POST -Body @{ ParameterXml = "<importexportxml><entities><entity>$($Choice.Table)</entity></entities></importexportxml>" } | Out-Null
    } catch {
        throw "The option was inserted in $($Choice.Column), but publishing $($Choice.Table) failed ($($_.Exception.Message)). A re-run does not publish it: publish $($Choice.Table) by hand."
    }
    Write-Host "  DONE     published $($Choice.Table)" -ForegroundColor Green
}

$mode = if ($Verify) { 'VERIFY (read-only)' } elseif ($Apply) { 'APPLY' } else { 'DRY RUN (no writes)' }
Write-Host "Add-DocketingRequestType  -  $mode"
Write-Host "Environment: $EnvironmentUrl"

try {
    $null = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun:(-not $Apply) -Entity $Choices[0].Table

    $steps = @($Choices | ForEach-Object { [pscustomobject]@{ Choice = $_; Step = (Get-Step $_) } })
    $gaps = 0
    foreach ($s in $steps) {
        $name = "$($s.Choice.Table).$($s.Choice.Column)"
        switch ($s.Step) {
            'skip' { Write-Host "  EXISTS   $name $OptionValue '$OptionLabel'" -ForegroundColor Yellow }
            'missing' { Write-Host "  INFO     $name does not exist; scripts/Add-IntakeMailboxColumns.ps1 creates it with the options of the request type" }
            'insert' {
                if ($Verify) { $gaps++; Write-Host "  GAP      $name has no option $OptionValue '$OptionLabel'" -ForegroundColor Red }
                elseif ($Apply) { Add-Option $s.Choice }
                else { Write-Host "  WOULD    insert $name $OptionValue '$OptionLabel', then publish $($s.Choice.Table) only" -ForegroundColor Cyan }
            }
        }
    }
    if ($gaps -gt 0) { Write-Host "FAIL: $gaps gap(s)." -ForegroundColor Red; exit 1 }
    if ($Verify) { Write-Host "PASS: every existing request type choice has $OptionValue '$OptionLabel'." -ForegroundColor Green }
}
catch [EscalationException] {
    Write-Host "ESCALATION - owner decision needed, this option was not changed: $($_.Exception.Message)" -ForegroundColor Red
    exit 2
}
catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
if (-not $Apply -and -not $Verify) { Write-Host 'Dry run: nothing was written. -Apply writes.' }
exit 0
