#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Rules Engine R1 task 700 (Q-700-1) - creates, in the ROOT business unit of one Dataverse environment, the memberless owner team
    (with its own role, Read at User/Basic depth on the declared tables only) that the BFF's rules release importer uses to own an
    Official release row and its bundle. Team, role and tables come from config/product-content-owner-role.json.
    -PlanOnly / -WhatIf read the environment and report, -Apply writes, -Verify checks.

.DESCRIPTION
    WRITTEN ONLY IN TASK 700 PREPARATION; NEVER RUN BY IT. The live apply is task 700, with the owner's go.

    THE ONE SOURCE. config/product-content-owner-role.json declares the team name, the role name, the business unit ('root'), the
    access (Read), the depth (Basic) and the tables with their Read privilege names. This script reads that file and holds no copy
    of any of those values. The privilege names are checked against metadata (EntityDefinitions(LogicalName='x')/Privileges, the
    one privilege with PrivilegeType Read); a mismatch stops the run (exit 1) before anything is written.

    THE SHAPE. Spaarke's own product data (an Official rules release row and its bundle) is owned in the ROOT business unit
    (owner round 136; Q-700-1, owner 2026-12-10). Dataverse refuses to assign a row to a principal whose roles lack Read on the
    table, and the root's default team is not an acceptable owner (a role on it reaches every member). So the root holds one
    declared team, created ONCE per environment:
      - the root business unit is the one businessunit with no parentbusinessunitid (none or several: exit 1, nothing written);
      - the team is an Owner team (teamtype 0), not a default team, in the root, named by the file; it has NO member, ever;
      - the role is created in the root (Dataverse copies it into every child unit; those copies are assigned to nobody) and
        holds Read at Basic on exactly the file's tables and no other privilege;
      - the team holds the root role itself (teamroles_association) and no other role.

    MODES
      -PlanOnly  Prints the plan, then READS the environment (GETs only; it needs `az login`) and lists what -Apply would create:
                 the team, the role, each privilege, the association. Writes nothing. -WhatIf is the same read-only run. Exit 0,
                 or exit 2 when the drift found is one -Apply refuses (below).
      -Apply     Creates only what is missing, in this order: the team, the role, the privileges (AddPrivilegesRole at Basic;
                 a declared privilege at another depth is taken off and added again at Basic), the association of the root role
                 to the team. Then it reads everything back and checks it as -Verify does. Idempotent: a re-run on a correct
                 environment writes nothing.
      -Verify    Read-only. Exit 0 when there is no gap; exit 1 naming each gap: the team or role missing; a team of that name
                 in another unit or more than one; the team not an Owner team or a default team; ANY member; any role on the
                 team other than the root role; the root role not on the team; a declared privilege missing or at another
                 depth; ANY privilege outside the file; ANY user holding the root role or a business-unit copy of it (copies are the
                 roles whose parentrootroleid is the root role); any team other than this one holding the root role or a copy.
                 It prints what it read (copies, users, teams) and reads systemuserroles_association and teamroles_association of
                 the root role and of every copy.

    WHAT -APPLY REFUSES (exit 2, ESCALATION, nothing written; each is an owner decision this script never settles): a member on
    the team (it never removes a member of a team that was already there); the team's name found in a business unit other than
    the root, or more than one team of that name; a team that is not an Owner team or is a default team; another role on the
    team; more than one role of that name in the root; ANY privilege on the role outside the file (it never takes a
    privilege off a role that was already there); and a user, or a team other than this one, holding the root role or a copy of
    it (it never removes an assignment). The read-back after -Apply checks the same.

    TWO PLATFORM BEHAVIOURS, handled only for what THIS run creates or changes (the same as scripts/Set-CustomerOwnerTeams.ps1):
      - Creating a team adds the caller as a member. Right after the create, before any other step, the script reads the
        members of the team it has just made and removes them, so the team is memberless. A team that was already there is
        never touched this way.
      - Creating a role, and every AddPrivilegesRole, makes the platform add privileges nobody asked for (SDK/plugin reads, the
        SharePoint four; docs/guides/SECURE-PROJECT-ENVIRONMENT-SETUP.md section 5.4). After this run's own writes to the role,
        everything outside the file comes off it, each one printed. This cannot touch a privilege that was there before the run,
        because a role holding one is refused before any write.

    Nothing is ever deleted except those two. No user, no other team and no other role is changed. The root business unit's
    existing teams and roles are not touched. ADR-002: no plugin, business rule or flow.

    FAIL CLOSED: every read that fails stops the run (exit 1); nothing is decided on a partial read.

    Auth is the operator's own az CLI identity (`az account get-access-token --resource <url>`); the token is never printed.
    No secrets in this script or the repository.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Defaults to $env:DATAVERSE_URL, else the dev environment.

