<#
.SYNOPSIS
    spaarke-data-onboarding-r1, task 011 (FR-02, FR-03, FR-09, FR-22, NFR-09) - the onboarding batch schema:
    the sprk_importbatch table, the "Onboarding stage" job type and an sprk_importbatch lookup on sprk_processingjob, and (behind
    -IncludeStoredFile) the report parent on sprk_storedfile.

.DESCRIPTION
    Idempotent, additive Dataverse Web API script (DEV only). Every item is check-then-create; a second run reports every item as
    skipped and publishes nothing. RUN -DryRun FIRST: it makes only read calls and prints a WOULD line for every table, column,
    option, lookup and field-security change. The live run needs the owner's OK in chat (project CLAUDE.md section 5); never run it
    from an agent session.

    Sections:
      A  sprk_importbatch (user-owned like sprk_processingjob, audited, primary sprk_name text 200) with the fixed column contract
         (docs/data-model/sprk_importbatch.md): batch kind and status choices, status-changed time, failure code, cutover date,
         extract-as-of time, mapping version, report hash, approved mapping version and report hash, approval lookup, crosswalk
         version / hash / signed hash / sign-off lookup / open-uncovered count, per-table counts and run metrics (JSON).
      B  sprk_processingjob: the sprk_jobtype option 8 "Onboarding stage" (refused with exit 2 if 8 exists with another label or the
         label exists at another value; options 0-7 are never touched) and the lookup sprk_importbatch (RemoveLink).
      C  sprk_storedfile (ONLY with -IncludeStoredFile; the table belongs to ebilling-r1, which agreed the change on 2026-12-07):
         the purpose value 100000004 "Import report" on the global choice sprk_storedfilepurpose (refused if taken) and the parent
         lookup sprk_importbatch (RemoveLink, same shape as sprk_procedureversion / sprk_invoice / sprk_billingexport, no relationship
         is parental, no Related-menu entry), field-secured like the other parents (writer profile read/create/update, reader read).
         Without the switch the section is only reported as SKIPPED and nothing about sprk_storedfile is read or written.
      D  sprk_decisionrecord (ONLY with -IncludeDecisionRecordLookup; task 036a, ontology-r1 Option B and uac-r2 rulings 2026-12-08):
         the subject lookup sprk_regardingimportbatch -> sprk_importbatch, the batch approval's subject on the Decision Record ONLY
         (never on sprk_signal). The sprk_decisionrecord_reginvoice shape: Delete and Archive RemoveLink, every other cascade
         NoCascade, Related menu UseCollectionName (as every sprk_Regarding* lookup of the Decision Record). An ownership edge of the import batch's own family, never Secure
         lineage (the batch is a non-secure core, RecordOwnershipResolver.NonSecureCoreRoots). No sprk_recordtype_ref catalog row is
         created: the shared regarding builder writes an untyped pair for a table the catalog does not name. Without the switch the
         section is only reported as SKIPPED and nothing about the lookup is read or written.

    Writers (ADR-002): every column and lookup is written only by the BFF or the onboarding job through the server write path.
    No plugin, business rule, workflow, calculated column, form or view is created. ADR-015: text and memo columns hold ids, codes,
    hashes, counts and metrics only, never customer row data, source labels or file names.

    Reuse: the Web API plumbing and the check-then-create helpers are scripts/ebilling/EbillingSchema.psm1 (one copy, every call sends
    Consistency: Strong). Components are added to the existing unmanaged solution -SolutionUniqueName; no new solution is created.
    Publish is entity-scoped (never tenant-wide).

    Exit codes: 0 = done (created / skipped), 1 = error or a security finding, 2 = escalation (a conflicting existing item; nothing
    further changed).

    NOT here: the landing columns, alternate keys and sprk_sourceasof (task 012); the C# mirrors ProcessingJobType, StoredFilePurpose
    and the parent kind (task 036 / the stored-file code change); the status machine (code, task 036).

.PARAMETER DataverseUrl
    Dataverse environment URL. Defaults to $env:DATAVERSE_URL, else the dev environment. Any other URL is refused (exit 2).

.PARAMETER DryRun
    Read-only preview: prints WOULD lines, writes nothing, publishes nothing.

.PARAMETER IncludeStoredFile
    Also run section C (sprk_storedfile). Needs ebilling-r1's agreement (given in writing 2026-12-07; see
    projects/spaarke-data-onboarding-r1/notes/coordination-log.md) and the stored-file code change in the same release.

.PARAMETER IncludeDecisionRecordLookup
    Also run section D (sprk_decisionrecord.sprk_regardingimportbatch). Needs the task 036a code (TodoRegardingBuilder's Decision
    Record map, the import batch ownership rule) in the same release and the role edit prvAppendTosprk_ImportBatch on
    "Spaarke Ontology Service".

.PARAMETER SolutionUniqueName
    Unmanaged solution the created components are added to. Default SpaarkeMaster (the solution the ebilling and intake schema scripts use).

.PARAMETER ReaderProfileName
    Section C. Field security profile that reads the new parent lookup. Default: uac-r2's "Spaarke BFF-Managed Field Readers".

.PARAMETER WriterProfileName
    Section C. Field security profile that creates / updates the new parent lookup. Default: uac-r2's "Spaarke BFF-Managed Field Writers".

.EXAMPLE
    pwsh scripts/dataverse/Setup-OnboardingBatchSchema.ps1 -DryRun
    pwsh scripts/dataverse/Setup-OnboardingBatchSchema.ps1 -DryRun -IncludeStoredFile
    pwsh scripts/dataverse/Setup-OnboardingBatchSchema.ps1 -DryRun -IncludeStoredFile -IncludeDecisionRecordLookup

.EXAMPLE
    # Live (needs the owner's OK; run it twice - the second run must report nothing to do):
    pwsh scripts/dataverse/Setup-OnboardingBatchSchema.ps1 -IncludeStoredFile

