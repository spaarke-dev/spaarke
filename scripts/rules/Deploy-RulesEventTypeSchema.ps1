<#
.SYNOPSIS
    Rules Engine R1 task 301 (FR-06, FR-15) - adds the catalog identity columns to sprk_eventtype_ref: the Action type / Task type
    granularity, the catalog class, the completion-outcome set and the sync bookkeeping. -PlanOnly lists the plan with no connection,
    -WhatIf is a read-only dry run against the environment, -Apply writes, -Verify checks.

.DESCRIPTION
    WRITTEN ONLY IN TASK 301; NEVER RUN BY IT. The live apply is task 700, with the owner's go. It must run BEFORE the first release
    import that reaches the catalog sync (task 702): the sync reads and writes these columns, so a BFF with the sync against an
    environment without them fails the sync (the release stays applied; post the same bundle again after this script has run).

    Idempotent, additive Dataverse Web API metadata script. Every item is check-then-create; a second -Apply run reports every item
    as skipped and creates nothing. Nothing is ever deleted, renamed, retyped or relabelled, and no row is written (no backfill: the
    hand-maintained rows read blank on every new column, which means "not catalog-managed").

    Columns added to sprk_eventtype_ref (all optional, none field-secured; the catalog sync, Services/Rules/Catalog, is the only writer):

      sprk_catalogkind         choice     Action type (100000000) / Task type (100000001). Blank on a hand-maintained row. The two kinds
                                          are separate code namespaces (catalog loader check CM-6): the sync keys a row by (kind, code).
      sprk_catalogclass        text 50    The catalog's own class of the type: an Action type's kind (office, filing, milestone, ...)
                                          or a Task type's category (response, fee, renewal, ...). Text, not a choice, so a new catalog
                                          category needs no schema change.
      sprk_completionoutcomes  multiline  JSON array of {"outcome", "completionAction"?} in catalog order: the outcomes a Task type can
                                          be closed with and the Action each records (design 6.7, FR-07). Blank on an Action type.
      sprk_cataloglabel        text 850   The catalog's default label as last synced. The sync overwrites sprk_name with a changed
                                          catalog label only while sprk_name still equals this, so a label a firm renamed is never
                                          overwritten (design 6.7: labels are firm-renamable).
      sprk_catalogreleaseid    text 100   The release whose catalog last created or changed the row (not stamped by a release that
                                          changed nothing).
      sprk_catalogremovedin    text 100   The release that dropped the code from the catalog. Blank while the code is listed. The sync
                                          deactivates the row when it sets this and reactivates it when the code returns; a row an
                                          administrator deactivated by hand has it blank and is never reactivated by the sync.

    sprk_eventtypecode (text 100) and sprk_name (text 850) already exist and hold the catalog code and label. The longest code in the
    committed release is 100 characters, so the existing 100 limit is exactly enough and is not widened here.

    CONFLICTS (exit 2, nothing further changed): a same-name column of another type, or sprk_catalogkind with other options.

    Publish is entity-scoped (PublishXml for sprk_eventtype_ref only, never the tenant-wide publish). Every -Apply run publishes, also
    when nothing was created, so a first run whose publish did not finish is healed by a re-run.

    ADR-002: no plugin, business rule, calculated or rollup column, or flow. No form or view is changed: new columns are not placed on
    any form or view, so nothing existing can break. NOTE for the owner (task 301 notes): once the sync has run, every ACTIVE row of
    sprk_eventtype_ref is offered by the event type pickers and by the external creatable event-type list.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Defaults to $env:DATAVERSE_URL, else the dev environment.

.PARAMETER SolutionUniqueName
    Unmanaged solution the created components are added to (header MSCRM.SolutionUniqueName). Default SpaarkeMaster, the solution
    that holds sprk_eventtype_ref.

.PARAMETER Apply
    Write: create the columns, then publish sprk_eventtype_ref.

.PARAMETER Verify
    Read-only check with a pass / fail exit code; names every gap. Cannot be combined with another mode.

.PARAMETER PlanOnly
    Prints the full plan (every column with its type) and exits 0. Makes NO connection: no token, no request. Cannot be combined with
    another mode.

.EXAMPLE
    pwsh scripts/rules/Deploy-RulesEventTypeSchema.ps1 -PlanOnly
    pwsh scripts/rules/Deploy-RulesEventTypeSchema.ps1 -WhatIf
    pwsh scripts/rules/Deploy-RulesEventTypeSchema.ps1 -Apply
    pwsh scripts/rules/Deploy-RulesEventTypeSchema.ps1 -Verify

