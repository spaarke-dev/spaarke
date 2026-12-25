<#
.SYNOPSIS
    spaarke-data-onboarding-r1, task 049 - field security of the sprk_importbatch columns that decide whether a batch may load, and the
    field-secured lookup sprk_loadedby. DRY RUN BY DEFAULT; -Apply writes, -Verify checks, -Rollback unsecures.

.DESCRIPTION
    Who may do what (columns: the three lists below the parameters; a C# test reads those lines):

      Columns                              BFF writer profile   Shared writer profile   Migration reader profile   Reader profile
      approval columns and sprk_loadedby   read/create/update   -                       read                       read
      shared columns                       -                    read/create/update      -                          read
      sprk_stagedby (person column)        (schema script)      -                       read                       (schema script)

    PERSON COLUMNS: Setup-OnboardingBatchSchema.ps1 secures them and gives the BFF profiles their permissions; this script never secures or
    unsecures one. It adds one permission: the migration reader profile reads sprk_stagedby, because the extract stage compares it with
    the run's person (task 031). A person column that is not secured is refused: run Setup-OnboardingBatchSchema.ps1 first. For
    sprk_createdbyperson, sprk_triggerpolicyrequestedby, sprk_releasedby and sprk_rolledbackby it changes nothing; -Verify proves that
    the migration identity cannot write them.

    Profiles and members:
      "Spaarke BFF-Managed Field Writers"            exists already; exactly the -BffApplicationIds application users. Never created here.
      "Spaarke BFF-Managed Field Readers"            exists already; the people who use the screens, through their teams. Never created here.
      "Spaarke Import Batch Shared Field Writers"    created here, empty; exactly the BFF application users and the migration identity.
      "Spaarke Onboarding Migration Field Readers"   created here, empty; exactly the migration identity.
    Task 021 (scripts/onboarding/) defines a role and an application user for the migration identity and no field security profile, so
    there is none to reuse.

    THE MIGRATION IDENTITY is refused in the BFF writer profile on every path, and in the reader profile with one exception: the rule is
    OnboardingFieldSecurity.psm1's, shared with Setup-OnboardingBatchSchema.ps1. It is also refused in the platform's System Administrator
    field security profile, by any route, and when it holds the System Administrator role: both write every secured column. Whatever
    cannot be read is refused. Its other roles are checked by task 021's scripts.

    THIS SCRIPT NEVER ADDS OR REMOVES A PROFILE MEMBER, as Setup-OnboardingBatchSchema.ps1 and Set-SecureFlagFieldSecurity.ps1 never do:
    membership is the lock, so it is an operator step. The first -Apply creates the two profiles, prints the exact members to add, and
    secures nothing. Add them, then run -Apply again.

    MODES (they exclude each other)
      (none)     Dry run: read calls only, WOULD lines. Also lists the roles that hold Write on sprk_importbatch, names and depths only.
                 Keep that output out of git.
      -Apply     Checks everything first and writes nothing when anything conflicts. Refuses while a batch is Loading or a stage run is
                 active, or while either cannot be read (asked at the start and again before each column). Needs -ConfirmBffAndJobLive (see
                 ORDER). Then one column at a time, the approval columns first and sprk_approval first of all: secure it, grant every
                 profile at once, and after each grant
                 read back that the column is secured, that every granted profile holds exactly its rights and that no other profile
                 holds a permission on it. Dataverse refuses a field permission on a column that is not secured yet (0x8004f508), so the
                 grants cannot come first; what can be checked first (profiles, members, existing permissions) is.
                 If anything fails on a column, that column goes back to how it was found and the run stops (exit 1): once a securing
                 update was sent, the unsecuring one is always sent, whatever the column reads. A column that was secured before this run
                 keeps the permissions this run gave it that read back right. If the revert is refused or not confirmed, the script prints
                 "RECOVERY REQUIRED NOW" with the column, its state and both remedies, repeats the column and its state on the last line,
                 and touches no further column.
                 A second -Apply completes any half-done state. When there is nothing left to do it changes no column, permission or
                 profile; it only publishes the table, as every -Apply does, because an earlier publish may have failed.
      -Verify    Read calls only. Every column secured, auditing on for sprk_loadedby, exactly the permissions above and no
                 others (the platform's own System Administrator profile excepted, matched by its fixed id), exactly the members
                 above, and the platform's own answer
                 (RetrievePrincipalAttributePrivileges, a read-only function) for two users: the migration identity may read and not
                 write the approval columns and sprk_stagedby, and may not write the four other person columns; the ordinary user
                 named with -OrdinaryUserId may read and not write any of the eleven. No single column of these sixteen is shared
                 on a record (principalobjectattributeaccess). The platform's System Administrator field security profile holds no
                 team and no user without the System Administrator role.
                 No batch is written, changed or needed.
      -Rollback  Unsecures these eleven columns, the approval columns last and sprk_approval last of all, publishes the table and does
                 nothing else. Profiles, members, permissions, data and sprk_loadedby all stay, and the person columns stay secured.
                 Refuses while a batch is Loading or a stage run is active, exactly as -Apply does.

    sprk_loadedby (-> systemuser): created with Restrict on delete. If Dataverse refuses that, the script says so and creates it with
    RemoveLink; the user record is then never deleted (runbook, task 080). Column auditing is switched on (owner
    decision 2026-12-08, as the schema script does for its lookups). Its one writer is the BFF's load-start route (task 042).

    ORDER, in every environment, DEV included:
      1. the BFF whose generic create, update and field-mapping paths refuse these columns and whose stage-start route voids an approval
         (task 042);
      2. the onboarding job that refuses to extract a batch with an approval (task 031);
      3. this script.
    -Apply needs -ConfirmBffAndJobLive, by which the operator confirms that 1 and 2 are live in the environment; without it, exit 2.
    A live run needs the owner's OK for that environment; never run it from an agent session.

    NOT here: Restrict on delete for the eight lookups to sprk_importbatch waits for ip-module-r1's Set-LookupDeleteBehavior helper.

    Environments: a dry run, -Apply and -Rollback run against DEV only, as the schema script does. -Verify writes nothing and may target
    any environment. Credentials: the operator's own az token. ADR-002: no plugin.

    Exit codes: 0 = done, nothing to do, or a dry run with nothing in the way; 1 = error, or a -Verify gap; 2 = refused (every reason listed).

.PARAMETER DataverseUrl
    Dataverse environment URL. Defaults to $env:DATAVERSE_URL, else the dev environment.

.PARAMETER BffApplicationIds
    Application (client) ids of the BFF's Dataverse application users. Required in every mode but -Rollback.

.PARAMETER MigrationClientId
    Application (client) id of the onboarding job's managed identity (customer.bicep output onboardingJobIdentityClientId; the -ClientId of
    scripts/onboarding/Set-OnboardingMigrationUser.ps1). Required in every mode but -Rollback.

.PARAMETER OrdinaryUserId
    -Verify only, and required there: the systemuserid of one enabled person who uses the screens and is no System Administrator.

.PARAMETER ConfirmBffAndJobLive
    Required with -Apply: the operator confirms that the BFF with the void route (task 042) and the job that refuses to extract a batch with
    an approval (task 031) are live in this environment.

.PARAMETER SolutionUniqueName
    Unmanaged solution the lookup and the two new profiles are added to. Default SpaarkeMaster.

.PARAMETER ReaderProfileName
    The existing reader profile. Default "Spaarke BFF-Managed Field Readers".

.PARAMETER WriterProfileName
    The existing BFF writer profile. Default "Spaarke BFF-Managed Field Writers".

.EXAMPLE
    pwsh scripts/dataverse/Setup-OnboardingBatchSecurity.ps1 -BffApplicationIds <id1>,<id2> -MigrationClientId <id>            # dry run
    pwsh scripts/dataverse/Setup-OnboardingBatchSecurity.ps1 -BffApplicationIds <id1>,<id2> -MigrationClientId <id> -Apply -ConfirmBffAndJobLive     # owner OK first
    pwsh scripts/dataverse/Setup-OnboardingBatchSecurity.ps1 -BffApplicationIds <id1>,<id2> -MigrationClientId <id> -Verify -OrdinaryUserId <systemuserid>
    pwsh scripts/dataverse/Setup-OnboardingBatchSecurity.ps1 -Rollback                                                         # owner OK first

.NOTES
    Project: spaarke-data-onboarding-r1, task 049. Tests: tests/scripts/Setup-OnboardingBatchSecurity.Tests.ps1 (a fake Dataverse).
#>

using module ../ebilling/EbillingSchema.psm1
using module ./OnboardingFieldSecurity.psm1

[CmdletBinding()]
param(
    [string]$DataverseUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string[]]$BffApplicationIds,
    [string]$MigrationClientId,
    [string]$OrdinaryUserId,
    [switch]$Apply,
    [switch]$Verify,
    [switch]$Rollback,
    [switch]$ConfirmBffAndJobLive,
    [string]$SolutionUniqueName = 'SpaarkeMaster',
    [string]$ReaderProfileName = 'Spaarke BFF-Managed Field Readers',
    [string]$WriterProfileName = 'Spaarke BFF-Managed Field Writers'
)

