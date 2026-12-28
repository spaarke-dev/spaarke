<#
.SYNOPSIS
    Rules Engine R1 task 303 (FR-15, FR-24) - creates the sprk_rulesimulation table (impact-preview, simulation and recalculation
    runs) with its field-secured person column and, behind -IncludeStoredFile, the Rules stored-file purposes and parent lookups on
    sprk_storedfile. -PlanOnly lists the plan with no connection, -WhatIf is a read-only dry run against the environment, -Apply writes,
    -Verify checks.

.DESCRIPTION
    WRITTEN ONLY IN TASK 303; NEVER RUN BY IT. The live apply is task 700, with the owner's go. Nothing here has been run against any
    environment: it is proved by the in-memory Pester suite tests/scripts/Deploy-RulesSimulationTable.Tests.ps1.

    Idempotent, additive Dataverse Web API metadata script. Every item is check-then-create; a second -Apply run reports every item
    as skipped and creates nothing. Nothing is ever deleted, renamed, retyped or relabelled, and no row is written. The one change to an
    existing item is column security: a listed column that is not secured is secured, with its two profile rows.

    Section A - table sprk_rulesimulation (user-owned, primary name sprk_name text 200; docs/data-model/sprk_rulesimulation.md):
      sprk_domain            global choice sprk_policydomain   Docketing in R1 (keeps the table open to a second engine domain).
      sprk_kind              choice   Release apply 100000000, Calendar change 100000001, Settings change 100000002,
                                      Rule version 100000003 (reserved for R2), Recalculation 100000004 (task 413 stores its change sets here).
      sprk_status            choice   Queued 100000000, Running 100000001, Completed 100000002, Failed 100000003, Cancelled 100000004.
      sprk_processingjob     lookup -> sprk_processingjob   The run record (task 401 run-record pattern).
      sprk_releasefrom       lookup -> sprk_ruleset         The applied rules release compared from (empty for a first rules release).
      sprk_releaseto         lookup -> sprk_ruleset         The candidate rules release.
      sprk_settingsversion   lookup -> sprk_policyversion   The settings version the run used (an ORG-level version only; the BFF refuses a
                                                            matter-scoped one: a citation, not a filing parent - uac-r2 condition a).
      sprk_createdcount, sprk_changedcount, sprk_supersededcount, sprk_unchangedcount, sprk_heldcount, sprk_errorcount   whole numbers.
      sprk_reportfile        lookup -> sprk_storedfile      The per-line JSON diff (a file, not rows). Its audience must be no wider than
                                                            the simulation's (uac-r2 condition b).
      sprk_completedon       date and time
      sprk_createdbyperson   lookup -> systemuser           Stamped by the BFF (createdby is the BFF application user). FIELD-SECURED:
                                                            the writer profile reads, creates and updates, the reader profile reads.
    Every lookup is RemoveLink and shows no entry in the target's Related menu. sprk_createdbyperson is the only field-secured column.
    The other columns rest on the table's rights (nobody but the BFF application user holds Create or Write on this table; the security
    role change, listed in the data-model doc, is applied by task 700), on the BFF code, which refuses every other writer
    (RecordTableRules writer-only; owner from IRecordOwnershipResolver, no parents), and on the settings apply's preview check
    (DocketingSettingsService.CheckPreviewAsync: the row was created and last changed by the BFF's own identity, on nobody's behalf).

    Column security needs the two profiles (parameters below). They are checked before anything is written, in -WhatIf, -Apply and
    -Verify, with or without -IncludeStoredFile. A failed grant sets a column this run secured back and exits 1; a column that stays
    secured without its rows is named, exits 1, and a re-run adds the rows.

    Section C - sprk_storedfile (ONLY with -IncludeStoredFile; the table belongs to ebilling-r1, which reviewed this on 2026-12-08):
      purposes 100000005 "Rules release bundle" and 100000006 "Rules simulation report" on the global choice sprk_storedfilepurpose,
      on top of ebilling's 100000000-100000003 and data-onboarding's 100000004 "Import report" (which must already exist: this script never
      inserts it, and refuses when it is missing so the values keep the order Deploy-EbillingStoredFileSchema.ps1 lists them in), and the
      two parent lookups sprk_ruleset and sprk_rulesimulation (RemoveLink, field-secured like the other parents: the writer profile
      reads, creates and updates, the reader profile reads). Without the switch the section is only reported as SKIPPED.

    CONFLICTS (exit 2, nothing further changed): a same-name column of another type, a choice with other options, a lookup to another
    table, an existing table with another ownership or primary name, a purpose value taken by another label, a purpose list with values
    this task does not know, 100000004 missing.

    Publish is entity-scoped (PublishXml for the touched tables and, with -IncludeStoredFile, the purpose choice; never the tenant-wide
    publish). Every -Apply run publishes, also when nothing was created, so a first run whose publish did not finish is healed by a re-run.

    ADR-002: no plugin, business rule, calculated or rollup column, or flow. No form, view or ribbon is created: the table is written and
    read through the BFF only.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Defaults to $env:DATAVERSE_URL, else the dev environment. -Apply is refused for any other URL
    (R1 constraint); the read-only modes accept any https environment.

.PARAMETER SolutionUniqueName
    Unmanaged solution the created components are added to. Default SpaarkeMaster (the solution that holds the ebilling and intake tables).

.PARAMETER Apply
    Write: create the table and the columns, secure sprk_createdbyperson with its profile rows and (with -IncludeStoredFile) add the
    stored-file items, then publish.

.PARAMETER Verify
    Read-only check with a pass / fail exit code; names every gap. Cannot be combined with another mode.

.PARAMETER PlanOnly
    Prints the full plan and exits 0. Makes NO connection: no token, no request. Cannot be combined with another mode.

.PARAMETER IncludeStoredFile
    Also run section C. Needs ebilling-r1's agreement (given in the 2026-12-08 review, notes/policy-store-fit.md 10.3) and the stored-file
    code change (StoredFileContracts parent kinds, purposes, reconcile job) in the same release.

.PARAMETER ReaderProfileName
    Field security profile that reads the secured columns (sprk_createdbyperson; with section C, the stored-file parents). Default:
    uac-r2's "Spaarke BFF-Managed Field Readers".

.PARAMETER WriterProfileName
    Field security profile that creates / updates them. Default: uac-r2's "Spaarke BFF-Managed Field Writers".

.EXAMPLE
    pwsh scripts/rules/Deploy-RulesSimulationTable.ps1 -PlanOnly -IncludeStoredFile
    pwsh scripts/rules/Deploy-RulesSimulationTable.ps1 -WhatIf -IncludeStoredFile
    pwsh scripts/rules/Deploy-RulesSimulationTable.ps1 -Apply -IncludeStoredFile     # task 700, with the owner's go; run it twice
    pwsh scripts/rules/Deploy-RulesSimulationTable.ps1 -Verify -IncludeStoredFile

