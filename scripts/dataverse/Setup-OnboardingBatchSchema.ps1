<#
.SYNOPSIS
    spaarke-data-onboarding-r1, task 011 (FR-02, FR-03, FR-09, FR-22, NFR-09) - the onboarding batch schema:
    the sprk_importbatch table, the "Onboarding stage" job type and an sprk_importbatch lookup on sprk_processingjob, and (behind
    -IncludeStoredFile) the report parent on sprk_storedfile.

.DESCRIPTION
    Idempotent, additive Dataverse Web API script (DEV only). Every item is check-then-create; a second run reports every item as
    skipped and publishes nothing (section F excepted, see there).

    DRY RUN BY DEFAULT. With no mode switch it makes only read calls and prints a WOULD line for every table, column, option,
    lookup and field-security change.
      -Apply       writes. It needs the owner's OK in chat (project CLAUDE.md section 5); never run it from an agent session.
      -VerifyOnly  read-only; every item must already exist (see -VerifyOnly below).
      -DryRun      the default, named.
    -Apply together with -DryRun or -VerifyOnly is refused (exit 2) before any call.

    Sections:
      A  sprk_importbatch (user-owned like sprk_processingjob, audited, primary sprk_name text 200) with the fixed column contract
         (docs/data-model/sprk_importbatch.md): batch kind and status choices, status-changed time, failure code, cutover date,
         extract-as-of time, mapping version, report hash, approved mapping version and report hash, approval lookup, crosswalk
         version / hash / signed hash / sign-off lookup / open-uncovered count, per-table counts and run metrics (JSON).
         D-ON-23 (task 011 amendment): the Baselining status (100000010, APPENDED; 100000000-100000009 never change; added to an
         existing column by an option insert, refused with exit 2 if 100000010 holds another label), the trigger policy request /
         policy / policy hash, the flagged / baselined / will-raise counts and the baseline-pass-completed time, and the five person
         lookups to systemuser (sprk_createdbyperson, sprk_stagedby, sprk_releasedby, sprk_rolledbackby, sprk_triggerpolicyrequestedby), each field-secured: the
         writer profile (Read, Create, Update) holds the BFF application user only, the reader profile (Read) is the approver side;
         with -MigrationClientId the run refuses when the migration identity holds the writer profile, or holds the reader profile by any
         route but its own business unit's default team (the rule: OnboardingFieldSecurity.psm1). A third profile, "Spaarke Onboarding
         Migration Field Readers", reads sprk_stagedby and sprk_rolledbackby, and sprk_processingjob.sprk_createdbyperson:
         Setup-OnboardingBatchSecurity.ps1 (task 049) gives those permissions and this script leaves them as they are. When securing a
         lookup or granting a profile fails, a securing update that was sent is always followed by the unsecuring one; if that is refused
         or not confirmed, the run prints "RECOVERY REQUIRED NOW" with the column. There is NO four-eyes column:
         four-eyes is the per-environment server config OnboardingAdminOptions.RequireFourEyes.
      B  sprk_processingjob: the sprk_jobtype option 8 "Onboarding stage" (refused with exit 2 if 8 exists with another label or the
         label exists at another value; options 0-7 are never touched) and the lookup sprk_importbatch (RemoveLink). The person
         columns the stage-run creator stamps, sprk_createdbyperson and sprk_initiatedby (lookups to systemuser), are VERIFIED only:
         they ship in SpaarkeMaster; a missing or mistyped one is refused with exit 2 and this script never creates it.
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
      G  sprk_decisionrecord (ONLY with -IncludeDecisionRecordBudgetLookups; task 046): the subject lookups sprk_regardingbudget -> sprk_budget
         and sprk_regardingbudgetrevision -> sprk_budgetrevision (list $DecisionBudgetLookups), on the Decision Record ONLY, in section D's
         shape, and the sprk_recordtype_ref row of sprk_budgetrevision ($BudgetRevisionRecordType), created only when no row, active or not,
         names the table or uses its code. More than one such row, an inactive one or one with other values stops the run with exit 2 before
         any write; a row is never repaired. Without the switch the section is only reported as SKIPPED and nothing about it is read or written.
      F  sprk_signal (ONLY with -IncludeSignalBaselinedValue; task 041): the option 100000005 "Closed - before monitoring" (in code: Baselined) on
         the local choice sprk_resolutiontype, by an option insert. Values 100000000-100000004 are never touched; exit 2 before any write when 100000005
         holds another label or "Closed - before monitoring" stands at another value. Without the switch the section is only reported as SKIPPED and
         nothing about sprk_signal is read or written. With the switch EVERY live run publishes sprk_signal, also when the option is there:
         an option that was inserted while its publish failed cannot be told from a published one, and a second run must complete it.

    Column auditing (owner decision 2026-12-08): every lookup this script creates or relies on is audited at the column level
    (IsAuditEnabled; section E, list $AuditedLookups): the seven batch lookups sprk_approval, sprk_crosswalksignoff and the five person
    lookups, sprk_processingjob.sprk_importbatch, and (with their section switches) sprk_storedfile.sprk_importbatch and
    sprk_decisionrecord.sprk_regardingimportbatch, .sprk_regardingbudget and .sprk_regardingbudgetrevision. A live run switches it on where off; -VerifyOnly fails when it is off.

    Writers (ADR-002): every column and lookup is written only by the BFF or the onboarding job through the server write path.
    No plugin, business rule, workflow, calculated column, form or view is created. ADR-015: text and memo columns hold ids, codes,
    hashes, counts and metrics only, never customer row data, source labels or file names.

    Reuse: the Web API plumbing and the check-then-create helpers are scripts/ebilling/EbillingSchema.psm1 (one copy, every call sends
    Consistency: Strong). Components are added to the existing unmanaged solution -SolutionUniqueName; no new solution is created.
    Publish is entity-scoped (never tenant-wide).

    Exit codes: 0 = done (created / skipped, or a dry run's plan), 1 = error or a security finding, 2 = refused switches, or escalation
    (a conflicting existing item; nothing further changed).

    NOT here: the landing columns, alternate keys and sprk_sourceasof (task 012); the C# mirrors ProcessingJobType, StoredFilePurpose
    and the parent kind (task 036 / the stored-file code change); the status machine (code, task 036).

.PARAMETER DataverseUrl
    Dataverse environment URL. Defaults to $env:DATAVERSE_URL, else the dev environment. Any other URL is refused (exit 2), except with
    -VerifyOnly or -RecordTypeRowOnly.

.PARAMETER Apply
    Write. Without it the run is a dry run. Needs the owner's OK in chat.

.PARAMETER DryRun
    The default: read-only preview that prints WOULD lines, writes nothing, publishes nothing.

.PARAMETER VerifyOnly
    The deploy pattern for an environment where SpaarkeMaster already carries these items (D-242): after the DEV apply, the solution
    export brings sprk_importbatch, its columns, the processingjob and stored-file additions and the Decision Record lookup into
    SpaarkeMaster, so a customer stamp imports the solution and then runs THIS switch, never the create path. Read calls only (like
    -DryRun); checks that every item exists with the right type, choice values, lookup target and delete behaviour, that the person
    lookups are field-secured with their profile rows, that each audited lookup has column auditing on, and (with -MigrationClientId) the migration identity against the same profile rule.
    Anything missing or different fails loudly: exit 1 for a missing item (every one is listed), exit 2 for a conflicting one; nothing is
    created, changed or published. Pass the same section switches (-IncludeStoredFile, -IncludeDecisionRecordLookup, -IncludeDecisionRecordBudgetLookups) the DEV apply used.
    Unlike the create path, it may target a customer environment (it writes nothing): pass that environment's -DataverseUrl.

.PARAMETER MigrationClientId
    Optional. The application (client) id of the migration identity. When given, the run refuses (exit 2) if that application user holds the
    writer profile by any route, directly or through a team, or the reader profile by any route but one: through one team only, which is the
    default (Owner) team of the identity's own business unit, while the profile gives no create and no update on any column. What cannot be
    read is refused. The rule is OnboardingFieldSecurity.psm1's, shared with Setup-OnboardingBatchSecurity.ps1.

.PARAMETER IncludeStoredFile
    Also run section C (sprk_storedfile). Needs ebilling-r1's agreement (given in writing 2026-12-07; see
    projects/spaarke-data-onboarding-r1/notes/coordination-log.md) and the stored-file code change in the same release.

