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

.PARAMETER ScriptArgs
    The script's other parameters, as a JSON object (the Don't Monitor section's; also DataverseUrl).

.PARAMETER FlagWorld
    What exists of the Don't Monitor section: Empty (no column, no profile) or Done (everything as planned, no import window open).

.PARAMETER FlagChange
    ONE way in which that world, or an answer about it, differs. The names say what; the code below is the definition. Texts of refused
    calls name a person ("Pat Person"), so a test can prove that no output repeats one. TokenFails is the Azure CLI's failure, and it names
    that person too. The changes that end in "Stops" refuse one call in the FIRST run only, so -Runs 2 shows what a second run completes:
    CreateStops the column on sprk_matter, ReadBackStops every read of that column once it exists, PublishStops the publish of sprk_matter,
    GrantStops the Writer's permission on sprk_matter, ProfileCreateStops the first profile. The platform's own answer
    (RetrievePrincipalAttributePrivileges) is COMPUTED from profiles, members and permissions.

    Printed for it: "RUNNER-SHAREREADS" (the tables whose column shares were read), "RUNNER-READS", "RUNNER-FLAGREADS" (reads of the column, field security, users or a table only the section has),
    "RUNNER-EXCLUDEDREADS" (reads of sprk_billingevent, sprk_memo or the landing contract), "RUNNER-FLAGCREATE" (what each create call of
    the column carried), "RUNNER-EVENT" (run, then the create, publish or grant of a table, accepted ones only, in order), and the final
    "RUNNER-PERM" and "RUNNER-MEMBERS".
#>
param(
    [Parameter(Mandatory)][string]$ScriptPath,
    [ValidateSet('Fresh', 'Complete', 'BatchAbsent', 'OptionTaken', 'LabelElsewhere', 'WrongBehavior', 'WrongLength', 'KeyFailedAfterCreate', 'KeyAlreadyFailed', 'KeyStuck', 'FullKeyTable', 'NameTaken', 'CreatedWithWrongBehavior', 'InvoiceLookupReadsBackWrong')][string]$Scenario = 'Fresh',
    [int]$Runs = 1,
    [switch]$Apply,
    [switch]$DryRun,
    [int]$KeyWaitMinutes = 180,
    [string]$ScriptArgs = '',
    [ValidateSet('Empty', 'Done')][string]$FlagWorld = 'Empty',
    [ValidateSet('', 'ColumnWrongType', 'ColumnWrongDefault', 'ColumnNotSecured', 'ColumnMissing', 'ReaderWider', 'WriterNarrower', 'StampUpdates', 'StampOtherTable', 'ReaderOtherColumn',
        'OtherProfile', 'TwoReaders', 'ProfileMissing', 'WriterPermMissing', 'ReaderWithoutOntology', 'ReaderPerson', 'WriterOtherApp', 'WriterTeam', 'StampMigration', 'OntologyNoUser',
        'ColumnUnread', 'SecuredNotAnswered', 'ProfilesUnread', 'MembersUnread', 'MembersNoList', 'UserUnread', 'AskRefused', 'AskNoAnswer', 'AskEmpty', 'AskUnknown', 'AskSaysNo', 'AskLeavesOut',
        'SharedOnRecords', 'SharesUnread', 'SharesNoList', 'CreatedOpen', 'GrantLate', 'OthersUnread', 'TokenFails', 'CreateStops', 'ReadBackStops', 'PublishStops', 'GrantStops', 'ProfileCreateStops')][string]$FlagChange = ''
)

$global:FakeReads = [System.Collections.Generic.List[string]]::new()
$global:FakeWrites = [System.Collections.Generic.List[string]]::new()
$global:KeyReads = @{}

function global:az {
    if ($global:FlagChange -eq 'TokenFails') { $global:LASTEXITCODE = 1; return 'ERROR: AADSTS50173: the grant of Pat Person has expired' }
    $global:LASTEXITCODE = 0; 'fake-token'
}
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

