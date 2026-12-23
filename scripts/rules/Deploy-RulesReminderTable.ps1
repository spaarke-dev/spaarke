<#
.SYNOPSIS
    Rules Engine R1 task 306 (FR-22) - creates the sprk_docketreminder table: reminder overrides, snoozes, suppressions and the reminder
    delivery log, with a unique alternate key on (task, offset, due date, recipient key). -PlanOnly lists the plan with no connection, -WhatIf is a
    read-only dry run against the environment, -Apply writes, -Verify checks.

.DESCRIPTION
    WRITTEN ONLY IN TASK 306; NEVER RUN BY IT. The live apply is task 700, with the owner's go. Nothing here has been run against any
    environment: it is proved by the in-memory Pester suite tests/scripts/Deploy-RulesReminderTable.Tests.ps1.

    Reminders are computed, not stored (FR-22, design 8.3): the reminder sweep (task 412) computes each reminder from the open Task's due
    date and its reminder set. A row exists only for an override, a snooze, a suppression or a delivery. Delivery itself goes through the
    notification outbox, whose row id is fixed per reminder and person: that is what stops a second notice. This table then records the
    delivery with a create-only write; the unique key gives each reminder one delivery-log row (docs/data-model/sprk_docketreminder.md
    "Delivery and the log row"). A snooze is per person (owner ruling 2026-12-22), so the key carries the recipient.

    TABLE TYPE: STANDARD (owner ruling 2026-12-22, M8 of task 016 not measured; docs/data-model/sprk_docketreminder.md). A standard table
    gives the unique alternate key the transactional guarantee delivery idempotency needs.

    Idempotent, additive Dataverse Web API metadata script. Every item is check-then-create; a second -Apply run reports every item
    as skipped and creates nothing. Nothing is ever deleted, renamed, retyped or relabelled, and no row is written.

    Table sprk_docketreminder (user-owned, primary name sprk_name text 200; docs/data-model/sprk_docketreminder.md):
      The four KEY columns are created ApplicationRequired and raised to SystemRequired (a null key column escapes the unique key).
      sprk_event             lookup -> sprk_event    The Task the reminder belongs to. KEY column. Delete = Cascade (the row means nothing
                                                     without its Task); assign, share, unshare and reparent do NOT cascade (the BFF sets the
                                                     owner through IRecordOwnershipResolver as the restricted-content team, uac-r2 2026-12-22).
      sprk_offset            text 16                 How long before the due date, as a canonical period (P7D, P1M). KEY column.
      sprk_duedate           date only               The Task's due date the reminder was computed for. KEY column: a moved due date gets
                                                     fresh rows, and an old row never matches the new date.
      sprk_recipientkey      text 36                 Whose row it is. KEY column: the person's systemuser id on a Snooze, 'task' on an Override or
                                                     Suppress, 'all' on a delivery-log row. A lookup could be null and escape the key.
      sprk_kind              choice   Override 100000000, Snooze 100000001, Suppress 100000002. Empty on a plain delivery-log row.
      sprk_recipientrole     text 64                 For an Override: the recipient role code; empty = the rule's own recipient.
      sprk_snoozeuntil       date and time           When a snoozed reminder is due again.
      sprk_deliveredon       date and time           When the reminder was delivered (empty until it is).
      sprk_deliveryjobid     text 36                 The ADR-004 delivery job id (a GUID in D form). Ids only (ADR-015).
      sprk_channel           choice   In app 100000000, Email 100000001, Digest 100000002 (the ParametersDelivery order).
      sprk_createdbyperson   lookup -> systemuser    The person who snoozed, suppressed or overrode the reminder; empty when the sweep
                                                     wrote the row. RemoveLink.
      alternate key sprk_docketreminder_event_offset_due_recipient on (sprk_event, sprk_offset, sprk_duedate, sprk_recipientkey).
    Every lookup shows no entry in the target's Related menu. No column is field-secured: nobody but the BFF application user holds
    Create or Write on this table (the security role change, listed in the data-model doc, is applied by task 700).

    CONFLICTS (exit 2, nothing further changed): a same-name column of another type or length, a choice with other options, a lookup
    to another table or with any other cascade action (all six are compared), a date column with another format or behaviour, an
    existing table with another ownership or primary name, a key of this name on other columns, a key of another name on the key columns.

    Publish is entity-scoped (PublishXml for sprk_docketreminder only; never the tenant-wide publish). Every -Apply run publishes, also
    when nothing was created, so a first run whose publish did not finish is healed by a re-run.

    ADR-002: no plugin, business rule, calculated or rollup column, or flow. No form, view or ribbon is created: the table is written and
    read through the BFF only.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Defaults to $env:DATAVERSE_URL, else the dev environment. -Apply is refused for any other URL
    (R1 constraint); the read-only modes accept any https environment.