.PARAMETER IncludeDecisionRecordLookup
    Also run section D (sprk_decisionrecord.sprk_regardingimportbatch). Needs the task 036a code (TodoRegardingBuilder's Decision
    Record map, the import batch ownership rule) in the same release and the role edit prvAppendTosprk_importbatch on
    "Spaarke Ontology Service".

.PARAMETER IncludeDecisionRecordBudgetLookups
    Also run section G (the budget and budget revision lookups of sprk_decisionrecord, and the record type row of sprk_budgetrevision).
    Applied in an environment before any BFF build that writes or reads the lookups is active there.

.PARAMETER IncludeSignalBaselinedValue
    Also run section F (option 100000005 "Closed - before monitoring" on sprk_signal.sprk_resolutiontype). Applied in an environment before any BFF build
    that writes the value is active there. Every live run with this switch publishes sprk_signal.

.PARAMETER RecordTypeRowOnly
    Handle ONLY the sprk_recordtype_ref row of sprk_budgetrevision, which is data and so is not in a solution: for an environment that exists
    already and gets the two columns by solution import (a new one gets the row from the provisioning seed). No schema is written, nothing is
    published and no other section runs. One metadata read first: without the column sprk_decisionrecord.sprk_regardingbudgetrevision the run
    stops with exit 2, because the order is the columns, then the row. Then the row check of section G. A dry run says "would create" or
    "exists"; -Apply creates the row when there is none and reads it back (exit 1 when that is not exactly one matching row); -VerifyOnly exits 1
    when it is missing. Any https environment, but -DataverseUrl must be on the command line. No -Include... switch and no -MigrationClientId.

.PARAMETER SolutionUniqueName
    Unmanaged solution the created components are added to. Default SpaarkeMaster (the solution the ebilling and intake schema scripts use).

.PARAMETER ReaderProfileName
    Field security profile that reads the secured lookups (the person lookups, and the stored-file parent in section C). Default: uac-r2's "Spaarke BFF-Managed Field Readers".

.PARAMETER WriterProfileName
    Field security profile that creates / updates the secured lookups. Default: uac-r2's "Spaarke BFF-Managed Field Writers".

.EXAMPLE
    pwsh scripts/dataverse/Setup-OnboardingBatchSchema.ps1
    pwsh scripts/dataverse/Setup-OnboardingBatchSchema.ps1 -IncludeStoredFile
    pwsh scripts/dataverse/Setup-OnboardingBatchSchema.ps1 -IncludeStoredFile -IncludeDecisionRecordLookup

.EXAMPLE
    # Writes (needs the owner's OK; run it twice - the second run must report nothing to do):
    pwsh scripts/dataverse/Setup-OnboardingBatchSchema.ps1 -IncludeStoredFile -Apply

.EXAMPLE
    # After the SpaarkeMaster export merges (customer stamps; read-only, any environment):
    pwsh scripts/dataverse/Setup-OnboardingBatchSchema.ps1 -VerifyOnly -DataverseUrl https://<customer>.crm.dynamics.com -IncludeStoredFile -IncludeDecisionRecordLookup

.EXAMPLE
    # An existing environment, after the solution import and before the BFF build: the record type row only (-Apply needs the owner's OK):
    pwsh scripts/dataverse/Setup-OnboardingBatchSchema.ps1 -RecordTypeRowOnly -DataverseUrl https://<customer>.crm.dynamics.com
    pwsh scripts/dataverse/Setup-OnboardingBatchSchema.ps1 -RecordTypeRowOnly -DataverseUrl https://<customer>.crm.dynamics.com -Apply
    pwsh scripts/dataverse/Setup-OnboardingBatchSchema.ps1 -RecordTypeRowOnly -DataverseUrl https://<customer>.crm.dynamics.com -VerifyOnly

.NOTES
    Project: spaarke-data-onboarding-r1, task 011. Structure copied from scripts/Add-ProcessingJobIntakeRunColumns.ps1,
    scripts/Create-BackgroundJobEntity.ps1 and scripts/ebilling/Deploy-EbillingStoredFileSchema.ps1.
#>

using module ../ebilling/EbillingSchema.psm1
using module ./OnboardingFieldSecurity.psm1

[CmdletBinding()]
param(
    [string]$DataverseUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [switch]$Apply,
    [switch]$DryRun,
    [switch]$VerifyOnly,
    [switch]$IncludeStoredFile,
    [switch]$IncludeDecisionRecordLookup,
    [switch]$IncludeDecisionRecordBudgetLookups,
    [switch]$IncludeSignalBaselinedValue,
    [switch]$RecordTypeRowOnly,
    [string]$MigrationClientId,
    [string]$SolutionUniqueName = 'SpaarkeMaster',
    [string]$ReaderProfileName = 'Spaarke BFF-Managed Field Readers',
    [string]$WriterProfileName = 'Spaarke BFF-Managed Field Writers'
)

$ErrorActionPreference = 'Stop'
if ($Apply -and ($DryRun -or $VerifyOnly)) {
    Write-Host 'REFUSED - nothing was read or written: -Apply and -DryRun / -VerifyOnly are exclusive.' -ForegroundColor Red
    exit 2
}
if ($RecordTypeRowOnly) {
    $refused = if ($IncludeStoredFile -or $IncludeDecisionRecordLookup -or $IncludeDecisionRecordBudgetLookups -or $IncludeSignalBaselinedValue -or $MigrationClientId) {
        '-RecordTypeRowOnly runs alone: no -Include... switch and no -MigrationClientId.'
    }
    elseif (-not $PSBoundParameters.ContainsKey('DataverseUrl')) { '-RecordTypeRowOnly needs -DataverseUrl on the command line.' }
    if ($refused) {
        Write-Host "REFUSED - nothing was read or written: $refused" -ForegroundColor Red
        exit 2
    }
}
$DataverseUrl = $DataverseUrl.TrimEnd('/')
$DevUrl = 'https://spaarkedev1.crm.dynamics.com'
$HttpsUrlPattern = '^https://[A-Za-z0-9][A-Za-z0-9.-]*$'   # what -VerifyOnly and -RecordTypeRowOnly accept
# Writes only with -Apply: every write helper below stops at $DryRun, which is on in every other run. -VerifyOnly runs the same
# checks and then turns anything a live run would have created or changed into a failure.
if (-not $Apply) { $DryRun = [switch]$true }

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

# Section G (task 046): the Decision Record's budget subjects, with section D's cascade. The solution source declares the same values
# (Enforced by: DecisionRecordBudgetLookupsGuardTests).
$DecisionBudgetLookups = @(
    @{ Column = 'sprk_regardingbudget'; Schema = 'sprk_RegardingBudget'; Relationship = 'sprk_decisionrecord_regbudget'; Target = 'sprk_budget'; Display = 'Regarding Budget'; Description = 'The budget a Decision Record is about (its subject; ADR-024 pair). Decision Record only. REMOVELINK. Written only by the BFF (DecisionRecordWriter through the shared regarding builder).' }
    @{ Column = 'sprk_regardingbudgetrevision'; Schema = 'sprk_RegardingBudgetRevision'; Relationship = 'sprk_decisionrecord_regbudgetrevision'; Target = 'sprk_budgetrevision'; Display = 'Regarding Budget Revision'; Description = 'The budget revision a Decision Record is about (its subject; ADR-024 pair). Decision Record only. REMOVELINK. Written only by the BFF (DecisionRecordWriter through the shared regarding builder).' }
)
# The record type row of sprk_budgetrevision (sprk_budget has one). Provisioning seeds the same values (Enforced by:
# DataverseWebApiRecordTypeSeederTests). A budget revision has no number column, so its record number field stays empty.
$BudgetRevisionRecordType = [ordered]@{
    sprk_recordlogicalname          = 'sprk_budgetrevision'
    sprk_recordtypename             = 'Budget Revision'
    sprk_recorddisplayname          = 'Budget Revision'
    sprk_recordtypecode             = 'BDRV'
    sprk_recorddisplaynamefield     = 'sprk_name'
    sprk_regardingfield             = 'sprk_regardingbudgetrevision'
    sprk_regardingrecordnumberfield = $null
}

