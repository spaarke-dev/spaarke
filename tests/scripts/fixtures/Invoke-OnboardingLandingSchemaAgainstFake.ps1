<#
.SYNOPSIS
    Test fixture for tests/scripts/Setup-OnboardingLandingSchema.Tests.ps1 (spaarke-data-onboarding-r1 task 012): runs
    scripts/dataverse/Setup-OnboardingLandingSchema.ps1 in THIS process against a STATEFUL fake Dataverse. No network call is made.

.DESCRIPTION
    Invoke-RestMethod (and `az`, Start-Sleep) are replaced by global functions, so the module's own Invoke-Dv reaches the fake. The fake
    holds a small world (the seven source-key tables and sprk_invoice with row counts and their existing keys, sprk_importbatch, the sprk_event.sprk_source
    options) that GETs read and POSTs change: a created column, lookup, key or option exists afterwards, so a second run sees what the
    first created. A new key reads Pending for two reads, then Active (or Failed / InProgress forever in the failure scenarios). Any GET
    the fake does not know throws, so a new read in the script fails the test loudly instead of being answered with a guess.

    Prints, per run, "=== RUN n ===", the script's output, "RUNNER-EXIT-n: code" and "RUNNER-NONGET-n: count" (writes during that run),
    then one "RUNNER-WRITE: METHOD uri" line per non-GET over all runs.

.PARAMETER Scenario
    Fresh               the DEV world today: no landing column, no new key (organisation and event have no key at all), batch table present;
                        one organisation row (so its empty-pair check is NOT PROVABLE).
    Complete            the world after a successful live run: nothing to do (exit 0, no write, empty-pair check reads the counts).
    BatchAbsent         Fresh, but sprk_importbatch does not exist (task 011 not applied).
    OptionTaken         Fresh, but sprk_event.sprk_source value 4 is already 'Other'.
    LabelElsewhere      Fresh, but the label 'Migration' already exists at value 9.
    WrongBehavior       Fresh, but sprk_matter.sprk_sourceasof already exists with DateTimeBehavior TimeZoneIndependent.
    WrongLength         Fresh, but contact.sprk_sourceid already exists as text 80.
    KeyFailedAfterCreate  Fresh, but the new key on sprk_matter ends Failed.
    KeyAlreadyFailed    Complete, but the existing key on sprk_project is Failed.
    KeyStuck            Fresh, but the new key on contact stays InProgress.
    FullKeyTable        Fresh, but sprk_event already has ten alternate keys.
    NameTaken           Fresh, but sprk_matter already has a key named sprk_matter_sourcekey on other columns.
    CreatedWithWrongBehavior  Fresh, but a created sprk_sourceasof reads back with TimeZoneIndependent.
    InvoiceLookupReadsBackWrong  Fresh, but the created sprk_invoice.sprk_importbatch lookup reads back with delete Cascade (E-4).
#>
param(
    [Parameter(Mandatory)][string]$ScriptPath,
    [ValidateSet('Fresh', 'Complete', 'BatchAbsent', 'OptionTaken', 'LabelElsewhere', 'WrongBehavior', 'WrongLength', 'KeyFailedAfterCreate', 'KeyAlreadyFailed', 'KeyStuck', 'FullKeyTable', 'NameTaken', 'CreatedWithWrongBehavior', 'InvoiceLookupReadsBackWrong')][string]$Scenario = 'Fresh',
    [int]$Runs = 1,
    [switch]$DryRun,
    [int]$KeyWaitMinutes = 180
)

$global:FakeWrites = [System.Collections.Generic.List[string]]::new()
$global:KeyReads = @{}

function global:az { $global:LASTEXITCODE = 0; 'fake-token' }
function global:Start-Sleep { }

# sprk_externalidentifier is not a target (owner decision Q-O5); sprk_invoice is lookup-only (owner decision E-4).
$keyTargets = 'sprk_organization', 'contact', 'sprk_matter', 'sprk_project', 'sprk_event', 'sprk_communication', 'sprk_document'
$targets = @($keyTargets) + 'sprk_invoice'
$rows = @{ sprk_organization = 1; contact = 28; sprk_matter = 60; sprk_project = 34; sprk_event = 143; sprk_communication = 425; sprk_document = 744; sprk_invoice = 12; sprk_importbatch = 0 }
$existingKeys = @{
    contact                 = @(@{ SchemaName = 'sprk_ExternalObjectIdUniqueKey'; KeyAttributes = @('sprk_externalobjectidkey') })
    sprk_matter             = @(@{ SchemaName = 'sprk_MatterNumber'; KeyAttributes = @('sprk_matternumber') })
    sprk_project            = @(@{ SchemaName = 'sprk_ProjectNumber'; KeyAttributes = @('sprk_projectnumber') })
    sprk_communication      = @(@{ SchemaName = 'sprk_InternetMessageIdKey'; KeyAttributes = @('sprk_internetmessageid') })
    sprk_document           = @(@{ SchemaName = 'sprk_ComposeTransientKey'; KeyAttributes = @('sprk_composetransientkey') }, @{ SchemaName = 'sprk_EmailActivityKey'; KeyAttributes = @('sprk_email') }, @{ SchemaName = 'sprk_graphitemid_uk'; KeyAttributes = @('sprk_graphitemid') })
}

