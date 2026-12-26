<#
.SYNOPSIS
    spaarke-data-onboarding-r1, task 036c (owner decision D-ON-24) - creates the read-only "Spaarke Onboarding Approver" security role,
    gives it exactly the privileges of the plan in OnboardingApproverRole.psm1, and adds it to the SpaarkeMaster solution.

.DESCRIPTION
    Idempotent Dataverse Web API script, shaped like Deploy-OnboardingMigrationRole.ps1: read, compare, then write; a second run reports
    no change and writes nothing.

    DRY RUN BY DEFAULT. With no mode switch it only reads, prints the plan and what -Apply would change, and writes nothing.
      -Apply    creates the role (FIXED id 49a3a33f-a5e3-4a5f-8e00-b8d92e5626fa, root business unit) when absent, adds the missing
                privileges with AddPrivilegesRole, then adds the role to SpaarkeMaster (AddSolutionComponent, component type 20 = Role,
                AddRequiredComponents false) when it is not already in it; reads every change back, on the root role and on each
                business-unit copy.
      -Verify   read-only; exit 0 when the role holds exactly the plan (platform defaults aside) and is in SpaarkeMaster, exit 1 naming
                every gap.

    The plan (docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md section 7.6 "Approver-role prerequisites"; owner D-ON-24: the approver
    team owns the import batches and their stage runs, so User depth reaches them through the team; uac-r2 agreed Basic on the Stored
    File and refused Local, 2026-12-09):
      sprk_importbatch     Read   Basic (User)
      sprk_processingjob   Read   Basic
      sprk_storedfile      Read   Basic
    Nothing else: no Create, Write, Append, AppendTo, Assign, Delete or Share on any table, nothing on sprk_decisionrecord, no bypass or
    override privilege. The role is an add-on to the holder's normal Spaarke user role. Assign it to the configured approver team
    (BatchApproverTeamId); teams may hold it, and the holders are reported here for information only.

    Never lowered, never removed: a privilege held deeper than planned, or one outside the plan (other than the platform defaults Dataverse
    adds to every new role), stops -Apply before it writes (exit 2) and is a gap under -Verify. Fix it by hand with the owner.
    The one exception is the opt-in -NarrowFromLocal (with -Apply only): the role's first apply, on DEV on 2026-12-09, held the three Reads
    at Local; with the switch, each of those three privileges held at Local (only those, only at Local) is removed with RemovePrivilegeRole,
    read back as gone, and then added at Basic by the normal add path. A privilege held at Deep or Global, or anything outside the plan,
    still stops -Apply (exit 2) with the switch, before any removal. Re-runnable: a run stopped between a removal and the add is finished
    by running -Apply -NarrowFromLocal again (a removed privilege is simply missing and is added at Basic; the rest narrow as before).

    UNLIKE the migration role this role IS a product component (it ships in SpaarkeMaster). If SpaarkeMaster is a managed solution in the
    environment the release must carry the role: -Apply then refuses to create it (exit 2) and solution membership is left to the release.

    Environments: DEV needs nothing extra. Any other environment needs a separate owner OK and -Environment <its host label> in the
    command for -Apply (the guard refuses before any call). Credentials: the operator's own az token (EbillingSchema.psm1 Get-DataverseToken);
    no secret, certificate or Key Vault value is read or stored.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Defaults to $env:DATAVERSE_URL, else DEV.

.PARAMETER Environment
    The host label of a non-DEV EnvironmentUrl (https://contoso.crm.dynamics.com -> contoso). Required for -Apply outside DEV.

.PARAMETER NarrowFromLocal
    Opt-in, only with -Apply (with -Verify or without -Apply it is refused, exit 2): lowers the planned privileges the role holds at Local
    to Basic (RemovePrivilegeRole, read back, then the normal add at Basic). See the description for what it never touches.

.EXAMPLE
    pwsh scripts/onboarding/Deploy-OnboardingApproverRole.ps1
    pwsh scripts/onboarding/Deploy-OnboardingApproverRole.ps1 -Apply     # owner OK first
    pwsh scripts/onboarding/Deploy-OnboardingApproverRole.ps1 -Apply -NarrowFromLocal   # owner OK first; the role was first applied at Local
    pwsh scripts/onboarding/Deploy-OnboardingApproverRole.ps1 -Verify

.NOTES
    Project: spaarke-data-onboarding-r1, task 036c. Exit codes: 0 = done / no drift, 1 = error or drift (-Verify), 2 = refusal (a guard or
    a conflicting live state; nothing further was written).
#>

using module ..\ebilling\EbillingSchema.psm1

[CmdletBinding()]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string]$Environment,
    [switch]$Apply,
    [switch]$Verify,
    [switch]$NarrowFromLocal
)