# Section F (task 041): the system resolution of a baselined Signal, appended to the local choice.
$Signal = 'sprk_signal'
$ResolutionColumn = 'sprk_resolutiontype'
$BaselinedValue = 100000005
$BaselinedLabel = 'Closed - before monitoring'
$BaselinedDescription = 'No one decided. This was already so when monitoring started.'

$JobTypeColumn = 'sprk_jobtype'
$JobTypeValue = 8
$JobTypeLabel = 'Onboarding stage'

$PurposeChoiceName = 'sprk_storedfilepurpose'
$PurposeValue = 100000004
$PurposeLabel = 'Import report'
# The four values ebilling-r1 created (verified, never changed).
$KnownPurposes = @{ 100000000 = 'Procedure source'; 100000001 = 'Invoice PDF'; 100000002 = 'Invoice supporting file'; 100000003 = 'Export file' }
# Other projects' values on the shared choice (task 048 schema run, 2026-12-09): tolerated when present, never required (another environment
# may not have them yet) and never changed; a present one must keep its label. Any value in neither list still escalates.
$OtherProjectPurposes = @{ 100000005 = 'Rules release bundle'; 100000006 = 'Rules simulation report' }   # spaarke-rules-engine-r1

# Local choices: values are assigned 100000000.. in label order by Add-LocalChoice. The status labels are the ONE source of the choice:
# the C# ImportBatchStatus enum is checked against this very line (ImportBatchStateMachineTests parses it), so keep it a single
# @('...', '...') list on one line and only ever APPEND (100000000 to 100000009 are mirrored by deployed data).
$BatchKindLabels = @('Pre-load', 'Main', 'Delta', 'Correction')
$BatchStatusLabels = @('Draft', 'Staged', 'Validated', 'Approved', 'Loading', 'Loaded', 'Verified', 'Released', 'Failed', 'Rolled back', 'Baselining')
$BatchStatusColumn = 'sprk_batchstatus'
# Baselining (D-ON-23) was appended after the first ten: an existing column gets it by an option insert (never a re-create).
$BaseliningValue = 100000010
$BaseliningLabel = 'Baselining'

# D-ON-23 person lookups on the batch -> systemuser (RemoveLink), each field-secured: writer profile = the BFF only, reader profile = the approver side.
$PersonLookups = @(
    @{ Column = 'sprk_createdbyperson'; Schema = 'sprk_CreatedByPerson'; Display = 'Created By (Person)'; Description = 'The person who asked for this batch (the calling person''s systemuser, resolved server-side), because createdby is the BFF application user. The four-eyes check at approval reads it. Written only by the BFF at batch creation (task 048). Field-secured: the BFF writes, the approver side reads.' }
    @{ Column = 'sprk_stagedby'; Schema = 'sprk_StagedBy'; Display = 'Staged By'; Description = 'The person who started staging (the stage-start route''s authenticated caller). Written only by the BFF at stage start (task 042). Field-secured: the BFF writes, the approver side reads.' }
    @{ Column = 'sprk_releasedby'; Schema = 'sprk_ReleasedBy'; Display = 'Released By'; Description = 'The person who released the batch after confirming the baseline counts. Written only by the BFF at release (task 062). Field-secured: the BFF writes, the approver side reads.' }
    @{ Column = 'sprk_rolledbackby'; Schema = 'sprk_RolledBackBy'; Display = 'Rolled Back By'; Description = 'The person who rolled the batch back. Written only by the BFF at rollback (task 062). Field-secured: the BFF writes, the approver side reads.' }
    @{ Column = 'sprk_triggerpolicyrequestedby'; Schema = 'sprk_TriggerPolicyRequestedBy'; Display = 'Trigger Policy Requested By'; Description = 'The person who wrote the trigger policy request in force (the create''s or the last change''s caller). Written only by the BFF with the request (task 048); no stage start writes it, so four-eyes at approval bars this person. Field-secured: the BFF writes, the approver side reads.' }
)
# Columns of sprk_processingjob the stage-run creator stamps (OnboardingStageRunCreator): they ship in SpaarkeMaster and are only VERIFIED here.
$JobPersonColumns = @('sprk_createdbyperson', 'sprk_initiatedby')

# Owner decision 2026-12-08: every lookup this script creates is audited at the column level. ONE ordered list: section E switches it on,
# the Verify step and -VerifyOnly check the same list. Section C / D / G entries exist only with -IncludeStoredFile /
# -IncludeDecisionRecordLookup / -IncludeDecisionRecordBudgetLookups (the same conditions that create those lookups). The person lookups come from $PersonLookups so the two cannot drift.
$AuditedLookups = @(
    @{ Table = $Batch; Column = 'sprk_approval'; Section = '' }
    @{ Table = $Batch; Column = 'sprk_crosswalksignoff'; Section = '' }
) + @($PersonLookups | ForEach-Object { @{ Table = $Batch; Column = $_.Column; Section = '' } }) + @(
    @{ Table = $Job; Column = $Batch; Section = '' }
    @{ Table = $StoredFile; Column = $Batch; Section = 'C' }
    @{ Table = $Decision; Column = $DecisionBatchLookup; Section = 'D' }
) + @($DecisionBudgetLookups | ForEach-Object { @{ Table = $Decision; Column = $_.Column; Section = 'G' } })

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

# The Web API entity set name: Dataverse derives it from the schema name ('sprk_importbatchs'), but the C# StoredFileSchema pins
# $ExpectedBatchEntitySet. Read and, when different, set with a full PUT, as for auditing. Changing it is supported for a custom
# table before any code uses it (Microsoft Learn, "Dataverse Web API service documents", entity set name). The 2026-12-08 DEV
# apply created the table with the derived name; this step corrected it there. Customer stamps get the name from the solution.
function Set-TableEntitySet([string]$Table, [string]$Expected) {
    $path = "EntityDefinitions(LogicalName='$Table')"
    $ent = Get-DvOrNull $path -Retries 4
    if (-not $ent) {
        if ($DryRun) { Write-Host "  WOULD SET entity set name of $Table -> $Expected (after the create)" -ForegroundColor Cyan; $script:Changed.Add("$Table entity set"); return }
        throw "$Table was not found."
    }
    if ($ent.EntitySetName -ceq $Expected) { $script:Skipped.Add("$Table entity set"); Write-Host "  skipped  $Table entity set already $Expected" -ForegroundColor Yellow; return }
    if ($DryRun) { $script:Changed.Add("$Table entity set"); Write-Host "  WOULD SET entity set name of $Table '$($ent.EntitySetName)' -> $Expected" -ForegroundColor Cyan; return }
    $old = $ent.EntitySetName
    $ent.EntitySetName = $Expected
    Invoke-WhilePropagating { Invoke-Dv -Path "EntityDefinitions($($ent.MetadataId))" -Method PUT -Body $ent -ExtraHeaders @{ 'MSCRM.MergeLabels' = 'true' } | Out-Null }
    $chk = $null
    for ($i = 0; $i -lt 12; $i++) {
        $chk = Get-DvOrNull "$path`?`$select=EntitySetName"
        if ($chk -and $chk.EntitySetName -ceq $Expected) { break }
        Start-Sleep -Seconds 5
    }
    if (-not $chk -or $chk.EntitySetName -cne $Expected) { throw "$Table entity set is still '$($chk.EntitySetName)' after the update." }
    $script:Changed.Add("$Table entity set"); Write-Host "  CHANGED  $Table entity set $old -> $Expected" -ForegroundColor Green
}