# ---- The Don't Monitor section: ten tables, the three profiles, their members and the platform's own answer --------------------------
# sprk_billingevent and sprk_memo are in the world too, so a read of one is answered and counted, never a throw.
$global:FlagTables = 'sprk_matter', 'sprk_project', 'sprk_communication', 'sprk_event', 'sprk_todo', 'sprk_workassignment', 'sprk_invoice', 'sprk_servicerequest', 'sprk_budget', 'sprk_budgetrevision'
foreach ($t in @($global:FlagTables) + 'sprk_billingevent', 'sprk_memo') { if (-not $global:Tables.ContainsKey($t)) { $global:Tables[$t] = @{ Set = "${t}s"; Pk = "${t}id"; Rows = 0 } } }
$global:FlagChange = $FlagChange
$global:ShareReads = [System.Collections.Generic.List[string]]::new()
$BffApp = 'bff00000-0000-4000-8000-000000000001'
$OntologyApp = '00100000-0000-4000-8000-000000000002'
$MigrationApp = '31600000-0000-4000-8000-000000000003'
$OtherApp = '07700000-0000-4000-8000-000000000004'
$global:Users = @{ $BffApp = 'u-bff'; $OntologyApp = 'u-ont'; $MigrationApp = 'u-mig'; $OtherApp = 'u-other' }
$global:Profiles = [ordered]@{}   # id -> @{ Name; Users (systemuserid); Teams }
$global:Perms = [System.Collections.Generic.List[object]]::new()
function global:Add-WorldPerm([string]$Prof, [string]$Table, [int]$C, [int]$U, [string]$Column = 'sprk_dontmonitor', [int]$R = 4) { $global:Perms.Add([pscustomobject]@{ Prof = $Prof; Table = $Table; Column = $Column; R = $R; C = $C; U = $U }) }
function global:Get-WorldPerm([string]$Prof, [string]$Table) { return $global:Perms | Where-Object { $_.Prof -eq $Prof -and $_.Table -eq $Table } | Select-Object -First 1 }
if ($FlagWorld -eq 'Done') {
    $global:Profiles['p-reader'] = @{ Name = 'Spaarke Monitoring Flag Reader'; Users = @('u-bff', 'u-ont'); Teams = @() }
    $global:Profiles['p-writer'] = @{ Name = 'Spaarke Monitoring Flag Writer'; Users = @('u-bff'); Teams = @() }
    $global:Profiles['p-stamp'] = @{ Name = 'Spaarke Onboarding Monitoring Flag Stamp'; Users = @(); Teams = @() }
    foreach ($t in $global:FlagTables) {
        $global:Attrs["$t.sprk_dontmonitor"] = @{ Type = 'Boolean'; Default = $false; Secured = $true }
        Add-WorldPerm 'p-reader' $t 0 0
        Add-WorldPerm 'p-writer' $t 4 4
        # the platform's own System Administrator profile holds a row on every secured column
        Add-WorldPerm '572329c1-a042-4e22-be47-367c6374ea45' $t 4 4
    }
    foreach ($t in $global:FlagTables[0..3]) { Add-WorldPerm 'p-stamp' $t 4 0 }
}
switch ($FlagChange) {
    'ColumnWrongType'     { $global:Attrs['sprk_budgetrevision.sprk_dontmonitor'] = @{ Type = 'String'; MaxLength = 10; Secured = $true } }
    'ColumnWrongDefault'  { $global:Attrs['sprk_budgetrevision.sprk_dontmonitor'] = @{ Type = 'Boolean'; Default = $true; Secured = $true } }
    'ColumnNotSecured'    { $global:Attrs['sprk_budgetrevision.sprk_dontmonitor'] = @{ Type = 'Boolean'; Default = $false; Secured = $false } }
    'ColumnMissing'       { $global:Attrs.Remove('sprk_todo.sprk_dontmonitor') }
    'ReaderWider'         { (Get-WorldPerm 'p-reader' 'sprk_todo').U = 4 }
    'WriterNarrower'      { (Get-WorldPerm 'p-writer' 'sprk_todo').U = 0 }
    'StampUpdates'        { (Get-WorldPerm 'p-stamp' 'sprk_event').U = 4 }
    'StampOtherTable'     { Add-WorldPerm 'p-stamp' 'sprk_todo' 4 0 }
    'ReaderOtherColumn'   { Add-WorldPerm 'p-reader' 'sprk_matter' 0 0 'sprk_elsewhere' }
    'OtherProfile'        { $global:Profiles['p-other'] = @{ Name = 'Another profile'; Users = @(); Teams = @() }; Add-WorldPerm 'p-other' 'sprk_budget' 0 0 }
    'TwoReaders'          { $global:Profiles['p-reader2'] = @{ Name = 'Spaarke Monitoring Flag Reader'; Users = @(); Teams = @() } }
    'ProfileMissing'      { $global:Profiles.Remove('p-stamp'); [void]$global:Perms.RemoveAll([Predicate[object]] { param($x) $x.Prof -eq 'p-stamp' }) }
    'WriterPermMissing'   { [void]$global:Perms.Remove((Get-WorldPerm 'p-writer' 'sprk_budget')) }
    'ReaderWithoutOntology' { $global:Profiles['p-reader'].Users = @('u-bff') }
    'ReaderPerson'        { $global:Profiles['p-reader'].Users += 'u-person' }
    'WriterOtherApp'      { $global:Profiles['p-writer'].Users += 'u-other' }
    'WriterTeam'          { $global:Profiles['p-writer'].Teams = @('team-1') }
    'StampMigration'      { $global:Profiles['p-stamp'].Users = @('u-mig') }
    'OntologyNoUser'      { $global:Users.Remove($OntologyApp); $global:Profiles['p-reader'].Users = @('u-bff') }
}