.NOTES
    Project: spaarke-rules-engine-r1, task 301. Dataverse helpers: scripts/ebilling/EbillingSchema.psm1 (shared; do not copy them).
    Pattern: scripts/rules/Deploy-RulesEventSchema.ps1 (task 300; modes, choice checks, verify).
    Auth: the operator's own az CLI identity. No secrets.
    Exit codes: 0 = pass / done, 1 = a gap or an error, 2 = escalation (a conflicting existing item).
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
if ($modes.Count -eq 0) { throw 'Choose a mode: -PlanOnly (list, no connection), -WhatIf (read-only dry run), -Apply (write) or -Verify (check).' }
if ($modes.Count -gt 1) { throw '-PlanOnly, -WhatIf, -Apply and -Verify are separate modes: choose one.' }

# -- Constants ----------------------------------------------------------------------------------------------------------------
$Table = 'sprk_eventtype_ref'

# The closed list of columns. One source for -PlanOnly, -WhatIf / -Apply and -Verify.
# Kind: String (Max), Memo (Max), Choice (Labels, values 100000000 upward in this order).
$Specs = @(
    @{ Kind = 'Choice'; Column = 'sprk_catalogkind'; Schema = 'sprk_CatalogKind'; Display = 'Catalog Kind'
        Labels = @('Action type', 'Task type')
        Desc = 'Whether this row is an Action type or a Task type of the rules catalog (FR-06). Blank on a hand-maintained row. Written only by the catalog sync.' }
    @{ Kind = 'String'; Column = 'sprk_catalogclass'; Schema = 'sprk_CatalogClass'; Display = 'Catalog Class'; Max = 50
        Desc = 'The catalog class of the type: an Action type''s kind (office, filing, milestone, completion, instruction, system) or a Task type''s category (response, filing, fee, renewal, ...). Written only by the catalog sync.' }
    @{ Kind = 'Memo'; Column = 'sprk_completionoutcomes'; Schema = 'sprk_CompletionOutcomes'; Display = 'Completion Outcomes'; Max = 4000
        Desc = 'JSON array of the outcomes a Task type can be closed with and, per outcome, the completion Action it records (design 6.7, FR-07). Blank on an Action type. Written only by the catalog sync.' }
    @{ Kind = 'String'; Column = 'sprk_cataloglabel'; Schema = 'sprk_CatalogLabel'; Display = 'Catalog Label'; Max = 850
        Desc = 'The catalog''s default label as last synced. The sync changes Name only while Name still equals this, so a label a firm renamed is never overwritten (design 6.7).' }
    @{ Kind = 'String'; Column = 'sprk_catalogreleaseid'; Schema = 'sprk_CatalogReleaseId'; Display = 'Catalog Release Id'; Max = 100
        Desc = 'The id of the release whose catalog last created or changed this row (a release that changed nothing does not stamp it).' }
    @{ Kind = 'String'; Column = 'sprk_catalogremovedin'; Schema = 'sprk_CatalogRemovedIn'; Display = 'Catalog Removed In'; Max = 100
        Desc = 'The id of the release that dropped this code from the catalog; blank while the code is listed. The sync deactivates the row when it sets this and reactivates it when the code returns.' }
)

# Type as the metadata read names it (AttributeType).
function Get-SpecAttributeType($Spec) {
    switch ($Spec.Kind) {
        'String' { return 'String' }
        'Memo' { return 'Memo' }
        'Choice' { return 'Picklist' }
        default { throw "Unknown column kind '$($Spec.Kind)' for $($Spec.Column)." }
    }
}

# One line describing a column for the plan: type and shape.
function Get-SpecText($Spec) {
    switch ($Spec.Kind) {
        'String' { return "text, max length $($Spec.Max)" }
        'Memo' { return "multiline text, max length $($Spec.Max)" }
        'Choice' {
            $pairs = for ($i = 0; $i -lt $Spec.Labels.Count; $i++) { '{0}={1}' -f (100000000 + $i), $Spec.Labels[$i] }
            return 'choice: ' + ($pairs -join ', ')
        }
        default { throw "Unknown column kind '$($Spec.Kind)' for $($Spec.Column)." }
    }
}

