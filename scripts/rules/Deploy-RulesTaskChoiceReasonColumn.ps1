<#
.SYNOPSIS
    Rules Engine R1 task 408b-2 - adds one column to sprk_processingjob: sprk_taskchoicereasons, the reasons people give for leaving out
    Tasks when they record an Action. Field-secured from its create request on. -PlanOnly lists the plan with no connection, -WhatIf is a
    read-only dry run against the environment, -Apply writes, -Verify checks.

.DESCRIPTION
    WRITTEN ONLY IN TASK 408b-2; NEVER RUN BY IT. Only the release coordinator runs this script against an environment, on the owner's go.

    RELEASE ORDER, IN EVERY ENVIRONMENT:
      1. Deploy-RulesPolicyStoreSchema.ps1 -Apply (it creates the writer profile), where it has not run yet.
      2. Deploy-RulesEventSchema.ps1: -Apply -SecureCandidatePayload where sprk_event.sprk_candidatepayload exists, -Apply, then -Verify
         with exit code 0: that column is field-secured and not audited. It holds a reason until the choice is stored.
      3. This script: -Apply, then -Verify with exit code 0.
      4. Only then a server build in which leaving out Tasks is switched on (TaskChoiceDoor.AppliedByTheExecutor).
    The switch is a constant of the build, the same for every environment, so steps 2 and 3 come first in EACH of them. Importing a solution
    can set the settings of a column again, so both -Verify are run after each import too. A server that comes before step 3 accepts no
    list of Tasks to leave out, and stores no reason anywhere else.

    Idempotent and additive: each item is check-then-create, and a second -Apply creates nothing. Nothing is ever deleted, renamed,
    retyped or changed, and no row is written: the column is empty on every existing row.

    The column: multiline text, 50000 characters (TaskChoiceReasons.MaxLength in Services/Rules/Evaluation/TaskChoiceReasons.cs). JSON with,
    for each Task that was left out with a reason, its rule key, its member key, its right and the reason. Written only by the BFF as the
    application, in the same create as the choice itself, and never changed. A list that does not fit is refused, never cut.

    Field security:
      - The column is created field-secured by the create request itself, so there is no moment at which it can be read unsecured.
      - Read, Create and Update are granted to the existing profile 'Spaarke Rules Engine Field Writers', and to no other profile. This
        script adds that one permission. It never creates or changes a profile, its members or any other permission.
      - The profile's only members are the BFF application users (-BffApplicationIds): no person and no team.
      - The column is not shared on single records.
      - The platform's own System Administrator profile holds every secured column; it is matched by its fixed id.
      - IF THE GRANT FAILS THE COLUMN STAYS SECURED, on purpose: do not un-secure it. A re-run grants what is missing.
    All of this is checked before the first write (exit 2 when it is not so) and by -Verify (exit 1).

    Not audited, on purpose: the create request turns auditing of this one column off, so the audit history keeps no copy of a reason when its
    row is deleted. The rest of the table keeps its auditing. -Verify fails when the column is audited, and when the setting cannot be read.

    CONFLICTS (exit 2, nothing further changed): the column exists with another type, not field-secured or audited; a writer profile,
    member, permission or share that is not as above.

    Publish is entity-scoped (PublishXml for sprk_processingjob only). Every -Apply run publishes, also when nothing was created, so a
    first run whose publish did not finish is healed by a re-run.

    ADR-002: no plugin, business rule, calculated column or flow. The column is placed on no form and no view.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Defaults to $env:DATAVERSE_URL, else the dev environment.

.PARAMETER SolutionUniqueName
    Unmanaged solution the column is added to (header MSCRM.SolutionUniqueName). Default SpaarkeMaster, the solution that holds the table.

.PARAMETER BffApplicationIds
    Application (client) ids of the BFF application users: the only members of the writer profile. Default: the two dev ones (the same
    list as Deploy-RulesPolicyStoreSchema.ps1). Pass the environment's own ids anywhere else.

.PARAMETER Apply
    Write: create the column, grant it to the writer profile, publish sprk_processingjob.

