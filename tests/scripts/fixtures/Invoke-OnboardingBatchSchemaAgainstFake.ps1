<#
.SYNOPSIS
    Test fixture for tests/scripts/Setup-OnboardingBatchSchema.Tests.ps1 (spaarke-data-onboarding-r1 task 011): runs
    scripts/dataverse/Setup-OnboardingBatchSchema.ps1 in THIS process against a fake, STATEFUL Dataverse. No network call is made.

.DESCRIPTION
    Invoke-RestMethod (and `az`, Start-Sleep) are replaced by global functions, so the module's own Invoke-Dv reaches the fake. A GET is
    answered from a world; the default world ('Ok') is the one the script plans (batch table, every column including the D-ON-23 ones,
    the four secured person lookups with their field permissions, the job type option 8, the processingjob person columns), so the run
    changes nothing and reaches its Verify step. Any GET the fake does not know throws, so a new read in the script fails the test
    loudly instead of being answered with a guess.

    Every non-GET is recorded AND applied to the world (an attribute create, a relationship create, an option insert, a column secure
    (PUT) and a field permission grant), so -Runs 2 shows what a second run finds after the first one created everything.

    Prints the script's output, then per run "RUNNER-RUN-n-EXIT: n code" and "RUNNER-RUN-n-NONGET: n count", then (for the last run)
    "RUNNER-EXIT: code", "RUNNER-NONGET: count", "RUNNER-DRLOOKUPREADS: count", one "RUNNER-WRITE: METHOD uri" line per non-GET of the last
    run, and the final world: "RUNNER-ATTR: table.column Type [secured]", "RUNNER-STATUS: value=label" and "RUNNER-PERM: profile table.column r/c/u".