.NOTES
    Project: spaarke-data-onboarding-r1, task 011. Structure copied from scripts/Add-ProcessingJobIntakeRunColumns.ps1,
    scripts/Create-BackgroundJobEntity.ps1 and scripts/ebilling/Deploy-EbillingStoredFileSchema.ps1.
#>

using module ../ebilling/EbillingSchema.psm1

[CmdletBinding()]
param(
    [string]$DataverseUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [switch]$DryRun,
    [switch]$IncludeStoredFile,
    [switch]$IncludeDecisionRecordLookup,
    [string]$SolutionUniqueName = 'SpaarkeMaster',
    [string]$ReaderProfileName = 'Spaarke BFF-Managed Field Readers',
    [string]$WriterProfileName = 'Spaarke BFF-Managed Field Writers'
)

$ErrorActionPreference = 'Stop'
$DataverseUrl = $DataverseUrl.TrimEnd('/')
$DevUrl = 'https://spaarkedev1.crm.dynamics.com'

# ---------------------------------------------------------------------------------------------------------------
# Constants (the column contract is fixed: tasks 034, 036-038 and 054 cite these names)
# ---------------------------------------------------------------------------------------------------------------

$Batch = 'sprk_importbatch'
$Job = 'sprk_processingjob'
$StoredFile = 'sprk_storedfile'
$Decision = 'sprk_decisionrecord'
$ExpectedBatchEntitySet = 'sprk_importbatches'   # pinned by the C# StoredFileSchema; verified live after the create

# Section D (task 036a): the Decision Record subject lookup (TodoRegardingBuilder.DecisionRecordRegardingLookupByEntity) and its cascade.
$DecisionBatchLookup = 'sprk_regardingimportbatch'
$DecisionBatchCascade = @{
    Assign = 'NoCascade'; Delete = 'RemoveLink'; Archive = 'RemoveLink'; Merge = 'NoCascade'; Reparent = 'NoCascade'
    Share = 'NoCascade'; Unshare = 'NoCascade'; RollupView = 'NoCascade'
}

$JobTypeColumn = 'sprk_jobtype'
$JobTypeValue = 8
$JobTypeLabel = 'Onboarding stage'

$PurposeChoiceName = 'sprk_storedfilepurpose'
$PurposeValue = 100000004
$PurposeLabel = 'Import report'
# The four values ebilling-r1 created (verified, never changed).
$KnownPurposes = @{ 100000000 = 'Procedure source'; 100000001 = 'Invoice PDF'; 100000002 = 'Invoice supporting file'; 100000003 = 'Export file' }

# Local choices: values are assigned 100000000.. in label order by Add-LocalChoice.
$BatchKindLabels = @('Pre-load', 'Main', 'Delta', 'Correction')
$BatchStatusLabels = @('Draft', 'Staged', 'Validated', 'Approved', 'Loading', 'Loaded', 'Verified', 'Released', 'Failed', 'Rolled back')

$State = Initialize-EbillingSchema -EnvironmentUrl $DataverseUrl -SolutionUniqueName $SolutionUniqueName -DryRun:$DryRun -Entity $Batch
$script:Created = $State.Created
$script:Changed = $State.Changed
$script:Expect = $State.Expect
$script:Skipped = $State.Skipped
$script:Planned = $State.Planned
$SolutionHeader = $State.SolutionHeader

# ---------------------------------------------------------------------------------------------------------------
# Helpers
# ---------------------------------------------------------------------------------------------------------------

function Write-Section([string]$Text) { Write-Host $Text -ForegroundColor Cyan }

# Whole number, no schema default (Dataverse whole-number columns take none: the BFF reads null as "not set").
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

# Auditing on the table itself: read and, when off, switched on with a full PUT (copied from Deploy-EbillingStoredFileSchema.ps1).
function Set-TableAudit([string]$Table) {
    $path = "EntityDefinitions(LogicalName='$Table')"
    $ent = Get-DvOrNull $path -Retries 4
    if (-not $ent) {
        if ($DryRun) { Write-Host "  WOULD SET auditing on $Table (after the create)" -ForegroundColor Cyan; $script:Changed.Add("$Table auditing"); return }
        throw "$Table was not found."
    }
    if ($ent.IsAuditEnabled.Value -eq $true) { $script:Skipped.Add("$Table auditing"); Write-Host "  skipped  $Table auditing already on" -ForegroundColor Yellow; return }
    if ($DryRun) { $script:Changed.Add("$Table auditing"); Write-Host "  WOULD SET auditing on $Table" -ForegroundColor Cyan; return }
    $ent.IsAuditEnabled.Value = $true
    Invoke-WhilePropagating { Invoke-Dv -Path "EntityDefinitions($($ent.MetadataId))" -Method PUT -Body $ent -ExtraHeaders @{ 'MSCRM.MergeLabels' = 'true' } | Out-Null }
    $chk = $null
    for ($i = 0; $i -lt 12; $i++) {
        $chk = Get-DvOrNull "$path`?`$select=IsAuditEnabled"
        if ($chk -and $chk.IsAuditEnabled.Value -eq $true) { break }
        Start-Sleep -Seconds 5
    }
    if (-not $chk -or $chk.IsAuditEnabled.Value -ne $true) { throw "$Table auditing is still off after the update." }
    $script:Changed.Add("$Table auditing"); Write-Host "  CHANGED  $Table auditing off -> on" -ForegroundColor Green
}