$ErrorActionPreference = 'Stop'
$DataverseUrl = $DataverseUrl.TrimEnd('/')
$DevUrl = 'https://spaarkedev1.crm.dynamics.com'

# ---------------------------------------------------------------------------------------------------------------
# Constants. A C# test reads the three column lines: keep each one a single-line, top-level assignment.
# ---------------------------------------------------------------------------------------------------------------

# The approval group. sprk_triggerpolicyrequest is in it because the request must have the same single writer as sprk_triggerpolicyrequestedby,
# which names its author.
$ApprovalColumns = @('sprk_approval','sprk_approvedmappingversion','sprk_approvedreporthash','sprk_triggerpolicyhash','sprk_triggerpolicyrequest')
$SharedColumns = @('sprk_batchstatus','sprk_reporthash','sprk_mappingversion','sprk_triggerpolicy','sprk_statuschangedon')
$LoadedByColumn = 'sprk_loadedby'
# Person columns, secured by Setup-OnboardingBatchSchema.ps1 and never by this script. The job reads the first list (task 031: the extract
# compares sprk_stagedby with the run's person), so this script adds that one permission. The second list -Verify only checks.
$JobReadPersonColumns = @('sprk_stagedby')
$JobNoWritePersonColumns = @('sprk_createdbyperson', 'sprk_triggerpolicyrequestedby', 'sprk_releasedby', 'sprk_rolledbackby')

$Batch = 'sprk_importbatch'
$ColumnTypes = @{
    sprk_approval = 'Lookup'; sprk_approvedmappingversion = 'Integer'; sprk_approvedreporthash = 'String'; sprk_triggerpolicyhash = 'String'; sprk_triggerpolicyrequest = 'Memo'
    sprk_batchstatus = 'Picklist'; sprk_reporthash = 'String'; sprk_mappingversion = 'Integer'; sprk_triggerpolicy = 'Memo'; sprk_statuschangedon = 'DateTime'
    sprk_loadedby = 'Lookup'
}
$SharedWriterProfileName = 'Spaarke Import Batch Shared Field Writers'
$MigrationReaderProfileName = 'Spaarke Onboarding Migration Field Readers'
$SystemAdministratorProfileId = '572329c1-a042-4e22-be47-367c6374ea45'        # the platform's own profile, the same id in every environment
$SystemAdministratorRoleTemplateId = '627090ff-40a3-4053-8790-584edc5be201'   # as SdkColumnReadPermissionSource
$DepthNames = @{ 1 = 'Basic'; 2 = 'Local'; 4 = 'Deep'; 8 = 'Global' }
$StatusLoading = 100000004                     # ImportBatchStatus.Loading
$StageRunJobType = 8                           # ImportBatchStageRuns.JobType
$EndedRunStatuses = @(2, 3, 4)                 # ProcessingJobStatus Completed, Failed, Cancelled: every other status is active
$SignalClaimKeyPrefix = 'onb-sig:'             # ImportBatchStageRuns.SignalClaimKeyPrefix: such a row is no stage run

$OrderLines = @(
    '1. the BFF whose generic paths refuse these columns and whose stage-start route voids an approval (task 042);'
    '2. the onboarding job that refuses to extract a batch with an approval (task 031);'
    '3. this script.'
)

# What each column gets. Write 4 = create and update allowed, 0 = read only; every grant includes Read. The writer comes first.
# The order of the plan is the order of the run: the approval columns, then sprk_loadedby, then the shared columns.
$ApprovalGrants = @(@{ Profile = $WriterProfileName; Write = 4 }, @{ Profile = $ReaderProfileName; Write = 0 }, @{ Profile = $MigrationReaderProfileName; Write = 0 })
$SharedGrants = @(@{ Profile = $SharedWriterProfileName; Write = 4 }, @{ Profile = $ReaderProfileName; Write = 0 })
$Plan = @(
    @($ApprovalColumns) + @($LoadedByColumn) | ForEach-Object { [pscustomobject]@{ Column = $_; Type = $ColumnTypes[$_]; Grants = $ApprovalGrants; MigrationWrites = $false; GrantOnly = $false } }
    $SharedColumns | ForEach-Object { [pscustomobject]@{ Column = $_; Type = $ColumnTypes[$_]; Grants = $SharedGrants; MigrationWrites = $true; GrantOnly = $false } }
)
# GrantOnly: the column must be secured already, with the BFF profiles' permissions; only the migration reader's permission is added here.
$PersonPlan = @($JobReadPersonColumns | ForEach-Object { [pscustomobject]@{ Column = $_; Type = 'Lookup'; Grants = $ApprovalGrants; MigrationWrites = $false; GrantOnly = $true } })

$Mode = if ($Apply) { 'Apply' } elseif ($Verify) { 'Verify' } elseif ($Rollback) { 'Rollback' } else { 'DryRun' }
$State = Initialize-EbillingSchema -EnvironmentUrl $DataverseUrl -SolutionUniqueName $SolutionUniqueName -DryRun:($Mode -in 'DryRun', 'Verify') -Entity $Batch
$script:Changes = [System.Collections.Generic.List[string]]::new()
$script:SecuringSent = $false # whether this run sent an update that secures the column in hand
$script:Unrecovered = $null   # the column left field-secured without all of its grants, and its state: named again on the last line

# ---------------------------------------------------------------------------------------------------------------
# Helpers
# ---------------------------------------------------------------------------------------------------------------

function Write-Section([string]$Text) { Write-Host $Text -ForegroundColor Cyan }

# Every write of this script but Add-Lookup's (which has the same stop in the shared module) goes through here.
function Invoke-Write([string]$Method, [string]$Path, $Body, [hashtable]$ExtraHeaders = @{}) {
    if ($Mode -in 'DryRun', 'Verify') { throw "BUG: a write ($Method $Path) was attempted in $Mode mode. Nothing was sent." }
    return Invoke-Dv -Path $Path -Method $Method -Body $Body -ExtraHeaders $ExtraHeaders
}

function Format-Row($Row) { return "read=$($Row.canread) create=$($Row.cancreate) update=$($Row.canupdate)" }
function Format-Grant($Grant) { return "read=4 create=$($Grant.Write) update=$($Grant.Write)" }
function Test-RowMatches($Row, $Grant) { return ($Row.canread -eq 4 -and $Row.cancreate -eq $Grant.Write -and $Row.canupdate -eq $Grant.Write) }

function Get-ColumnState([string]$Column) {
    return Get-Attr $Batch $Column 'LogicalName,AttributeType,MetadataId,IsSecured,CanBeSecuredForRead,CanBeSecuredForCreate,CanBeSecuredForUpdate,IsAuditEnabled'
}

# A column that must be there: an unreadable one is an error, never "not secured".
function Test-ColumnSecured([string]$Column) {
    $a = Get-ColumnState $Column
    if (-not $a -or $null -eq $a.IsSecured) { throw "$Batch.$Column could not be read" }
    return [bool]$a.IsSecured
}