function global:New-FakeRefusal([int]$Status, [string]$Text) {
    $ex = [System.Exception]::new($Text)
    $ex | Add-Member -NotePropertyName Response -NotePropertyValue ([pscustomobject]@{ StatusCode = $Status })
    throw $ex
}
# EVERY collection comes one row per page, so a script that reads only the first page misses the second row.
function global:New-FlagPage($Rows, [string]$Uri) {
    $all = @($Rows | Where-Object { $_ })
    $n = if ($Uri -match '[?&]fakepage=(\d+)') { [int]$Matches[1] } else { 0 }
    $page = [pscustomobject]@{ value = @(if ($n -lt $all.Count) { $all[$n] }) }
    if ($n + 1 -lt $all.Count) { $page | Add-Member -NotePropertyName '@odata.nextLink' -NotePropertyValue "$($Uri -replace '&fakepage=\d+', '')&fakepage=$($n + 1)" }
    return $page
}
function global:New-FakeUser([string]$Id) {
    $app = $global:Users.Keys | Where-Object { $global:Users[$_] -eq $Id } | Select-Object -First 1
    return [pscustomobject]@{ systemuserid = $Id; fullname = $(if ($app) { "app $Id" } else { 'Pat Person' }); applicationid = $app; _businessunitid_value = 'bu-1' }
}
# A call refused in the first run only.
function global:Test-Stop([string]$Change) { return $global:FlagChange -eq $Change -and $global:Run -eq 1 }
# The reads of the section. $null: not one of them.
function global:Get-FlagAnswer([string]$p, [string]$Uri) {
    $change = $global:FlagChange
    if ($p -match "^fieldsecurityprofiles\?.*name eq '([^']+)'") {
        $name = $Matches[1]
        if ($change -eq 'ProfilesUnread') { New-FakeRefusal 403 '0x80040220: Pat Person lacks prvReadFieldSecurityProfile' }
        return New-FlagPage ($global:Profiles.Keys | Where-Object { $global:Profiles[$_].Name -eq $name } | ForEach-Object { [pscustomobject]@{ fieldsecurityprofileid = $_; name = $name } }) $Uri
    }
    if ($p -match '^fieldsecurityprofiles\(([\w-]+)\)/systemuserprofiles_association\?') {
        $ids = $global:Profiles[$Matches[1]].Users
        if ($change -eq 'MembersUnread' -and $Matches[1] -eq 'p-reader') { New-FakeRefusal 403 '0x80040220: Pat Person lacks prvReadUser' }
        if ($change -eq 'MembersNoList' -and $Matches[1] -eq 'p-reader') { return [pscustomobject]@{} }
        return New-FlagPage ($ids | ForEach-Object { New-FakeUser $_ }) $Uri
    }
    if ($p -match '^fieldsecurityprofiles\(([\w-]+)\)/teamprofiles_association\?') { return New-FlagPage ($global:Profiles[$Matches[1]].Teams | ForEach-Object { [pscustomobject]@{ teamid = $_; name = 'Team Pat' } }) $Uri }
    if ($p -match '^fieldpermissions\?.*_fieldsecurityprofileid_value eq ([\w-]+)') {
        $prof = $Matches[1]
        return New-FlagPage ($global:Perms | Where-Object { $_.Prof -eq $prof } | ForEach-Object { [pscustomobject]@{ entityname = $_.Table; attributelogicalname = $_.Column; canread = $_.R; cancreate = $_.C; canupdate = $_.U } }) $Uri
    }
    if ($p -match "^fieldpermissions\?.*filter=attributelogicalname eq '(\w+)'") {
        $c = $Matches[1]
        if ($change -eq 'OthersUnread') { New-FakeRefusal 403 '0x80040220: Pat Person lacks prvReadFieldPermission' }
        return New-FlagPage ($global:Perms | Where-Object { $_.Column -eq $c } | ForEach-Object { [pscustomobject]@{ entityname = $_.Table; canread = $_.R; cancreate = $_.C; canupdate = $_.U; fieldsecurityprofileid = [pscustomobject]@{ fieldsecurityprofileid = $_.Prof; name = $(if ($global:Profiles.Contains($_.Prof)) { $global:Profiles[$_.Prof].Name } else { 'System Administrator' }) } } }) $Uri
    }
    if ($p -match '^principalobjectattributeaccessset\?.*filter=attributeid eq meta-(\w+)-sprk_dontmonitor(&fakepage=\d+)?$') {
        $t = $Matches[1]
        $global:ShareReads.Add($t)
        if ($t -eq 'sprk_servicerequest') {
            if ($change -eq 'SharesUnread') { New-FakeRefusal 403 '0x80040220: Pat Person lacks prvReadPrincipalObjectAttributeAccess' }
            if ($change -eq 'SharesNoList') { return [pscustomobject]@{} }
            if ($change -eq 'SharedOnRecords') { return New-FlagPage (1..2 | ForEach-Object { [pscustomobject]@{ principalobjectattributeaccessid = "share-$_"; principalid = 'u-person' } }) $Uri }
        }
        return New-FlagPage @() $Uri
    }
    if ($p -match '^systemusers\?.*applicationid eq ([\w-]+)') {
        if ($change -eq 'UserUnread') { New-FakeRefusal 403 '0x80040220: Pat Person lacks prvReadUser' }
        $id = $global:Users[$Matches[1]]
        return New-FlagPage $(if ($id) { New-FakeUser $id }) $Uri
    }
    if ($p -match '^systemusers\(([\w-]+)\)/Microsoft\.Dynamics\.CRM\.RetrievePrincipalAttributePrivileges\(\)$') {
        $id = $Matches[1]
        if ($change -eq 'AskRefused') { New-FakeRefusal 403 '0x80040220: Pat Person lacks prvReadUser' }
        if ($change -eq 'AskNoAnswer') { return [pscustomobject]@{} }
        if ($change -eq 'AskEmpty') { return [pscustomobject]@{ AttributePrivileges = @() } }
        $mine = @($global:Profiles.Keys | Where-Object { $global:Profiles[$_].Users -contains $id })
        return [pscustomobject]@{ AttributePrivileges = @(foreach ($g in ($global:Perms | Where-Object { $_.Prof -in $mine } | Group-Object Table, Column)) {
                    $t = $g.Group[0].Table; $c = $g.Group[0].Column
                    if ($t -eq 'sprk_invoice' -and $change -eq 'AskLeavesOut') { continue }
                    $read = ($g.Group.R | Measure-Object -Maximum).Maximum
                    if ($t -eq 'sprk_invoice' -and $change -eq 'AskSaysNo') { $read = 0 }
                    if ($t -eq 'sprk_invoice' -and $change -eq 'AskUnknown') { $read = $null }
                    [pscustomobject]@{ AttributeId = "{META-$t-$c}"; CanRead = $read; CanCreate = 0; CanUpdate = 0 }
                }) }
    }
    return $null
}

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
            if ((Test-Stop 'CreateStops') -and $t -eq 'sprk_matter') { New-FakeRefusal 403 '0x80040220: Pat Person lacks prvCreateAttribute' }
            $type = ([string]$b.'@odata.type') -replace '^Microsoft\.Dynamics\.CRM\.', '' -replace 'AttributeMetadata$', ''
            $props = @{ Type = $type }
            if ($type -eq 'String') { $props.MaxLength = [int]$b.MaxLength }
            if ($type -eq 'DateTime') { $props.Behavior = $(if ($global:Scenario -eq 'CreatedWithWrongBehavior' -and $c -eq 'sprk_sourceasof') { 'TimeZoneIndependent' } else { [string]$b.DateTimeBehavior.Value }) }
            if ($type -eq 'Boolean') { $props.Default = $b.DefaultValue }
            $props.Secured = [bool]$b.IsSecured -and $global:FlagChange -ne 'CreatedOpen'
            $global:Attrs["$t.$c"] = $props
            $global:Events.Add("$($global:Run) create $t")
            if ($c -eq 'sprk_dontmonitor') { $global:FlagCreates.Add("$t $($b.SchemaName) $type default=$($b.DefaultValue) secured=$($b.IsSecured) display=$($b.DisplayName.LocalizedLabels[0].Label)") }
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
        elseif ($p -eq 'fieldsecurityprofiles') {
            if (Test-Stop 'ProfileCreateStops') { New-FakeRefusal 403 '0x80040220: Pat Person lacks prvCreateFieldSecurityProfile' }
            $global:Profiles["p-new$($global:Profiles.Count)"] = @{ Name = [string]$b.name; Users = @(); Teams = @() }
        }
        elseif ($p -eq 'PublishXml') {
            $published = @([regex]::Matches([string]$b.ParameterXml, '<entity>(\w+)</entity>') | ForEach-Object { $_.Groups[1].Value })
            if ((Test-Stop 'PublishStops') -and $published -contains 'sprk_matter') { New-FakeRefusal 403 '0x80040220: Pat Person lacks prvPublishCustomization' }
            foreach ($t in $published) { $global:Events.Add("$($global:Run) publish $t") }
        }
        elseif ($p -eq 'fieldpermissions') {
            if (-not $global:Attrs["$($b.entityname).$($b.attributelogicalname)"].Secured) { New-FakeRefusal 400 "0x8004f508: $($b.entityname).$($b.attributelogicalname) is NOT secured" }
            if ($global:FlagChange -eq 'GrantLate' -and -not $global:GrantRefused) { $global:GrantRefused = $true; New-FakeRefusal 400 '0x8004f508: the column is NOT secured' }
            $prof = [regex]::Match([string]$b.'fieldsecurityprofileid@odata.bind', '\(([\w-]+)\)').Groups[1].Value
            if ((Test-Stop 'GrantStops') -and $b.entityname -eq 'sprk_matter' -and $global:Profiles[$prof].Name -like '*Writer') { New-FakeRefusal 403 '0x80040220: Pat Person lacks prvCreateFieldPermission' }
            $global:Events.Add("$($global:Run) grant $($b.entityname)")
            Add-WorldPerm $prof $b.entityname $b.cancreate $b.canupdate $b.attributelogicalname $b.canread
        }
        elseif ($p -eq 'InsertOptionValue') {
            $global:Options["$($b.EntityLogicalName).$($b.AttributeLogicalName)"] += @{ Value = [int]$b.Value; Label = [string]$b.Label.LocalizedLabels[0].Label }
        }
        return $null
    }

    # ---- GET ----
    $global:FakeReads.Add($p)
    $flag = Get-FlagAnswer $p $Uri
    if ($flag) { return $flag }
    if ($p -match "sprk_invoice'\)/Attributes\(LogicalName='sprk_dontmonitor'" -and $global:FlagChange -eq 'ColumnUnread') { New-FakeRefusal 403 '0x80040220: Pat Person lacks prvReadAttribute' }
    if ($p -match "sprk_matter'\)/Attributes\(LogicalName='sprk_dontmonitor'" -and $global:Attrs['sprk_matter.sprk_dontmonitor'] -and (Test-Stop 'ReadBackStops')) { New-FakeRefusal 403 '0x80040220: Pat Person lacks prvReadAttribute' }
    if ($p -match "^EntityDefinitions\(LogicalName='(\w+)'\)/Attributes\(LogicalName='(\w+)'\)(?:/Microsoft\.Dynamics\.CRM\.(\w+)AttributeMetadata)?(\?.*)?$") {
        $t = $Matches[1]; $c = $Matches[2]; $cast = $Matches[3]
        $a = $global:Attrs["$t.$c"]
        if (-not $a -and "$t.$c" -eq 'sprk_event.sprk_source') { $a = @{ Type = 'Picklist' } }
        if (-not $a) { New-FakeNotFound }
        if ($cast -and $cast -ne $a.Type) { New-FakeNotFound }
        $o = [pscustomobject]@{
            LogicalName = $c; AttributeType = $a.Type; MetadataId = "meta-$t-$c"
            IsSecured = $(if ($global:FlagChange -eq 'SecuredNotAnswered' -and $t -eq 'sprk_invoice') { $null } else { [bool]$a.Secured })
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

$global:FlagCreates = [System.Collections.Generic.List[string]]::new()
$global:GrantRefused = $false
$global:Events = [System.Collections.Generic.List[string]]::new()
$extra = if ($ScriptArgs) { $ScriptArgs | ConvertFrom-Json -AsHashtable } else { @{} }
if (-not $extra.ContainsKey('DataverseUrl')) { $extra.DataverseUrl = 'https://spaarkedev1.crm.dynamics.com' }
# A mode switch is passed only when it was asked for, so a run without one is the script's own default.
if ($Apply) { $extra.Apply = $true }
if ($DryRun) { $extra.DryRun = $true }
$after = 0
for ($i = 1; $i -le $Runs; $i++) {
    "=== RUN $i ==="
    $global:Run = $i
    $before = $global:FakeWrites.Count
    & $ScriptPath -KeyWaitMinutes $KeyWaitMinutes @extra
    "RUNNER-EXIT-${i}: $LASTEXITCODE"
    "RUNNER-NONGET-${i}: $($global:FakeWrites.Count - $before)"
}
$global:FakeWrites | ForEach-Object { "RUNNER-WRITE: $_" }
$flagOnly = "dontmonitor|^field(securityprofile|permission)|^systemuser|'(sprk_todo|sprk_workassignment|sprk_servicerequest|sprk_budget|sprk_budgetrevision)'"
"RUNNER-SHAREREADS: $(@($global:ShareReads | Sort-Object -Unique) -join ',')"
"RUNNER-READS: $($global:FakeReads.Count)"
"RUNNER-FLAGREADS: $(@($global:FakeReads | Where-Object { $_ -match $flagOnly }).Count)"
"RUNNER-EXCLUDEDREADS: $(@($global:FakeReads | Where-Object { $_ -match "sprk_billingevent|sprk_memo|sprk_source|sprk_importbatch|/Keys" }).Count)"
$global:Events | ForEach-Object { "RUNNER-EVENT: $_" }
$global:FlagCreates | ForEach-Object { "RUNNER-FLAGCREATE: $_" }
$global:Perms | Where-Object { $global:Profiles.Contains($_.Prof) } | ForEach-Object { "RUNNER-PERM: $($global:Profiles[$_.Prof].Name)|$($_.Table).$($_.Column)|$($_.R)/$($_.C)/$($_.U)" }
$global:Profiles.Keys | ForEach-Object { "RUNNER-MEMBERS: $($global:Profiles[$_].Name)|$($global:Profiles[$_].Users -join ',')|$($global:Profiles[$_].Teams -join ',')" }