.PARAMETER SolutionUniqueName
    Unmanaged solution the created components are added to. Default SpaarkeMaster.

.PARAMETER Apply
    Write: create the table, the columns and the key, wait for the key index to be Active, then publish.

.PARAMETER Verify
    Read-only check with a pass / fail exit code; names every gap. Cannot be combined with another mode.

.PARAMETER PlanOnly
    Prints the full plan and exits 0. Makes NO connection: no token, no request. Cannot be combined with another mode.

.EXAMPLE
    pwsh scripts/rules/Deploy-RulesReminderTable.ps1 -PlanOnly
    pwsh scripts/rules/Deploy-RulesReminderTable.ps1 -WhatIf
    pwsh scripts/rules/Deploy-RulesReminderTable.ps1 -Apply      # task 700, with the owner's go; run it twice
    pwsh scripts/rules/Deploy-RulesReminderTable.ps1 -Verify

.NOTES
    Project: spaarke-rules-engine-r1, task 306. Dataverse helpers: scripts/ebilling/EbillingSchema.psm1 (shared; do not copy them).
    Pattern: scripts/rules/Deploy-RulesSimulationTable.ps1 (task 303: modes, pre-flight, -Verify), Add-AlternateKey in the shared module.
    Auth: the operator's own az CLI identity. No secrets.
    Exit codes: 0 = pass / done, 1 = a gap or an error, 2 = escalation (a conflicting existing item).
#>

using module ../ebilling/EbillingSchema.psm1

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
$DevUrl = 'https://spaarkedev1.crm.dynamics.com'
$DryRun = [bool]$WhatIfPreference
$modes = @(@($DryRun, [bool]$Apply, [bool]$Verify, [bool]$PlanOnly) | Where-Object { $_ })
if ($modes.Count -eq 0) { throw 'Choose a mode: -PlanOnly (list, no connection), -WhatIf (read-only dry run), -Apply (write) or -Verify (check).' }
if ($modes.Count -gt 1) { throw '-PlanOnly, -WhatIf, -Apply and -Verify are separate modes: choose one.' }

# -- Constants ----------------------------------------------------------------------------------------------------------------
$Table = 'sprk_docketreminder'
$TableSchema = 'sprk_DocketReminder'
$ExpectedEntitySet = 'sprk_docketreminders'   # Dataverse appends 's'. The reminder sweep names the table by its logical name (ReminderStore.Table); this catches a wrong plural
$PrimaryColumn = 'sprk_name'
$PrimaryLength = 200
$KeySchema = 'sprk_docketreminder_event_offset_due_recipient'
$KeyColumns = @('sprk_event', 'sprk_offset', 'sprk_duedate', 'sprk_recipientkey')
$KeyColumnsSorted = (@($KeyColumns | Sort-Object) -join ',')

# The Task lookup: the row is deleted with its Task; nothing else cascades (the BFF sets the owner).
$EventCascade = @{ Assign = 'NoCascade'; Delete = 'Cascade'; Merge = 'NoCascade'; Reparent = 'NoCascade'; Share = 'NoCascade'; Unshare = 'NoCascade' }
$PersonCascade = @{ Assign = 'NoCascade'; Delete = 'RemoveLink'; Merge = 'NoCascade'; Reparent = 'NoCascade'; Share = 'NoCascade'; Unshare = 'NoCascade' }
$CascadeActions = @('Assign', 'Delete', 'Merge', 'Reparent', 'Share', 'Unshare')
# Format and DateTimeBehavior of the date columns. A date-only key column must stay DateOnly/DateOnly, or the moved-due-date match shifts.
$DateShapes = @{ DateOnly = @{ Format = 'DateOnly'; Behavior = 'DateOnly' }; DateTime = @{ Format = 'DateAndTime'; Behavior = 'UserLocal' } }