.NOTES
    Project: spaarke-rules-engine-r1, task 303. Dataverse helpers: scripts/ebilling/EbillingSchema.psm1 (shared; do not copy them).
    Pattern: scripts/rules/Deploy-RulesEventSchema.ps1 (modes), scripts/dataverse/Setup-OnboardingBatchSchema.ps1 on the
    work/spaarke-data-onboarding-r1 branch (new table, purpose option, secured stored-file parent), scripts/Deploy-NotificationOutboxEntity.ps1.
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
    [switch]$PlanOnly,
    [switch]$IncludeStoredFile,
    [string]$ReaderProfileName = 'Spaarke BFF-Managed Field Readers',
    [string]$WriterProfileName = 'Spaarke BFF-Managed Field Writers'
)

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$DevUrl = 'https://spaarkedev1.crm.dynamics.com'
$DryRun = [bool]$WhatIfPreference
$modes = @(@($DryRun, [bool]$Apply, [bool]$Verify, [bool]$PlanOnly) | Where-Object { $_ })
if ($modes.Count -eq 0) { throw 'Choose a mode: -PlanOnly (list, no connection), -WhatIf (read-only dry run), -Apply (write) or -Verify (check).' }
if ($modes.Count -gt 1) { throw '-PlanOnly, -WhatIf, -Apply and -Verify are separate modes: choose one.' }

# -- Constants ----------------------------------------------------------------------------------------------------------------
$Table = 'sprk_rulesimulation'
$TableSchema = 'sprk_RuleSimulation'
$ExpectedEntitySet = 'sprk_rulesimulations'   # Dataverse appends 's'; the BFF's StoredFileSchema / contracts pin it (task 414, 210)
$PrimaryColumn = 'sprk_name'
$PrimaryLength = 200
$StoredFile = 'sprk_storedfile'
$DomainChoice = 'sprk_policydomain'
$PurposeChoice = 'sprk_storedfilepurpose'

# The values already on sprk_storedfilepurpose that this script never changes: ebilling-r1's four and data-onboarding-r1's Import report.
# Plain hashtables on purpose: an [ordered] dictionary treats an int index as a position, not a key.
$KnownPurposes = @{ 100000000 = 'Procedure source'; 100000001 = 'Invoice PDF'; 100000002 = 'Invoice supporting file'; 100000003 = 'Export file'; 100000004 = 'Import report' }
# The values this task adds, in value order (the same order Deploy-EbillingStoredFileSchema.ps1 lists them in).
$NewPurposes = @{ 100000005 = 'Rules release bundle'; 100000006 = 'Rules simulation report' }
$KnownPurposeValues = @($KnownPurposes.Keys | Sort-Object)
$NewPurposeValues = @($NewPurposes.Keys | Sort-Object)

# The closed list of table columns. One source for -PlanOnly, -WhatIf / -Apply and -Verify.
# Kind: GlobalChoice (OptionSet), Choice (Labels, values 100000000 upward in this order), Lookup (Target, Rel; Secured), Whole, DateTime.
$Specs = @(
    @{ Group = 'identity'; Kind = 'GlobalChoice'; Column = 'sprk_domain'; Schema = 'sprk_Domain'; Display = 'Domain'; OptionSet = $DomainChoice
        Desc = 'Rule domain of the run. Docketing in R1; the global choice sprk_policydomain keeps the table open to a second engine domain. Written only by the BFF.' }
    @{ Group = 'identity'; Kind = 'Choice'; Column = 'sprk_kind'; Schema = 'sprk_Kind'; Display = 'Kind'
        Labels = @('Release apply', 'Calendar change', 'Settings change', 'Rule version', 'Recalculation')
        Desc = 'What the run previews or records: a rules release apply, a calendar change, a settings change, a rule version (reserved for R2) or a recalculation change set. Written only by the BFF.' }
    @{ Group = 'identity'; Kind = 'Choice'; Column = 'sprk_status'; Schema = 'sprk_Status'; Display = 'Status'
        Labels = @('Queued', 'Running', 'Completed', 'Failed', 'Cancelled')
        Desc = 'Where the run stands. Written only by the BFF job.' }
    @{ Group = 'references'; Kind = 'Lookup'; Column = 'sprk_processingjob'; Schema = 'sprk_ProcessingJob'; Display = 'Processing Job'; Target = 'sprk_processingjob'
        Rel = 'sprk_rulesimulation_processingjob'
        Desc = 'The run record of the job that produced this run (the task 401 run-record pattern). REMOVELINK. Written only by the BFF.' }
    @{ Group = 'references'; Kind = 'Lookup'; Column = 'sprk_releasefrom'; Schema = 'sprk_ReleaseFrom'; Display = 'Rules Release From'; Target = 'sprk_ruleset'
        Rel = 'sprk_rulesimulation_releasefrom'
        Desc = 'The applied rules release this run compared from (its manifest row); empty for a first rules release. REMOVELINK. Written only by the BFF.' }
    @{ Group = 'references'; Kind = 'Lookup'; Column = 'sprk_releaseto'; Schema = 'sprk_ReleaseTo'; Display = 'Rules Release To'; Target = 'sprk_ruleset'
        Rel = 'sprk_rulesimulation_releaseto'
        Desc = 'The candidate rules release (its manifest row). REMOVELINK. Written only by the BFF.' }
    @{ Group = 'references'; Kind = 'Lookup'; Column = 'sprk_settingsversion'; Schema = 'sprk_SettingsVersion'; Display = 'Settings Version'; Target = 'sprk_policyversion'
        Rel = 'sprk_rulesimulation_settingsversion'
        Desc = 'The docketing settings version the run used. An organization-level version only: the BFF refuses a matter-scoped one. A citation, not a filing parent. REMOVELINK. Written only by the BFF.' }
    @{ Group = 'counts'; Kind = 'Whole'; Column = 'sprk_createdcount'; Schema = 'sprk_CreatedCount'; Display = 'Created Count'
        Desc = 'Tasks the run would create or created. A count only. Written only by the BFF job.' }
    @{ Group = 'counts'; Kind = 'Whole'; Column = 'sprk_changedcount'; Schema = 'sprk_ChangedCount'; Display = 'Changed Count'
        Desc = 'Tasks whose dates or fields would change. A count only. Written only by the BFF job.' }
    @{ Group = 'counts'; Kind = 'Whole'; Column = 'sprk_supersededcount'; Schema = 'sprk_SupersededCount'; Display = 'Superseded Count'
        Desc = 'Tasks that would be superseded. A count only. Written only by the BFF job.' }
    @{ Group = 'counts'; Kind = 'Whole'; Column = 'sprk_unchangedcount'; Schema = 'sprk_UnchangedCount'; Display = 'Unchanged Count'
        Desc = 'Tasks the run found unchanged. A count only. Written only by the BFF job.' }
    @{ Group = 'counts'; Kind = 'Whole'; Column = 'sprk_heldcount'; Schema = 'sprk_HeldCount'; Display = 'Held Count'
        Desc = 'Changes held for a person to accept because the Task was edited or accepted (FR-17). A count only. Written only by the BFF job.' }
    @{ Group = 'counts'; Kind = 'Whole'; Column = 'sprk_errorcount'; Schema = 'sprk_ErrorCount'; Display = 'Error Count'
        Desc = 'Items the run could not evaluate ("cannot evaluate"). A count only. Written only by the BFF job.' }
    @{ Group = 'report'; Kind = 'Lookup'; Column = 'sprk_reportfile'; Schema = 'sprk_ReportFile'; Display = 'Report File'; Target = $StoredFile
        Rel = 'sprk_rulesimulation_reportfile'
        Desc = 'The per-line JSON diff, a stored file (purpose Rules simulation report), not rows. Its audience is no wider than this run''s. REMOVELINK. Written only by the BFF.' }
    @{ Group = 'report'; Kind = 'DateTime'; Column = 'sprk_completedon'; Schema = 'sprk_CompletedOn'; Display = 'Completed On'
        Desc = 'When the run finished (explicit DateTimeBehavior UserLocal); empty until it has. Written only by the BFF job.' }
    # Secured: the one field-secured column (writer profile read/create/update, reader profile read). The other columns rest on the table's
    # rights plus the settings apply's preview check (DocketingSettingsService.CheckPreviewAsync).
    # Task 414 (the preview writer): stamp this column on the server from the caller, in the create, never from a request value.
    @{ Group = 'report'; Kind = 'Lookup'; Column = 'sprk_createdbyperson'; Schema = 'sprk_CreatedByPerson'; Display = 'Created By (Person)'; Target = 'systemuser'; Secured = $true
        Rel = 'sprk_systemuser_sprk_rulesimulation_createdbyperson'
        Desc = 'The person who asked for the run, resolved server-side (createdby is the BFF application user). REMOVELINK. Written only by the BFF.' }
)

