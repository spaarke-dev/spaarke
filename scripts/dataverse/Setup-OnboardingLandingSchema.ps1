<#
.SYNOPSIS
    spaarke-data-onboarding-r1, task 012 (FR-13, FR-17, FR-19, FR-23) - the landing contract on the seven R1 source-key tables:
    sprk_sourcesystem / sprk_sourceid / sprk_sourceetag / sprk_sourceasof, an sprk_importbatch lookup and the source-key alternate key;
    the sprk_importbatch lookup ONLY on sprk_invoice (owner decision E-4, 2026-12-14); plus "Migration" on sprk_event.sprk_source,
    sprk_event.sprk_legacytypelabel and sprk_document.sprk_contentnotmigrated.

    With -IncludeDontMonitorFlag, and then alone: the field-secured column sprk_dontmonitor on ten tables with its three field security
    profiles (tasks 012 and 041).

.DESCRIPTION
    Idempotent, additive Dataverse Web API script (DEV only). Every item is check-then-create; a second run reports every item as
    skipped, publishes nothing and exits 0.

    DRY RUN BY DEFAULT. With no mode switch it makes only read calls and prints a WOULD line for every column, lookup, key, option,
    profile and permission.
      -Apply   writes. It needs the owner's OK in chat (project CLAUDE.md section 5); never run it from an agent session.
      -Verify  read-only check of the Don't Monitor section (see below).
      -DryRun  the default, named.
    -Apply together with -DryRun or -Verify is refused (exit 2) before any call.

    Source-key tables, in design section 6.2 order (parents get their key first): sprk_organization, contact, sprk_matter, sprk_project,
    sprk_event, sprk_communication, sprk_document. Lookup-only table: sprk_invoice (owner decision E-4: MigrationGuard suppresses the
    invoice readers of an unreleased batch; R1 loads no invoice by source key, so no source-key columns and no alternate key).
    Not touched: sprk_externalidentifier (owner decision Q-O5, 2026-12-10: identifiers are derived by the writer, not loaded by
    source key), IP tables (task 070, after spaarke-ip-module-r1's schema), _ref reference tables (loaded by the reference-pack seeder
    by natural key), account (a chat-platform table).

    Added to EACH of the seven source-key tables, and nothing else (sprk_invoice gets only the sprk_importbatch lookup):
      sprk_sourcesystem  text 50      registered source system id
      sprk_sourceid      text 100     the row's id in that system, URL-safe; never an official number or a name (ADR-015)
      sprk_sourceetag    text 100     hash of the source row's mapped content
      sprk_sourceasof    date-time    when the source row was extracted; DateTimeBehavior set EXPLICITLY to UserLocal
                                      (omitting it broke filtered-view generation and every later relationship in ontology-r1's experience)
      sprk_importbatch   lookup -> sprk_importbatch, RemoveLink, no Related-menu entry
      alternate key sprk_{table}_sourcekey on sprk_sourcesystem + sprk_sourceid   (contact: sprk_contact_sourcekey)
    sprk_event only:     option 4 "Migration" on sprk_source (0 User, 1 System, 2 Workflow, 3 External untouched) and
                         sprk_legacytypelabel, text 250, "legacy code - label" (FR-23)
    sprk_document only:  sprk_contentnotmigrated, two options, default No (FR-19)

    Phases: 0 pre-flight (every refusal that can be known before the first write), 1 columns / lookups / option and publish,
    2 create the keys (never drop and recreate a key that is Pending or InProgress), 3 wait until every key is Active (per-table elapsed
    time reported; bounded by -KeyWaitMinutes), then Verify.

    The empty-pair check (ontology-r1 constraint): native rows leave sprk_sourcesystem and sprk_sourceid empty. After the keys are Active,
    Verify counts, per table, the rows where BOTH are empty. An index that built Active over two or more such rows proves that rows with the
    empty pair do not collide on the key; a table with fewer than two such rows is reported NOT PROVABLE (a warning, recorded in the notes).

    Writers (ADR-002): every column is written only by the onboarding writer (task 014) and later Connect feeds through the server write
    path; no plugin, business rule, workflow, calculated or rollup column, no form, no view. ADR-015: sprk_sourceid holds an internal key or
    a hash of it, never an official number or a name. The writer stores NULL, never an empty string, for an absent source key.

    THE DON'T MONITOR SECTION (-IncludeDontMonitorFlag) runs ALONE: with the switch the landing contract above is neither read nor written,
    and without it the flag, its profiles and its other tables are neither read nor written.
      Column   sprk_dontmonitor (sprk_DontMonitor, Yes/No, default No, "Don't Monitor"), field-secured in the create call itself, on
               sprk_matter, sprk_project, sprk_communication, sprk_event, sprk_todo, sprk_workassignment, sprk_invoice, sprk_servicerequest,
               sprk_budget and sprk_budgetrevision. Never on sprk_billingevent or sprk_memo.
      Profiles "Spaarke Monitoring Flag Reader"            read, on all ten
               "Spaarke Monitoring Flag Writer"            read, create, update, on all ten
               "Spaarke Onboarding Monitoring Flag Stamp"  read, create, NO update, on matter, project, communication and event only
      Members  application users only, never a team, never a person. Printed, never added or removed: Reader = the BFF's and the ontology
               writer's; Writer = the BFF's; Stamp = the migration application user while -ImportWindowOpen is given, else nobody.
      An apply takes one table at a time: the column, read back; the publish of that table; its permissions. A table is published when the
      column is new or when one of its permissions is missing, so a second run completes a stopped one, the publish included.
      A call that fails is reported by its step, its status and its error code, never by the server's or the Azure CLI's own text.
      -FlagTables limits an apply to the named tables. All ten and the three profiles are read first: an existing column of another type,
      another default or not secured, a permission that differs from the plan or is not planned, and an unexpected member stop the run before any
      write (exit 2). A permission on a table that is not named is added when that table is.
      -Verify makes read calls only, on all ten tables: the column, that it is shared on no single record (principalobjectattributeaccess;
      a count is printed), the permissions, the members, and the platform's own answer
      (RetrievePrincipalAttributePrivileges) whether each evaluating identity, the Reader's members, can read the column on each table.
      Exit codes of this section: 0 = done, nothing to do, or verified; 1 = error, or a -Verify finding; 2 = refused before any write; 3 = -Verify
      found nothing wrong, but a question could not be asked or was not answered (the reason is printed). 3 is never a pass.
      ORDER, per environment: the column and its profiles, their members by hand, -Verify passes; only then a BFF build that reads the
      column is active there, and only then a record is flagged.

    Reuse: scripts/ebilling/EbillingSchema.psm1 (Web API plumbing, Add-Column, Add-Lookup, builders; one copy, every call sends
    Consistency: Strong). Components go into the existing unmanaged solution -SolutionUniqueName. Publish is entity-scoped.

    Exit codes: 0 = done (created / skipped, or a dry run's plan), 1 = error or a failed verification, 2 = refused switches, or escalation
    (a conflicting existing item, a missing table or sprk_importbatch, no free key slot; nothing further changed), 3 = a key index FAILED
    (the table is named; nothing is deleted), 4 = a key is not Active within -KeyWaitMinutes (re-run with -Apply to keep waiting; the key
    is never dropped).

.PARAMETER DataverseUrl
    Dataverse environment URL. Defaults to $env:DATAVERSE_URL, else the dev environment. Any other URL is refused (exit 2), except with
    -Verify, which writes nothing.

.PARAMETER Apply
    Write. Without it the run is a dry run. Needs the owner's OK in chat.

.PARAMETER DryRun
    The default: read-only preview that prints WOULD lines, writes nothing, publishes nothing.

.PARAMETER SolutionUniqueName
    Unmanaged solution the created components are added to. Default SpaarkeMaster.

.PARAMETER KeyWaitMinutes
    Upper bound on the wait for ALL keys to reach Active (default 180). A key build on a populated table can take hours.

.PARAMETER KeyPollSeconds
    Seconds between key status reads (default 30).

.PARAMETER IncludeDontMonitorFlag
    Run the Don't Monitor section, and only it. Needs -BffApplicationIds and -OntologyWriterApplicationId.

.PARAMETER FlagTables
    With -IncludeDontMonitorFlag: the tables this apply covers, of the ten (default all ten). A table outside the ten is refused (exit 2).

.PARAMETER Verify
    With -IncludeDontMonitorFlag: check the section, read calls only, in any environment.

.PARAMETER BffApplicationIds
    With -IncludeDontMonitorFlag: application (client) ids of the BFF's Dataverse application users. Required.

.PARAMETER OntologyWriterApplicationId
    With -IncludeDontMonitorFlag: application (client) id of the ontology writer's application user. Required.

.PARAMETER MigrationClientId
    With -IncludeDontMonitorFlag: application (client) id of the migration application user. Required with -ImportWindowOpen.

.PARAMETER ImportWindowOpen
    With -IncludeDontMonitorFlag: an import window is open, so the Stamp profile is expected to hold the migration application user. Without
    it the profile is expected to be empty.

.EXAMPLE
    pwsh scripts/dataverse/Setup-OnboardingLandingSchema.ps1

.EXAMPLE
    # Writes (needs the owner's OK and task 011 applied; run it twice - the second run must report nothing to do):
    pwsh scripts/dataverse/Setup-OnboardingLandingSchema.ps1 -Apply

.EXAMPLE
    # The Don't Monitor section: the plan, one approved table (the owner's OK first), then the check.
    pwsh scripts/dataverse/Setup-OnboardingLandingSchema.ps1 -IncludeDontMonitorFlag -BffApplicationIds <id> -OntologyWriterApplicationId <id>
    pwsh scripts/dataverse/Setup-OnboardingLandingSchema.ps1 -IncludeDontMonitorFlag -BffApplicationIds <id> -OntologyWriterApplicationId <id> -FlagTables sprk_budget -Apply
    pwsh scripts/dataverse/Setup-OnboardingLandingSchema.ps1 -IncludeDontMonitorFlag -BffApplicationIds <id> -OntologyWriterApplicationId <id> -Verify

.NOTES
    Project: spaarke-data-onboarding-r1, task 012. Structure copied from scripts/dataverse/Setup-OnboardingBatchSchema.ps1 (task 011),
    key creation from scripts/ebilling/EbillingSchema.psm1 Add-AlternateKey (extended with a bounded wait, exit 3 and exit 4).
#>

using module ../ebilling/EbillingSchema.psm1
using module ./OnboardingFieldSecurity.psm1

[CmdletBinding()]
param(
    [string]$DataverseUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [switch]$Apply,
    [switch]$DryRun,
    [string]$SolutionUniqueName = 'SpaarkeMaster',
    [ValidateRange(1, 1440)][int]$KeyWaitMinutes = 180,
    [ValidateRange(1, 600)][int]$KeyPollSeconds = 30,
    [switch]$IncludeDontMonitorFlag,
    [string[]]$FlagTables,
    [switch]$Verify,
    [string[]]$BffApplicationIds,
    [string]$OntologyWriterApplicationId,
    [string]$MigrationClientId,
    [switch]$ImportWindowOpen
)

$ErrorActionPreference = 'Stop'
if ($Apply -and ($DryRun -or $Verify)) {
    Write-Host 'REFUSED - nothing was read or written: -Apply and -DryRun / -Verify are exclusive.' -ForegroundColor Red
    exit 2
}
# Writes only with -Apply: every write below stops at $DryRun, which is on in every other run except -Verify, which only reads.
if (-not $Apply -and -not $Verify) { $DryRun = [switch]$true }
$DataverseUrl = $DataverseUrl.TrimEnd('/')
$DevUrl = 'https://spaarkedev1.crm.dynamics.com'

# A key index that Dataverse reports Failed (exit 3) and one that is still building when the wait ends (exit 4).
class KeyFailedException : System.Exception {
    KeyFailedException([string]$message) : base($message) {}
}
class KeyWaitException : System.Exception {
    KeyWaitException([string]$message) : base($message) {}
}
# The Don't Monitor section's own text: the only message, with EscalationException's, that the section prints as it is.
class FlagStopException : System.Exception {
    FlagStopException([string]$message) : base($message) {}
}

# ---------------------------------------------------------------------------------------------------------------
# Constants (the landing contract is fixed: tasks 014, 016, 055 and ontology-r1 cite these names)
# ---------------------------------------------------------------------------------------------------------------

$Batch = 'sprk_importbatch'
$KeyAttributes = @('sprk_sourcesystem', 'sprk_sourceid')

# design section 6.2 order: organisations then contacts, core records, children, history, document records.
# Per-table spec: a source-key table gets the four landing columns, the lookup and the key; a lookup-only table gets the lookup alone
# (owner decision E-4, 2026-12-14: sprk_invoice). sprk_externalidentifier is not a target (owner decision Q-O5).
$SourceKeyTargets = @('sprk_organization', 'contact', 'sprk_matter', 'sprk_project', 'sprk_event', 'sprk_communication', 'sprk_document')
$LookupOnlyTargets = @('sprk_invoice')
$Targets = @($SourceKeyTargets) + @($LookupOnlyTargets)

$EventTable = 'sprk_event'
$SourceColumn = 'sprk_source'
$SourceValue = 4
$SourceLabel = 'Migration'
$ExistingSourceOptions = @{ 0 = 'User'; 1 = 'System'; 2 = 'Workflow'; 3 = 'External' }

# The columns every target carries. Schema = the SchemaName in the create body (logical name = lower case).
$LandingColumns = @(
    @{ Column = 'sprk_sourcesystem'; Kind = 'String'; Schema = 'sprk_SourceSystem'; Display = 'Source System'; Length = 50
        Description = 'Registered source system id of a migrated or fed row (landing contract). A code only, never a customer label. Written only by the onboarding writer and later Connect feeds through the server write path; null, never empty, when the row did not come from a source.' }
    @{ Column = 'sprk_sourceid'; Kind = 'String'; Schema = 'sprk_SourceId'; Display = 'Source Id'; Length = 100
        Description = 'The row''s id in the source system: its internal key or a hash of it, URL-safe (no / < > * % & : \ ? +), never an official number or a name (ADR-015). With sprk_sourcesystem it is the alternate key. Written only by the onboarding writer and later Connect feeds; null, never empty, when the row did not come from a source.' }
    @{ Column = 'sprk_sourceetag'; Kind = 'String'; Schema = 'sprk_SourceEtag'; Display = 'Source Etag'; Length = 100
        Description = 'Hash of the source row''s mapped content, for delta detection. A hash only. Written only by the onboarding writer and later Connect feeds.' }
    @{ Column = 'sprk_sourceasof'; Kind = 'DateTime'; Schema = 'sprk_SourceAsOf'; Display = 'Source As Of'; Behavior = 'UserLocal'
        Description = 'When the source row was extracted (explicit DateTimeBehavior UserLocal). Written only by the onboarding writer and later Connect feeds.' }
)

$EventExtra = @(
    @{ Column = 'sprk_legacytypelabel'; Kind = 'String'; Schema = 'sprk_LegacyTypeLabel'; Display = 'Legacy Type Label'; Length = 250
        Description = 'The legacy docket type as one text, "legacy code - label" (FR-23), so users recognise migrated events. Written only by the onboarding writer; no form or view change here (task 055).' }
)
$DocumentExtra = @(
    @{ Column = 'sprk_contentnotmigrated'; Kind = 'Boolean'; Schema = 'sprk_ContentNotMigrated'; Display = 'Content Not Migrated'
        Description = 'Yes when the document record was migrated without its file (R1 moves metadata, links and references only; FR-19). The document pipeline must not try to open the file. Default No. Written only by the onboarding writer.' }
)

function Get-ShortName([string]$Table) { return ($Table -replace '^sprk_', '') }
function Get-KeySchemaName([string]$Table) { return "sprk_$(Get-ShortName $Table)_sourcekey" }
function Get-LookupRelName([string]$Table) { return "sprk_$(Get-ShortName $Table)_importbatch_importbatch" }
function Test-LookupOnly([string]$Table) { return $LookupOnlyTargets -contains $Table }
function Get-ColumnSpecs([string]$Table) {
    if (Test-LookupOnly $Table) { return @() }
    $x = @()
    if ($Table -eq $EventTable) { $x = $EventExtra } elseif ($Table -eq 'sprk_document') { $x = $DocumentExtra }
    return @($LandingColumns) + @($x)
}

$State = Initialize-EbillingSchema -EnvironmentUrl $DataverseUrl -SolutionUniqueName $SolutionUniqueName -DryRun:$DryRun -Entity $Targets[0]
$script:Created = $State.Created
$script:Changed = $State.Changed
$script:Expect = $State.Expect
$script:Skipped = $State.Skipped
$script:Planned = $State.Planned
$SolutionHeader = $State.SolutionHeader

$script:Info = @{}          # table -> @{ Set; Pk; Rows }
$script:KeyClock = @{}      # table -> Stopwatch started when the key was created (or first seen building)
$script:KeyReport = [System.Collections.Generic.List[string]]::new()

# ---------------------------------------------------------------------------------------------------------------
# Helpers
# ---------------------------------------------------------------------------------------------------------------

function Write-Section([string]$Text) { Write-Host $Text -ForegroundColor Cyan }

# -Secured: the column is field-secured by the create call itself. Without it the body carries no IsSecured.
function New-TwoOptionDef([string]$Schema, [string]$Display, [string]$Description, [switch]$Secured) {
    $def = @{
        '@odata.type' = 'Microsoft.Dynamics.CRM.BooleanAttributeMetadata'
        SchemaName    = $Schema
        DisplayName   = New-Label $Display
        Description   = New-Label $Description
        RequiredLevel = @{ Value = 'None' }
        DefaultValue  = $false
        OptionSet     = @{
            '@odata.type' = 'Microsoft.Dynamics.CRM.BooleanOptionSetMetadata'
            TrueOption    = @{ Value = 1; Label = (New-Label 'Yes') }
            FalseOption   = @{ Value = 0; Label = (New-Label 'No') }
        }
    }
    if ($Secured) { $def.IsSecured = $true }
    return $def
}

# What an existing attribute looks like: type plus the one property each spec checks (length, DateTimeBehavior, default).
function Get-Shape([string]$Table, [string]$Column) {
    $a = Get-Attr $Table $Column
    if (-not $a) { return $null }
    $base = "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')"
    $s = [pscustomobject]@{ Type = $a.AttributeType; MaxLength = $null; Behavior = $null; Default = $null }
    switch ($a.AttributeType) {
        'String' { $x = Get-DvOrNull "$base/Microsoft.Dynamics.CRM.StringAttributeMetadata?`$select=LogicalName,MaxLength" -Retries 2; if ($x) { $s.MaxLength = [int]$x.MaxLength } }
        'DateTime' { $x = Get-DvOrNull "$base/Microsoft.Dynamics.CRM.DateTimeAttributeMetadata?`$select=LogicalName,DateTimeBehavior" -Retries 2; if ($x) { $s.Behavior = [string]$x.DateTimeBehavior.Value } }
        'Boolean' { $x = Get-DvOrNull "$base/Microsoft.Dynamics.CRM.BooleanAttributeMetadata?`$select=LogicalName,DefaultValue" -Retries 2; if ($x) { $s.Default = $x.DefaultValue } }
    }
    return $s
}

# The findings for ONE column against its spec ('' list = as specified). Pure given the shape; used by pre-flight (existing items must
# match, else escalate) and by Verify (every item must exist and match).
function Get-SpecProblems([string]$Table, $Spec, $Shape) {
    $p = [System.Collections.Generic.List[string]]::new()
    $c = $Spec.Column
    if (-not $Shape) { $p.Add("$Table.$c missing"); return $p }
    if ($Shape.Type -ne $Spec.Kind) { $p.Add("$Table.$c is $($Shape.Type), expected $($Spec.Kind)"); return $p }
    if ($Spec.Kind -eq 'String' -and $Shape.MaxLength -ne $Spec.Length) { $p.Add("$Table.$c has length $($Shape.MaxLength), expected $($Spec.Length)") }
    if ($Spec.Kind -eq 'DateTime' -and $Shape.Behavior -ne $Spec.Behavior) { $p.Add("$Table.$c has DateTimeBehavior '$($Shape.Behavior)', expected '$($Spec.Behavior)' (it cannot be changed to or from DateOnly after the create)") }
    if ($Spec.Kind -eq 'Boolean' -and $Shape.Default -ne $false) { $p.Add("$Table.$c defaults to '$($Shape.Default)', expected No") }
    return $p
}

function Get-LocalOptions([string]$Table, [string]$Column) {
    $pk = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata?`$select=LogicalName&`$expand=OptionSet(`$select=Options,IsGlobal)" -Retries 2
    if (-not $pk) { return $null }
    return [pscustomobject]@{
        IsGlobal = [bool]$pk.OptionSet.IsGlobal
        Options  = @($pk.OptionSet.Options | ForEach-Object { [pscustomobject]@{ Value = [int]$_.Value; Label = $_.Label.UserLocalizedLabel.Label } })
    }
}

# The decision for ONE option to add to a picklist (copied from Setup-OnboardingBatchSchema.ps1). 'Insert' (value and label both free),
# 'Skip' (already exactly that), or an EscalationException (value taken by another label, or the label exists at another value).
function Get-OptionDecision($Options, [int]$Value, [string]$Label, [string]$Where) {
    $byValue = @($Options | Where-Object { $_.Value -eq $Value }) | Select-Object -First 1
    $byLabel = @($Options | Where-Object { $_.Label -eq $Label }) | Select-Object -First 1
    if ($byLabel -and $byLabel.Value -ne $Value) {
        throw [EscalationException]::new("$Where already has the label '$Label' at value $($byLabel.Value), not $Value. Other code mirrors these values (tasks 016 and 055): owner decision needed. Nothing was changed.")
    }
    if ($byValue) {
        if ($byValue.Label -eq $Label) { return 'Skip' }
        throw [EscalationException]::new("$Where value $Value is already taken by '$($byValue.Label)', not '$Label'. Other code mirrors these values (tasks 016 and 055): owner decision needed. Nothing was changed.")
    }
    return 'Insert'
}

# The decision for the table's source key (pure). Same-attributes key under another name counts as the key (Dataverse allows one
# key per attribute set). Same name on other attributes, and a full key table (10 keys), escalate.
function Get-KeyDecision($Keys, [string]$Table, [string]$Schema, [string[]]$Attributes) {
    $want = (@($Attributes | Sort-Object) -join ',')
    $byName = @($Keys | Where-Object { $_.SchemaName -eq $Schema }) | Select-Object -First 1
    $byAttrs = @($Keys | Where-Object { (@($_.KeyAttributes | Sort-Object) -join ',') -eq $want }) | Select-Object -First 1
    if ($byName -and (@($byName.KeyAttributes | Sort-Object) -join ',') -ne $want) {
        throw [EscalationException]::new("$Table key $Schema exists on [$(@($byName.KeyAttributes) -join ', ')] but this task needs [$want]. Owner decision needed. Nothing was changed.")
    }
    $existing = if ($byName) { $byName } else { $byAttrs }
    if ($existing) { return [pscustomobject]@{ Action = 'Exists'; Key = $existing } }
    if (@($Keys).Count -ge 10) {
        throw [EscalationException]::new("$Table already has $(@($Keys).Count) alternate keys: Dataverse allows 10 per table, so there is no free slot for $Schema. Owner decision needed. Nothing was changed.")
    }
    return [pscustomobject]@{ Action = 'Create'; Key = $null }
}

function Get-TableKey([string]$Table) {
    $want = (@($KeyAttributes | Sort-Object) -join ',')
    return @(Get-Keys $Table | Where-Object { (@($_.KeyAttributes | Sort-Object) -join ',') -eq $want }) | Select-Object -First 1
}

function Add-OptionValue([hashtable]$Body, [string]$Tally, [string]$Description) {
    if ($DryRun) { $script:Created.Add($Tally); Write-Host "  WOULD INSERT option $Description" -ForegroundColor Cyan; return }
    try {
        Invoke-Dv -Path 'InsertOptionValue' -Method POST -Body $Body -ExtraHeaders $SolutionHeader | Out-Null
    }
    catch {
        if (-not (Test-DuplicateRefusal $_.Exception.Message -Loose)) { throw }
        $script:Skipped.Add($Tally); Write-Host "  skipped  option $Description (exists, found via create refusal)" -ForegroundColor Yellow
        return
    }
    $script:Created.Add($Tally); Write-Host "  INSERTED option $Description" -ForegroundColor Green
}

function Add-Spec([string]$Table, $Spec) {
    switch ($Spec.Kind) {
        'String'   { $def = New-StringDef $Spec.Schema $Spec.Display $Spec.Description $Spec.Length }
        'DateTime' { $def = New-DateTimeDef $Spec.Schema $Spec.Display $Spec.Description; $def.DateTimeBehavior = @{ Value = $Spec.Behavior } }
        'Boolean'  { $def = New-TwoOptionDef $Spec.Schema $Spec.Display $Spec.Description }
    }
    Add-Column $Spec.Column $def $Spec.Kind
}

# Creates the key. A table's columns created seconds ago may not yet be visible to the key create (MetadataCache): that is retried.
function Add-LandingKey([string]$Table) {
    $schema = Get-KeySchemaName $Table
    $want = (@($KeyAttributes | Sort-Object) -join ',')
    $keys = Get-Keys $Table
    $d = Get-KeyDecision $keys $Table $schema $KeyAttributes
    if ($d.Action -eq 'Exists') {
        $script:Skipped.Add("key $schema")
        Write-Host "  skipped  key $($d.Key.SchemaName) (exists on ($want), status $($d.Key.EntityKeyIndexStatus))" -ForegroundColor Yellow
        return
    }
    if ($DryRun) {
        $script:Created.Add("key $schema")
        Write-Host "  WOULD CREATE alternate key $schema on ($want); then wait until Active (rows now: $($script:Info[$Table].Rows))" -ForegroundColor Cyan
        return
    }
    for ($try = 0; $true; $try++) {
        try {
            Invoke-Dv -Path "EntityDefinitions(LogicalName='$Table')/Keys" -Method POST -ExtraHeaders $SolutionHeader -Body @{
                '@odata.type' = 'Microsoft.Dynamics.CRM.EntityKeyMetadata'
                SchemaName    = $schema
                DisplayName   = New-Label "Source key ($Table)"
                KeyAttributes = $KeyAttributes
            } | Out-Null
            $script:KeyClock[$Table] = [System.Diagnostics.Stopwatch]::StartNew()
            $script:Created.Add("key $schema"); Write-Host "  CREATED  alternate key $schema on ($want)" -ForegroundColor Green
            return
        }
        catch {
            $msg = $_.Exception.Message
            if (Test-DuplicateRefusal $msg -Loose) {
                $script:Skipped.Add("key $schema"); Write-Host "  skipped  key $schema (exists, found via create refusal)" -ForegroundColor Yellow
                return
            }
            if ($try -lt 12 -and $msg -match '(?i)could not find|does not exist|0x80060888|0x80040217|0x80041102|MetadataCache|HTTP 404') {
                Write-Host "    metadata still propagating, key create retry $($try + 1)/12 in 8s" -ForegroundColor DarkYellow
                Start-Sleep -Seconds 8
                continue
            }
            throw
        }
    }
}

# Polls every key until Active. Failed -> KeyFailedException naming the table (exit 3). Not all Active within -KeyWaitMinutes ->
# KeyWaitException (exit 4). A Pending or InProgress key is only ever waited for, never dropped or recreated.
function Wait-LandingKeys {
    $pending = [System.Collections.Generic.List[string]]::new()
    foreach ($t in $SourceKeyTargets) { $pending.Add($t) }
    $limitSeconds = $KeyWaitMinutes * 60
    $overall = [System.Diagnostics.Stopwatch]::StartNew()
    $polls = 0
    while ($true) {
        foreach ($t in @($pending)) {
            $k = Get-TableKey $t
            $status = if ($k) { [string]$k.EntityKeyIndexStatus } else { 'missing' }
            if ($status -eq 'Active') {
                $took = if ($script:KeyClock.ContainsKey($t)) { $script:KeyClock[$t].Elapsed } else { $null }
                $line = if ($took) { "{0}: key {1} Active after {2:hh\:mm\:ss} ({3} rows at start)" -f $t, $k.SchemaName, $took, $script:Info[$t].Rows } else { "{0}: key {1} already Active before this run ({2} rows)" -f $t, $k.SchemaName, $script:Info[$t].Rows }
                $script:KeyReport.Add($line); Write-Host "  $line" -ForegroundColor Green
                [void]$pending.Remove($t)
            }
            elseif ($status -eq 'Failed') {
                throw [KeyFailedException]::new("The alternate key $($k.SchemaName) on table $t FAILED to build (rows: $($script:Info[$t].Rows)); check the table's system job for duplicate non-empty values. The key and the rows were NOT touched. Resolve the cause, then drop that one key by hand and re-run with -Apply.")
            }
            elseif ($status -eq 'missing') {
                throw "The key on $t is not readable after its create."
            }
            elseif (-not $script:KeyClock.ContainsKey($t)) {
                $script:KeyClock[$t] = [System.Diagnostics.Stopwatch]::StartNew()   # a key a previous run left building: elapsed counts from here
            }
        }
        if ($pending.Count -eq 0) { return }
        if ($polls * $KeyPollSeconds -ge $limitSeconds -or $overall.Elapsed.TotalSeconds -ge $limitSeconds) {
            throw [KeyWaitException]::new("Not every key is Active after $KeyWaitMinutes minute(s): still building on $($pending -join ', '). The keys were not touched; re-run with -Apply (or raise -KeyWaitMinutes) to keep waiting.")
        }
        $polls++
        Write-Host ("    waiting for the key index on {0} (poll {1}, {2:mm\:ss} of {3} min)..." -f ($pending -join ', '), $polls, $overall.Elapsed, $KeyWaitMinutes)
        Start-Sleep -Seconds $KeyPollSeconds
    }
}

# Entity-scoped publish of the tables this run changed (never tenant-wide).
function Publish-Changes {
    if ($DryRun) { Write-Host '  DryRun: publish skipped' -ForegroundColor Cyan; return }
    if ($script:Created.Count -eq 0 -and $script:Changed.Count -eq 0) { Write-Host '  nothing changed - no publish' -ForegroundColor Yellow; return }
    $xml = "<importexportxml><entities>$(($Targets | ForEach-Object { "<entity>$_</entity>" }) -join '')</entities></importexportxml>"
    Invoke-Dv -Path 'PublishXml' -Method POST -Body @{ ParameterXml = $xml } | Out-Null
    Write-Host "  customizations published ($($Targets -join ', '))" -ForegroundColor Green
}

# ---------------------------------------------------------------------------------------------------------------
# The Don't Monitor section (-IncludeDontMonitorFlag; tasks 012 and 041). It runs alone: with the switch nothing below "Run" runs, and
# without it this section makes no call.
# ---------------------------------------------------------------------------------------------------------------

$FlagColumn = 'sprk_dontmonitor'
# A C# test reads the next line (MonitoringFlagWriteRefusalTests): keep it one single-line, top-level assignment.
$MonitoringFlagTables = @('sprk_matter', 'sprk_project', 'sprk_communication', 'sprk_event', 'sprk_todo', 'sprk_workassignment', 'sprk_invoice', 'sprk_servicerequest', 'sprk_budget', 'sprk_budgetrevision')
$MonitoringStampTables = @('sprk_matter', 'sprk_project', 'sprk_communication', 'sprk_event')
$SystemAdministratorProfileId = '572329c1-a042-4e22-be47-367c6374ea45'   # the platform's own profile, the same id in every environment

function Split-Ids($Values) { return @($Values | ForEach-Object { "$_" -split ',' } | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ } | Select-Object -Unique) }
$script:BffIds = @(Split-Ids $BffApplicationIds)
$script:OntologyIds = @(Split-Ids $OntologyWriterApplicationId)
$script:MigrationIds = @(Split-Ids $MigrationClientId)

# The three profiles: tables, rights (4 = allowed, 0 = not allowed) and members, the members by application id.
$FlagProfiles = @(
    @{ Name = 'Spaarke Monitoring Flag Reader'; Tables = $MonitoringFlagTables; Create = 0; Update = 0; Members = @($script:BffIds + $script:OntologyIds | Select-Object -Unique)
        Description = 'Read on sprk_dontmonitor of its ten tables. Members: the BFF and the ontology writer application users ONLY. spaarke-data-onboarding-r1 task 041.' }
    @{ Name = 'Spaarke Monitoring Flag Writer'; Tables = $MonitoringFlagTables; Create = 4; Update = 4; Members = $script:BffIds
        Description = 'Read, create and update on sprk_dontmonitor of its ten tables. Members: the BFF application users ONLY. spaarke-data-onboarding-r1 task 041.' }
    @{ Name = 'Spaarke Onboarding Monitoring Flag Stamp'; Tables = $MonitoringStampTables; Create = 4; Update = 0; Members = @(if ($ImportWindowOpen) { $script:MigrationIds })
        Description = 'Read and create, no update, on sprk_dontmonitor of matter, project, communication and event. Member: the migration application user, during an import window ONLY. spaarke-data-onboarding-r1 task 041.' }
)

# Why a call failed, without the server's own text: status and error code only, because the text can name a person.
function Get-SafeReason($Err) {
    $text = "$($Err.Exception.Message)"
    if ($text -match 'Dataverse token') { return "no Dataverse token; run 'az login'" }
    if ($text -match 'it holds no list') { return 'the answer is incomplete: it holds no list' }
    if ($text -match 'users carry applicationid') { return 'more than one user carries this application id' }
    $status = $Err.Exception.Data['Status']
    return (@('the call failed', $(if ($status) { "HTTP $status" }), [regex]::Match($text, '0x[0-9a-fA-F]{8}').Value) | Where-Object { $_ }) -join ', '
}

function Format-Rights($Read, $Create, $Update) { return "read=$Read create=$Create update=$Update" }

# 'yes', 'no' or 'unknown' (copied from Setup-OnboardingBatchSecurity.ps1). An unknown answer never passes.
function Read-Permission($Value) {
    if ($Value -is [bool]) { return $(if ($Value) { 'yes' } else { 'no' }) }
    return $(switch ("$Value") { '4' { 'yes' } '0' { 'no' } default { 'unknown' } })
}

# What the section is doing now: the outer catch names it when a call fails.
$script:FlagStep = 'checking the parameters'

# The column on one table, or $null when it is absent. Default and Secured are $null when they were not in the answer.
function Get-FlagColumn([string]$Table) {
    $a = Get-Attr $Table $FlagColumn 'LogicalName,AttributeType,MetadataId,IsSecured'
    if (-not $a) { return $null }
    $x = $null
    if ($a.AttributeType -eq 'Boolean') { $x = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$FlagColumn')/Microsoft.Dynamics.CRM.BooleanAttributeMetadata?`$select=LogicalName,DefaultValue" -Retries 2 }
    return [pscustomobject]@{ Type = [string]$a.AttributeType; Id = $a.MetadataId; Secured = $a.IsSecured; Default = $(if ($x) { $x.DefaultValue }) }
}

# How an existing column differs from the plan. One table's column, read above.
function Get-FlagColumnProblems([string]$Table, $Column) {
    if ($Column.Type -ne 'Boolean') { return "$Table.$FlagColumn is $($Column.Type), expected Boolean (Yes/No)" }
    if ($Column.Default -ne $false -or $null -eq $Column.Default) { "$Table.$FlagColumn defaults to '$($Column.Default)', expected No" }
    if ($Column.Secured -ne $true) { "$Table.$FlagColumn is not field-secured" }
}

# One profile as it is now: its ids (more than one: the name is ambiguous), the planned tables without a permission (Missing) and every
# permission that differs or is not planned (Wrong). Every page is read (Get-DvAll).
function Read-FlagProfile($Spec) {
    $found = Get-DvAll "fieldsecurityprofiles?`$select=fieldsecurityprofileid,name&`$filter=name eq '$($Spec.Name)'"
    $r = [pscustomobject]@{ Ids = @($found | ForEach-Object { Format-Id $_.fieldsecurityprofileid }); Missing = @($Spec.Tables); Wrong = @() }
    if ($r.Ids.Count -gt 1) { $r.Wrong = @("$($r.Ids.Count) profiles are named '$($Spec.Name)'; one is expected") }
    if ($r.Ids.Count -ne 1) { return $r }
    $rows = Get-DvAll "fieldpermissions?`$select=entityname,attributelogicalname,canread,cancreate,canupdate&`$filter=_fieldsecurityprofileid_value eq $($r.Ids[0])"
    $want = Format-Rights 4 $Spec.Create $Spec.Update
    $held = @()
    foreach ($row in $rows) {
        $have = Format-Rights $row.canread $row.cancreate $row.canupdate
        $where = "$($row.entityname).$($row.attributelogicalname)"
        if ($row.attributelogicalname -ne $FlagColumn -or $row.entityname -notin $Spec.Tables) { $r.Wrong += "'$($Spec.Name)' holds a permission on $where that is not planned ($have)" }
        else {
            $held += $row.entityname
            if ($have -ne $want) { $r.Wrong += "'$($Spec.Name)' on $where is $have; expected $want" }
        }
    }
    $r.Missing = @($Spec.Tables | Where-Object { $_ -notin $held })
    return $r
}

# A permission on the column that belongs to none of the three profiles (the platform's own System Administrator profile excepted).
function Get-OtherFlagPermissions([string[]]$OwnIds) {
    $rows = Get-DvAll "fieldpermissions?`$select=entityname,canread,cancreate,canupdate&`$expand=fieldsecurityprofileid(`$select=fieldsecurityprofileid,name)&`$filter=attributelogicalname eq '$FlagColumn'"
    foreach ($row in $rows) {
        if ((Format-Id $row.fieldsecurityprofileid.fieldsecurityprofileid) -in @($OwnIds) + $SystemAdministratorProfileId) { continue }
        "the profile '$($row.fieldsecurityprofileid.name)' holds a permission on $($row.entityname).$FlagColumn that is not planned ($(Format-Rights $row.canread $row.cancreate $row.canupdate))"
    }
}

# The members of one profile against the plan, by application id. A member that is not expected, and a team, is a count only.
function Read-FlagMembers($Spec, [string]$ProfileId) {
    $m = Get-ProfileMembers $ProfileId
    $have = @($m.Users | ForEach-Object { "$($_.applicationid)".ToLowerInvariant() })
    $extra = @($have | Where-Object { -not $_ -or $_ -notin $Spec.Members }).Count
    return [pscustomobject]@{
        Missing = @($Spec.Members | Where-Object { $_ -notin $have } | ForEach-Object { "application $_ is not a member of '$($Spec.Name)'" })
        Wrong   = @(
            if ($extra -gt 0) { "'$($Spec.Name)' has $extra member(s) that are not expected" }
            if ($m.Teams.Count -gt 0) { "'$($Spec.Name)' has $($m.Teams.Count) team(s) as a member; none is allowed" }
        )
    }
}

function Write-FlagMemberPlan {
    Write-Section 'Expected members (this script never adds or removes one)'
    foreach ($p in $FlagProfiles) {
        Write-Host "  '$($p.Name)': $(if ($p.Members.Count -eq 0) { if ($p.Tables.Count -eq $MonitoringStampTables.Count -and -not $ImportWindowOpen) { 'EMPTY (no import window stated)' } else { 'EMPTY' } } else { ($p.Members | ForEach-Object { "application $_" }) -join ', ' })"
    }
}

function Add-FlagPermission([string]$ProfileId, $Spec, [string]$Table) {
    # Securing propagates asynchronously: a grant right after it can be refused 0x8004f508 "... is NOT secured". Retry that one error.
    for ($attempt = 1; ; $attempt++) {
        try {
            Invoke-Dv -Path 'fieldpermissions' -Method POST -Body @{
                entityname = $Table; attributelogicalname = $FlagColumn; canread = 4; cancreate = $Spec.Create; canupdate = $Spec.Update
                'fieldsecurityprofileid@odata.bind' = "/fieldsecurityprofiles($ProfileId)"
            } | Out-Null
            return
        }
        catch {
            if ("$($_.Exception.Message)" -notmatch '0x8004f508' -or $attempt -ge 12) { throw }
            Write-Host "    $Table.$FlagColumn not yet seen as secured by the field-permission service; retrying ($attempt/12)..."
            Start-Sleep -Seconds 5
        }
    }
}

# Every refusal that needs no call.
function Assert-FlagParameters {
    if (-not $IncludeDontMonitorFlag) { throw [EscalationException]::new('-Verify, -FlagTables, -BffApplicationIds, -OntologyWriterApplicationId, -MigrationClientId and -ImportWindowOpen belong to -IncludeDontMonitorFlag. Nothing was read or changed.') }
    if ($Verify -and $DryRun) { throw [EscalationException]::new('Choose one of -DryRun and -Verify. Nothing was changed.') }
    if ($Verify -and $script:FlagSelection.Count -gt 0) { throw [EscalationException]::new('-Verify covers all ten tables: -FlagTables limits an apply only. Nothing was changed.') }
    $outside = @($script:FlagSelection | Where-Object { $_ -notin $MonitoringFlagTables })
    if ($outside.Count -gt 0) { throw [EscalationException]::new("-FlagTables names $($outside -join ', '), which is not one of the ten tables ($($MonitoringFlagTables -join ', ')). Nothing was changed.") }
    if ($FlagTablesGiven -and $script:FlagSelection.Count -eq 0) { throw [EscalationException]::new('-FlagTables names no table. Nothing was changed.') }
    if ($script:BffIds.Count -eq 0) { throw [EscalationException]::new('-BffApplicationIds is required: the members of the Reader and the Writer profile are planned from it. Nothing was changed.') }
    if ($script:OntologyIds.Count -ne 1) { throw [EscalationException]::new('-OntologyWriterApplicationId is required, exactly one: the members of the Reader profile are planned from it. Nothing was changed.') }
    if ($ImportWindowOpen -and $script:MigrationIds.Count -ne 1) { throw [EscalationException]::new('-ImportWindowOpen needs -MigrationClientId, exactly one: the member of the Stamp profile is planned from it. Nothing was changed.') }
    $g = [guid]::Empty
    foreach ($id in @($script:BffIds) + @($script:OntologyIds) + @($script:MigrationIds)) {
        if (-not [guid]::TryParseExact($id, 'D', [ref]$g) -or $g -eq [guid]::Empty) { throw [EscalationException]::new("'$id' is not an application id (a GUID). Nothing was changed.") }
    }
    if (@($script:MigrationIds | Where-Object { $_ -in @($script:BffIds) + @($script:OntologyIds) }).Count -gt 0) { throw [EscalationException]::new('-MigrationClientId is also given as the BFF or the ontology writer: it is never one of them. Nothing was changed.') }
    if ($Verify) {
        if ($DataverseUrl -notmatch '^https://[A-Za-z0-9][A-Za-z0-9.-]*$') { throw [EscalationException]::new("-DataverseUrl '$DataverseUrl' is not an https environment URL. Nothing was changed.") }
    }
    elseif ($DataverseUrl -ne $DevUrl) { throw [EscalationException]::new("This script creates items only in $DevUrl in R1 (project constraint); got $DataverseUrl. Use -Verify to check another environment. Nothing was changed.") }
}

# -Verify: read calls only. Fails: what is not as planned. NotAsked: a question that could not be asked or was not answered.
function Test-FlagSection {
    $fails = [System.Collections.Generic.List[string]]::new()
    $notAsked = [System.Collections.Generic.List[string]]::new()
    $columnIds = @{}
    foreach ($t in $MonitoringFlagTables) {
        try { $c = Get-FlagColumn $t } catch { $notAsked.Add("$t.$FlagColumn could not be read ($(Get-SafeReason $_))"); continue }
        if (-not $c) { $fails.Add("$t.$FlagColumn is missing"); continue }
        if ($null -eq $c.Secured -or -not $c.Id -or ($c.Type -eq 'Boolean' -and $null -eq $c.Default)) { $notAsked.Add("the answer about $t.$FlagColumn is incomplete: its security, default or id is not in it"); continue }
        $columnIds[$t] = Format-Id $c.Id
        foreach ($f in @(Get-FlagColumnProblems $t $c)) { $fails.Add($f) }
        # A share of the column on one record, by the column's metadata id: none is allowed. Every page is read; only the count is printed.
        try {
            $shares = Get-DvAll "principalobjectattributeaccessset?`$select=principalobjectattributeaccessid&`$filter=attributeid eq $($columnIds[$t])"
            if ($shares.Count -gt 0) { $fails.Add("$t.$FlagColumn is shared on single records ($($shares.Count) share(s)); expected none") }
        }
        catch { $notAsked.Add("the shares of $t.$FlagColumn on single records could not be read ($(Get-SafeReason $_))") }
    }

    $ownIds = @()
    $allRead = $true
    foreach ($p in $FlagProfiles) {
        try { $s = Read-FlagProfile $p } catch { $allRead = $false; $notAsked.Add("the profile '$($p.Name)' and its permissions could not be read ($(Get-SafeReason $_))"); continue }
        $ownIds += $s.Ids
        if ($s.Ids.Count -eq 0) { $fails.Add("the profile '$($p.Name)' does not exist"); continue }
        foreach ($w in $s.Wrong) { $fails.Add($w) }
        if ($s.Ids.Count -ne 1) { continue }
        foreach ($t in $s.Missing) { $fails.Add("'$($p.Name)' has no permission on $t.$FlagColumn; expected $(Format-Rights 4 $p.Create $p.Update)") }
        try { $m = Read-FlagMembers $p $s.Ids[0] } catch { $notAsked.Add("the members of '$($p.Name)' could not be read ($(Get-SafeReason $_))"); continue }
        foreach ($x in @($m.Missing) + @($m.Wrong)) { $fails.Add($x) }
    }
    # Which profiles are the others is known only once the three were read.
    if (-not $allRead) { $notAsked.Add("the permissions of other profiles on $FlagColumn were not compared") }
    else { try { foreach ($x in @(Get-OtherFlagPermissions $ownIds)) { $fails.Add($x) } } catch { $notAsked.Add("the permissions of other profiles on $FlagColumn could not be read ($(Get-SafeReason $_))") } }

    # The platform's own answer for each evaluating identity, the Reader's members (approach of Setup-OnboardingBatchSecurity.ps1). One
    # call per identity; the answer holds one row per secured column the identity's profiles name and has no pages.
    foreach ($id in $FlagProfiles[0].Members) {
        try { $user = Get-ApplicationUser $id } catch { $notAsked.Add("application ${id}: its user could not be read ($(Get-SafeReason $_)), so the platform was not asked what it can read"); continue }
        if (-not $user) { $fails.Add("no application user carries application id $id in this environment"); continue }
        try { $answer = Invoke-Dv "systemusers($($user.systemuserid))/Microsoft.Dynamics.CRM.RetrievePrincipalAttributePrivileges()" }
        catch { $notAsked.Add("the platform could not be asked what application $id can read ($(Get-SafeReason $_))"); continue }
        $rows = @($answer.AttributePrivileges | Where-Object { $_ })
        if ($rows.Count -eq 0) { $notAsked.Add("the platform's answer for application $id is empty"); continue }
        foreach ($t in @($MonitoringFlagTables | Where-Object { $columnIds[$_] })) {
            $row = @($rows | Where-Object { (Format-Id $_.AttributeId) -eq $columnIds[$t] }) | Select-Object -First 1
            $can = if ($row) { Read-Permission $row.CanRead } else { 'no' }   # a column no profile of the identity names is left out of the answer
            if ($can -eq 'no') { $fails.Add("the platform answers that application $id cannot read $t.$FlagColumn") }
            elseif ($can -ne 'yes') { $notAsked.Add("the platform's answer does not say whether application $id can read $t.$FlagColumn") }
        }
    }
    return [pscustomobject]@{ Fails = $fails; NotAsked = $notAsked }
}

# The plan and, unless -DryRun, the apply: the selected tables, one at a time. Nothing is written before every existing item was read.
function Invoke-FlagApply {
    $selected = if ($script:FlagSelection.Count -gt 0) { @($MonitoringFlagTables | Where-Object { $_ -in $script:FlagSelection }) } else { $MonitoringFlagTables }
    Write-Section '0. Pre-flight (read-only, all ten tables)'
    $problems = [System.Collections.Generic.List[string]]::new()
    $byHand = [System.Collections.Generic.List[string]]::new()
    $absent = @()
    foreach ($t in $MonitoringFlagTables) {
        $script:FlagStep = "reading $t.$FlagColumn"
        $c = Get-FlagColumn $t
        if ($c) { foreach ($f in @(Get-FlagColumnProblems $t $c)) { $problems.Add($f) }; continue }
        if (-not (Get-DvOrNull "EntityDefinitions(LogicalName='$t')?`$select=LogicalName" -Retries 2)) { $problems.Add("$t does not exist") }
        $absent += $t
    }
    $now = @{}
    $ownIds = @()
    foreach ($p in $FlagProfiles) {
        $script:FlagStep = "reading the profile '$($p.Name)' and its permissions"
        $now[$p.Name] = Read-FlagProfile $p
        $ownIds += $now[$p.Name].Ids
        foreach ($w in $now[$p.Name].Wrong) { $problems.Add($w) }
        if ($now[$p.Name].Ids.Count -gt 1) { continue }
        if ($now[$p.Name].Ids.Count -eq 0) { foreach ($id in $p.Members) { $byHand.Add("add application $id to '$($p.Name)'") }; continue }
        $script:FlagStep = "reading the members of '$($p.Name)'"
        $m = Read-FlagMembers $p $now[$p.Name].Ids[0]
        foreach ($w in $m.Wrong) { $problems.Add($w) }
        foreach ($x in $m.Missing) { $byHand.Add($x) }
    }
    $script:FlagStep = "reading the permissions of other profiles on $FlagColumn"
    foreach ($x in @(Get-OtherFlagPermissions $ownIds)) { $problems.Add($x) }
    if ($problems.Count -gt 0) { throw [EscalationException]::new("Existing items conflict (nothing written, nothing changed; none is corrected by script):`n    - " + ($problems -join "`n    - ")) }
    Write-Host '  no existing item conflicts' -ForegroundColor Green

    Write-Section '1. Field security profiles'
    foreach ($p in $FlagProfiles) {
        $tally = "profile '$($p.Name)'"
        if ($now[$p.Name].Ids.Count -eq 1) { $script:Skipped.Add($tally); Write-Host "  skipped  $tally (exists)" -ForegroundColor Yellow; continue }
        if (-not $DryRun) {
            $script:FlagStep = "creating the profile '$($p.Name)' and reading it back"
            Invoke-Dv -Path 'fieldsecurityprofiles' -Method POST -Body @{ name = $p.Name; description = $p.Description } -ExtraHeaders $SolutionHeader | Out-Null
            for ($i = 0; $i -lt 6 -and $now[$p.Name].Ids.Count -ne 1; $i++) { if ($i -gt 0) { Start-Sleep -Seconds 5 }; $now[$p.Name] = Read-FlagProfile $p }
            if ($now[$p.Name].Ids.Count -ne 1) { throw [FlagStopException]::new("the profile '$($p.Name)' was created but does not read back once.") }
        }
        $script:Created.Add($tally); Write-Host "  $(if ($DryRun) { 'WOULD CREATE' } else { 'CREATED ' }) $tally, without members" -ForegroundColor $(if ($DryRun) { 'Cyan' } else { 'Green' })
    }

    foreach ($t in $selected) {
        Write-Section "2. $t : $FlagColumn (Yes/No, default No, field-secured in the create call) and its permissions"
        $isNew = $t -in $absent
        $missing = @($FlagProfiles | Where-Object { $t -in $_.Tables -and $t -in $now[$_.Name].Missing })
        $script:FlagStep = "creating $t.$FlagColumn"
        Set-EbEntity $t
        Add-Column $FlagColumn (New-TwoOptionDef 'sprk_DontMonitor' "Don't Monitor" 'Yes: this record is left out of Signal evaluation. Default No. Written only by Spaarke''s own set and clear route and, at create, by the onboarding writer. Field-secured.' -Secured) 'Boolean'
        if ($isNew -and -not $DryRun) {
            $script:FlagStep = "reading $t.$FlagColumn back"
            $found = @()
            for ($i = 0; $i -lt 6; $i++) {
                if ($i -gt 0) { Start-Sleep -Seconds 5 }
                $c = Get-FlagColumn $t
                $found = if ($c) { @(Get-FlagColumnProblems $t $c) } else { @("$t.$FlagColumn is missing") }
                if ($found.Count -eq 0) { break }
            }
            if ($found.Count -gt 0) { throw [FlagStopException]::new("the column does not read back as created: $($found -join '; '). It was not published and no permission was given on it.") }
        }
        # THE PUBLISH COMES BEFORE THE TABLE'S PERMISSIONS, and a permission is given only after it, in the same run. So this section never
        # leaves a table that has all its permissions and was not published: a run that stops before or in the publish leaves every permission
        # it still had to give missing, and a missing permission is what makes the next run publish the table again. Column there and no
        # permission missing: a publish went before the last permission, and there is nothing to do. A permission itself needs no publish.
        if ($isNew -or $missing.Count -gt 0) {
            if ($DryRun) { Write-Host "  WOULD PUBLISH $t" -ForegroundColor Cyan }
            else {
                $script:FlagStep = "publishing $t"
                try { Invoke-Dv -Path 'PublishXml' -Method POST -Body @{ ParameterXml = "<importexportxml><entities><entity>$t</entity></entities></importexportxml>" } | Out-Null }
                catch { throw [FlagStopException]::new("$t could not be published ($(Get-SafeReason $_)). Its missing permissions were not given, so a second run publishes it and then gives them.") }
                Write-Host "  published $t" -ForegroundColor Green
            }
        }
        foreach ($p in @($FlagProfiles | Where-Object { $t -in $_.Tables })) {
            $tally = "'$($p.Name)' on $t.$FlagColumn"
            $rights = Format-Rights 4 $p.Create $p.Update
            if ($p -notin $missing) { $script:Skipped.Add($tally); Write-Host "  skipped  $tally ($rights)" -ForegroundColor Yellow; continue }
            $script:FlagStep = "giving $tally"
            if (-not $DryRun) { Add-FlagPermission $now[$p.Name].Ids[0] $p $t }
            $script:Created.Add($tally); Write-Host "  $(if ($DryRun) { 'WOULD GRANT' } else { 'GRANTED ' }) $tally ($rights)" -ForegroundColor $(if ($DryRun) { 'Cyan' } else { 'Green' })
        }
    }

    if (-not $DryRun) {
        Write-Section 'Read back'
        $bad = @()
        foreach ($p in $FlagProfiles) {
            $script:FlagStep = "reading the profile '$($p.Name)' and its permissions back"
            $s = Read-FlagProfile $p
            $bad += @($s.Wrong)
            $bad += @($s.Missing | Where-Object { $_ -in $selected } | ForEach-Object { "'$($p.Name)' has no permission on $_.$FlagColumn" })
        }
        if ($bad.Count -gt 0) { throw [FlagStopException]::new("Verification failed:`n    - $($bad -join "`n    - ")") }
        Write-Host "  the column and its permissions read back as planned on $($selected -join ', ')" -ForegroundColor Green
    }
    Write-FlagMemberPlan
    foreach ($x in $byHand) { Write-Host "  BY HAND  $x" -ForegroundColor Yellow }
    Write-Host "  Then run -Verify: no record is flagged, and no BFF build that reads the column is active, in an environment before it passed there." -ForegroundColor Yellow
}

$FlagTablesGiven = $PSBoundParameters.ContainsKey('FlagTables')
$script:FlagSelection = @(Split-Ids $FlagTables)
if ($IncludeDontMonitorFlag -or $Verify -or $ImportWindowOpen -or $FlagTablesGiven -or $BffApplicationIds -or $OntologyWriterApplicationId -or $MigrationClientId) {
    Write-Host ''
    Write-Host "Onboarding landing schema - the Don't Monitor section alone (tasks 012 and 041)" -ForegroundColor Cyan
    Write-Host "Environment : $DataverseUrl   Solution: $SolutionUniqueName"
    Write-Host "Mode        : $(if ($Verify) { 'VERIFY (read calls only)' } elseif ($DryRun) { 'DRY-RUN (the default: read calls only; nothing is written or published)' } else { 'APPLY (writes)' })"
    Write-Host "Tables      : $(if ($script:FlagSelection.Count -gt 0) { $script:FlagSelection -join ', ' } else { 'all ten' })"
    Write-Host ''
    $exit = 0
    try {
        Assert-FlagParameters
        if ($Verify) {
            Write-FlagMemberPlan
            Write-Section 'Verify'
            $script:FlagStep = 'verifying'
            $v = Test-FlagSection
            foreach ($x in $v.Fails) { Write-Host "  FAIL     $x" -ForegroundColor Red }
            foreach ($x in $v.NotAsked) { Write-Host "  NOT ASKED $x" -ForegroundColor Red }
            if ($v.Fails.Count -gt 0) { $exit = 1; Write-Host "VERIFY FAILED: $($v.Fails.Count) finding(s), $($v.NotAsked.Count) question(s) not answered." -ForegroundColor Red }
            elseif ($v.NotAsked.Count -gt 0) { $exit = 3; Write-Host "VERIFY NOT PROVEN: $($v.NotAsked.Count) question(s) could not be asked or were not answered. This is not a pass." -ForegroundColor Red }
            else { Write-Host "VERIFY OK: the column, shared on no single record, its three profiles, their members and the platform's own answer are as planned on all ten tables in $DataverseUrl" -ForegroundColor Green }
        }
        else { Invoke-FlagApply }
    }
    catch [EscalationException] { Write-Host ''; Write-Host "ESCALATION: $($_.Exception.Message)" -ForegroundColor Red; $exit = 2 }
    catch [FlagStopException] { Write-Host ''; Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red; $exit = 1 }
    # Any other message can hold a server's or the Azure CLI's own text: the step, the status and the code are printed instead of it.
    catch { Write-Host ''; Write-Host "ERROR: stopped while $script:FlagStep ($(Get-SafeReason $_); $($_.Exception.GetType().Name))." -ForegroundColor Red; $exit = 1 }
    if (-not $Verify) {
        Write-Host ''
        $counts = if ($DryRun) { "WOULD CREATE $($script:Created.Count)" } else { "created $($script:Created.Count)" }
        Write-Host "Summary: $counts, skipped $($script:Skipped.Count)"
        if ($script:Created.Count -eq 0 -and $exit -eq 0) { Write-Host 'Nothing to create or change.' -ForegroundColor Green }
        if ($DryRun) { Write-Host "DRY RUN: nothing was written. -Apply writes, after the owner's OK." -ForegroundColor Cyan }
    }
    exit $exit
}

# ---------------------------------------------------------------------------------------------------------------
# Run
# ---------------------------------------------------------------------------------------------------------------

Write-Host ''
Write-Host 'Onboarding landing schema - landing columns, sprk_importbatch lookup and source-key alternate key on 7 tables, lookup only on sprk_invoice (task 012)' -ForegroundColor Cyan
Write-Host "Environment : $DataverseUrl   Solution: $SolutionUniqueName"
Write-Host "Mode        : $(if ($DryRun) { 'DRY-RUN (the default: read calls only; nothing is written or published)' } else { 'APPLY (writes)' })"
Write-Host "Key wait    : up to $KeyWaitMinutes min, polling every $KeyPollSeconds s"
Write-Host ''

$exit = 0
try {
    if ($DataverseUrl -ne $DevUrl) {
        throw [EscalationException]::new("This script runs only against $DevUrl in R1 (project constraint); got $DataverseUrl. Nothing was changed.")
    }

    # --- 0. Pre-flight: every refusal that can be known before the first write ----------------------------------------------
    Write-Section '0. Pre-flight (read-only)'
    $batchEntity = Get-DvOrNull "EntityDefinitions(LogicalName='$Batch')?`$select=LogicalName" -Retries 2
    if ($batchEntity) { Write-Host "  $Batch exists (task 011 applied)" }
    elseif ($DryRun) {
        Write-Host "  NOTE: $Batch does not exist yet (task 011 is not applied). The dry run assumes it will; a live run refuses until it does." -ForegroundColor Yellow
        $script:Planned.Add($Batch)
    }
    else { throw [EscalationException]::new("$Batch does not exist in ${DataverseUrl}: apply task 011 (scripts/dataverse/Setup-OnboardingBatchSchema.ps1 -Apply) first. Nothing was changed.") }

    foreach ($t in $Targets) {
        $e = Get-DvOrNull "EntityDefinitions(LogicalName='$t')?`$select=LogicalName,EntitySetName,PrimaryIdAttribute,OwnershipType" -Retries 2
        if (-not $e) { throw [EscalationException]::new("$t does not exist in ${DataverseUrl}. Nothing was changed; the table is not skipped or renamed.") }
        $rows = Get-RowCountExact $e.EntitySetName $e.PrimaryIdAttribute
        $script:Info[$t] = @{ Set = $e.EntitySetName; Pk = $e.PrimaryIdAttribute; Rows = $rows }
        $keys = @(Get-Keys $t)
        $rowText = if ($null -eq $rows) { 'rows unknown' } elseif ($rows -ge 5000) { 'at least 5000 rows' } else { "$rows rows" }
        Write-Host ("  {0}: {1}, {2}, keys: {3}" -f $t, $e.OwnershipType, $rowText, $(if ($keys.Count -eq 0) { 'none' } else { (($keys | ForEach-Object { "$($_.SchemaName)=$($_.EntityKeyIndexStatus)" }) -join ', ') }))

        $problems = @()
        foreach ($spec in (Get-ColumnSpecs $t)) {
            $shape = Get-Shape $t $spec.Column
            if ($shape) { $problems += @(Get-SpecProblems $t $spec $shape) }
        }
        # The lookup: absent, or already a lookup to the batch table with RemoveLink; its relationship name free.
        $lkAttr = Get-Attr $t $Batch
        $rel = Get-LookupRelName $t
        if ($lkAttr) {
            if ($lkAttr.AttributeType -ne 'Lookup') { $problems += "$t.$Batch exists as $($lkAttr.AttributeType), expected a lookup" }
            else {
                $m = @((Get-DvOrNull "EntityDefinitions(LogicalName='$t')/ManyToOneRelationships?`$select=SchemaName,ReferencedEntity,CascadeConfiguration&`$filter=ReferencingAttribute eq '$Batch'").value) | Select-Object -First 1
                if ($m -and ($m.ReferencedEntity -ne $Batch -or [string]$m.CascadeConfiguration.Delete -ne 'RemoveLink')) {
                    $problems += "$t.$Batch targets '$($m.ReferencedEntity)' with delete '$($m.CascadeConfiguration.Delete)', expected $Batch / RemoveLink"
                }
            }
        }
        elseif (Get-DvOrNull "RelationshipDefinitions(SchemaName='$rel')") {
            $problems += "relationship $rel already exists but $t.$Batch does not: the name is taken with another meaning"
        }
        if ($problems.Count -gt 0) {
            throw [EscalationException]::new("Existing items conflict on $t (nothing written, nothing changed; the table is not skipped or renamed):`n    - " + ($problems -join "`n    - "))
        }
        # The key: free slot, no clashing name; a key that already FAILED stops the run before any write. A lookup-only table has no key.
        if (Test-LookupOnly $t) { continue }
        $d = Get-KeyDecision $keys $t (Get-KeySchemaName $t) $KeyAttributes
        if ($d.Action -eq 'Exists' -and [string]$d.Key.EntityKeyIndexStatus -eq 'Failed') {
            throw [KeyFailedException]::new("The alternate key $($d.Key.SchemaName) on table $t is already FAILED (rows: $rows). Nothing was changed; the key and the rows were NOT touched.")
        }
    }

    # sprk_event.sprk_source: local choice, 0-3 as documented, 4 free (or already Migration).
    $src = Get-LocalOptions $EventTable $SourceColumn
    if (-not $src) { throw [EscalationException]::new("$EventTable.$SourceColumn could not be read as a choice. Nothing was changed.") }
    if ($src.IsGlobal) { throw [EscalationException]::new("$EventTable.$SourceColumn is a global choice; this task adds the option to a local one. Owner decision needed. Nothing was changed.") }
    Write-Host "  $EventTable.${SourceColumn}: $((@($src.Options) | Sort-Object Value | ForEach-Object { "$($_.Value)=$($_.Label)" }) -join ', ')"
    foreach ($k in $ExistingSourceOptions.Keys) {
        $cur = @($src.Options | Where-Object { $_.Value -eq $k }) | Select-Object -First 1
        if (-not $cur -or $cur.Label -ne $ExistingSourceOptions[$k]) { throw [EscalationException]::new("$EventTable.$SourceColumn value $k is '$($cur.Label)', expected '$($ExistingSourceOptions[$k])' (values 0-3 are never changed). Nothing was changed.") }
    }
    $sourceDecision = Get-OptionDecision $src.Options $SourceValue $SourceLabel "$EventTable.$SourceColumn"
    Write-Host "  option $SourceValue '$SourceLabel': $(if ($sourceDecision -eq 'Skip') { 'present' } elseif ($DryRun) { 'free (WOULD be inserted)' } else { 'free (will be inserted)' })"
    Write-Host '  no existing item conflicts' -ForegroundColor Green

    if ($DryRun) { Write-Host '' ; Write-Host '  (dry run: each source-key table below lists its four landing columns, the lookup and the key; sprk_invoice only the lookup)' -ForegroundColor Cyan }

    # --- 1. Columns, lookups, the option --------------------------------------------------------------------------------------
    foreach ($t in $Targets) {
        Write-Section "1. $t : $(if (Test-LookupOnly $t) { 'lookup only (E-4):' } else { 'landing columns,' }) lookup $Batch (RemoveLink)$(if ($t -eq $EventTable) { ", option $SourceValue '$SourceLabel', legacy type label" } elseif ($t -eq 'sprk_document') { ', content-not-migrated flag' })"
        Set-EbEntity $t
        foreach ($spec in (Get-ColumnSpecs $t)) { Add-Spec $t $spec }
        Add-Lookup -Column $Batch -SchemaName 'sprk_ImportBatch' -RelSchema (Get-LookupRelName $t) -Target $Batch -Display 'Import Batch' `
            -Description 'The onboarding batch that last wrote this row (landing contract). REMOVELINK: a batch deleted outside the BFF leaves the row. Written only by the onboarding writer and later Connect feeds through the server write path.' `
            -DeleteBehavior 'RemoveLink' -MenuBehavior 'DoNotDisplay'
        if ($t -eq $EventTable) {
            if ($sourceDecision -eq 'Skip') { $script:Skipped.Add("$EventTable.$SourceColumn=$SourceValue"); Write-Host "  skipped  option $SourceValue '$SourceLabel' (present)" -ForegroundColor Yellow }
            else {
                Add-OptionValue -Tally "$EventTable.$SourceColumn=$SourceValue" -Description "$SourceValue '$SourceLabel' on $EventTable.$SourceColumn" -Body @{
                    EntityLogicalName = $EventTable; AttributeLogicalName = $SourceColumn; Value = $SourceValue; Label = (New-Label $SourceLabel); SolutionUniqueName = $SolutionUniqueName
                }
            }
        }
    }

    Write-Section 'Publish'
    Publish-Changes

    # --- 2. Keys -------------------------------------------------------------------------------------------------------------
    Write-Section '2. Alternate keys (parents first; created while the tables are small, confirmed Active before any load)'
    foreach ($t in $SourceKeyTargets) {
        Write-Host "  $t" -ForegroundColor White
        Add-LandingKey $t
    }

    # --- 3. Wait -------------------------------------------------------------------------------------------------------------
    if (-not $DryRun) {
        Write-Section "3. Waiting for every key to be Active (up to $KeyWaitMinutes min)"
        Wait-LandingKeys
    }

    # --- Verify (live runs only) ---------------------------------------------------------------------------------------------------
    if (-not $DryRun) {
        Write-Section 'Verify'
        $bad = [System.Collections.Generic.List[string]]::new()
        # (a) what the run planned (type of every column, target and delete behaviour of every lookup)
        foreach ($x in $script:Expect) {
            $a = $null
            for ($i = 0; $i -lt 12 -and -not $a; $i++) { $a = Get-Attr $x.Table $x.Column; if (-not $a) { Start-Sleep -Seconds 5 } }
            if (-not $a) { $bad.Add("$($x.Table).$($x.Column) missing"); continue }
            if ($a.AttributeType -ne $x.Type) { $bad.Add("$($x.Table).$($x.Column) is $($a.AttributeType), expected $($x.Type)"); continue }
            if ($x.Type -eq 'Lookup') {
                $lk = Get-DvOrNull "EntityDefinitions(LogicalName='$($x.Table)')/Attributes(LogicalName='$($x.Column)')/Microsoft.Dynamics.CRM.LookupAttributeMetadata?`$select=Targets"
                if (-not $lk -or $lk.Targets -notcontains $x.Target) { $bad.Add("$($x.Table).$($x.Column) does not target $($x.Target)") }
                $rel = @((Get-DvOrNull "EntityDefinitions(LogicalName='$($x.Table)')/ManyToOneRelationships?`$select=SchemaName,CascadeConfiguration&`$filter=ReferencingAttribute eq '$($x.Column)'").value) | Select-Object -First 1
                if (-not $rel -or [string]$rel.CascadeConfiguration.Delete -ne 'RemoveLink') { $bad.Add("$($x.Table).$($x.Column) delete behaviour is '$($rel.CascadeConfiguration.Delete)', expected RemoveLink") }
            }
        }
        $planned = @($script:Expect | Where-Object { $_.Type -ne 'Lookup' }).Count
        $expectedPlanned = 0; foreach ($t in $Targets) { $expectedPlanned += @(Get-ColumnSpecs $t).Count }
        if ($planned -ne $expectedPlanned) { $bad.Add("the run planned $planned non-lookup columns, expected $expectedPlanned") }
        $lookups = @($script:Expect | Where-Object { $_.Type -eq 'Lookup' -and $_.Column -eq $Batch } | ForEach-Object { $_.Table } | Sort-Object -Unique)
        foreach ($t in $Targets) { if ($lookups -notcontains $t) { $bad.Add("$t.$Batch was not planned (every target, lookup-only included, carries the lookup)") } }
        # (b) the exact shape: lengths, DateTimeBehavior of every sprk_sourceasof, the default of the flag
        foreach ($t in $Targets) {
            foreach ($spec in (Get-ColumnSpecs $t)) {
                $shape = $null
                for ($i = 0; $i -lt 6 -and -not $shape; $i++) { $shape = Get-Shape $t $spec.Column; if (-not $shape) { Start-Sleep -Seconds 5 } }
                foreach ($f in @(Get-SpecProblems $t $spec $shape)) { $bad.Add($f) }
            }
        }
        # (c) the sprk_source option list
        $srcNow = Get-LocalOptions $EventTable $SourceColumn
        $have = @($srcNow.Options | Sort-Object Value | ForEach-Object { "$($_.Value)=$($_.Label)" }) -join ','
        $want = (@($ExistingSourceOptions.Keys | Sort-Object | ForEach-Object { "$_=$($ExistingSourceOptions[$_])" }) + "$SourceValue=$SourceLabel") -join ','
        if (-not $have.StartsWith($want)) { $bad.Add("$EventTable.$SourceColumn options are [$have], expected to start with [$want]") }
        # (d) every key present on the two columns and Active; (e) the empty-pair check
        Write-Host '  empty-pair check (rows with BOTH sprk_sourcesystem and sprk_sourceid empty must not collide on the key):'
        foreach ($t in $SourceKeyTargets) {
            $k = Get-TableKey $t
            if (-not $k) { $bad.Add("$t has no key on ($($KeyAttributes -join ', '))"); continue }
            if ([string]$k.EntityKeyIndexStatus -ne 'Active') { $bad.Add("key $($k.SchemaName) on $t is $($k.EntityKeyIndexStatus), expected Active"); continue }
            $total = Get-RowCountExact $script:Info[$t].Set $script:Info[$t].Pk
            $empty = Get-RowCountExact $script:Info[$t].Set $script:Info[$t].Pk 'sprk_sourcesystem eq null and sprk_sourceid eq null'
            if ($null -eq $empty) { $bad.Add("${t}: the empty-pair rows could not be counted"); continue }
            $verdict = if ($empty -ge 2) { 'PROVEN (key Active over multiple empty-pair rows: no collision)' } else { 'NOT PROVABLE here (fewer than 2 empty-pair rows); re-run the check when the table holds more rows' }
            $line = "$t : $empty of $total rows have both empty; key $($k.SchemaName) Active; $verdict"
            $script:KeyReport.Add("empty-pair $line")
            Write-Host "    $line" -ForegroundColor $(if ($empty -ge 2) { 'Green' } else { 'Yellow' })
        }
        if ($bad.Count -gt 0) { throw "Verification failed:`n    - $($bad -join "`n    - ")" }
        Write-Host '  all columns, lengths, DateTimeBehavior, options, lookups and keys read back as planned' -ForegroundColor Green
    }
}
catch [KeyFailedException] {
    Write-Host ''
    Write-Host "KEY FAILED: $($_.Exception.Message)" -ForegroundColor Red
    $exit = 3
}
catch [KeyWaitException] {
    Write-Host ''
    Write-Host "KEY WAIT EXCEEDED: $($_.Exception.Message)" -ForegroundColor Red
    $exit = 4
}
catch [EscalationException] {
    Write-Host ''
    Write-Host "ESCALATION: $($_.Exception.Message)" -ForegroundColor Red
    $exit = 2
}
catch {
    Write-Host ''
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    $exit = 1
}
finally {
    Write-Host ''
    if ($script:KeyReport.Count -gt 0) {
        Write-Host 'Key build report (record in projects/spaarke-data-onboarding-r1/notes/012-landing-schema.md; evidence for M-ON-5):' -ForegroundColor White
        foreach ($l in $script:KeyReport) { Write-Host "  $l" }
    }
    $counts = if ($DryRun) { "WOULD CREATE $($script:Created.Count), WOULD CHANGE $($script:Changed.Count)" } else { "created $($script:Created.Count), changed $($script:Changed.Count)" }
    Write-Host "Summary: $counts, skipped $($script:Skipped.Count)" -ForegroundColor White
    if ($script:Created.Count -eq 0 -and $script:Changed.Count -eq 0 -and $exit -eq 0) { Write-Host 'Nothing to create or change.' -ForegroundColor Green }
    if ($DryRun) { Write-Host "DRY RUN: nothing was written. -Apply writes, after the owner's OK." -ForegroundColor Cyan }
}
exit $exit