# Options of a local picklist as "value=label" pairs.
function Get-LocalOptions([string]$Table, [string]$Column) {
    $pk = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata?`$select=LogicalName&`$expand=OptionSet(`$select=Options,IsGlobal)" -Retries 2
    if (-not $pk) { return $null }
    return @($pk.OptionSet.Options | ForEach-Object { [pscustomobject]@{ Value = [int]$_.Value; Label = $_.Label.UserLocalizedLabel.Label } })
}

# The decision for ONE option to add to a picklist. Pure: 'Insert' (value and label both free), 'Skip' (already exactly that), or an
# EscalationException when the value is taken by another label or the label exists at another value (other code mirrors these values).
function Get-OptionDecision($Options, [int]$Value, [string]$Label, [string]$Where) {
    $byValue = @($Options | Where-Object { $_.Value -eq $Value }) | Select-Object -First 1
    $byLabel = @($Options | Where-Object { $_.Label -eq $Label }) | Select-Object -First 1
    if ($byLabel -and $byLabel.Value -ne $Value) {
        throw [EscalationException]::new("$Where already has the label '$Label' at value $($byLabel.Value), not $Value. Other code mirrors these values: owner decision needed. Nothing was changed.")
    }
    if ($byValue) {
        if ($byValue.Label -eq $Label) { return 'Skip' }
        throw [EscalationException]::new("$Where value $Value is already taken by '$($byValue.Label)', not '$Label'. Other code mirrors these values: owner decision needed. Nothing was changed.")
    }
    return 'Insert'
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

# ---- field security of the stored-file parent lookup (section C; copied from Deploy-EbillingStoredFileSchema.ps1, reduced to one column) ----

$script:ReaderId = $null
$script:WriterId = $null

function Get-ProfileByName([string]$Name) {
    $safe = $Name.Replace("'", "''")
    return @((Invoke-Dv "fieldsecurityprofiles?`$select=fieldsecurityprofileid,name&`$filter=name eq '$safe'").value)
}

# The profile pair must exist exactly once each, the writer must hold an application user and no team (membership IS the lock).
# This script never creates a profile and never changes a member; the full membership checks belong to Deploy-EbillingStoredFileSchema.ps1.
function Test-ProfilePreconditions {
    $problems = [System.Collections.Generic.List[string]]::new()
    $readers = Get-ProfileByName $ReaderProfileName
    if ($readers.Count -ne 1) { $problems.Add("$($readers.Count) profiles are named '$ReaderProfileName' - exactly one is required (uac-r2 creates it)") } else { $script:ReaderId = $readers[0].fieldsecurityprofileid }
    $writers = Get-ProfileByName $WriterProfileName
    if ($writers.Count -ne 1) { $problems.Add("$($writers.Count) profiles are named '$WriterProfileName' - exactly one is required (uac-r2 creates it)") }
    else {
        $script:WriterId = $writers[0].fieldsecurityprofileid
        $members = @((Invoke-Dv "fieldsecurityprofiles($($script:WriterId))/systemuserprofiles_association?`$select=systemuserid,fullname,applicationid").value)
        if (@($members | Where-Object { $_.applicationid }).Count -eq 0) { $problems.Add("'$WriterProfileName' holds no BFF application user: the BFF could not write the secured lookup") }
        foreach ($h in @($members | Where-Object { -not $_.applicationid })) { $problems.Add("'$WriterProfileName' has a HUMAN member '$($h.fullname)' - only the BFF may write these columns") }
        foreach ($t in @((Invoke-Dv "fieldsecurityprofiles($($script:WriterId))/teamprofiles_association?`$select=teamid,name").value)) { $problems.Add("'$WriterProfileName' has TEAM '$($t.name)' as a member") }
    }
    if ($problems.Count -gt 0) {
        throw [EscalationException]::new("Field security profile preconditions failed (nothing was written):`n    - " + ($problems -join "`n    - "))
    }
    Write-Host "  field security profiles: reader '$ReaderProfileName', writer '$WriterProfileName' (reused; members are never changed)"
}

function Get-FieldPermission([string]$ProfileId, [string]$Table, [string]$Column) {
    return @((Invoke-Dv "fieldpermissions?`$select=fieldpermissionid,canread,cancreate,canupdate&`$filter=_fieldsecurityprofileid_value eq $ProfileId and entityname eq '$Table' and attributelogicalname eq '$Column'").value) | Select-Object -First 1
}

function Grant-FieldPermission([string]$ProfileId, [string]$Table, [string]$Column, [int]$Write) {
    # Securing propagates asynchronously: a grant right after it can be refused 0x8004f508 "... is NOT secured". Retry that one error.
    for ($attempt = 1; ; $attempt++) {
        try {
            Invoke-Dv -Path 'fieldpermissions' -Method POST -Body @{
                entityname = $Table; attributelogicalname = $Column
                canread = 4; cancreate = $Write; canupdate = $Write
                'fieldsecurityprofileid@odata.bind' = "/fieldsecurityprofiles($ProfileId)"
            } | Out-Null
            return
        }
        catch {
            if ("$($_.Exception.Message)" -notmatch '0x8004f508' -or $attempt -ge 12) { throw }
            Write-Host "    $Table.$Column not yet seen as secured by the field-permission service; retrying ($attempt/12)..."
            Start-Sleep -Seconds 5
        }
    }
}

function Set-LookupSecured([string]$Table, [string]$Column, [bool]$Value) {
    $path = "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.LookupAttributeMetadata"
    $a = Get-DvOrNull $path -Retries 4
    if (-not $a) { throw "$Table.$Column was not found (lookup)." }
    $a.IsSecured = $Value
    Invoke-WhilePropagating { Invoke-Dv -Path $path -Method PUT -Body $a -ExtraHeaders @{ 'MSCRM.MergeLabels' = 'true' } | Out-Null }
}