$SecuredSpecs = @($Specs | Where-Object { $_.Secured })

# Section C: the two parent lookups on sprk_storedfile (same shape as sprk_procedureversion / sprk_invoice / sprk_billingexport).
$StoredFileParents = @(
    @{ Column = 'sprk_ruleset'; Schema = 'sprk_RuleSet'; Target = 'sprk_ruleset'; Rel = 'sprk_storedfile_ruleset_ruleset'; Display = 'Rule Set'
        Desc = 'Parent, for a rules release bundle file (purpose Rules release bundle): the release''s manifest row. Exactly one parent lookup is set on a row (enforced by the BFF). REMOVELINK: a manifest row deleted outside the BFF leaves the row for the orphan reconcile, which reads the parent from the blob path. Written only by the BFF (field-secured).' }
    @{ Column = 'sprk_rulesimulation'; Schema = 'sprk_RuleSimulation'; Target = $Table; Rel = 'sprk_storedfile_rulesimulation_rulesimulation'; Display = 'Rule Simulation'
        Desc = 'Parent, for a simulation report file (purpose Rules simulation report). Exactly one parent lookup is set on a row (enforced by the BFF). REMOVELINK: a run deleted outside the BFF leaves the row for the orphan reconcile, which reads the parent from the blob path. Written only by the BFF (field-secured).' }
)

function Get-SpecAttributeType($Spec) {
    switch ($Spec.Kind) {
        'GlobalChoice' { return 'Picklist' }
        'Choice' { return 'Picklist' }
        'Lookup' { return 'Lookup' }
        'Whole' { return 'Integer' }
        'DateTime' { return 'DateTime' }
        default { throw "Unknown column kind '$($Spec.Kind)' for $($Spec.Column)." }
    }
}

function Get-SpecText($Spec) {
    switch ($Spec.Kind) {
        'GlobalChoice' { return "choice, global set $($Spec.OptionSet)" }
        'Choice' {
            $pairs = for ($i = 0; $i -lt $Spec.Labels.Count; $i++) { '{0}={1}' -f (100000000 + $i), $Spec.Labels[$i] }
            return 'choice: ' + ($pairs -join ', ')
        }
        'Lookup' { return "lookup -> $($Spec.Target), relationship $($Spec.Rel), delete = RemoveLink$(if ($Spec.Secured) { ', field-secured (writer read/create/update, reader read)' })" }
        'Whole' { return 'whole number 0 to 2147483647' }
        'DateTime' { return 'date and time (UserLocal)' }
        default { throw "Unknown column kind '$($Spec.Kind)' for $($Spec.Column)." }
    }
}

# The plan, with no connection at all. Pure.
function Write-Plan {
    Write-Host "Plan for $Table (no connection made)" -ForegroundColor Cyan
    Write-Host "   0. table $Table (schema $TableSchema), user-owned, primary name $PrimaryColumn text $PrimaryLength, entity set $ExpectedEntitySet"
    $n = 0
    foreach ($s in $Specs) {
        $n++
        Write-Host ("  {0,2}. {1,-22} {2,-12} {3}" -f $n, $s.Column, $s.Kind, (Get-SpecText $s))
    }
    if ($IncludeStoredFile) {
        foreach ($v in $NewPurposeValues) {
            $n++
            Write-Host ("  {0,2}. option {1}: add {2} = {3} (needs {4} = Import report already present)" -f $n, $PurposeChoice, $v, $NewPurposes[$v], 100000004)
        }
        foreach ($p in $StoredFileParents) {
            $n++
            Write-Host ("  {0,2}. {1}.{2,-20} lookup -> {3}, relationship {4}, delete = RemoveLink, field-secured (writer read/create/update, reader read)" -f $n, $StoredFile, $p.Column, $p.Target, $p.Rel)
        }
    } else {
        Write-Host "  --  section C ($StoredFile purposes and parent lookups) is OFF: pass -IncludeStoredFile to include it."
    }
    Write-Host "  Publish: PublishXml for $Table$(if ($IncludeStoredFile) { ", $StoredFile and $PurposeChoice" }) only, on every -Apply run."
}

# -- Pure decisions (no connection) ---------------------------------------------------------------------------------------------

# The options of a local or global choice as value + label pairs (read only). $null when they could not be read.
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