# The closed list of table columns. One source for -PlanOnly, -WhatIf / -Apply and -Verify.
# Kind: Choice (Labels, values 100000000 upward in this order), Lookup (Target, Rel, Delete), Text (Max), DateOnly, DateTime.
$Specs = @(
    # Key columns are created ApplicationRequired (what a create body honours) and raised to SystemRequired afterwards: a null key
    # column would let a row escape the unique key (EbillingSchema.psm1 REQUIRED LEVELS, DEF-009). RequiredKind is the metadata cast.
    @{ Group = 'key'; Kind = 'Lookup'; Column = 'sprk_event'; Schema = 'sprk_Event'; Display = 'Task'; Target = 'sprk_event'
        Rel = 'sprk_docketreminder_event'; Delete = 'Cascade'; Cascade = $EventCascade; Required = 'SystemRequired'; RequiredKind = 'Lookup'
        Desc = 'The Task (sprk_event) the reminder belongs to. Part of the unique key. Deleted with its Task; assign and share do not cascade (the BFF sets the owner). Written only by the BFF.' }
    @{ Group = 'key'; Kind = 'Text'; Column = 'sprk_offset'; Schema = 'sprk_Offset'; Display = 'Offset'; Max = 16; Required = 'SystemRequired'; RequiredKind = 'String'
        Desc = 'How long before the due date the reminder is, as a canonical period (P7D, P1M). Part of the unique key. A code, never client data. Written only by the BFF.' }
    @{ Group = 'key'; Kind = 'DateOnly'; Column = 'sprk_duedate'; Schema = 'sprk_DueDate'; Display = 'Due Date'; Required = 'SystemRequired'; RequiredKind = 'DateTime'
        Desc = 'The Task due date this reminder was computed for. Part of the unique key: a snooze or delivery row for an old due date never matches the moved date. Written only by the BFF.' }
    @{ Group = 'key'; Kind = 'Text'; Column = 'sprk_recipientkey'; Schema = 'sprk_RecipientKey'; Display = 'Recipient Key'; Max = 36; Required = 'SystemRequired'; RequiredKind = 'String'
        Desc = 'Whose row this is: the person''s systemuser id (D form) on a Snooze, "task" on an Override or a Suppress (they apply to the whole Task), "all" on a delivery-log row. Part of the unique key. An id or a fixed code, never a name. Written only by the BFF.' }
    @{ Group = 'state'; Kind = 'Choice'; Column = 'sprk_kind'; Schema = 'sprk_Kind'; Display = 'Override Kind'
        Labels = @('Override', 'Snooze', 'Suppress')
        Desc = 'Override (a reminder added or changed for this Task), Snooze (deliver at Snooze Until) or Suppress (do not deliver). Empty on a plain delivery-log row. A Mandatory rule''s minimum reminders are never suppressed (the sweep refuses). Written only by the BFF.' }
    @{ Group = 'state'; Kind = 'Text'; Column = 'sprk_recipientrole'; Schema = 'sprk_RecipientRole'; Display = 'Recipient Role'; Max = 64
        Desc = 'For an Override: the recipient role code the added or changed reminder goes to (the ParametersReminder recipient role). Empty means the rule''s own recipient. A code, never a name. Written only by the BFF.' }
    @{ Group = 'state'; Kind = 'DateTime'; Column = 'sprk_snoozeuntil'; Schema = 'sprk_SnoozeUntil'; Display = 'Snooze Until'
        Desc = 'When a snoozed reminder is due again (explicit DateTimeBehavior UserLocal). Written only by the BFF.' }
    @{ Group = 'delivery'; Kind = 'DateTime'; Column = 'sprk_deliveredon'; Schema = 'sprk_DeliveredOn'; Display = 'Delivered On'
        Desc = 'When the reminder was delivered (explicit DateTimeBehavior UserLocal); empty until it is. Written only by the BFF delivery job.' }
    @{ Group = 'delivery'; Kind = 'Text'; Column = 'sprk_deliveryjobid'; Schema = 'sprk_DeliveryJobId'; Display = 'Delivery Job Id'; Max = 36
        Desc = 'The ADR-004 delivery job id (a GUID in D form). An id only, never content (ADR-015). Written only by the BFF delivery job.' }
    @{ Group = 'delivery'; Kind = 'Choice'; Column = 'sprk_channel'; Schema = 'sprk_Channel'; Display = 'Channel'
        Labels = @('In app', 'Email', 'Digest')
        Desc = 'How the reminder is or was delivered: in the application, by email, or in the Daily Briefing digest. Written only by the BFF.' }
    @{ Group = 'delivery'; Kind = 'Lookup'; Column = 'sprk_createdbyperson'; Schema = 'sprk_CreatedByPerson'; Display = 'Created By (Person)'; Target = 'systemuser'
        Rel = 'sprk_systemuser_sprk_docketreminder_createdbyperson'; Delete = 'RemoveLink'; Cascade = $PersonCascade
        Desc = 'The person who snoozed, suppressed or overrode the reminder, resolved server-side (createdby is the BFF application user); empty when the sweep wrote the row. REMOVELINK. Written only by the BFF.' }
)