.PARAMETER ConfigPath
    The definition. Defaults to config/product-content-owner-role.json at the repository root (the ONE source).

.PARAMETER Apply
    Write mode. Needs the owner's go for the environment. Cannot be combined with -Verify or -PlanOnly.

.PARAMETER Verify
    Read-only check with a pass / fail exit code. Cannot be combined with another mode.

.PARAMETER PlanOnly
    Prints the plan, then reads the environment and reports what -Apply would do. Writes nothing. Cannot be combined with another
    mode. -WhatIf is the same read-only run.

.EXAMPLE
    pwsh scripts/rules/Deploy-RulesProductContentOwnerTeam.ps1 -PlanOnly
    pwsh scripts/rules/Deploy-RulesProductContentOwnerTeam.ps1 -Apply
    pwsh scripts/rules/Deploy-RulesProductContentOwnerTeam.ps1 -Verify

.NOTES
    Project: spaarke-rules-engine-r1, task 700 (Q-700-1).
    Pattern: scripts/Set-CustomerOwnerTeams.ps1 (team, role, privileges, association, drift, paging, fail-closed reads) and
    scripts/rules/Deploy-RulesProcessingJobType.ps1 (modes, exit codes).
    Exit codes: 0 = pass / done / nothing to do, 1 = a gap or an error, 2 = escalation (an owner decision; nothing written).
#>

[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string]$ConfigPath,
    [switch]$Apply,
    [switch]$Verify,
    [switch]$PlanOnly
)

$ErrorActionPreference = 'Stop'
if ($Apply -and $Verify) { throw '-Apply and -Verify are separate modes; run -Apply first, then -Verify.' }
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$Api = "$EnvironmentUrl/api/data/v9.2"
$DryRun = [bool]$WhatIfPreference
# -WhatIf is this script's own read-only mode (decided by $ReadOnlyRun below); it is not passed on to every property read.
$WhatIfPreference = $false
$modes = @(@($DryRun, [bool]$Apply, [bool]$Verify, [bool]$PlanOnly) | Where-Object { $_ })
if ($modes.Count -eq 0) { throw 'Choose a mode: -PlanOnly (read and report, no writes), -Apply (write) or -Verify (check).' }
if ($modes.Count -gt 1) { throw '-PlanOnly (or -WhatIf), -Apply and -Verify are separate modes: choose one.' }
# -PlanOnly and -WhatIf are the same read-only run.
$ReadOnlyRun = $PlanOnly -or $DryRun
if (-not $ConfigPath) { $ConfigPath = Join-Path $PSScriptRoot '..' '..' 'config' 'product-content-owner-role.json' }