# Options of a picklist as value / label pairs, each saying whether the choice is a global one.
function Get-LocalOptions([string]$Table, [string]$Column) {
    $pk = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata?`$select=LogicalName&`$expand=OptionSet(`$select=Options,IsGlobal)" -Retries 2
    if (-not $pk) { return $null }
    return @($pk.OptionSet.Options | ForEach-Object { [pscustomobject]@{ Value = [int]$_.Value; Label = $_.Label.UserLocalizedLabel.Label; IsGlobal = [bool]$pk.OptionSet.IsGlobal } })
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

$script:SecuringSent = $false   # whether this run sent an update that secures the lookup in hand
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
        try {
            $members = Get-ProfileMembers $script:WriterId   # every page; an incomplete answer is refused
            if (@($members.Users | Where-Object { $_.applicationid }).Count -eq 0) { $problems.Add("'$WriterProfileName' holds no BFF application user: the BFF could not write the secured lookup") }
            foreach ($h in @($members.Users | Where-Object { -not $_.applicationid })) { $problems.Add("'$WriterProfileName' has a HUMAN member '$($h.fullname)' - only the BFF may write these columns") }
            foreach ($t in $members.Teams) { $problems.Add("'$WriterProfileName' has TEAM '$($t.name)' as a member") }
        }
        catch { $problems.Add("the members of '$WriterProfileName' could not be read completely ($($_.Exception.Message))") }
    }
    # The migration identity (D-ON-23; uac-r2, 2026-12-25): the writer profile never, the reader profile by the one accepted route only.
    if ($MigrationClientId) {
        $user = Get-ApplicationUser $MigrationClientId
        if (-not $user) { Write-Host "  NOTE     no application user carries applicationid $MigrationClientId in this environment, so it holds no profile" -ForegroundColor Yellow }
        else {
            try {
                $teams = Get-UserTeams $user.systemuserid
                foreach ($p in @(@{ Id = $script:WriterId; Name = $WriterProfileName; Reader = $false }, @{ Id = $script:ReaderId; Name = $ReaderProfileName; Reader = $true })) {
                    if (-not $p.Id) { continue }
                    $why = Get-MigrationProblem $p.Name $p.Id (Get-ProfileMembers $p.Id) $user $teams -IsReader:$p.Reader
                    if ($why) { $problems.Add($why) }
                }
            }
            catch { $problems.Add("how the migration identity reaches the profiles could not be read ($($_.Exception.Message))") }
        }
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

# Sets IsSecured with a typed GET-then-PUT and reads it back: a value that does not read back is an error.
function Set-LookupSecured([string]$Table, [string]$Column, [bool]$Value) {
    $path = "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.LookupAttributeMetadata"
    $a = Get-DvOrNull $path -Retries 4
    if (-not $a) { throw "$Table.$Column was not found (lookup)." }
    $a.IsSecured = $Value
    if ($Value) { $script:SecuringSent = $true }
    Invoke-WhilePropagating { Invoke-Dv -Path $path -Method PUT -Body $a -ExtraHeaders @{ 'MSCRM.MergeLabels' = 'true' } | Out-Null }
    for ($i = 0; ; $i++) {
        $now = Get-Attr $Table $Column 'LogicalName,IsSecured'
        if ($now -and $null -ne $now.IsSecured -and [bool]$now.IsSecured -eq $Value) { return }
        if ($i -ge 5) { throw "$Table.$Column does not read back as IsSecured=$Value after the update." }
        Start-Sleep -Seconds 5
    }
}

# Secures $Table.$Column and grants the writer (read/create/update) and reader (read) rows. The rule is Restore-Column's in
# Setup-OnboardingBatchSecurity.ps1: once a securing update was sent, a failure always sends the unsecuring one, whatever the column
# reads, because a refused or timed-out update can still have been stored.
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
    $script:SecuringSent = $false
    try {
        if ($needSecure) { Set-LookupSecured $Table $Column $true; $script:Changed.Add("secure $tag"); Write-Host "  DONE     secured $tag" -ForegroundColor Green }
        foreach ($g in $missing) {
            Grant-FieldPermission $g.Id $Table $Column $g.Write
            $script:Created.Add("field permission $($g.Name) on $tag"); Write-Host "  DONE     granted $($g.Name) on $tag" -ForegroundColor Green
        }
    }
    catch {
        $grantError = $_
        Write-Host "  FAIL     securing $tag or granting its profiles failed: $($grantError.Exception.Message)" -ForegroundColor Red
        if ($script:SecuringSent) {
            try {
                Set-LookupSecured $Table $Column $false
                Write-Host "  REVERTED $tag is NOT field-secured again. Fix the cause, then re-run." -ForegroundColor Yellow
            }
            catch { Write-Host "  !!! RECOVERY REQUIRED NOW - $tag may be secured WITHOUT its grants: make.powerapps.com > Tables > $Table > Columns > $Column > Advanced options > clear 'Enable column security', publish $Table. ($($_.Exception.Message))" -ForegroundColor Red }
        }
        throw $grantError
    }
}

# One D-ON-23 person lookup on the batch (-> systemuser, RemoveLink, no Related-menu entry) and its field security. The relationship is
# named sprk_systemuser_{table}_{column without the prefix}, as the other creator-person lookups are (Set-ChildRecordCreatorPersonSchema.ps1).
function Add-SecuredPersonLookup($Spec) {
    $rel = "sprk_systemuser_${Batch}_$($Spec.Column -replace '^sprk_', '')"
    Add-Lookup -Column $Spec.Column -SchemaName $Spec.Schema -RelSchema $rel -Target 'systemuser' -Display $Spec.Display -Description $Spec.Description `
        -DeleteBehavior 'RemoveLink' -MenuBehavior 'DoNotDisplay'
    if (-not $DryRun) {
        $a = $null
        for ($i = 0; $i -lt 6 -and -not $a; $i++) {
            $a = Get-Attr $Batch $Spec.Column 'LogicalName,CanBeSecuredForRead,CanBeSecuredForCreate,CanBeSecuredForUpdate'
            if (-not $a) { Start-Sleep -Seconds 5 }
        }
        if (-not $a) { throw "$Batch.$($Spec.Column) is missing after its create." }
    }
    Invoke-LookupSecurity $Batch $Spec.Column
}

# 'Insert' when no sprk_recordtype_ref row, active or not, names the table of $BudgetRevisionRecordType or uses its code; 'Skip' when the
# one such row is active and holds its values. Anything else stops the run: a row is never repaired.
function Get-RecordTypeDecision {
    $table = $BudgetRevisionRecordType.sprk_recordlogicalname
    $code = $BudgetRevisionRecordType.sprk_recordtypecode
    $select = (@($BudgetRevisionRecordType.Keys) + 'statecode') -join ','
    $rows = @((Invoke-Dv "sprk_recordtype_refs?`$select=$select&`$filter=sprk_recordlogicalname eq '$table' or sprk_recordtypecode eq '$code'").value)
    if ($rows.Count -eq 0) { return 'Insert' }
    if ($rows.Count -gt 1) { throw [EscalationException]::new("$($rows.Count) sprk_recordtype_ref rows name $table or use the code $code; there must be one. Owner decision needed. Nothing was changed.") }
    $diff = @($BudgetRevisionRecordType.Keys | Where-Object { [string]$rows[0].$_ -cne [string]$BudgetRevisionRecordType[$_] })
    if ($rows[0].statecode -ne 0) { $diff += 'statecode' }
    if ($diff.Count -gt 0) { throw [EscalationException]::new("The sprk_recordtype_ref row of $table (found by name or code $code) has other values ($($diff -join ', ')). Owner decision needed. Nothing was changed.") }
    return 'Skip'
}

# The audited lookups this run covers: section C / D / G entries only when their switch is on (same conditions that create them).
function Get-ActiveAuditedLookups {
    return @($AuditedLookups | Where-Object { $_.Section -eq '' -or ($_.Section -eq 'C' -and $IncludeStoredFile) -or ($_.Section -eq 'D' -and $IncludeDecisionRecordLookup) -or ($_.Section -eq 'G' -and $IncludeDecisionRecordBudgetLookups) })
}

# Column-level auditing of ONE lookup: read and, when off, switched on with a full PUT of the column (as Set-LookupSecured does).
function Set-LookupAudit([string]$Table, [string]$Column) {
    $path = "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.LookupAttributeMetadata"
    $a = Get-DvOrNull $path -Retries 4
    if (-not $a) {
        if ($DryRun) { Write-Host "  WOULD SET auditing on $Table.$Column (after the create)" -ForegroundColor Cyan; $script:Changed.Add("$Table.$Column auditing"); return }
        throw "$Table.$Column was not found (lookup)."
    }
    if ($a.IsAuditEnabled.Value -eq $true) { $script:Skipped.Add("$Table.$Column auditing"); Write-Host "  skipped  $Table.$Column auditing already on" -ForegroundColor Yellow; return }
    if ($DryRun) { $script:Changed.Add("$Table.$Column auditing"); Write-Host "  WOULD SET auditing on $Table.$Column" -ForegroundColor Cyan; return }
    $a.IsAuditEnabled.Value = $true
    Invoke-WhilePropagating { Invoke-Dv -Path $path -Method PUT -Body $a -ExtraHeaders @{ 'MSCRM.MergeLabels' = 'true' } | Out-Null }
    $chk = $null
    for ($i = 0; $i -lt 12; $i++) {
        $chk = Get-DvOrNull "$path`?`$select=IsAuditEnabled"
        if ($chk -and $chk.IsAuditEnabled.Value -eq $true) { break }
        Start-Sleep -Seconds 5
    }
    if (-not $chk -or $chk.IsAuditEnabled.Value -ne $true) { throw "$Table.$Column auditing is still off after the update." }
    $script:Changed.Add("$Table.$Column auditing"); Write-Host "  CHANGED  $Table.$Column auditing off -> on" -ForegroundColor Green
}

# Entity-scoped publish of what this run changed (never tenant-wide), and, in every live run with -IncludeSignalBaselinedValue, of
# sprk_signal: a second run completes a publish that failed after the insert.
function Publish-Changes {
    if ($DryRun) { Write-Host "  DryRun: publish skipped" -ForegroundColor Cyan; return }
    $changed = $script:Created.Count -gt 0 -or $script:Changed.Count -gt 0
    if (-not $changed -and -not $IncludeSignalBaselinedValue) { Write-Host "  nothing changed - no publish" -ForegroundColor Yellow; return }
    $entities = @(if ($changed) { $Batch; $Job; $Decision; if ($IncludeStoredFile) { $StoredFile } }; if ($IncludeSignalBaselinedValue) { $Signal })
    $withChoice = $changed -and $IncludeStoredFile
    $xml = "<importexportxml><entities>$(($entities | ForEach-Object { "<entity>$_</entity>" }) -join '')</entities>$(if ($withChoice) { "<optionsets><optionset>$PurposeChoiceName</optionset></optionsets>" })</importexportxml>"
    Invoke-Dv -Path 'PublishXml' -Method POST -Body @{ ParameterXml = $xml } | Out-Null
    Write-Host "  customizations published ($($entities -join ', ')$(if ($withChoice) { ", $PurposeChoiceName" }))" -ForegroundColor Green
}

$ModeText = if ($VerifyOnly) { 'VERIFY-ONLY (read calls only; every item must already exist, nothing is created, changed or published)' } elseif ($DryRun) { 'DRY-RUN (the default: read calls only; nothing is written or published)' } else { 'APPLY (writes)' }

# ---------------------------------------------------------------------------------------------------------------
# -RecordTypeRowOnly: the record type row of sprk_budgetrevision and nothing else
# ---------------------------------------------------------------------------------------------------------------

if ($RecordTypeRowOnly) {
    Write-Host ''
    Write-Host 'Onboarding batch schema - the sprk_recordtype_ref row of sprk_budgetrevision only (task 046)' -ForegroundColor Cyan
    Write-Host "Environment : $DataverseUrl"
    Write-Host "Mode        : $ModeText"
    Write-Host ''
    $exit = 0
    try {
        if ($DataverseUrl -notmatch $HttpsUrlPattern) { throw [EscalationException]::new("-DataverseUrl '$DataverseUrl' is not an https environment URL. Nothing was changed.") }
        # The order is the columns (solution import), then the row.
        $column = $BudgetRevisionRecordType.sprk_regardingfield
        if (-not (Get-Attr $Decision $column)) { throw [EscalationException]::new("$Decision has no column $column in $DataverseUrl; import the solution first. Nothing was changed.") }
        $tally = "sprk_recordtype_ref[$($BudgetRevisionRecordType.sprk_recordlogicalname)]"
        if ((Get-RecordTypeDecision) -eq 'Skip') { Write-Host "  exists   $tally (active, with the expected values); nothing to write" -ForegroundColor Green }
        elseif ($VerifyOnly) { throw "VERIFY-ONLY FAILED: $tally is missing in $DataverseUrl." }
        elseif ($DryRun) {
            Write-Host "  WOULD CREATE $tally ('$($BudgetRevisionRecordType.sprk_recorddisplayname)')" -ForegroundColor Cyan
            Write-Host "DRY RUN: nothing was written. -Apply writes, after the owner's OK." -ForegroundColor Cyan
        }
        else {
            Invoke-Dv -Path 'sprk_recordtype_refs' -Method POST -Body $BudgetRevisionRecordType | Out-Null
            $problem = $(try { if ((Get-RecordTypeDecision) -eq 'Insert') { 'no row is found' } } catch { $_.Exception.Message -replace ' Nothing was changed\.$' })
            if ($problem) { throw "$tally was sent but does not read back as one matching row: $problem" }
            Write-Host "  CREATED  $tally ('$($BudgetRevisionRecordType.sprk_recorddisplayname)'), read back" -ForegroundColor Green
        }
    }
    catch [EscalationException] { Write-Host "ESCALATION: $($_.Exception.Message)" -ForegroundColor Red; $exit = 2 }
    catch { Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red; $exit = 1 }
    exit $exit
}

# ---------------------------------------------------------------------------------------------------------------
# Run
# ---------------------------------------------------------------------------------------------------------------

Write-Host ''
Write-Host 'Onboarding batch schema - sprk_importbatch, processingjob job type + lookup, stored-file report parent (task 011)' -ForegroundColor Cyan
Write-Host "Environment : $DataverseUrl   Solution: $SolutionUniqueName"
Write-Host "Mode        : $ModeText"
Write-Host "Stored file : $(if ($IncludeStoredFile) { 'INCLUDED (-IncludeStoredFile; ebilling-r1 owns sprk_storedfile)' } else { 'SKIPPED (pass -IncludeStoredFile to include section C)' })"
Write-Host "Decision Rec: $(if ($IncludeDecisionRecordLookup) { 'INCLUDED (-IncludeDecisionRecordLookup; task 036a subject lookup)' } else { 'SKIPPED (pass -IncludeDecisionRecordLookup to include section D)' })"
Write-Host "DR budgets  : $(if ($IncludeDecisionRecordBudgetLookups) { 'INCLUDED (-IncludeDecisionRecordBudgetLookups; task 046 subject lookups)' } else { 'SKIPPED (pass -IncludeDecisionRecordBudgetLookups to include section G)' })"
Write-Host "Baselined   : $(if ($IncludeSignalBaselinedValue) { "INCLUDED (-IncludeSignalBaselinedValue; option $BaselinedValue on $Signal.$ResolutionColumn)" } else { 'SKIPPED (pass -IncludeSignalBaselinedValue to include section F)' })"
Write-Host ''

$exit = 0
try {
    if ($MigrationClientId) {
        $g = [guid]::Empty
        if (-not [guid]::TryParse($MigrationClientId, [ref]$g) -or $g -eq [guid]::Empty) { throw [EscalationException]::new("-MigrationClientId '$MigrationClientId' is not a GUID. Nothing was changed.") }
    }
    if ($VerifyOnly) {
        # Read-only: a customer stamp verifies after the SpaarkeMaster import (D-242), so any https environment is allowed.
        if ($DataverseUrl -notmatch $HttpsUrlPattern) { throw [EscalationException]::new("-DataverseUrl '$DataverseUrl' is not an https environment URL. Nothing was changed.") }
    }
    elseif ($DataverseUrl -ne $DevUrl) {
        throw [EscalationException]::new("This script creates items only in $DevUrl in R1 (project constraint); got $DataverseUrl. Use -VerifyOnly to check another environment. Nothing was changed.")
    }

    # --- 0. Pre-flight: every refusal that can be known before the first write ----------------------------------------------
    Write-Section '0. Pre-flight (read-only)'
    foreach ($ref in @($Job, $Decision) + $(if ($IncludeStoredFile) { @($StoredFile) } else { @() }) + $(if ($IncludeDecisionRecordBudgetLookups) { @($DecisionBudgetLookups.Target) } else { @() })) {
        $e = Get-DvOrNull "EntityDefinitions(LogicalName='$ref')?`$select=LogicalName,OwnershipType" -Retries 2
        if (-not $e) { throw [EscalationException]::new("$ref does not exist in $DataverseUrl. Nothing was changed.") }
        Write-Host "  $ref exists ($($e.OwnershipType))"
    }
    $jobEntity = Get-DvOrNull "EntityDefinitions(LogicalName='$Job')?`$select=OwnershipType"
    if ($jobEntity.OwnershipType -ne 'UserOwned') { throw [EscalationException]::new("$Job is $($jobEntity.OwnershipType); this script creates $Batch user-owned to match it. Owner decision needed.") }

    $batchEntity = Get-DvOrNull "EntityDefinitions(LogicalName='$Batch')?`$select=LogicalName,OwnershipType,PrimaryNameAttribute"
    if ($batchEntity) {
        Write-Host "  NOTE: table $Batch ALREADY EXISTS - $(if ($DryRun -and -not $VerifyOnly) { 'WOULD BE verified and completed' } else { 'verified and completed' }), not recreated." -ForegroundColor Yellow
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
        foreach ($o in @($purposeOptions | Where-Object { $_.Value -in $OtherProjectPurposes.Keys })) {
            if ($o.Label -ne $OtherProjectPurposes[$o.Value]) { throw [EscalationException]::new("$PurposeChoiceName value $($o.Value) is '$($o.Label)', expected '$($OtherProjectPurposes[$o.Value])' (another project's value, never changed here). Nothing was changed.") }
        }
        $extra = @($purposeOptions | Where-Object { $_.Value -notin $KnownPurposes.Keys -and $_.Value -notin $OtherProjectPurposes.Keys -and $_.Value -ne $PurposeValue })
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
    }

    # Section G: the record type row of the budget revision.
    $recordTypeDecision = $null
    if ($IncludeDecisionRecordBudgetLookups) {
        $recordTypeDecision = Get-RecordTypeDecision
        Write-Host "  record type row of $($BudgetRevisionRecordType.sprk_recordlogicalname): $(if ($recordTypeDecision -eq 'Skip') { 'present' } else { 'absent (will be created)' })"
    }

    # Section F: the Signal resolution option.
    $baselinedDecision = $null
    if ($IncludeSignalBaselinedValue) {
        $resolutionOptions = Get-LocalOptions $Signal $ResolutionColumn
        if (-not $resolutionOptions) { throw [EscalationException]::new("$Signal.$ResolutionColumn could not be read as a choice. Nothing was changed.") }
        if (@($resolutionOptions | Where-Object { $_.IsGlobal }).Count -gt 0) { throw [EscalationException]::new("$Signal.$ResolutionColumn is a global choice; this section adds the option to a local one. Owner decision needed. Nothing was changed.") }
        Write-Host "  $Signal.${ResolutionColumn}: $((@($resolutionOptions) | Sort-Object Value | ForEach-Object { "$($_.Value)=$($_.Label)" }) -join ', ')"
        $baselinedDecision = Get-OptionDecision $resolutionOptions $BaselinedValue $BaselinedLabel "$Signal.$ResolutionColumn"
        Write-Host "  option $BaselinedValue '$BaselinedLabel': $(if ($baselinedDecision -eq 'Skip') { 'present' } else { 'free (will be inserted)' })"
    }

    # The person columns the stage-run creator stamps on sprk_processingjob are SpaarkeMaster's: verified, never created here.
    foreach ($c in $JobPersonColumns) {
        $a = Get-Attr $Job $c
        if (-not $a) { throw [EscalationException]::new("$Job.$c does not exist in $DataverseUrl. It ships in SpaarkeMaster (OnboardingStageRunCreator stamps it) and this script never creates it: import the solution first. Nothing was changed.") }
        if ($a.AttributeType -ne 'Lookup') { throw [EscalationException]::new("$Job.$c exists as $($a.AttributeType), expected a lookup to systemuser. Nothing was changed.") }
        $lk = Get-DvOrNull "EntityDefinitions(LogicalName='$Job')/Attributes(LogicalName='$c')/Microsoft.Dynamics.CRM.LookupAttributeMetadata?`$select=Targets"
        if ($lk -and $lk.Targets -and ($lk.Targets -notcontains 'systemuser')) { throw [EscalationException]::new("$Job.$c is a lookup to '$($lk.Targets -join ',')', expected systemuser. Nothing was changed.") }
        Write-Host "  $Job.$c present (lookup -> systemuser; verified only)"
    }

    # The writer / reader profile pair of the person lookups (and of the stored-file parent when section C is on).
    Test-ProfilePreconditions

    # Existing batch columns of another type (or a lookup to another table) must stop the run before any write (Add-Column throws too, but late).
    $statusOptions = $null
    $statusDecision = 'Insert'
    if ($batchEntity) {
        $planned = @{
            sprk_customerid = 'String'; sprk_sourcesystem = 'String'; sprk_batchkind = 'Picklist'; sprk_batchstatus = 'Picklist'; sprk_statuschangedon = 'DateTime'
            sprk_failurecode = 'String'; sprk_cutoverdate = 'DateTime'; sprk_extractasof = 'DateTime'; sprk_mappingversion = 'Integer'; sprk_reporthash = 'String'
            sprk_approvedmappingversion = 'Integer'; sprk_approvedreporthash = 'String'; sprk_approval = 'Lookup'; sprk_crosswalkversion = 'Integer'
            sprk_crosswalkhash = 'String'; sprk_crosswalksignedhash = 'String'; sprk_crosswalksignoff = 'Lookup'; sprk_crosswalkopenuncovered = 'Integer'
            sprk_tablecounts = 'Memo'; sprk_runmetrics = 'Memo'
            # D-ON-23
            sprk_triggerpolicyrequest = 'Memo'; sprk_triggerpolicy = 'Memo'; sprk_triggerpolicyhash = 'String'
            sprk_flaggedrowcount = 'Integer'; sprk_baselinedcount = 'Integer'; sprk_willraisecount = 'Integer'; sprk_baselinepasscompletedon = 'DateTime'
        }
        foreach ($p in $PersonLookups) { $planned[$p.Column] = 'Lookup' }
        $problems = @()
        foreach ($c in $planned.Keys) {
            $a = Get-Attr $Batch $c
            if ($a -and $a.AttributeType -ne $planned[$c]) { $problems += "$Batch.$c exists as $($a.AttributeType), expected $($planned[$c])" }
            if ($a -and $planned[$c] -eq 'Lookup' -and $c -in @($PersonLookups | ForEach-Object { $_.Column })) {
                $lk = Get-DvOrNull "EntityDefinitions(LogicalName='$Batch')/Attributes(LogicalName='$c')/Microsoft.Dynamics.CRM.LookupAttributeMetadata?`$select=Targets"
                if ($lk -and $lk.Targets -and ($lk.Targets -notcontains 'systemuser')) { $problems += "$Batch.$c is a lookup to '$($lk.Targets -join ',')', expected systemuser" }
            }
        }
        if ($problems.Count -gt 0) { throw [EscalationException]::new("Existing columns conflict (nothing written, nothing changed):`n    - " + ($problems -join "`n    - ")) }

        # The status choice of an existing column: 100000000 to 100000009 exactly as planned, 100000010 absent (inserted) or exactly Baselining.
        $statusOptions = Get-LocalOptions $Batch $BatchStatusColumn
        if ($statusOptions) {
            $statusDecision = Get-OptionDecision $statusOptions $BaseliningValue $BaseliningLabel "$Batch.$BatchStatusColumn"
            $known = @{}
            for ($i = 0; $i -lt $BatchStatusLabels.Count; $i++) { $known[100000000 + $i] = $BatchStatusLabels[$i] }
            foreach ($o in @($statusOptions)) {
                if (-not $known.ContainsKey($o.Value)) { throw [EscalationException]::new("$Batch.$BatchStatusColumn has the value $($o.Value) '$($o.Label)', which this task does not know. Editing options needs an owner decision. Nothing was changed.") }
                if ($o.Label -ne $known[$o.Value]) { throw [EscalationException]::new("$Batch.$BatchStatusColumn value $($o.Value) is '$($o.Label)', expected '$($known[$o.Value])' (the C# ImportBatchStatus mirrors these values). Nothing was changed.") }
            }
            foreach ($v in $known.Keys) {
                if ($v -ne $BaseliningValue -and -not (@($statusOptions | Where-Object { $_.Value -eq $v }))) { throw [EscalationException]::new("$Batch.$BatchStatusColumn lost the value $v '$($known[$v])'. Options are never re-created by script. Nothing was changed.") }
            }
            Write-Host "  option $BaseliningValue '$BaseliningLabel' on $Batch.${BatchStatusColumn}: $(if ($statusDecision -eq 'Skip') { 'present' } else { 'free (will be inserted)' })"
        }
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
    Set-TableEntitySet $Batch $ExpectedBatchEntitySet
    Set-EbEntity $Batch

    Add-Column 'sprk_customerid' (New-StringDef 'sprk_CustomerId' 'Customer Id' 'The customerId (8 characters; docs/architecture/AZURE-RESOURCE-NAMING-CONVENTION.md). An id only. Written by the BFF at batch creation.' 8) 'String'
    Add-Column 'sprk_sourcesystem' (New-StringDef 'sprk_SourceSystem' 'Source System' 'Short code of the source system (same meaning as the sprk_sourcesystem landing column). A code only, never a customer label. Written by the BFF at batch creation.' 50) 'String'
    Add-LocalChoice -Column 'sprk_batchkind' -Schema 'sprk_BatchKind' -Display 'Batch Kind' -Description 'Pre-load (100000000), Main (100000001), Delta (100000002) or Correction (100000003). Written by the BFF at batch creation.' -Labels $BatchKindLabels
    if ($statusOptions) {
        # The column exists (verified in the pre-flight): Add-LocalChoice would refuse the eleventh option, so Baselining is inserted on its own.
        $script:Expect.Add(@{ Table = $Batch; Column = $BatchStatusColumn; Type = 'Picklist' })
        if ($statusDecision -eq 'Skip') { $script:Skipped.Add("$Batch.$BatchStatusColumn"); Write-Host "  skipped  $BatchStatusColumn (exists, choice with $($BatchStatusLabels.Count) options)" -ForegroundColor Yellow }
        else {
            Add-OptionValue -Tally "$Batch.$BatchStatusColumn=$BaseliningValue" -Description "$BaseliningValue '$BaseliningLabel' on $Batch.$BatchStatusColumn" -Body @{
                EntityLogicalName = $Batch; AttributeLogicalName = $BatchStatusColumn; Value = $BaseliningValue; Label = (New-Label $BaseliningLabel); SolutionUniqueName = $SolutionUniqueName
            }
        }
    }
    else {
        Add-LocalChoice -Column $BatchStatusColumn -Schema 'sprk_BatchStatus' -Display 'Batch Status' -Description 'Draft, Staged, Validated, Approved, Loading, Loaded, Verified, Released, Failed, Rolled back (100000000 to 100000009), Baselining (100000010, appended by D-ON-23). Written only by the BFF and the onboarding job; illegal transitions are refused in code.' -Labels $BatchStatusLabels
    }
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

    # D-ON-23: trigger policy, counts and the baseline pass time (no four-eyes column: four-eyes is server config, OnboardingAdminOptions.RequireFourEyes).
    Add-Column 'sprk_triggerpolicyrequest' (New-MemoDef 'sprk_TriggerPolicyRequest' 'Trigger Policy Request' 'The operator''s trigger policy request (a preset name and its parameters, as JSON). Predicates and codes only, never row data (ADR-015). Written only by the BFF (task 048), never with a status move.' 100000) 'Memo'
    Add-Column 'sprk_triggerpolicy' (New-MemoDef 'sprk_TriggerPolicy' 'Trigger Policy' 'The canonical expanded trigger policy (JSON: per table status in, date on or after the cutoff, type in or not in). Predicates only, never row data (ADR-015). Written by the job at validate (task 034).' 100000) 'Memo'
    Add-Column 'sprk_triggerpolicyhash' (New-StringDef 'sprk_TriggerPolicyHash' 'Trigger Policy Hash' 'SHA-256 (hex) of the canonical trigger policy the approval covered. A hash only. Written only by the BFF at approval (task 036c); cleared by a re-map.' 64) 'String'
    Add-Column 'sprk_flaggedrowcount' (New-WholeNumberDef 'sprk_FlaggedRowCount' 'Flagged Row Count' 'Rows the load stamped Don''t Monitor (inactive historical rows). Written by the job at load (tasks 044 and 037).') 'Integer'
    Add-Column 'sprk_baselinedcount' (New-WholeNumberDef 'sprk_BaselinedCount' 'Baselined Count' 'N: rows the baseline pass baselined. Written only by the BFF baseline pass (task 045); cleared when a new pass starts.') 'Integer'
    Add-Column 'sprk_willraisecount' (New-WholeNumberDef 'sprk_WillRaiseCount' 'Will Raise Count' 'M: rows that will raise after release. Written only by the BFF baseline pass (task 045); cleared when a new pass starts.') 'Integer'
    Add-Column 'sprk_baselinepasscompletedon' (New-DateTimeDef 'sprk_BaselinePassCompletedOn' 'Baseline Pass Completed On' 'When the baseline pass finished (explicit DateTimeBehavior UserLocal); empty until it has. Written only by the BFF baseline pass (task 045).') 'DateTime'

    # D-ON-23: who staged, released, rolled back and created the batch. Field-secured lookups to systemuser; the BFF writes them from the authenticated caller.
    foreach ($spec in $PersonLookups) { Add-SecuredPersonLookup $spec }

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

    # --- G. sprk_decisionrecord (task 046) ---------------------------------------------------------------------------------------
    Write-Section "G. $Decision : subject lookups $($DecisionBudgetLookups.Column -join ', ') and a record type row"
    if (-not $IncludeDecisionRecordBudgetLookups) {
        Write-Host '  SKIPPED  section G is off; pass -IncludeDecisionRecordBudgetLookups to run it.' -ForegroundColor Yellow
    }
    else {
        Set-EbEntity $Decision
        foreach ($l in $DecisionBudgetLookups) {
            Add-Lookup -Column $l.Column -SchemaName $l.Schema -RelSchema $l.Relationship -Target $l.Target -Display $l.Display -Description $l.Description `
                -Cascade $DecisionBatchCascade -MenuBehavior 'UseCollectionName'
        }
        $tally = "sprk_recordtype_ref[$($BudgetRevisionRecordType.sprk_recordlogicalname)]"
        if ($recordTypeDecision -eq 'Skip') { $script:Skipped.Add($tally); Write-Host "  skipped  $tally (exists, active)" -ForegroundColor Yellow }
        elseif ($DryRun) { $script:Created.Add($tally); Write-Host "  WOULD CREATE $tally ('$($BudgetRevisionRecordType.sprk_recorddisplayname)')" -ForegroundColor Cyan }
        else {
            Invoke-Dv -Path 'sprk_recordtype_refs' -Method POST -Body $BudgetRevisionRecordType | Out-Null
            $script:Created.Add($tally); Write-Host "  CREATED  $tally ('$($BudgetRevisionRecordType.sprk_recorddisplayname)')" -ForegroundColor Green
        }
    }

    # --- E. column-level auditing of the lookups (owner decision 2026-12-08), after every lookup and its field security exists -----
    Write-Section 'E. Column auditing of the lookups'
    foreach ($l in Get-ActiveAuditedLookups) { Set-LookupAudit $l.Table $l.Column }

    # --- F. sprk_signal (task 041) --------------------------------------------------------------------------------------------------
    Write-Section "F. $Signal : option $BaselinedValue '$BaselinedLabel' on $ResolutionColumn"
    if (-not $IncludeSignalBaselinedValue) {
        Write-Host '  SKIPPED  section F is off; pass -IncludeSignalBaselinedValue to run it.' -ForegroundColor Yellow
    }
    elseif ($baselinedDecision -eq 'Skip') { $script:Skipped.Add("$Signal.$ResolutionColumn=$BaselinedValue"); Write-Host "  skipped  option $BaselinedValue '$BaselinedLabel' (present)" -ForegroundColor Yellow }
    else {
        Add-OptionValue -Tally "$Signal.$ResolutionColumn=$BaselinedValue" -Description "$BaselinedValue '$BaselinedLabel' on $Signal.$ResolutionColumn" -Body @{
            EntityLogicalName = $Signal; AttributeLogicalName = $ResolutionColumn; Value = $BaselinedValue; Label = (New-Label $BaselinedLabel); Description = (New-Label $BaselinedDescription); SolutionUniqueName = $SolutionUniqueName
        }
    }

    # --- Publish -----------------------------------------------------------------------------------------------------------------
    Write-Section 'Publish'
    Publish-Changes

    # --- -VerifyOnly: anything a live run would have created or changed is MISSING (every one listed), and fails the run ---------------
    if ($VerifyOnly -and ($script:Created.Count -gt 0 -or $script:Changed.Count -gt 0)) {
        $missing = @($script:Created) + @($script:Changed)
        throw "VERIFY-ONLY FAILED: $($missing.Count) item(s) are missing or differ from the plan (a live run would create or change them). Import the SpaarkeMaster solution that carries them, or run the create path in DEV first:`n    - $($missing -join "`n    - ")"
    }

    # --- Verify (live runs and -VerifyOnly; read calls only) --------------------------------------------------------------------
    if (-not $DryRun -or $VerifyOnly) {
        Write-Section 'Verify'
        $bad = [System.Collections.Generic.List[string]]::new()
        $settleTries = if ($VerifyOnly) { 1 } else { 12 }   # a live run waits for metadata to settle; a verify-only run reads what is there
        foreach ($x in $script:Expect) {
            $a = $null
            for ($i = 0; $i -lt $settleTries -and -not $a; $i++) { $a = Get-Attr $x.Table $x.Column; if (-not $a) { Start-Sleep -Seconds 5 } }
            if (-not $a) { $bad.Add("$($x.Table).$($x.Column) missing"); continue }
            if ($a.AttributeType -ne $x.Type) { $bad.Add("$($x.Table).$($x.Column) is $($a.AttributeType), expected $($x.Type)"); continue }
            if ($x.Type -eq 'Lookup') {
                $lk = Get-DvOrNull "EntityDefinitions(LogicalName='$($x.Table)')/Attributes(LogicalName='$($x.Column)')/Microsoft.Dynamics.CRM.LookupAttributeMetadata?`$select=Targets"
                if (-not $lk -or $lk.Targets -notcontains $x.Target) { $bad.Add("$($x.Table).$($x.Column) does not target $($x.Target)") }
                $rel = @((Get-DvOrNull "EntityDefinitions(LogicalName='$($x.Table)')/ManyToOneRelationships?`$select=SchemaName,CascadeConfiguration&`$filter=ReferencingAttribute eq '$($x.Column)'").value) | Select-Object -First 1
                if (-not $rel -or [string]$rel.CascadeConfiguration.Delete -ne 'RemoveLink') { $bad.Add("$($x.Table).$($x.Column) delete behaviour is '$($rel.CascadeConfiguration.Delete)', expected RemoveLink") }
                if ($x.Table -eq $Decision -and $x.Column -in @($DecisionBatchLookup) + $DecisionBudgetLookups.Column) {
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
        if ($IncludeDecisionRecordBudgetLookups -and (Get-RecordTypeDecision) -ne 'Skip') { $bad.Add("the sprk_recordtype_ref row of $($BudgetRevisionRecordType.sprk_recordlogicalname) is missing") }
        if ($IncludeSignalBaselinedValue) {
            # Every option read before the write is still there, and the new one is.
            $now = @(Get-LocalOptions $Signal $ResolutionColumn | ForEach-Object { "$($_.Value)=$($_.Label)" })
            foreach ($o in @($resolutionOptions | ForEach-Object { "$($_.Value)=$($_.Label)" }) + "$BaselinedValue=$BaselinedLabel" | Select-Object -Unique) {
                if ($now -notcontains $o) { $bad.Add("$Signal.$ResolutionColumn lacks $o") }
            }
        }
        # D-ON-23 person lookups: secured, with the writer (read/create/update) and reader (read) permission rows.
        foreach ($p in $PersonLookups) {
            $pa = Get-Attr $Batch $p.Column 'LogicalName,IsSecured'
            if (-not $pa -or -not $pa.IsSecured) { $bad.Add("$Batch.$($p.Column) is not IsSecured") }
            foreach ($g in @(@{ Id = $script:WriterId; Name = $WriterProfileName; Write = 4 }, @{ Id = $script:ReaderId; Name = $ReaderProfileName; Write = 0 })) {
                $perm = Get-FieldPermission $g.Id $Batch $p.Column
                if (-not $perm) { $bad.Add("$($g.Name) has no permission row on $Batch.$($p.Column)") }
                elseif ($perm.canread -ne 4 -or $perm.cancreate -ne $g.Write -or $perm.canupdate -ne $g.Write) { $bad.Add("$($g.Name) on $Batch.$($p.Column) is read=$($perm.canread) create=$($perm.cancreate) update=$($perm.canupdate), expected read=4 create=$($g.Write) update=$($g.Write)") }
            }
        }
        # Column auditing of every audited lookup (owner decision 2026-12-08).
        foreach ($l in Get-ActiveAuditedLookups) {
            $la = Get-DvOrNull "EntityDefinitions(LogicalName='$($l.Table)')/Attributes(LogicalName='$($l.Column)')/Microsoft.Dynamics.CRM.LookupAttributeMetadata?`$select=LogicalName,IsAuditEnabled"
            if (-not $la -or $la.IsAuditEnabled.Value -ne $true) { $bad.Add("$($l.Table).$($l.Column) auditing is off") }
        }
        if ($bad.Count -gt 0) { throw "Verification failed:`n    - $($bad -join "`n    - ")" }
        Write-Host '  all columns, options, lookups and field security read back as planned' -ForegroundColor Green
        if ($VerifyOnly) { Write-Host "  VERIFY-ONLY OK: every item exists as planned in $DataverseUrl" -ForegroundColor Green }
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
    $planOnly = $DryRun -and -not $VerifyOnly
    $counts = if ($planOnly) { "WOULD CREATE $($script:Created.Count), WOULD CHANGE $($script:Changed.Count)" } else { "created $($script:Created.Count), changed $($script:Changed.Count)" }
    Write-Host "Summary: $counts, skipped $($script:Skipped.Count)$(if ($VerifyOnly) { ' (verify-only: nothing was written; created / changed are what is MISSING)' })" -ForegroundColor White
    if ($script:Created.Count -eq 0 -and $script:Changed.Count -eq 0 -and $exit -eq 0) { Write-Host 'Nothing to create or change.' -ForegroundColor Green }
    if ($planOnly) { Write-Host "DRY RUN: nothing was written. -Apply writes, after the owner's OK." -ForegroundColor Cyan }
}
exit $exit