.PARAMETER Verify
    Read-only check with a pass / fail exit code; names every gap: the column, its type and length, its field security, its auditing, every
    profile that is granted it, the members of the writer profile, and shares. Run it as a System Administrator of the environment: the
    answer counts only for such an account. The script says so and does not check the account. Cannot be combined with another mode.

.PARAMETER PlanOnly
    Prints the plan and exits 0. Makes NO connection: no token, no request. Cannot be combined with another mode.

.EXAMPLE
    pwsh scripts/rules/Deploy-RulesTaskChoiceReasonColumn.ps1 -PlanOnly
    pwsh scripts/rules/Deploy-RulesTaskChoiceReasonColumn.ps1 -WhatIf
    pwsh scripts/rules/Deploy-RulesTaskChoiceReasonColumn.ps1 -Apply
    pwsh scripts/rules/Deploy-RulesTaskChoiceReasonColumn.ps1 -Verify

.NOTES
    Project: spaarke-rules-engine-r1, task 408b-2. Dataverse helpers: scripts/ebilling/EbillingSchema.psm1 (shared; do not copy them).
    Pattern: the secured columns of Deploy-RulesEventSchema.ps1.
    Needs PowerShell 7 (pwsh). Auth: the operator's own az CLI identity. No secrets.
    Exit codes: 0 = pass / done, 1 = a gap or an error, 2 = escalation (a conflicting existing item).
#>

#Requires -Version 7.0

using module ..\ebilling\EbillingSchema.psm1

[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string]$SolutionUniqueName = 'SpaarkeMaster',
    [string[]]$BffApplicationIds = @('5967251e-171c-46fe-a6c2-ef843c90309d', '1e40baad-e065-4aea-a8d4-4b7ab273458c'),
    [switch]$Apply,
    [switch]$Verify,
    [switch]$PlanOnly
)

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$DryRun = [bool]$WhatIfPreference
$modes = @(@($DryRun, [bool]$Apply, [bool]$Verify, [bool]$PlanOnly) | Where-Object { $_ })
if ($modes.Count -eq 0) { throw 'Choose a mode: -PlanOnly (list, no connection), -WhatIf (read-only dry run), -Apply (write) or -Verify (check).' }
if ($modes.Count -gt 1) { throw '-PlanOnly, -WhatIf, -Apply and -Verify are separate modes: choose one.' }
# `pwsh -File` passes a comma list as ONE string: split it.
$BffApplicationIds = @($BffApplicationIds | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ })
if ($BffApplicationIds.Count -eq 0) { throw '-BffApplicationIds is empty: it names the only members the writer profile may have.' }

# -- Constants ----------------------------------------------------------------------------------------------------------------
$Table = 'sprk_processingjob'
$Column = 'sprk_taskchoicereasons'
$MaxLength = 50000
$Tag = "$Table.$Column"
$FullAccess = 'read=4 create=4 update=4'
# The profile is Deploy-RulesPolicyStoreSchema.ps1's. The System Administrator profile is the platform's own (the same id in every
# environment, system managed, full access to every secured column), so it is matched by id, never by name.
$WriterProfileName = 'Spaarke Rules Engine Field Writers'
$SystemAdminProfileId = '572329c1-a042-4e22-be47-367c6374ea45'

# The plan, with no connection at all. Pure.
function Write-Plan {
    Write-Host "Plan for ${Table} (no connection made)" -ForegroundColor Cyan
    Write-Host "  1. ${Column}: multiline text, max length $MaxLength, field-secured at create, not audited"
    Write-Host "  2. '$WriterProfileName' on ${Tag}: $FullAccess, no other profile. Its only members: the BFF application user(s) $($BffApplicationIds -join ', ')"
    Write-Host "  3. Publish: PublishXml for $Table only, on every -Apply run."
}

# -- Field security (the checks of Deploy-RulesEventSchema.ps1, for this one column) --------------------------------------------