# Secures $Table.$Column and grants the writer (read/create/update) and reader (read) rows. A failed grant reverts the column to
# unsecured so no reader is left masked (same safety rule as the ebilling script).
function Invoke-LookupSecurity([string]$Table, [string]$Column) {
    $tag = "$Table.$Column"
    $attr = Get-Attr $Table $Column 'LogicalName,AttributeType,IsSecured,CanBeSecuredForRead,CanBeSecuredForCreate,CanBeSecuredForUpdate'
    $grants = @(@{ Id = $script:WriterId; Name = $WriterProfileName; Write = 4 }, @{ Id = $script:ReaderId; Name = $ReaderProfileName; Write = 0 })
    if (-not $attr) {
        if (-not $DryRun) { throw "$tag is missing after its create; cannot secure it." }
        $script:Changed.Add("secure $tag")
        Write-Host "  WOULD SECURE $tag after it is created, then grant: $(($grants | ForEach-Object { "$($_.Name) (read=4 create=$($_.Write) update=$($_.Write))" }) -join '; ')" -ForegroundColor Cyan
        foreach ($g in $grants) { $script:Created.Add("field permission $($g.Name) on $tag") }
        return
    }
    if (-not ($attr.CanBeSecuredForRead -and $attr.CanBeSecuredForCreate -and $attr.CanBeSecuredForUpdate)) {
        throw [EscalationException]::new("$tag cannot be secured for read, create and update. Owner decision needed.")
    }
    $needSecure = -not $attr.IsSecured
    $missing = @()
    foreach ($g in $grants) {
        $perm = Get-FieldPermission $g.Id $Table $Column
        if ($perm) {
            if ($perm.canread -ne 4 -or $perm.cancreate -ne $g.Write -or $perm.canupdate -ne $g.Write) {
                throw [EscalationException]::new("$($g.Name) on $tag is read=$($perm.canread) create=$($perm.cancreate) update=$($perm.canupdate); expected read=4 create=$($g.Write) update=$($g.Write). Not changed by script.")
            }
            Write-Host "  OK       $($g.Name) on $tag (read=4 create=$($g.Write) update=$($g.Write))" -ForegroundColor Green
        }
        else { $missing += $g }
    }
    if (-not $needSecure -and $missing.Count -eq 0) { $script:Skipped.Add("secure $tag"); Write-Host "  skipped  $tag (IsSecured, profiles granted)" -ForegroundColor Yellow; return }
    if ($DryRun) {
        if ($needSecure) { $script:Changed.Add("secure $tag"); Write-Host "  WOULD SECURE $tag" -ForegroundColor Cyan }
        foreach ($g in $missing) { $script:Created.Add("field permission $($g.Name) on $tag"); Write-Host "  WOULD GRANT $($g.Name) on $tag (read=4 create=$($g.Write) update=$($g.Write))" -ForegroundColor Cyan }
        return
    }
    if ($needSecure) { Set-LookupSecured $Table $Column $true; $script:Changed.Add("secure $tag"); Write-Host "  DONE     secured $tag" -ForegroundColor Green }
    try {
        foreach ($g in $missing) {
            Grant-FieldPermission $g.Id $Table $Column $g.Write
            $script:Created.Add("field permission $($g.Name) on $tag"); Write-Host "  DONE     granted $($g.Name) on $tag" -ForegroundColor Green
        }
    }
    catch {
        $grantError = $_
        Write-Host "  FAIL     granting the profiles on $tag failed: $($grantError.Exception.Message)" -ForegroundColor Red
        if ($needSecure) {
            try {
                Set-LookupSecured $Table $Column $false
                Write-Host "  REVERTED $tag is NOT field-secured again. Fix the cause, then re-run." -ForegroundColor Yellow
            }
            catch { Write-Host "  !!! RECOVERY REQUIRED NOW - $tag may be secured WITHOUT its grants: make.powerapps.com > Tables > $Table > Columns > $Column > Advanced options > clear 'Enable column security', publish $Table. ($($_.Exception.Message))" -ForegroundColor Red }
        }
        throw $grantError
    }
}

# Entity-scoped publish of what this run changed (never tenant-wide).
function Publish-Changes {
    if ($DryRun) { Write-Host "  DryRun: publish skipped" -ForegroundColor Cyan; return }
    if ($script:Created.Count -eq 0 -and $script:Changed.Count -eq 0) { Write-Host "  nothing changed - no publish" -ForegroundColor Yellow; return }
    $entities = @($Batch, $Job, $Decision) + $(if ($IncludeStoredFile) { @($StoredFile) } else { @() })
    $xml = "<importexportxml><entities>$(($entities | ForEach-Object { "<entity>$_</entity>" }) -join '')</entities>$(if ($IncludeStoredFile) { "<optionsets><optionset>$PurposeChoiceName</optionset></optionsets>" })</importexportxml>"
    Invoke-Dv -Path 'PublishXml' -Method POST -Body @{ ParameterXml = $xml } | Out-Null
    Write-Host "  customizations published ($($entities -join ', ')$(if ($IncludeStoredFile) { ", $PurposeChoiceName" }))" -ForegroundColor Green
}

# ---------------------------------------------------------------------------------------------------------------
# Run
# ---------------------------------------------------------------------------------------------------------------

Write-Host ''
Write-Host 'Onboarding batch schema - sprk_importbatch, processingjob job type + lookup, stored-file report parent (task 011)' -ForegroundColor Cyan
Write-Host "Environment : $DataverseUrl   Solution: $SolutionUniqueName"
Write-Host "Mode        : $(if ($DryRun) { 'DRY-RUN (read calls only; nothing is written or published)' } else { 'LIVE' })"
Write-Host "Stored file : $(if ($IncludeStoredFile) { 'INCLUDED (-IncludeStoredFile; ebilling-r1 owns sprk_storedfile)' } else { 'SKIPPED (pass -IncludeStoredFile to include section C)' })"
Write-Host "Decision Rec: $(if ($IncludeDecisionRecordLookup) { 'INCLUDED (-IncludeDecisionRecordLookup; task 036a subject lookup)' } else { 'SKIPPED (pass -IncludeDecisionRecordLookup to include section D)' })"
Write-Host ''

