<#
.SYNOPSIS
    eBilling R1 task 120 (D-76, D-108, D-185 / #2285) - creates the "Spaarke Billing Administrator" role and removes Read on
    sprk_ruleset from Spaarke Core User and Spaarke Basic User, so that only billing roles read rule sets.

.DESCRIPTION
    Idempotent Dataverse Web API script (dev only in R1), shaped like Deploy-EbillingRolePrivileges.ps1: every step is read,
    compare, then write; a second run reports no change and writes nothing.

    Why. A billing admin is whoever holds Write on sprk_ruleset (BillingAdminAuthorization, D-76; any depth, D-108). No role
    granted it, so only System Administrators passed the billing-admin routes. Owner decision D-185 (#2285, via ontology-r1):
    only billing roles may read rule sets, so Core and Basic User lose the Read on sprk_ruleset that D-90 gave them.

    What it does (the role is edited in the ROOT business unit; Dataverse carries it to the per-business-unit copies, which the
    script checks):
      1. "Spaarke Billing Administrator" exists with the FIXED role id 810926e0-a97c-44ea-9891-e80dadef73f0 (the id of
         src/dataverse/solutions/SpaarkeMaster/Roles/Spaarke Billing Administrator.xml), in the root business unit and in the
         SpaarkeMaster solution. Created when absent (AddPrivilegesRole re-injects the platform defaults every Spaarke role
         carries: the plugin-metadata reads and the SharePoint four).
      2. It holds Read at Deep, and Create / Write / Append / AppendTo at Basic (User), on sprk_ruleset, sprk_Policy and
         sprk_PolicyVersion, added with AddPrivilegesRole. Read is Deep, not Global (owner EB-D-162, 2026-10-27): with task 089 a
         Secure record's rule set and record rules are owned in the Secure Record business unit, and Global Read reaches it under
         every layout; Deep stops at the admin's business-unit subtree once UAC design section 5.2 makes Secure a sibling. The BFF
         reads these tables app-only (D-173), so no route depends on the depth. A Read still held at Global (the task 120
         depth) is lowered: RemovePrivilegeRole, then AddPrivilegesRole at Deep, each read back. That is the one lowering
         this script makes. Basic, not Global (uac-r2 review of the task 120 pre-notice): the
         BFF uses Create / Write only as markers at any depth (D-108) and writes these tables app-only (D-173), so Global
         would only let a billing admin create or edit any rule set or policy natively, bypassing RuleSetService's
         invariants (ADR-002). Any other privilege held deeper than that stops a plain run (exit 2; it is never lowered).
         Never Delete, Assign or Share. On the Procedure tables exactly (task 121, D-76, after uac-r2 task 191; uac-r2
         agreement e876f5b6ff, clarified ca894866e3): Create, Read and Write on sprk_procedure and Read on
         sprk_procedureversion at Global, which the BFF's record-level checks ask of the caller (the Procedure's rule-set
         routes, the 089e override removal and preview, the 084 record routes); and Read on sprk_procedureassignment at Deep
         (task 084f, owner EB-D-220 2026-11-12, uac-r2 agreed). A Procedure or Procedure Version Read held at Deep (089e,
         084f) is raised to Global by AddPrivilegesRole and read back. Anything else on the three tables stops the run (exit 2).
         On the rate card tables exactly (ISS-084, uac-r2 ruling 2026-12-22): Create at Basic on sprk_ratecard, sprk_ratecardrate
         and sprk_timekeeper, the markers the rate card routes ask for. No Write: at Basic it reaches imported rows owned by the
         administrator's default team, so a card could be published past the checks. Anything else on them stops the run (exit 2).
      P. Placement pre-check (task 121, uac-r2 condition 6, option A; uac-r2 e0d6279d0a), before anything is written: no role a
         flagged-external systemuser holds - directly, through a team or through its business unit's default team, whatever the
         role's source - is the Billing Administrator or Core User, or holds any privilege on the three Procedure tables or on
         sprk_storedfile. A failure, or a read that fails, stops a plain run (exit 2, nothing written) and is a gap under -Verify.
      4b. Spaarke Core User (task 121, O-6; uac-r2 condition 1). Its O-6 Read is NOT in the role source (a SpaarkeMaster release
         import would carry it everywhere); this script is the only thing that applies it. Run this script after EVERY SpaarkeMaster
         release import (an import of the Core User role from source can reset it); -Verify reports the Read missing as drift. Read at Global on sprk_procedure and sprk_procedureversion,
         added with AddPrivilegesRole and read back (exactly those two change). Any other privilege of the role on the three
         Procedure tables or on sprk_storedfile stops the run (exit 2; uac-r2 conditions 3 and 4). Outside dev, a plain run needs -FlaggedUserPlacementConfirmed: the operator has
         confirmed placement with unified-access-control-r2 (uac-r2 condition 6). Step P may also ask for the same switch, in dev
         too. Outside dev, without it the run stops before reading anything (exit 2).
      3. Spaarke Core User and Spaarke Basic User: prvReadsprk_ruleset is removed with RemovePrivilegeRole, one call per
         root role. That is the ONLY removal this script makes. If either role holds any OTHER privilege on sprk_ruleset, or
         holds the Read at a depth other than Deep (the depth the role source showed), the run stops before writing (exit 2).
      No ReplacePrivilegesRole. No sprk_Policy / sprk_PolicyVersion privilege of an existing role is touched (ontology-r1 owns
      those, #2298); the script prints them for Core, Basic and Console User so a live #2298 change is visible.

    ASSIGNMENT (uac-r2 K-1). The role is assigned to USERS DIRECTLY, never to a team: flagged-external systemusers hold the
    roles of their business unit's default team. This script assigns the role to nobody; who gets it is the owner's decision.
    -Verify fails when any team holds it.

    Modes:
      -WhatIf   reads everything, prints the plan and what -Verify would report; writes nothing.
      (plain)   applies the plan; reads every change back (root role and per-business-unit copies). A team holding the role is printed and exits 1, as -Verify does (089e K6).
      -Verify   read-only; exit 0 when the state above holds, exit 1 naming every gap (drift).

    No publish is needed (privileges are not a published customization). The role source in
    src/dataverse/solutions/SpaarkeMaster/Roles is kept in step by hand (projects/ebilling-r1/notes/120-billing-admin-role.md);
    RuleSetRolePrivilegeGuardTests pins it.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Defaults to $env:DATAVERSE_URL, else the dev environment.

.PARAMETER SolutionUniqueName
    The solution the role belongs to (created under its header; added with AddSolutionComponent when missing).

.PARAMETER Verify
    Read-only drift check. Exit 0 = the state holds, 1 = drift (each gap is listed).

.PARAMETER FlaggedUserPlacementConfirmed
    Required for a plain run on any environment but dev, and wherever step P asks for it (also pass it with -Verify there): the operator
    has confirmed flagged-external user placement with unified-access-control-r2 (task 121, uac-r2 condition 6).

.EXAMPLE
    pwsh scripts/ebilling/Deploy-EbillingBillingAdminRole.ps1 -WhatIf
    pwsh scripts/ebilling/Deploy-EbillingBillingAdminRole.ps1
    pwsh scripts/ebilling/Deploy-EbillingBillingAdminRole.ps1 -Verify

.NOTES
    Project: ebilling-r1, tasks 120 and 121. Dataverse helpers: EbillingSchema.psm1; solution membership: scripts/common/DataverseSolutionMembership.ps1.
    The grants (role id, name, description, depths, Procedure, rate card and O-6 grants, the D-185 strip, the placement tables, the platform
    defaults) are read from config/billing-admin-role-grants.json; a missing, unparsable or incomplete file stops the run (exit 1)
    before anything is read from Dataverse. BillingAdminRoleGrantsFileGuardTests pins the file to the role source.
    Exit codes: 0 = done / no drift, 1 = error or drift (-Verify), 2 = escalation (a refused guard; nothing further changed).
#>

using module .\EbillingSchema.psm1

[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string]$SolutionUniqueName = 'SpaarkeMaster',
    [switch]$Verify,
    # Task 121, uac-r2 condition 6: required for a plain run anywhere but dev (see .DESCRIPTION).
    [switch]$FlaggedUserPlacementConfirmed
)

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$ReadOnly = [bool]$WhatIfPreference -or $Verify
if (-not $ReadOnly -and $EnvironmentUrl -ne 'https://spaarkedev1.crm.dynamics.com' -and -not $FlaggedUserPlacementConfirmed) {
    Write-Host "ESCALATION - STOPPED, nothing was changed: outside dev a plain run needs -FlaggedUserPlacementConfirmed: confirm flagged-external user placement with unified-access-control-r2 first (uac-r2 condition 6)." -ForegroundColor Red
    exit 2
}
if ($WhatIfPreference -and $EnvironmentUrl -ne 'https://spaarkedev1.crm.dynamics.com' -and -not $FlaggedUserPlacementConfirmed) {
    Write-Host "NOTE: outside dev, the real run also needs -FlaggedUserPlacementConfirmed (uac-r2 condition 6); without it the run stops before writing." -ForegroundColor Yellow
}
. (Join-Path $PSScriptRoot '..' 'common' 'DataverseSolutionMembership.ps1')

$Rank = @{ Basic = 0; Local = 1; Deep = 2; Global = 3 }
$Verbs = 'Create', 'Read', 'Write', 'Delete', 'Append', 'AppendTo', 'Assign', 'Share'
$PolicyWatchRoles = 'Spaarke Core User', 'Spaarke Basic User', 'Spaarke Console User'
$DepthNames = @{ 1 = 'Basic'; 2 = 'Local'; 4 = 'Deep'; 8 = 'Global' }

# The grants are data: config/billing-admin-role-grants.json is their one source (this script, the ArchTests that pin the role
# source, and provisioning read it). Fails closed (exit 1, nothing read from Dataverse) when the file is missing, unparsable or
# lacks a field.
$GrantsFile = Join-Path $PSScriptRoot '..' '..' 'config' 'billing-admin-role-grants.json'
# One required field of the grants file (a missing, null, blank or empty value throws).
function Get-GrantsValue($Object, [string]$Name) {
    $v = if ($null -ne $Object -and $Object.PSObject.Properties[$Name]) { $Object.$Name } else { $null }
    if ($null -eq $v -or ($v -is [string] -and -not $v.Trim()) -or ($v -is [array] -and $v.Count -eq 0)) { throw "required field '$Name' is missing or empty" }
    return $v
}
# { table, verb, depth } rows of the grants file as the { Table, Verb, Depth } objects the steps below use.
function Get-GrantsRows($Rows, [string]$Where) {
    return @(foreach ($r in @($Rows)) {
            $t = [string](Get-GrantsValue $r 'table'); $v = [string](Get-GrantsValue $r 'verb'); $d = [string](Get-GrantsValue $r 'depth')
            if ($Verbs -cnotcontains $v) { throw "$Where has verb '$v', not one of $($Verbs -join ', ')" }
            if (@($Rank.Keys) -cnotcontains $d) { throw "$Where has depth '$d', not one of Basic, Local, Deep, Global" }
            [pscustomobject]@{ Table = $t; Verb = $v; Depth = $d }
        })
}
# { Table, Verb, Depth } rows as "Read Global on sprk_procedure, ..." for the step headings and messages (built from the file, never typed).
function Format-GrantsRows($Rows) {
    return (@($Rows) | ForEach-Object { "$($_.Verb) $($_.Depth) on $($_.Table)" }) -join ', '
}
try {
    if (-not (Test-Path -LiteralPath $GrantsFile -PathType Leaf)) { throw "the file does not exist" }
    $Grants = Get-Content -LiteralPath $GrantsFile -Raw | ConvertFrom-Json -ErrorAction Stop
    $role = Get-GrantsValue $Grants 'role'
    $RoleId = ([string](Get-GrantsValue $role 'id')).ToLower()
    $parsedRoleId = [guid]::Empty
    if (-not [guid]::TryParse($RoleId, [ref]$parsedRoleId)) { throw "role.id '$RoleId' is not a GUID" }
    $RoleName = [string](Get-GrantsValue $role 'name')
    $RoleDescription = [string](Get-GrantsValue $role 'description')
    # logical name -> schema name as the live privilege names spell it (BillingAdminAuthorization).
    $AdminTables = [ordered]@{}
    foreach ($t in @(Get-GrantsValue $Grants 'adminTables')) { $AdminTables[[string](Get-GrantsValue $t 'logicalName')] = [string](Get-GrantsValue $t 'schemaName') }
    # The depth of each verb, the same on all three tables (uac-r2: the markers are held at Basic; owner EB-D-162: Read is Deep, not Global).
    $AdminVerbs = @()
    $AdminDepth = @{}
    foreach ($a in @(Get-GrantsValue $Grants 'adminVerbs')) {
        $v = [string](Get-GrantsValue $a 'verb'); $d = [string](Get-GrantsValue $a 'depth')
        if ($Verbs -cnotcontains $v) { throw "adminVerbs has verb '$v', not one of $($Verbs -join ', ')" }
        if (@($Rank.Keys) -cnotcontains $d) { throw "adminVerbs has depth '$d', not one of Basic, Local, Deep, Global" }
        $AdminVerbs += $v; $AdminDepth[$v] = $d
    }
    # Task 121 (uac-r2 e876f5b6ff, clarified ca894866e3). The Billing Administrator's grants on the Procedure tables (the whole list) ...
    $AdminProcedureGrants = Get-GrantsRows (Get-GrantsValue $Grants 'procedureGrants') 'procedureGrants'
    # ISS-084 (uac-r2 ruling 2026-12-22): its grants on the rate card tables (the whole list) and those tables' logical name -> schema name.
    $rateCardRows = Get-GrantsValue $Grants 'rateCardGrants'
    $AdminRateCardGrants = Get-GrantsRows $rateCardRows 'rateCardGrants'
    $RateCardTables = [ordered]@{}
    foreach ($r in @($rateCardRows)) { $RateCardTables[[string](Get-GrantsValue $r 'table')] = [string](Get-GrantsValue $r 'schemaName') }
    # ... and Spaarke Core User's (O-6): applied per environment by this script, never by the role source.
    $coreUserSection = Get-GrantsValue $Grants 'coreUser'
    $CoreUserName = [string](Get-GrantsValue $coreUserSection 'roleName')
    $CoreProcedureGrants = Get-GrantsRows (Get-GrantsValue $coreUserSection 'grants') 'coreUser.grants'
    $strip = Get-GrantsValue $Grants 'ruleSetReadStrip'
    $StripRoles = @(foreach ($s in @(Get-GrantsValue $strip 'roles')) { [string]$s })
    $StripPrivilegeName = [string](Get-GrantsValue $strip 'privilegeName')
    $StripSourceDepth = [string](Get-GrantsValue $strip 'sourceDepth')   # the depth the role source showed before task 120
    $placementRows = @(Get-GrantsValue $Grants 'placementCheckTables')
    $ProcedureTables = @(foreach ($p in $placementRows) { if ((Get-GrantsValue $p 'kind') -ceq 'procedure') { [string](Get-GrantsValue $p 'logicalName') } })
    $storedFileRows = @(foreach ($p in $placementRows) { if ((Get-GrantsValue $p 'kind') -ceq 'storedFile') { [string](Get-GrantsValue $p 'logicalName') } })
    if ($ProcedureTables.Count -eq 0) { throw "placementCheckTables names no 'procedure' table" }
    if ($storedFileRows.Count -ne 1) { throw "placementCheckTables must name exactly one 'storedFile' table, names $($storedFileRows.Count)" }
    if ($ProcedureTables.Count + 1 -ne $placementRows.Count) { throw "placementCheckTables has a row whose kind is neither 'procedure' nor 'storedFile'" }
    $StoredFileTable = $storedFileRows[0]
    $PlatformDefaults = @(foreach ($p in @(Get-GrantsValue $Grants 'platformDefaults')) { [string]$p })
    # The grants as text, for the step headings and the refusal messages (so they cannot drift from the file).
    $AdminVerbsText = ($AdminVerbs | ForEach-Object { "$_ $($AdminDepth[$_])" }) -join ' / '
    $AdminNeverVerbsText = ($Verbs | Where-Object { $AdminVerbs -notcontains $_ }) -join ' / '
    $AdminProcedureGrantsText = Format-GrantsRows $AdminProcedureGrants
    $AdminRateCardGrantsText = Format-GrantsRows $AdminRateCardGrants
    $CoreProcedureGrantsText = Format-GrantsRows $CoreProcedureGrants
}
catch {
    Write-Host "ERROR: cannot read the grants file $GrantsFile ($($_.Exception.Message)). Nothing was read or changed." -ForegroundColor Red
    exit 1
}

$State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun:$ReadOnly
$script:Changed = $State.Changed
$script:Skipped = $State.Skipped
$Gaps = [System.Collections.Generic.List[string]]::new()
# 089e K6: a team holding the role is a gap a plain (apply) run cannot fix and must not pass over: it prints it and exits 1, as -Verify does.
$TeamHolderGaps = [System.Collections.Generic.List[string]]::new()
$CopyGaps = [System.Collections.Generic.List[string]]::new()   # Core User business-unit copies still without the O-6 Reads after the wait

# ---------------------------------------------------------------------------------------------------------------
# Helpers
# ---------------------------------------------------------------------------------------------------------------

function Get-TableInfo([string]$Table) {
    $e = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')?`$select=SchemaName,OwnershipType" -Retries 2
    if (-not $e) { throw "$Table does not exist in $EnvironmentUrl." }
    return [pscustomobject]@{ Table = $Table; Schema = [string]$e.SchemaName; Ownership = [string]$e.OwnershipType }
}

# verb -> privilege (name, id, can be Basic / Deep / Global) of one table.
function Get-TablePrivileges($info) {
    $r = Invoke-Dv "privileges?`$select=name,privilegeid,canbebasic,canbedeep,canbeglobal&`$filter=endswith(name,'$($info.Schema)')"
    $map = [ordered]@{}
    foreach ($v in $Verbs) {
        $p = @($r.value | Where-Object { $_.name -ceq "prv$v$($info.Schema)" })
        if ($p.Count -eq 1) { $map[$v] = [pscustomobject]@{ Verb = $v; Name = [string]$p[0].name; Id = ([string]$p[0].privilegeid).ToLower(); Basic = [bool]$p[0].canbebasic; Deep = [bool]$p[0].canbedeep; Global = [bool]$p[0].canbeglobal } }
    }
    return $map
}

function Get-RootBusinessUnitId {
    $r = @((Invoke-Dv 'businessunits?$select=businessunitid&$filter=_parentbusinessunitid_value eq null').value)
    if ($r.Count -ne 1) { throw "Expected one root business unit, found $($r.Count)." }
    return ([string]$r[0].businessunitid).ToLower()
}

# The root role of a name (the copy whose parent root role is itself).
function Get-RootRole([string]$Name) {
    $n = $Name -replace "'", "''"
    $r = Invoke-Dv "roles?`$select=roleid,name,_businessunitid_value,_parentrootroleid_value&`$filter=name eq '$n'"
    $root = @($r.value | Where-Object { $_._parentrootroleid_value -eq $_.roleid })
    if ($root.Count -gt 1) { throw "More than one root role is named '$Name'." }
    if ($root.Count -eq 0) { return $null }
    return [pscustomobject]@{ Id = ([string]$root[0].roleid).ToLower(); Name = $Name; BusinessUnitId = ([string]$root[0]._businessunitid_value).ToLower() }
}

# privilege id (lower case) -> { Name, Depth } for a role.
function Get-RolePrivilegeMap([string]$Id) {
    $r = Invoke-Dv "RetrieveRolePrivilegesRole(RoleId=$Id)"
    $m = @{}
    foreach ($p in @($r.RolePrivileges)) { $m[([string]$p.PrivilegeId).ToLower()] = [pscustomobject]@{ Name = [string]$p.PrivilegeName; Depth = [string]$p.Depth } }
    return $m
}

function Get-RoleCopies([string]$RootId) {
    return @((Invoke-Dv "roles?`$select=roleid,_businessunitid_value&`$filter=_parentrootroleid_value eq $RootId and roleid ne $RootId").value)
}

# Re-read until the test passes (role edits settle after a few seconds), at most $Tries times.
function Wait-Settled([scriptblock]$Read, [scriptblock]$Test, [int]$Tries = 6, [int]$Seconds = 3) {
    $v = $null
    for ($i = 0; $i -lt $Tries; $i++) {
        $v = & $Read
        if (& $Test $v) { return $v }
        Start-Sleep -Seconds $Seconds
    }
    return $v
}

function Get-DvAll([string]$Path) {
    $rows = [System.Collections.Generic.List[object]]::new()
    $next = $Path
    while ($next) {
        $page = Invoke-Dv -Path $next
        foreach ($v in @($page.value)) { $rows.Add($v) }
        $next = $page.'@odata.nextLink'
    }
    return @($rows)
}

# Task 121, uac-r2 condition 6 (option A, e0d6279d0a): every role a flagged-external systemuser holds - directly, through a team it is a
# member of, or through its business unit's default team, whatever the role's source - must be neither of the two roles this script
# grants Procedure privileges to, and must hold nothing on the four tables. Ported from Deploy-EbillingProcedureSchema.ps1
# Test-ExternalRolePrivileges. Fails closed: a read that fails is a problem. Prints counts and role names only.
function Test-FlaggedUserPlacement([string[]]$Tables, [string[]]$GrantedRoleNames, [bool]$Confirmed) {
    $problems = [System.Collections.Generic.List[string]]::new()
    $pattern = '^prv(Create|Read|Write|Delete|Append|AppendTo|Assign|Share)(' + (($Tables | ForEach-Object { [regex]::Escape($_) }) -join '|') + ')$'
    # Two cases the user walk cannot see are problems unless the operator confirmed placement by hand (-FlaggedUserPlacementConfirmed),
    # in dev too: no flagged user at all (the walk proves nothing), and an Entra group team (types 2, 3) that holds a granted role or a
    # privilege on the tables.
    $unconfirmed = { param($text) if ($Confirmed) { Write-Host "  WARNING (confirmed by -FlaggedUserPlacementConfirmed): $text" -ForegroundColor DarkYellow } else { $problems.Add("$text; check placement by hand, then re-run with -FlaggedUserPlacementConfirmed") } }
    try {
        foreach ($gt in (Get-DvAll "teams?`$select=teamid,name&`$filter=teamtype eq 2 or teamtype eq 3")) {
            foreach ($r in (Get-DvAll "teams($($gt.teamid))/teamroles_association?`$select=roleid,name")) {
                $gHeld = @(Get-DvAll "roles($($r.roleid))/roleprivileges_association?`$select=name" | Where-Object { $_.name -match $pattern })
                if ($GrantedRoleNames -contains $r.name -or $gHeld.Count) { & $unconfirmed "an Entra group team holds role '$($r.name)', which grants or would get Procedure privileges" }
            }
        }
        $users = @(Get-DvAll "systemusers?`$select=systemuserid,_businessunitid_value&`$filter=sprk_isexternal eq true")
        if ($users.Count -eq 0) { & $unconfirmed "no systemuser is flagged external, so the walk below proves nothing" }
        $roles = @{}       # roleid -> name
        $teamRoles = @{}   # teamid -> roles
        $defaultTeams = @{}
        foreach ($u in $users) {
            $uid = $u.systemuserid
            foreach ($r in (Get-DvAll "systemusers($uid)/systemuserroles_association?`$select=roleid,name")) { $roles[$r.roleid] = $r.name }
            $teams = @{}
            foreach ($t in (Get-DvAll "systemusers($uid)/teammembership_association?`$select=teamid")) { $teams[$t.teamid] = $true }
            $bu = $u._businessunitid_value
            if ($bu) {
                if (-not $defaultTeams.ContainsKey($bu)) { $defaultTeams[$bu] = @(Get-DvAll "teams?`$select=teamid&`$filter=isdefault eq true and _businessunitid_value eq $bu") }
                foreach ($t in $defaultTeams[$bu]) { $teams[$t.teamid] = $true }
            }
            foreach ($tid in $teams.Keys) {
                if (-not $teamRoles.ContainsKey($tid)) { $teamRoles[$tid] = @(Get-DvAll "teams($tid)/teamroles_association?`$select=roleid,name") }
                foreach ($r in $teamRoles[$tid]) { $roles[$r.roleid] = $r.name }
            }
        }
        Write-Host "  flagged-external users: $($users.Count); roles they hold (direct, team or default team): $($roles.Count)"
        foreach ($id in $roles.Keys) {
            $name = $roles[$id]
            if ($GrantedRoleNames -contains $name) { $problems.Add("a flagged-external user holds '$name', which this script grants Procedure privileges to") }
            $held = @(Get-DvAll "roles($id)/roleprivileges_association?`$select=name" | Where-Object { $_.name -match $pattern } | ForEach-Object { $_.name })
            if ($held.Count) { $problems.Add("role '$name', held by a flagged-external user, holds $($held -join ', ')") }
            Write-Host ("  {0,-8} {1}" -f $(if ($GrantedRoleNames -contains $name -or $held.Count) { 'FAIL' } else { 'OK' }), $name) -ForegroundColor $(if ($GrantedRoleNames -contains $name -or $held.Count) { 'Red' } else { 'Green' })
        }
    }
    catch {
        $problems.Add("could not read the flagged-external users' roles ($($_.Exception.Message)); the placement check did not run, so nothing is written")
    }
    return $problems
}

function Format-Held($map, [object[]]$privs) {
    $held = foreach ($p in $privs) { if ($map.ContainsKey($p.Id)) { "$($p.Verb)=$($map[$p.Id].Depth)" } }
    if ($held) { return ($held -join ' ') } else { return '(none)' }
}

# ---------------------------------------------------------------------------------------------------------------
# Run
# ---------------------------------------------------------------------------------------------------------------

Write-Host ""
Write-Host "eBilling tasks 120 and 121 - Spaarke Billing Administrator; D-185: only billing roles read rule sets; O-6: Core User reads Procedures" -ForegroundColor Cyan
Write-Host ("Environment: {0}   Mode: {1}" -f $EnvironmentUrl, $(if ($Verify) { 'VERIFY (read-only)' } elseif ($ReadOnly) { 'WHATIF (no writes)' } else { 'APPLY' }))
Write-Host ""

try {
    # --- 0. Tables and privileges ------------------------------------------------------------------------------------
    Write-Host "0. Tables" -ForegroundColor Cyan
    $privs = @{}
    foreach ($t in @($AdminTables.Keys) + $ProcedureTables + @($RateCardTables.Keys)) {
        $info = Get-TableInfo $t
        if ($AdminTables.Contains($t) -and $info.Schema -cne $AdminTables[$t]) {
            throw [EscalationException]::new("$t has schema name '$($info.Schema)', not '$($AdminTables[$t])' (the casing BillingAdminAuthorization asks for). Nothing was changed.")
        }
        if ($RateCardTables.Contains($t) -and $info.Schema -cne $RateCardTables[$t]) {
            throw [EscalationException]::new("$t has schema name '$($info.Schema)', not '$($RateCardTables[$t])' (the casing RateCardImportEndpoints asks for). Nothing was changed.")
        }
        $privs[$t] = Get-TablePrivileges $info
        Write-Host ("  {0,-26} {1,-10} {2} privileges" -f $t, $info.Ownership, $privs[$t].Count)
    }
    foreach ($t in $AdminTables.Keys) {
        foreach ($v in $Verbs) { if (-not $privs[$t].Contains($v)) { throw "Privilege prv$v$($AdminTables[$t]) not found." } }
        foreach ($v in $AdminVerbs) { if (-not $privs[$t][$v].($AdminDepth[$v])) { throw [EscalationException]::new("$($privs[$t][$v].Name) cannot be held at $($AdminDepth[$v]). Nothing was changed.") } }
    }
    $wanted = @(foreach ($t in $AdminTables.Keys) { foreach ($v in $AdminVerbs) { $p = $privs[$t][$v]; [pscustomobject]@{ Name = $p.Name; Id = $p.Id; Depth = $AdminDepth[$v] } } })
    # The Procedure grants ($AdminProcedureGrants): task 121 (D-76; uac-r2 e876f5b6ff) Create, Read and Write on sprk_procedure and Read on
    # sprk_procedureversion at Global, which the BFF's record-level checks ask of the caller (RequireWriteOnTheRuleSetsProcedure,
    # RequireReadOnTheRuleSetsProcedure, the 089e override removal and preview, the 084 routes); and task 084f's Read at Deep on
    # sprk_procedureassignment (EB-D-220), kept by 121 (uac-r2 ca894866e3). A Read held at Deep by 089e / 084f is raised to Global.
    $procedureAllowedIds = @()
    foreach ($g in $AdminProcedureGrants) {
        $p = $privs[$g.Table][$g.Verb]
        if (-not $p) { throw "Privilege prv$($g.Verb)$($g.Table) not found." }
        if (-not $p.($g.Depth)) { throw [EscalationException]::new("$($p.Name) cannot be held at $($g.Depth). Nothing was changed.") }
        $wanted += [pscustomobject]@{ Name = $p.Name; Id = $p.Id; Depth = $g.Depth }
        $procedureAllowedIds += $p.Id
    }
    # The rate card grants ($AdminRateCardGrants; ISS-084): the markers the rate card routes ask for, and nothing else on those tables.
    $rateCardAllowedIds = @()
    foreach ($g in $AdminRateCardGrants) {
        $p = $privs[$g.Table][$g.Verb]
        if (-not $p) { throw "Privilege prv$($g.Verb)$($RateCardTables[$g.Table]) not found." }
        if (-not $p.($g.Depth)) { throw [EscalationException]::new("$($p.Name) cannot be held at $($g.Depth). Nothing was changed.") }
        $wanted += [pscustomobject]@{ Name = $p.Name; Id = $p.Id; Depth = $g.Depth }
        $rateCardAllowedIds += $p.Id
    }
    # Task 121 (O-6; uac-r2 condition 1): Spaarke Core User reads Procedures and Procedure Versions at Global.
    $coreWanted = @(foreach ($g in $CoreProcedureGrants) {
            $p = $privs[$g.Table][$g.Verb]
            if (-not $p) { throw "Privilege prv$($g.Verb)$($g.Table) not found." }
            if (-not $p.($g.Depth)) { throw [EscalationException]::new("$($p.Name) cannot be held at $($g.Depth). Nothing was changed.") }
            [pscustomobject]@{ Name = $p.Name; Id = $p.Id; Depth = $g.Depth }
        })
    $storedFile = Get-TableInfo $StoredFileTable
    $storedFilePrivs = @((Get-TablePrivileges $storedFile).Values)
    $coreForbidden = @(foreach ($t in $ProcedureTables) { $privs[$t].Values | Where-Object { @($coreWanted.Id) -notcontains $_.Id } }) + $storedFilePrivs
    $forbiddenForAdmin = @(foreach ($t in $AdminTables.Keys) { foreach ($v in $Verbs) { if ($AdminVerbs -notcontains $v) { $privs[$t][$v] } } }) +
    @(foreach ($t in $ProcedureTables) { $privs[$t].Values | Where-Object { $procedureAllowedIds -notcontains $_.Id } }) +
    @(foreach ($t in $RateCardTables.Keys) { $privs[$t].Values | Where-Object { $rateCardAllowedIds -notcontains $_.Id } })
    $ruleSetPrivs = @($privs['sprk_ruleset'].Values)
    $stripPriv = $privs['sprk_ruleset']['Read']
    $rootBu = Get-RootBusinessUnitId
    $solution = @((Invoke-Dv "solutions?`$select=solutionid,ismanaged&`$filter=uniquename eq '$SolutionUniqueName'").value)
    if ($solution.Count -ne 1) { throw "Solution '$SolutionUniqueName' is missing. Nothing was changed." }
    # A stamp imports SpaarkeMaster managed (H6): the release carries the Billing Administrator role and its membership, so the script
    # never creates the role or edits membership there; it still runs step P, the privilege steps and step 4b (the only source of the
    # O-6 Read), which is why it is run after every release import.
    $managed = [bool]$solution[0].ismanaged
    if ($managed) { Write-Host "  $SolutionUniqueName is managed: role creation and solution membership are left to the release" -ForegroundColor Yellow }

    # --- P. Placement pre-check (task 121, uac-r2 condition 6, option A) ----------------------------------------------
    Write-Host ""
    Write-Host "P. Flagged-external users' roles hold neither granted role and nothing on the Procedure tables or the Stored File" -ForegroundColor Cyan
    $placement = Test-FlaggedUserPlacement -Tables ($ProcedureTables + $StoredFileTable) -GrantedRoleNames @($RoleName, $CoreUserName) -Confirmed ([bool]$FlaggedUserPlacementConfirmed)
    foreach ($p in $placement) { $Gaps.Add("placement: $p"); Write-Host "  GAP  $p" -ForegroundColor Red }
    if ($placement.Count -and -not $ReadOnly) {
        throw [EscalationException]::new("The placement pre-check failed ($($placement.Count) problem(s), listed above). STOP: nothing was written (uac-r2 condition 6).")
    }
    if (-not $placement.Count) { Write-Host "  placement pre-check passed" -ForegroundColor Green }
    # Core User holds nothing else on the Procedure tables or the Stored File: checked here, before anything is written, and again in 4b.
    $core = Get-RootRole $CoreUserName
    if (-not $core) { throw [EscalationException]::new("Role '$CoreUserName' was not found as a single root role in $EnvironmentUrl. Nothing was changed.") }
    $corePre = Get-RolePrivilegeMap $core.Id
    $corePreBad = @($coreForbidden | Where-Object { $corePre.ContainsKey($_.Id) })
    if ($corePreBad.Count -and -not $ReadOnly) {
        throw [EscalationException]::new("$CoreUserName holds $(($corePreBad | ForEach-Object { "$($_.Name) ($($corePre[$_.Id].Depth))" }) -join ', ') on the Procedure tables or the Stored File, beyond the O-6 Reads (uac-r2 conditions 3, 4). STOP: nothing was written.")
    }

    # --- 1. The role -------------------------------------------------------------------------------------------------
    Write-Host ""
    Write-Host "1. Role $RoleName ($RoleId)" -ForegroundColor Cyan
    $byId = Get-DvOrNull "roles($RoleId)?`$select=roleid,name,description,_businessunitid_value,_parentrootroleid_value"
    $byName = Get-RootRole $RoleName
    if ($byName -and $byName.Id -ne $RoleId) {
        throw [EscalationException]::new("A role named '$RoleName' exists with id $($byName.Id), not the fixed id $RoleId of the role source. STOP: it was not made by this script. Nothing was changed.")
    }
    if ($byId -and ($byId.name -ne $RoleName -or ([string]$byId._businessunitid_value).ToLower() -ne $rootBu)) {
        throw [EscalationException]::new("Role id $RoleId exists as '$($byId.name)' in business unit $($byId._businessunitid_value) (expected '$RoleName' in the root business unit $rootBu). Nothing was changed.")
    }
    $roleExists = [bool]$byId
    if ($roleExists) {
        $script:Skipped.Add("role $RoleName"); Write-Host "  skipped  role exists in the root business unit" -ForegroundColor Yellow
        Write-Host "  description: $($byId.description)"
    } else {
        $Gaps.Add("role '$RoleName' ($RoleId) does not exist")
        if ($managed -and -not $ReadOnly) {
            throw [EscalationException]::new("Role '$RoleName' is missing, and $SolutionUniqueName is managed: import a release that carries the role. Nothing further was changed.")
        }
        if ($managed) {
            Write-Host "  MISSING  role '$RoleName': $SolutionUniqueName is managed, so a release must carry it (a plain run stops here)" -ForegroundColor Red
        } elseif ($ReadOnly) {
            $script:Changed.Add("create role $RoleName ($RoleId)")
            Write-Host "  WOULD CREATE role '$RoleName' with id $RoleId in the root business unit $rootBu, in solution $SolutionUniqueName" -ForegroundColor Cyan
            Write-Host "               description: $RoleDescription" -ForegroundColor Cyan
        } else {
            $body = @{ roleid = $RoleId; name = $RoleName; description = $RoleDescription; 'businessunitid@odata.bind' = "/businessunits($rootBu)" }
            Invoke-Dv -Path 'roles' -Method POST -Body $body -ExtraHeaders $State.SolutionHeader | Out-Null
            $byId = Wait-Settled { Get-DvOrNull "roles($RoleId)?`$select=roleid,name,_businessunitid_value" } { param($x) [bool]$x } 12
            if (-not $byId) { throw "Role $RoleName was created but is not readable after 36 s." }
            $roleExists = $true
            $script:Changed.Add("created role $RoleName ($RoleId)"); Write-Host "  CREATED  role '$RoleName' ($RoleId)" -ForegroundColor Green
        }
    }

    # --- 2. Solution membership ----------------------------------------------------------------------------------------
    if ($managed) {
        Write-Host "  skipped  solution membership ($SolutionUniqueName is managed; the release carries the role)" -ForegroundColor Yellow
    } elseif ($roleExists) {
        # Strongly consistent reads: attribute metadata (IsSecured) is cached per server, and a plain read soon after a change can
        # come back stale (a secured column reported as unsecured). The header is ignored on data requests.
        $headers = @{ Authorization = "Bearer $(Get-DataverseToken)"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'; Consistency = 'Strong' }
        $inSolution = Test-DvInSolution -Membership (Get-DvSolutionMembership -Api $State.ApiBase -Headers $headers -SolutionId $solution[0].solutionid) -ComponentId $RoleId
        if ($inSolution) {
            $script:Skipped.Add("role in $SolutionUniqueName"); Write-Host "  skipped  role is in solution $SolutionUniqueName" -ForegroundColor Yellow
        } elseif ($ReadOnly) {
            $Gaps.Add("role '$RoleName' is not in solution $SolutionUniqueName")
            $script:Changed.Add("add role to $SolutionUniqueName"); Write-Host "  WOULD ADD the role to solution $SolutionUniqueName" -ForegroundColor Cyan
        } else {
            Invoke-Dv -Path 'AddSolutionComponent' -Method POST -Body @{ ComponentId = $RoleId; ComponentType = 20; SolutionUniqueName = $SolutionUniqueName; AddRequiredComponents = $false } | Out-Null
            $script:Changed.Add("added role to $SolutionUniqueName"); Write-Host "  ADDED    role to solution $SolutionUniqueName" -ForegroundColor Green
        }
    } else {
        Write-Host "  WhatIf: the role is created under the $SolutionUniqueName solution header" -ForegroundColor Cyan
    }

    # --- 3. The role's privileges --------------------------------------------------------------------------------------
    Write-Host ""
    Write-Host "3. $RoleName privileges ($AdminVerbsText on $(@($AdminTables.Keys) -join ', '); $AdminProcedureGrantsText; $AdminRateCardGrantsText)" -ForegroundColor Cyan
    $have = if ($roleExists) { Get-RolePrivilegeMap $RoleId } else { @{} }
    $forbidden = @($forbiddenForAdmin | Where-Object { $have.ContainsKey($_.Id) })
    if ($forbidden.Count) {
        $msg = "$RoleName holds $(($forbidden | ForEach-Object { "$($_.Name) ($($have[$_.Id].Depth))" }) -join ', '): no $AdminNeverVerbsText on $(@($AdminTables.Keys) -join ', '), and on the Procedure tables only $AdminProcedureGrantsText (D-76, uac-r2 081, 084f, 121), and on the rate card tables only $AdminRateCardGrantsText (ISS-084)."
        if ($Verify) { $Gaps.Add($msg) } else { throw [EscalationException]::new("$msg STOP: this script removes nothing from the role. Nothing further was changed.") }
    }
    # The one lowering (owner EB-D-162): a Read still held at Global, the task 120 depth, goes to Deep. RemovePrivilegeRole first,
    # so the AddPrivilegesRole below adds it at Deep; nothing else of the role is touched, and the removal is read back.
    # (A Read wanted at Global, task 121's Procedure Reads, is never "lowered".)
    $lowerReads = @($wanted | Where-Object { $_.Name -clike 'prvRead*' -and $_.Depth -ne 'Global' -and $have.ContainsKey($_.Id) -and $have[$_.Id].Depth -eq 'Global' })
    foreach ($l in $lowerReads) {
        $Gaps.Add("$RoleName holds $($l.Name) at Global (wanted $($l.Depth), EB-D-162)")
        if ($ReadOnly) { $script:Changed.Add("$RoleName $($l.Name) Global -> $($l.Depth)"); Write-Host ("  WOULD LOWER {0,-28} Global -> {1}" -f $l.Name, $l.Depth) -ForegroundColor Cyan; continue }
        $before = $have
        Invoke-Dv -Path "roles($RoleId)/Microsoft.Dynamics.CRM.RemovePrivilegeRole" -Method POST -Body @{
            Privilege = @{ '@odata.type' = 'Microsoft.Dynamics.CRM.privilege'; privilegeid = $l.Id }
        } | Out-Null
        $have = Wait-Settled { Get-RolePrivilegeMap $RoleId } { param($m) -not $m.ContainsKey($l.Id) }
        if ($have.ContainsKey($l.Id)) { throw "RemovePrivilegeRole on '$RoleName' did not take: $($l.Name) still reads as held." }
        $diff = @($before.Keys | Where-Object { $_ -ne $l.Id -and (-not $have.ContainsKey($_) -or $have[$_].Depth -ne $before[$_].Depth) })
        if ($diff.Count) { throw [EscalationException]::new("After removing $($l.Name), '$RoleName' differs beyond it ($($diff.Count) changed). STOP: investigate before another run.") }
        $script:Changed.Add("$RoleName - $($l.Name) Global"); Write-Host ("  REMOVED  {0,-30} Global (re-added at {1} below)" -f $l.Name, $l.Depth) -ForegroundColor Green
    }
    # Held deeper than wanted otherwise: an over-grant this script never lowers (uac-r2: Global Create / Write bypasses RuleSetService).
    $deeper = @($wanted | Where-Object { $lowerReads -notcontains $_ -and $have.ContainsKey($_.Id) -and $Rank[$have[$_.Id].Depth] -gt $Rank[$_.Depth] })
    if ($deeper.Count) {
        $msg = "$RoleName holds $(($deeper | ForEach-Object { "$($_.Name) at $($have[$_.Id].Depth) (wanted $($_.Depth))" }) -join ', ')."
        if ($Verify) { $Gaps.Add($msg) } else { throw [EscalationException]::new("$msg STOP: this script never lowers a privilege. Nothing further was changed.") }
    }
    $toAdd = @($wanted | Where-Object { -not $have.ContainsKey($_.Id) -or $Rank[$have[$_.Id].Depth] -lt $Rank[$_.Depth] })
    foreach ($w in $wanted) {
        if ($toAdd -contains $w -or $deeper -contains $w -or ($ReadOnly -and $lowerReads -contains $w)) { continue }
        $script:Skipped.Add("$RoleName $($w.Name)"); Write-Host ("  skipped  {0,-30} (held at {1})" -f $w.Name, $w.Depth) -ForegroundColor Yellow
    }
    foreach ($a in $toAdd) {
        $Gaps.Add("$RoleName lacks $($a.Name) at $($a.Depth)$(if ($have.ContainsKey($a.Id)) { " (held at $($have[$a.Id].Depth))" })")
        if ($ReadOnly) { $script:Changed.Add("$RoleName + $($a.Name) $($a.Depth)"); Write-Host ("  WOULD ADD {0,-30} {1}" -f $a.Name, $a.Depth) -ForegroundColor Cyan }
    }
    $allowed = @($wanted.Id) + @($forbiddenForAdmin.Id)
    $extras = @($have.Keys | Where-Object { $allowed -notcontains $_ -and $PlatformDefaults -notcontains $have[$_].Name } | ForEach-Object { "$($have[$_].Name) ($($have[$_].Depth))" } | Sort-Object)
    if ($extras.Count) {
        $Gaps.Add("$RoleName holds privileges outside its set (not removed by this script; take them to the owner): $($extras -join ', ')")
        Write-Host "  WARNING  holds privileges outside its set: $($extras -join ', ')" -ForegroundColor DarkYellow
    }
    if ($toAdd.Count -gt 0 -and -not $ReadOnly) {
        $body = @{ Privileges = @($toAdd | ForEach-Object { @{ Depth = $_.Depth; PrivilegeId = $_.Id; BusinessUnitId = $rootBu } }) }
        Invoke-Dv -Path "roles($RoleId)/Microsoft.Dynamics.CRM.AddPrivilegesRole" -Method POST -Body $body | Out-Null
        $after = Wait-Settled { Get-RolePrivilegeMap $RoleId } { param($m) @($toAdd | Where-Object { -not $m.ContainsKey($_.Id) -or $m[$_.Id].Depth -ne $_.Depth }).Count -eq 0 }
        $miss = @($toAdd | Where-Object { -not $after.ContainsKey($_.Id) -or $after[$_.Id].Depth -ne $_.Depth })
        if ($miss.Count) { throw "AddPrivilegesRole on '$RoleName' did not take for: $(($miss | ForEach-Object { "$($_.Name) at $($_.Depth)" }) -join ', ')" }
        foreach ($a in $toAdd) { $script:Changed.Add("$RoleName + $($a.Name) $($a.Depth)"); Write-Host ("  ADDED    {0,-30} {1}" -f $a.Name, $a.Depth) -ForegroundColor Green }
        $have = $after
    }
    if ($roleExists -or -not $ReadOnly) {
        foreach ($t in @($AdminTables.Keys) + $ProcedureTables + @($RateCardTables.Keys)) { Write-Host ("    {0,-26} {1}" -f $t, (Format-Held $have @($privs[$t].Values))) }
        $copies = Get-RoleCopies $RoleId
        $bad = @()
        foreach ($c in $copies) {
            $cid = ([string]$c.roleid).ToLower()
            $read = { Get-RolePrivilegeMap $cid }   # dynamic scope: $cid is read when Wait-Settled runs it
            $cm = if ($ReadOnly) { & $read } else { Wait-Settled $read { param($m) @($wanted | Where-Object { -not $m.ContainsKey($_.Id) -or $m[$_.Id].Depth -ne $_.Depth }).Count -eq 0 } 8 4 }
            $m = @($wanted | Where-Object { -not $cm.ContainsKey($_.Id) -or $cm[$_.Id].Depth -ne $_.Depth })
            if ($m.Count) { $bad += "$cid (business unit $($c._businessunitid_value)): $($m.Count) missing" }
        }
        if ($bad.Count) { $Gaps.Add("$RoleName business-unit copies without the set: $($bad -join "; ")"); if (-not $ReadOnly) { $CopyGaps.Add("$RoleName business-unit copies without the set: $($bad -join "; ")") }; Write-Host "  WARNING: business-unit copies without the set: $($bad -join '; ')" -ForegroundColor DarkYellow }
        else { Write-Host "  business-unit copies ($($copies.Count)) hold the set" -ForegroundColor Green }

        # uac-r2 K-1: users only, never a team. 089e fix round 2 (F2): the holders of the root role AND of every business-unit copy, both
        # associations for each (a team or a user holds the copy in its own unit, so the root role's holders alone miss them).
        $teams = [System.Collections.Generic.List[object]]::new()
        $users = [System.Collections.Generic.List[object]]::new()
        foreach ($holderRoleId in @($RoleId) + @($copies | ForEach-Object { ([string]$_.roleid).ToLower() })) {
            foreach ($tm in @((Invoke-Dv "roles($holderRoleId)/teamroles_association?`$select=name").value)) { $teams.Add([pscustomobject]@{ name = $tm.name; RoleId = $holderRoleId }) }
            foreach ($u in @((Invoke-Dv "roles($holderRoleId)/systemuserroles_association?`$select=fullname").value)) { $users.Add([pscustomobject]@{ fullname = $u.fullname; RoleId = $holderRoleId }) }
        }
        Write-Host "  held by $($users.Count) user(s) directly, $($teams.Count) team(s), across the root role and $($copies.Count) business-unit copies"
        if ($teams.Count) {
            $teamGap = "$RoleName is held by team(s) $(($teams | ForEach-Object { "$($_.name) (role copy $($_.RoleId))" }) -join ', '): assign it to users directly, never to a team (uac-r2 K-1)"
            $Gaps.Add($teamGap); $TeamHolderGaps.Add($teamGap)
        }
    }

    # --- 4. Core and Basic User lose Read on sprk_ruleset ------------------------------------------------------------
    foreach ($stripRoleName in $StripRoles) {
        Write-Host ""
        Write-Host "4. $stripRoleName - $StripPrivilegeName" -ForegroundColor Cyan
        $role = Get-RootRole $stripRoleName
        if (-not $role) { throw [EscalationException]::new("Role '$stripRoleName' was not found as a single root role in $EnvironmentUrl. Nothing was changed.") }
        if ($role.BusinessUnitId -ne $rootBu) { throw [EscalationException]::new("Root role '$stripRoleName' is not in the root business unit. Nothing was changed.") }
        $before = Get-RolePrivilegeMap $role.Id
        Write-Host "  root role $($role.Id), $($before.Count) privileges; sprk_ruleset: $(Format-Held $before $ruleSetPrivs)"
        $heldRuleSet = @($ruleSetPrivs | Where-Object { $before.ContainsKey($_.Id) })
        $unexpected = @($heldRuleSet | Where-Object { $_.Id -ne $stripPriv.Id -or $before[$_.Id].Depth -ne $StripSourceDepth })
        if ($unexpected.Count) {
            $msg = "$stripRoleName holds $(($unexpected | ForEach-Object { "$($_.Name) ($($before[$_.Id].Depth))" }) -join ', ') on sprk_ruleset; the role source showed only $StripPrivilegeName ($StripSourceDepth)."
            if ($Verify) { $Gaps.Add($msg) } else { throw [EscalationException]::new("$msg STOP and report (task 120 escalation): nothing further was changed.") }
        }
        if (-not $before.ContainsKey($stripPriv.Id)) {
            $script:Skipped.Add("$stripRoleName $StripPrivilegeName absent"); Write-Host "  skipped  $StripPrivilegeName already absent" -ForegroundColor Yellow
        } else {
            $Gaps.Add("$stripRoleName still holds $StripPrivilegeName ($($before[$stripPriv.Id].Depth)) (D-185)")
            if ($ReadOnly) {
                $script:Changed.Add("$stripRoleName - $StripPrivilegeName"); Write-Host "  WOULD REMOVE $StripPrivilegeName ($($before[$stripPriv.Id].Depth)) from the root role (RemovePrivilegeRole)" -ForegroundColor Cyan
            } else {
                Invoke-Dv -Path "roles($($role.Id))/Microsoft.Dynamics.CRM.RemovePrivilegeRole" -Method POST -Body @{
                    Privilege = @{ '@odata.type' = 'Microsoft.Dynamics.CRM.privilege'; privilegeid = $stripPriv.Id }
                } | Out-Null
                $after = Wait-Settled { Get-RolePrivilegeMap $role.Id } { param($m) -not $m.ContainsKey($stripPriv.Id) }
                if ($after.ContainsKey($stripPriv.Id)) { throw "RemovePrivilegeRole on '$stripRoleName' did not take: $StripPrivilegeName still reads as held." }
                # Exactly one privilege went; nothing else was removed or changed depth.
                $diff = @($before.Keys | Where-Object { $_ -ne $stripPriv.Id -and (-not $after.ContainsKey($_) -or $after[$_].Depth -ne $before[$_].Depth) })
                $added = @($after.Keys | Where-Object { -not $before.ContainsKey($_) })
                if ($diff.Count -or $added.Count) { throw [EscalationException]::new("After the removal, '$stripRoleName' differs beyond $StripPrivilegeName (changed: $($diff.Count), added: $($added.Count)). STOP: investigate before another run.") }
                $script:Changed.Add("$stripRoleName - $StripPrivilegeName"); Write-Host "  REMOVED  $StripPrivilegeName ($($before[$stripPriv.Id].Depth)); role now holds $($after.Count) privileges (was $($before.Count))" -ForegroundColor Green
            }
        }
        if (-not ($ReadOnly -and $before.ContainsKey($stripPriv.Id))) {
            $copies = Get-RoleCopies $role.Id
            $bad = @()
            foreach ($c in $copies) {
                $cid = ([string]$c.roleid).ToLower()
                $read = { Get-RolePrivilegeMap $cid }   # dynamic scope: $cid is read when Wait-Settled runs it
                $cm = if ($ReadOnly) { & $read } else { Wait-Settled $read { param($m) -not $m.ContainsKey($stripPriv.Id) } 8 4 }
                if ($cm.ContainsKey($stripPriv.Id)) { $bad += "$cid (business unit $($c._businessunitid_value))" }
            }
            if ($bad.Count) { $Gaps.Add("$stripRoleName business-unit copies still holding ${StripPrivilegeName}: $($bad -join "; ")"); if (-not $ReadOnly) { $CopyGaps.Add("$stripRoleName business-unit copies still holding ${StripPrivilegeName}: $($bad -join "; ")") }; Write-Host "  WARNING: business-unit copies still holding ${StripPrivilegeName}: $($bad -join '; ')" -ForegroundColor DarkYellow }
            else { Write-Host "  business-unit copies ($($copies.Count)) do not hold $StripPrivilegeName" -ForegroundColor Green }
        }
    }

    # --- 4b. Core User reads Procedures and Procedure Versions (task 121, O-6; uac-r2 condition 1) -------------------
    Write-Host ""
    Write-Host "4b. $CoreUserName - $CoreProcedureGrantsText (O-6)" -ForegroundColor Cyan
    $core = Get-RootRole $CoreUserName
    if (-not $core) { throw [EscalationException]::new("Role '$CoreUserName' was not found as a single root role in $EnvironmentUrl. Nothing further was changed.") }
    if ($core.BusinessUnitId -ne $rootBu) { throw [EscalationException]::new("Root role '$CoreUserName' is not in the root business unit. Nothing further was changed.") }
    $coreHave = Get-RolePrivilegeMap $core.Id
    foreach ($t in $ProcedureTables + $StoredFileTable) {
        $tp = if ($t -eq $StoredFileTable) { $storedFilePrivs } else { @($privs[$t].Values) }
        Write-Host ("    {0,-26} {1}" -f $t, (Format-Held $coreHave $tp))
    }
    # Anything else on the three Procedure tables or the Stored File stops the run: 121 grants nothing else (uac-r2 conditions 3, 4).
    $coreBad = @($coreForbidden | Where-Object { $coreHave.ContainsKey($_.Id) })
    if ($coreBad.Count) {
        $msg = "$CoreUserName holds $(($coreBad | ForEach-Object { "$($_.Name) ($($coreHave[$_.Id].Depth))" }) -join ', '): on the Procedure tables and the Stored File it holds only $CoreProcedureGrantsText (task 121, uac-r2 e876f5b6ff)."
        if ($Verify) { $Gaps.Add($msg) } else { throw [EscalationException]::new("$msg STOP: this script removes nothing from the role. Nothing further was changed.") }
    }
    $coreAdd = @($coreWanted | Where-Object { -not $coreHave.ContainsKey($_.Id) -or $coreHave[$_.Id].Depth -ne $_.Depth })
    foreach ($w in $coreWanted) {
        if ($coreAdd -contains $w) { continue }
        $script:Skipped.Add("$CoreUserName $($w.Name)"); Write-Host ("  skipped  {0,-30} (held at {1})" -f $w.Name, $w.Depth) -ForegroundColor Yellow
    }
    foreach ($a in $coreAdd) {
        $Gaps.Add("$CoreUserName lacks $($a.Name) at $($a.Depth)$(if ($coreHave.ContainsKey($a.Id)) { " (held at $($coreHave[$a.Id].Depth))" }) (task 121, O-6)")
        if ($ReadOnly) { $script:Changed.Add("$CoreUserName + $($a.Name) $($a.Depth)"); Write-Host ("  WOULD ADD {0,-30} {1}" -f $a.Name, $a.Depth) -ForegroundColor Cyan }
    }
    if ($coreAdd.Count -gt 0 -and -not $ReadOnly) {
        $body = @{ Privileges = @($coreAdd | ForEach-Object { @{ Depth = $_.Depth; PrivilegeId = $_.Id; BusinessUnitId = $rootBu } }) }
        Invoke-Dv -Path "roles($($core.Id))/Microsoft.Dynamics.CRM.AddPrivilegesRole" -Method POST -Body $body | Out-Null
        $after = Wait-Settled { Get-RolePrivilegeMap $core.Id } { param($m) @($coreAdd | Where-Object { -not $m.ContainsKey($_.Id) -or $m[$_.Id].Depth -ne $_.Depth }).Count -eq 0 }
        $miss = @($coreAdd | Where-Object { -not $after.ContainsKey($_.Id) -or $after[$_.Id].Depth -ne $_.Depth })
        if ($miss.Count) { throw "AddPrivilegesRole on '$CoreUserName' did not take for: $(($miss | ForEach-Object { "$($_.Name) at $($_.Depth)" }) -join ', ')" }
        # Exactly the two privileges changed; nothing else was removed, added or changed depth.
        $diff = @($coreHave.Keys | Where-Object { @($coreAdd.Id) -notcontains $_ -and (-not $after.ContainsKey($_) -or $after[$_].Depth -ne $coreHave[$_].Depth) })
        $added = @($after.Keys | Where-Object { -not $coreHave.ContainsKey($_) -and @($coreAdd.Id) -notcontains $_ })
        if ($diff.Count -or $added.Count) { throw [EscalationException]::new("After the add, '$CoreUserName' differs beyond the O-6 Reads (changed: $($diff.Count), added: $($added.Count)). STOP: investigate before another run.") }
        foreach ($a in $coreAdd) { $script:Changed.Add("$CoreUserName + $($a.Name) $($a.Depth)"); Write-Host ("  ADDED    {0,-30} {1}" -f $a.Name, $a.Depth) -ForegroundColor Green }
    }
    if (-not ($ReadOnly -and $coreAdd.Count)) {
        $copies = Get-RoleCopies $core.Id
        $bad = @()
        foreach ($c in $copies) {
            $cid = ([string]$c.roleid).ToLower()
            $read = { Get-RolePrivilegeMap $cid }   # dynamic scope: $cid is read when Wait-Settled runs it
            $cm = if ($ReadOnly) { & $read } else { Wait-Settled $read { param($m) @($coreWanted | Where-Object { -not $m.ContainsKey($_.Id) -or $m[$_.Id].Depth -ne $_.Depth }).Count -eq 0 } 8 4 }
            $m = @($coreWanted | Where-Object { -not $cm.ContainsKey($_.Id) -or $cm[$_.Id].Depth -ne $_.Depth })
            if ($m.Count) { $bad += "$cid (business unit $($c._businessunitid_value)): $($m.Count) missing" }
        }
        if ($bad.Count) { $Gaps.Add("$CoreUserName business-unit copies without the O-6 Reads: $($bad -join '; ')"); if (-not $ReadOnly) { $CopyGaps.Add("$CoreUserName business-unit copies without the O-6 Reads: $($bad -join '; ')") }; Write-Host "  WARNING: business-unit copies without the O-6 Reads: $($bad -join '; ')" -ForegroundColor DarkYellow }
        else { Write-Host "  business-unit copies ($($copies.Count)) hold the O-6 Reads" -ForegroundColor Green }
    }

    # --- 5. Policy-table privileges of the shared roles (ontology-r1 #2298; never changed here) --------------------------
    Write-Host ""
    Write-Host "5. sprk_Policy / sprk_PolicyVersion on the shared roles (ontology-r1 #2298 owns these; read only)" -ForegroundColor Cyan
    foreach ($watchRoleName in $PolicyWatchRoles) {
        $role = Get-RootRole $watchRoleName
        if (-not $role) { Write-Host "  $watchRoleName : not found"; continue }
        $m = Get-RolePrivilegeMap $role.Id
        Write-Host ("  {0,-22} sprk_Policy: {1}   sprk_PolicyVersion: {2}" -f $watchRoleName, (Format-Held $m @($privs['sprk_policy'].Values)), (Format-Held $m @($privs['sprk_policyversion'].Values)))
    }

    # --- 6. Every role holding a privilege on sprk_ruleset -------------------------------------------------------------
    Write-Host ""
    Write-Host "6. Roles holding a privilege on sprk_ruleset (root roles; $(if ($ReadOnly) { 'live, before any change' } else { 'after the run' }))" -ForegroundColor Cyan
    $holders = @{}
    foreach ($p in $ruleSetPrivs) {
        foreach ($row in @((Invoke-Dv "roleprivilegescollection?`$filter=privilegeid eq $($p.Id)&`$select=roleid,privilegedepthmask").value)) {
            $rid = ([string]$row.roleid).ToLower()
            if (-not $holders.ContainsKey($rid)) { $holders[$rid] = [System.Collections.Generic.List[string]]::new() }
            $holders[$rid].Add("$($p.Verb)=$($DepthNames[[int]$row.privilegedepthmask])")
        }
    }
    foreach ($rid in $holders.Keys) {
        $r = Invoke-Dv "roles($rid)?`$select=name,_parentrootroleid_value"
        if ($r._parentrootroleid_value -and ([string]$r._parentrootroleid_value).ToLower() -ne $rid) { continue }
        # Core / Basic User are reported (and counted as a gap) in step 4; any other Spaarke role is a gap here.
        $mark = if ($r.name -eq $RoleName) { 'billing role' }
        elseif ($StripRoles -contains $r.name) { if ($ReadOnly -and -not $Verify) { 'loses Read in this run (step 4)' } else { 'NOT ALLOWED (D-185, step 4)' } }
        elseif ($r.name -like 'Spaarke *') { 'NOT ALLOWED (D-185)' }
        else { 'platform role, not a Spaarke role' }
        Write-Host ("  {0,-34} {1,-50} [{2}]" -f $r.name, ($holders[$rid] -join ' '), $mark) -ForegroundColor $(if ($mark -like 'NOT ALLOWED*') { 'Red' } else { 'Gray' })
        if ($mark -eq 'NOT ALLOWED (D-185)') { $Gaps.Add("Spaarke role '$($r.name)' holds a privilege on sprk_ruleset: $($holders[$rid] -join ' ') (D-185)") }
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
    Write-Host "The script is re-runnable (it reads, compares, then writes only what is missing)." -ForegroundColor Red
    exit 1
}

Write-Host ""
Write-Host "================ Summary ================" -ForegroundColor Cyan
if ($Verify) {
    if ($Gaps.Count -eq 0) { Write-Host "VERIFY PASS: the task 120 / D-185 and task 121 state holds." -ForegroundColor Green; exit 0 }
    foreach ($g in $Gaps) { Write-Host "  GAP  $g" -ForegroundColor Red }
    Write-Host "VERIFY FAIL: $($Gaps.Count) gap(s)." -ForegroundColor Red
    exit 1
}
Write-Host ("{0}: {1}" -f $(if ($ReadOnly) { 'would change' } else { 'changed' }), $script:Changed.Count)
foreach ($c in $script:Changed) { Write-Host "  $c" }
Write-Host ("held / skipped: {0}" -f $script:Skipped.Count)
if ($ReadOnly) {
    Write-Host "-Verify would report $($Gaps.Count) gap(s) now:" -ForegroundColor Cyan
    foreach ($g in $Gaps) { Write-Host "  GAP  $g" }
    Write-Host "WhatIf run: nothing was written." -ForegroundColor Cyan
}
elseif ($TeamHolderGaps.Count -gt 0 -or $CopyGaps.Count -gt 0) {
    foreach ($g in @($TeamHolderGaps) + @($CopyGaps)) { Write-Host "  GAP  $g" -ForegroundColor Red }
    Write-Host "APPLY FAIL: $($TeamHolderGaps.Count + $CopyGaps.Count) gap(s) left after the run (what it could change was applied above; re-run -Verify after a few minutes)." -ForegroundColor Red
    exit 1
}
exit 0
