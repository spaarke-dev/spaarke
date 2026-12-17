<#
.SYNOPSIS
    Rules Engine R1 task 300 (FR-14, NFR-07) - adds the engine stamp, block, intake and outcome columns, the sprk_intentkey
    alternate key and the sprk_source option Engine = 5 to sprk_event. -PlanOnly lists the plan with no connection, -WhatIf is a
    read-only dry run against the environment, -Apply writes, -Verify checks.

.DESCRIPTION
    WRITTEN ONLY IN TASK 300; NEVER RUN BY IT. The live apply is task 700, with the owner's go. Task 500b-1 added one column,
    sprk_candidatepayload, and did not run the script either (the main session applies it on DEV). Task 411-pre added one column,
    sprk_officetimezone, and did not run the script either (the DEV apply is the owner's go). Task 411c S1 (R3, owner decision
    2026-12-15) added one column, sprk_engineright, and did not run the script either (the DEV apply is the owner's go).

    Idempotent, additive Dataverse Web API metadata script. Every item is check-then-create; a second -Apply run reports every item
    as skipped and creates nothing. Nothing is ever deleted, renamed, retyped or relabelled, and no row is written (no backfill:
    every existing sprk_event row reads blank on the new columns, which means "not rule-derived").

    Columns added to sprk_event (all optional, none field-secured; the BFF write path owns who may write them, task 305):

      Provenance (FR-14, design 5.2)
        sprk_rulekey            text 200   Stable key of the rule that created the event.
        sprk_ruleversion        text 50    Version of that rule.
        sprk_releaseid          text 100   Id of the content release the rule came from.
        sprk_contenthash        text 100   Hash of the rule content the event was derived from.
        sprk_sourceaction       lookup     The Action (an sprk_event of an Action type) that caused this event. Self-lookup.
        sprk_runid              text 100   The engine run that wrote the event.
        sprk_engineversion      text 50    Version of the rules engine that evaluated the rule.
        sprk_calendarversion    text 50    Version / release of the office calendar used for date arithmetic.
        sprk_fieldprovenance    multiline  Per-field stamp (value hash, run id, time) written only by the engine, so a manual edit
                                           can be told from an engine value (task 010 section 5, needed by task 404). JSON.
        sprk_officetimezone     text 64    The IANA time zone id of the office calendar an engine Task was created under (task
                                           411-pre; the miss sweep, task 411, reads the office-local date from it). 64: the longest
                                           IANA id is 32 characters; the rest is headroom, never a reason to truncate.
        sprk_engineright        lookup     The right (sprk_ipright) the engine run that created the row evaluated (task 411c, R3;
                                           owner decision 2026-12-15). Set once at create on every engine row, never changed, never
                                           followed on a re-file: the engine's own link from a row to its right. Not the IP module's
                                           sprk_regardingipright, which people can write and which follows a re-file.
      Block (task 010 decision U-09: a column on sprk_event, NOT an sprk_eventset lookup; the owner may overrule)
        sprk_blockid            text 100   The block (family instance) this member belongs to.
        sprk_memberkey          text 200   The member's key inside the block.
        sprk_closuregroup       text 100   The closure group inside the block.
        sprk_familystatus       choice     Active / Dormant / Superseded: where this member stands in its family (design 5.2).
      Outcome
        sprk_completionoutcome  choice     Completed / Extended / Waived / Abandoned / Date passed / Closed by block / Not applicable.
      Intent claim
        sprk_intentkey          text 200   The executor's atomic claim (task 402): the deterministic intentId of task 106. Holds an
                                           ALTERNATE KEY (schema name sprk_event_intentkey) so a duplicate create is refused by the
                                           platform, not by a check-then-set. Completion Actions use the same column with the string
                                           the executor builds from right + completion Action type code + period.
      Intake
        sprk_intakechannel      choice     Email / Request / Office feed / Third-party data / Manual.
        sprk_confidenceband     choice     Green / Yellow / Red (design section 9).
        sprk_candidateid        text 100   Id of the intake candidate the event came from.
        sprk_sourcedocument     lookup     The document (sprk_document) the intake candidate was read from; same pattern as sprk_ruleset.
        sprk_confirmationstate  choice     Pending / Confirmed / Corrected / Auto-created / Dismissed (FR-28, FR-36).
        sprk_candidatepayload   multiline  The docket candidate as JSON, 100,000 (task 500b-1, main-session decision 2026-12-11):
                                           ids and grounding spans only. Not field-secured; writer-only in the BFF (task 305).

    sprk_source gains ONE option: Engine = 5. Value 4 belongs to spaarke-data-onboarding-r1 (Migration): this script never inserts,
    relabels or reuses it, and leaves it alone whether or not it exists yet. Engine = 5 present under another label, or the label
    Engine present under another value, is an escalation.

    Not in this script (reported to the owner): a separate date-library version (design section 7.3 stamps engine, date-library and
    calendar versions; the engine version is taken to cover the date library), a numeric extraction confidence (the intake confidence
    here is the Green / Yellow / Red band), and the design 5.2 family sequence.

    CONFLICTS (exit 2, nothing further changed): a same-name column of another type, a choice with other options, a lookup to
    another table, an alternate key named sprk_event_intentkey on other columns, or the sprk_source conflicts above.

    Publish is entity-scoped (PublishXml for sprk_event only, never the tenant-wide publish). Every -Apply run publishes, also when
    nothing was created, so a first run whose publish did not finish is healed by a re-run.

    ADR-002: no plugin, business rule, calculated or rollup column, or flow. No form or view is changed: new columns are not placed on
    any form or view, so nothing existing can break.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Defaults to $env:DATAVERSE_URL, else the dev environment.

.PARAMETER SolutionUniqueName
    Unmanaged solution the created components are added to (header MSCRM.SolutionUniqueName). Default SpaarkeMaster, the solution
    that holds sprk_event.

.PARAMETER Apply
    Write: create the columns, the key and the option, then publish sprk_event.

.PARAMETER Verify
    Read-only check with a pass / fail exit code; names every gap. Cannot be combined with another mode.

.PARAMETER PlanOnly
    Prints the full plan (every column with its type, the alternate key, the option) and exits 0. Makes NO connection: no token, no
    request. Cannot be combined with another mode.

.EXAMPLE
    pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -PlanOnly
    pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -WhatIf
    pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -Apply
    pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -Verify

.NOTES
    Project: spaarke-rules-engine-r1, task 300. Dataverse helpers: scripts/ebilling/EbillingSchema.psm1 (shared; do not copy them).
    Pattern: scripts/ebilling/Deploy-EbillingFirmDescriptionColumn.ps1 (modes) and Deploy-EbillingRuleTypeOptions.ps1 (option insert).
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
$Table = 'sprk_event'
$IntentColumn = 'sprk_intentkey'
$IntentKeySchema = 'sprk_event_intentkey'
$SourceColumn = 'sprk_source'
$EngineValue = 5
$EngineLabel = 'Engine'
# Value 4 is spaarke-data-onboarding-r1's Migration. Never inserted or relabelled here; present or absent is accepted.
$OnboardingValue = 4

# The closed list of columns. One source for -PlanOnly, -WhatIf / -Apply and -Verify.
# Kind: String (Max), Memo (Max), Choice (Labels, values 100000000 upward in this order), Lookup (self-lookup to sprk_event).
$Specs = @(
    @{ Group = 'provenance'; Kind = 'String'; Column = 'sprk_rulekey'; Schema = 'sprk_RuleKey'; Display = 'Rule Key'; Max = 200
        Desc = 'Stable key of the rule that created this event (FR-14). Empty on events that are not rule-derived.' }
    @{ Group = 'provenance'; Kind = 'String'; Column = 'sprk_ruleversion'; Schema = 'sprk_RuleVersion'; Display = 'Rule Version'; Max = 50
        Desc = 'Version of the rule that created this event (FR-14).' }
    @{ Group = 'provenance'; Kind = 'String'; Column = 'sprk_releaseid'; Schema = 'sprk_ReleaseId'; Display = 'Release Id'; Max = 100
        Desc = 'Id of the content release the rule came from (FR-14).' }
    @{ Group = 'provenance'; Kind = 'String'; Column = 'sprk_contenthash'; Schema = 'sprk_ContentHash'; Display = 'Content Hash'; Max = 100
        Desc = 'Hash of the rule content this event was derived from (FR-14).' }
    @{ Group = 'provenance'; Kind = 'Lookup'; Column = 'sprk_sourceaction'; Schema = 'sprk_SourceAction'; Display = 'Source Action'
        Rel = 'sprk_event_sourceaction'
        Desc = 'The Action (an event of an Action type) that caused this event, or that closed it (FR-14). Written only by the engine.' }
    @{ Group = 'provenance'; Kind = 'String'; Column = 'sprk_runid'; Schema = 'sprk_RunId'; Display = 'Run Id'; Max = 100
        Desc = 'Id of the engine run that wrote this event (FR-14, NFR-07).' }
    @{ Group = 'provenance'; Kind = 'String'; Column = 'sprk_engineversion'; Schema = 'sprk_EngineVersion'; Display = 'Engine Version'; Max = 50
        Desc = 'Version of the rules engine that evaluated the rule (FR-14, FR-27).' }
    @{ Group = 'provenance'; Kind = 'String'; Column = 'sprk_calendarversion'; Schema = 'sprk_CalendarVersion'; Display = 'Calendar Version'; Max = 50
        Desc = 'Version or release of the office calendar used for the date arithmetic (FR-14, FR-27).' }
    # Task 411-pre (owner 2026-12-14; task 411 design decision 1): the office zone, written only by the engine at create. Its width is
    # EngineEventColumns.OfficeTimeZoneMaxLength (Services/Rules/Execution/EngineEventColumns.cs): the longest IANA id is 32 characters.
    @{ Group = 'provenance'; Kind = 'String'; Column = 'sprk_officetimezone'; Schema = 'sprk_OfficeTimeZone'; Display = 'Office Time Zone'; Max = 64
        Desc = 'IANA time zone id of the office calendar an engine Task was created under (for example America/New_York). Written only by the rules engine; read only from engine-stamped Tasks (task 411).' }
    # Task 411c S1 (R3, owner decision 2026-12-15): the engine's own link from a row to its right, set once at create by the engine creator
    # (EngineEventColumns.EngineRight, Services/Rules/Execution/EngineEventColumns.cs). Writer-only and an identity stamp in the BFF;
    # field-secured with the other K3 columns by task 700 section 8.
    @{ Group = 'provenance'; Kind = 'Lookup'; Column = 'sprk_engineright'; Schema = 'sprk_EngineRight'; Display = 'Engine Right'; Target = 'sprk_ipright'
        Rel = 'sprk_ipright_event_engineright'
        Desc = 'The right the rules engine run that created this event evaluated. Set once by the engine at create and never changed; it does not follow a re-file (task 411c).' }
    @{ Group = 'provenance'; Kind = 'Memo'; Column = 'sprk_fieldprovenance'; Schema = 'sprk_FieldProvenance'; Display = 'Field Provenance'; Max = 100000
        Desc = 'JSON written only by the engine: for each field the engine wrote, the value hash, run id and time. A field whose current value no longer matches its stamp reads as manual (task 010 section 5).' }
    @{ Group = 'block'; Kind = 'String'; Column = 'sprk_blockid'; Schema = 'sprk_BlockId'; Display = 'Block Id'; Max = 100
        Desc = 'The block (family instance) this member belongs to (FR-05, task 010 decision U-09: a column, not an event set).' }
    @{ Group = 'block'; Kind = 'String'; Column = 'sprk_memberkey'; Schema = 'sprk_MemberKey'; Display = 'Member Key'; Max = 200
        Desc = 'The key of this member inside its block (FR-05).' }
    @{ Group = 'block'; Kind = 'String'; Column = 'sprk_closuregroup'; Schema = 'sprk_ClosureGroup'; Display = 'Closure Group'; Max = 100
        Desc = 'The closure group of this member inside its block: members of one group close together (FR-05).' }
    @{ Group = 'block'; Kind = 'Choice'; Column = 'sprk_familystatus'; Schema = 'sprk_FamilyStatus'; Display = 'Family Status'
        Labels = @('Active', 'Dormant', 'Superseded')
        Desc = 'Where this member stands in its family: Active, Dormant (not yet in play) or Superseded (replaced by a later member or a completion) (FR-14, design 5.2).' }
    @{ Group = 'outcome'; Kind = 'Choice'; Column = 'sprk_completionoutcome'; Schema = 'sprk_CompletionOutcome'; Display = 'Completion Outcome'
        Labels = @('Completed', 'Extended', 'Waived', 'Abandoned', 'Date passed', 'Closed by block', 'Not applicable')
        Desc = 'How a Task was closed: Completed, Extended, Waived, Abandoned, Date passed, Closed by block (a sibling completed) or Not applicable (FR-05, design 5.2).' }
    @{ Group = 'intent'; Kind = 'String'; Column = $IntentColumn; Schema = 'sprk_IntentKey'; Display = 'Intent Key'; Max = 200
        Desc = 'The executor''s atomic claim: the deterministic intent id (task 106). Holds the alternate key sprk_event_intentkey (FR-14, FR-17).' }
    @{ Group = 'intake'; Kind = 'Choice'; Column = 'sprk_intakechannel'; Schema = 'sprk_IntakeChannel'; Display = 'Intake Channel'
        Labels = @('Email', 'Request', 'Office feed', 'Third-party data', 'Manual')
        Desc = 'The channel an intake candidate arrived through (FR-14, design section 9).' }
    @{ Group = 'intake'; Kind = 'Choice'; Column = 'sprk_confidenceband'; Schema = 'sprk_ConfidenceBand'; Display = 'Confidence Band'
        Labels = @('Green', 'Yellow', 'Red')
        Desc = 'Confirmation band of an intake candidate: Green auto-created, Yellow one-click confirm, Red manual (design section 9).' }
    @{ Group = 'intake'; Kind = 'String'; Column = 'sprk_candidateid'; Schema = 'sprk_CandidateId'; Display = 'Candidate Id'; Max = 100
        Desc = 'Id of the intake candidate this event came from (FR-14).' }
    @{ Group = 'intake'; Kind = 'Lookup'; Column = 'sprk_sourcedocument'; Schema = 'sprk_SourceDocument'; Display = 'Source Document'; Target = 'sprk_document'
        Rel = 'sprk_document_event_sourcedocument'
        Desc = 'The document the intake candidate was read from (an email, attachment or filed notice). Same lookup pattern as sprk_ruleset.sprk_sourcedocument (FR-14, design 5.2).' }
    @{ Group = 'intake'; Kind = 'Choice'; Column = 'sprk_confirmationstate'; Schema = 'sprk_ConfirmationState'; Display = 'Confirmation State'
        Labels = @('Pending', 'Confirmed', 'Corrected', 'Auto-created', 'Dismissed')
        Desc = 'Where an intake candidate stands at the confirmation gate: Pending (yellow or red, awaiting review), Confirmed, Corrected (confirmed after a change), Auto-created (green, logged) or Dismissed (FR-28, FR-36).' }
    # Task 500b-1 (main-session decision 2026-12-11, task 500 open item 1): the candidate's JSON payload. Its width is
    # CandidatePayload.MaxLength (Services/Rules/Intake/Gate/CandidatePayload.cs); a payload over it is refused, never truncated.
    @{ Group = 'intake'; Kind = 'Memo'; Column = 'sprk_candidatepayload'; Schema = 'sprk_CandidatePayload'; Display = 'Candidate Payload'; Max = 100000
        Desc = 'JSON written only by the intake gate: the docket candidate (sources by id, resolved Action code, office date, facts with grounding spans, band reasons, dry-run plan, disposition). Ids and grounding spans only, never a copy of a document (task 500, FR-28).' }
)

# Type as the metadata read names it (AttributeType).
function Get-SpecAttributeType($Spec) {
    switch ($Spec.Kind) {
        'String' { return 'String' }
        'Memo' { return 'Memo' }
        'Choice' { return 'Picklist' }
        'Lookup' { return 'Lookup' }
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
        'Lookup' {
            $target = if ($Spec.Target) { $Spec.Target } else { $Table }
            $self = if ($target -eq $Table) { ' (self)' } else { '' }
            return "lookup -> $target$self, relationship $($Spec.Rel), delete = RemoveLink"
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
    Write-Host ("  {0,2}. alternate key {1} on ({2}) - the executor's atomic claim" -f ($n + 1), $IntentKeySchema, $IntentColumn)
    Write-Host ("  {0,2}. option {1}.{2}: add {3} = {4}; value {5} (onboarding's Migration) is never defined or reused here" -f ($n + 2), $Table, $SourceColumn, $EngineValue, $EngineLabel, $OnboardingValue)
    Write-Host "  Publish: PublishXml for $Table only, on every -Apply run."
}

# The options of sprk_event.sprk_source as the metadata read gives them. Read only. A global choice is an escalation (expected local).
function Get-SourceOptions {
    $pk = Invoke-Dv -Path "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$SourceColumn')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata?`$select=LogicalName&`$expand=OptionSet(`$select=Options,IsGlobal,Name)"
    if ($pk.OptionSet.IsGlobal) { throw [EscalationException]::new("$Table.$SourceColumn is bound to a GLOBAL choice ($($pk.OptionSet.Name)); expected a local choice. Owner decision needed.") }
    return @($pk.OptionSet.Options | Sort-Object Value | ForEach-Object {
            [pscustomobject]@{ Value = [int]$_.Value; Label = [string]$_.Label.UserLocalizedLabel.Label }
        })
}

# Pure. What the sprk_source option step does given the options read: 'insert', 'skip', or throws an EscalationException.
# Value 4 is ignored on purpose (onboarding's): whatever it is, this step neither requires nor touches it.
function Get-SourceOptionStep($Options) {
    $atValue = @($Options | Where-Object { $_.Value -eq $EngineValue })
    $withLabel = @($Options | Where-Object { $_.Label -eq $EngineLabel })
    foreach ($o in $withLabel) {
        if ($o.Value -ne $EngineValue) {
            throw [EscalationException]::new("$Table.$SourceColumn already has the label '$EngineLabel' as value $($o.Value), but this task needs $EngineValue. Owner decision needed.")
        }
    }
    if ($atValue.Count -gt 0) {
        if ($atValue[0].Label -ne $EngineLabel) {
            throw [EscalationException]::new("$Table.$SourceColumn value $EngineValue is labelled '$($atValue[0].Label)', expected '$EngineLabel'. Owner decision needed.")
        }
        return 'skip'
    }
    return 'insert'
}

function Add-SourceEngineOption {
    $have = Get-SourceOptions
    Write-Host ("  current options: {0}" -f (($have | ForEach-Object { "$($_.Value)=$($_.Label)" }) -join ', '))
    $step = Get-SourceOptionStep $have
    $tag = "$SourceColumn=$EngineValue"
    if ($step -eq 'skip') { $script:Skipped.Add($tag); Write-Host "  skipped  $SourceColumn $EngineValue $EngineLabel (exists)" -ForegroundColor Yellow; return }
    if ($DryRun) { $script:Created.Add($tag); Write-Host "  WOULD INSERT $SourceColumn option $EngineValue $EngineLabel" -ForegroundColor Cyan; return }
    try {
        Invoke-Dv -Path 'InsertOptionValue' -Method POST -ExtraHeaders @{ 'MSCRM.SolutionUniqueName' = $SolutionUniqueName } -Body @{
            EntityLogicalName = $Table; AttributeLogicalName = $SourceColumn; Value = $EngineValue; Label = (New-Label $EngineLabel)
            SolutionUniqueName = $SolutionUniqueName
        } | Out-Null
    } catch {
        # A stale read hid an option that is already there: the refusal is authoritative, confirm it on a settled read.
        if (-not (Test-DuplicateRefusal $_.Exception.Message -Loose)) { throw }
        $found = $null
        for ($i = 0; $i -lt 12 -and -not $found; $i++) {
            $found = Get-SourceOptions | Where-Object { $_.Value -eq $EngineValue -and $_.Label -eq $EngineLabel }
            if (-not $found) { Start-Sleep -Seconds 5 }
        }
        if (-not $found) { throw }
        $script:Skipped.Add($tag); Write-Host "  skipped  $SourceColumn $EngineValue $EngineLabel (exists, found via create refusal)" -ForegroundColor Yellow
        return
    }
    $script:Created.Add($tag); Write-Host "  INSERTED $SourceColumn option $EngineValue $EngineLabel" -ForegroundColor Green
}

# One column from the list, through the shared helpers (each is check-then-create).
function Add-SpecColumn($Spec) {
    switch ($Spec.Kind) {
        'String' { Add-Column $Spec.Column (New-StringDef $Spec.Schema $Spec.Display $Spec.Desc $Spec.Max) 'String' }
        'Memo' { Add-Column $Spec.Column (New-MemoDef $Spec.Schema $Spec.Display $Spec.Desc $Spec.Max) 'Memo' }
        'Choice' { Add-LocalChoice -Column $Spec.Column -Schema $Spec.Schema -Display $Spec.Display -Description $Spec.Desc -Labels $Spec.Labels }
        'Lookup' {
            $target = if ($Spec.Target) { $Spec.Target } else { $Table }
            Add-Lookup -Column $Spec.Column -SchemaName $Spec.Schema -RelSchema $Spec.Rel -Target $target -Display $Spec.Display -Description $Spec.Desc `
                -DeleteBehavior 'RemoveLink' -MenuBehavior 'DoNotDisplay'
        }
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
# compared case-sensitively (-cnotin; -notin ignores case): 'active' is not the planned 'Active' and consumers display the label.
function Get-ChoiceGap($Spec, $Options) {
    if ($null -eq $Options) { return "$Table.$($Spec.Column) options could not be read (the metadata read returned nothing), so they were not compared with the plan" }
    $want = @(for ($i = 0; $i -lt $Spec.Labels.Count; $i++) { '{0}={1}' -f (100000000 + $i), $Spec.Labels[$i] })
    $have = @($Options | ForEach-Object { '{0}={1}' -f $_.Value, $_.Label })
    if ($have.Count -ne $want.Count -or @($have | Where-Object { $_ -cnotin $want }).Count -gt 0) {
        return "$Table.$($Spec.Column) has options [$($have -join ', ')], expected [$($want -join ', ')]"
    }
    return $null
}

# Pure. The gap for the intent alternate key given the keys read, or $null. Matches the key the way Add-AlternateKey does, so -Verify
# agrees with what -Apply would do: by schema name first (its attributes must then be the intent column), else by its attributes
# (a key already on sprk_intentkey under another name is accepted and skipped by -Apply, so it is no gap here).
function Get-IntentKeyGap($Keys) {
    $want = $IntentColumn
    $byName = @($Keys) | Where-Object { $_.SchemaName -eq $IntentKeySchema } | Select-Object -First 1
    $key = $byName
    if (-not $key) { $key = @($Keys) | Where-Object { (@($_.KeyAttributes | Sort-Object) -join ',') -eq $want } | Select-Object -First 1 }
    if (-not $key) { return "alternate key $IntentKeySchema does not exist on $Table" }
    if ($byName -and (@($byName.KeyAttributes | Sort-Object) -join ',') -ne $want) { return "alternate key $IntentKeySchema is on [$(@($byName.KeyAttributes) -join ', ')], expected [$want]" }
    if ($key.EntityKeyIndexStatus -ne 'Active') { return "alternate key $($key.SchemaName) index is '$($key.EntityKeyIndexStatus)', not Active" }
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
            'Lookup' {
                $lk = Get-DvOrNull "$base/Microsoft.Dynamics.CRM.LookupAttributeMetadata?`$select=Targets" -Retries 2
                $target = if ($s.Target) { $s.Target } else { $Table }
                if (-not $lk -or @($lk.Targets) -notcontains $target) { $gaps.Add("$Table.$c does not target $target") }
            }
        }
    }
    $keyGap = Get-IntentKeyGap @(Get-Keys $Table)
    if ($keyGap) { $gaps.Add($keyGap) }
    try {
        $step = Get-SourceOptionStep (Get-SourceOptions)
        if ($step -eq 'insert') { $gaps.Add("$Table.$SourceColumn has no option $EngineValue ($EngineLabel)") }
    } catch [EscalationException] {
        $gaps.Add($_.Exception.Message)
    }
    return , $gaps
}

# -- Run ----------------------------------------------------------------------------------------------------------------------
Write-Host ""
Write-Host "Rules Engine R1 task 300 - engine columns on $Table" -ForegroundColor Cyan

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
        Write-Host "PASS: $($Specs.Count) columns, alternate key $IntentKeySchema (Active) and $SourceColumn option $EngineValue are as specified." -ForegroundColor Green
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

    $step = 0
    foreach ($group in 'provenance', 'block', 'outcome', 'intent', 'intake') {
        $step++
        Write-Host "$step. $Table $group columns" -ForegroundColor Cyan
        foreach ($s in @($Specs | Where-Object { $_.Group -eq $group })) {
            Write-Host ("   {0}: {1}" -f $s.Column, (Get-SpecText $s)) -ForegroundColor DarkGray
            Add-SpecColumn $s
        }
    }

    $step++
    Write-Host "$step. Alternate key $IntentKeySchema on ($IntentColumn)" -ForegroundColor Cyan
    Add-AlternateKey $Table $IntentKeySchema 'Intent Key' @($IntentColumn)

    $step++
    Write-Host "$step. $Table.$SourceColumn option $EngineValue = $EngineLabel (value $OnboardingValue is onboarding's: not touched)" -ForegroundColor Cyan
    Add-SourceEngineOption

    $step++
    Write-Host "$step. Publish" -ForegroundColor Cyan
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