# Every permission row on the column, whichever profile holds it.
function Get-ColumnRows([string]$Column) {
    $rows = Get-DvAll "fieldpermissions?`$select=fieldpermissionid,canread,cancreate,canupdate&`$expand=fieldsecurityprofileid(`$select=fieldsecurityprofileid,name)&`$filter=entityname eq '$Batch' and attributelogicalname eq '$Column'"
    return , @($rows | ForEach-Object {
            [pscustomobject]@{ Id = $_.fieldpermissionid; ProfileId = Format-Id $_.fieldsecurityprofileid.fieldsecurityprofileid; Profile = [string]$_.fieldsecurityprofileid.name; canread = $_.canread; cancreate = $_.cancreate; canupdate = $_.canupdate }
        } | Where-Object { $_.ProfileId -ne $SystemAdministratorProfileId })
}

# How the rows on a column differ from its plan: Missing (grants without a row) and Wrong (texts: a row that differs, or one not planned).
function Compare-ColumnRows($Spec, $Rows, $ProfileIds) {
    $missing = [System.Collections.Generic.List[object]]::new()
    $wrong = [System.Collections.Generic.List[string]]::new()
    $planned = @()
    foreach ($g in $Spec.Grants) {
        $id = $ProfileIds[$g.Profile]
        $own = @($Rows | Where-Object { $id -and $_.ProfileId -eq $id })
        if ($id) { $planned += $id }
        if ($own.Count -eq 0) { $missing.Add($g) }
        foreach ($r in $own) { if (-not (Test-RowMatches $r $g)) { $wrong.Add("'$($g.Profile)' on $Batch.$($Spec.Column) is $(Format-Row $r); expected $(Format-Grant $g)") } }
    }
    foreach ($r in @($Rows | Where-Object { $_.ProfileId -notin $planned })) { $wrong.Add("'$($r.Profile)' holds a permission on $Batch.$($Spec.Column) that is not planned ($(Format-Row $r))") }
    return [pscustomobject]@{ Missing = $missing.ToArray(); Wrong = $wrong.ToArray() }
}

function Get-DeleteBehavior([string]$Column) {
    $rel = @((Invoke-Dv "EntityDefinitions(LogicalName='$Batch')/ManyToOneRelationships?`$select=SchemaName,ReferencedEntity,CascadeConfiguration&`$filter=ReferencingAttribute eq '$Column'").value) | Select-Object -First 1
    return [string]$rel.CascadeConfiguration.Delete
}

function Get-OptionValues([string]$Column) {
    $pk = Get-DvOrNull "EntityDefinitions(LogicalName='$Batch')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata?`$select=LogicalName&`$expand=OptionSet(`$select=Options)" -Retries 2
    return , @($pk.OptionSet.Options | ForEach-Object { [int]$_.Value })
}

# Sets IsSecured with a typed GET-then-PUT and reads it back (copied from Deploy-EbillingProcedureSchema.ps1). A choice's definition may
# need its OptionSet in the PUT: one retry with it expanded. Securing a choice must not lose an option.
function Set-ColumnSecured($Spec, [bool]$Value) {
    $tag = "$Batch.$($Spec.Column)"
    $path = "EntityDefinitions(LogicalName='$Batch')/Attributes(LogicalName='$($Spec.Column)')/Microsoft.Dynamics.CRM.$($Spec.Type)AttributeMetadata"
    $isChoice = $Spec.Type -eq 'Picklist'
    $before = @()   # an option read that fails stops a securing update, never an unsecuring one
    if ($isChoice) { try { $before = Get-OptionValues $Spec.Column } catch { if ($Value) { throw } } }
    $a = Get-DvOrNull $path -Retries 4
    if (-not $a) { throw "$tag was not found ($($Spec.Type))." }
    $a.IsSecured = $Value
    if ($Value) { $script:SecuringSent = $true }
    try { Invoke-Write PUT $path $a @{ 'MSCRM.MergeLabels' = 'true' } | Out-Null }
    catch {
        if (-not $isChoice) { throw }
        Write-Host "    PUT of $tag refused without its OptionSet ($($_.Exception.Message)); retrying once with `$expand=OptionSet..." -ForegroundColor DarkYellow
        $a = Get-DvOrNull "${path}?`$expand=OptionSet" -Retries 2
        $a.IsSecured = $Value
        Invoke-Write PUT $path $a @{ 'MSCRM.MergeLabels' = 'true' } | Out-Null
    }
    for ($i = 0; ; $i++) {
        if ((Test-ColumnSecured $Spec.Column) -eq $Value) { break }
        if ($i -ge 5) { throw "$tag still reads IsSecured=$(-not $Value) after the update." }
        Start-Sleep -Seconds 5
    }
    if ($isChoice) {
        $after = Get-OptionValues $Spec.Column
        $lost = @($before | Where-Object { $_ -notin $after })
        if ($lost.Count -gt 0) { throw "$tag lost option value(s) $($lost -join ', ') in the update; restore them before anything else." }
    }
}

function Add-FieldPermission([string]$ProfileId, [string]$Column, [int]$Write) {
    # Securing propagates asynchronously: a grant right after it can be refused 0x8004f508 "... is NOT secured". Retry that one error.
    for ($attempt = 1; ; $attempt++) {
        try {
            Invoke-Write POST 'fieldpermissions' @{
                entityname = $Batch; attributelogicalname = $Column
                canread = 4; cancreate = $Write; canupdate = $Write
                'fieldsecurityprofileid@odata.bind' = "/fieldsecurityprofiles($ProfileId)"
            } | Out-Null
            return
        }
        catch {
            if ("$($_.Exception.Message)" -notmatch '0x8004f508' -or $attempt -ge 12) { throw }
            Write-Host "    $Batch.$Column not yet seen as secured by the field-permission service; retrying ($attempt/12)..."
            Start-Sleep -Seconds 5
        }
    }
}

# For a finally block: publishes, and when an error already stopped the run, reports a failed publish without taking that error's place. The
# first cause is then the last thing reported, with its own exit code.
function Complete-Publish($FirstCause) {
    try { Publish-Batch }
    catch {
        if (-not $FirstCause) { throw }
        Write-Host "  FAIL     $($_.Exception.Message)" -ForegroundColor Red
    }
}

# Publishes the one table at the end of every -Apply and -Rollback, also when this run changed nothing: an earlier run may have failed to
# publish, and no read tells. Also when a later column stopped the run. After a failed revert nothing more is touched: both remedies publish.
function Publish-Batch {
    if ($script:Unrecovered) { return }
    try { Invoke-Write POST 'PublishXml' @{ ParameterXml = "<importexportxml><entities><entity>$Batch</entity></entities></importexportxml>" } | Out-Null }
    catch { throw "the changes above are made but $Batch could not be published ($($_.Exception.Message)): run this again, which publishes it" }
    Write-Host "  published $Batch" -ForegroundColor Green
}

# ---------------------------------------------------------------------------------------------------------------
# Load activity
# ---------------------------------------------------------------------------------------------------------------

# Why field security must not change now, or $null: a batch is Loading, a stage run has not ended, or either cannot be read. Every row is
# read and judged here, not by a filter: a status the caller cannot read comes back empty, and a filter would leave that row out.
function Get-LoadActivity {
    try {
        foreach ($b in (Get-DvAll "sprk_importbatches?`$select=sprk_importbatchid,sprk_batchstatus")) {
            if ($null -eq $b.sprk_batchstatus) { return "the status of batch $($b.sprk_importbatchid) cannot be read" }
            if ([int]$b.sprk_batchstatus -eq $StatusLoading) { return "batch $($b.sprk_importbatchid) is Loading" }
        }
        foreach ($r in (Get-DvAll "sprk_processingjobs?`$select=sprk_processingjobid,sprk_status,sprk_idempotencykey&`$filter=sprk_jobtype eq $StageRunJobType")) {
            if ("$($r.sprk_idempotencykey)".StartsWith($SignalClaimKeyPrefix, [StringComparison]::Ordinal)) { continue }
            if ($null -eq $r.sprk_status) { return "the status of stage run $($r.sprk_processingjobid) cannot be read" }
            if ([int]$r.sprk_status -notin $EndedRunStatuses) { return "stage run $($r.sprk_processingjobid) is active (status $($r.sprk_status))" }
        }
        return $null
    }
    catch { return "whether a batch is Loading or a stage run is active could not be read ($($_.Exception.Message))" }
}

