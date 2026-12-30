<#
.SYNOPSIS
    spaarke-data-onboarding-r1, task 021 (FR-29, NFR-08) - creates the least-privilege "Spaarke Onboarding Migration" security role and
    gives it exactly the privileges of the plan in OnboardingMigrationRole.psm1. No bypass privilege, no Delete, no Share.

.DESCRIPTION
    Idempotent Dataverse Web API script, shaped like scripts/ebilling/Deploy-EbillingBillingAdminRole.ps1: read, compare, then write; a
    second run reports no change and writes nothing.

    DRY RUN BY DEFAULT. With no mode switch it only reads, prints the plan and what -Apply would change, and writes nothing.
      -Apply    creates the role (FIXED id 743346f6-f4ef-4fcc-b6b0-b7185a301e82, root business unit) when absent and adds the missing
                privileges with AddPrivilegesRole; reads every change back, on the root role and on each business-unit copy.
      -Verify   read-only; exit 0 when the role holds exactly the plan (platform defaults aside), exit 1 naming every gap.

    The plan (config/onboarding-migration-role.json; uac-r2 decides every change; every row and reason in projects/spaarke-data-onboarding-r1/notes/migration-role-privileges.md):
      the 7 R1 tables              Create, Read, Write, Append, AppendTo, Assign   Deep
      sprk_importbatch             Create, Read, Write, Append, AppendTo          Deep (no Assign: the job's own rows)
      sprk_processingjob           Create, Read, Write, Append, AppendTo, Assign  Deep (Assign: stage runs owned by the approver team)
      6 _ref tables R1 rows bind   Read, AppendTo                                 Global
      3 mapping tables             Read                                           Global (sprk_recordtype_ref, sprk_fieldmappingprofile,
                                                                                  sprk_fieldmappingrule: a narrower depth leaves rows out)
      workflow                     Read                                           Global (uac-r2 2026-12-29: the job lists the active automations)
      team, businessunit           Read                                           Global
      prvOverrideCreatedOnCreatedBy                                               Global, ONLY with -IncludeCreatedOnOverride -Reason

    Never lowered, never removed: a privilege held deeper than planned, or one outside the plan (other than the platform defaults Dataverse
    adds to every new role), stops -Apply before it writes (exit 2) and is a gap under -Verify. Fix it by hand with the owner.

    The role is NOT added to a solution: it is per environment and time-boxed (FR-29: removed after the customer's final batch is
    Released), not a product component a release should carry.

    Environments: DEV needs nothing extra. Any other environment needs a separate owner OK and -Environment <its host label> in the
    command for -Apply (the guard refuses before any call). Credentials: the operator's own az token (EbillingSchema.psm1 Get-DataverseToken);
    no secret, certificate or Key Vault value is read or stored.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Defaults to $env:DATAVERSE_URL, else DEV.

.PARAMETER Environment
    The host label of a non-DEV EnvironmentUrl (https://contoso.crm.dynamics.com -> contoso). Required for -Apply outside DEV.

.PARAMETER IncludeCreatedOnOverride
    Adds prvOverrideCreatedOnCreatedBy (Global). Requires -Reason (D-ON-12 is open). Record the reason in the notes.

.PARAMETER MigrationClientId
    The migration application user's client id (customer.bicep onboardingJobIdentityClientId). With it, -Verify and the holder report
    flag ANY holder of the role other than that application user; without it, more than one application user holding the role is a gap.

.EXAMPLE
    pwsh scripts/onboarding/Deploy-OnboardingMigrationRole.ps1
    pwsh scripts/onboarding/Deploy-OnboardingMigrationRole.ps1 -Apply     # owner OK first (task 022)
    pwsh scripts/onboarding/Deploy-OnboardingMigrationRole.ps1 -Verify

.NOTES
    Project: spaarke-data-onboarding-r1, task 021. Exit codes: 0 = done / no drift, 1 = error or drift (-Verify), 2 = refusal (a guard or
    a conflicting live state; nothing further was written).
#>

using module ..\ebilling\EbillingSchema.psm1

[CmdletBinding()]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string]$Environment,
    [switch]$Apply,
    [switch]$Verify,
    [switch]$IncludeCreatedOnOverride,
    [string]$Reason,
    [string]$MigrationClientId
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'OnboardingMigrationRole.psm1') -Force