# The writer profile's row and every way it is not exactly as required (one profile; its members exactly the BFF application users).
# A member is named by its id only. Read only.
function Get-WriterProfile {
    $problems = [System.Collections.Generic.List[string]]::new()
    $found = @((Invoke-Dv "fieldsecurityprofiles?`$select=fieldsecurityprofileid,name&`$filter=name eq '$WriterProfileName'").value)
    if ($found.Count -ne 1) {
        $problems.Add("field security profile '$WriterProfileName': $($found.Count) found, expected 1 (Deploy-RulesPolicyStoreSchema.ps1 creates it)")
        return @{ Id = $null; Problems = $problems }
    }
    $id = "$($found[0].fieldsecurityprofileid)"
    $users = @((Invoke-Dv "fieldsecurityprofiles($id)/systemuserprofiles_association?`$select=systemuserid,applicationid").value)
    foreach ($appId in $BffApplicationIds) {
        if (@($users | Where-Object { "$($_.applicationid)".ToLowerInvariant() -eq $appId }).Count -eq 0) { $problems.Add("BFF application $appId is not a member of '$WriterProfileName'") }
    }
    foreach ($u in $users) {
        if ("$($u.applicationid)".ToLowerInvariant() -notin $BffApplicationIds) { $problems.Add("'$WriterProfileName' has member '$($u.systemuserid)', which is not one of the BFF application users") }
    }
    foreach ($t in @((Invoke-Dv "fieldsecurityprofiles($id)/teamprofiles_association?`$select=teamid").value)) {
        $problems.Add("'$WriterProfileName' has team '$($t.teamid)' as a member; only the BFF application users may be members")
    }
    return @{ Id = $id; Problems = $problems }
}

# Whether the writer profile has a permission on the column, and every permission that is not as required. A permission value is 4
# (allowed) or 0 (not allowed). Any access of any other profile is a problem, except the platform's System Administrator profile. Read only.
function Get-ColumnGrantState([string]$WriterId) {
    $problems = [System.Collections.Generic.List[string]]::new()
    $granted = $false
    foreach ($p in @((Invoke-Dv "fieldpermissions?`$select=canread,cancreate,canupdate,_fieldsecurityprofileid_value&`$expand=fieldsecurityprofileid(`$select=name)&`$filter=entityname eq '$Table' and attributelogicalname eq '$Column'").value)) {
        $profileId = "$($p._fieldsecurityprofileid_value)"
        $access = "read=$([int]$p.canread) create=$([int]$p.cancreate) update=$([int]$p.canupdate)"
        if ($WriterId -and $profileId -eq $WriterId) {
            $granted = $true
            if ($access -ne $FullAccess) { $problems.Add("'$WriterProfileName' on $Tag is $access, expected $FullAccess") }
        }
        elseif ($profileId -ne $SystemAdminProfileId -and $access -ne 'read=0 create=0 update=0') {
            $problems.Add("profile '$($p.fieldsecurityprofileid.name)' ($profileId) is granted $Tag ($access); only '$WriterProfileName' may be")
        }
    }
    return @{ Granted = $granted; Problems = $problems }
}

function Get-ColumnState { return Get-Attr $Table $Column 'LogicalName,AttributeType,IsSecured,IsAuditEnabled,MetadataId' }

# Every way the existing column itself is not as required: type, field security, auditing, shares. A share names the column by its
# metadata id (attributeid). Read only; a failed read throws.
function Get-ColumnProblems($Attribute) {
    if ($Attribute.AttributeType -ne 'Memo') { "$Tag is '$($Attribute.AttributeType)', expected Memo" }
    if ($Attribute.IsSecured -ne $true) { "$Tag exists and is not field-secured; it must be secured from the moment it is created" }
    if ($Attribute.IsAuditEnabled.Value -isnot [bool]) { "the audit setting of $Tag could not be read" }
    elseif ($Attribute.IsAuditEnabled.Value) { "$Tag is audited; the audit history would keep a copy of a reason" }
    if (-not $Attribute.MetadataId) { throw "the metadata id of $Tag could not be read, so its shares cannot be checked" }
    $shares = @((Invoke-Dv "principalobjectattributeaccessset?`$select=principalobjectattributeaccessid&`$filter=attributeid eq $($Attribute.MetadataId)").value)
    if ($shares.Count -gt 0) { "$Tag is shared on single records ($($shares.Count) principalobjectattributeaccess row(s)), expected none" }
}