function Assert-NoLoadActivity {
    $why = Get-LoadActivity
    if ($why) { throw [EscalationException]::new("$why. Field security is not changed while a batch loads or a stage run is active: wait for it to end, then run this again. Nothing further was changed.") }
}

# ---------------------------------------------------------------------------------------------------------------
# Secure and grant one column
# ---------------------------------------------------------------------------------------------------------------

function Get-ColumnStateText($Spec, $ProfileIds) {
    try {
        $rows = Get-ColumnRows $Spec.Column
        $held = foreach ($g in $Spec.Grants) {
            $own = @($rows | Where-Object { $_.ProfileId -eq $ProfileIds[$g.Profile] }) | Select-Object -First 1
            "'$($g.Profile)' $(if ($own) { Format-Row $own } else { 'has NO permission' })"
        }
        return "field-secured=$(Test-ColumnSecured $Spec.Column); $($held -join '; ')"
    }
    catch { return "its state could not be read ($($_.Exception.Message))" }
}

# Puts a column back as this run found it. Never throws: the error that brought us here is the one to report.
#   Found unsecured: once a securing update was sent, the unsecuring one is sent, whatever IsSecured reads: a read can be stale, and a
#   refused or timed-out update can still have been stored. Then the permissions this run added are removed. While it may be secured they
#   are kept, because without them nobody but an administrator could use the column.
#   Found secured: the planned permissions this run added stay when they read back right; only a wrong one is removed.
function Restore-Column($Spec, $ProfileIds, [bool]$WasSecured, [string[]]$RowIdsBefore, [string]$Cause) {
    $tag = "$Batch.$($Spec.Column)"
    Write-Host "  FAIL     ${tag}: $Cause" -ForegroundColor Red
    if (-not $WasSecured) {
        if (-not $script:SecuringSent) { Write-Host "  NOTE     no update of $tag was sent: it is as this run found it" -ForegroundColor Yellow; return }
        $revertError = $null
        try { Set-ColumnSecured $Spec $false } catch { $revertError = $_.Exception.Message }   # throws when refused and when not read back
        if ($revertError) {
            $stateText = Get-ColumnStateText $Spec $ProfileIds
            $script:Unrecovered = "${tag}: $stateText"
            Write-Host ''
            Write-Host "  !!! RECOVERY REQUIRED NOW - $tag may be field-secured WITHOUT all of its grants !!!" -ForegroundColor Red
            Write-Host "  State: $stateText" -ForegroundColor Red
            Write-Host "  What failed: $Cause" -ForegroundColor Red
            Write-Host "  Then the revert was refused or not confirmed: $revertError" -ForegroundColor Red
            Write-Host '  No further column is touched. Do ONE of these, now:' -ForegroundColor Red
            Write-Host '    (1) fix the cause and re-run this script with -Apply: on a column that is already secured it adds only the missing grants;' -ForegroundColor Red
            Write-Host "    (2) unsecure the column: make.powerapps.com > Tables > $Batch > Columns > $($Spec.Column) > Advanced options > clear" -ForegroundColor Red
            Write-Host "        'Enable column security', save, publish $Batch." -ForegroundColor Red
            return
        }
        Write-Host "  REVERTED $tag is NOT field-secured, as this run found it" -ForegroundColor Yellow
    }
    try {
        foreach ($r in @((Get-ColumnRows $Spec.Column) | Where-Object { $_.Id -notin $RowIdsBefore })) {
            $grant = $Spec.Grants | Where-Object { $ProfileIds[$_.Profile] -eq $r.ProfileId } | Select-Object -First 1
            if (-not $grant) { continue }
            if ($WasSecured -and (Test-RowMatches $r $grant)) { Write-Host "  KEPT     the permission of '$($r.Profile)' on $tag ($(Format-Row $r))" -ForegroundColor Yellow; continue }
            Invoke-Write DELETE "fieldpermissions($($r.Id))" $null | Out-Null
            Write-Host "  REVERTED removed the permission this run gave '$($r.Profile)' on $tag" -ForegroundColor Yellow
        }
    }
    catch { Write-Host "  NOTE     a permission this run added on $tag may remain ($($_.Exception.Message))" -ForegroundColor Yellow }
    if ($Spec.GrantOnly) { Write-Host "  NOTE     ${tag} stays secured, as Setup-OnboardingBatchSchema.ps1 requires. Fix the cause and re-run -Apply. State: $(Get-ColumnStateText $Spec $ProfileIds)" -ForegroundColor Yellow }
    elseif ($WasSecured) {
        $script:Unrecovered = "${tag}: $(Get-ColumnStateText $Spec $ProfileIds)"
        Write-Host "  !!! RECOVERY REQUIRED NOW - $tag was field-secured without all of its grants before this run, and still is. Fix the cause and re-run -Apply, or unsecure it. !!!" -ForegroundColor Red
    }
}

# Reads the column back: secured, no permission that differs from the plan or is not planned, and none missing but those still to be granted.
function Assert-ColumnState($Spec, $ProfileIds, [string[]]$StillToGrant) {
    if (-not (Test-ColumnSecured $Spec.Column)) { throw 'it does not read back as field-secured' }
    $now = Compare-ColumnRows $Spec (Get-ColumnRows $Spec.Column) $ProfileIds
    $bad = @($now.Wrong) + @($now.Missing | Where-Object { $_.Profile -notin $StillToGrant } | ForEach-Object { "'$($_.Profile)' has no permission" })
    if ($bad.Count -gt 0) { throw "the permissions do not read back as planned: $($bad -join '; ')" }
}

# Secures one column and grants its profiles at once. Anything short of "secured with exactly the planned rows" puts the column back.
function Invoke-ColumnSecurity($Spec, $ProfileIds) {
    $tag = "$Batch.$($Spec.Column)"
    $script:SecuringSent = $false
    $wasSecured = Test-ColumnSecured $Spec.Column
    if ($Spec.GrantOnly -and -not $wasSecured) { throw [EscalationException]::new("$tag is not field-secured: run Setup-OnboardingBatchSchema.ps1 first, which secures it. Nothing further was changed.") }
    $rowsBefore = Get-ColumnRows $Spec.Column
    if ($wasSecured -and (Compare-ColumnRows $Spec $rowsBefore $ProfileIds).Missing.Count -eq 0) { Write-Host "  skipped  $tag (secured, profiles granted)" -ForegroundColor Yellow; return }
    Assert-NoLoadActivity

    $complete = $false
    $cause = 'the run was interrupted'
    try {
        if (-not $wasSecured) { Set-ColumnSecured $Spec $true }
        $todo = @((Compare-ColumnRows $Spec (Get-ColumnRows $Spec.Column) $ProfileIds).Missing)
        for ($i = 0; $i -lt $todo.Count; $i++) {
            Add-FieldPermission $ProfileIds[$todo[$i].Profile] $Spec.Column $todo[$i].Write
            Assert-ColumnState $Spec $ProfileIds @($todo | Select-Object -Skip ($i + 1) | ForEach-Object { $_.Profile })
            Write-Host "  DONE     granted '$($todo[$i].Profile)' on $tag ($(Format-Grant $todo[$i])), read back" -ForegroundColor Green
        }
        Assert-ColumnState $Spec $ProfileIds @()
        $complete = $true
    }
    catch { $cause = $_.Exception.Message; throw }
    finally { if (-not $complete) { Restore-Column $Spec $ProfileIds $wasSecured @($rowsBefore | ForEach-Object { $_.Id }) $cause } }   # also on Ctrl+C
    $script:Changes.Add($tag)
    if (-not $wasSecured) { Write-Host "  DONE     secured $tag" -ForegroundColor Green }
}

