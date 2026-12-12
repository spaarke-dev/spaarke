<#
.SYNOPSIS
    Rules Engine R1 task 700 prerequisite (task 401, ProcessingJobType.RulesEvaluation = 9) - adds the option 9 "Rules evaluation" to
    the sprk_jobtype choice of sprk_processingjob. -PlanOnly / -WhatIf read the environment and report, -Apply writes, -Verify checks.

.DESCRIPTION
    WRITTEN ONLY IN TASK 700 PREPARATION; NEVER RUN BY IT. The live apply is task 700 step 5, with the owner's go.

    sprk_jobtype is a LOCAL choice on sprk_processingjob (option set new_sprk_processingjob_sprk_jobtype, not a global one), so the
    option is inserted with the Web API action InsertOptionValue on (sprk_processingjob, sprk_jobtype). A global choice would be an
    escalation (exit 2): the script does not guess how to change a shared option set.

    Options on DEV today (observed 2026-12-09): 0 Document Save, 1 Email Save, 2 Share Links, 3 Quick Create, 4 Profile Summary,
    5 Indexing, 6 Deep Analysis, 7 Intake run, 8 Onboarding stage. Value 8 belongs to spaarke-data-onboarding-r1: this script never
    inserts, relabels or reuses it, and does not read its presence as a requirement. Value 9 is the one value this task takes; it
    must equal ProcessingJobType.RulesEvaluation in src/server/api/Sprk.Bff.Api/Models/ProcessingJob.cs.

    What each mode does with the options it reads:
      9 absent and the label "Rules evaluation" on no value   -> insert 9 "Rules evaluation" (the only write), then publish.
      9 present with the label "Rules evaluation"               -> nothing is written, nothing is published, exit 0.
      9 present with ANOTHER label                              -> refuse, exit 2, nothing changed (an owner decision).
      the label "Rules evaluation" present on ANOTHER value     -> refuse, exit 2, nothing changed (an owner decision).

    Nothing is ever deleted, relabelled or reordered, and no row is written. The existing sprk_processingjob rows are not touched.

    Publish is entity-scoped (PublishXml for sprk_processingjob only, never the tenant-wide publish) and runs only after an insert.
    If that publish fails after the insert succeeded, the run exits 1 and a re-run writes and publishes nothing (the option is
    already there): publish sprk_processingjob by hand in that case (the entity-scoped publish in the maker, or the scoped publish
    helper scripts/lib/Publish-SolutionComponents.ps1).

    ADR-002: no plugin, business rule, calculated or rollup column, or flow. No form or view is changed.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Defaults to $env:DATAVERSE_URL, else the dev environment.

.PARAMETER SolutionUniqueName
    Unmanaged solution the option is added to (header MSCRM.SolutionUniqueName and the action's SolutionUniqueName). Default
    SpaarkeMaster, the solution that holds sprk_processingjob.

.PARAMETER Apply
    Write: insert the option when it is missing, then publish sprk_processingjob.

.PARAMETER Verify
    Read-only check with a pass / fail exit code; names the gap. Cannot be combined with another mode.

.PARAMETER PlanOnly
    Prints the plan, then READS the environment (metadata GETs only; it needs `az login`) and reports whether -Apply would insert,
    skip or refuse. Writes and publishes nothing. Cannot be combined with another mode. -WhatIf is the same read-only run.

.EXAMPLE
    pwsh scripts/rules/Deploy-RulesProcessingJobType.ps1 -PlanOnly
    pwsh scripts/rules/Deploy-RulesProcessingJobType.ps1 -Apply
    pwsh scripts/rules/Deploy-RulesProcessingJobType.ps1 -Verify

.NOTES
    Project: spaarke-rules-engine-r1, task 700 (prerequisite of step 5; blocker B1/B2 in notes/task-700-dev-apply-plan.md).
    Dataverse helpers: scripts/ebilling/EbillingSchema.psm1 (shared; do not copy them).
    Pattern: scripts/rules/Deploy-RulesEventSchema.ps1 (option insert, modes, exit codes) and
    scripts/Add-ProcessingJobIntakeRunColumns.ps1 (Add-IntakeRunJobType, the value / label conflict checks).
    Auth: the operator's own az CLI identity. No secrets.
    Exit codes: 0 = pass / done / nothing to do, 1 = a gap or an error, 2 = escalation (a conflicting existing option).
#>

using module ..\ebilling\EbillingSchema.psm1

[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string]$SolutionUniqueName = 'SpaarkeMaster',
    [switch]$Apply,
    [switch]$Verify,
    [switch]$PlanOnly
)

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$DryRun = [bool]$WhatIfPreference
$modes = @(@($DryRun, [bool]$Apply, [bool]$Verify, [bool]$PlanOnly) | Where-Object { $_ })
if ($modes.Count -eq 0) { throw 'Choose a mode: -PlanOnly (read and report, no writes), -Apply (write) or -Verify (check).' }
if ($modes.Count -gt 1) { throw '-PlanOnly (or -WhatIf), -Apply and -Verify are separate modes: choose one.' }
# -PlanOnly and -WhatIf are the same read-only run.
$ReadOnlyRun = $PlanOnly -or $DryRun