# Pure. What the purpose step does given the options of sprk_storedfilepurpose: a hashtable { Insert = @(values to add) }, or throws an
# EscalationException. The known five must be exactly as listed (100000004 included); each new value is absent (insert), or present with
# its label (skip); a new value taken by another label, a new label at another value or any value this task does not know is an escalation.
function Get-PurposeDecision($Options) {
    foreach ($k in $KnownPurposeValues) {
        $cur = @($Options | Where-Object { $_.Value -eq $k }) | Select-Object -First 1
        if (-not $cur) {
            $extra = if ($k -eq 100000004) { " Data-onboarding's Import report must exist first, so the values keep the order Deploy-EbillingStoredFileSchema.ps1 lists them in." } else { '' }
            throw [EscalationException]::new("$PurposeChoice value $k '$($KnownPurposes[$k])' is missing.$extra Nothing was changed.")
        }
        if ($cur.Label -ne $KnownPurposes[$k]) { throw [EscalationException]::new("$PurposeChoice value $k is '$($cur.Label)', expected '$($KnownPurposes[$k])' (other code mirrors these values). Nothing was changed.") }
    }
    $insert = @()
    foreach ($v in $NewPurposeValues) {
        $label = $NewPurposes[$v]
        $byValue = @($Options | Where-Object { $_.Value -eq $v }) | Select-Object -First 1
        $byLabel = @($Options | Where-Object { $_.Label -eq $label }) | Select-Object -First 1
        if ($byLabel -and $byLabel.Value -ne $v) { throw [EscalationException]::new("$PurposeChoice already has the label '$label' at value $($byLabel.Value), not $v. Other code mirrors these values: owner decision needed. Nothing was changed.") }
        if ($byValue) {
            if ($byValue.Label -ne $label) { throw [EscalationException]::new("$PurposeChoice value $v is already taken by '$($byValue.Label)', not '$label'. Owner decision needed. Nothing was changed.") }
        } else { $insert += $v }
    }
    $unknown = @($Options | Where-Object { $_.Value -notin $KnownPurposes.Keys -and $_.Value -notin $NewPurposes.Keys })
    if ($unknown.Count -gt 0) { throw [EscalationException]::new("$PurposeChoice has values this task does not know: $(($unknown | ForEach-Object { "$($_.Value)=$($_.Label)" }) -join ', '). Nothing was changed.") }
    return @{ Insert = $insert }
}

# -- Reads ------------------------------------------------------------------------------------------------------------------------

function Get-PurposeOptions {
    $os = Get-DvOrNull "GlobalOptionSetDefinitions(Name='$PurposeChoice')/Microsoft.Dynamics.CRM.OptionSetMetadata" -Retries 4
    if (-not $os) { return $null }
    return , @($os.Options | Sort-Object Value | ForEach-Object { [pscustomobject]@{ Value = [int]$_.Value; Label = [string]$_.Label.UserLocalizedLabel.Label } })
}

# The many-to-one relationship of a lookup column, found by the column. $null when the column has none.
function Get-LookupRelationship([string]$OnTable, [string]$Column) {
    $r = Get-DvOrNull "EntityDefinitions(LogicalName='$OnTable')/ManyToOneRelationships?`$select=SchemaName,ReferencedEntity,CascadeConfiguration&`$filter=ReferencingAttribute eq '$Column'" -Retries 2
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

    foreach ($ref in @($Specs | Where-Object { $_.Kind -eq 'Lookup' } | ForEach-Object { $_.Target } | Where-Object { $_ -ne $Table } | Select-Object -Unique)) {
        if (-not (Get-DvOrNull "EntityDefinitions(LogicalName='$ref')?`$select=LogicalName" -Retries 4)) { throw [EscalationException]::new("$ref does not exist in $EnvironmentUrl (a lookup of $Table targets it). Nothing was changed.") }
        Write-Host "  $ref exists"
    }
    if (-not (Get-DvOrNull "GlobalOptionSetDefinitions(Name='$DomainChoice')/Microsoft.Dynamics.CRM.OptionSetMetadata" -Retries 4)) {
        throw [EscalationException]::new("Global choice $DomainChoice does not exist in $EnvironmentUrl (sprk_domain binds to it). Nothing was changed.")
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
            'GlobalChoice' {
                $pk = Get-DvOrNull "$base/Microsoft.Dynamics.CRM.PicklistAttributeMetadata?`$select=LogicalName&`$expand=OptionSet(`$select=Name,IsGlobal)" -Retries 2
                if (-not $pk.OptionSet.IsGlobal -or $pk.OptionSet.Name -ne $s.OptionSet) { throw [EscalationException]::new("$Table.$($s.Column) is a picklist bound to '$($pk.OptionSet.Name)' (global: $($pk.OptionSet.IsGlobal)), expected the global choice $($s.OptionSet). Nothing was changed.") }
            }
            'Lookup' {
                $lk = Get-DvOrNull "$base/Microsoft.Dynamics.CRM.LookupAttributeMetadata?`$select=Targets" -Retries 2
                if ($lk -and $lk.Targets -and (@($lk.Targets) -notcontains $s.Target)) { throw [EscalationException]::new("$Table.$($s.Column) is a lookup to '$(@($lk.Targets) -join ',')', expected '$($s.Target)'. Nothing was changed.") }
                $rel = Get-LookupRelationship $Table $s.Column
                if ($rel -and [string]$rel.CascadeConfiguration.Delete -ne 'RemoveLink') { throw [EscalationException]::new("$Table.$($s.Column) ($($rel.SchemaName)) has delete behaviour '$($rel.CascadeConfiguration.Delete)', expected RemoveLink. Changing it needs an owner decision; not changed. Nothing was changed.") }
            }
        }
    }
    foreach ($s in @($Specs | Where-Object { $_.Kind -eq 'Lookup' })) {
        if (-not (Get-Attr $Table $s.Column) -and (Get-DvOrNull "RelationshipDefinitions(SchemaName='$($s.Rel)')")) {
            throw [EscalationException]::new("Relationship $($s.Rel) already exists but $Table.$($s.Column) does not: the name is taken with another meaning. Nothing was changed.")
        }
    }
    foreach ($s in $SecuredSpecs) { $null = Get-LookupSecurityState $Table $s.Column }
    Write-Host '  no existing table item conflicts' -ForegroundColor Green
}

function Assert-StoredFileNoConflicts {
    if (-not (Get-DvOrNull "EntityDefinitions(LogicalName='$StoredFile')?`$select=LogicalName" -Retries 4)) { throw [EscalationException]::new("$StoredFile does not exist in $EnvironmentUrl (ebilling-r1's schema must exist first). Nothing was changed.") }
    $options = Get-PurposeOptions
    if (-not $options) { throw [EscalationException]::new("Global choice $PurposeChoice does not exist in $EnvironmentUrl (ebilling-r1's schema must exist first). Nothing was changed.") }
    Write-Host "  ${PurposeChoice}: $(($options | ForEach-Object { "$($_.Value)=$($_.Label)" }) -join ', ')"
    $null = Get-PurposeDecision $options
    foreach ($p in $StoredFileParents) {
        $attr = Get-Attr $StoredFile $p.Column
        if ($attr) {
            if ($attr.AttributeType -ne 'Lookup') { throw [EscalationException]::new("$StoredFile.$($p.Column) exists as $($attr.AttributeType), expected a lookup. Nothing was changed.") }
            $rel = Get-LookupRelationship $StoredFile $p.Column
            if ($rel -and ($rel.ReferencedEntity -ne $p.Target -or [string]$rel.CascadeConfiguration.Delete -ne 'RemoveLink')) {
                throw [EscalationException]::new("$StoredFile.$($p.Column) exists targeting '$($rel.ReferencedEntity)' with delete '$($rel.CascadeConfiguration.Delete)'; expected $($p.Target) / RemoveLink. Nothing was changed.")
            }
        }
        elseif (Get-DvOrNull "RelationshipDefinitions(SchemaName='$($p.Rel)')") {
            throw [EscalationException]::new("Relationship $($p.Rel) already exists but $StoredFile.$($p.Column) does not: the name is taken with another meaning. Nothing was changed.")
        }
    }
    Write-Host '  no existing stored-file item conflicts' -ForegroundColor Green
}