$exit = 0
try {
    if ($DataverseUrl -ne $DevUrl) {
        throw [EscalationException]::new("This script runs only against $DevUrl in R1 (project constraint); got $DataverseUrl. Nothing was changed.")
    }

    # --- 0. Pre-flight: every refusal that can be known before the first write ----------------------------------------------
    Write-Section '0. Pre-flight (read-only)'
    foreach ($ref in @($Job, $Decision) + $(if ($IncludeStoredFile) { @($StoredFile) } else { @() })) {
        $e = Get-DvOrNull "EntityDefinitions(LogicalName='$ref')?`$select=LogicalName,OwnershipType" -Retries 2
        if (-not $e) { throw [EscalationException]::new("$ref does not exist in $DataverseUrl. Nothing was changed.") }
        Write-Host "  $ref exists ($($e.OwnershipType))"
    }
    $jobEntity = Get-DvOrNull "EntityDefinitions(LogicalName='$Job')?`$select=OwnershipType"
    if ($jobEntity.OwnershipType -ne 'UserOwned') { throw [EscalationException]::new("$Job is $($jobEntity.OwnershipType); this script creates $Batch user-owned to match it. Owner decision needed.") }

    $batchEntity = Get-DvOrNull "EntityDefinitions(LogicalName='$Batch')?`$select=LogicalName,OwnershipType,PrimaryNameAttribute"
    if ($batchEntity) {
        Write-Host "  NOTE: table $Batch ALREADY EXISTS - verified and completed, not recreated." -ForegroundColor Yellow
        if ($batchEntity.OwnershipType -ne 'UserOwned' -or $batchEntity.PrimaryNameAttribute -ne 'sprk_name') {
            throw [EscalationException]::new("$Batch exists as $($batchEntity.OwnershipType) with primary name '$($batchEntity.PrimaryNameAttribute)'; expected UserOwned and sprk_name. Nothing was changed.")
        }
    }
    else { Write-Host "  table ${Batch}: absent" }

    # Section B: the job type option.
    $jobOptions = Get-LocalOptions $Job $JobTypeColumn
    if (-not $jobOptions) { throw [EscalationException]::new("$Job.$JobTypeColumn could not be read as a choice. Nothing was changed.") }
    Write-Host "  $Job.${JobTypeColumn}: $((@($jobOptions) | Sort-Object Value | ForEach-Object { "$($_.Value)=$($_.Label)" }) -join ', ')"
    $jobDecision = Get-OptionDecision $jobOptions $JobTypeValue $JobTypeLabel "$Job.$JobTypeColumn"
    Write-Host "  option $JobTypeValue '$JobTypeLabel': $(if ($jobDecision -eq 'Skip') { 'present' } else { 'free (will be inserted)' })"

    # Section C: the stored-file purpose value.
    $purposeDecision = $null
    if ($IncludeStoredFile) {
        $os = Get-DvOrNull "GlobalOptionSetDefinitions(Name='$PurposeChoiceName')/Microsoft.Dynamics.CRM.OptionSetMetadata" -Retries 2
        if (-not $os) { throw [EscalationException]::new("Global choice $PurposeChoiceName does not exist in $DataverseUrl (ebilling-r1's schema must exist first). Nothing was changed.") }
        $purposeOptions = @($os.Options | ForEach-Object { [pscustomobject]@{ Value = [int]$_.Value; Label = $_.Label.UserLocalizedLabel.Label } })
        Write-Host "  ${PurposeChoiceName}: $((@($purposeOptions) | Sort-Object Value | ForEach-Object { "$($_.Value)=$($_.Label)" }) -join ', ')"
        foreach ($k in $KnownPurposes.Keys) {
            $cur = @($purposeOptions | Where-Object { $_.Value -eq $k }) | Select-Object -First 1
            if (-not $cur -or $cur.Label -ne $KnownPurposes[$k]) { throw [EscalationException]::new("$PurposeChoiceName value $k is '$($cur.Label)', expected '$($KnownPurposes[$k])' (ebilling-r1's values are never changed). Nothing was changed.") }
        }
        $extra = @($purposeOptions | Where-Object { $_.Value -notin $KnownPurposes.Keys -and $_.Value -ne $PurposeValue })
        if ($extra.Count -gt 0) { throw [EscalationException]::new("$PurposeChoiceName has values this task does not know: $(($extra | ForEach-Object { "$($_.Value)=$($_.Label)" }) -join ', '). Nothing was changed.") }
        $purposeDecision = Get-OptionDecision $purposeOptions $PurposeValue $PurposeLabel $PurposeChoiceName
        Write-Host "  option $PurposeValue '$PurposeLabel': $(if ($purposeDecision -eq 'Skip') { 'present' } else { 'free (will be inserted)' })"

        # The new parent lookup: absent, or already a lookup to sprk_importbatch with RemoveLink; its relationship name free.
        $sfRel = 'sprk_storedfile_importbatch_importbatch'
        $lkAttr = Get-Attr $StoredFile $Batch
        if ($lkAttr) {
            if ($lkAttr.AttributeType -ne 'Lookup') { throw [EscalationException]::new("$StoredFile.$Batch exists as $($lkAttr.AttributeType), expected a lookup. Nothing was changed.") }
            $m = @((Get-DvOrNull "EntityDefinitions(LogicalName='$StoredFile')/ManyToOneRelationships?`$select=SchemaName,ReferencedEntity,CascadeConfiguration&`$filter=ReferencingAttribute eq '$Batch'").value) | Select-Object -First 1
            if ($m -and ($m.ReferencedEntity -ne $Batch -or [string]$m.CascadeConfiguration.Delete -ne 'RemoveLink')) {
                throw [EscalationException]::new("$StoredFile.$Batch exists targeting '$($m.ReferencedEntity)' with delete '$($m.CascadeConfiguration.Delete)'; expected $Batch / RemoveLink. Nothing was changed.")
            }
        }
        elseif (Get-DvOrNull "RelationshipDefinitions(SchemaName='$sfRel')") {
            throw [EscalationException]::new("Relationship $sfRel already exists but $StoredFile.$Batch does not: the name is taken with another meaning. Nothing was changed.")
        }
        Test-ProfilePreconditions
    }

    # Existing batch columns of another type must stop the run before any write (Add-Column throws too, but late).
    if ($batchEntity) {
        $planned = @{
            sprk_customerid = 'String'; sprk_sourcesystem = 'String'; sprk_batchkind = 'Picklist'; sprk_batchstatus = 'Picklist'; sprk_statuschangedon = 'DateTime'
            sprk_failurecode = 'String'; sprk_cutoverdate = 'DateTime'; sprk_extractasof = 'DateTime'; sprk_mappingversion = 'Integer'; sprk_reporthash = 'String'
            sprk_approvedmappingversion = 'Integer'; sprk_approvedreporthash = 'String'; sprk_approval = 'Lookup'; sprk_crosswalkversion = 'Integer'
            sprk_crosswalkhash = 'String'; sprk_crosswalksignedhash = 'String'; sprk_crosswalksignoff = 'Lookup'; sprk_crosswalkopenuncovered = 'Integer'
            sprk_tablecounts = 'Memo'; sprk_runmetrics = 'Memo'
        }
        $problems = @()
        foreach ($c in $planned.Keys) {
            $a = Get-Attr $Batch $c
            if ($a -and $a.AttributeType -ne $planned[$c]) { $problems += "$Batch.$c exists as $($a.AttributeType), expected $($planned[$c])" }
        }
        if ($problems.Count -gt 0) { throw [EscalationException]::new("Existing columns conflict (nothing written, nothing changed):`n    - " + ($problems -join "`n    - ")) }
    }
    Write-Host '  no existing item conflicts' -ForegroundColor Green

    # --- A. sprk_importbatch ------------------------------------------------------------------------------------------------
    Write-Section "A. Table $Batch (user-owned, audited, primary sprk_name 200)"
    Add-Table -Table $Batch -Display 'Import Batch' -Plural 'Import Batches' `
        -Description 'One onboarding batch: a staged, validated, approved and loaded set of source records for one customer (pre-load, main, delta or correction). Stage runs are sprk_processingjob rows (job type Onboarding stage). Written only by the BFF and the onboarding job through the server write path. Ids, codes, hashes, counts and metrics only, never customer row data (ADR-015).' `
        -PrimaryColumn 'sprk_name' -PrimaryDisplay 'Name' -PrimaryDescription 'Batch name: customer id, kind and a sequence. Never a source label or file name.' -PrimaryLength 200 -Ownership UserOwned
    if ($DryRun -and $script:Planned -contains $Batch) {
        Write-Host '  WOULD SET sprk_name max length -> 200 and required level -> ApplicationRequired after the create (Dataverse ignores both in the create body)' -ForegroundColor Cyan
    }
    Set-PrimaryNameLength $Batch 'sprk_name' 200
    Set-PrimaryNameRequired $Batch 'sprk_name'
    Set-TableAudit $Batch
    Set-EbEntity $Batch

    Add-Column 'sprk_customerid' (New-StringDef 'sprk_CustomerId' 'Customer Id' 'The customerId (8 characters; docs/architecture/AZURE-RESOURCE-NAMING-CONVENTION.md). An id only. Written by the BFF at batch creation.' 8) 'String'
    Add-Column 'sprk_sourcesystem' (New-StringDef 'sprk_SourceSystem' 'Source System' 'Short code of the source system (same meaning as the sprk_sourcesystem landing column). A code only, never a customer label. Written by the BFF at batch creation.' 50) 'String'
    Add-LocalChoice -Column 'sprk_batchkind' -Schema 'sprk_BatchKind' -Display 'Batch Kind' -Description 'Pre-load (100000000), Main (100000001), Delta (100000002) or Correction (100000003). Written by the BFF at batch creation.' -Labels $BatchKindLabels
    Add-LocalChoice -Column 'sprk_batchstatus' -Schema 'sprk_BatchStatus' -Display 'Batch Status' -Description 'Draft, Staged, Validated, Approved, Loading, Loaded, Verified, Released, Failed, Rolled back (100000000 to 100000009). Written only by the BFF and the onboarding job; illegal transitions are refused in code.' -Labels $BatchStatusLabels
    Add-Column 'sprk_statuschangedon' (New-DateTimeDef 'sprk_StatusChangedOn' 'Status Changed On' 'When sprk_batchstatus last changed. Written together with the status.') 'DateTime'
    Add-Column 'sprk_failurecode' (New-StringDef 'sprk_FailureCode' 'Failure Code' 'Stable failure code of a Failed batch (ADR-019); never a message or customer data. Written by the job.' 100) 'String'
    Add-Column 'sprk_cutoverdate' (New-DateOnlyDef 'sprk_CutoverDate' 'Cutover Date' 'The planned cutover date of the customer (date only). Written by the BFF.') 'DateTime'
    Add-Column 'sprk_extractasof' (New-DateTimeDef 'sprk_ExtractAsOf' 'Extract As Of' 'When the source extract was taken (explicit DateTimeBehavior UserLocal). Written by the job at stage.') 'DateTime'
    Add-Column 'sprk_mappingversion' (New-WholeNumberDef 'sprk_MappingVersion' 'Mapping Version' 'Version of the mapping definition the validation ran with. Written by the job at validate.') 'Integer'
    Add-Column 'sprk_reporthash' (New-StringDef 'sprk_ReportHash' 'Report Hash' 'SHA-256 (hex) of the validation report the job produced. A hash only. Written by the job at validate.' 64) 'String'
    Add-Column 'sprk_approvedmappingversion' (New-WholeNumberDef 'sprk_ApprovedMappingVersion' 'Approved Mapping Version' 'The mapping version the customer approved; the load refuses a batch whose mapping version differs (FR-03). Written only by the BFF at approve.') 'Integer'
    Add-Column 'sprk_approvedreporthash' (New-StringDef 'sprk_ApprovedReportHash' 'Approved Report Hash' 'The report hash the customer approved; the load refuses a batch whose report hash differs (FR-03). A hash only. Written only by the BFF at approve.' 64) 'String'
    Add-Lookup -Column 'sprk_approval' -SchemaName 'sprk_Approval' -RelSchema 'sprk_importbatch_approval_decisionrecord' -Target $Decision -Display 'Approval' -Description 'The Decision Record of the customer approval. Written only by the BFF at approve.' -DeleteBehavior 'RemoveLink' -MenuBehavior 'DoNotDisplay'
    Add-Column 'sprk_crosswalkversion' (New-WholeNumberDef 'sprk_CrosswalkVersion' 'Crosswalk Version' 'Version of the docket crosswalk the validation ran with (FR-20). Written by the job at validate.') 'Integer'
    Add-Column 'sprk_crosswalkhash' (New-StringDef 'sprk_CrosswalkHash' 'Crosswalk Hash' 'SHA-256 (hex) of the crosswalk at validate. A hash only. Written by the job at validate.' 64) 'String'
    Add-Column 'sprk_crosswalksignedhash' (New-StringDef 'sprk_CrosswalkSignedHash' 'Crosswalk Signed Hash' 'The crosswalk hash the sign-off covered (FR-22). A hash only. Written only by the BFF at sign-off.' 64) 'String'
    Add-Lookup -Column 'sprk_crosswalksignoff' -SchemaName 'sprk_CrosswalkSignoff' -RelSchema 'sprk_importbatch_crosswalksignoff_decisionrecord' -Target $Decision -Display 'Crosswalk Sign-off' -Description 'The Decision Record of the crosswalk sign-off, separate from the batch approval (FR-22). Written only by the BFF at sign-off.' -DeleteBehavior 'RemoveLink' -MenuBehavior 'DoNotDisplay'
    Add-Column 'sprk_crosswalkopenuncovered' (New-WholeNumberDef 'sprk_CrosswalkOpenUncovered' 'Crosswalk Open Uncovered' 'Open docket rows that are not Confirmed or Custom, written by the job at validate; null means the batch has no docket rows. Blocks Validated when above 0 on a Main or Delta batch (FR-22, NFR-11).') 'Integer'
    Add-Column 'sprk_tablecounts' (New-MemoDef 'sprk_TableCounts' 'Table Counts' 'JSON per table of in / rejected / created / updated counts. Counts only, never row data (ADR-015). Written by the job.' 100000) 'Memo'
    Add-Column 'sprk_runmetrics' (New-MemoDef 'sprk_RunMetrics' 'Run Metrics' 'JSON of rows per second, 429 count, Retry-After total, DOP hint and chunk failures (NFR-09). Metrics only, never row data (ADR-015). Written by the job.' 100000) 'Memo'

    # --- B. sprk_processingjob -----------------------------------------------------------------------------------------------
    Write-Section "B. $Job : option $JobTypeValue '$JobTypeLabel' and lookup $Batch (RemoveLink)"
    if ($jobDecision -eq 'Skip') { $script:Skipped.Add("$Job.$JobTypeColumn=$JobTypeValue"); Write-Host "  skipped  option $JobTypeValue '$JobTypeLabel' (present)" -ForegroundColor Yellow }
    else {
        Add-OptionValue -Tally "$Job.$JobTypeColumn=$JobTypeValue" -Description "$JobTypeValue '$JobTypeLabel' on $Job.$JobTypeColumn" -Body @{
            EntityLogicalName = $Job; AttributeLogicalName = $JobTypeColumn; Value = $JobTypeValue; Label = (New-Label $JobTypeLabel); SolutionUniqueName = $SolutionUniqueName
        }
    }
    Set-EbEntity $Job
    Add-Lookup -Column $Batch -SchemaName 'sprk_ImportBatch' -RelSchema 'sprk_processingjob_importbatch_importbatch' -Target $Batch -Display 'Import Batch' `
        -Description 'The onboarding batch this stage run belongs to (job type Onboarding stage). One batch has many stage runs. REMOVELINK. Written only by the BFF and the onboarding job.' -DeleteBehavior 'RemoveLink' -MenuBehavior 'DoNotDisplay'

    # --- C. sprk_storedfile (ebilling-r1) -----------------------------------------------------------------------------------------
    Write-Section "C. $StoredFile (ebilling-r1): purpose '$PurposeLabel' = $PurposeValue and parent lookup $Batch (RemoveLink, field-secured)"
    if (-not $IncludeStoredFile) {
        Write-Host '  SKIPPED  section C is off. It needs ebilling-r1''s agreement and the stored-file code change; pass -IncludeStoredFile to run it.' -ForegroundColor Yellow
    }
    else {
        if ($purposeDecision -eq 'Skip') { $script:Skipped.Add("$PurposeChoiceName=$PurposeValue"); Write-Host "  skipped  option $PurposeValue '$PurposeLabel' (present)" -ForegroundColor Yellow }
        else {
            Add-OptionValue -Tally "$PurposeChoiceName=$PurposeValue" -Description "$PurposeValue '$PurposeLabel' on global choice $PurposeChoiceName" -Body @{
                OptionSetName = $PurposeChoiceName; Value = $PurposeValue; Label = (New-Label $PurposeLabel); SolutionUniqueName = $SolutionUniqueName
            }
        }
        Set-EbEntity $StoredFile
        Add-Lookup -Column $Batch -SchemaName 'sprk_ImportBatch' -RelSchema 'sprk_storedfile_importbatch_importbatch' -Target $Batch -Display 'Import Batch' `
            -Description 'Parent, for an onboarding report file (purpose Import report). Exactly one parent lookup is set on a row (enforced by the BFF). REMOVELINK: a batch deleted outside the BFF leaves the row for the orphan reconcile, which reads the parent from the blob path. Written only by the BFF (field-secured).' `
            -DeleteBehavior 'RemoveLink' -MenuBehavior 'DoNotDisplay'
        if (-not $DryRun) {
            $a = $null
            for ($i = 0; $i -lt 6 -and -not $a; $i++) {
                $a = Get-Attr $StoredFile $Batch 'LogicalName,CanBeSecuredForRead,CanBeSecuredForCreate,CanBeSecuredForUpdate'
                if (-not $a) { Start-Sleep -Seconds 5 }
            }
            if (-not $a) { throw "$StoredFile.$Batch is missing after its create." }
        }
        Invoke-LookupSecurity $StoredFile $Batch
    }

    # --- D. sprk_decisionrecord (task 036a) --------------------------------------------------------------------------------------
    Write-Section "D. $Decision : subject lookup $DecisionBatchLookup -> $Batch (Delete and Archive RemoveLink)"
    if (-not $IncludeDecisionRecordLookup) {
        Write-Host '  SKIPPED  section D is off. It needs the task 036a code and role edit in the same release; pass -IncludeDecisionRecordLookup to run it.' -ForegroundColor Yellow
    }
    else {
        Set-EbEntity $Decision
        # The sprk_decisionrecord_reginvoice shape (every sprk_Regarding* relationship of sprk_DecisionRecord in the solution source):
        # Delete and Archive RemoveLink, the rest NoCascade, Related menu UseCollectionName under Details. Declared by hand in
        # src/dataverse/solutions/SpaarkeMaster (Entity.xml + Other/Relationships/sprk_ImportBatch.xml); keep the two in step.
        Add-Lookup -Column $DecisionBatchLookup -SchemaName 'sprk_RegardingImportBatch' -RelSchema 'sprk_decisionrecord_regimportbatch' -Target $Batch -Display 'Regarding Import Batch' `
            -Description 'The import batch a batch approval Decision Record is about (its subject; ADR-024 pair). Decision Record only. REMOVELINK. Written only by the BFF (DecisionRecordWriter through the shared regarding builder).' `
            -Cascade $DecisionBatchCascade -MenuBehavior 'UseCollectionName'
    }

    # --- Publish -----------------------------------------------------------------------------------------------------------------
    Write-Section 'Publish'
    Publish-Changes

    # --- Verify (live runs only) ---------------------------------------------------------------------------------------------------
    if (-not $DryRun) {
        Write-Section 'Verify'
        $bad = [System.Collections.Generic.List[string]]::new()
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
                if ($x.Table -eq $Decision -and $x.Column -eq $DecisionBatchLookup) {
                    foreach ($k in $DecisionBatchCascade.Keys) {
                        if ([string]$rel.CascadeConfiguration.$k -ne $DecisionBatchCascade[$k]) { $bad.Add("$($x.Table).$($x.Column) cascade $k is '$($rel.CascadeConfiguration.$k)', expected $($DecisionBatchCascade[$k])") }
                    }
                }
            }
        }
        $kind = Get-LocalOptions $Batch 'sprk_batchkind'
        $status = Get-LocalOptions $Batch 'sprk_batchstatus'
        $kindWant = (0..($BatchKindLabels.Count - 1) | ForEach-Object { "$(100000000 + $_)=$($BatchKindLabels[$_])" }) -join ','
        $statusWant = (0..($BatchStatusLabels.Count - 1) | ForEach-Object { "$(100000000 + $_)=$($BatchStatusLabels[$_])" }) -join ','
        if ((@($kind | Sort-Object Value | ForEach-Object { "$($_.Value)=$($_.Label)" }) -join ',') -ne $kindWant) { $bad.Add("sprk_batchkind options differ from [$kindWant]") }
        if ((@($status | Sort-Object Value | ForEach-Object { "$($_.Value)=$($_.Label)" }) -join ',') -ne $statusWant) { $bad.Add("sprk_batchstatus options differ from [$statusWant]") }
        $jt = Get-LocalOptions $Job $JobTypeColumn
        if (-not (@($jt | Where-Object { $_.Value -eq $JobTypeValue -and $_.Label -eq $JobTypeLabel }))) { $bad.Add("$Job.$JobTypeColumn has no $JobTypeValue '$JobTypeLabel'") }
        foreach ($v in 0..7) { if (-not (@($jt | Where-Object { $_.Value -eq $v }))) { $bad.Add("$Job.$JobTypeColumn lost option $v") } }
        $ent = Get-DvOrNull "EntityDefinitions(LogicalName='$Batch')?`$select=EntitySetName,IsAuditEnabled,OwnershipType"
        Write-Host "  $Batch entity set: $($ent.EntitySetName), ownership $($ent.OwnershipType), auditing $($ent.IsAuditEnabled.Value)"
        if ($ent.EntitySetName -ne $ExpectedBatchEntitySet) { $bad.Add("entity set is '$($ent.EntitySetName)', but the C# StoredFileSchema pins '$ExpectedBatchEntitySet': fix the constant before any release") }
        if (-not $ent.IsAuditEnabled.Value) { $bad.Add("$Batch auditing is off") }
        if ($IncludeStoredFile) {
            $os = Get-DvOrNull "GlobalOptionSetDefinitions(Name='$PurposeChoiceName')/Microsoft.Dynamics.CRM.OptionSetMetadata" -Retries 4
            $have = @($os.Options | ForEach-Object { "$($_.Value)=$($_.Label.UserLocalizedLabel.Label)" } | Sort-Object)
            Write-Host "  ${PurposeChoiceName}: $($have -join ', ')"
            if ($have -notcontains "$PurposeValue=$PurposeLabel") { $bad.Add("$PurposeChoiceName lacks $PurposeValue=$PurposeLabel") }
            foreach ($k in $KnownPurposes.Keys) { if ($have -notcontains "$k=$($KnownPurposes[$k])") { $bad.Add("$PurposeChoiceName lost $k") } }
            $sa = Get-Attr $StoredFile $Batch 'LogicalName,IsSecured'
            if (-not $sa -or -not $sa.IsSecured) { $bad.Add("$StoredFile.$Batch is not IsSecured") }
        }
        if ($bad.Count -gt 0) { throw "Verification failed:`n    - $($bad -join "`n    - ")" }
        Write-Host '  all columns, options, lookups and field security read back as planned' -ForegroundColor Green
    }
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
    Write-Host "Summary: created $($script:Created.Count), changed $($script:Changed.Count), skipped $($script:Skipped.Count)$(if ($DryRun) { ' (dry run: created / changed are what a live run WOULD do)' })" -ForegroundColor White
    if ($script:Created.Count -eq 0 -and $script:Changed.Count -eq 0 -and $exit -eq 0) { Write-Host 'Nothing to create or change.' -ForegroundColor Green }
}
exit $exit