# -- Constants ----------------------------------------------------------------------------------------------------------------
$Table = 'sprk_processingjob'
$Column = 'sprk_jobtype'
# Must equal ProcessingJobType.RulesEvaluation (src/server/api/Sprk.Bff.Api/Models/ProcessingJob.cs).
$RulesValue = 9
$RulesLabel = 'Rules evaluation'
# Value 8 is spaarke-data-onboarding-r1's "Onboarding stage". Never inserted, relabelled or reused here; present or absent is accepted.
$OnboardingValue = 8
$Tag = "$Column=$RulesValue"

# The plan, with no connection at all. Pure.
function Write-Plan {
    Write-Host "Plan for ${Table}.${Column} (a local choice)" -ForegroundColor Cyan
    Write-Host ("   1. option {0}.{1}: add {2} = '{3}' (InsertOptionValue); value {4} (onboarding's 'Onboarding stage') is never defined, relabelled or reused here" -f $Table, $Column, $RulesValue, $RulesLabel, $OnboardingValue)
    Write-Host "   2. conflicts refuse with exit 2 and change nothing: value $RulesValue under another label, or the label '$RulesLabel' under another value."
    Write-Host "   Publish: PublishXml for $Table only, after an insert (nothing is published when the option already exists)."
}

# The options of sprk_processingjob.sprk_jobtype as the metadata read gives them, as an array. Read only. A global choice is an
# escalation (expected local). A failed read is an error, not "no options": the unary comma keeps an empty array from vanishing.
function Get-JobTypeOptions {
    $pk = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata?`$select=LogicalName&`$expand=OptionSet(`$select=Options,IsGlobal,Name)" -Retries 3
    if (-not $pk -or -not $pk.OptionSet) { throw "$Table.$Column options could not be read (the metadata read returned nothing), so they were not compared with the plan. Nothing was written; re-run when the metadata is readable." }
    if ($pk.OptionSet.IsGlobal) { throw [EscalationException]::new("$Table.$Column is bound to a GLOBAL choice ($($pk.OptionSet.Name)); expected a local choice. Owner decision needed.") }
    return , @($pk.OptionSet.Options | Sort-Object Value | ForEach-Object {
            [pscustomobject]@{ Value = [int]$_.Value; Label = [string]$_.Label.UserLocalizedLabel.Label }
        })
}

# Pure. What the step does given the options read: 'insert', 'skip', or throws an EscalationException (nothing is written then).
# Value 8 is ignored on purpose (onboarding's): whatever it is, this step neither requires nor touches it. The label on ANOTHER value
# is compared ignoring case (a second "rules evaluation" under any casing is a duplicate); the label AT 9 must match exactly.
function Get-OptionStep($Options) {
    foreach ($o in @($Options | Where-Object { $_.Label -eq $RulesLabel })) {
        if ($o.Value -ne $RulesValue) {
            throw [EscalationException]::new("$Table.$Column already has the label '$RulesLabel' as value $($o.Value), but this task needs $RulesValue. Owner decision needed; no second option was created.")
        }
    }
    $atValue = @($Options | Where-Object { $_.Value -eq $RulesValue })
    if ($atValue.Count -gt 0) {
        if ($atValue[0].Label -cne $RulesLabel) {
            throw [EscalationException]::new("$Table.$Column value $RulesValue is labelled '$($atValue[0].Label)', expected '$RulesLabel'. Owner decision needed; the value was not changed.")
        }
        return 'skip'
    }
    return 'insert'
}

# Insert the option when missing. Read-only runs only report. Returns nothing; tallies into $script:Created / $script:Skipped.
function Add-RulesEvaluationOption {
    $have = Get-JobTypeOptions
    Write-Host ("  current options: {0}" -f (($have | ForEach-Object { "$($_.Value)=$($_.Label)" }) -join ', '))
    $step = Get-OptionStep $have
    if ($step -eq 'skip') {
        $script:Skipped.Add($Tag)
        Write-Host "  skipped  $Column $RulesValue $RulesLabel (exists)" -ForegroundColor Yellow
        return
    }
    if ($ReadOnlyRun) {
        $script:Created.Add($Tag)
        Write-Host "  WOULD INSERT $Column option $RulesValue $RulesLabel" -ForegroundColor Cyan
        return
    }
    try {
        Invoke-Dv -Path 'InsertOptionValue' -Method POST -ExtraHeaders @{ 'MSCRM.SolutionUniqueName' = $SolutionUniqueName } -Body @{
            EntityLogicalName = $Table; AttributeLogicalName = $Column; Value = $RulesValue; Label = (New-Label $RulesLabel)
            SolutionUniqueName = $SolutionUniqueName
        } | Out-Null
    } catch {
        # A stale read hid an option that is already there: the refusal is authoritative, confirm it on a settled read.
        if (-not (Test-DuplicateRefusal $_.Exception.Message -Loose)) { throw }
        $found = $null
        for ($i = 0; $i -lt 12 -and -not $found; $i++) {
            $found = Get-JobTypeOptions | Where-Object { $_.Value -eq $RulesValue -and $_.Label -ceq $RulesLabel }
            if (-not $found) { Start-Sleep -Seconds 5 }
        }
        if (-not $found) { throw }
        $script:Skipped.Add($Tag)
        Write-Host "  skipped  $Column $RulesValue $RulesLabel (exists, found via create refusal)" -ForegroundColor Yellow
        return
    }
    $script:Created.Add($Tag)
    $script:Inserted = $true
    Write-Host "  INSERTED $Column option $RulesValue $RulesLabel" -ForegroundColor Green
}

# Every way the environment differs from the plan; empty when it matches. Read only.
function Get-SchemaGaps {
    $gaps = [System.Collections.Generic.List[string]]::new()
    $options = Get-JobTypeOptions
    try {
        if ((Get-OptionStep $options) -eq 'insert') { $gaps.Add("$Table.$Column has no option $RulesValue '$RulesLabel'") }
    } catch [EscalationException] {
        $gaps.Add($_.Exception.Message)
    }
    return , $gaps
}

# -- Run ----------------------------------------------------------------------------------------------------------------------
Write-Host ""
Write-Host "Rules Engine R1 task 700 - job type option on $Table" -ForegroundColor Cyan

if ($Verify) {
    Write-Host ("Environment: {0}   Mode: VERIFY (read only)" -f $EnvironmentUrl)
    Write-Host ""
    try {
        $null = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName 'none' -DryRun -Entity $Table
        if (-not (Get-DvOrNull "EntityDefinitions(LogicalName='$Table')?`$select=LogicalName" -Retries 4)) { throw "$Table does not exist in $EnvironmentUrl." }
        $gaps = Get-SchemaGaps
    } catch {
        Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
        exit 1
    }
    if ($gaps.Count -eq 0) {
        Write-Host "PASS: $Table.$Column has option $RulesValue '$RulesLabel'." -ForegroundColor Green
        exit 0
    }
    Write-Host "GAPS:" -ForegroundColor Red
    foreach ($g in $gaps) { Write-Host "  $g" -ForegroundColor Red }
    exit 1
}