function Get-SpecAttributeType($Spec) {
    switch ($Spec.Kind) {
        'Choice' { return 'Picklist' }
        'Lookup' { return 'Lookup' }
        'Text' { return 'String' }
        'DateOnly' { return 'DateTime' }
        'DateTime' { return 'DateTime' }
        default { throw "Unknown column kind '$($Spec.Kind)' for $($Spec.Column)." }
    }
}

function Get-SpecText($Spec) {
    $req = if ($Spec.Required) { ", $($Spec.Required)" } else { '' }
    switch ($Spec.Kind) {
        'Choice' {
            $pairs = for ($i = 0; $i -lt $Spec.Labels.Count; $i++) { '{0}={1}' -f (100000000 + $i), $Spec.Labels[$i] }
            return 'choice: ' + ($pairs -join ', ')
        }
        'Lookup' { return "lookup -> $($Spec.Target), relationship $($Spec.Rel), delete = $($Spec.Delete)$req" }
        'Text' { return "text $($Spec.Max)$req" }
        'DateOnly' { return "date only$req" }
        'DateTime' { return 'date and time (UserLocal)' }
        default { throw "Unknown column kind '$($Spec.Kind)' for $($Spec.Column)." }
    }
}

# The plan, with no connection at all. Pure.
function Write-Plan {
    Write-Host "Plan for $Table (no connection made)" -ForegroundColor Cyan
    Write-Host "   0. table $Table (schema $TableSchema), STANDARD table, user-owned, primary name $PrimaryColumn text $PrimaryLength, entity set $ExpectedEntitySet"
    $n = 0
    foreach ($s in $Specs) {
        $n++
        Write-Host ("  {0,2}. {1,-22} {2,-9} {3}" -f $n, $s.Column, $s.Kind, (Get-SpecText $s))
    }
    $n++
    Write-Host ("  {0,2}. alternate key {1} on ({2}), unique; -Apply waits for its index to be Active" -f $n, $KeySchema, ($KeyColumns -join ', '))
    Write-Host "  Publish: PublishXml for $Table only, on every -Apply run."
}

# -- Pure decisions (no connection) ---------------------------------------------------------------------------------------------