# --- Guards and the plan: refused before any call -----------------------------------------------------------------
try {
    if ($Apply -and $Verify) { throw (New-OnboardingRefusal 'onboarding.args.modes' '-Apply and -Verify are exclusive.') }
    $EnvironmentUrl = Assert-OnboardingEnvironmentGuard -EnvironmentUrl $EnvironmentUrl -Environment $Environment -Writes:$Apply
    $g = [guid]::Empty
    if ($MigrationClientId -and (-not [guid]::TryParse($MigrationClientId, [ref]$g) -or $g -eq [guid]::Empty)) { throw (New-OnboardingRefusal 'onboarding.args.client_id' "-MigrationClientId '$MigrationClientId' is not a GUID.") }
    $Plan = New-OnboardingMigrationRolePlan -IncludeCreatedOnOverride:$IncludeCreatedOnOverride -Reason $Reason
}
catch {
    Write-Host "REFUSED - nothing was read or written: $($_.Exception.Message)" -ForegroundColor Red
    exit 2
}

$C = Get-OnboardingMigrationRoleConstants
$RoleId = $C.RoleId
$RoleName = $C.RoleName
$RoleDescription = 'Spaarke onboarding migration (spaarke-data-onboarding-r1 FR-29): the onboarding job''s application user only. Time-boxed: removed after the customer''s final batch is Released. No bypass, Delete or Share. Never assign it to a person or a team.'
$Mode = if ($Apply) { 'APPLY' } elseif ($Verify) { 'VERIFY (read-only)' } else { 'DRY RUN (read-only, the default)' }
$ReadOnly = -not $Apply

$null = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName 'SpaarkeMaster' -DryRun:$ReadOnly
$Gaps = [System.Collections.Generic.List[string]]::new()
$Changes = [System.Collections.Generic.List[string]]::new()

function Wait-Settled([scriptblock]$Read, [scriptblock]$Test, [int]$Tries = 6, [int]$Seconds = 3) {
    $v = $null
    for ($i = 0; $i -lt $Tries; $i++) { $v = & $Read; if (& $Test $v) { return $v }; Start-Sleep -Seconds $Seconds }
    return $v
}

function Get-RolePrivilegeMap([string]$Id) {
    $m = @{}
    foreach ($p in @((Invoke-Dv "RetrieveRolePrivilegesRole(RoleId=$Id)").RolePrivileges)) { $m[([string]$p.PrivilegeId).ToLower()] = [pscustomobject]@{ Name = [string]$p.PrivilegeName; Depth = [string]$p.Depth } }
    return $m
}

Write-Host ""
Write-Host "spaarke-data-onboarding-r1 task 021 - role '$RoleName' ($RoleId)" -ForegroundColor Cyan
Write-Host "Environment: $EnvironmentUrl   Mode: $Mode"
Write-Host "Plan file: config/onboarding-migration-role.json   sha256 $($C.PlanFileHash)"
if ($IncludeCreatedOnOverride) { Write-Host "prvOverrideCreatedOnCreatedBy requested. Reason: $Reason  (record it in notes/migration-role-privileges.md)" -ForegroundColor Yellow }
Write-Host ""