function Add-LoadedByLookup {
    $lookup = @{
        Column = $LoadedByColumn; SchemaName = 'sprk_LoadedBy'; RelSchema = "sprk_systemuser_${Batch}_loadedby"; Target = 'systemuser'; Display = 'Loaded By'; MenuBehavior = 'DoNotDisplay'
        Description = 'The identity that loads this batch, recorded once. Written only by the BFF at load start (task 042). Field-secured: the BFF writes, the approver side and the migration identity read.'
    }
    try { Add-Lookup @lookup -DeleteBehavior 'Restrict' }
    catch {
        if ($_.Exception.Data['Status'] -ne 400) { throw }
        Write-Host "  NOTE     Dataverse refused Restrict on delete for $LoadedByColumn ($($_.Exception.Message)). Creating it with RemoveLink: the user record of a loading identity must never be deleted (runbook, task 080)." -ForegroundColor Yellow
        Add-Lookup @lookup -DeleteBehavior 'RemoveLink'
    }
    $script:Changes.Add("$Batch.$LoadedByColumn (created)")
}

# Column auditing of sprk_loadedby (owner decision 2026-12-08: every lookup these scripts create is audited), with a full PUT of the column as
# Set-LookupAudit in Setup-OnboardingBatchSchema.ps1 does. Auditing of the table itself is that script's.
function Set-LoadedByAudit {
    $tag = "$Batch.$LoadedByColumn"
    $path = "EntityDefinitions(LogicalName='$Batch')/Attributes(LogicalName='$LoadedByColumn')/Microsoft.Dynamics.CRM.LookupAttributeMetadata"
    $a = Get-DvOrNull $path -Retries 4
    if (-not $a) { throw "$tag was not found (lookup)." }
    if ($a.IsAuditEnabled.Value -eq $true) { Write-Host "  skipped  $tag auditing (on)" -ForegroundColor Yellow; return }
    Assert-NoLoadActivity
    $a.IsAuditEnabled.Value = $true
    Invoke-WhilePropagating { Invoke-Write PUT $path $a @{ 'MSCRM.MergeLabels' = 'true' } | Out-Null }
    for ($i = 0; $i -lt 12; $i++) {
        if ((Get-ColumnState $LoadedByColumn).IsAuditEnabled.Value -eq $true) {
            $script:Changes.Add("$tag auditing"); Write-Host "  DONE     $tag auditing off -> on" -ForegroundColor Green
            return
        }
        Start-Sleep -Seconds 5
    }
    throw "$tag auditing is still off after the update."
}

# ---------------------------------------------------------------------------------------------------------------
# Users, profiles and members
# ---------------------------------------------------------------------------------------------------------------

# Everything there is to know before a write. Problems: conflicts nobody but an operator resolves. MissingMembers: what to add by hand.
function Read-Security {
    $problems = [System.Collections.Generic.List[string]]::new()
    $missingMembers = [System.Collections.Generic.List[string]]::new()
    $missingProfiles = [System.Collections.Generic.List[string]]::new()
    $profileIds = @{}
    $columns = @{}
    $rows = @{}
    $migrationReads = $false   # whether the migration identity holds the reader profile (by the accepted route, else it is a problem)

    # The columns.
    foreach ($spec in @($Plan) + @($PersonPlan)) {
        $a = Get-ColumnState $spec.Column
        $columns[$spec.Column] = $a
        $tag = "$Batch.$($spec.Column)"
        if (-not $a) {
            if ($spec.Column -ne $LoadedByColumn) { $problems.Add("$tag does not exist: run Setup-OnboardingBatchSchema.ps1 first") }
            continue
        }
        if ($a.AttributeType -ne $spec.Type) { $problems.Add("$tag is $($a.AttributeType), expected $($spec.Type)"); continue }
        if ($spec.GrantOnly -and $a.IsSecured -ne $true) { $problems.Add("$tag is not field-secured: run Setup-OnboardingBatchSchema.ps1 first, which secures it") }
        if (-not ($a.CanBeSecuredForRead -and $a.CanBeSecuredForCreate -and $a.CanBeSecuredForUpdate)) { $problems.Add("$tag cannot be secured for read, create and update") }
    }
    if ($columns[$LoadedByColumn] -and $columns[$LoadedByColumn].AttributeType -eq 'Lookup') {
        $lk = Get-DvOrNull "EntityDefinitions(LogicalName='$Batch')/Attributes(LogicalName='$LoadedByColumn')/Microsoft.Dynamics.CRM.LookupAttributeMetadata?`$select=Targets"
        if ((@($lk.Targets) -join ',') -ne 'systemuser') { $problems.Add("$Batch.$LoadedByColumn is a lookup to '$($lk.Targets -join ',')', expected systemuser only") }
        $delete = Get-DeleteBehavior $LoadedByColumn
        if ($delete -eq 'RemoveLink') { Write-Host "  NOTE     $Batch.$LoadedByColumn deletes as RemoveLink, not Restrict: the user record of a loading identity is never deleted (runbook, task 080)" -ForegroundColor Yellow }
        elseif ($delete -ne 'Restrict') { $problems.Add("$Batch.$LoadedByColumn delete behaviour is '$delete', expected Restrict (or RemoveLink where Dataverse refuses Restrict)") }
    }

    # The application users.
    $bffUsers = @()
    foreach ($id in $script:BffIds) {
        $u = Get-ApplicationUser $id
        if ($u) { $bffUsers += $u } else { $missingMembers.Add("no application user carries applicationid $id (a BFF application user) in this environment: create it, then add it to '$WriterProfileName' and '$SharedWriterProfileName'") }
    }
    $migration = Get-ApplicationUser $MigrationClientId
    $migrationTeams = @()
    if ($migration) {
        try { $migrationTeams = Get-UserTeams $migration.systemuserid }
        catch { $problems.Add("the teams of the migration identity could not be read ($($_.Exception.Message)): how it reaches the BFF profiles is unknown") }
    }
    else { $missingMembers.Add("no application user carries applicationid $MigrationClientId (the migration identity) in this environment: scripts/onboarding/Set-OnboardingMigrationUser.ps1 -Apply creates it; then add it to '$SharedWriterProfileName' and '$MigrationReaderProfileName'") }

    # The profiles and their members. Expected = $null: whoever owns the reader profile decides its members, bar the migration identity.
    $specs = @(
        @{ Name = $WriterProfileName; Created = $false; Expected = $bffUsers }
        @{ Name = $ReaderProfileName; Created = $false; Expected = $null }
        @{ Name = $SharedWriterProfileName; Created = $true; Expected = @($bffUsers) + @($migration | Where-Object { $_ }) }
        @{ Name = $MigrationReaderProfileName; Created = $true; Expected = @($migration | Where-Object { $_ }) }
    )
    foreach ($p in $specs) {
        $found = Get-DvAll "fieldsecurityprofiles?`$select=fieldsecurityprofileid,name&`$filter=name eq '$($p.Name.Replace("'", "''"))'"
        if ($found.Count -gt 1) { $problems.Add("$($found.Count) profiles are named '$($p.Name)'; exactly one is required"); continue }
        $members = [pscustomobject]@{ Users = @(); Teams = @() }
        if ($found.Count -eq 1) {
            $profileIds[$p.Name] = Format-Id $found[0].fieldsecurityprofileid
            $members = Get-ProfileMembers $found[0].fieldsecurityprofileid
        }
        elseif ($p.Created) { $missingProfiles.Add($p.Name) }
        else { $problems.Add("the profile '$($p.Name)' does not exist: scripts/Set-RecordCreatorPersonSchema.ps1 -Apply creates it"); continue }

        if (-not $p.Created -and $migration) {
            $why = Get-MigrationProblem $p.Name $profileIds[$p.Name] $members $migration $migrationTeams -IsReader:($p.Name -eq $ReaderProfileName)
            if ($why) { $problems.Add($why) }
            if ($p.Name -eq $ReaderProfileName) { $routes = Get-MigrationRoutes $members $migration $migrationTeams; $migrationReads = $routes.Direct -or $routes.Teams.Count -gt 0 }
        }
        if ($null -eq $p.Expected) { continue }
        $have = @($members.Users | ForEach-Object { Format-Id $_.systemuserid })
        $want = @($p.Expected | ForEach-Object { Format-Id $_.systemuserid })
        foreach ($u in @($p.Expected | Where-Object { (Format-Id $_.systemuserid) -notin $have })) { $missingMembers.Add("add '$($u.fullname)' (applicationid $($u.applicationid), systemuserid $($u.systemuserid)) to '$($p.Name)'") }
        foreach ($u in @($members.Users | Where-Object { (Format-Id $_.systemuserid) -notin $want })) { $problems.Add("'$($p.Name)' has an extra member: $(if ($u.applicationid) { "the application user '$($u.fullname)' (applicationid $($u.applicationid))" } else { "the person '$($u.fullname)'" })") }
        foreach ($t in $members.Teams) { $problems.Add("'$($p.Name)' has an extra member: the team '$($t.name)'") }
    }

    # The platform's own System Administrator profile and role: whoever holds either writes every secured column.
    $adminMembers = $null
    try { $adminMembers = Get-ProfileMembers $SystemAdministratorProfileId }
    catch { $problems.Add("the members of the platform's System Administrator field security profile could not be read ($($_.Exception.Message))") }
    if ($migration) {
        if ($adminMembers) {
            $why = Get-MigrationProblem 'System Administrator (the platform profile)' $SystemAdministratorProfileId $adminMembers $migration $migrationTeams
            if ($why) { $problems.Add($why) }
        }
        try { if (Test-SystemAdministrator $migration.systemuserid) { $problems.Add('the migration identity holds the System Administrator role, which writes every secured column') } }
        catch { $problems.Add("whether the migration identity holds the System Administrator role could not be read ($($_.Exception.Message))") }
    }

    # The permission rows. A row that is there and differs, or is not planned, is never changed by script.
    foreach ($spec in @(@($Plan) + @($PersonPlan) | Where-Object { $columns[$_.Column] })) {
        $rows[$spec.Column] = Compare-ColumnRows $spec (Get-ColumnRows $spec.Column) $profileIds
        foreach ($w in $rows[$spec.Column].Wrong) { $problems.Add($w) }
        if ($spec.GrantOnly) {
            foreach ($m in @($rows[$spec.Column].Missing | Where-Object { $_.Profile -ne $MigrationReaderProfileName })) { $problems.Add("'$($m.Profile)' has no permission on $Batch.$($spec.Column): run Setup-OnboardingBatchSchema.ps1 first, which gives it") }
        }
    }
    return [pscustomobject]@{
        Problems = $problems; MissingMembers = $missingMembers; MissingProfiles = $missingProfiles; ProfileIds = $profileIds
        Columns = $columns; Rows = $rows; Migration = $migration; MigrationReads = $migrationReads; AdminMembers = $adminMembers
    }
}

