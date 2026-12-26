<#
.SYNOPSIS
    spaarke-data-onboarding-r1, task 012 (FR-13, FR-17, FR-19, FR-23) - the landing contract on the seven R1 source-key tables:
    sprk_sourcesystem / sprk_sourceid / sprk_sourceetag / sprk_sourceasof, an sprk_importbatch lookup and the source-key alternate key;
    the sprk_importbatch lookup ONLY on sprk_invoice (owner decision E-4, 2026-12-14); plus "Migration" on sprk_event.sprk_source,
    sprk_event.sprk_legacytypelabel and sprk_document.sprk_contentnotmigrated.

.DESCRIPTION
    Idempotent, additive Dataverse Web API script (DEV only). Every item is check-then-create; a second run reports every item as
    skipped, publishes nothing and exits 0. RUN -DryRun FIRST: it makes only read calls and prints a WOULD line for every column,
    lookup, key and option. The live run needs the owner's OK in chat (project CLAUDE.md section 5); never run it from an agent session.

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

    Reuse: scripts/ebilling/EbillingSchema.psm1 (Web API plumbing, Add-Column, Add-Lookup, builders; one copy, every call sends
    Consistency: Strong). Components go into the existing unmanaged solution -SolutionUniqueName. Publish is entity-scoped.

    Exit codes: 0 = done (created / skipped), 1 = error or a failed verification, 2 = escalation (a conflicting existing item, a missing
    table or sprk_importbatch, no free key slot; nothing further changed), 3 = a key index FAILED (the table is named; nothing is deleted),
    4 = a key is not Active within -KeyWaitMinutes (re-run to keep waiting; the key is never dropped).

.PARAMETER DataverseUrl
    Dataverse environment URL. Defaults to $env:DATAVERSE_URL, else the dev environment. Any other URL is refused (exit 2).

.PARAMETER DryRun
    Read-only preview: prints WOULD lines, writes nothing, publishes nothing.

.PARAMETER SolutionUniqueName
    Unmanaged solution the created components are added to. Default SpaarkeMaster.

.PARAMETER KeyWaitMinutes
    Upper bound on the wait for ALL keys to reach Active (default 180). A key build on a populated table can take hours.

.PARAMETER KeyPollSeconds
    Seconds between key status reads (default 30).

.EXAMPLE
    pwsh scripts/dataverse/Setup-OnboardingLandingSchema.ps1 -DryRun

.EXAMPLE
    # Live (needs the owner's OK and task 011 applied; run it twice - the second run must report nothing to do):
    pwsh scripts/dataverse/Setup-OnboardingLandingSchema.ps1

.NOTES
    Project: spaarke-data-onboarding-r1, task 012. Structure copied from scripts/dataverse/Setup-OnboardingBatchSchema.ps1 (task 011),
    key creation from scripts/ebilling/EbillingSchema.psm1 Add-AlternateKey (extended with a bounded wait, exit 3 and exit 4).
#>

using module ../ebilling/EbillingSchema.psm1

[CmdletBinding()]
param(
    [string]$DataverseUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [switch]$DryRun,
    [string]$SolutionUniqueName = 'SpaarkeMaster',
    [ValidateRange(1, 1440)][int]$KeyWaitMinutes = 180,
    [ValidateRange(1, 600)][int]$KeyPollSeconds = 30
)

$ErrorActionPreference = 'Stop'
$DataverseUrl = $DataverseUrl.TrimEnd('/')
$DevUrl = 'https://spaarkedev1.crm.dynamics.com'

# A key index that Dataverse reports Failed (exit 3) and one that is still building when the wait ends (exit 4).
class KeyFailedException : System.Exception {
    KeyFailedException([string]$message) : base($message) {}
}
class KeyWaitException : System.Exception {
    KeyWaitException([string]$message) : base($message) {}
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

function New-TwoOptionDef([string]$Schema, [string]$Display, [string]$Description) {
    return @{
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
                throw [KeyFailedException]::new("The alternate key $($k.SchemaName) on table $t FAILED to build (rows: $($script:Info[$t].Rows)); check the table's system job for duplicate non-empty values. The key and the rows were NOT touched. Resolve the cause, then drop that one key by hand and re-run.")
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
            throw [KeyWaitException]::new("Not every key is Active after $KeyWaitMinutes minute(s): still building on $($pending -join ', '). The keys were not touched; re-run the script (or raise -KeyWaitMinutes) to keep waiting.")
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
# Run
# ---------------------------------------------------------------------------------------------------------------

Write-Host ''
Write-Host 'Onboarding landing schema - landing columns, sprk_importbatch lookup and source-key alternate key on 7 tables, lookup only on sprk_invoice (task 012)' -ForegroundColor Cyan
Write-Host "Environment : $DataverseUrl   Solution: $SolutionUniqueName"
Write-Host "Mode        : $(if ($DryRun) { 'DRY-RUN (read calls only; nothing is written or published)' } else { 'LIVE' })"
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
    else { throw [EscalationException]::new("$Batch does not exist in ${DataverseUrl}: apply task 011 (scripts/dataverse/Setup-OnboardingBatchSchema.ps1) first. Nothing was changed.") }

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
    Write-Host "  option $SourceValue '$SourceLabel': $(if ($sourceDecision -eq 'Skip') { 'present' } else { 'free (will be inserted)' })"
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
    Write-Host "Summary: created $($script:Created.Count), changed $($script:Changed.Count), skipped $($script:Skipped.Count)$(if ($DryRun) { ' (dry run: created / changed are what a live run WOULD do)' })" -ForegroundColor White
    if ($script:Created.Count -eq 0 -and $script:Changed.Count -eq 0 -and $exit -eq 0) { Write-Host 'Nothing to create or change.' -ForegroundColor Green }
}
exit $exit