# The options of a local choice as value + label pairs (read only). $null when they could not be read.
function Get-PicklistOptions([string]$Column) {
    $pk = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata?`$select=LogicalName&`$expand=OptionSet(`$select=Options,IsGlobal,Name)" -Retries 3
    if (-not $pk -or -not $pk.OptionSet) { return $null }
    return , @($pk.OptionSet.Options | Sort-Object Value | ForEach-Object { [pscustomobject]@{ Value = [int]$_.Value; Label = [string]$_.Label.UserLocalizedLabel.Label } })
}

# Pure. The gap for a local choice column given the options read, or $null. Exactly the planned value + label pairs, labels compared case-sensitively.
function Get-ChoiceGap($Spec, $Options) {
    if ($null -eq $Options) { return "$Table.$($Spec.Column) options could not be read (the metadata read returned nothing), so they were not compared with the plan" }
    $want = @(for ($i = 0; $i -lt $Spec.Labels.Count; $i++) { '{0}={1}' -f (100000000 + $i), $Spec.Labels[$i] })
    $have = @($Options | ForEach-Object { '{0}={1}' -f $_.Value, $_.Label })
    if ($have.Count -ne $want.Count -or @($have | Where-Object { $_ -cnotin $want }).Count -gt 0) {
        return "$Table.$($Spec.Column) has options [$($have -join ', ')], expected [$($want -join ', ')]"
    }
    return $null
}

function Get-KeyColumnList($Key) { return (@($Key.KeyAttributes | ForEach-Object { ([string]$_).ToLowerInvariant() } | Sort-Object) -join ',') }

# Pure. The key problems given the table's keys: a key of this name on other columns, or another key on the key columns. Empty when none.
function Get-KeyConflicts($Keys) {
    $problems = @()
    foreach ($k in @($Keys)) {
        $cols = Get-KeyColumnList $k
        if ($k.SchemaName -eq $KeySchema -and $cols -ne $KeyColumnsSorted) { $problems += "key $KeySchema exists on ($cols), expected ($KeyColumnsSorted)" }
        if ($k.SchemaName -ne $KeySchema -and $cols -eq $KeyColumnsSorted) { $problems += "key $($k.SchemaName) already covers ($KeyColumnsSorted) under another name; the reminder sweep relies on $KeySchema" }
    }
    return , $problems
}

# Pure. The gap between a lookup's relationship (as read) and its planned cascade (all six actions), or $null.
function Get-CascadeGap($Spec, $Rel) {
    if (-not $Rel) { return "$Table.$($Spec.Column) has no relationship" }
    $diff = @($CascadeActions | Where-Object { [string]$Rel.CascadeConfiguration.$_ -ne $Spec.Cascade[$_] } | ForEach-Object { "$_ '$($Rel.CascadeConfiguration.$_)', expected $($Spec.Cascade[$_])" })
    if ($diff.Count -eq 0) { return $null }
    return "$Table.$($Spec.Column) ($($Rel.SchemaName)) cascade differs: $($diff -join '; ')"
}

# Pure. The gap between a date column's metadata (as read) and its planned format and behaviour, or $null.
function Get-DateShapeGap($Spec, $Meta) {
    $want = $DateShapes[$Spec.Kind]
    if (-not $Meta) { return "$Table.$($Spec.Column) date metadata could not be read" }
    $fmt = [string]$Meta.Format; $beh = [string]$Meta.DateTimeBehavior.Value
    if ($fmt -ne $want.Format -or $beh -ne $want.Behavior) { return "$Table.$($Spec.Column) is format '$fmt' behaviour '$beh', expected $($want.Format) / $($want.Behavior)" }
    return $null
}

function Get-DateMeta([string]$Column) {
    return Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.DateTimeAttributeMetadata?`$select=Format,DateTimeBehavior,RequiredLevel" -Retries 2
}

function Get-RequiredLevel($Spec) {
    $a = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$($Spec.Column)')/Microsoft.Dynamics.CRM.$($Spec.RequiredKind)AttributeMetadata" -Retries 2
    if (-not $a) { return $null }
    return [string]$a.RequiredLevel.Value
}

# Raises every key column to SystemRequired (additive; refused while a row holds a null, see Set-ColumnRequiredLevel).
function Set-KeyColumnsRequired {
    foreach ($s in @($Specs | Where-Object { $_.Required -eq 'SystemRequired' })) {
        Set-ColumnRequiredLevel -Table $Table -Column $s.Column -Level 'SystemRequired' -Kind $s.RequiredKind -Tag 'required SystemRequired' -SkipText 'already SystemRequired'
    }
}

# -- Reads ------------------------------------------------------------------------------------------------------------------------

# The many-to-one relationship of a lookup column, found by the column. $null when the column has none.
function Get-LookupRelationship([string]$Column) {
    $r = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/ManyToOneRelationships?`$select=SchemaName,ReferencedEntity,CascadeConfiguration&`$filter=ReferencingAttribute eq '$Column'" -Retries 2
    return @($r.value) | Select-Object -First 1
}

# Refusals that can be known before the first write: an existing item that does not match the plan stops the run with exit 2.
function Assert-NoConflicts {
    $existing = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')?`$select=LogicalName,OwnershipType,PrimaryNameAttribute" -Retries 2
    if ($existing) {
        Write-Host "  NOTE: table $Table ALREADY EXISTS - verified and completed, not recreated." -ForegroundColor Yellow
        if ($existing.OwnershipType -ne 'UserOwned' -or $existing.PrimaryNameAttribute -ne $PrimaryColumn) {
            throw [EscalationException]::new("$Table exists as $($existing.OwnershipType) with primary name '$($existing.PrimaryNameAttribute)'; expected UserOwned and $PrimaryColumn. Nothing was changed.")
        }
    } else { Write-Host "  table ${Table}: absent" }

    foreach ($ref in @($Specs | Where-Object { $_.Kind -eq 'Lookup' } | ForEach-Object { $_.Target } | Select-Object -Unique)) {
        if (-not (Get-DvOrNull "EntityDefinitions(LogicalName='$ref')?`$select=LogicalName" -Retries 4)) { throw [EscalationException]::new("$ref does not exist in $EnvironmentUrl (a lookup of $Table targets it). Nothing was changed.") }
        Write-Host "  $ref exists"
    }

    foreach ($s in $Specs) {
        $attr = Get-Attr $Table $s.Column
        if (-not $attr) { continue }
        $want = Get-SpecAttributeType $s
        if ($attr.AttributeType -ne $want) { throw [EscalationException]::new("$Table.$($s.Column) exists as $($attr.AttributeType), expected $want. Nothing was changed.") }
        $base = "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$($s.Column)')"
        switch ($s.Kind) {
            'Choice' {
                $options = Get-PicklistOptions $s.Column
                if ($null -eq $options) { throw "$(Get-ChoiceGap $s $null). Nothing was written; re-run when the metadata is readable." }
                $gap = Get-ChoiceGap $s $options
                if ($gap) { throw [EscalationException]::new("$gap. Editing or removing options needs an owner decision.") }
            }
            'Text' {
                $st = Get-DvOrNull "$base/Microsoft.Dynamics.CRM.StringAttributeMetadata?`$select=MaxLength" -Retries 2
                if ($st -and [int]$st.MaxLength -ne $s.Max) { throw [EscalationException]::new("$Table.$($s.Column) has MaxLength $($st.MaxLength), expected $($s.Max). Nothing was changed.") }
            }
            'Lookup' {
                $lk = Get-DvOrNull "$base/Microsoft.Dynamics.CRM.LookupAttributeMetadata?`$select=Targets" -Retries 2
                if ($lk -and $lk.Targets -and (@($lk.Targets) -notcontains $s.Target)) { throw [EscalationException]::new("$Table.$($s.Column) is a lookup to '$(@($lk.Targets) -join ',')', expected '$($s.Target)'. Nothing was changed.") }
                $rel = Get-LookupRelationship $s.Column
                if ($rel) {
                    $gap = Get-CascadeGap $s $rel
                    if ($gap) { throw [EscalationException]::new("$gap. Changing it needs an owner decision. Nothing was changed.") }
                }
            }
            { $_ -in 'DateOnly', 'DateTime' } {
                $gap = Get-DateShapeGap $s (Get-DateMeta $s.Column)
                if ($gap) { throw [EscalationException]::new("$gap. A date column's format or behaviour is not changed by script. Nothing was changed.") }
            }
        }
    }
    foreach ($s in @($Specs | Where-Object { $_.Kind -eq 'Lookup' })) {
        if (-not (Get-Attr $Table $s.Column) -and (Get-DvOrNull "RelationshipDefinitions(SchemaName='$($s.Rel)')")) {
            throw [EscalationException]::new("Relationship $($s.Rel) already exists but $Table.$($s.Column) does not: the name is taken with another meaning. Nothing was changed.")
        }
    }
    if ($existing) {
        $problems = Get-KeyConflicts (Get-Keys $Table)
        if ($problems.Count -gt 0) { throw [EscalationException]::new("$($problems -join '; '). Owner decision needed. Nothing was changed.") }
    }
    Write-Host '  no existing table item conflicts' -ForegroundColor Green
}

# -- Writes -----------------------------------------------------------------------------------------------------------------------

function Add-SpecColumn($Spec) {
    # A create body honours None and ApplicationRequired only; SystemRequired is raised afterwards (Set-KeyColumnsRequired).
    $req = if ($Spec.Required) { 'ApplicationRequired' } else { 'None' }
    switch ($Spec.Kind) {
        'Choice' { Add-LocalChoice -Column $Spec.Column -Schema $Spec.Schema -Display $Spec.Display -Description $Spec.Desc -Labels $Spec.Labels }
        'Text' { Add-Column $Spec.Column (New-StringDef $Spec.Schema $Spec.Display $Spec.Desc $Spec.Max 'Text' $req) 'String' }
        'DateOnly' {
            $def = New-DateOnlyDef $Spec.Schema $Spec.Display $Spec.Desc
            $def.RequiredLevel = @{ Value = $req }
            Add-Column $Spec.Column $def 'DateTime'
        }
        'DateTime' { Add-Column $Spec.Column (New-DateTimeDef $Spec.Schema $Spec.Display $Spec.Desc) 'DateTime' }
        'Lookup' {
            Add-Lookup -Column $Spec.Column -SchemaName $Spec.Schema -RelSchema $Spec.Rel -Target $Spec.Target -Display $Spec.Display -Description $Spec.Desc `
                -Cascade $Spec.Cascade -RequiredLevel $req -MenuBehavior 'DoNotDisplay'
        }
        default { throw "Unknown column kind '$($Spec.Kind)' for $($Spec.Column)." }
    }
}

function Set-TableEntitySetCheck {
    $ent = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')?`$select=EntitySetName" -Retries 4
    if ($ent -and $ent.EntitySetName -cne $ExpectedEntitySet) {
        throw "$Table entity set is '$($ent.EntitySetName)', but this script expects '$ExpectedEntitySet'. Stop: the table was created with another plural name."
    }
}

# ---- gaps (-Verify) ----------------------------------------------------------------------------------------------------------------

# Every way the environment differs from the plan; empty when it matches. Read only.
function Get-SchemaGaps {
    $gaps = [System.Collections.Generic.List[string]]::new()
    $ent = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')?`$select=LogicalName,OwnershipType,PrimaryNameAttribute,EntitySetName" -Retries 4
    if (-not $ent) { $gaps.Add("table $Table does not exist"); return , $gaps }
    if ($ent.OwnershipType -ne 'UserOwned') { $gaps.Add("$Table is $($ent.OwnershipType), expected UserOwned") }
    if ($ent.PrimaryNameAttribute -ne $PrimaryColumn) { $gaps.Add("$Table primary name is '$($ent.PrimaryNameAttribute)', expected $PrimaryColumn") }
    if ($ent.EntitySetName -cne $ExpectedEntitySet) { $gaps.Add("$Table entity set is '$($ent.EntitySetName)', expected '$ExpectedEntitySet'") }
    $nameAttr = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$PrimaryColumn')/Microsoft.Dynamics.CRM.StringAttributeMetadata?`$select=MaxLength" -Retries 2
    if (-not $nameAttr) { $gaps.Add("$Table.$PrimaryColumn does not exist") } elseif ([int]$nameAttr.MaxLength -ne $PrimaryLength) { $gaps.Add("$Table.$PrimaryColumn has MaxLength $($nameAttr.MaxLength), expected $PrimaryLength") }
    foreach ($s in $Specs) {
        $c = $s.Column
        $attr = Get-Attr $Table $c
        if (-not $attr) { $gaps.Add("$Table.$c does not exist"); continue }
        $want = Get-SpecAttributeType $s
        if ($attr.AttributeType -ne $want) { $gaps.Add("$Table.$c is '$($attr.AttributeType)', expected $want"); continue }
        $base = "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$c')"
        switch ($s.Kind) {
            'Choice' { $g = Get-ChoiceGap $s (Get-PicklistOptions $c); if ($g) { $gaps.Add($g) } }
            'Text' {
                $st = Get-DvOrNull "$base/Microsoft.Dynamics.CRM.StringAttributeMetadata?`$select=MaxLength" -Retries 2
                if (-not $st -or [int]$st.MaxLength -ne $s.Max) { $gaps.Add("$Table.$c has MaxLength $($st.MaxLength), expected $($s.Max)") }
            }
            'Lookup' {
                $lk = Get-DvOrNull "$base/Microsoft.Dynamics.CRM.LookupAttributeMetadata?`$select=Targets" -Retries 2
                if (-not $lk -or @($lk.Targets) -notcontains $s.Target) { $gaps.Add("$Table.$c does not target $($s.Target)") }
                $g = Get-CascadeGap $s (Get-LookupRelationship $c); if ($g) { $gaps.Add($g) }
            }
            { $_ -in 'DateOnly', 'DateTime' } { $g = Get-DateShapeGap $s (Get-DateMeta $c); if ($g) { $gaps.Add($g) } }
        }
        if ($s.Required -eq 'SystemRequired') {
            $lvl = Get-RequiredLevel $s
            if ($lvl -ne 'SystemRequired') { $gaps.Add("$Table.$c required level is '$lvl', expected SystemRequired (a key column)") }
        }
    }
    $keys = Get-Keys $Table
    foreach ($p in (Get-KeyConflicts $keys)) { $gaps.Add($p) }
    $key = @($keys | Where-Object { $_.SchemaName -eq $KeySchema }) | Select-Object -First 1
    if (-not $key) { $gaps.Add("alternate key $KeySchema does not exist") }
    elseif ($key.EntityKeyIndexStatus -ne 'Active') { $gaps.Add("alternate key $KeySchema index is '$($key.EntityKeyIndexStatus)', expected Active") }
    return , $gaps
}

function Get-PublishXml { return "<importexportxml><entities><entity>$Table</entity></entities></importexportxml>" }

# -- Run ----------------------------------------------------------------------------------------------------------------------------
Write-Host ""
Write-Host "Rules Engine R1 task 306 - $Table (reminder overrides, snoozes and delivery log)" -ForegroundColor Cyan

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
        if ($EnvironmentUrl -notmatch '^https://[A-Za-z0-9][A-Za-z0-9.-]*$') { throw "-EnvironmentUrl '$EnvironmentUrl' is not an https environment URL." }
        $null = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName 'none' -DryRun -Entity $Table
        $gaps = Get-SchemaGaps
    } catch {
        Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
        exit 1
    }
    if ($gaps.Count -eq 0) {
        Write-Host "PASS: table $Table, its $($Specs.Count) columns and the Active key $KeySchema are as specified." -ForegroundColor Green
        exit 0
    }
    Write-Host "GAPS:" -ForegroundColor Red
    foreach ($g in $gaps) { Write-Host "  $g" -ForegroundColor Red }
    exit 1
}

Write-Host ("Environment: {0}   Solution: {1}   Mode: {2}" -f $EnvironmentUrl, $SolutionUniqueName, $(if ($DryRun) { 'WHATIF (read only, no writes)' } else { 'APPLY' }))
Write-Host ""

try {
    if (-not $DryRun -and $EnvironmentUrl -ne $DevUrl) {
        throw [EscalationException]::new("-Apply runs only against $DevUrl in R1 (project constraint); got $EnvironmentUrl. Use -Verify to check another environment. Nothing was changed.")
    }
    $State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun:$DryRun -Entity $Table
    $script:Created = $State.Created
    $script:Changed = $State.Changed
    $script:Skipped = $State.Skipped
    $script:Planned = $State.Planned

    Write-Host "0. Pre-flight (read only)" -ForegroundColor Cyan
    Assert-NoConflicts

    Write-Host "A. Table $Table (standard, user-owned, primary $PrimaryColumn $PrimaryLength)" -ForegroundColor Cyan
    Add-Table -Table $Table -SchemaName $TableSchema -Display 'Docket Reminder' -Plural 'Docket Reminders' `
        -Description 'A reminder override, snooze or suppression of one docketing Task, or the record that a reminder was delivered. Reminders are computed by the reminder sweep, not stored; a row exists only for these cases. Unique on (Task, offset, due date, recipient key). Written only by the BFF through the server write path. Ids, codes and dates only, never client data (ADR-015).' `
        -PrimaryColumn $PrimaryColumn -PrimarySchema 'sprk_Name' -PrimaryDisplay 'Name' -PrimaryDescription 'Row name built from ids and codes (Task id, offset, due date). Never client data.' -PrimaryLength $PrimaryLength -Ownership UserOwned
    if ($DryRun -and $script:Planned -contains $Table) {
        Write-Host "  WOULD SET $PrimaryColumn max length -> $PrimaryLength and required level -> ApplicationRequired after the create (Dataverse ignores both in the create body)" -ForegroundColor Cyan
    }
    Set-PrimaryNameLength $Table $PrimaryColumn $PrimaryLength
    Set-PrimaryNameRequired $Table $PrimaryColumn
    Set-EbEntity $Table
    if (-not $DryRun) { Set-TableEntitySetCheck }

    $step = 0
    foreach ($group in 'key', 'state', 'delivery') {
        $step++
        Write-Host "A$step. $Table $group columns" -ForegroundColor Cyan
        foreach ($s in @($Specs | Where-Object { $_.Group -eq $group })) {
            Write-Host ("   {0}: {1}" -f $s.Column, (Get-SpecText $s)) -ForegroundColor DarkGray
            Add-SpecColumn $s
        }
    }

    Write-Host "A4. Key columns SystemRequired (a null key column would escape the unique key)" -ForegroundColor Cyan
    Set-KeyColumnsRequired

    Write-Host "B. Alternate key $KeySchema on ($($KeyColumns -join ', '))" -ForegroundColor Cyan
    Add-AlternateKey -Table $Table -Schema $KeySchema -Display 'Task, Offset, Due Date and Recipient' -Attributes $KeyColumns

    Write-Host "Publish" -ForegroundColor Cyan
    if ($DryRun) {
        Write-Host "  WhatIf: publish skipped" -ForegroundColor Cyan
    } else {
        # Entity-scoped (never the tenant-wide publish). Also on a re-run that wrote nothing: an earlier run's publish may not have finished.
        Invoke-Dv -Path 'PublishXml' -Method POST -Body @{ ParameterXml = (Get-PublishXml) } | Out-Null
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