# Names and depths of the root roles that hold Write on the batch (a role's business-unit copies carry the same depth).
function Write-WriteRoleList {
    Write-Section "Roles that hold Write on $Batch (this list is for the console: keep it out of git)"
    $priv = Get-DvAll "privileges?`$select=privilegeid,name&`$filter=name eq 'prvWrite$Batch'"
    if ($priv.Count -ne 1) { Write-Host "  not listed: $($priv.Count) privileges are named prvWrite$Batch" -ForegroundColor Yellow; return }
    foreach ($h in (Get-DvAll "roleprivilegescollection?`$filter=privilegeid eq $($priv[0].privilegeid)&`$select=roleid,privilegedepthmask")) {
        $r = Invoke-Dv "roles($($h.roleid))?`$select=name,_parentrootroleid_value"
        if ($r._parentrootroleid_value -and (Format-Id $r._parentrootroleid_value) -ne (Format-Id $h.roleid)) { continue }
        Write-Host "  $($r.name): $($DepthNames[[int]$h.privilegedepthmask])"
    }
}

# ---------------------------------------------------------------------------------------------------------------
# The platform's own answer for one user (-Verify; read only)
# ---------------------------------------------------------------------------------------------------------------

# 'yes', 'no' or 'unknown' (absent). An unknown answer never passes.
function Read-Permission($Value) {
    if ($Value -is [bool]) { return $(if ($Value) { 'yes' } else { 'no' }) }
    return $(switch ("$Value") { '4' { 'yes' } '0' { 'no' } default { 'unknown' } })
}

# Asks which secured columns the user may read, create and update, through its own profiles and its teams'. The user must be able to READ
# each column, so an empty answer is a gap and never "no access, therefore safe". $NoWrite: columns the user need not read but may not
# write. Dataverse leaves a column out of the answer when no profile of the user names it, so with -NoWriteMayBeAbsent (the user holds no
# profile that reads them) such a column may be missing from an answer that holds others; otherwise a missing one is a gap too.
function Get-PlatformAnswerGaps([string]$Who, [string]$UserId, $Columns, $Specs, [scriptblock]$MayWrite, [string[]]$NoWrite = @(), [switch]$NoWriteMayBeAbsent) {
    $gaps = [System.Collections.Generic.List[string]]::new()
    try { $answer = Invoke-Dv "systemusers($UserId)/Microsoft.Dynamics.CRM.RetrievePrincipalAttributePrivileges()" }
    catch { return , @("the platform could not be asked what $Who may do ($($_.Exception.Message)): not proven") }
    $answered = @($answer.AttributePrivileges | Where-Object { $_ })
    foreach ($spec in @($Specs | Where-Object { $Columns[$_.Column] })) {
        $id = Format-Id $Columns[$spec.Column].MetadataId
        $row = @($answer.AttributePrivileges | Where-Object { $_ -and (Format-Id $_.AttributeId) -eq $id }) | Select-Object -First 1
        $want = if (& $MayWrite $spec) { 'yes' } else { 'no' }
        $have = "read=$(Read-Permission $row.CanRead) create=$(Read-Permission $row.CanCreate) update=$(Read-Permission $row.CanUpdate)"
        if ($have -ne "read=yes create=$want update=$want") { $gaps.Add("the platform answers $have for $Who on $Batch.$($spec.Column); expected read=yes create=$want update=$want") }
    }
    foreach ($c in @($NoWrite | Where-Object { $Columns[$_] })) {
        $row = @($answered | Where-Object { (Format-Id $_.AttributeId) -eq (Format-Id $Columns[$c].MetadataId) }) | Select-Object -First 1
        if (-not $row -and $NoWriteMayBeAbsent -and $answered.Count -gt 0) { continue }
        $have = "create=$(Read-Permission $row.CanCreate) update=$(Read-Permission $row.CanUpdate)"
        if ($have -ne 'create=no update=no') { $gaps.Add("the platform answers $have for $Who on $Batch.$c; expected create=no update=no") }
    }
    return , $gaps.ToArray()
}

# A share of one column on one record (principalobjectattributeaccess, by the column's metadata id) gives access past every profile. None is
# allowed; what cannot be read is a gap.
function Get-ColumnShareGaps($Columns, [string[]]$Names) {
    $gaps = [System.Collections.Generic.List[string]]::new()
    foreach ($c in @($Names | Where-Object { $Columns[$_] })) {
        $tag = "$Batch.$c"
        if (-not $Columns[$c].MetadataId) { $gaps.Add("the metadata id of $tag could not be read, so its shares on records are not checked"); continue }
        try {
            $shares = Get-DvAll "principalobjectattributeaccessset?`$select=principalobjectattributeaccessid&`$filter=attributeid eq $(Format-Id $Columns[$c].MetadataId)"
            if ($shares.Count -gt 0) { $gaps.Add("$tag is shared on single records ($($shares.Count) principalobjectattributeaccess row(s)); expected none") }
        }
        catch { $gaps.Add("the shares of $tag on records could not be read ($($_.Exception.Message))") }
    }
    return , $gaps.ToArray()
}