# The plan, with no connection at all. Pure.
function Write-Plan {
    Write-Host "Plan for ${Table} (no connection made)" -ForegroundColor Cyan
    $n = 0
    foreach ($s in $Specs) {
        $n++
        Write-Host ("  {0,2}. {1,-24} {2,-9} {3}" -f $n, $s.Column, $s.Kind, (Get-SpecText $s))
    }
    Write-Host "  Publish: PublishXml for $Table only, on every -Apply run."
}

# One column from the list, through the shared helpers (each is check-then-create).
function Add-SpecColumn($Spec) {
    switch ($Spec.Kind) {
        'String' { Add-Column $Spec.Column (New-StringDef $Spec.Schema $Spec.Display $Spec.Desc $Spec.Max) 'String' }
        'Memo' { Add-Column $Spec.Column (New-MemoDef $Spec.Schema $Spec.Display $Spec.Desc $Spec.Max) 'Memo' }
        'Choice' { Add-LocalChoice -Column $Spec.Column -Schema $Spec.Schema -Display $Spec.Display -Description $Spec.Desc -Labels $Spec.Labels }
        default { throw "Unknown column kind '$($Spec.Kind)' for $($Spec.Column)." }
    }
}

# The options of a local choice column as value + label pairs (read only), as an array (empty when the column genuinely has none), or
# $null when the options could not be read (the metadata read found nothing after its retries). The caller must tell the two apart: an
# empty list is a finding about the column, a failed read says nothing about it. The unary comma keeps an empty array from vanishing
# into $null on return.
function Get-ChoiceOptions([string]$Column) {
    $pk = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata?`$select=LogicalName&`$expand=OptionSet(`$select=Options,IsGlobal)" -Retries 3
    if (-not $pk -or -not $pk.OptionSet) { return $null }
    return , @($pk.OptionSet.Options | Sort-Object Value | ForEach-Object {
            [pscustomobject]@{ Value = [int]$_.Value; Label = [string]$_.Label.UserLocalizedLabel.Label }
        })
}

# Pure. The gap for a choice column given the options read ($null = the read failed, see Get-ChoiceOptions), or $null when there is none.
# The options must be exactly the planned value + label pairs (values 100000000 upward in the planned order, as Add-LocalChoice creates
# them): the same labels on other values would pass a label-only check and still break every consumer that stores the value. Labels are
# compared case-sensitively (-cnotin; -notin ignores case).
function Get-ChoiceGap($Spec, $Options) {
    if ($null -eq $Options) { return "$Table.$($Spec.Column) options could not be read (the metadata read returned nothing), so they were not compared with the plan" }
    $want = @(for ($i = 0; $i -lt $Spec.Labels.Count; $i++) { '{0}={1}' -f (100000000 + $i), $Spec.Labels[$i] })
    $have = @($Options | ForEach-Object { '{0}={1}' -f $_.Value, $_.Label })
    if ($have.Count -ne $want.Count -or @($have | Where-Object { $_ -cnotin $want }).Count -gt 0) {
        return "$Table.$($Spec.Column) has options [$($have -join ', ')], expected [$($want -join ', ')]"
    }
    return $null
}

# Before any write: an existing choice column must hold exactly the planned value + label pairs. Add-LocalChoice (shared with the
# ebilling scripts, so unchanged) accepts an existing choice on its LABELS alone, but the stored value is what consumers read. Checking
# every choice up front means a mismatch stops the run before it has created anything (exit 2, an owner decision).
function Assert-ExistingChoicesMatch {
    foreach ($s in @($Specs | Where-Object { $_.Kind -eq 'Choice' })) {
        if (-not (Get-Attr $Table $s.Column)) { continue }
        $options = Get-ChoiceOptions $s.Column
        # A failed read is an error (exit 1, nothing written, re-run), not an owner decision: it says nothing about the options.
        if ($null -eq $options) { throw "$(Get-ChoiceGap $s $null). Nothing was written; re-run when the metadata is readable." }
        $choiceGap = Get-ChoiceGap $s $options
        if ($choiceGap) { throw [EscalationException]::new("$choiceGap. Editing or removing options needs an owner decision.") }
    }
}

# Every way the environment differs from the plan; empty when it matches. Read only.
function Get-SchemaGaps {
    $gaps = [System.Collections.Generic.List[string]]::new()
    foreach ($s in $Specs) {
        $c = $s.Column
        $attr = Get-Attr $Table $c
        if (-not $attr) { $gaps.Add("$Table.$c does not exist"); continue }
        $want = Get-SpecAttributeType $s
        if ($attr.AttributeType -ne $want) { $gaps.Add("$Table.$c is '$($attr.AttributeType)', expected $want"); continue }
        $base = "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$c')"
        switch ($s.Kind) {
            'String' {
                $a = Get-DvOrNull "$base/Microsoft.Dynamics.CRM.StringAttributeMetadata?`$select=MaxLength" -Retries 2
                if (-not $a) { $gaps.Add("$Table.$c length could not be read") }
                elseif ([int]$a.MaxLength -ne $s.Max) { $gaps.Add("$Table.$c has MaxLength $($a.MaxLength), expected $($s.Max)") }
            }
            'Memo' {
                $a = Get-DvOrNull "$base/Microsoft.Dynamics.CRM.MemoAttributeMetadata?`$select=MaxLength" -Retries 2
                if (-not $a) { $gaps.Add("$Table.$c length could not be read") }
                elseif ([int]$a.MaxLength -ne $s.Max) { $gaps.Add("$Table.$c has MaxLength $($a.MaxLength), expected $($s.Max)") }
            }
            'Choice' {
                $choiceGap = Get-ChoiceGap $s (Get-ChoiceOptions $c)
                if ($choiceGap) { $gaps.Add($choiceGap) }
            }
        }
    }
    return , $gaps
}