Write-Host ("Environment: {0}   Solution: {1}   Mode: {2}" -f $EnvironmentUrl, $SolutionUniqueName, $(if ($PlanOnly) { 'PLAN ONLY (read only, no writes)' } elseif ($DryRun) { 'WHATIF (read only, no writes)' } else { 'APPLY' }))
Write-Host ""
if ($ReadOnlyRun) {
    Write-Plan
    Write-Host ""
}

try {
    $State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun:$ReadOnlyRun -Entity $Table
    $script:Created = $State.Created
    $script:Changed = $State.Changed
    $script:Skipped = $State.Skipped
    $script:Inserted = $false

    if (-not (Get-DvOrNull "EntityDefinitions(LogicalName='$Table')?`$select=LogicalName" -Retries 4)) { throw "$Table does not exist in $EnvironmentUrl." }

    Write-Host "1. $Table.$Column option $RulesValue = $RulesLabel (value $OnboardingValue is onboarding's: not touched)" -ForegroundColor Cyan
    Add-RulesEvaluationOption

    Write-Host "2. Publish" -ForegroundColor Cyan
    if ($ReadOnlyRun) {
        Write-Host "  read-only run: publish skipped" -ForegroundColor Cyan
    } elseif (-not $script:Inserted) {
        Write-Host "  nothing inserted: nothing to publish" -ForegroundColor Yellow
    } else {
        # Entity-scoped (never the tenant-wide publish).
        try {
            Invoke-Dv -Path 'PublishXml' -Method POST -Body @{
                ParameterXml = "<importexportxml><entities><entity>$Table</entity></entities></importexportxml>"
            } | Out-Null
        } catch {
            throw "The option $RulesValue '$RulesLabel' was inserted, but publishing $Table failed ($($_.Exception.Message)). A re-run will find the option and publish nothing: publish $Table by hand (entity-scoped)."
        }
        Write-Host "  published $Table" -ForegroundColor Green
    }
}
catch [EscalationException] {
    Write-Host ""
    Write-Host "ESCALATION - STOPPED, nothing was changed: $($_.Exception.Message)" -ForegroundColor Red
    exit 2
}
catch {
    Write-Host ""
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "Nothing further was written (the script is re-runnable)." -ForegroundColor Red
    exit 1
}

Write-Host ""
Write-Host "================ Summary ================" -ForegroundColor Cyan
Write-Host ("created : {0}  {1}" -f $script:Created.Count, ($script:Created -join ', '))
Write-Host ("changed : {0}  {1}" -f $script:Changed.Count, ($script:Changed -join ', '))
Write-Host ("skipped : {0}" -f $script:Skipped.Count)
if ($ReadOnlyRun) { Write-Host "Read-only run: nothing was written." -ForegroundColor Cyan }
exit 0