# The members of the platform's System Administrator profile: users who hold the System Administrator role, and no team.
function Get-AdministratorProfileGaps($Members) {
    $gaps = [System.Collections.Generic.List[string]]::new()
    if (-not $Members) { return , @() }   # not read: Read-Security has named it
    $name = "the platform's System Administrator field security profile"
    foreach ($t in $Members.Teams) { $gaps.Add("$name has a member it may not have: the team '$($t.name)'") }
    foreach ($u in $Members.Users) {
        try { if (-not (Test-SystemAdministrator $u.systemuserid)) { $gaps.Add("$name has a member without the System Administrator role: '$($u.fullname)' (systemuserid $($u.systemuserid))") } }
        catch { $gaps.Add("the roles of '$($u.fullname)', a member of $name, could not be read ($($_.Exception.Message))") }
    }
    return , $gaps.ToArray()
}

# Whether the user holds the System Administrator role, itself or through a team: its holders write every secured column. As the
# ordinary user such a person proves nothing, and the migration identity may not be one.
function Test-SystemAdministrator([string]$UserId) {
    $paths = @("systemusers($UserId)/systemuserroles_association") + @((Get-UserTeams $UserId) | ForEach-Object { "teams($($_.teamid))/teamroles_association" })
    foreach ($p in $paths) {
        foreach ($r in (Get-DvAll "$p`?`$select=name,_roletemplateid_value")) { if ((Format-Id $r._roletemplateid_value) -eq $SystemAdministratorRoleTemplateId) { return $true } }
    }
    return $false
}

function Get-OrdinaryUserGaps($Columns) {
    $u = Get-DvOrNull "systemusers($OrdinaryUserId)?`$select=systemuserid,applicationid,isdisabled"
    if (-not $u) { return , @("-OrdinaryUserId ${OrdinaryUserId}: no such user, so no ordinary user's write is proven refused") }
    if ($u.applicationid -or $u.isdisabled) { return , @("-OrdinaryUserId $OrdinaryUserId is $(if ($u.applicationid) { 'an application user' } else { 'disabled' }), not an ordinary user of the screens: name another") }
    if (Test-SystemAdministrator $OrdinaryUserId) { return , @("-OrdinaryUserId $OrdinaryUserId holds the System Administrator role, which writes every secured column: name an ordinary user") }
    return Get-PlatformAnswerGaps 'the ordinary user' $OrdinaryUserId $Columns $Plan { $false }
}

# ---------------------------------------------------------------------------------------------------------------
# Run
# ---------------------------------------------------------------------------------------------------------------