try {
    # --- 1. Tables and privilege names ------------------------------------------------------------------------------
    Write-Host "1. Tables and privileges ($($Plan.Count) planned)" -ForegroundColor Cyan
    $resolved = [System.Collections.Generic.List[object]]::new()
    $absent = [System.Collections.Generic.List[string]]::new()
    $refused = [System.Collections.Generic.List[string]]::new()   # every row is checked before the run is refused
    foreach ($table in @($Plan | Where-Object { $_.Table } | ForEach-Object { $_.Table } | Select-Object -Unique)) {
        $e = Get-DvOrNull "EntityDefinitions(LogicalName='$table')?`$select=SchemaName,OwnershipType" -Retries 1
        if (-not $e) {
            $absent.Add($table)
            Write-Host ("  {0,-28} ABSENT  (its privileges are planned; task 011 / 012 must create the table before -Apply)" -f $table) -ForegroundColor DarkYellow
            continue
        }
        $suffix = Get-PrivilegeSuffix $table ([string]$e.SchemaName)
        $privs = @((Invoke-Dv "privileges?`$select=name,privilegeid,canbebasic,canbelocal,canbedeep,canbeglobal&`$filter=endswith(name,'$suffix')").value)
        $line = @()
        foreach ($p in @($Plan | Where-Object { $_.Table -eq $table })) {
            $name = "prv$($p.Verb)$suffix"
            $hit = @($privs | Where-Object { $_.name -ceq $name })
            if ($hit.Count -ne 1) { $refused.Add("privilege $name was not found exactly once on $table"); continue }
            if (-not $hit[0].("canbe$($p.Depth.ToLower())")) { $refused.Add("$name cannot be held at $($p.Depth) ($table is $($e.OwnershipType))"); continue }
            $resolved.Add([pscustomobject]@{ Table = $table; Verb = $p.Verb; Depth = $p.Depth; Privilege = $name; PrivilegeId = ([string]$hit[0].privilegeid).ToLower(); Reason = $p.Reason })
            $line += "$($p.Verb)=$($p.Depth)"
        }
        Write-Host ("  {0,-28} {1,-18} {2}" -f $table, $e.OwnershipType, ($line -join ' '))
    }
    if ($refused.Count) { throw [EscalationException]::new("$($refused -join '; '). Nothing was changed.") }
    foreach ($p in @($Plan | Where-Object { -not $_.Table })) {
        $hit = @((Invoke-Dv "privileges?`$select=name,privilegeid,canbeglobal&`$filter=name eq '$($p.Privilege)'").value)
        if ($hit.Count -ne 1 -or -not $hit[0].canbeglobal) { throw [EscalationException]::new("$($p.Privilege) was not found as a Global privilege. Nothing was changed.") }
        $resolved.Add([pscustomobject]@{ Table = $null; Verb = $null; Depth = 'Global'; Privilege = $p.Privilege; PrivilegeId = ([string]$hit[0].privilegeid).ToLower(); Reason = $p.Reason })
        Write-Host ("  {0,-28} Global  ({1})" -f $p.Privilege, $p.Reason)
    }
    # The names are checked again (a bypass, Delete or Share name can only come from a defect above; fail closed).
    Assert-OnboardingMigrationRolePlan -Plan $resolved.ToArray() -AllowCreatedOnOverride:$IncludeCreatedOnOverride
    if ($absent.Count) {
        $Gaps.Add("table(s) absent: $($absent -join ', ')")
        if ($Apply) { throw [EscalationException]::new("$($absent -join ', ') does not exist in ${EnvironmentUrl}: apply task 011 / 012 first. Nothing was changed.") }
    }

    # --- 2. The role ------------------------------------------------------------------------------------------------
    Write-Host ""
    Write-Host "2. Role" -ForegroundColor Cyan
    $roots = @((Invoke-Dv 'businessunits?$select=businessunitid&$filter=_parentbusinessunitid_value eq null').value)
    if ($roots.Count -ne 1) { throw "Expected one root business unit, found $($roots.Count)." }
    $rootBu = ([string]$roots[0].businessunitid).ToLower()
    $byId = Get-DvOrNull "roles($RoleId)?`$select=roleid,name,_businessunitid_value"
    $byName = @((Invoke-Dv "roles?`$select=roleid,_parentrootroleid_value&`$filter=name eq '$RoleName'").value | Where-Object { $_._parentrootroleid_value -eq $_.roleid })
    if ($byName.Count -and ([string]$byName[0].roleid).ToLower() -ne $RoleId) {
        throw [EscalationException]::new("A root role named '$RoleName' exists with id $($byName[0].roleid), not the fixed id ${RoleId}: it was not made by this script. Nothing was changed.")
    }
    if ($byId -and ($byId.name -ne $RoleName -or ([string]$byId._businessunitid_value).ToLower() -ne $rootBu)) {
        throw [EscalationException]::new("Role id $RoleId exists as '$($byId.name)' in business unit $($byId._businessunitid_value) (expected '$RoleName' in the root unit $rootBu). Nothing was changed.")
    }
    $roleExists = [bool]$byId
    if ($roleExists) { Write-Host "  exists in the root business unit $rootBu" -ForegroundColor Yellow }
    elseif ($ReadOnly) {
        $Gaps.Add("role '$RoleName' ($RoleId) does not exist")
        $Changes.Add("create role $RoleName ($RoleId)")
        Write-Host "  WOULD CREATE role '$RoleName' ($RoleId) in the root business unit $rootBu (no solution)" -ForegroundColor Cyan
    } else {
        Invoke-Dv -Path 'roles' -Method POST -Body @{ roleid = $RoleId; name = $RoleName; description = $RoleDescription; 'businessunitid@odata.bind' = "/businessunits($rootBu)" } | Out-Null
        $byId = Wait-Settled { Get-DvOrNull "roles($RoleId)?`$select=roleid" } { param($x) [bool]$x } 12
        if (-not $byId) { throw "Role $RoleName was created but is not readable after 36 s." }
        $roleExists = $true
        $Changes.Add("created role $RoleName ($RoleId)"); Write-Host "  CREATED role '$RoleName' ($RoleId)" -ForegroundColor Green
    }

    # --- 3. Privileges ----------------------------------------------------------------------------------------------
    Write-Host ""
    Write-Host "3. Privileges" -ForegroundColor Cyan
    $held = if ($roleExists) { Get-RolePrivilegeMap $RoleId } else { @{} }
    $cmp = Compare-OnboardingRolePrivileges -Plan $resolved.ToArray() -Held $held
    if ($cmp.Deeper.Count) {
        $msg = "$RoleName holds $(($cmp.Deeper | ForEach-Object { "$($_.Privilege) at $($held[$_.PrivilegeId].Depth) (planned $($_.Depth))" }) -join ', ')"
        if ($Apply) { throw [EscalationException]::new("$msg. This script never lowers a privilege. Nothing further was changed.") } else { $Gaps.Add($msg) }
    }
    if ($cmp.OutOfPlan.Count) {
        $msg = "$RoleName holds privileges outside the plan: $($cmp.OutOfPlan -join ', ')"
        if ($Apply) { throw [EscalationException]::new("$msg. This script removes nothing; take it to the owner. Nothing further was changed.") } else { $Gaps.Add($msg) }
    }
    foreach ($h in $cmp.Held) { Write-Host ("  held     {0,-40} {1}" -f $h.Privilege, $h.Depth) -ForegroundColor Yellow }
    foreach ($a in $cmp.ToAdd) {
        if ($ReadOnly) {
            $Gaps.Add("$RoleName lacks $($a.Privilege) at $($a.Depth)")
            $Changes.Add("+ $($a.Privilege) $($a.Depth)")
            Write-Host ("  WOULD ADD {0,-40} {1,-7} {2}" -f $a.Privilege, $a.Depth, $a.Reason) -ForegroundColor Cyan
        }
    }
    if ($Apply -and $cmp.ToAdd.Count) {
        $toAdd = $cmp.ToAdd
        Invoke-Dv -Path "roles($RoleId)/Microsoft.Dynamics.CRM.AddPrivilegesRole" -Method POST -Body @{ Privileges = @($toAdd | ForEach-Object { @{ Depth = $_.Depth; PrivilegeId = $_.PrivilegeId; BusinessUnitId = $rootBu } }) } | Out-Null
        $after = Wait-Settled { Get-RolePrivilegeMap $RoleId } { param($m) @($toAdd | Where-Object { -not $m.ContainsKey($_.PrivilegeId) -or $m[$_.PrivilegeId].Depth -ne $_.Depth }).Count -eq 0 }
        $miss = @($toAdd | Where-Object { -not $after.ContainsKey($_.PrivilegeId) -or $after[$_.PrivilegeId].Depth -ne $_.Depth })
        if ($miss.Count) { throw "AddPrivilegesRole did not take for: $(($miss | ForEach-Object { "$($_.Privilege) at $($_.Depth)" }) -join ', ')" }
        $re = Compare-OnboardingRolePrivileges -Plan $resolved.ToArray() -Held $after
        if ($re.OutOfPlan.Count -or $re.Deeper.Count) { throw [EscalationException]::new("After the add, '$RoleName' holds more than the plan: $(@($re.OutOfPlan) -join ', '). STOP: investigate before another run.") }
        foreach ($a in $toAdd) { $Changes.Add("+ $($a.Privilege) $($a.Depth)"); Write-Host ("  ADDED    {0,-40} {1}" -f $a.Privilege, $a.Depth) -ForegroundColor Green }
    }

    # --- 4. Business-unit copies and holders ------------------------------------------------------------------------
    if ($roleExists) {
        Write-Host ""
        Write-Host "4. Business-unit copies and holders" -ForegroundColor Cyan
        $copies = @((Invoke-Dv "roles?`$select=roleid,_businessunitid_value&`$filter=_parentrootroleid_value eq $RoleId and roleid ne $RoleId").value)
        $bad = @()
        foreach ($c in $copies) {
            $cid = ([string]$c.roleid).ToLower()
            $read = { Get-RolePrivilegeMap $cid }
            $cm = if ($ReadOnly) { & $read } else { Wait-Settled $read { param($m) @($resolved | Where-Object { -not $m.ContainsKey($_.PrivilegeId) -or $m[$_.PrivilegeId].Depth -ne $_.Depth }).Count -eq 0 } 8 4 }
            $m = @($resolved | Where-Object { -not $cm.ContainsKey($_.PrivilegeId) -or $cm[$_.PrivilegeId].Depth -ne $_.Depth })
            if ($m.Count) { $bad += "$cid (business unit $($c._businessunitid_value)): $($m.Count) missing" }
        }
        if ($bad.Count) { $Gaps.Add("business-unit copies without the plan: $($bad -join '; ')"); Write-Host "  copies without the plan: $($bad -join '; ')" -ForegroundColor DarkYellow }
        else { Write-Host "  business-unit copies ($($copies.Count)) hold the plan" -ForegroundColor Green }
        $teamHolders = @(); $userHolders = @()
        foreach ($rid in @($RoleId) + @($copies | ForEach-Object { ([string]$_.roleid).ToLower() })) {
            $teamHolders += @((Invoke-Dv "roles($rid)/teamroles_association?`$select=name").value | ForEach-Object { $_.name })
            $userHolders += @((Invoke-Dv "roles($rid)/systemuserroles_association?`$select=fullname,applicationid").value | ForEach-Object { [pscustomobject]@{ FullName = [string]$_.fullname; ApplicationId = [string]$_.applicationid } })
        }
        Write-Host "  $($C.OutputNotice)" -ForegroundColor Yellow
        Write-Host "  held by $($userHolders.Count) user(s): $(@($userHolders | ForEach-Object { "$($_.FullName) (applicationid $($_.ApplicationId))" }) -join '; ')"
        # Review round 1 (K): any holder other than the migration application user is a gap (Get-OnboardingRoleHolderGaps, Pester-tested).
        foreach ($hg in @(Get-OnboardingRoleHolderGaps -TeamHolders $teamHolders -UserHolders $userHolders -MigrationClientId $MigrationClientId)) { $Gaps.Add($hg) }
    }
}
catch [EscalationException] {
    Write-Host ""
    Write-Host "REFUSED - nothing further was changed: $($_.Exception.Message)" -ForegroundColor Red
    exit 2
}
catch {
    if (Get-OnboardingRefusalCode $_) { Write-Host ""; Write-Host "REFUSED - nothing further was changed: $($_.Exception.Message)" -ForegroundColor Red; exit 2 }
    Write-Host ""
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "The script is re-runnable (it reads, compares, then writes only what is missing)." -ForegroundColor Red
    exit 1
}