.PARAMETER Scenario
    Ok                    the world as planned: Verify must pass (exit 0).
    BadCascade            sprk_importbatch.sprk_approval exists with delete behaviour Cascade instead of RemoveLink. Nothing before
                          Verify reads the cascade of an existing lookup, so only Verify can see it.
    WrongTypeAfterCreate  sprk_importbatch.sprk_failurecode is absent; the create is accepted but the column then reads back as a
                          Memo instead of a String (what a half-propagated or mis-typed create looks like). Only Verify re-checks the type.
    BadDecisionArchive    (task 036a, with -IncludeDecisionRecordLookup) sprk_decisionrecord.sprk_regardingimportbatch exists with
                          Archive NoCascade instead of RemoveLink. Only Verify reads the full cascade.
    Legacy                the world BEFORE the D-ON-23 amendment: ten statuses (no Baselining), none of the policy / count / time columns,
                          none of the five person lookups. A live run creates them; a second run finds nothing to do.
    BaseliningTaken       Legacy, but 100000010 exists with another label ('Archived'): exit 2 before any write.
    BaseliningElsewhere   Legacy, but the label 'Baselining' exists at 100000011: exit 2 before any write.
    ExistingTypeWrong     Legacy plus sprk_triggerpolicyhash existing as an Integer: exit 2 before any write.
    PersonWrongTarget     Ok, but sprk_stagedby is a lookup to 'contact': exit 2 before any write.
    JobPersonMissing      Ok, but sprk_processingjob.sprk_initiatedby does not exist: exit 2 before any write (verified, never created).
    JobPersonWrongType    Ok, but sprk_processingjob.sprk_createdbyperson is a String: exit 2 before any write.
    UnsecuredPerson       Ok, but sprk_stagedby is not secured and has no permission rows.
    SecuringTimesOut      UnsecuredPerson, and the update that secures the column is stored but answers with a timeout.
    SecuringRefused       UnsecuredPerson, and the update that secures the column is refused and not stored.
    UnsecuringRefused     SecuringTimesOut, and the update that unsecures the column is refused.
    UnsecuringNotKept     SecuringTimesOut, and the update that unsecures the column is accepted but not kept.
    GrantNotUndone        UnsecuredPerson, the grants are refused, and the update that unsecures the column is accepted but not kept.
    MissingPermission     Ok, but the writer profile has no permission row on sprk_rolledbackby.
    WrongPermission       Ok, but the reader profile holds read/create/update 4/4/4 on sprk_releasedby (expected 4/0/0): exit 2.
    MigrationOnWriter     Ok, but the migration application user is a member of the writer profile.
    MigrationOnReader     Ok, but the migration application user is a member of the reader profile.
    WriterHumanLater      Ok, but the writer profile's SECOND member, on the second page of the answer, is a person.
    WriterMembersCut      Ok, but the second page of the writer profile's members cannot be read.
    WriterMembersNoList   Ok, but the second page of the writer profile's members holds no list.
    WriterTeamsCut        Ok, but the answer about the writer profile's teams holds no list.
    MigrationByWriterTeam Ok, but the default team of the migration user's business unit holds the writer profile.
    MigrationByTeam       Ok, and that team holds the reader profile: the one accepted route.
    MigrationByOtherUnit  Ok, but the reader profile comes through the default team of another business unit.
    MigrationByPlainTeam  Ok, but it comes through an owner team that is not a default team.
    MigrationByTwoTeams   MigrationByTeam, and the plain team holds the profile too.
    MigrationReaderWrites MigrationByTeam, but the reader profile gives update on a column elsewhere (the last permission row, on its own page).
    MigrationReaderEmpty  MigrationByTeam, but the reader profile's permission list comes back empty.
    MigrationTeamsUnread  MigrationByTeam, but the migration user's teams cannot be read.
    MigrationReaderRow    Ok, and the profile "Spaarke Onboarding Migration Field Readers" reads sprk_stagedby and sprk_rolledbackby (task 049's script gives that).
    MissingColumn         Ok, but sprk_willraisecount does not exist.
    NoBaselining          Ok, but the status choice has only the ten original values.
    DerivedEntitySet      Ok, but the batch table's entity set is the derived 'sprk_importbatchs' (the 2026-12-08 DEV apply): a live run
                          sets it to 'sprk_importbatches'; -VerifyOnly reports it missing.

.PARAMETER IncludeDecisionRecordLookup
    Task 036a: pass -IncludeDecisionRecordLookup to the script (section D), and the world holds the Decision Record subject lookup.
    Without it the world has no such lookup: any read of it would answer 404, and the script must not read it.

.PARAMETER IncludeDecisionRecordBudgetLookups
    Task 046: pass -IncludeDecisionRecordBudgetLookups to the script (section G). "RUNNER-BUDGETREADS: count" counts the reads of the two
    lookups and of the record type catalog. Each relationship create prints "RUNNER-RELATIONSHIP: json", each record type row create
    "RUNNER-RECORDTYPE: json".

.PARAMETER BudgetWorld
    Absent (neither lookup, no record type row of sprk_budgetrevision), Present (both lookups and the row), BadArchive (Present, but the
    revision lookup has Archive NoCascade), OtherTarget (Present, but the budget lookup targets sprk_matter), TwoRows, OtherRow (the row has
    a record number field), InactiveRow, ColumnsOnly (both lookups, no row), CodeElsewhere (ColumnsOnly, and a row of sprk_invoice holds
    the code BDRV), NotKept (ColumnsOnly, and the row create is accepted but not kept) and StoredTwice (ColumnsOnly, and the row create
    stores two rows).

.PARAMETER RecordTypeRowOnly
    Pass -RecordTypeRowOnly to the script. Each read is then printed as "RUNNER-READ: path".

.PARAMETER NoUrl
    Call the script without -DataverseUrl.

.PARAMETER EnvUrl
    Set $env:DATAVERSE_URL to this before the script runs.

.PARAMETER IncludeSignalBaselinedValue
    Task 041: pass -IncludeSignalBaselinedValue to the script (section F). The world always holds sprk_signal.sprk_resolutiontype with the
    five values in use, so a read or write of it without the switch would be answered, and is counted: "RUNNER-SIGNALREADS: count".
    "RUNNER-RESOLUTION: value=label" prints the final options.

.PARAMETER SignalWorld
    What the resolution choice holds: Five (the values in use), Present (and 100000005 "Closed - before monitoring"), Taken (100000005 "Archived"),
    Elsewhere ("Closed - before monitoring" at 100000006), Global (the choice is a global one), Missing (no such column), LosesOption (the insert is accepted, but
    100000004 is gone afterwards), PublishStops (Five, and the first run's publish is refused after the insert).
    "RUNNER-RUN-n-PUBLISHED: tables" says which tables each run published.

.PARAMETER IncludeStoredFile
    Pass -IncludeStoredFile to the script (section C), and the world holds sprk_storedfile, its purpose choice (100000000 to 100000004)
    and the secured parent lookup sprk_storedfile.sprk_importbatch with both permission rows.

.PARAMETER Audited
    Column auditing (owner decision 2026-12-08): the lookups the script audits (sprk_approval, sprk_crosswalksignoff, the five person
    lookups, sprk_processingjob.sprk_importbatch, sprk_storedfile.sprk_importbatch, sprk_decisionrecord.sprk_regardingimportbatch)
    start with IsAuditEnabled ON. Default: OFF, as DEV is today. A lookup the fake creates always starts off. Every PUT that turns
    auditing on is counted: "RUNNER-RUN-n-AUDITPUTS: n" per run and one "RUNNER-AUDITPUT: table.column" per audit-changing PUT of the last run;
    the final world is "RUNNER-AUDIT: table.column on|off" for every lookup of the list.

.PARAMETER AuditOffKey
    With -Audited: one "table.column" (of the audited list, present in the world) that starts OFF.

.PARAMETER Runs
    How many times the script runs in this process, against the same (mutating) world.

.PARAMETER Apply
    Pass -Apply to the script. Without it the script is called with no mode switch.

.PARAMETER DryRun
    Pass -DryRun to the script.

.PARAMETER VerifyOnly
    Pass -VerifyOnly to the script.

.PARAMETER MigrationClientId
    Pass -MigrationClientId to the script (the fixture's migration application user is MigrationAppId below).

.PARAMETER Url
    The -DataverseUrl passed to the script. Default: the DEV URL.
#>
param(
    [Parameter(Mandatory)][string]$ScriptPath,
    [ValidateSet('Ok', 'BadCascade', 'WrongTypeAfterCreate', 'BadDecisionArchive', 'Legacy', 'BaseliningTaken', 'BaseliningElsewhere', 'ExistingTypeWrong',
        'PersonWrongTarget', 'JobPersonMissing', 'JobPersonWrongType', 'UnsecuredPerson', 'SecuringTimesOut', 'SecuringRefused', 'UnsecuringRefused', 'UnsecuringNotKept', 'GrantNotUndone', 'MissingPermission', 'WrongPermission',
        'WriterHumanLater', 'WriterMembersCut', 'WriterMembersNoList', 'WriterTeamsCut', 'MigrationOnWriter', 'MigrationOnReader', 'MigrationByWriterTeam', 'MigrationByTeam', 'MigrationByOtherUnit', 'MigrationByPlainTeam', 'MigrationByTwoTeams',
        'MigrationReaderWrites', 'MigrationReaderEmpty', 'MigrationTeamsUnread', 'MigrationReaderRow', 'MissingColumn', 'NoBaselining', 'DerivedEntitySet', 'RulesPurposes', 'RulesPurposeRelabelled', 'UnknownPurpose')][string]$Scenario = 'Ok',
    [switch]$IncludeDecisionRecordLookup,
    [switch]$IncludeDecisionRecordBudgetLookups,
    [ValidateSet('Absent', 'Present', 'BadArchive', 'OtherTarget', 'TwoRows', 'OtherRow', 'InactiveRow', 'ColumnsOnly', 'CodeElsewhere', 'NotKept', 'StoredTwice')][string]$BudgetWorld = 'Absent',
    [switch]$RecordTypeRowOnly,
    [switch]$NoUrl,
    [string]$EnvUrl = '',
    [switch]$IncludeSignalBaselinedValue,
    [ValidateSet('Five', 'Present', 'Taken', 'Elsewhere', 'Global', 'Missing', 'LosesOption', 'PublishStops')][string]$SignalWorld = 'Five',
    [switch]$IncludeStoredFile,
    [switch]$Audited,
    [string]$AuditOffKey = '',
    [int]$Runs = 1,
    [switch]$Apply,
    [switch]$DryRun,
    [switch]$VerifyOnly,
    [switch]$MigrationClientId,
    [string]$Url = 'https://spaarkedev1.crm.dynamics.com'
)
$global:FakeScenario = $Scenario
$global:FakeIncludeStoredFile = [bool]$IncludeStoredFile
$global:FakeReads = [System.Collections.Generic.List[string]]::new()

$global:FakeWrites = [System.Collections.Generic.List[string]]::new()

$global:FakeTokenCalls = 0
function global:az { $global:FakeTokenCalls++; $global:LASTEXITCODE = 0; 'fake-token' }
function global:Start-Sleep { }

$MigrationAppId = '5b3a1f10-0000-4000-8000-0000000000aa'
$BffAppId = '0bff0000-0000-4000-8000-000000000001'

$b = 'sprk_importbatch'
$j = 'sprk_processingjob'
$statusLabels = @('Draft', 'Staged', 'Validated', 'Approved', 'Loading', 'Loaded', 'Verified', 'Released', 'Failed', 'Rolled back', 'Baselining')
$personCols = @('sprk_createdbyperson', 'sprk_stagedby', 'sprk_releasedby', 'sprk_rolledbackby', 'sprk_triggerpolicyrequestedby')
$newCols = @('sprk_triggerpolicyrequest', 'sprk_triggerpolicy', 'sprk_triggerpolicyhash', 'sprk_flaggedrowcount', 'sprk_baselinedcount', 'sprk_willraisecount', 'sprk_baselinepasscompletedon') + $personCols
$global:FakeAttrs = @{
    "$b.sprk_name"                      = @{ Type = 'String'; MaxLength = 200; Required = 'ApplicationRequired' }
    "$b.sprk_customerid"                = @{ Type = 'String' }
    "$b.sprk_sourcesystem"              = @{ Type = 'String' }
    "$b.sprk_batchkind"                 = @{ Type = 'Picklist'; Options = @('Pre-load', 'Main', 'Delta', 'Correction') }
    "$b.sprk_batchstatus"               = @{ Type = 'Picklist'; Options = $statusLabels }
    "$b.sprk_statuschangedon"           = @{ Type = 'DateTime' }
    "$b.sprk_failurecode"               = @{ Type = 'String' }
    "$b.sprk_cutoverdate"               = @{ Type = 'DateTime' }
    "$b.sprk_extractasof"               = @{ Type = 'DateTime' }
    "$b.sprk_mappingversion"            = @{ Type = 'Integer' }
    "$b.sprk_reporthash"                = @{ Type = 'String' }
    "$b.sprk_approvedmappingversion"    = @{ Type = 'Integer' }
    "$b.sprk_approvedreporthash"        = @{ Type = 'String' }
    "$b.sprk_approval"                  = @{ Type = 'Lookup'; Target = 'sprk_decisionrecord'; Delete = 'RemoveLink' }
    "$b.sprk_crosswalkversion"          = @{ Type = 'Integer' }
    "$b.sprk_crosswalkhash"             = @{ Type = 'String' }
    "$b.sprk_crosswalksignedhash"       = @{ Type = 'String' }
    "$b.sprk_crosswalksignoff"          = @{ Type = 'Lookup'; Target = 'sprk_decisionrecord'; Delete = 'RemoveLink' }
    "$b.sprk_crosswalkopenuncovered"    = @{ Type = 'Integer' }
    "$b.sprk_tablecounts"               = @{ Type = 'Memo' }
    "$b.sprk_runmetrics"                = @{ Type = 'Memo' }
    "$b.sprk_triggerpolicyrequest"      = @{ Type = 'Memo' }
    "$b.sprk_triggerpolicy"             = @{ Type = 'Memo' }
    "$b.sprk_triggerpolicyhash"         = @{ Type = 'String' }
    "$b.sprk_flaggedrowcount"           = @{ Type = 'Integer' }
    "$b.sprk_baselinedcount"            = @{ Type = 'Integer' }
    "$b.sprk_willraisecount"            = @{ Type = 'Integer' }
    "$b.sprk_baselinepasscompletedon"   = @{ Type = 'DateTime' }
    "$j.sprk_importbatch"               = @{ Type = 'Lookup'; Target = 'sprk_importbatch'; Delete = 'RemoveLink' }
    "$j.sprk_jobtype"                   = @{ Type = 'Picklist'; Base = 0; Options = @('Zero', 'One', 'Two', 'Three', 'Four', 'Five', 'Six', 'Seven', 'Onboarding stage') }
    "$j.sprk_createdbyperson"           = @{ Type = 'Lookup'; Target = 'systemuser'; Delete = 'RemoveLink'; Secured = $true }
    "$j.sprk_initiatedby"               = @{ Type = 'Lookup'; Target = 'systemuser'; Delete = 'RemoveLink' }
}
$global:FakeSignalWorld = $SignalWorld
if ($SignalWorld -ne 'Missing') {
    $global:FakeAttrs['sprk_signal.sprk_resolutiontype'] = @{ Type = 'Picklist'; Global = ($SignalWorld -eq 'Global'); Options = @('Acted', 'Dismissed', 'Condition Cleared', 'Superseded', 'Policy Retired') + $(if ($SignalWorld -eq 'Present') { @('Closed - before monitoring') } elseif ($SignalWorld -eq 'Taken') { @('Archived') } else { @() }) }
}
foreach ($c in $personCols) { $global:FakeAttrs["$b.$c"] = @{ Type = 'Lookup'; Target = 'systemuser'; Delete = 'RemoveLink'; Secured = $true } }

# Field security: the profile pair (uac-r2's), the BFF application user on the writer, and the permission rows of the person lookups.
$global:FakeProfiles = @{ 'prof-reader' = 'Spaarke BFF-Managed Field Readers'; 'prof-writer' = 'Spaarke BFF-Managed Field Writers' }
$global:FakeMembers = @{
    'prof-writer' = @([pscustomobject]@{ systemuserid = 'u-bff'; fullname = 'Spaarke BFF'; applicationid = $BffAppId })
    'prof-reader' = @()
}
$global:FakePerms = [System.Collections.Generic.List[object]]::new()
function global:Add-FakePerm([string]$Profile, [string]$Table, [string]$Column, [int]$R, [int]$C, [int]$U) {
    $global:FakePerms.Add([pscustomobject]@{ Profile = $Profile; Table = $Table; Column = $Column; canread = $R; cancreate = $C; canupdate = $U; fieldpermissionid = "perm-$($global:FakePerms.Count)" })
}
foreach ($c in $personCols) { Add-FakePerm 'prof-writer' $b $c 4 4 4; Add-FakePerm 'prof-reader' $b $c 4 0 0 }

if ($Scenario -eq 'BadCascade') { $global:FakeAttrs["$b.sprk_approval"].Delete = 'Cascade' }
if ($Scenario -eq 'WrongTypeAfterCreate') { $global:FakeAttrs.Remove("$b.sprk_failurecode") }
if ($IncludeDecisionRecordLookup) {
    $global:FakeAttrs['sprk_decisionrecord.sprk_regardingimportbatch'] = @{ Type = 'Lookup'; Target = 'sprk_importbatch'; Delete = 'RemoveLink'; Archive = 'RemoveLink' }
    if ($Scenario -eq 'BadDecisionArchive') { $global:FakeAttrs['sprk_decisionrecord.sprk_regardingimportbatch'].Archive = 'NoCascade' }
}
$global:FakeRecordTypes = [System.Collections.Generic.List[object]]::new()
if ($BudgetWorld -ne 'Absent') {
    foreach ($n in 'budget', 'budgetrevision') { $global:FakeAttrs["sprk_decisionrecord.sprk_regarding$n"] = @{ Type = 'Lookup'; Target = "sprk_$n"; Delete = 'RemoveLink'; Archive = 'RemoveLink' } }
    if ($BudgetWorld -eq 'BadArchive') { $global:FakeAttrs['sprk_decisionrecord.sprk_regardingbudgetrevision'].Archive = 'NoCascade' }
    if ($BudgetWorld -eq 'OtherTarget') { $global:FakeAttrs['sprk_decisionrecord.sprk_regardingbudget'].Target = 'sprk_matter' }
    $rowCount = if ($BudgetWorld -in 'ColumnsOnly', 'CodeElsewhere', 'NotKept', 'StoredTwice') { 0 } elseif ($BudgetWorld -eq 'TwoRows') { 2 } else { 1 }
    for ($i = 0; $i -lt $rowCount; $i++) {
        $global:FakeRecordTypes.Add([pscustomobject]@{
                sprk_recordlogicalname = 'sprk_budgetrevision'; sprk_recordtypename = 'Budget Revision'; sprk_recorddisplayname = 'Budget Revision'; sprk_recordtypecode = 'BDRV'
                sprk_recorddisplaynamefield = 'sprk_name'; sprk_regardingfield = 'sprk_regardingbudgetrevision'
                sprk_regardingrecordnumberfield = $(if ($BudgetWorld -eq 'OtherRow') { 'sprk_name' } else { $null }); statecode = $(if ($BudgetWorld -eq 'InactiveRow') { 1 } else { 0 })
            })
    }
    if ($BudgetWorld -eq 'CodeElsewhere') {
        $global:FakeRecordTypes.Add([pscustomobject]@{ sprk_recordlogicalname = 'sprk_invoice'; sprk_recordtypename = 'Invoice'; sprk_recordtypecode = 'BDRV'; statecode = 0 })
    }
}
$global:FakeBudgetWorld = $BudgetWorld
if ($IncludeStoredFile) {
    $global:FakeAttrs['sprk_storedfile.sprk_importbatch'] = @{ Type = 'Lookup'; Target = 'sprk_importbatch'; Delete = 'RemoveLink'; Secured = $true }
    Add-FakePerm 'prof-writer' 'sprk_storedfile' $b 4 4 4
    Add-FakePerm 'prof-reader' 'sprk_storedfile' $b 4 0 0
}
if ($Scenario -in 'Legacy', 'BaseliningTaken', 'BaseliningElsewhere', 'ExistingTypeWrong') {
    foreach ($c in $newCols) { $global:FakeAttrs.Remove("$b.$c") }
    $global:FakeAttrs["$b.sprk_batchstatus"].Options = $statusLabels[0..9]
    $global:FakePerms.Clear()
}
if ($Scenario -eq 'ExistingTypeWrong') { $global:FakeAttrs["$b.sprk_triggerpolicyhash"] = @{ Type = 'Integer' } }
if ($Scenario -eq 'NoBaselining') { $global:FakeAttrs["$b.sprk_batchstatus"].Options = $statusLabels[0..9] }
if ($Scenario -eq 'PersonWrongTarget') { $global:FakeAttrs["$b.sprk_stagedby"].Target = 'contact' }
if ($Scenario -eq 'JobPersonMissing') { $global:FakeAttrs.Remove("$j.sprk_initiatedby") }
if ($Scenario -eq 'JobPersonWrongType') { $global:FakeAttrs["$j.sprk_createdbyperson"] = @{ Type = 'String' } }
if ($Scenario -in 'UnsecuredPerson', 'SecuringTimesOut', 'SecuringRefused', 'UnsecuringRefused', 'UnsecuringNotKept', 'GrantNotUndone') {
    $global:FakeAttrs["$b.sprk_stagedby"].Secured = $false
    [void]$global:FakePerms.RemoveAll([Predicate[object]] { param($p) $p.Column -eq 'sprk_stagedby' })
}
if ($Scenario -eq 'MissingPermission') { [void]$global:FakePerms.RemoveAll([Predicate[object]] { param($p) $p.Column -eq 'sprk_rolledbackby' -and $p.Profile -eq 'prof-writer' }) }
if ($Scenario -eq 'WrongPermission') {
    foreach ($p in $global:FakePerms) { if ($p.Column -eq 'sprk_releasedby' -and $p.Profile -eq 'prof-reader') { $p.cancreate = 4; $p.canupdate = 4 } }
}
if ($Scenario -eq 'WriterHumanLater') { $global:FakeMembers['prof-writer'] += [pscustomobject]@{ systemuserid = 'u-person'; fullname = 'A person'; applicationid = $null } }
if ($Scenario -in 'WriterMembersCut', 'WriterMembersNoList') { $global:FakeMembers['prof-writer'] += [pscustomobject]@{ systemuserid = 'u-bff2'; fullname = 'Spaarke BFF 2'; applicationid = '0bff0000-0000-4000-8000-000000000002' } }
if ($Scenario -eq 'MigrationOnWriter') { $global:FakeMembers['prof-writer'] += [pscustomobject]@{ systemuserid = 'u-mig'; fullname = 'Spaarke Migration'; applicationid = $MigrationAppId } }
if ($Scenario -eq 'MigrationOnReader') { $global:FakeMembers['prof-reader'] += [pscustomobject]@{ systemuserid = 'u-mig'; fullname = 'Spaarke Migration'; applicationid = $MigrationAppId } }
# The migration user's teams (its own unit's default team, another unit's, a plain one) and which of them hold which profile.
$global:FakeTeams = @(
    [pscustomobject]@{ teamid = 'team-main'; name = 'Main unit'; isdefault = $true; teamtype = 0; _businessunitid_value = 'bu-main' }
    [pscustomobject]@{ teamid = 'team-other'; name = 'Other unit'; isdefault = $true; teamtype = 0; _businessunitid_value = 'bu-other' }
    [pscustomobject]@{ teamid = 'team-plain'; name = 'Plain team'; isdefault = $false; teamtype = 0; _businessunitid_value = 'bu-main' }
)
$global:FakeProfileTeams = @{ 'prof-writer' = @(); 'prof-reader' = @() }
if ($Scenario -eq 'MigrationByWriterTeam') { $global:FakeProfileTeams['prof-writer'] = @('team-main') }
if ($Scenario -in 'MigrationByTeam', 'MigrationReaderWrites', 'MigrationReaderEmpty', 'MigrationTeamsUnread') { $global:FakeProfileTeams['prof-reader'] = @('team-main') }
if ($Scenario -eq 'MigrationByOtherUnit') { $global:FakeProfileTeams['prof-reader'] = @('team-other') }
if ($Scenario -eq 'MigrationByPlainTeam') { $global:FakeProfileTeams['prof-reader'] = @('team-plain') }
if ($Scenario -eq 'MigrationByTwoTeams') { $global:FakeProfileTeams['prof-reader'] = @('team-main', 'team-plain') }
if ($Scenario -eq 'MigrationReaderWrites') { Add-FakePerm 'prof-reader' 'sprk_matter' 'sprk_elsewhere' 4 0 4 }
if ($Scenario -eq 'MigrationReaderRow') { $global:FakeProfiles['prof-mig'] = 'Spaarke Onboarding Migration Field Readers'; Add-FakePerm 'prof-mig' $b 'sprk_stagedby' 4 0 0; Add-FakePerm 'prof-mig' $b 'sprk_rolledbackby' 4 0 0 }
# One row per page.
function global:New-FakePage($Items, [string]$Uri) {
    $n = if ($Uri -match '&page=(\d+)$') { [int]$Matches[1] } else { 0 }
    $all = @($Items | Where-Object { $null -ne $_ })
    $r = [pscustomobject]@{ value = @(if ($n -lt $all.Count) { $all[$n] }) }
    if ($n + 1 -lt $all.Count) { $r | Add-Member -NotePropertyName '@odata.nextLink' -NotePropertyValue "$($Uri -replace '&page=\d+$', '')&page=$($n + 1)" }
    return $r
}
if ($Scenario -eq 'MissingColumn') { $global:FakeAttrs.Remove("$b.sprk_willraisecount") }
# The batch table's Web API entity set: what the C# pins, or (DerivedEntitySet) what Dataverse derives when the create sets none.
$global:FakeBatchEntitySet = if ($Scenario -eq 'DerivedEntitySet') { 'sprk_importbatchs' } else { 'sprk_importbatches' }

# Column auditing: the lookups the script audits start ON with -Audited, else OFF (DEV today). Every other column, and any lookup the
# fake creates, starts off. $FakeAuditPuts records each PUT that turned auditing on (cleared per run).
$global:FakeAuditKeys = @("$b.sprk_approval", "$b.sprk_crosswalksignoff") + @($personCols | ForEach-Object { "$b.$_" }) + @("$j.sprk_importbatch", 'sprk_storedfile.sprk_importbatch', 'sprk_decisionrecord.sprk_regardingimportbatch', 'sprk_decisionrecord.sprk_regardingbudget', 'sprk_decisionrecord.sprk_regardingbudgetrevision')
foreach ($k in $global:FakeAuditKeys) { if ($global:FakeAttrs.ContainsKey($k)) { $global:FakeAttrs[$k].Audit = [bool]$Audited } }
if ($AuditOffKey) {
    if (-not $global:FakeAttrs.ContainsKey($AuditOffKey)) { throw "FAKE: -AuditOffKey '$AuditOffKey' is not a column of the world" }
    $global:FakeAttrs[$AuditOffKey].Audit = $false
}
$global:FakeAuditPuts = [System.Collections.Generic.List[string]]::new()

# The picklist options as value / label pairs (a local choice numbers 100000000.. in label order; the job type is 0..).
foreach ($k in @($global:FakeAttrs.Keys)) {
    $a = $global:FakeAttrs[$k]
    if ($a.Type -ne 'Picklist') { continue }
    $base = if ($null -ne $a.Base) { [int]$a.Base } else { 100000000 }
    $n = $base
    $a.OptionList = [System.Collections.Generic.List[object]]::new()
    foreach ($l in $a.Options) { $a.OptionList.Add([pscustomobject]@{ Value = $n++; Label = $l }) }
}
if ($SignalWorld -eq 'Elsewhere') { $global:FakeAttrs['sprk_signal.sprk_resolutiontype'].OptionList.Add([pscustomobject]@{ Value = 100000006; Label = 'Closed - before monitoring' }) }
if ($Scenario -eq 'BaseliningTaken') { $global:FakeAttrs["$b.sprk_batchstatus"].OptionList.Add([pscustomobject]@{ Value = 100000010; Label = 'Archived' }) }
if ($Scenario -eq 'BaseliningElsewhere') { $global:FakeAttrs["$b.sprk_batchstatus"].OptionList.Add([pscustomobject]@{ Value = 100000011; Label = 'Baselining' }) }

function global:New-FakeLabel([string]$t) { [pscustomobject]@{ UserLocalizedLabel = [pscustomobject]@{ Label = $t } } }
function global:New-FakeNotFound {
    $ex = [System.Exception]::new('Not Found')
    $ex | Add-Member -NotePropertyName Response -NotePropertyValue ([pscustomobject]@{ StatusCode = 404 })
    throw $ex
}

function global:Invoke-RestMethod {
    [CmdletBinding()]
    param([string]$Uri, [string]$Method = 'GET', $Headers, $Body, [string]$ContentType)
    $p = $Uri -replace '^https://[^/]+/api/data/v9\.2/', ''
    if ($Method -ne 'GET') {
        $global:FakeWrites.Add("$Method $Uri")
        $json = if ($Body) { $Body | ConvertFrom-Json } else { $null }
        # An accepted column create: the column now exists. In the WrongTypeAfterCreate scenario it reads back with the wrong type.
        if ($Method -eq 'POST' -and $p -match "^EntityDefinitions\(LogicalName='(\w+)'\)/Attributes$") {
            $schema = [string]$json.SchemaName
            $type = if ($global:FakeScenario -eq 'WrongTypeAfterCreate') { 'Memo' } else { [regex]::Match([string]$json.'@odata.type', '\.(\w+)AttributeMetadata$').Groups[1].Value }
            $global:FakeAttrs["$($Matches[1]).$($schema.ToLowerInvariant())"] = @{ Type = $type }
        }
        # An accepted relationship create: the lookup column now exists on the referencing table.
        elseif ($Method -eq 'POST' -and $p -eq 'RelationshipDefinitions') {
            $global:FakeAttrs["$($json.ReferencingEntity).$(([string]$json.Lookup.SchemaName).ToLowerInvariant())"] = @{ Type = 'Lookup'; Target = $json.ReferencedEntity; Delete = $json.CascadeConfiguration.Delete; Archive = $json.CascadeConfiguration.Archive }
            Write-Host "RUNNER-RELATIONSHIP: $($json | ConvertTo-Json -Depth 20 -Compress)"
        }
        elseif ($Method -eq 'POST' -and $p -eq 'sprk_recordtype_refs') {
            Write-Host "RUNNER-RECORDTYPE: $($json | ConvertTo-Json -Compress)"
            $json | Add-Member -NotePropertyName statecode -NotePropertyValue 0
            if ($global:FakeBudgetWorld -ne 'NotKept') { $global:FakeRecordTypes.Add($json) }
            if ($global:FakeBudgetWorld -eq 'StoredTwice') { $global:FakeRecordTypes.Add($json) }
        }
        elseif ($Method -eq 'POST' -and $p -eq 'PublishXml') {
            if ($global:FakeSignalWorld -eq 'PublishStops' -and $global:FakeRun -eq 1) { throw 'FAKE: 403 the publish is refused' }
            foreach ($m in [regex]::Matches([string]$json.ParameterXml, '<entity>(\w+)</entity>')) { $global:FakePublished.Add($m.Groups[1].Value) }
        }
        # An accepted option insert on a local choice.
        elseif ($Method -eq 'POST' -and $p -eq 'InsertOptionValue') {
            $a = $global:FakeAttrs["$($json.EntityLogicalName).$($json.AttributeLogicalName)"]
            if (-not $a -or -not $a.OptionList) { throw "FAKE: InsertOptionValue on a column the world does not hold as a local choice" }
            $a.OptionList.Add([pscustomobject]@{ Value = [int]$json.Value; Label = [string]$json.Label.LocalizedLabels[0].Label })
            if ($json.EntityLogicalName -eq 'sprk_signal') { Write-Host "RUNNER-OPTIONDESCRIPTION: $($json.Description.LocalizedLabels[0].Label)" }
            if ($global:FakeSignalWorld -eq 'LosesOption' -and $json.EntityLogicalName -eq 'sprk_signal') { [void]$a.OptionList.RemoveAll([Predicate[object]] { param($x) $x.Value -eq 100000004 }) }
        }
        # A lookup column PUT (the script GETs the lookup, changes IsSecured or IsAuditEnabled and PUTs the whole column back).
        elseif ($Method -eq 'PUT' -and $p -match "^EntityDefinitions\(LogicalName='(\w+)'\)/Attributes\(LogicalName='(\w+)'\)/Microsoft\.Dynamics\.CRM\.LookupAttributeMetadata$") {
            $key = "$($Matches[1]).$($Matches[2])"
            $was = [bool]$global:FakeAttrs[$key].Secured
            if ([bool]$json.IsSecured -and -not $was -and $global:FakeScenario -eq 'SecuringRefused') { throw 'FAKE: the securing update is refused' }
            if (-not [bool]$json.IsSecured -and $was -and $global:FakeScenario -eq 'UnsecuringRefused') { throw 'FAKE: the unsecuring update is refused' }
            if (-not [bool]$json.IsSecured -and $was -and $global:FakeScenario -in 'UnsecuringNotKept', 'GrantNotUndone') { return $null }
            $global:FakeAttrs[$key].Secured = [bool]$json.IsSecured
            if ([bool]$json.IsSecured -and $global:FakeScenario -in 'SecuringTimesOut', 'UnsecuringRefused', 'UnsecuringNotKept') { throw 'FAKE: The operation has timed out.' }
            $auditNow = [bool]$json.IsAuditEnabled.Value
            if ($auditNow -and -not [bool]$global:FakeAttrs[$key].Audit) { $global:FakeAuditPuts.Add($key) }
            $global:FakeAttrs[$key].Audit = $auditNow
        }
        # A table definition PUT (auditing, entity set name): the batch table's entity set takes the body's value.
        elseif ($Method -eq 'PUT' -and $p -eq 'EntityDefinitions(meta-sprk_importbatch)') {
            if ($json.EntitySetName) { $global:FakeBatchEntitySet = [string]$json.EntitySetName }
        }
        # A field permission grant: refused (0x8004f508) unless the column is secured.
        elseif ($Method -eq 'POST' -and $p -eq 'fieldpermissions') {
            $a = $global:FakeAttrs["$($json.entityname).$($json.attributelogicalname)"]
            if ($global:FakeScenario -eq 'GrantNotUndone') { throw 'FAKE: the grant is refused' }
            if (-not $a -or -not $a.Secured) { throw "FAKE: 0x8004f508 $($json.entityname).$($json.attributelogicalname) is NOT secured" }
            $prof = ([regex]::Match([string]$json.'fieldsecurityprofileid@odata.bind', '\(([\w-]+)\)')).Groups[1].Value
            Add-FakePerm $prof $json.entityname $json.attributelogicalname $json.canread $json.cancreate $json.canupdate
        }
        return $null
    }
    $global:FakeReads.Add($p)
    $attrs = $global:FakeAttrs

    if ($p -match "^EntityDefinitions\(LogicalName='(\w+)'\)/Attributes\(LogicalName='(\w+)'\)(?:/Microsoft\.Dynamics\.CRM\.(\w+)AttributeMetadata)?(\?.*)?$") {
        $t = $Matches[1]; $c = $Matches[2]
        $a = $attrs["$t.$c"]
        if (-not $a) { New-FakeNotFound }
        $o = [pscustomobject]@{
            LogicalName = $c; AttributeType = $a.Type; MetadataId = "meta-$c"
            MaxLength = $a.MaxLength; RequiredLevel = [pscustomobject]@{ Value = $(if ($a.Required) { $a.Required } else { 'None' }) }
            Targets = @($a.Target); IsSecured = [bool]$a.Secured; IsAuditEnabled = [pscustomobject]@{ Value = [bool]$a.Audit }
            CanBeSecuredForRead = $true; CanBeSecuredForCreate = $true; CanBeSecuredForUpdate = $true
        }
        if ($a.Type -eq 'Picklist') {
            $opts = @($a.OptionList | ForEach-Object { [pscustomobject]@{ Value = $_.Value; Label = (New-FakeLabel $_.Label) } })
            $o | Add-Member -NotePropertyName OptionSet -NotePropertyValue ([pscustomobject]@{ IsGlobal = [bool]$a.Global; Options = $opts })
        }
        return $o
    }
    if ($p -match "^EntityDefinitions\(LogicalName='(\w+)'\)/ManyToOneRelationships\?.*ReferencingAttribute eq '(\w+)'") {
        $a = $attrs["$($Matches[1]).$($Matches[2])"]
        if (-not $a -or $a.Type -ne 'Lookup') { return [pscustomobject]@{ value = @() } }
        return [pscustomobject]@{ value = @([pscustomobject]@{
                    SchemaName = "rel_$($Matches[2])"; ReferencedEntity = $a.Target
                    CascadeConfiguration = [pscustomobject]@{
                        Delete = $a.Delete; Assign = 'NoCascade'; Share = 'NoCascade'; Unshare = 'NoCascade'; Reparent = 'NoCascade'
                        Merge = 'NoCascade'; RollupView = 'NoCascade'; Archive = $(if ($a.Archive) { $a.Archive } else { 'NoCascade' })
                    }
                }) }
    }
    if ($p -match "^EntityDefinitions\(LogicalName='(\w+)'\)(\?.*)?$") {
        $t = $Matches[1]
        if ($t -in 'sprk_importbatch', 'sprk_processingjob', 'sprk_decisionrecord', 'sprk_budget', 'sprk_budgetrevision', 'systemuser' -or ($global:FakeIncludeStoredFile -and $t -eq 'sprk_storedfile')) {
            return [pscustomobject]@{ LogicalName = $t; OwnershipType = 'UserOwned'; PrimaryNameAttribute = 'sprk_name'; IsAuditEnabled = [pscustomobject]@{ Value = $true }; MetadataId = "meta-$t"; EntitySetName = $(if ($t -eq 'sprk_importbatch') { $global:FakeBatchEntitySet } else { "${t}s" }) }
        }
        New-FakeNotFound
    }
    # Section C: ebilling-r1's purpose choice with 100000004 already present (the insert is not what these tests are about).
    if ($global:FakeIncludeStoredFile -and $p -eq "GlobalOptionSetDefinitions(Name='sprk_storedfilepurpose')/Microsoft.Dynamics.CRM.OptionSetMetadata") {
        $purposes = @{ 100000000 = 'Procedure source'; 100000001 = 'Invoice PDF'; 100000002 = 'Invoice supporting file'; 100000003 = 'Export file'; 100000004 = 'Import report' }
        # rules-engine-r1's values, as on DEV 2026-12-09; a relabelled one; a value nobody registered.
        if ($Scenario -in 'RulesPurposes', 'RulesPurposeRelabelled') { $purposes[100000005] = 'Rules release bundle'; $purposes[100000006] = 'Rules simulation report' }
        if ($Scenario -eq 'RulesPurposeRelabelled') { $purposes[100000006] = 'Something else' }
        if ($Scenario -eq 'UnknownPurpose') { $purposes[100000007] = 'Mystery' }
        return [pscustomobject]@{ Options = @($purposes.Keys | Sort-Object | ForEach-Object { [pscustomobject]@{ Value = $_; Label = (New-FakeLabel $purposes[$_]) } }) }
    }
    if ($p -match "^sprk_recordtype_refs\?.*sprk_recordlogicalname eq '(\w+)'(?: or sprk_recordtypecode eq '(\w+)')?$") {
        $name = $Matches[1]; $code = $Matches[2]
        return [pscustomobject]@{ value = @($global:FakeRecordTypes | Where-Object { $_.sprk_recordlogicalname -eq $name -or ($code -and $_.sprk_recordtypecode -eq $code) }) }
    }
    # Field security: the profile pair, its members and the permission rows.
    if ($p -match "^fieldsecurityprofiles\?.*name eq '([^']+)'") {
        $name = $Matches[1].Replace("''", "'")
        return [pscustomobject]@{ value = @($global:FakeProfiles.Keys | Where-Object { $global:FakeProfiles[$_] -eq $name } | ForEach-Object { [pscustomobject]@{ fieldsecurityprofileid = $_; name = $global:FakeProfiles[$_] } }) }
    }
    if ($p -match '^fieldsecurityprofiles\(([\w-]+)\)/(systemuserprofiles_association|teamprofiles_association)') {
        $prof = $Matches[1]
        if ($Matches[2] -eq 'teamprofiles_association') {
            if ($Scenario -eq 'WriterTeamsCut' -and $prof -eq 'prof-writer') { return [pscustomobject]@{} }
            return New-FakePage ($global:FakeTeams | Where-Object { $_.teamid -in $global:FakeProfileTeams[$prof] }) $Uri
        }
        if ($prof -eq 'prof-writer' -and $p -match '&page=1$') {
            if ($Scenario -eq 'WriterMembersCut') { throw 'FAKE: 403 members, page 2' }
            if ($Scenario -eq 'WriterMembersNoList') { return [pscustomobject]@{} }
        }
        return New-FakePage $global:FakeMembers[$prof] $Uri
    }
    if ($p -match "^fieldpermissions\?.*_fieldsecurityprofileid_value eq ([\w-]+) and entityname eq '(\w+)' and attributelogicalname eq '(\w+)'") {
        $prof = $Matches[1]; $t = $Matches[2]; $c = $Matches[3]
        return [pscustomobject]@{ value = @($global:FakePerms | Where-Object { $_.Profile -eq $prof -and $_.Table -eq $t -and $_.Column -eq $c }) }
    }
    # The migration identity: its user, its teams, and every permission of one profile.
    if ($p -match '^systemusers\?.*applicationid eq ([\w-]+)$') {
        return [pscustomobject]@{ value = @(if ($Matches[1] -eq $MigrationAppId) { [pscustomobject]@{ systemuserid = 'u-mig'; fullname = 'Spaarke Migration'; applicationid = $MigrationAppId; _businessunitid_value = 'bu-main' } }) }
    }
    if ($p -match '^systemusers\(u-mig\)/teammembership_association\?') {
        if ($Scenario -eq 'MigrationTeamsUnread') { throw 'FAKE: 403 teams' }
        return New-FakePage $global:FakeTeams $Uri
    }
    if ($p -match '^fieldpermissions\?\$select=entityname,attributelogicalname,cancreate,canupdate&\$filter=_fieldsecurityprofileid_value eq ([\w-]+)(&page=\d+)?$') {
        $prof = $Matches[1]
        return New-FakePage $(if ($Scenario -ne 'MigrationReaderEmpty') { $global:FakePerms | Where-Object { $_.Profile -eq $prof } | ForEach-Object { [pscustomobject]@{ entityname = $_.Table; attributelogicalname = $_.Column; cancreate = $_.cancreate; canupdate = $_.canupdate } } }) $Uri
    }
    throw "FAKE: unexpected GET $p"
}

$extra = @{}
if ($Apply) { $extra.Apply = $true }
if ($DryRun) { $extra.DryRun = $true }
if ($VerifyOnly) { $extra.VerifyOnly = $true }
if ($IncludeDecisionRecordBudgetLookups) { $extra.IncludeDecisionRecordBudgetLookups = $true }
if ($IncludeSignalBaselinedValue) { $extra.IncludeSignalBaselinedValue = $true }
if ($MigrationClientId) { $extra.MigrationClientId = $MigrationAppId }
if ($RecordTypeRowOnly) { $extra.RecordTypeRowOnly = $true }
if (-not $NoUrl) { $extra.DataverseUrl = $Url }
$env:DATAVERSE_URL = $EnvUrl
for ($run = 1; $run -le $Runs; $run++) {
    $global:FakeWrites.Clear()
    $global:FakeAuditPuts.Clear()
    $global:FakePublished = [System.Collections.Generic.List[string]]::new()
    $global:FakeRun = $run
    "RUNNER-RUN-BEGIN: $run"
    & $ScriptPath -IncludeDecisionRecordLookup:$IncludeDecisionRecordLookup -IncludeStoredFile:$IncludeStoredFile @extra
    "RUNNER-RUN-$run-EXIT: $LASTEXITCODE"
    "RUNNER-RUN-$run-NONGET: $($global:FakeWrites.Count)"
    "RUNNER-RUN-$run-AUDITPUTS: $($global:FakeAuditPuts.Count)"
    "RUNNER-RUN-$run-PUBLISHED: $($global:FakePublished -join ',')"
}
"RUNNER-EXIT: $LASTEXITCODE"
"RUNNER-CALLS: $($global:FakeTokenCalls + $global:FakeReads.Count + $global:FakeWrites.Count)"
"RUNNER-DRLOOKUPREADS: $(@($global:FakeReads | Where-Object { $_ -match 'sprk_regardingimportbatch' }).Count)"
"RUNNER-BUDGETREADS: $(@($global:FakeReads | Where-Object { $_ -match 'sprk_regardingbudget|sprk_recordtype_ref' }).Count)"
"RUNNER-SIGNALREADS: $(@($global:FakeReads | Where-Object { $_ -match 'sprk_signal' }).Count)"
if ($RecordTypeRowOnly) { $global:FakeReads | ForEach-Object { "RUNNER-READ: $_" } }
if ($global:FakeAttrs.ContainsKey('sprk_signal.sprk_resolutiontype')) { @($global:FakeAttrs['sprk_signal.sprk_resolutiontype'].OptionList) | Sort-Object Value | ForEach-Object { "RUNNER-RESOLUTION: $($_.Value)=$($_.Label)" } }
"RUNNER-NONGET: $($global:FakeWrites.Count)"
$global:FakeWrites | ForEach-Object { "RUNNER-WRITE: $_" }
$global:FakeAuditPuts | ForEach-Object { "RUNNER-AUDITPUT: $_" }
$global:FakeAuditKeys | Where-Object { $global:FakeAttrs.ContainsKey($_) } | ForEach-Object { "RUNNER-AUDIT: $_ $(if ($global:FakeAttrs[$_].Audit) { 'on' } else { 'off' })" }
$global:FakeAttrs.Keys | Where-Object { $_ -like "$b.*" } | Sort-Object | ForEach-Object { "RUNNER-ATTR: $_ $($global:FakeAttrs[$_].Type)$(if ($global:FakeAttrs[$_].Secured) { ' secured' })" }
@($global:FakeAttrs["$b.sprk_batchstatus"].OptionList) | Sort-Object Value | ForEach-Object { "RUNNER-STATUS: $($_.Value)=$($_.Label)" }
$global:FakePerms | ForEach-Object { "RUNNER-PERM: $($global:FakeProfiles[$_.Profile]) $($_.Table).$($_.Column) $($_.canread)/$($_.cancreate)/$($_.canupdate)" }