# Before any write: the profile, its members and what already exists must be as required. A missing column or a missing permission of the
# writer profile is what -Apply adds, so neither is a problem here.
function Assert-FieldSecurityReady {
    $writer = Get-WriterProfile
    $problems = @($writer.Problems)
    $attr = Get-ColumnState
    if ($attr) { $problems += @(Get-ColumnProblems $attr) }
    $problems += @((Get-ColumnGrantState $writer.Id).Problems)
    if ($problems.Count -gt 0) { throw [EscalationException]::new("$Tag cannot be set up as required:`n    - $($problems -join "`n    - ")`n    This script never changes a profile, its members, an existing permission, a share or an existing column. Owner decision needed.") }
    $script:WriterId = $writer.Id
}

function Add-ReasonColumn {
    $def = New-MemoDef 'sprk_TaskChoiceReasons' 'Task Choice Reasons' 'JSON written only by the rules engine: the reasons a person gave for leaving out Tasks when recording an Action, one for each Task (rule key, member key, right). Field-secured: read and written only by the BFF as the application, never by hand or by a script (task 408b-2).' $MaxLength
    $def.IsSecured = $true
    $def.IsAuditEnabled = @{ Value = $false; CanBeChanged = $true; ManagedPropertyLogicalName = 'canmodifyauditsettings' }
    Add-Column $Column $def 'Memo'
}

# The column was just created or was there: it must READ as secured before it is granted to anybody.
function Assert-ColumnSecured {
    for ($i = 0; $i -lt 12; $i++) {
        $attr = Get-ColumnState
        if ($attr -and $attr.IsSecured -eq $true) { return }
        Start-Sleep -Seconds 5
    }
    throw [EscalationException]::new("$Tag was created but does not read as field-secured. It was not granted to any profile. No build that uses it may be deployed. Owner decision needed.")
}

# The writer profile's permission. A failure leaves the column secured, on purpose.
function Grant-ReasonColumn {
    $what = "permission of '$WriterProfileName' on $Tag"
    if ((Get-ColumnGrantState $script:WriterId).Granted) { $script:Skipped.Add($what); Write-Host "  skipped  $what (exists, $FullAccess)" -ForegroundColor Yellow; return }
    if ($DryRun) { $script:Created.Add($what); Write-Host "  WOULD GRANT $what ($FullAccess)" -ForegroundColor Cyan; return }
    Assert-ColumnSecured
    for ($attempt = 1; ; $attempt++) {
        try {
            Invoke-Dv -Path 'fieldpermissions' -Method POST -Body @{
                entityname = $Table; attributelogicalname = $Column; canread = 4; cancreate = 4; canupdate = 4
                'fieldsecurityprofileid@odata.bind' = "/fieldsecurityprofiles($($script:WriterId))"
            } | Out-Null
            break
        } catch {
            # The field-permission service sees a new column late: "is NOT secured" (0x8004f508) or "doesn't contain attribute". Retry those only.
            if ($attempt -lt 12 -and $_.Exception.Message -match "0x8004f508|does(n't| not) contain attribute") { Start-Sleep -Seconds 5; continue }
            throw "the grant failed: $($_.Exception.Message). $Tag is left field-secured on purpose: do not un-secure it. Fix the cause and re-run -Apply, which grants what is missing"
        }
    }
    $script:Created.Add($what); Write-Host "  GRANTED  $what ($FullAccess)" -ForegroundColor Green
}

# Every way the environment differs from the plan; empty when it matches. Read only.
function Get-Gaps {
    $gaps = [System.Collections.Generic.List[string]]::new()
    $writer = Get-WriterProfile
    foreach ($p in $writer.Problems) { $gaps.Add($p) }
    $attr = Get-ColumnState
    if (-not $attr) { $gaps.Add("$Tag does not exist"); return , $gaps }
    foreach ($p in @(Get-ColumnProblems $attr)) { $gaps.Add($p) }
    if ($attr.AttributeType -eq 'Memo') {
        $memo = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.MemoAttributeMetadata?`$select=MaxLength" -Retries 2
        if (-not $memo) { $gaps.Add("$Tag length could not be read") }
        elseif ([int]$memo.MaxLength -ne $MaxLength) { $gaps.Add("$Tag has MaxLength $($memo.MaxLength), expected $MaxLength") }
    }
    $grants = Get-ColumnGrantState $writer.Id
    if ($writer.Id -and -not $grants.Granted) { $gaps.Add("'$WriterProfileName' has no permission on $Tag") }
    foreach ($p in $grants.Problems) { $gaps.Add($p) }
    return , $gaps
}

# -- Run ----------------------------------------------------------------------------------------------------------------------
Write-Host ""
Write-Host "Rules Engine R1 task 408b-2 - $Tag" -ForegroundColor Cyan

if ($PlanOnly) {
    Write-Host "Mode: PLAN ONLY (no connection, nothing read or written)"
    Write-Host ""
    Write-Plan
    exit 0
}

$solution = if ($Verify) { 'none' } else { $SolutionUniqueName }
Write-Host ("Environment: {0}   Mode: {1}" -f $EnvironmentUrl, $(if ($Verify) { 'VERIFY (read only)' } elseif ($DryRun) { 'WHATIF (read only, no writes)' } else { "APPLY, solution $solution" }))
Write-Host 'The answer below counts only when the signed-in account is a System Administrator of this environment. This script does not check the account.' -ForegroundColor Yellow
Write-Host ""

try {
    $State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $solution -DryRun:($DryRun -or $Verify) -Entity $Table
    $script:Created = $State.Created
    $script:Skipped = $State.Skipped
    if (-not (Get-DvOrNull "EntityDefinitions(LogicalName='$Table')?`$select=LogicalName" -Retries 4)) { throw "$Table does not exist in $EnvironmentUrl." }

    if ($Verify) {
        $gaps = Get-Gaps
        if ($gaps.Count -gt 0) {
            Write-Host "FAIL. GAPS:" -ForegroundColor Red
            foreach ($g in $gaps) { Write-Host "  $g" -ForegroundColor Red }
            exit 1
        }
        Write-Host "PASS. $Tag and its field security are as specified, as the signed-in account reads them." -ForegroundColor Green
        exit 0
    }

    Assert-FieldSecurityReady
    Write-Host "1. $Tag (multiline text, max length $MaxLength, field-secured at create, not audited)" -ForegroundColor Cyan
    Add-ReasonColumn
    Write-Host "2. Permission of the writer profile" -ForegroundColor Cyan
    Grant-ReasonColumn
    Write-Host "3. Publish" -ForegroundColor Cyan
    if ($DryRun) { Write-Host "  WhatIf: publish skipped" -ForegroundColor Cyan }
    else {
        Invoke-Dv -Path 'PublishXml' -Method POST -Body @{ ParameterXml = "<importexportxml><entities><entity>$Table</entity></entities></importexportxml>" } | Out-Null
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
    if ($Apply) { Write-Host 'Items already created stay (the script is re-runnable).' -ForegroundColor Red }
    exit 1
}

Write-Host ""
Write-Host "================ Summary ================" -ForegroundColor Cyan
Write-Host ("created : {0}  {1}" -f $script:Created.Count, ($script:Created -join ', '))
Write-Host ("skipped : {0}  {1}" -f $script:Skipped.Count, ($script:Skipped -join ', '))
if ($DryRun) { Write-Host "WhatIf run: nothing was written." -ForegroundColor Cyan } else { Write-Host "Next: -Verify must end with exit code 0 before a server build in which leaving out Tasks is switched on is deployed here." -ForegroundColor Cyan }
exit 0