function Stop-Refused([string]$Why, $Reasons) { throw [EscalationException]::new("${Why}:`n    - $(@($Reasons) -join "`n    - ")") }

Write-Host ''
Write-Host "Onboarding batch security - the status, approval and loading-identity columns of $Batch (task 049)" -ForegroundColor Cyan
Write-Host "Environment : $DataverseUrl   Solution: $SolutionUniqueName"
Write-Host "Mode        : $(switch ($Mode) { 'Apply' { 'APPLY' } 'Verify' { 'VERIFY (read calls only)' } 'Rollback' { 'ROLLBACK (unsecures the eleven columns, nothing else)' } default { 'DRY-RUN (read calls only; nothing is written or published)' } })"
if ($Mode -in 'DryRun', 'Apply') { Write-Host "Order       : in this environment, DEV included:$(-join ($OrderLines | ForEach-Object { "`n                $_" }))" }
Write-Host ''

$exit = 0
try {
    # --- Refusals that need no call ---------------------------------------------------------------------------------------------
    if (@($Apply, $Verify, $Rollback | Where-Object { $_ }).Count -gt 1) { throw [EscalationException]::new('-Apply, -Verify and -Rollback exclude each other. Nothing was changed.') }
    if ($Mode -eq 'Apply' -and -not $ConfirmBffAndJobLive) {
        throw [EscalationException]::new("-Apply needs -ConfirmBffAndJobLive: you confirm that 1 and 2 below are live in $DataverseUrl. Nothing was changed.`n    $($OrderLines -join "`n    ")")
    }
    if ($Mode -eq 'Verify') {
        if ($DataverseUrl -notmatch '^https://[A-Za-z0-9][A-Za-z0-9.-]*$') { throw [EscalationException]::new("-DataverseUrl '$DataverseUrl' is not an https environment URL. Nothing was changed.") }
    }
    elseif ($DataverseUrl -ne $DevUrl) {
        throw [EscalationException]::new("This script changes field security only in $DevUrl in R1 (project constraint); got $DataverseUrl. Use -Verify to check another environment. Nothing was changed.")
    }
    # `pwsh -File` passes "a,b" as ONE string; accept both shapes.
    $script:BffIds = @($BffApplicationIds | ForEach-Object { "$_" -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ } | Select-Object -Unique)
    if ($Mode -ne 'Rollback') {
        $g = [guid]::Empty
        if ($script:BffIds.Count -eq 0) { throw [EscalationException]::new('-BffApplicationIds is required: the members of the writer profiles are checked against it. Nothing was changed.') }
        foreach ($id in @($script:BffIds) + @($MigrationClientId)) {
            if (-not [guid]::TryParse($id, [ref]$g) -or $g -eq [guid]::Empty) { throw [EscalationException]::new("-BffApplicationIds and -MigrationClientId are required GUIDs; got '$id'. Nothing was changed.") }
        }
        if ($MigrationClientId -in $script:BffIds) { throw [EscalationException]::new('-MigrationClientId is also in -BffApplicationIds: the migration identity is never a BFF identity. Nothing was changed.') }
        if ($Mode -eq 'Verify' -and (-not [guid]::TryParse($OrdinaryUserId, [ref]$g) -or $g -eq [guid]::Empty)) {
            throw [EscalationException]::new('-Verify needs -OrdinaryUserId, the systemuserid of one ordinary user of the screens: without it no refused write is proven. Nothing was changed.')
        }
    }
    if (-not (Get-DvOrNull "EntityDefinitions(LogicalName='$Batch')?`$select=LogicalName" -Retries 2)) { throw [EscalationException]::new("$Batch does not exist in ${DataverseUrl}: run Setup-OnboardingBatchSchema.ps1 first. Nothing was changed.") }

    # --- Rollback ---------------------------------------------------------------------------------------------------------------
    if ($Mode -eq 'Rollback') {
        Write-Section 'Unsecure the columns'
        Assert-NoLoadActivity
        $failed = @()
        $cause = $null
        $reversed = $Plan[($Plan.Count - 1)..0]   # the approval group last: while anything is still secured, the approval is
        try {
            foreach ($spec in $reversed) {
                $tag = "$Batch.$($spec.Column)"
                try {
                    $a = Get-ColumnState $spec.Column
                    if (-not $a) { Write-Host "  skipped  $tag (does not exist)" -ForegroundColor Yellow; continue }
                    if (-not $a.IsSecured) { Write-Host "  skipped  $tag (not secured)" -ForegroundColor Yellow; continue }
                    Assert-NoLoadActivity
                    Set-ColumnSecured $spec $false
                    $script:Changes.Add($tag); Write-Host "  DONE     unsecured $tag" -ForegroundColor Green
                }
                catch [EscalationException] { throw }
                catch { $failed += "${tag}: $($_.Exception.Message)"; Write-Host "  FAIL     ${tag}: $($_.Exception.Message)" -ForegroundColor Red }
            }
            if ($failed.Count -gt 0) { throw "not rolled back:`n    - $($failed -join "`n    - ")" }
        }
        catch { $cause = $_; throw }
        finally { Complete-Publish $cause }
        Write-Host "  The profiles, their members and permissions, the data, $LoadedByColumn and the person columns are unchanged." -ForegroundColor Green
    }
    else {
        # --- 1. Everything that can be known before a write -----------------------------------------------------------------------
        if ($Mode -eq 'DryRun') { Write-WriteRoleList }
        Write-Section '1. Check (read only)'
        if ($Mode -eq 'Apply') { Assert-NoLoadActivity }
        $s = Read-Security

        if ($Mode -eq 'Verify') {
            $gaps = [System.Collections.Generic.List[string]]::new()
            foreach ($x in $s.Problems) { $gaps.Add($x) }
            foreach ($x in $s.MissingProfiles) { $gaps.Add("the profile '$x' does not exist") }
            foreach ($x in $s.MissingMembers) { $gaps.Add("missing member: $x") }
            foreach ($spec in $Plan) {
                $tag = "$Batch.$($spec.Column)"
                if (-not $s.Columns[$spec.Column]) { if ($spec.Column -eq $LoadedByColumn) { $gaps.Add("$tag does not exist") }; continue }
                if ($spec.Column -eq $LoadedByColumn -and $s.Columns[$spec.Column].IsAuditEnabled.Value -ne $true) { $gaps.Add("$tag auditing is off") }
                if (-not $s.Columns[$spec.Column].IsSecured) { $gaps.Add("$tag is not field-secured") }
                foreach ($m in $s.Rows[$spec.Column].Missing) { $gaps.Add("'$($m.Profile)' has no permission on $tag; expected $(Format-Grant $m)") }
            }
            foreach ($spec in @($PersonPlan | Where-Object { $s.Columns[$_.Column] })) {
                foreach ($m in @($s.Rows[$spec.Column].Missing | Where-Object { $_.Profile -eq $MigrationReaderProfileName })) { $gaps.Add("'$($m.Profile)' has no permission on $Batch.$($spec.Column); expected $(Format-Grant $m)") }
            }
            foreach ($c in $JobNoWritePersonColumns) {
                try { $s.Columns[$c] = Get-ColumnState $c } catch { $gaps.Add("$Batch.$c could not be read ($($_.Exception.Message))"); continue }
                if (-not $s.Columns[$c]) { $gaps.Add("$Batch.$c does not exist: run Setup-OnboardingBatchSchema.ps1 first") }
                elseif ($s.Columns[$c].IsSecured -ne $true) { $gaps.Add("$Batch.$c is not field-secured: run Setup-OnboardingBatchSchema.ps1, which secures it") }
            }
            if ($s.Migration) {
                foreach ($x in (Get-PlatformAnswerGaps 'the migration identity' $s.Migration.systemuserid $s.Columns (@($Plan) + @($PersonPlan)) { param($c) $c.MigrationWrites } $JobNoWritePersonColumns -NoWriteMayBeAbsent:(-not $s.MigrationReads))) { $gaps.Add($x) }
            }
            foreach ($x in (Get-OrdinaryUserGaps $s.Columns)) { $gaps.Add($x) }
            foreach ($x in (Get-ColumnShareGaps $s.Columns (@($Plan.Column) + $JobReadPersonColumns + $JobNoWritePersonColumns))) { $gaps.Add($x) }
            foreach ($x in (Get-AdministratorProfileGaps $s.AdminMembers)) { $gaps.Add($x) }
            if ($gaps.Count -gt 0) { throw "VERIFY FAILED: $($gaps.Count) gap(s):`n    - $($gaps -join "`n    - ")" }
            Write-Host "  VERIFY PASS: the eleven columns are secured with exactly the planned permissions and members; the platform refuses the ordinary user's create and update on each, and the migration identity's on the approval columns, $LoadedByColumn, $(($JobReadPersonColumns + $JobNoWritePersonColumns) -join ', '); none of these columns is shared on a record." -ForegroundColor Green
        }
        elseif ($Mode -eq 'DryRun') {
            $activity = Get-LoadActivity
            if ($activity) { Write-Host "  NOTE     -Apply would refuse now: $activity" -ForegroundColor Yellow }
            foreach ($x in $s.MissingProfiles) { Write-Host "  WOULD CREATE the empty profile '$x'" -ForegroundColor Cyan }
            foreach ($x in $s.MissingMembers) { Write-Host "  NEEDS A MEMBER (this script never adds one; -Apply secures nothing until it is there): $x" -ForegroundColor Yellow }
            foreach ($spec in @($Plan) + @($PersonPlan)) {
                $a = $s.Columns[$spec.Column]
                $tag = "$Batch.$($spec.Column)"
                if ($spec.GrantOnly -and (-not $a -or $a.IsSecured -ne $true)) { continue }   # refused below
                if (-not $a) { Write-Host "  WOULD CREATE $tag (Lookup -> systemuser, Restrict on delete)" -ForegroundColor Cyan }
                if ($spec.Column -eq $LoadedByColumn -and $a.IsAuditEnabled.Value -ne $true) { Write-Host "  WOULD SET auditing on $tag" -ForegroundColor Cyan }
                if (-not $a -or -not $a.IsSecured) { Write-Host "  WOULD SECURE $tag" -ForegroundColor Cyan }
                foreach ($m in @($(if ($a) { $s.Rows[$spec.Column].Missing } else { $spec.Grants }) | Where-Object { -not $spec.GrantOnly -or $_.Profile -eq $MigrationReaderProfileName })) { Write-Host "  WOULD GRANT '$($m.Profile)' on $tag ($(Format-Grant $m))" -ForegroundColor Cyan }
            }
            if ($s.Problems.Count -gt 0) { Stop-Refused '-Apply would refuse (nothing was written)' $s.Problems }
        }
        else {
            if ($s.Problems.Count -gt 0) { Stop-Refused 'Nothing was written; resolve these first' $s.Problems }
            foreach ($x in $s.MissingProfiles) {
                $what = if ($x -eq $SharedWriterProfileName) { 'Read, create and update on the shared sprk_importbatch columns. Members: the BFF application users and the migration identity ONLY. spaarke-data-onboarding-r1 task 049.' }
                else { 'Read on the approval columns, sprk_loadedby and sprk_stagedby of sprk_importbatch. Member: the migration identity ONLY. spaarke-data-onboarding-r1 task 049.' }
                Invoke-Write POST 'fieldsecurityprofiles' @{ name = $x; description = $what } $State.SolutionHeader | Out-Null
                $script:Changes.Add("profile '$x'"); Write-Host "  DONE     created the empty profile '$x'" -ForegroundColor Green
            }
            if ($s.MissingMembers.Count -gt 0) { Stop-Refused 'No column was secured. This script never adds a member; add these by hand, then run -Apply again' $s.MissingMembers }

            # --- 2. Secure and grant, one column at a time ------------------------------------------------------------------------
            Write-Section '2. Secure and grant, one column at a time'
            $cause = $null
            try {
                foreach ($spec in @($Plan) + @($PersonPlan)) {
                    if (-not $s.Columns[$spec.Column]) { Assert-NoLoadActivity; Add-LoadedByLookup }   # the one planned column that may be absent
                    if ($spec.Column -eq $LoadedByColumn) { Set-LoadedByAudit }
                    Invoke-ColumnSecurity $spec $s.ProfileIds
                }
                if ($script:Changes.Count -eq 0) { Write-Host '  Nothing to change but the publish.' -ForegroundColor Green }
            }
            catch { $cause = $_; throw }
            finally { Complete-Publish $cause }
            Write-Host '  Now run -Verify: it also asks the platform what the migration identity and an ordinary user may do.' -ForegroundColor Green
        }
    }
}
catch [EscalationException] {
    Write-Host ''
    Write-Host "REFUSED: $($_.Exception.Message)" -ForegroundColor Red
    $exit = 2
}
catch {
    Write-Host ''
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    $exit = 1
}
Write-Host ''
Write-Host "Summary: $($script:Changes.Count) change(s)$(if ($Mode -in 'DryRun', 'Verify') { '; read calls only, nothing was written' })" -ForegroundColor White
if ($script:Unrecovered) { Write-Host "RECOVERY REQUIRED NOW - $($script:Unrecovered)" -ForegroundColor Red }
exit $exit