# THE definition (the ONE source). Fail closed on anything this script does not support.
function Read-Config([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { throw "Config not found: $Path" }
    $c = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($c.schemaVersion -ne 1) { throw "Unsupported schemaVersion '$($c.schemaVersion)' in $Path" }
    if ($c.access -ne 'Read') { throw "Config $Path asks for access '$($c.access)'. Only Read is supported, by design." }
    if ($c.depth -ne 'Basic') { throw "Config $Path asks for depth '$($c.depth)'. Only Basic (User) is supported, by design." }
    if ($c.businessUnit -ne 'root') { throw "Config $Path names business unit '$($c.businessUnit)'. Only 'root' is supported (Spaarke product content is owned in the root business unit)." }
    foreach ($gone in 'membership', 'memberPrivilege', 'members') {
        if ($null -ne $c.$gone) { throw "Config $Path names '$gone'. The team has no members, ever." }
    }
    foreach ($field in 'teamName', 'roleName') {
        if ([string]::IsNullOrWhiteSpace($c.$field)) { throw "Config $Path has no '$field'." }
    }
    $t = @($c.tables)
    if ($t.Count -eq 0) { throw "Config lists no tables: $Path" }
    foreach ($e in $t) {
        foreach ($field in 'logicalName', 'privilegeName') {
            if ([string]::IsNullOrWhiteSpace($e.$field)) { throw "Config $Path entry '$($e.logicalName)' has no '$field'." }
        }
    }
    foreach ($key in 'logicalName', 'privilegeName') {
        $dupes = @($t | Group-Object $key | Where-Object Count -gt 1)
        if ($dupes.Count -gt 0) { throw "Config $Path lists a $key twice: $(($dupes | ForEach-Object Name) -join ', ')" }
    }
    return $c
}

function Q([string]$Value) { $Value -replace "'", "''" }

# The plan, with no connection at all. Pure.
function Write-Plan {
    Write-Host "Plan (from $(Split-Path $ConfigPath -Leaf)): in the ROOT business unit" -ForegroundColor Cyan
    Write-Host ("   1. team '{0}': an Owner team (teamtype 0), not a default team, with NO member" -f $Cfg.teamName)
    Write-Host ("   2. role '{0}': created in the root; Read at {1} on {2} and nothing else" -f $Cfg.roleName, $Cfg.depth, ((@($Cfg.tables) | ForEach-Object logicalName) -join ', '))
    Write-Host ("   3. the root role is associated to the team (teamroles_association); the team holds no other role")
    Write-Host "   Refused with exit 2, nothing written: a member, the team's name in another unit or twice, another role on the team, a privilege on the role outside the file."
}

try {
    $Cfg = Read-Config $ConfigPath

    $token = az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv 2>$null
    if (-not $token) { throw "No Dataverse token for $EnvironmentUrl. Run 'az login' and retry." }
    $headers = @{
        Authorization      = "Bearer $token"
        Accept             = 'application/json'
        'OData-MaxVersion' = '4.0'
        'OData-Version'    = '4.0'
        'Content-Type'     = 'application/json; charset=utf-8'
    }
    function Invoke-DvGet([string]$RelativePath) { Invoke-RestMethod -Uri "$Api/$RelativePath" -Headers $headers -Method Get }
    # Every page of a collection (fail closed: a page that cannot be read stops the run, never a partial answer).
    function Get-DvAll([string]$RelativePath) {
        $rows = [System.Collections.Generic.List[object]]::new()
        $page = Invoke-DvGet $RelativePath
        while ($true) {
            foreach ($r in @($page.value)) { $rows.Add($r) }
            $next = $page.'@odata.nextLink'
            if (-not $next) { break }
            $page = Invoke-RestMethod -Uri $next -Headers $headers -Method Get
        }
        return $rows.ToArray()
    }
    function Invoke-DvPost([string]$RelativePath, $Body) {
        $json = $Body | ConvertTo-Json -Depth 6
        Invoke-RestMethod -Uri "$Api/$RelativePath" -Headers $headers -Method Post -Body ([Text.Encoding]::UTF8.GetBytes($json))
    }

    Write-Host ''
    Write-Host 'Rules Engine R1 task 700 - release owner team in the root business unit' -ForegroundColor Cyan
    Write-Host ("Environment: {0}   Mode: {1}" -f $EnvironmentUrl, $(if ($Verify) { 'VERIFY (read only)' } elseif ($PlanOnly) { 'PLAN ONLY (read only, no writes)' } elseif ($DryRun) { 'WHATIF (read only, no writes)' } else { 'APPLY' }))
    Write-Host "Config     : $ConfigPath (team '$($Cfg.teamName)', role '$($Cfg.roleName)', Read at $($Cfg.depth) on $(@($Cfg.tables).Count) table(s))"
    if ($ReadOnlyRun) { Write-Host ''; Write-Plan }

    # -- The root business unit: the one unit with no parent --
    $units = @(Get-DvAll 'businessunits?$select=businessunitid,name,_parentbusinessunitid_value')
    $roots = @($units | Where-Object { -not $_._parentbusinessunitid_value })
    if ($roots.Count -ne 1) { throw "Expected exactly one root business unit (no parentbusinessunitid); found $($roots.Count). Nothing was written." }
    $rootId = [string]$roots[0].businessunitid
    $rootName = [string]$roots[0].name
    Write-Host "Root BU    : $rootName ($rootId)"

    # -- Each table's Read privilege, from METADATA --
    $Wanted = @(foreach ($t in @($Cfg.tables)) {
            $privs = @((Invoke-DvGet "EntityDefinitions(LogicalName='$($t.logicalName)')/Privileges").value | Where-Object { $_.PrivilegeType -eq 'Read' })
            if ($privs.Count -ne 1) { throw "Table '$($t.logicalName)': expected one Read privilege in metadata, found $($privs.Count)." }
            if ($privs[0].Name -cne $t.privilegeName) {
                throw "Table '$($t.logicalName)': metadata names its Read privilege '$($privs[0].Name)', the config says '$($t.privilegeName)'. Fix the config (casing follows the schema name). Nothing was written."
            }
            [pscustomobject]@{ Table = $t.logicalName; Name = $privs[0].Name; Id = $privs[0].PrivilegeId.ToString().ToLowerInvariant() }
        })
    $WantedIds = @($Wanted | ForEach-Object Id)

    # -- The current state --
    function Get-State {
        $s = [ordered]@{ AllTeams = @(); Team = $null; Members = @(); TeamRoles = @(); Roles = @(); Role = $null; Held = @(); Copies = @(); RoleUsers = @(); RoleTeams = @() }
        # Every team of this name, wherever it is: one in the root is the team; any other is drift.
        $s.AllTeams = @(Get-DvAll "teams?`$select=teamid,name,teamtype,isdefault,_businessunitid_value&`$filter=name eq '$(Q $Cfg.teamName)'")
        if ($s.AllTeams.Count -eq 1 -and [string]$s.AllTeams[0]._businessunitid_value -eq $rootId) {
            $s.Team = $s.AllTeams[0]
            $s.Members = @(Get-DvAll "teams($($s.Team.teamid))/teammembership_association?`$select=systemuserid,fullname")
            $s.TeamRoles = @(Get-DvAll "teams($($s.Team.teamid))/teamroles_association?`$select=roleid,name")
        }
        # The role, in the root only (the copies in the child units carry the same name and are not this role).
        $s.Roles = @(Get-DvAll "roles?`$select=roleid,name&`$filter=name eq '$(Q $Cfg.roleName)' and _businessunitid_value eq $rootId")
        if ($s.Roles.Count -eq 1) {
            $s.Role = $s.Roles[0]
            $s.Held = @((Invoke-DvGet "RetrieveRolePrivilegesRole(RoleId=@p)?@p=$($s.Role.roleid)").RolePrivileges)
            # Who holds the root role or ANY business-unit copy of it (a copy names the root role as its parentrootroleid): no user, and
            # no team but this one. A privilege check on the role is not enough: an administrator who assigns the role to a user, or to
            # another team, gives that principal Read on the release rows. Every read fails closed.
            $rootRoleId = [string]$s.Role.roleid
            $s.Copies = @(Get-DvAll "roles?`$select=roleid,name,_businessunitid_value&`$filter=_parentrootroleid_value eq $rootRoleId" | Where-Object { [string]$_.roleid -ne $rootRoleId })
            $users = [System.Collections.Generic.List[object]]::new()
            $teams = [System.Collections.Generic.List[object]]::new()
            foreach ($r in @(@($s.Role) + $s.Copies)) {
                $which = if ([string]$r.roleid -eq $rootRoleId) { 'the root role' } else { "a copy in business unit $($r._businessunitid_value)" }
                foreach ($u in @(Get-DvAll "roles($($r.roleid))/systemuserroles_association?`$select=systemuserid,fullname")) {
                    $users.Add([pscustomobject]@{ RoleId = [string]$r.roleid; Which = $which; UserId = [string]$u.systemuserid; Name = [string]$u.fullname })
                }
                foreach ($t in @(Get-DvAll "roles($($r.roleid))/teamroles_association?`$select=teamid,name")) {
                    $teams.Add([pscustomobject]@{ RoleId = [string]$r.roleid; Which = $which; TeamId = [string]$t.teamid; Name = [string]$t.name })
                }
            }
            $s.RoleUsers = $users.ToArray()
            $s.RoleTeams = $teams.ToArray()
        }
        return [pscustomobject]$s
    }

    # Every way the environment differs from the definition; empty when it matches. Pure over the state read.
    function Get-Drift($s) {
        $r = [System.Collections.Generic.List[string]]::new()
        foreach ($t in @($s.AllTeams | Where-Object { [string]$_._businessunitid_value -ne $rootId })) {
            $r.Add("TEAM PLACE: a team named '$($Cfg.teamName)' ($($t.teamid)) sits in business unit $($t._businessunitid_value), not the root; it is not moved or removed here.")
        }
        if ($s.AllTeams.Count -gt 1) { $r.Add("TEAM DUPLICATE: $($s.AllTeams.Count) teams are named '$($Cfg.teamName)'; exactly one, in the root, is allowed.") }
        if ($s.AllTeams.Count -eq 0) { $r.Add("TEAM MISSING: no team named '$($Cfg.teamName)' in the root business unit.") }
        elseif ($s.AllTeams.Count -eq 1 -and $null -eq $s.Team) { $r.Add("TEAM MISSING: no team named '$($Cfg.teamName)' in the root business unit.") }
        if ($s.Team) {
            if ($s.Team.teamtype -ne 0) { $r.Add("TEAM TYPE: '$($Cfg.teamName)' is teamtype $($s.Team.teamtype), expected 0 (Owner).") }
            if ($s.Team.isdefault) { $r.Add("TEAM DEFAULT: '$($Cfg.teamName)' is a business unit's default team.") }
            if ($s.Members.Count -gt 0) { $r.Add("TEAM MEMBERS: '$($Cfg.teamName)' has $($s.Members.Count) member(s); it must have none.") }
            $rolePresent = $null -ne $s.Role
            foreach ($o in @($s.TeamRoles | Where-Object { -not ($rolePresent -and [string]$_.roleid -eq [string]$s.Role.roleid) })) {
                $r.Add("TEAM ROLE: '$($Cfg.teamName)' holds another role '$($o.name)' ($($o.roleid)); it holds only '$($Cfg.roleName)'.")
            }
        }
        if ($s.Roles.Count -gt 1) { $r.Add("ROLE DUPLICATE: $($s.Roles.Count) roles are named '$($Cfg.roleName)' in the root business unit; exactly one is allowed.") }
        elseif ($null -eq $s.Role) { $r.Add("ROLE MISSING: no role named '$($Cfg.roleName)' in the root business unit.") }
        else {
            if ($s.Team -and -not @($s.TeamRoles | Where-Object { [string]$_.roleid -eq [string]$s.Role.roleid })) {
                $r.Add("ROLE NOT ASSIGNED: the root role '$($Cfg.roleName)' is not associated to '$($Cfg.teamName)'.")
            }
            foreach ($u in @($s.RoleUsers)) {
                $r.Add("ROLE HELD BY USER: $($u.Name) ($($u.UserId)) holds $($u.Which) '$($Cfg.roleName)' ($($u.RoleId)); no user may hold it.")
            }
            foreach ($t in @($s.RoleTeams | Where-Object { -not ($s.Team -and $_.TeamId -eq [string]$s.Team.teamid) })) {
                $r.Add("ROLE HELD BY OTHER TEAM: team '$($t.Name)' ($($t.TeamId)) holds $($t.Which) '$($Cfg.roleName)' ($($t.RoleId)); only '$($Cfg.teamName)' may hold it.")
            }
            $heldById = @{}
            foreach ($h in $s.Held) { $heldById[$h.PrivilegeId.ToString().ToLowerInvariant()] = $h }
            foreach ($w in $Wanted) {
                $h = $heldById[$w.Id]
                if ($null -eq $h) { $r.Add("PRIVILEGE MISSING: $($w.Name) ($($w.Table)).") }
                elseif ($h.Depth -ne $Cfg.depth) { $r.Add("PRIVILEGE DEPTH: $($w.Name) ($($w.Table)) at $($h.Depth), expected $($Cfg.depth).") }
            }
            foreach ($o in @($s.Held | Where-Object { $WantedIds -notcontains $_.PrivilegeId.ToString().ToLowerInvariant() } | Sort-Object PrivilegeName)) {
                $r.Add("PRIVILEGE OUTSIDE THE FILE: '$($Cfg.roleName)' holds $($o.PrivilegeName) at $($o.Depth).")
            }
        }
        return , $r
    }

    function Write-State($s) {
        Write-Host ''
        if ($s.Team) {
            Write-Host "Team       : $($s.Team.name) ($($s.Team.teamid)) teamtype=$($s.Team.teamtype) isdefault=$($s.Team.isdefault) members=$($s.Members.Count) roles=$($s.TeamRoles.Count)"
        }
        else { Write-Host "Team       : (none named '$($Cfg.teamName)' in the root; $($s.AllTeams.Count) of that name in all units)" }
        if ($s.Role) {
            Write-Host "Role       : $($s.Role.name) ($($s.Role.roleid)) privileges=$($s.Held.Count)"
            foreach ($h in @($s.Held | Sort-Object PrivilegeName)) { Write-Host "Privilege  : $($h.PrivilegeName) at $($h.Depth)" }
            Write-Host "Assignments : root role and $(@($s.Copies).Count) business-unit copy(ies): users=$(@($s.RoleUsers).Count), teams=$(@($s.RoleTeams | ForEach-Object TeamId | Select-Object -Unique).Count) (expected: users=0, teams=1, '$($Cfg.teamName)')"
        }
        else { Write-Host "Role       : (none named '$($Cfg.roleName)' in the root business unit; $($s.Roles.Count) found)" }
    }

    # What -Apply would do (the lines a plan run prints). Reads nothing.
    function Get-ApplyPlan($s) {
        $p = [System.Collections.Generic.List[string]]::new()
        if ($null -eq $s.Team -and $s.AllTeams.Count -eq 0) { $p.Add("create the Owner team '$($Cfg.teamName)' in the root business unit '$rootName' (teamtype 0), with no members") }
        if ($null -eq $s.Role) { $p.Add("create the role '$($Cfg.roleName)' in the root business unit (Dataverse copies it into every child unit; the copies are assigned to nobody)") }
        $held = @($s.Held)
        $missing = @($Wanted | Where-Object { $w = $_; -not @($held | Where-Object { $_.PrivilegeId.ToString().ToLowerInvariant() -eq $w.Id -and $_.Depth -eq $Cfg.depth }) })
        if ($missing.Count -gt 0) { $p.Add("add Read at $($Cfg.depth) to '$($Cfg.roleName)' (AddPrivilegesRole): $(($missing | ForEach-Object Name) -join ', ')") }
        if ($null -eq $s.Role -or $missing.Count -gt 0) { $p.Add("take off the privileges the platform injects during those writes (outside the file), each printed; no privilege that was there before the run is touched") }
        if ($null -eq $s.Role -or -not @($s.TeamRoles | Where-Object { [string]$_.roleid -eq [string]$s.Role.roleid })) {
            $p.Add("associate the root role '$($Cfg.roleName)' to '$($Cfg.teamName)' (teamroles_association)")
        }
        $p.Add("read '$($Cfg.teamName)' and '$($Cfg.roleName)' back and check them as -Verify does")
        return , $p
    }

    function Invoke-Apply($s) {
        # 1. The team. A team made here has the caller as its only member (the platform adds it); that member is read and removed
        # IMMEDIATELY, before any other write, read or stop, so a failure after this point never leaves it behind. A team that was
        # already there is never touched this way (a member on it was refused before the first write).
        if ($s.AllTeams.Count -eq 0) {
            $me = (Invoke-DvGet 'WhoAmI').UserId
            Invoke-DvPost 'teams' @{
                name                         = $Cfg.teamName
                teamtype                     = 0
                'businessunitid@odata.bind'  = "/businessunits($rootId)"
                'administratorid@odata.bind' = "/systemusers($me)"
                description                  = "Memberless owner team in the root business unit: owns Spaarke's Official rules release rows (config/$(Split-Path $ConfigPath -Leaf)). MUST NEVER have a member or any other role."
            } | Out-Null
            Write-Host "CREATED team '$($Cfg.teamName)' in the root business unit." -ForegroundColor Green
            $created = @(Get-DvAll "teams?`$select=teamid&`$filter=name eq '$(Q $Cfg.teamName)' and _businessunitid_value eq $rootId and teamtype eq 0")
            if ($created.Count -ne 1) { throw "'$($Cfg.teamName)' could not be read back after it was created (found $($created.Count))." }
            $added = @(Get-DvAll "teams($($created[0].teamid))/teammembership_association?`$select=systemuserid,fullname")
            if ($added.Count -gt 0) {
                Invoke-DvPost "teams($($created[0].teamid))/Microsoft.Dynamics.CRM.RemoveMembersTeam" @{
                    Members = @($added | ForEach-Object { @{ '@odata.type' = 'Microsoft.Dynamics.CRM.systemuser'; systemuserid = $_.systemuserid } })
                } | Out-Null
                Write-Host "REMOVED the $($added.Count) member(s) the create added to '$($Cfg.teamName)'." -ForegroundColor Green
            }
        }
        # 2. The role, in the root.
        $roleCreated = $false
        if ($null -eq $s.Role) {
            Invoke-DvPost 'roles' @{
                name                        = $Cfg.roleName
                'businessunitid@odata.bind' = "/businessunits($rootId)"
                description                 = "Read at $($Cfg.depth) on the tables of config/$(Split-Path $ConfigPath -Leaf) only, so the memberless '$($Cfg.teamName)' team can own Spaarke's Official rules release rows. Held by that team only. MUST NOT be granted to any user or any other team."
            } | Out-Null
            Write-Host "CREATED role '$($Cfg.roleName)' in the root business unit." -ForegroundColor Green
            $roleCreated = $true
        }

        $s = Get-State
        if ($null -eq $s.Team -or $null -eq $s.Role) { throw "'$($Cfg.teamName)' or '$($Cfg.roleName)' could not be read back after it was created. Nothing further was written." }
        $roleId = [string]$s.Role.roleid

        # 3. The privileges: each declared one at the declared depth.
        $heldById = @{}
        foreach ($h in $s.Held) { $heldById[$h.PrivilegeId.ToString().ToLowerInvariant()] = $h }
        $toAdd = @($Wanted | Where-Object { $null -eq $heldById[$_.Id] -or $heldById[$_.Id].Depth -ne $Cfg.depth })
        if ($toAdd.Count -gt 0) {
            foreach ($w in @($toAdd | Where-Object { $null -ne $heldById[$_.Id] })) {
                # A declared privilege at another depth: take it off, then add it at the declared depth below.
                Invoke-DvPost "roles($roleId)/Microsoft.Dynamics.CRM.RemovePrivilegeRole" @{
                    Privilege = @{ '@odata.type' = 'Microsoft.Dynamics.CRM.privilege'; privilegeid = $w.Id }
                } | Out-Null
            }
            Invoke-DvPost "roles($roleId)/Microsoft.Dynamics.CRM.AddPrivilegesRole" @{
                Privileges = @($toAdd | ForEach-Object {
                        @{ '@odata.type' = 'Microsoft.Dynamics.CRM.RolePrivilege'; Depth = $Cfg.depth; PrivilegeId = $_.Id; PrivilegeName = $_.Name; BusinessUnitId = $rootId }
                    })
            } | Out-Null
            Write-Host "ADDED at $($Cfg.depth) to '$($Cfg.roleName)': $(($toAdd | ForEach-Object Name) -join ', ')" -ForegroundColor Green
        }
        # After this run's own writes to the role (the create, AddPrivilegesRole): everything outside the file is what the platform
        # injected. A role with a privilege outside the file that was already there was refused before the first write.
        if ($roleCreated -or $toAdd.Count -gt 0) {
            $now = @((Invoke-DvGet "RetrieveRolePrivilegesRole(RoleId=@p)?@p=$roleId").RolePrivileges)
            $outside = @($now | Where-Object { $WantedIds -notcontains $_.PrivilegeId.ToString().ToLowerInvariant() })
            foreach ($o in $outside) {
                Invoke-DvPost "roles($roleId)/Microsoft.Dynamics.CRM.RemovePrivilegeRole" @{
                    Privilege = @{ '@odata.type' = 'Microsoft.Dynamics.CRM.privilege'; privilegeid = $o.PrivilegeId.ToString() }
                } | Out-Null
            }
            if ($outside.Count -gt 0) { Write-Host "REMOVED from '$($Cfg.roleName)' (injected by the platform, outside the file): $(($outside | ForEach-Object PrivilegeName) -join ', ')" -ForegroundColor Green }
        }

        # 4. The association: the root role on the team.
        if (-not @($s.TeamRoles | Where-Object { [string]$_.roleid -eq $roleId })) {
            $ref = @{ '@odata.id' = "$Api/roles($roleId)" }
            Invoke-DvPost "teams($($s.Team.teamid))/teamroles_association/`$ref" $ref | Out-Null
            Write-Host "ASSOCIATED the root role '$($Cfg.roleName)' to '$($Cfg.teamName)'." -ForegroundColor Green
        }
    }

    # -- Read, report --
    $state = Get-State
    $drift = Get-Drift $state
    Write-State $state
    if ($drift.Count -eq 0) { Write-Host 'Drift      : none' -ForegroundColor Green }
    foreach ($line in $drift) { Write-Host "DRIFT      : $line" -ForegroundColor Yellow }

    if ($Verify) {
        if ($drift.Count -eq 0) {
            Write-Host "`nVERIFY PASS: '$($Cfg.teamName)' is an Owner team in the root business unit with no member, holding only '$($Cfg.roleName)', which holds Read at $($Cfg.depth) on exactly $(($Wanted | ForEach-Object Table) -join ', ')." -ForegroundColor Green
            exit 0
        }
        Write-Host "`nVERIFY FAIL: $($drift.Count) drift finding(s) above." -ForegroundColor Red
        exit 1
    }

    # Owner decisions, never changed here: -Apply refuses before it writes anything.
    $ownerOnly = @($drift | Where-Object { $_ -match '^(TEAM PLACE|TEAM DUPLICATE|TEAM TYPE|TEAM DEFAULT|TEAM MEMBERS|TEAM ROLE|ROLE DUPLICATE|ROLE HELD BY USER|ROLE HELD BY OTHER TEAM|PRIVILEGE OUTSIDE THE FILE):' })
    Write-Host ''
    if ($ownerOnly.Count -gt 0) {
        Write-Host "OWNER DECISION NEEDED: -Apply never changes these; it refuses while they stand:" -ForegroundColor Red
        foreach ($line in $ownerOnly) { Write-Host "  $line" -ForegroundColor Red }
        Write-Host "`nESCALATION - STOPPED, nothing was changed (exit 2)." -ForegroundColor Red
        exit 2
    }
    if ($drift.Count -eq 0) {
        Write-Host 'Nothing to do.' -ForegroundColor Green
        if ($ReadOnlyRun) { Write-Host 'Read-only run: nothing was written.' -ForegroundColor Cyan }
        exit 0
    }
    $step = 0
    Write-Host ("PLAN ({0}):" -f $(if ($ReadOnlyRun) { 'read-only run, nothing written' } else { 'applying' })) -ForegroundColor Cyan
    foreach ($line in (Get-ApplyPlan $state)) { $step++; Write-Host ("  {0}. {1}" -f $step, $line) -ForegroundColor Cyan }
    if ($ReadOnlyRun) {
        Write-Host "`nREAD-ONLY RUN: no writes. Re-run with -Apply (owner go), then -Verify." -ForegroundColor Cyan
        exit 0
    }

    # -- Apply --
    Invoke-Apply $state
    $state = Get-State
    $left = Get-Drift $state
    Write-State $state
    foreach ($line in $left) { Write-Host "DRIFT      : $line" -ForegroundColor Red }
    if ($left.Count -gt 0) { throw "Read-back still shows $($left.Count) drift finding(s); the setup is not complete." }
    Write-Host "`nAPPLIED and read back: no drift. Dataverse caches principal privileges; re-run -Verify and probe across 3 polls (docs/guides/SECURE-PROJECT-ENVIRONMENT-SETUP.md section 7)." -ForegroundColor Green
    exit 0
}
catch {
    Write-Host "FAILED (fail closed, exit 1): $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