$global:Tables = @{}
foreach ($t in $targets + 'sprk_importbatch') {
    $short = $t -replace '^sprk_', ''
    $global:Tables[$t] = @{
        Set = $(if ($t -eq 'contact') { 'contacts' } elseif ($t -eq 'sprk_importbatch') { 'sprk_importbatches' } else { "${t}s" })
        Pk = $(if ($t -eq 'contact') { 'contactid' } else { "${t}id" })
        Rows = $rows[$t]
    }
}
$global:Attrs = @{}
$global:Rels = @{}
$global:Keys = @{}
foreach ($t in $targets) {
    $global:Keys[$t] = [System.Collections.Generic.List[object]]::new()
    foreach ($k in @($existingKeys[$t])) { $global:Keys[$t].Add(@{ SchemaName = $k.SchemaName; KeyAttributes = $k.KeyAttributes; Mode = 'Active'; Reads = 0 }) }
}
$global:Options = @{ 'sprk_event.sprk_source' = @(@{ Value = 0; Label = 'User' }, @{ Value = 1; Label = 'System' }, @{ Value = 2; Label = 'Workflow' }, @{ Value = 3; Label = 'External' }) }
$global:Scenario = $Scenario

function global:Add-WorldColumn([string]$Table, [string]$Column, [hashtable]$Props) { $global:Attrs["$Table.$Column"] = $Props }
function global:Add-WorldLookup([string]$Table) {
    $rel = "sprk_$($Table -replace '^sprk_', '')_importbatch_importbatch"
    Add-WorldColumn $Table 'sprk_importbatch' @{ Type = 'Lookup'; Target = 'sprk_importbatch'; Delete = 'RemoveLink'; Rel = $rel }
    $global:Rels[$rel] = $Table
}
function global:Add-WorldLanding([string]$Table) {
    Add-WorldColumn $Table 'sprk_sourcesystem' @{ Type = 'String'; MaxLength = 50 }
    Add-WorldColumn $Table 'sprk_sourceid' @{ Type = 'String'; MaxLength = 100 }
    Add-WorldColumn $Table 'sprk_sourceetag' @{ Type = 'String'; MaxLength = 100 }
    Add-WorldColumn $Table 'sprk_sourceasof' @{ Type = 'DateTime'; Behavior = 'UserLocal' }
    Add-WorldLookup $Table
}

if ($Scenario -in 'Complete', 'KeyAlreadyFailed') {
    Add-WorldLookup 'sprk_invoice'
    foreach ($t in $keyTargets) {
        Add-WorldLanding $t
        $global:Keys[$t].Add(@{ SchemaName = "sprk_$($t -replace '^sprk_', '')_sourcekey"; KeyAttributes = @('sprk_sourceid', 'sprk_sourcesystem'); Mode = 'Active'; Reads = 0 })
    }
    Add-WorldColumn 'sprk_event' 'sprk_legacytypelabel' @{ Type = 'String'; MaxLength = 250 }
    Add-WorldColumn 'sprk_document' 'sprk_contentnotmigrated' @{ Type = 'Boolean'; Default = $false }
    $global:Options['sprk_event.sprk_source'] += @{ Value = 4; Label = 'Migration' }
    if ($Scenario -eq 'KeyAlreadyFailed') { ($global:Keys['sprk_project'] | Where-Object { $_.SchemaName -eq 'sprk_project_sourcekey' }).Mode = 'Failed' }
}
if ($Scenario -eq 'OptionTaken') { $global:Options['sprk_event.sprk_source'] += @{ Value = 4; Label = 'Other' } }
if ($Scenario -eq 'LabelElsewhere') { $global:Options['sprk_event.sprk_source'] += @{ Value = 9; Label = 'Migration' } }
if ($Scenario -eq 'WrongBehavior') { Add-WorldColumn 'sprk_matter' 'sprk_sourceasof' @{ Type = 'DateTime'; Behavior = 'TimeZoneIndependent' } }
if ($Scenario -eq 'WrongLength') { Add-WorldColumn 'contact' 'sprk_sourceid' @{ Type = 'String'; MaxLength = 80 } }
if ($Scenario -eq 'BatchAbsent') { $global:Tables.Remove('sprk_importbatch') }
if ($Scenario -eq 'FullKeyTable') { 1..10 | ForEach-Object { $global:Keys['sprk_event'].Add(@{ SchemaName = "sprk_other_$_"; KeyAttributes = @("sprk_other$_"); Mode = 'Active'; Reads = 0 }) } }
if ($Scenario -eq 'NameTaken') { $global:Keys['sprk_matter'].Add(@{ SchemaName = 'sprk_matter_sourcekey'; KeyAttributes = @('sprk_other'); Mode = 'Active'; Reads = 0 }) }