# -- Run ----------------------------------------------------------------------------------------------------------------------
Write-Host ""
Write-Host "Rules Engine R1 task 301 - catalog columns on $Table" -ForegroundColor Cyan

if ($PlanOnly) {
    Write-Host "Mode: PLAN ONLY (no connection, nothing read or written)"
    Write-Host ""
    Write-Plan
    exit 0
}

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
        Write-Host "PASS: $($Specs.Count) columns on $Table are as specified." -ForegroundColor Green
        exit 0
    }
    Write-Host "GAPS:" -ForegroundColor Red
    foreach ($g in $gaps) { Write-Host "  $g" -ForegroundColor Red }
    exit 1
}

Write-Host ("Environment: {0}   Solution: {1}   Mode: {2}" -f $EnvironmentUrl, $SolutionUniqueName, $(if ($DryRun) { 'WHATIF (read only, no writes)' } else { 'APPLY' }))
Write-Host ""

try {
    $State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun:$DryRun -Entity $Table
    $script:Created = $State.Created
    $script:Changed = $State.Changed
    $script:Skipped = $State.Skipped

    if (-not (Get-DvOrNull "EntityDefinitions(LogicalName='$Table')?`$select=LogicalName" -Retries 4)) { throw "$Table does not exist in $EnvironmentUrl." }

    Assert-ExistingChoicesMatch

    Write-Host "1. $Table catalog columns" -ForegroundColor Cyan
    foreach ($s in $Specs) {
        Write-Host ("   {0}: {1}" -f $s.Column, (Get-SpecText $s)) -ForegroundColor DarkGray
        Add-SpecColumn $s
    }

    Write-Host "2. Publish" -ForegroundColor Cyan
    if ($DryRun) {
        Write-Host "  WhatIf: publish skipped" -ForegroundColor Cyan
    } else {
        # Entity-scoped (never the tenant-wide publish). Also on a re-run that wrote nothing: an earlier run's publish may not have finished.
        Invoke-Dv -Path 'PublishXml' -Method POST -Body @{
            ParameterXml = "<importexportxml><entities><entity>$Table</entity></entities></importexportxml>"
        } | Out-Null
        Write-Host "  published $Table" -ForegroundColor Green
    }
}
catch [EscalationException] {
    Write-Host ""
    Write-Host "ESCALATION - STOPPED, nothing further was changed: $($_.Exception.Message)" -ForegroundColor Red
    exit 2
}
catch {
    Write-Host ""
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "Items already created stay (the script is re-runnable)." -ForegroundColor Red
    exit 1
}

Write-Host ""
Write-Host "================ Summary ================" -ForegroundColor Cyan
Write-Host ("created : {0}  {1}" -f $script:Created.Count, ($script:Created -join ', '))
Write-Host ("changed : {0}  {1}" -f $script:Changed.Count, ($script:Changed -join ', '))
Write-Host ("skipped : {0}" -f $script:Skipped.Count)
if ($DryRun) { Write-Host "WhatIf run: nothing was written." -ForegroundColor Cyan }
exit 0