Write-Host ""
Write-Host "================ Summary ================" -ForegroundColor Cyan
if ($Verify) {
    if ($Gaps.Count -eq 0) { Write-Host "VERIFY PASS: '$RoleName' holds exactly the plan." -ForegroundColor Green; exit 0 }
    foreach ($g in $Gaps) { Write-Host "  GAP  $g" -ForegroundColor Red }
    Write-Host "VERIFY FAIL: $($Gaps.Count) gap(s)." -ForegroundColor Red
    exit 1
}
Write-Host ("{0}: {1}" -f $(if ($ReadOnly) { 'would change' } else { 'changed' }), $Changes.Count)
foreach ($c in $Changes) { Write-Host "  $c" }
if ($ReadOnly) {
    # The "lacks" gaps are the WOULD ADD lines above; list only the others.
    Write-Host "-Verify would report $($Gaps.Count) gap(s) now; besides the WOULD lines above:"
    foreach ($g in @($Gaps | Where-Object { $_ -notlike "$RoleName lacks *" })) { Write-Host "  GAP  $g" }
    Write-Host "DRY RUN: nothing was written. -Apply writes (owner OK first)." -ForegroundColor Cyan
}
elseif ($Gaps.Count) {
    foreach ($g in $Gaps) { Write-Host "  GAP  $g" -ForegroundColor Red }
    Write-Host "APPLY FAIL: $($Gaps.Count) gap(s) after the run (re-run -Verify after a few minutes)." -ForegroundColor Red
    exit 1
}
exit 0