# -- Writes -----------------------------------------------------------------------------------------------------------------------

function New-WholeNumberDef([string]$Schema, [string]$Display, [string]$Description) {
    return @{
        '@odata.type' = 'Microsoft.Dynamics.CRM.IntegerAttributeMetadata'
        SchemaName    = $Schema
        DisplayName   = New-Label $Display
        Description   = New-Label $Description
        RequiredLevel = @{ Value = 'None' }
        Format        = 'None'
        MinValue      = 0
        MaxValue      = 2147483647
    }
}

# A column bound to an existing GLOBAL choice (check-then-create; an existing one must already be bound to it).
function Add-GlobalChoiceColumn([string]$Column, [string]$Schema, [string]$Display, [string]$Description, [string]$OptionSetName) {
    $bind = '/GlobalOptionSetDefinitions(00000000-0000-0000-0000-000000000000)'
    if (-not $DryRun -and -not (Get-Attr $Table $Column)) {
        $os = Get-DvOrNull "GlobalOptionSetDefinitions(Name='$OptionSetName')/Microsoft.Dynamics.CRM.OptionSetMetadata" -Retries 12
        if (-not $os) { throw "Global option set $OptionSetName is not readable; cannot create $Table.$Column." }
        $bind = "/GlobalOptionSetDefinitions($($os.MetadataId))"
    }
    Add-Column -Column $Column -ExpectedType 'Picklist' -Definition @{
        '@odata.type'                = 'Microsoft.Dynamics.CRM.PicklistAttributeMetadata'
        SchemaName                   = $Schema
        DisplayName                  = New-Label $Display
        Description                  = New-Label $Description
        RequiredLevel                = @{ Value = 'None' }
        'GlobalOptionSet@odata.bind' = $bind
    }
}