function global:New-FakeLabel([string]$t) { [pscustomobject]@{ UserLocalizedLabel = [pscustomobject]@{ Label = $t } } }
function global:New-FakeNotFound {
    $ex = [System.Exception]::new('Not Found')
    $ex | Add-Member -NotePropertyName Response -NotePropertyValue ([pscustomobject]@{ StatusCode = 404 })
    throw $ex
}

# A key's status as the Nth read sees it.
function global:Get-FakeKeyStatus($k, [string]$Table) {
    $k.Reads++
    if ($k.Mode -eq 'Active') { return 'Active' }
    if ($k.Mode -eq 'Failed') { return 'Failed' }
    if ($k.Mode -eq 'Stuck') { return 'InProgress' }
    if ($k.Mode -eq 'Building') {
        if ($global:Scenario -eq 'KeyFailedAfterCreate' -and $Table -eq 'sprk_matter' -and $k.Reads -ge 2) { return 'Failed' }
        if ($global:Scenario -eq 'KeyStuck' -and $Table -eq 'contact') { return 'InProgress' }
        if ($k.Reads -ge 3) { $k.Mode = 'Active'; return 'Active' }
        return 'Pending'
    }
}

function global:Invoke-RestMethod {
    [CmdletBinding()]
    param([string]$Uri, [string]$Method = 'GET', $Headers, $Body, [string]$ContentType)
    $p = $Uri -replace '^https://[^/]+/api/data/v9\.2/', ''
    if ($Method -ne 'GET') {
        $global:FakeWrites.Add("$Method $p")
        $b = if ($Body) { $Body | ConvertFrom-Json } else { $null }
        if ($p -match "^EntityDefinitions\(LogicalName='(\w+)'\)/Attributes$") {
            $t = $Matches[1]; $c = ([string]$b.SchemaName).ToLowerInvariant()
            $type = ([string]$b.'@odata.type') -replace '^Microsoft\.Dynamics\.CRM\.', '' -replace 'AttributeMetadata$', ''
            $props = @{ Type = $type }
            if ($type -eq 'String') { $props.MaxLength = [int]$b.MaxLength }
            if ($type -eq 'DateTime') { $props.Behavior = $(if ($global:Scenario -eq 'CreatedWithWrongBehavior' -and $c -eq 'sprk_sourceasof') { 'TimeZoneIndependent' } else { [string]$b.DateTimeBehavior.Value }) }
            if ($type -eq 'Boolean') { $props.Default = $b.DefaultValue }
            $global:Attrs["$t.$c"] = $props
        }
        elseif ($p -eq 'RelationshipDefinitions') {
            $t = [string]$b.ReferencingEntity; $c = ([string]$b.Lookup.SchemaName).ToLowerInvariant()
            $delete = if ($global:Scenario -eq 'InvoiceLookupReadsBackWrong' -and $t -eq 'sprk_invoice') { 'Cascade' } else { [string]$b.CascadeConfiguration.Delete }
            $global:Attrs["$t.$c"] = @{ Type = 'Lookup'; Target = [string]$b.ReferencedEntity; Delete = $delete; Rel = [string]$b.SchemaName }
            $global:Rels[[string]$b.SchemaName] = $t
        }
        elseif ($p -match "^EntityDefinitions\(LogicalName='(\w+)'\)/Keys$") {
            $t = $Matches[1]
            $mode = if ($global:Scenario -eq 'KeyStuck' -and $t -eq 'contact') { 'Stuck' } else { 'Building' }
            $global:Keys[$t].Add(@{ SchemaName = [string]$b.SchemaName; KeyAttributes = @($b.KeyAttributes); Mode = $mode; Reads = 0 })
        }
        elseif ($p -eq 'InsertOptionValue') {
            $global:Options["$($b.EntityLogicalName).$($b.AttributeLogicalName)"] += @{ Value = [int]$b.Value; Label = [string]$b.Label.LocalizedLabels[0].Label }
        }
        return $null
    }

    # ---- GET ----
    if ($p -match "^EntityDefinitions\(LogicalName='(\w+)'\)/Attributes\(LogicalName='(\w+)'\)(?:/Microsoft\.Dynamics\.CRM\.(\w+)AttributeMetadata)?(\?.*)?$") {
        $t = $Matches[1]; $c = $Matches[2]; $cast = $Matches[3]
        $a = $global:Attrs["$t.$c"]
        if (-not $a -and "$t.$c" -eq 'sprk_event.sprk_source') { $a = @{ Type = 'Picklist' } }
        if (-not $a) { New-FakeNotFound }
        if ($cast -and $cast -ne $a.Type) { New-FakeNotFound }
        $o = [pscustomobject]@{
            LogicalName = $c; AttributeType = $a.Type; MetadataId = "meta-$c"
            MaxLength = $a.MaxLength; DateTimeBehavior = [pscustomobject]@{ Value = $a.Behavior }; DefaultValue = $a.Default
            Targets = @($a.Target)
        }
        if ($a.Type -eq 'Picklist') {
            $opts = @($global:Options["$t.$c"] | ForEach-Object { [pscustomobject]@{ Value = $_.Value; Label = (New-FakeLabel $_.Label) } })
            $o | Add-Member -NotePropertyName OptionSet -NotePropertyValue ([pscustomobject]@{ IsGlobal = $false; Options = $opts })
        }
        return $o
    }
    if ($p -match "^EntityDefinitions\(LogicalName='(\w+)'\)/ManyToOneRelationships\?.*ReferencingAttribute eq '(\w+)'") {
        $a = $global:Attrs["$($Matches[1]).$($Matches[2])"]
        if (-not $a -or $a.Type -ne 'Lookup') { return [pscustomobject]@{ value = @() } }
        return [pscustomobject]@{ value = @([pscustomobject]@{
                    SchemaName = $a.Rel; ReferencedEntity = $a.Target
                    CascadeConfiguration = [pscustomobject]@{ Delete = $a.Delete; Assign = 'NoCascade'; Share = 'NoCascade'; Unshare = 'NoCascade'; Reparent = 'NoCascade' }
                }) }
    }
    if ($p -match "^EntityDefinitions\(LogicalName='(\w+)'\)/Keys(\?.*)?$") {
        $t = $Matches[1]
        return [pscustomobject]@{ value = @($global:Keys[$t] | ForEach-Object { [pscustomobject]@{ SchemaName = $_.SchemaName; KeyAttributes = @($_.KeyAttributes); EntityKeyIndexStatus = (Get-FakeKeyStatus $_ $t); MetadataId = "key-$($_.SchemaName)" } }) }
    }
    if ($p -match "^RelationshipDefinitions\(SchemaName='(\w+)'\)(\?.*)?$") {
        if ($global:Rels.ContainsKey($Matches[1])) { return [pscustomobject]@{ SchemaName = $Matches[1] } }
        New-FakeNotFound
    }
    if ($p -match "^EntityDefinitions\(LogicalName='(\w+)'\)(\?.*)?$") {
        $t = $Matches[1]
        $e = $global:Tables[$t]
        if (-not $e) { New-FakeNotFound }
        return [pscustomobject]@{ LogicalName = $t; OwnershipType = 'UserOwned'; EntitySetName = $e.Set; PrimaryIdAttribute = $e.Pk; MetadataId = "meta-$t" }
    }
    # row counts: <set>?$select=<pk>&$top=1&$count=true[&$filter=...]
    if ($p -match '^(\w+)\?.*\$count=true(?:&\$filter=(.*))?$') {
        $set = $Matches[1]; $filter = $Matches[2]
        $t = @($global:Tables.Keys | Where-Object { $global:Tables[$_].Set -eq $set }) | Select-Object -First 1
        if (-not $t) { New-FakeNotFound }
        # every existing row predates the landing columns, so both are empty on all of them
        return [pscustomobject]@{ '@odata.count' = $global:Tables[$t].Rows }
    }
    throw "FAKE: unexpected GET $p"
}

$after = 0
for ($i = 1; $i -le $Runs; $i++) {
    "=== RUN $i ==="
    $before = $global:FakeWrites.Count
    if ($DryRun) { & $ScriptPath -DataverseUrl 'https://spaarkedev1.crm.dynamics.com' -DryRun -KeyWaitMinutes $KeyWaitMinutes }
    else { & $ScriptPath -DataverseUrl 'https://spaarkedev1.crm.dynamics.com' -KeyWaitMinutes $KeyWaitMinutes }
    "RUNNER-EXIT-${i}: $LASTEXITCODE"
    "RUNNER-NONGET-${i}: $($global:FakeWrites.Count - $before)"
}
$global:FakeWrites | ForEach-Object { "RUNNER-WRITE: $_" }