$ErrorActionPreference = 'Stop'
# The migration module first (refusals, the environment guard, the privilege comparison, the privilege-name suffix), then this role's.
Import-Module (Join-Path $PSScriptRoot 'OnboardingMigrationRole.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'OnboardingApproverRole.psm1') -Force
# Solution membership is decided through the one shared helper (paged; honours rootcomponentbehavior 0).
. (Join-Path -Path $PSScriptRoot -ChildPath '../common/DataverseSolutionMembership.ps1')

# --- Guards and the plan: refused before any call -----------------------------------------------------------------
try {
    if ($Apply -and $Verify) { throw (New-OnboardingRefusal 'onboarding.args.modes' '-Apply and -Verify are exclusive.') }
    if ($NarrowFromLocal -and -not $Apply) { throw (New-OnboardingRefusal 'onboarding.args.narrow' '-NarrowFromLocal lowers privileges, so it is usable only with -Apply.') }
    $EnvironmentUrl = Assert-OnboardingEnvironmentGuard -EnvironmentUrl $EnvironmentUrl -Environment $Environment -Writes:$Apply
    $Plan = New-OnboardingApproverRolePlan
}
catch {
    Write-Host "REFUSED - nothing was read or written: $($_.Exception.Message)" -ForegroundColor Red
    exit 2
}

$C = Get-OnboardingApproverRoleConstants
$RoleId = $C.RoleId
$RoleName = $C.RoleName
$RoleDescription = $C.RoleDescription
$SolutionUniqueName = $C.SolutionUniqueName
$Mode = if ($Apply) { 'APPLY' } elseif ($Verify) { 'VERIFY (read-only)' } else { 'DRY RUN (read-only, the default)' }
$ReadOnly = -not $Apply

$State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun:$ReadOnly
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

# 'Direct' when the role has its own solutioncomponents row in the solution, else $null (a role is a root component).
function Get-RoleSolutionMembership([string]$SolutionId) {
    $headers = @{ Authorization = "Bearer $(Get-DataverseToken)"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'; Consistency = 'Strong' }
    return Test-DvInSolution -Membership (Get-DvSolutionMembership -Api $State.ApiBase -Headers $headers -SolutionId $SolutionId) -ComponentId $RoleId
}

Write-Host ""
Write-Host "spaarke-data-onboarding-r1 task 036c - role '$RoleName' ($RoleId)" -ForegroundColor Cyan
Write-Host "Environment: $EnvironmentUrl   Mode: $Mode"
Write-Host ""

try {
    # --- 1. Tables and privilege names ------------------------------------------------------------------------------
    Write-Host "1. Tables and privileges ($($Plan.Count) planned)" -ForegroundColor Cyan
    $resolved = [System.Collections.Generic.List[object]]::new()
    $absent = [System.Collections.Generic.List[string]]::new()
    foreach ($table in @($Plan | ForEach-Object { $_.Table } | Select-Object -Unique)) {
        $e = Get-DvOrNull "EntityDefinitions(LogicalName='$table')?`$select=SchemaName,OwnershipType" -Retries 1
        if (-not $e) {
            $absent.Add($table)
            Write-Host ("  {0,-28} ABSENT  (its privilege is planned; the table must exist before -Apply)" -f $table) -ForegroundColor DarkYellow
            continue
        }
        $suffix = Get-PrivilegeSuffix $table ([string]$e.SchemaName)
        $privs = @((Invoke-Dv "privileges?`$select=name,privilegeid,canbebasic,canbelocal,canbedeep,canbeglobal&`$filter=endswith(name,'$suffix')").value)
        $line = @()
        foreach ($p in @($Plan | Where-Object { $_.Table -eq $table })) {
            $name = "prv$($p.Verb)$suffix"
            $hit = @($privs | Where-Object { $_.name -ceq $name })
            if ($hit.Count -ne 1) { throw [EscalationException]::new("Privilege $name was not found exactly once on $table. Nothing was changed.") }
            if (-not $hit[0].("canbe$($p.Depth.ToLower())")) { throw [EscalationException]::new("$name cannot be held at $($p.Depth) ($table is $($e.OwnershipType)). Nothing was changed.") }
            $resolved.Add([pscustomobject]@{ Table = $table; Verb = $p.Verb; Depth = $p.Depth; Privilege = $name; PrivilegeId = ([string]$hit[0].privilegeid).ToLower(); Reason = $p.Reason })
            $line += "$($p.Verb)=$($p.Depth)"
        }
        Write-Host ("  {0,-28} {1,-18} {2}" -f $table, $e.OwnershipType, ($line -join ' '))
    }
    # The names are checked again (a Create, Write, Delete, bypass or override name can only come from a defect above; fail closed).
    Assert-OnboardingApproverRolePlan -Plan $resolved.ToArray()
    if ($absent.Count) {
        $Gaps.Add("table(s) absent: $($absent -join ', ')")
        if ($Apply) { throw [EscalationException]::new("$($absent -join ', ') does not exist in ${EnvironmentUrl}: apply the onboarding schema (and the Stored File change) first. Nothing was changed.") }
    }

    # --- 2. The role ------------------------------------------------------------------------------------------------
    Write-Host ""
    Write-Host "2. Role" -ForegroundColor Cyan
    $solution = @((Invoke-Dv "solutions?`$select=solutionid,ismanaged&`$filter=uniquename eq '$SolutionUniqueName'").value)
    if ($solution.Count -ne 1) { throw "Solution '$SolutionUniqueName' is missing. Nothing was changed." }
    $managed = [bool]$solution[0].ismanaged
    if ($managed) { Write-Host "  $SolutionUniqueName is managed: role creation and solution membership are left to the release" -ForegroundColor Yellow }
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
        Write-Host "  WOULD CREATE role '$RoleName' ($RoleId) in the root business unit $rootBu" -ForegroundColor Cyan
    } elseif ($managed) {
        throw [EscalationException]::new("Role '$RoleName' is missing, and $SolutionUniqueName is managed: import a release that carries the role. Nothing was changed.")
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
    # The opt-in narrowing: only the plan's privileges held at Local. Everything else held deeper is still refused below.
    $narrow = if ($NarrowFromLocal) { @(Select-OnboardingApproverNarrowing -Plan $resolved.ToArray() -Held $held) } else { @() }
    $deeperRest = @($cmp.Deeper | Where-Object { $narrow -notcontains $_ })
    if ($deeperRest.Count) {
        $msg = "$RoleName holds $(($deeperRest | ForEach-Object { "$($_.Privilege) at $($held[$_.PrivilegeId].Depth) (planned $($_.Depth))" }) -join ', ')"
        $hint = if ($NarrowFromLocal) { ' other than a planned one held at Local' } else { ' (-Apply -NarrowFromLocal lowers a planned one held at Local)' }
        if ($Apply) { throw [EscalationException]::new("$msg. This script never lowers a privilege$hint. Nothing further was changed.") } else { $Gaps.Add($msg) }
    }
    if ($cmp.OutOfPlan.Count) {
        $msg = "$RoleName holds privileges outside the plan: $($cmp.OutOfPlan -join ', ')"
        if ($Apply) { throw [EscalationException]::new("$msg. This script removes nothing; take it to the owner. Nothing further was changed.") } else { $Gaps.Add($msg) }
    }
    # Every refusal is behind us: the narrowing is the first write. One privilege per RemovePrivilegeRole call (its parameter is the
    # privilege entity reference, not a bare id), each read back as gone and nothing else changed, then the add path below re-adds at Basic.
    foreach ($n in $narrow) {
        $before = $held
        Invoke-Dv -Path "roles($RoleId)/Microsoft.Dynamics.CRM.RemovePrivilegeRole" -Method POST -Body @{
            Privilege = @{ '@odata.type' = 'Microsoft.Dynamics.CRM.privilege'; privilegeid = $n.PrivilegeId }
        } | Out-Null
        $held = Wait-Settled { Get-RolePrivilegeMap $RoleId } { param($m) -not $m.ContainsKey($n.PrivilegeId) }
        if ($held.ContainsKey($n.PrivilegeId)) { throw "RemovePrivilegeRole on '$RoleName' did not take: $($n.Privilege) still reads as held." }
        $diff = @($before.Keys | Where-Object { $_ -ne $n.PrivilegeId -and (-not $held.ContainsKey($_) -or $held[$_].Depth -ne $before[$_].Depth) })
        if ($diff.Count) { throw [EscalationException]::new("After removing $($n.Privilege), '$RoleName' differs beyond it ($($diff.Count) changed). STOP: investigate before another run.") }
        $Changes.Add("- $($n.Privilege) Local (narrowing; re-added at $($n.Depth) below)"); Write-Host ("  REMOVED  {0,-40} Local (re-added at {1} below)" -f $n.Privilege, $n.Depth) -ForegroundColor Green
    }
    if ($narrow.Count) { $cmp = Compare-OnboardingRolePrivileges -Plan $resolved.ToArray() -Held $held }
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

    # --- 4. Solution membership (a product component: it ships in SpaarkeMaster) ----------------------------------------
    Write-Host ""
    Write-Host "4. Solution $SolutionUniqueName" -ForegroundColor Cyan
    if ($managed) {
        Write-Host "  skipped  solution membership ($SolutionUniqueName is managed; the release carries the role)" -ForegroundColor Yellow
    } elseif (-not $roleExists) {
        # The "role does not exist" gap above already covers -Verify; only the change is listed.
        $Changes.Add("add role to $SolutionUniqueName")
        Write-Host "  WOULD ADD the role to solution $SolutionUniqueName once it exists" -ForegroundColor Cyan
    } else {
        $inSolution = Get-RoleSolutionMembership $solution[0].solutionid
        if ($inSolution) {
            Write-Host "  role is in solution $SolutionUniqueName" -ForegroundColor Yellow
        } elseif ($ReadOnly) {
            $Gaps.Add("role '$RoleName' is not in solution $SolutionUniqueName")
            $Changes.Add("add role to $SolutionUniqueName")
            Write-Host "  WOULD ADD the role to solution $SolutionUniqueName" -ForegroundColor Cyan
        } else {
            Invoke-Dv -Path 'AddSolutionComponent' -Method POST -Body (New-OnboardingApproverSolutionComponentBody) | Out-Null
            $now = Wait-Settled { Get-RoleSolutionMembership $solution[0].solutionid } { param($x) [bool]$x }
            if (-not $now) { throw "AddSolutionComponent did not take: role $RoleName is not in solution $SolutionUniqueName on read-back." }
            $Changes.Add("added role to $SolutionUniqueName"); Write-Host "  ADDED    role to solution $SolutionUniqueName" -ForegroundColor Green
        }
    }

    # --- 5. Business-unit copies and holders ------------------------------------------------------------------------
    if ($roleExists) {
        Write-Host ""
        Write-Host "5. Business-unit copies and holders" -ForegroundColor Cyan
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
        # Holders are informational only: teams MAY hold this role (the approver team does), so none is a gap.
        $teamHolders = @(); $userHolders = @()
        foreach ($rid in @($RoleId) + @($copies | ForEach-Object { ([string]$_.roleid).ToLower() })) {
            $teamHolders += @((Invoke-Dv "roles($rid)/teamroles_association?`$select=name").value | ForEach-Object { $_.name })
            $userHolders += @((Invoke-Dv "roles($rid)/systemuserroles_association?`$select=fullname").value | ForEach-Object { [string]$_.fullname })
        }
        Write-Host "  held by $($teamHolders.Count) team(s): $(@($teamHolders) -join '; ')  (information only)"
        Write-Host "  held by $($userHolders.Count) user(s): $(@($userHolders) -join '; ')  (information only)"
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
    if ($Gaps.Count -eq 0) { Write-Host "VERIFY PASS: '$RoleName' holds exactly the plan and is in $SolutionUniqueName." -ForegroundColor Green; exit 0 }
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