function Add-SpecColumn($Spec) {
    switch ($Spec.Kind) {
        'GlobalChoice' { Add-GlobalChoiceColumn $Spec.Column $Spec.Schema $Spec.Display $Spec.Desc $Spec.OptionSet }
        'Choice' { Add-LocalChoice -Column $Spec.Column -Schema $Spec.Schema -Display $Spec.Display -Description $Spec.Desc -Labels $Spec.Labels }
        'Whole' { Add-Column $Spec.Column (New-WholeNumberDef $Spec.Schema $Spec.Display $Spec.Desc) 'Integer' }
        'DateTime' { Add-Column $Spec.Column (New-DateTimeDef $Spec.Schema $Spec.Display $Spec.Desc) 'DateTime' }
        'Lookup' {
            Add-Lookup -Column $Spec.Column -SchemaName $Spec.Schema -RelSchema $Spec.Rel -Target $Spec.Target -Display $Spec.Display -Description $Spec.Desc `
                -DeleteBehavior 'RemoveLink' -MenuBehavior 'DoNotDisplay'
        }
        default { throw "Unknown column kind '$($Spec.Kind)' for $($Spec.Column)." }
    }
}

function Add-OptionValue([hashtable]$Body, [string]$Tally, [string]$Description) {
    if ($DryRun) { $script:Created.Add($Tally); Write-Host "  WOULD INSERT option $Description" -ForegroundColor Cyan; return }
    try {
        Invoke-Dv -Path 'InsertOptionValue' -Method POST -Body $Body -ExtraHeaders @{ 'MSCRM.SolutionUniqueName' = $SolutionUniqueName } | Out-Null
    }
    catch {
        if (-not (Test-DuplicateRefusal $_.Exception.Message -Loose)) { throw }
        $script:Skipped.Add($Tally); Write-Host "  skipped  option $Description (exists, found via create refusal)" -ForegroundColor Yellow
        return
    }
    $script:Created.Add($Tally); Write-Host "  INSERTED option $Description" -ForegroundColor Green
}

function Set-TableEntitySetCheck {
    $ent = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')?`$select=EntitySetName" -Retries 4
    if ($ent -and $ent.EntitySetName -cne $ExpectedEntitySet) {
        throw "$Table entity set is '$($ent.EntitySetName)', but the BFF pins '$ExpectedEntitySet'. Fix the constant before any release, or set the entity set name (a full PUT, supported before any code uses it) as Setup-OnboardingBatchSchema.ps1 does."
    }
}

# ---- field security of the secured lookups: sprk_createdbyperson, and the stored-file parents of section C ----
# (copied from Setup-OnboardingBatchSchema.ps1 / Deploy-EbillingStoredFileSchema.ps1)

$script:ReaderId = $null
$script:WriterId = $null

function Get-ProfileByName([string]$Name) {
    $safe = $Name.Replace("'", "''")
    return @((Invoke-Dv "fieldsecurityprofiles?`$select=fieldsecurityprofileid,name&`$filter=name eq '$safe'").value)
}

# The profile pair must exist exactly once each; the writer must hold an application user and no human or team (membership IS the lock).
# This script never creates a profile and never changes a member. A member is named by its id only.
function Test-ProfilePreconditions {
    $problems = [System.Collections.Generic.List[string]]::new()
    $readers = Get-ProfileByName $ReaderProfileName
    if ($readers.Count -ne 1) { $problems.Add("$($readers.Count) profiles are named '$ReaderProfileName' - exactly one is required (uac-r2 creates it)") } else { $script:ReaderId = $readers[0].fieldsecurityprofileid }
    $writers = Get-ProfileByName $WriterProfileName
    if ($writers.Count -ne 1) { $problems.Add("$($writers.Count) profiles are named '$WriterProfileName' - exactly one is required (uac-r2 creates it)") }
    else {
        $script:WriterId = $writers[0].fieldsecurityprofileid
        $members = @((Invoke-Dv "fieldsecurityprofiles($($script:WriterId))/systemuserprofiles_association?`$select=systemuserid,applicationid").value)
        if (@($members | Where-Object { $_.applicationid }).Count -eq 0) { $problems.Add("'$WriterProfileName' holds no BFF application user: the BFF could not write the secured lookups") }
        foreach ($h in @($members | Where-Object { -not $_.applicationid })) { $problems.Add("'$WriterProfileName' has a HUMAN member '$($h.systemuserid)' - only the BFF may write these columns") }
        foreach ($t in @((Invoke-Dv "fieldsecurityprofiles($($script:WriterId))/teamprofiles_association?`$select=teamid").value)) { $problems.Add("'$WriterProfileName' has TEAM '$($t.teamid)' as a member") }
    }
    if ($problems.Count -gt 0) { throw [EscalationException]::new("Field security profile preconditions failed (nothing was written):`n    - " + ($problems -join "`n    - ")) }
    Write-Host "  field security profiles: reader '$ReaderProfileName', writer '$WriterProfileName' (reused; members are never changed)"
}

function Get-FieldPermission([string]$ProfileId, [string]$OnTable, [string]$Column) {
    return @((Invoke-Dv "fieldpermissions?`$select=fieldpermissionid,canread,cancreate,canupdate&`$filter=_fieldsecurityprofileid_value eq $ProfileId and entityname eq '$OnTable' and attributelogicalname eq '$Column'").value) | Select-Object -First 1
}

function Grant-FieldPermission([string]$ProfileId, [string]$OnTable, [string]$Column, [int]$Write) {
    # Securing propagates asynchronously: a grant right after it can be refused 0x8004f508 "... is NOT secured". Retry that one error.
    for ($attempt = 1; ; $attempt++) {
        try {
            Invoke-Dv -Path 'fieldpermissions' -Method POST -Body @{
                entityname = $OnTable; attributelogicalname = $Column
                canread = 4; cancreate = $Write; canupdate = $Write
                'fieldsecurityprofileid@odata.bind' = "/fieldsecurityprofiles($ProfileId)"
            } | Out-Null
            return
        }
        catch {
            if ("$($_.Exception.Message)" -notmatch '0x8004f508' -or $attempt -ge 12) { throw }
            Write-Host "    $OnTable.$Column not yet seen as secured by the field-permission service; retrying ($attempt/12)..."
            Start-Sleep -Seconds 5
        }
    }
}

function Set-LookupSecured([string]$OnTable, [string]$Column, [bool]$Value) {
    $path = "EntityDefinitions(LogicalName='$OnTable')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.LookupAttributeMetadata"
    $a = Get-DvOrNull $path -Retries 4
    if (-not $a) { throw "$OnTable.$Column was not found (lookup)." }
    $a.IsSecured = $Value
    Invoke-WhilePropagating { Invoke-Dv -Path $path -Method PUT -Body $a -ExtraHeaders @{ 'MSCRM.MergeLabels' = 'true' } | Out-Null }
}

# The two rows every secured column has: the writer profile reads, creates and updates, the reader profile reads.
function Get-ProfileGrants {
    return @(@{ Id = $script:WriterId; Name = $WriterProfileName; Write = 4 }, @{ Id = $script:ReaderId; Name = $ReaderProfileName; Write = 0 })
}

# Read only. $null when the column does not exist; else whether it still has to be secured and which grants it has or lacks. A column that
# cannot be secured, or a row with other rights, is an escalation. Test-ProfilePreconditions must have run (it reads the profile ids).
function Get-LookupSecurityState([string]$OnTable, [string]$Column) {
    $tag = "$OnTable.$Column"
    $attr = Get-Attr $OnTable $Column 'LogicalName,AttributeType,IsSecured,CanBeSecuredForRead,CanBeSecuredForCreate,CanBeSecuredForUpdate'
    if (-not $attr) { return $null }
    if (-not ($attr.CanBeSecuredForRead -and $attr.CanBeSecuredForCreate -and $attr.CanBeSecuredForUpdate)) {
        throw [EscalationException]::new("$tag cannot be secured for read, create and update. Owner decision needed.")
    }
    $present = @(); $missing = @()
    foreach ($g in (Get-ProfileGrants)) {
        $perm = Get-FieldPermission $g.Id $OnTable $Column
        if (-not $perm) { $missing += $g; continue }
        if ($perm.canread -ne 4 -or $perm.cancreate -ne $g.Write -or $perm.canupdate -ne $g.Write) {
            throw [EscalationException]::new("$($g.Name) on $tag is read=$($perm.canread) create=$($perm.cancreate) update=$($perm.canupdate); expected read=4 create=$($g.Write) update=$($g.Write). Not changed by script.")
        }
        $present += $g
    }
    return @{ NeedSecure = -not $attr.IsSecured; Present = $present; Missing = $missing }
}

# Secures $OnTable.$Column and grants the writer (read/create/update) and reader (read) rows. A failure while securing or granting reverts a
# column this run secured to unsecured so no reader is left masked (the same safety rule as the ebilling script); a column that was already
# secured stays so, is named, and a re-run adds its rows.
function Invoke-LookupSecurity([string]$OnTable, [string]$Column) {
    $tag = "$OnTable.$Column"
    $state = Get-LookupSecurityState $OnTable $Column
    $grants = Get-ProfileGrants
    if (-not $state) {
        if (-not $DryRun) { throw "$tag is missing after its create; cannot secure it." }
        $script:Changed.Add("secure $tag")
        Write-Host "  WOULD SECURE $tag after it is created, then grant: $(($grants | ForEach-Object { "$($_.Name) (read=4 create=$($_.Write) update=$($_.Write))" }) -join '; ')" -ForegroundColor Cyan
        foreach ($g in $grants) { $script:Created.Add("field permission $($g.Name) on $tag") }
        return
    }
    $needSecure = $state.NeedSecure
    $missing = $state.Missing
    foreach ($g in $state.Present) { Write-Host "  OK       $($g.Name) on $tag (read=4 create=$($g.Write) update=$($g.Write))" -ForegroundColor Green }
    if (-not $needSecure -and $missing.Count -eq 0) { $script:Skipped.Add("secure $tag"); Write-Host "  skipped  $tag (IsSecured, profiles granted)" -ForegroundColor Yellow; return }
    if ($DryRun) {
        if ($needSecure) { $script:Changed.Add("secure $tag"); Write-Host "  WOULD SECURE $tag" -ForegroundColor Cyan }
        foreach ($g in $missing) { $script:Created.Add("field permission $($g.Name) on $tag"); Write-Host "  WOULD GRANT $($g.Name) on $tag (read=4 create=$($g.Write) update=$($g.Write))" -ForegroundColor Cyan }
        return
    }
    try {
        if ($needSecure) { Set-LookupSecured $OnTable $Column $true; $script:Changed.Add("secure $tag"); Write-Host "  DONE     secured $tag" -ForegroundColor Green }
        foreach ($g in $missing) {
            Grant-FieldPermission $g.Id $OnTable $Column $g.Write
            $script:Created.Add("field permission $($g.Name) on $tag"); Write-Host "  DONE     granted $($g.Name) on $tag" -ForegroundColor Green
        }
    }
    catch {
        $grantError = $_
        Write-Host "  FAIL     securing $tag or granting the profiles on it failed: $($grantError.Exception.Message)" -ForegroundColor Red
        if ($needSecure) {
            try {
                Set-LookupSecured $OnTable $Column $false
                Write-Host "  REVERTED $tag is NOT field-secured again. Fix the cause, then re-run." -ForegroundColor Yellow
            }
            catch { Write-Host "  !!! RECOVERY REQUIRED NOW - $tag may be secured WITHOUT its grants: make.powerapps.com > Tables > $OnTable > Columns > $Column > Advanced options > clear 'Enable column security', publish $OnTable. ($($_.Exception.Message))" -ForegroundColor Red }
        }
        else { Write-Host "  !!! $tag is field-secured WITHOUT all its profile rows (missing when this run started: $(($missing | ForEach-Object { $_.Name }) -join '; ')). Fix the cause, then re-run: a re-run adds them." -ForegroundColor Red }
        throw $grantError
    }
}

# Waits for a lookup just created to be readable, then secures it (Invoke-LookupSecurity).
function Invoke-NewLookupSecurity([string]$OnTable, [string]$Column) {
    if (-not $DryRun) {
        $a = $null
        for ($i = 0; $i -lt 6 -and -not $a; $i++) {
            $a = Get-Attr $OnTable $Column 'LogicalName,CanBeSecuredForRead,CanBeSecuredForCreate,CanBeSecuredForUpdate'
            if (-not $a) { Start-Sleep -Seconds 5 }
        }
        if (-not $a) { throw "$OnTable.$Column is missing after its create." }
    }
    Invoke-LookupSecurity $OnTable $Column
}

# ---- gaps (-Verify) ----------------------------------------------------------------------------------------------------------------

# Every way the column security of $OnTable.$Column differs from the plan (IsSecured and the two profile rows). Read only.
function Get-LookupSecurityGaps([string]$OnTable, [string]$Column, [bool]$IsSecured) {
    $tag = "$OnTable.$Column"
    if (-not $IsSecured) { "$tag is not IsSecured" }
    foreach ($g in (Get-ProfileGrants)) {
        $perm = Get-FieldPermission $g.Id $OnTable $Column
        if (-not $perm) { "$($g.Name) has no permission row on $tag" }
        elseif ($perm.canread -ne 4 -or $perm.cancreate -ne $g.Write -or $perm.canupdate -ne $g.Write) { "$($g.Name) on $tag is read=$($perm.canread) create=$($perm.cancreate) update=$($perm.canupdate), expected read=4 create=$($g.Write) update=$($g.Write)" }
    }
}

# Every way the environment differs from the plan; empty when it matches. Read only.
function Get-SchemaGaps {
    $gaps = [System.Collections.Generic.List[string]]::new()
    $ent = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')?`$select=LogicalName,OwnershipType,PrimaryNameAttribute,EntitySetName" -Retries 4
    if (-not $ent) { $gaps.Add("table $Table does not exist"); return , $gaps }
    if ($ent.OwnershipType -ne 'UserOwned') { $gaps.Add("$Table is $($ent.OwnershipType), expected UserOwned") }
    if ($ent.PrimaryNameAttribute -ne $PrimaryColumn) { $gaps.Add("$Table primary name is '$($ent.PrimaryNameAttribute)', expected $PrimaryColumn") }
    if ($ent.EntitySetName -cne $ExpectedEntitySet) { $gaps.Add("$Table entity set is '$($ent.EntitySetName)', but the BFF pins '$ExpectedEntitySet'") }
    $nameAttr = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$PrimaryColumn')/Microsoft.Dynamics.CRM.StringAttributeMetadata?`$select=MaxLength" -Retries 2
    if (-not $nameAttr) { $gaps.Add("$Table.$PrimaryColumn does not exist") } elseif ([int]$nameAttr.MaxLength -ne $PrimaryLength) { $gaps.Add("$Table.$PrimaryColumn has MaxLength $($nameAttr.MaxLength), expected $PrimaryLength") }
    foreach ($s in $Specs) {
        $c = $s.Column
        $attr = Get-Attr $Table $c 'LogicalName,AttributeType,IsSecured'
        if (-not $attr) { $gaps.Add("$Table.$c does not exist"); continue }
        $want = Get-SpecAttributeType $s
        if ($attr.AttributeType -ne $want) { $gaps.Add("$Table.$c is '$($attr.AttributeType)', expected $want"); continue }
        $base = "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$c')"
        switch ($s.Kind) {
            'Choice' { $g = Get-ChoiceGap $s (Get-PicklistOptions $c); if ($g) { $gaps.Add($g) } }
            'GlobalChoice' {
                $pk = Get-DvOrNull "$base/Microsoft.Dynamics.CRM.PicklistAttributeMetadata?`$select=LogicalName&`$expand=OptionSet(`$select=Name,IsGlobal)" -Retries 2
                if (-not $pk -or -not $pk.OptionSet.IsGlobal -or $pk.OptionSet.Name -ne $s.OptionSet) { $gaps.Add("$Table.$c is not bound to the global choice $($s.OptionSet)") }
            }
            'Lookup' {
                $lk = Get-DvOrNull "$base/Microsoft.Dynamics.CRM.LookupAttributeMetadata?`$select=Targets" -Retries 2
                if (-not $lk -or @($lk.Targets) -notcontains $s.Target) { $gaps.Add("$Table.$c does not target $($s.Target)") }
                $rel = Get-LookupRelationship $Table $c
                if (-not $rel -or [string]$rel.CascadeConfiguration.Delete -ne 'RemoveLink') { $gaps.Add("$Table.$c delete behaviour is '$($rel.CascadeConfiguration.Delete)', expected RemoveLink") }
                if ($s.Secured) { foreach ($g in @(Get-LookupSecurityGaps $Table $c ([bool]$attr.IsSecured))) { $gaps.Add($g) } }
            }
        }
    }
    if ($IncludeStoredFile) {
        $options = Get-PurposeOptions
        if (-not $options) { $gaps.Add("global choice $PurposeChoice does not exist") }
        else {
            $have = @($options | ForEach-Object { "$($_.Value)=$($_.Label)" })
            foreach ($k in $KnownPurposeValues) { if ($have -notcontains "$k=$($KnownPurposes[$k])") { $gaps.Add("$PurposeChoice lacks $k=$($KnownPurposes[$k])") } }
            foreach ($v in $NewPurposeValues) { if ($have -notcontains "$v=$($NewPurposes[$v])") { $gaps.Add("$PurposeChoice lacks $v=$($NewPurposes[$v])") } }
            $unknown = @($options | Where-Object { $_.Value -notin $KnownPurposes.Keys -and $_.Value -notin $NewPurposes.Keys })
            if ($unknown.Count -gt 0) { $gaps.Add("$PurposeChoice has values this task does not know: $(($unknown | ForEach-Object { "$($_.Value)=$($_.Label)" }) -join ', ')") }
        }
        foreach ($p in $StoredFileParents) {
            $a = Get-Attr $StoredFile $p.Column 'LogicalName,AttributeType,IsSecured'
            if (-not $a) { $gaps.Add("$StoredFile.$($p.Column) does not exist"); continue }
            if ($a.AttributeType -ne 'Lookup') { $gaps.Add("$StoredFile.$($p.Column) is '$($a.AttributeType)', expected Lookup"); continue }
            $rel = Get-LookupRelationship $StoredFile $p.Column
            if (-not $rel -or $rel.ReferencedEntity -ne $p.Target) { $gaps.Add("$StoredFile.$($p.Column) does not target $($p.Target)") }
            if (-not $rel -or [string]$rel.CascadeConfiguration.Delete -ne 'RemoveLink') { $gaps.Add("$StoredFile.$($p.Column) delete behaviour is '$($rel.CascadeConfiguration.Delete)', expected RemoveLink") }
            foreach ($g in @(Get-LookupSecurityGaps $StoredFile $p.Column ([bool]$a.IsSecured))) { $gaps.Add($g) }
        }
    }
    return , $gaps
}

function Get-PublishXml {
    $entities = @($Table) + $(if ($IncludeStoredFile) { @($StoredFile) } else { @() })
    $sets = if ($IncludeStoredFile) { "<optionsets><optionset>$PurposeChoice</optionset></optionsets>" } else { '' }
    return "<importexportxml><entities>$(($entities | ForEach-Object { "<entity>$_</entity>" }) -join '')</entities>$sets</importexportxml>"
}

# -- Run ----------------------------------------------------------------------------------------------------------------------------
Write-Host ""
Write-Host "Rules Engine R1 task 303 - $Table (impact-preview and simulation runs)" -ForegroundColor Cyan

if ($PlanOnly) {
    Write-Host "Mode: PLAN ONLY (no connection, nothing read or written)"
    Write-Host ""
    Write-Plan
    exit 0
}

if ($Verify) {
    Write-Host ("Environment: {0}   Mode: VERIFY (read only)   Stored file: {1}" -f $EnvironmentUrl, $(if ($IncludeStoredFile) { 'INCLUDED' } else { 'SKIPPED' }))
    Write-Host ""
    try {
        if ($EnvironmentUrl -notmatch '^https://[A-Za-z0-9][A-Za-z0-9.-]*$') { throw "-EnvironmentUrl '$EnvironmentUrl' is not an https environment URL." }
        $null = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName 'none' -DryRun -Entity $Table
        Test-ProfilePreconditions
        $gaps = Get-SchemaGaps
    } catch {
        Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
        exit 1
    }
    if ($gaps.Count -eq 0) {
        Write-Host "PASS: table $Table, its $($Specs.Count) columns, the field security of $(($SecuredSpecs | ForEach-Object { $_.Column }) -join ', ')$(if ($IncludeStoredFile) { ', the stored-file purposes and the two parent lookups' }) are as specified." -ForegroundColor Green
        exit 0
    }
    Write-Host "GAPS:" -ForegroundColor Red
    foreach ($g in $gaps) { Write-Host "  $g" -ForegroundColor Red }
    exit 1
}

Write-Host ("Environment: {0}   Solution: {1}   Mode: {2}   Stored file: {3}" -f $EnvironmentUrl, $SolutionUniqueName, $(if ($DryRun) { 'WHATIF (read only, no writes)' } else { 'APPLY' }), $(if ($IncludeStoredFile) { 'INCLUDED' } else { 'SKIPPED (pass -IncludeStoredFile)' }))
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
    Test-ProfilePreconditions
    Assert-NoConflicts
    if ($IncludeStoredFile) { Assert-StoredFileNoConflicts }

    Write-Host "A. Table $Table (user-owned, primary $PrimaryColumn $PrimaryLength)" -ForegroundColor Cyan
    Add-Table -Table $Table -SchemaName $TableSchema -Display 'Rule Simulation' -Plural 'Rule Simulations' `
        -Description 'One impact-preview, simulation or recalculation run of the rules engine (rules release apply, calendar change, settings change): status, counts and a reference to the stored per-line report. Written only by the BFF through the server write path. Counts, ids and codes only, never client data (ADR-015).' `
        -PrimaryColumn $PrimaryColumn -PrimarySchema 'sprk_Name' -PrimaryDisplay 'Name' -PrimaryDescription 'Run name, e.g. "Impact of 2027.Q1.1". A code or label, never client data.' -PrimaryLength $PrimaryLength -Ownership UserOwned
    if ($DryRun -and $script:Planned -contains $Table) {
        Write-Host "  WOULD SET $PrimaryColumn max length -> $PrimaryLength and required level -> ApplicationRequired after the create (Dataverse ignores both in the create body)" -ForegroundColor Cyan
    }
    Set-PrimaryNameLength $Table $PrimaryColumn $PrimaryLength
    Set-PrimaryNameRequired $Table $PrimaryColumn
    Set-EbEntity $Table
    if (-not $DryRun) { Set-TableEntitySetCheck }

    $step = 0
    foreach ($group in 'identity', 'references', 'counts', 'report') {
        $step++
        Write-Host "A$step. $Table $group columns" -ForegroundColor Cyan
        foreach ($s in @($Specs | Where-Object { $_.Group -eq $group })) {
            Write-Host ("   {0}: {1}" -f $s.Column, (Get-SpecText $s)) -ForegroundColor DarkGray
            Add-SpecColumn $s
            if ($s.Secured) { Invoke-NewLookupSecurity $Table $s.Column }
        }
    }

    Write-Host "C. $StoredFile (ebilling-r1): purposes and parent lookups (field-secured)" -ForegroundColor Cyan
    if (-not $IncludeStoredFile) {
        Write-Host "  SKIPPED  section C is off. It needs ebilling-r1's agreement and the stored-file code change; pass -IncludeStoredFile to run it." -ForegroundColor Yellow
    } else {
        $decision = Get-PurposeDecision (Get-PurposeOptions)
        foreach ($v in $NewPurposeValues) {
            $tag = "$PurposeChoice=$v"
            if ($decision.Insert -notcontains $v) { $script:Skipped.Add($tag); Write-Host "  skipped  option $v '$($NewPurposes[$v])' (present)" -ForegroundColor Yellow; continue }
            Add-OptionValue -Tally $tag -Description "$v '$($NewPurposes[$v])' on global choice $PurposeChoice" -Body @{
                OptionSetName = $PurposeChoice; Value = $v; Label = (New-Label $NewPurposes[$v]); SolutionUniqueName = $SolutionUniqueName
            }
        }
        Set-EbEntity $StoredFile
        foreach ($p in $StoredFileParents) {
            Add-Lookup -Column $p.Column -SchemaName $p.Schema -RelSchema $p.Rel -Target $p.Target -Display $p.Display -Description $p.Desc `
                -DeleteBehavior 'RemoveLink' -MenuBehavior 'DoNotDisplay'
            Invoke-NewLookupSecurity $StoredFile $p.Column
        }
    }

    Write-Host "Publish" -ForegroundColor Cyan
    if ($DryRun) {
        Write-Host "  WhatIf: publish skipped" -ForegroundColor Cyan
    } else {
        # Entity-scoped (never the tenant-wide publish). Also on a re-run that wrote nothing: an earlier run's publish may not have finished.
        Invoke-Dv -Path 'PublishXml' -Method POST -Body @{ ParameterXml = (Get-PublishXml) } | Out-Null
        Write-Host "  published $Table$(if ($IncludeStoredFile) { ", $StoredFile, $PurposeChoice" })" -ForegroundColor Green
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
