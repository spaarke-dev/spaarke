#!/usr/bin/env pwsh
<#
.SYNOPSIS
    uac-r2: processing job rows are written only by the app. Removes, from the ROOT copy of Spaarke Office Add In User, exactly
    six privileges on sprk_processingjob (Create, Write, Delete, Share, Append, AppendTo; Read stays), verifies every inherited
    business-unit copy by read-back, then checks the union of roles. Dry run by default; -WhatIf is supported.

.DESCRIPTION
    WHY. sprk_processingjob rows are written only by the app, and they serve as person-stamped run records for import-batch
    four-eyes approval and for rules evaluation, so end users hold Read only.
      - The BFF and its jobs create, update and delete the rows only as the app: IProcessingJobService
        (src/server/api/Sprk.Bff.Api/Services/Office/OfficeJobStatusService.cs, the Office workers) and IGenericEntityService
        (src/server/api/Sprk.Bff.Api/Services/Intake/IntakeRunStore.cs), both forwarded from the app-only IDataverseService
        (src/server/api/Sprk.Bff.Api/Infrastructure/DI/GraphModule.cs). No caller-token client writes the table.
      - No client code writes the table; the Office add-ins read job status through the BFF.
      - Append / AppendTo: the lookups from a job (sprk_document, sprk_outputdocument, sprk_servicerequest) and to a job
        (sprk_servicerequest.sprk_currentrun) are set only by the app.
    The source-controlled role file carries the same change; tests/Spaarke.ArchTests/ProcessingJobRoleGuardTests.cs keeps it
    that way.

    THE SIX REMOVALS (closed list; nothing else is ever removed or added):
      Spaarke Office Add In User   prvCreatesprk_ProcessingJob     (Basic)
      Spaarke Office Add In User   prvWritesprk_ProcessingJob      (Basic)
      Spaarke Office Add In User   prvDeletesprk_ProcessingJob     (Basic)
      Spaarke Office Add In User   prvSharesprk_ProcessingJob      (Basic)
      Spaarke Office Add In User   prvAppendsprk_ProcessingJob     (Basic)
      Spaarke Office Add In User   prvAppendTosprk_ProcessingJob   (Basic)

    METHOD (same as scripts/Remove-AppOnlyAiTableEndUserPrivileges.ps1; SpaarkeMaster is never imported in full)
      1. Enumerate EVERY business-unit copy of each role. Only the ROOT copy (no parent role) is edited. Child copies are
         inherited and read-only: Dataverse rejects an edit to one with 0x80044152 "Inherited roles cannot be modified"
         (scripts/provisioning/Grant-ControlPlaneIdentity.ps1:451), and RetrieveRolePrivilegesRole on a child reports the
         root's set. The roleprivileges rows for these privileges exist only on the root copies.
      2. RetrieveRolePrivilegesRole on every copy BEFORE: count and the exact privileges.
      3. RemovePrivilegeRole on the ROOT copy only: up to 6 calls (one per privilege). A root that does not hold the privilege
         is skipped (this is what makes a re-run a no-op).
      4. RetrieveRolePrivilegesRole on every copy AFTER; diff. The run FAILS (exit 1) unless the removed set is exactly the
         planned set (on every copy, children included), nothing was added, and no depth changed. Every inherited copy is also
         compared with its root for the six privileges by read-back only: a copy that still shows one the root no longer
         holds is reported DIVERGENT and fails the run. The script never edits a copy and never repairs a diff.
      5. Union check over every role in the environment: who holds a NON-READ privilege on sprk_processingjob (Write, Create,
         Delete, Append, AppendTo, Assign, Share; a privilege the metadata does not define fails the run, never skipped),
         with each holder's members (human / application users, teams). Read is not checked. The projection keys on
         the ROOT removals and applies them to every copy of that root.

    ASSERTIONS (exit 1 if any fails)
      U1  Every role holding a non-Read privilege on sprk_processingjob is an admin role, a role on $AllowedHolders (empty:
          the source-controlled guard's allow-list is empty), or a role whose members are only application users: no human
          user (enabled or disabled) directly, no human through a team, and no Entra group team. Every other holder is printed
          with its member counts as a failure.
          - Platform roles do NOT pass by name: like any other role, one passes only with no human member, directly or through
            a team (the reference script's A1 condition; review fix F3).
          - Entra group teams (teamtype 2 security group, 3 Office group) list only members who have signed in, so their
            membership cannot be fully read. A non-admin holder assigned to one gets "group team: members not fully listable"
            and fails U1; such a team is never counted as zero humans (review fix F2).
          - Members are read from every copy of the root, and from the root itself by roleid, however its parentrootroleid is
            set (review fix K).
      U2  Every team membership of every holder was read. A team-membership read that fails fails the run (a membership that
          cannot be read is never counted as zero humans).
      U3  Spaarke Office Add In User holds no non-Read privilege on sprk_processingjob.

    MODES
      (default)        Dry run. Reads everything, prints the plan and the PROJECTED union (the live union with the planned
                       removals taken out). Writes nothing to Dataverse.
      -WhatIf          Same as the default, and prints a "What if:" line for each RemovePrivilegeRole call.
      -Apply           Performs the removals, re-reads, diffs, and runs the union check on the real after state.
      -Verify          Read-only. Inherited-copy read-back and union check on the live state, no plan. Exit 0 / 1 on the
                       assertions.
      -Restore         The rollback: puts each of the six back on the ROOT copy at its depth before the removal (Basic), where the
                       root holds none (one AddPrivilegesRole call naming exactly those). Dry run by default; -Restore -Apply
                       writes, then re-reads every copy and FAILS (exit 1) unless the added set is exactly the planned set at
                       Basic, nothing was removed and no other depth changed. A root holding one at another depth stops the run
                       before any write. Never removes. The union check is not run (the rollback puts the privileges back on
                       purpose, so -Verify fails U3 until the removal is applied again).

    EVIDENCE. Every mode writes the run transcript plus the before/after privilege listings to -EvidencePath (default:
    projects/unified-access-control-r2/notes/processing-job-privileges-evidence-<mode>-<utc>.md). Everything from the apply
    loop to the end of the run (removals, AFTER read, member reads, union check) is inside one try/catch/finally, so a run that
    fails there still writes the file, listing the removals made before the failure, and exits 1. A failure BEFORE the apply
    loop (the BEFORE read) happens before any write and writes no file. The transcript and the evidence hold no names or UPNs:
    members appear as counts and systemuserids, teams as teamid and teamtype, admin roles included (review fix K).

    Auth: the operator's own az CLI identity (az account get-access-token). No secrets; no Key Vault is read.

.EXAMPLE
    pwsh -File scripts/Remove-ProcessingJobEndUserWritePrivileges.ps1 -WhatIf
    pwsh -File scripts/Remove-ProcessingJobEndUserWritePrivileges.ps1 -Verify
    pwsh -File scripts/Remove-ProcessingJobEndUserWritePrivileges.ps1 -Apply
    pwsh -File scripts/Remove-ProcessingJobEndUserWritePrivileges.ps1 -Restore          # rollback, dry run
    pwsh -File scripts/Remove-ProcessingJobEndUserWritePrivileges.ps1 -Restore -Apply   # rollback
#>

[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$EnvironmentUrl = 'https://spaarkedev1.crm.dynamics.com',
    [switch]$Apply,
    [switch]$Verify,
    [switch]$Restore,
    [string]$EvidencePath
)

$ErrorActionPreference = 'Stop'
if ($Apply -and $Verify) { throw '-Apply and -Verify are separate modes.' }
if ($Restore -and $Verify) { throw '-Restore and -Verify are separate modes; -Verify fails U3 while the privileges are back.' }

$BaseUrl = $EnvironmentUrl.TrimEnd('/')
$Api = "$BaseUrl/api/data/v9.2"
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$Mode = if ($Verify) { 'verify' }
elseif ($Restore) { if ($Apply -and -not $WhatIfPreference) { 'restore' } else { 'restore-dryrun' } }
elseif ($Apply -and -not $WhatIfPreference) { 'apply' } elseif ($WhatIfPreference) { 'whatif' } else { 'dryrun' }
# The modes that write: the removal and the rollback.
$Writes = $Mode -in @('apply', 'restore')
$Stamp = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ')
if (-not $EvidencePath) {
    $EvidencePath = Join-Path $RepoRoot "projects/unified-access-control-r2/notes/processing-job-privileges-evidence-$Mode-$Stamp.md"
}
elseif (-not [IO.Path]::IsPathRooted($EvidencePath)) {
    $EvidencePath = Join-Path $RepoRoot $EvidencePath   # absolute: [IO.File] resolves against the process directory otherwise
}

# ── The closed list ──────────────────────────────────────────────────────────────────────────────────────────
# ExpectedDepth: the depth the source role file held each at before the removal; -Restore puts it back at that depth.
$Removals = @(
    [pscustomobject]@{ Role = 'Spaarke Office Add In User'; Privilege = 'prvCreatesprk_ProcessingJob'; ExpectedDepth = 'Basic' }
    [pscustomobject]@{ Role = 'Spaarke Office Add In User'; Privilege = 'prvWritesprk_ProcessingJob'; ExpectedDepth = 'Basic' }
    [pscustomobject]@{ Role = 'Spaarke Office Add In User'; Privilege = 'prvDeletesprk_ProcessingJob'; ExpectedDepth = 'Basic' }
    [pscustomobject]@{ Role = 'Spaarke Office Add In User'; Privilege = 'prvSharesprk_ProcessingJob'; ExpectedDepth = 'Basic' }
    [pscustomobject]@{ Role = 'Spaarke Office Add In User'; Privilege = 'prvAppendsprk_ProcessingJob'; ExpectedDepth = 'Basic' }
    [pscustomobject]@{ Role = 'Spaarke Office Add In User'; Privilege = 'prvAppendTosprk_ProcessingJob'; ExpectedDepth = 'Basic' }
)
# Every privilege the union check looks at: the 7 non-Read verbs on the table (the schema-name casing the role files use).
# Read is not checked: end users keep it.
$Tables = @('sprk_ProcessingJob')
$Verbs = @('Write', 'Create', 'Delete', 'Append', 'AppendTo', 'Assign', 'Share')
$UnionPrivileges = @(foreach ($t in $Tables) { foreach ($v in $Verbs) { "prv$v$t" } })
$PlatformRoles = @('Service Writer', 'Service Deleter', 'Service Reader')   # held only by Microsoft first-party application identities
$AdminRoles = @('System Administrator', 'System Customizer')
# Non-admin roles allowed to hold a non-Read privilege whatever their members, by name, with the reason. Empty: the same as the
# allow-list in tests/Spaarke.ArchTests/ProcessingJobRoleGuardTests.cs. Any entry needs uac-r2 sign-off.
$AllowedHolders = @{}
$DepthNames = @{ 1 = 'Basic'; 2 = 'Local'; 4 = 'Deep'; 8 = 'Global' }

# ── Output: console and evidence together ────────────────────────────────────────────────────────────────────
$Transcript = New-Object System.Collections.Generic.List[string]
function Out-Line([string]$Text = '', [string]$Color = '') {
    $Transcript.Add($Text)
    if ($Color) { Write-Host $Text -ForegroundColor $Color } else { Write-Host $Text }
}

# ── Auth and HTTP ────────────────────────────────────────────────────────────────────────────────────────────
$token = az account get-access-token --resource $BaseUrl --query accessToken -o tsv 2>$null
if (-not $token) { throw "No Dataverse token for $BaseUrl. Run 'az login' and retry." }
$headers = @{
    Authorization      = "Bearer $token"
    Accept             = 'application/json'
    'OData-MaxVersion' = '4.0'
    'OData-Version'    = '4.0'
    'Content-Type'     = 'application/json; charset=utf-8'
}
function Invoke-DvGet([string]$Path) {
    # A collection is read to its end (@odata.nextLink), so a role copy, holder or member list is never a first page only
    # (PR #4013 review: completeness before certifying app-only access).
    $r = Invoke-RestMethod -Uri "$Api/$Path" -Headers $headers -Method Get
    if ($null -eq $r.PSObject.Properties['value']) { return $r }
    $all = New-Object System.Collections.Generic.List[object]
    foreach ($v in @($r.value)) { $all.Add($v) }
    $next = $r.'@odata.nextLink'
    while ($next) {
        $p = Invoke-RestMethod -Uri $next -Headers $headers -Method Get
        foreach ($v in @($p.value)) { $all.Add($v) }
        $next = $p.'@odata.nextLink'
    }
    return [pscustomobject]@{ value = $all.ToArray() }
}
function Assert-ExpandComplete([object]$Record, [string[]]$Navigations, [string]$What) {
    # Dataverse returns at most 5,000 rows in one expanded collection and pages none of them. A list that may be cut short
    # cannot certify "members are only application users": throw, and the caller fails closed (PR #4013 review).
    foreach ($nav in $Navigations) {
        if ($null -ne $Record.PSObject.Properties["$nav@odata.nextLink"] -or @($Record.$nav).Count -ge 5000) {
            throw "$What ${nav}: the expanded list may be incomplete (5,000-row expand limit); membership cannot be certified."
        }
    }
}
function Invoke-DvPost([string]$Path, [object]$Body) {
    Invoke-RestMethod -Uri "$Api/$Path" -Headers $headers -Method Post -Body ([Text.Encoding]::UTF8.GetBytes(($Body | ConvertTo-Json -Depth 6))) | Out-Null
}
function Save-Evidence([object]$Sections) {
    $dir = Split-Path -Parent $EvidencePath
    if (-not (Test-Path -LiteralPath $dir)) { [void][IO.Directory]::CreateDirectory($dir) }
    $fence = '```'
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.AppendLine("# Processing job end-user privileges evidence ($Mode)")
    [void]$sb.AppendLine()
    [void]$sb.AppendLine("- Environment: $BaseUrl (org '$script:OrgName')")
    [void]$sb.AppendLine("- Run (UTC): $Stamp")
    [void]$sb.AppendLine("- Operator systemuserid: $script:OperatorId")
    [void]$sb.AppendLine("- Mode: $Mode$(if (-not $Writes -and $Mode -ne 'verify') { ' - NOTHING WAS CHANGED IN DATAVERSE' })")
    [void]$sb.AppendLine("- Script: scripts/Remove-ProcessingJobEndUserWritePrivileges.ps1")
    [void]$sb.AppendLine()
    [void]$sb.AppendLine('## Run transcript')
    [void]$sb.AppendLine()
    [void]$sb.AppendLine($fence + 'text')
    foreach ($l in $Transcript) { [void]$sb.AppendLine($l) }
    [void]$sb.AppendLine($fence)
    foreach ($key in $Sections.Keys) {
        [void]$sb.AppendLine()
        [void]$sb.AppendLine("## $key")
        [void]$sb.AppendLine()
        [void]$sb.AppendLine($fence + 'json')
        [void]$sb.AppendLine(($Sections[$key] | ConvertTo-Json -Depth 8))
        [void]$sb.AppendLine($fence)
    }
    [IO.File]::WriteAllText($EvidencePath, $sb.ToString(), (New-Object Text.UTF8Encoding($false)))
    Write-Host "Evidence    : $EvidencePath"
}

# Evidence form of a snapshot: one "privilege=Depth" string per privilege, so the exact set is readable and diffable.
function ConvertTo-EvidenceSnapshot([object]$Snap) {
    $o = [ordered]@{}
    foreach ($roleName in $Snap.Keys) {
        $o[$roleName] = @($Snap[$roleName] | ForEach-Object {
                [ordered]@{ BusinessUnit = $_.BuName; IsRoot = $_.IsRoot; RoleId = $_.RoleId; Count = $_.Count; Privileges = @($_.Privileges | ForEach-Object { "$($_.Name)=$($_.Depth)" }) }
            })
    }
    $o
}
function Write-RunEvidence {
    $sections = [ordered]@{}
    if ($before.Count -gt 0) { $sections['BEFORE: RetrieveRolePrivilegesRole per business-unit copy'] = ConvertTo-EvidenceSnapshot $before }
    if ($verifySnap.Count -gt 0) { $sections['READ-BACK: RetrieveRolePrivilegesRole per business-unit copy'] = ConvertTo-EvidenceSnapshot $verifySnap }
    if ($after.Count -gt 0) { $sections['AFTER: RetrieveRolePrivilegesRole per business-unit copy'] = ConvertTo-EvidenceSnapshot $after }
    $sections['PLAN (root roles only)'] = $planned.ToArray()
    $sections[$(if ($Restore) { 'Restores actually made (AddPrivilegesRole calls that returned)' } else { 'Removals actually made (RemovePrivilegeRole calls that returned)' })] = $removedCalls.ToArray()
    if ($union.Count -gt 0) { $sections['Union of roles'] = $union }
    Save-Evidence $sections
}

$script:OrgName = (Invoke-DvGet 'organizations?$select=name').value[0].name
$script:OperatorId = (Invoke-DvGet 'WhoAmI').UserId
Out-Line "Environment : $BaseUrl (org '$script:OrgName')"
Out-Line "Operator    : systemuserid $script:OperatorId"
Out-Line ("Mode        : {0}" -f $(switch ($Mode) {
            'apply' { 'APPLY (writes)' } 'verify' { 'VERIFY (read-only)' } 'whatif' { 'WHATIF (no writes)' }
            'restore' { 'RESTORE (writes: puts the six privileges back)' } 'restore-dryrun' { 'RESTORE DRY RUN (no writes; pass -Restore -Apply to put them back)' } default { 'DRY RUN (no writes; pass -Apply to change roles)' } }))

# ── Business units, roles, privileges ────────────────────────────────────────────────────────────────────────
$buName = @{}
foreach ($b in (Invoke-DvGet 'businessunits?$select=businessunitid,name').value) { $buName["$($b.businessunitid)".ToLowerInvariant()] = $b.name }

$privCache = @{}
# Exactly one privilege by name; none or more than one throws.
function Get-PrivilegeByName([string]$Name) {
    if ($privCache.ContainsKey($Name)) { return $privCache[$Name] }
    $p = @((Invoke-DvGet "privileges?`$select=privilegeid,name&`$filter=name eq '$Name'").value)
    if ($p.Count -ne 1) { throw "Privilege '$Name': expected exactly one in metadata, found $($p.Count)." }
    $privCache[$Name] = [pscustomobject]@{ Name = $Name; Id = "$($p[0].privilegeid)".ToLowerInvariant() }
    return $privCache[$Name]
}
function Get-RoleCopies([string]$RoleName) {
    $n = $RoleName -replace "'", "''"
    $rows = @((Invoke-DvGet "roles?`$select=roleid,name,_businessunitid_value,_parentroleid_value,_parentrootroleid_value&`$filter=name eq '$n'").value)
    if ($rows.Count -eq 0) { throw "No role named '$RoleName' in this environment." }
    @($rows | ForEach-Object {
            $bu = "$($_._businessunitid_value)".ToLowerInvariant()
            [pscustomobject]@{
                RoleId = "$($_.roleid)".ToLowerInvariant(); RoleName = $_.name; BuId = $bu
                BuName = $(if ($buName.ContainsKey($bu)) { $buName[$bu] } else { $bu })
                # Root = no parent role. A child copy has _parentrootroleid_value = the root roleid (and a parent role).
                IsRoot = (-not $_._parentroleid_value)
                RootId = $(if ($_._parentrootroleid_value) { "$($_._parentrootroleid_value)".ToLowerInvariant() } else { "$($_.roleid)".ToLowerInvariant() })
            }
        } | Sort-Object @{ Expression = 'IsRoot'; Descending = $true }, BuName)
}
function Get-RolePrivilegeList([string]$RoleId) {
    @((Invoke-DvGet "RetrieveRolePrivilegesRole(RoleId=@p)?@p=$RoleId").RolePrivileges |
            ForEach-Object { [pscustomobject]@{ Name = $_.PrivilegeName; Id = "$($_.PrivilegeId)".ToLowerInvariant(); Depth = "$($_.Depth)" } } |
            Sort-Object Name)
}
function Get-Snapshot([string]$RoleName) {
    $copies = Get-RoleCopies $RoleName
    @($copies | ForEach-Object {
            $privs = Get-RolePrivilegeList $_.RoleId
            [pscustomobject]@{ RoleName = $_.RoleName; RoleId = $_.RoleId; RootId = $_.RootId; BuId = $_.BuId; BuName = $_.BuName; IsRoot = $_.IsRoot; Count = $privs.Count; Privileges = $privs }
        })
}

# ── Step 1-2: BEFORE ─────────────────────────────────────────────────────────────────────────────────────────
$targetRoles = @($Removals.Role | Select-Object -Unique)
$before = [ordered]@{}
$planned = New-Object System.Collections.Generic.List[object]   # one entry per privilege removed (or, with -Restore, put back)
$alreadyAbsent = New-Object System.Collections.Generic.List[string]

if ($Mode -ne 'verify') {
    foreach ($r in $Removals) { [void](Get-PrivilegeByName $r.Privilege) }   # throws unless each resolves to exactly one privilege
    Out-Line ''
    Out-Line 'BEFORE: every business-unit copy (RetrieveRolePrivilegesRole; an inherited copy reports its root set)'
    foreach ($roleName in $targetRoles) {
        $snap = Get-Snapshot $roleName
        $before[$roleName] = $snap
        Out-Line ("  {0}: {1} copies" -f $roleName, $snap.Count)
        foreach ($c in $snap) {
            Out-Line ("    {0,-26} {1,-11} id={2}  privileges={3}" -f $c.BuName, $(if ($c.IsRoot) { '(root)' } else { '(inherited)' }), $c.RoleId, $c.Count)
        }
    }
    # Only the ROOT copy of a role is ever edited; child copies are inherited and read-only (0x80044152).
    foreach ($r in $Removals) {
        $pid_ = (Get-PrivilegeByName $r.Privilege).Id
        $roots = @($before[$r.Role] | Where-Object IsRoot)
        if ($roots.Count -ne 1) { throw "Role '$($r.Role)': expected exactly one root copy (no parent role), found $($roots.Count)." }
        $c = $roots[0]
        # Copied from Set-FeatureRolePrivileges.ps1: a root role outside the root business unit is never acted on.
        if (-not $script:RootBuId) { $script:RootBuId = @((Invoke-DvGet "businessunits?`$select=businessunitid&`$filter=_parentbusinessunitid_value eq null").value) | ForEach-Object businessunitid; if (@($script:RootBuId).Count -ne 1) { throw "Expected exactly one root business unit; found $(@($script:RootBuId).Count). Nothing was changed." } }
        if ($c.BuId -ne $script:RootBuId) { throw "Role $($r.Role): the root copy is not in the root business unit. Nothing was changed." }
        $held = @($c.Privileges | Where-Object Id -eq $pid_)
        if ($Restore) {
            # The rollback puts back only what the root lacks, at ExpectedDepth. A root holding it at another depth stops the run here,
            # before any write; so does a depth the privilege cannot be held at.
            if ($held.Count -eq 1) {
                if ($held[0].Depth -ne $r.ExpectedDepth) { throw "Role '$($r.Role)' root copy holds $($r.Privilege) at $($held[0].Depth); the rollback restores $($r.ExpectedDepth). Nothing was changed." }
                $alreadyAbsent.Add("$($r.Role) root copy: $($r.Privilege) already held at $($r.ExpectedDepth)")
                continue
            }
            $flag = @{ Basic = 'canbebasic'; Local = 'canbelocal'; Deep = 'canbedeep'; Global = 'canbeglobal' }[$r.ExpectedDepth]
            if (-not $flag) { throw "$($r.Privilege): ExpectedDepth '$($r.ExpectedDepth)' is not Basic, Local, Deep or Global." }
            if ((Invoke-DvGet "privileges($pid_)?`$select=$flag").$flag -ne $true) { throw "$($r.Privilege) cannot be held at $($r.ExpectedDepth) ($flag is not true). Nothing was changed." }
            $planned.Add([pscustomobject]@{ Role = $r.Role; RoleId = $c.RoleId; BuId = $c.BuId; BuName = $c.BuName; IsRoot = $true; Privilege = $r.Privilege; PrivilegeId = $pid_; Depth = $r.ExpectedDepth })
        }
        elseif ($held.Count -eq 1) {
            $planned.Add([pscustomobject]@{ Role = $r.Role; RoleId = $c.RoleId; BuId = $c.BuId; BuName = $c.BuName; IsRoot = $true; Privilege = $r.Privilege; PrivilegeId = $pid_; Depth = $held[0].Depth })
        }
        else { $alreadyAbsent.Add("$($r.Role) root copy: $($r.Privilege) already absent") }
    }
    Out-Line ''
    if ($Restore) {
        Out-Line "PLAN (rollback): $($planned.Count) privilege(s) to put back with AddPrivilegesRole, ROOT roles only"
        foreach ($p in $planned) { Out-Line ("  restore {0,-30} ({1}) on {2} [root copy, BU {3}, id {4}]" -f $p.Privilege, $p.Depth, $p.Role, $p.BuName, $p.RoleId) 'Yellow' }
    }
    else {
        Out-Line "PLAN: $($planned.Count) RemovePrivilegeRole call(s), ROOT roles only"
        foreach ($p in $planned) { Out-Line ("  remove {0,-30} ({1}) from {2} [root copy, BU {3}, id {4}]" -f $p.Privilege, $p.Depth, $p.Role, $p.BuName, $p.RoleId) 'Yellow' }
    }
    foreach ($a in $alreadyAbsent) { Out-Line "  note: $a" }
    if ($planned.Count -eq 0) {
        Out-Line $(if ($Restore) { '  Nothing to restore: every root already holds the privileges at their depth (idempotent re-run).' } else { '  Nothing to remove: the privileges are already absent on every root (idempotent re-run).' }) 'Green'
    }
}

# ── Step 3: APPLY ────────────────────────────────────────────────────────────────────────────────────────────
$removedCalls = New-Object System.Collections.Generic.List[object]
$failures = New-Object System.Collections.Generic.List[string]
$after = [ordered]@{}
$verifySnap = [ordered]@{}
$union = [ordered]@{}
$applyError = $null
# One try/catch/finally from here to the end of the run: any failure once the removals begin (the apply loop, the AFTER read, the
# member reads, the union check) is recorded, the evidence file is still written, and the run exits 1. The exit code is set after
# the finally; `exit` is never called inside the try.
try {
    if ($Restore) {
        # The rollback: one AddPrivilegesRole call per root role, naming exactly the planned privileges at their ExpectedDepth.
        Out-Line ''
        foreach ($g in @($planned | Group-Object RoleId)) {
            $p0 = $g.Group[0]
            $target = "ROOT role '$($p0.Role)' (BU '$($p0.BuName)', $($p0.RoleId))"
            $names = ($g.Group | ForEach-Object { "$($_.Privilege) ($($_.Depth))" }) -join ', '
            if ($PSCmdlet.ShouldProcess($target, "AddPrivilegesRole $names")) {
                if ($Mode -ne 'restore') { Out-Line "  dry run: would restore $names on $target"; continue }
                Invoke-DvPost "roles($($p0.RoleId))/Microsoft.Dynamics.CRM.AddPrivilegesRole" @{
                    Privileges = @($g.Group | ForEach-Object {
                            @{ '@odata.type' = 'Microsoft.Dynamics.CRM.RolePrivilege'; Depth = $_.Depth; PrivilegeId = $_.PrivilegeId; BusinessUnitId = $_.BuId }
                        })
                }
                foreach ($p in $g.Group) { $removedCalls.Add($p) }
                Out-Line "  restored $names on $target at $([DateTime]::UtcNow.ToString('HH:mm:ss'))Z" 'Green'
            }
            else {
                Out-Line "  declined/whatif: would restore $names on $target"
            }
        }
    }
    elseif ($Mode -ne 'verify') {
        Out-Line ''
        foreach ($p in $planned) {
            $target = "ROOT role '$($p.Role)' (BU '$($p.BuName)', $($p.RoleId))"
            if ($PSCmdlet.ShouldProcess($target, "RemovePrivilegeRole $($p.Privilege) ($($p.Depth))")) {
                if ($Mode -ne 'apply') { Out-Line "  dry run: would remove $($p.Privilege) from $target"; continue }
                # Re-read the root immediately before the call; a privilege that is already gone is not removed again.
                if (@(Get-RolePrivilegeList $p.RoleId | Where-Object Id -eq $p.PrivilegeId).Count -eq 0) {
                    Out-Line "  already absent on $target; no call made" 'Gray'
                    continue
                }
                Invoke-DvPost "roles($($p.RoleId))/Microsoft.Dynamics.CRM.RemovePrivilegeRole" @{
                    Privilege = @{ '@odata.type' = 'Microsoft.Dynamics.CRM.privilege'; privilegeid = $p.PrivilegeId }
                }
                $removedCalls.Add($p)
                Out-Line "  removed $($p.Privilege) from $target at $([DateTime]::UtcNow.ToString('HH:mm:ss'))Z" 'Green'
            }
            else {
                Out-Line "  declined/whatif: would remove $($p.Privilege) from $target"
            }
        }
    }

    # ── Step 4: AFTER and diff (apply only) ──────────────────────────────────────────────────────────────────
    if ($Writes) {
        Out-Line ''
        Out-Line 'AFTER: every business-unit copy, diffed against BEFORE'
        foreach ($roleName in $targetRoles) {
            $after[$roleName] = Get-Snapshot $roleName
            foreach ($c in $after[$roleName]) {
                $b = $before[$roleName] | Where-Object RoleId -eq $c.RoleId
                $bMap = @{}; foreach ($x in $b.Privileges) { $bMap[$x.Name] = $x.Depth }
                $aMap = @{}; foreach ($x in $c.Privileges) { $aMap[$x.Name] = $x.Depth }
                $removed = @($bMap.Keys | Where-Object { -not $aMap.ContainsKey($_) } | Sort-Object)
                $added = @($aMap.Keys | Where-Object { -not $bMap.ContainsKey($_) } | Sort-Object)
                $depth = @($aMap.Keys | Where-Object { $bMap.ContainsKey($_) -and $bMap[$_] -ne $aMap[$_] } | Sort-Object)
                # Expected = everything planned on this copy ROOT: the root was edited by the script, a child follows it.
                $expected = @($planned | Where-Object RoleId -eq $c.RootId | ForEach-Object { $_.Privilege } | Sort-Object)
                if ($Restore) {
                    # The rollback: exactly the planned set added, each at its ExpectedDepth; nothing removed, no other depth changed.
                    $wrongDepth = @($planned | Where-Object RoleId -eq $c.RootId | Where-Object { $aMap.ContainsKey($_.Privilege) -and $aMap[$_.Privilege] -ne $_.Depth } | ForEach-Object { $_.Privilege })
                    $ok = (($added -join ',') -eq ($expected -join ',')) -and $removed.Count -eq 0 -and $depth.Count -eq 0 -and $wrongDepth.Count -eq 0 -and $c.Count -eq ($b.Count + $expected.Count)
                }
                else {
                    $ok = (($removed -join ',') -eq ($expected -join ',')) -and $added.Count -eq 0 -and $depth.Count -eq 0 -and $c.Count -eq ($b.Count - $expected.Count)
                }
                Out-Line ("  {0,-22} {1,-24} {2,-11} count {3} -> {4}; removed=[{5}] added=[{6}] depth-changed=[{7}] {8}" -f $roleName, $c.BuName, $(if ($c.IsRoot) { '(root)' } else { '(inherited)' }), $b.Count, $c.Count, ($removed -join ', '), ($added -join ', '), ($depth -join ', '), $(if ($ok) { 'OK' } elseif ($c.IsRoot) { 'MISMATCH' } else { 'DIVERGENT' })) $(if ($ok) { 'Gray' } else { 'Red' })
                if (-not $ok) { $failures.Add("$(if ($c.IsRoot) { 'DIFF' } else { 'DIVERGENT' }): $roleName / $($c.BuName): removed=[$($removed -join ', ')] added=[$($added -join ', ')] depth-changed=[$($depth -join ', ')] expected $(if ($Restore) { 'added' } else { 'removed' })=[$($expected -join ', ')]") }
            }
        }
    }

    # ── Inherited copies: read-back only, never edited ───────────────────────────────────────────────────────
    # Every child copy must match its root for the privileges this script is about. A child that holds a privilege its root no
    # longer holds (or the reverse) is DIVERGENT and fails the run.
    function Test-InheritedCopies([object]$Snap) {
        Out-Line ''
        Out-Line 'INHERITED COPIES (read-back only; the script never edits a copy): each must match its root for the privileges below'
        foreach ($roleName in $targetRoles) {
            $names = @($Removals | Where-Object Role -eq $roleName | ForEach-Object { $_.Privilege })
            $root = @($Snap[$roleName] | Where-Object IsRoot)[0]
            $rootHeld = @{}; foreach ($n in $names) { $rootHeld[$n] = (@($root.Privileges | Where-Object Name -eq $n).Count -gt 0) }
            $children = @($Snap[$roleName] | Where-Object { -not $_.IsRoot })
            foreach ($c in $children) {
                $diverged = @()
                foreach ($n in $names) {
                    $childHeld = (@($c.Privileges | Where-Object Name -eq $n).Count -gt 0)
                    if ($childHeld -ne $rootHeld[$n]) { $diverged += "$n (root $(if ($rootHeld[$n]) { 'holds' } else { 'lacks' }), copy $(if ($childHeld) { 'holds' } else { 'lacks' }))" }
                }
                Out-Line ("  {0,-22} {1,-24} {2}" -f $roleName, $c.BuName, $(if ($diverged.Count -eq 0) { 'matches root' } else { 'DIVERGENT: ' + ($diverged -join '; ') })) $(if ($diverged.Count -eq 0) { 'Gray' } else { 'Red' })
                if ($diverged.Count -gt 0) { $failures.Add("DIVERGENT: inherited copy $roleName / $($c.BuName) differs from its root: $($diverged -join '; ')") }
            }
            if ($children.Count -eq 0) { Out-Line ("  {0}: no inherited copies" -f $roleName) 'Gray' }
        }
    }
    if ($Mode -eq 'verify') { foreach ($roleName in $targetRoles) { $verifySnap[$roleName] = Get-Snapshot $roleName } }
    Test-InheritedCopies $(if ($Writes) { $after } elseif ($Mode -eq 'verify') { $verifySnap } else { $before })

    # ── Step 5: union of roles, environment-wide ─────────────────────────────────────────────────────────────
    $projection = $Mode -in @('dryrun', 'whatif')
    if ($Restore) {
        Out-Line ''
        Out-Line 'UNION OF ROLES: not checked in restore mode. The rollback puts the six privileges back on purpose, so -Verify fails U3 until the removal is applied again.' 'Yellow'
    }
    else {
        Out-Line ''
        Out-Line $(if ($projection) { 'UNION OF ROLES, PROJECTED: the live state with the planned removals taken out' } else { 'UNION OF ROLES, LIVE state' })

        $roleInfo = @{}
        function Get-RoleInfo([string]$RoleId) {
            if (-not $roleInfo.ContainsKey($RoleId)) {
                $r = Invoke-DvGet "roles($RoleId)?`$select=roleid,name,_parentrootroleid_value,ismanaged"
                $root = if ($r._parentrootroleid_value) { "$($r._parentrootroleid_value)".ToLowerInvariant() } else { $RoleId }
                $roleInfo[$RoleId] = [pscustomobject]@{ RoleId = $RoleId; Name = $r.name; RootId = $root; Managed = [bool]$r.ismanaged }
            }
            $roleInfo[$RoleId]
        }
        function Get-RoleClass([string]$Name) {
            if ($PlatformRoles -contains $Name) { 'platform' }
            elseif ($AdminRoles -contains $Name) { 'admin' }
            elseif ($Name -like 'Spaarke *') { 'spaarke' }
            else { 'other' }
        }
        # Keyed "<root roleid>|<privilegeid>": a root removal takes the privilege out of every copy of that root.
        $removedKeys = @{}
        if ($projection) { foreach ($p in $planned) { $removedKeys["$($p.RoleId)|$($p.PrivilegeId)"] = $true } }

        $memberCache = @{}
        function Get-RoleMembers([string]$RootId) {
            if ($memberCache.ContainsKey($RootId)) { return $memberCache[$RootId] }
            # Identifiers and counts only (systemuserid, teamid, teamtype): no names or UPNs reach the console or the evidence file.
            $humans = @{}; $disabled = @{}; $apps = @{}; $teams = @{}
            # The root's own members are read by roleid as well, however its parentrootroleid is set.
            foreach ($c in @((Invoke-DvGet "roles?`$select=roleid&`$filter=_parentrootroleid_value eq $RootId or roleid eq $RootId").value)) {
                $rr = Invoke-DvGet "roles($($c.roleid))?`$expand=systemuserroles_association(`$select=systemuserid,applicationid,isdisabled,accessmode),teamroles_association(`$select=teamid,teamtype)"
                Assert-ExpandComplete $rr @('systemuserroles_association', 'teamroles_association') "role $($c.roleid)"
                foreach ($u in $rr.systemuserroles_association) {
                    $uid = "$($u.systemuserid)".ToLowerInvariant()
                    if ($u.applicationid -or $u.accessmode -eq 3) { $apps[$uid] = $true }   # accessmode 3 = the platform support account, not a person
                    elseif ($u.isdisabled) { $disabled[$uid] = $true }
                    else { $humans[$uid] = $true }
                }
                foreach ($t in $rr.teamroles_association) { $teams["$($t.teamid)".ToLowerInvariant()] = [int]$t.teamtype }
            }
            $teamHumans = 0
            $teamReadFailures = New-Object System.Collections.Generic.List[string]
            $groupTeams = New-Object System.Collections.Generic.List[string]
            foreach ($tid in $teams.Keys) {
                # Entra group teams (teamtype 2 security group, 3 Office group): Dataverse lists only members who have signed in, so
                # the membership cannot be fully read. Such a team is never counted as zero humans; a non-admin holder fails U1 on it.
                if ($teams[$tid] -in @(2, 3)) { $groupTeams.Add("group team $tid (teamtype $($teams[$tid])): members not fully listable") }
                try {
                    $tm = Invoke-DvGet "teams($tid)?`$expand=teammembership_association(`$select=systemuserid,applicationid,isdisabled,accessmode)"
                    Assert-ExpandComplete $tm @('teammembership_association') "team $tid"
                    # Every non-application member counts, enabled or disabled: the rule is "members are only application users".
                    $teamHumans += @($tm.teammembership_association | Where-Object { -not $_.applicationid -and $_.accessmode -ne 3 }).Count
                }
                catch {
                    # Fail closed: a membership that cannot be read is never counted as "no humans". U2 fails on it.
                    $teamReadFailures.Add("team $tid (teamtype $($teams[$tid])): $($_.Exception.Message)")
                }
            }
            $memberCache[$RootId] = [pscustomobject]@{
                HumanUsers = @($humans.Keys | Sort-Object); DisabledHumans = $disabled.Count; AppUsers = $apps.Count
                Teams = @($teams.Keys | Sort-Object | ForEach-Object { "$_ (teamtype $($teams[$_]))" }); HumansViaTeams = $teamHumans
                GroupTeams = @($groupTeams); TeamReadFailures = @($teamReadFailures)
            }
            return $memberCache[$RootId]
        }
        function Get-Holders([object]$Privilege) {
            $rows = @((Invoke-DvGet "roleprivilegescollection?`$filter=privilegeid eq $($Privilege.Id)&`$select=roleid,privilegedepthmask").value)
            $byRoot = @{}
            foreach ($row in $rows) {
                $rid = "$($row.roleid)".ToLowerInvariant()
                $info = Get-RoleInfo $rid
                if ($removedKeys.ContainsKey("$($info.RootId)|$($Privilege.Id)")) { continue }
                $depth = $DepthNames[[int]$row.privilegedepthmask]
                if (-not $byRoot.ContainsKey($info.RootId)) { $byRoot[$info.RootId] = [pscustomobject]@{ RootId = $info.RootId; Name = $info.Name; Class = (Get-RoleClass $info.Name); Managed = $info.Managed; Depth = $depth; Copies = 0 } }
                $byRoot[$info.RootId].Copies++
            }
            @($byRoot.Values | Sort-Object Class, Name)
        }
        # A holder whose members are only application users: no human user (enabled or disabled), no human through a team, no
        # Entra group team (its membership cannot be fully listed) and no unreadable team membership.
        function Test-AppOnly([object]$Holder) {
            $m = $Holder.Members
            $m.HumanUsers.Count -eq 0 -and $m.DisabledHumans -eq 0 -and $m.HumansViaTeams -eq 0 -and $m.GroupTeams.Count -eq 0 -and $m.TeamReadFailures.Count -eq 0
        }

        $badHolders = New-Object System.Collections.Generic.List[string]
        $teamFailHolders = New-Object System.Collections.Generic.List[string]
        $targetHolders = New-Object System.Collections.Generic.List[string]
        foreach ($privName in $UnionPrivileges) {
            # sprk_processingjob is user-owned, so the metadata defines all seven: a name it does not define throws, and the run fails
            # (an unknown name is never skipped as "no holders").
            $pr = Get-PrivilegeByName $privName
            $holders = Get-Holders $pr
            foreach ($h in $holders) { $h | Add-Member -NotePropertyName Members -NotePropertyValue (Get-RoleMembers $h.RootId) }
            $union[$privName] = $holders
            Out-Line ''
            Out-Line "  $($privName): $($holders.Count) role(s)"
            foreach ($h in $holders) {
                $m = $h.Members
                $who = "humans=$($m.HumanUsers.Count) disabled=$($m.DisabledHumans) apps=$($m.AppUsers) teams=$($m.Teams.Count) (non-app members via teams: $($m.HumansViaTeams); group teams: $($m.GroupTeams.Count))"
                # Only admin roles and $AllowedHolders pass by name. A platform role passes like any other: only with no human member,
                # directly or through a team (same condition as the reference script's A1).
                $allowed = ($h.Class -eq 'admin') -or $AllowedHolders.ContainsKey($h.Name) -or (Test-AppOnly $h)
                Out-Line ("    {0,-34} {1,-9} {2,-7} {3} {4}" -f $h.Name, $h.Class, $h.Depth, $who, $(if ($allowed) { 'OK' } else { 'FAIL' })) $(if ($allowed) { 'Gray' } else { 'Red' })
                # systemuserid and teamid only: no names or UPNs in the console or the evidence file.
                foreach ($u in $m.HumanUsers) { Out-Line "        human systemuserid: $u" }
                if ($m.Teams.Count -gt 0) { Out-Line ("        teams: " + ($m.Teams -join '; ')) }
                if ($h.Class -ne 'admin') { foreach ($g in $m.GroupTeams) { Out-Line "        $g" 'Red' } }
                if ($h.Class -ne 'admin' -and $m.AppUsers -eq 0 -and $m.HumanUsers.Count -eq 0 -and $m.DisabledHumans -eq 0 -and $m.Teams.Count -eq 0) { Out-Line '        note: no members' 'Gray' }
                foreach ($f in $m.TeamReadFailures) { Out-Line "        TEAM MEMBERSHIP READ FAILED: $f" 'Red' }
                if (-not $allowed) { $badHolders.Add("$($h.Name) holds $privName ($($h.Depth)); $who") }
                if ($m.TeamReadFailures.Count -gt 0) { $teamFailHolders.Add("$($h.Name) ($privName)") }
                if ($targetRoles -contains $h.Name) { $targetHolders.Add("$($h.Name) holds $privName ($($h.Depth))") }
            }
        }

        # Assertions
        Out-Line ''
        Out-Line 'ASSERTIONS'
        function Test-Assert([string]$Id, [string]$Text, [bool]$Pass, [string]$Detail = '') {
            Out-Line ("  {0} {1,-4} {2}{3}" -f $(if ($Pass) { 'PASS' } else { 'FAIL' }), $Id, $Text, $(if (-not $Pass -and $Detail) { " -> $Detail" } else { '' })) $(if ($Pass) { 'Green' } else { 'Red' })
            if (-not $Pass) { $failures.Add("ASSERT $Id : $Text -> $Detail") }
        }
        Test-Assert 'U1' 'Every holder of a non-Read privilege on sprk_processingjob is an admin role, an allowed holder, or a role whose members are only application users' ($badHolders.Count -eq 0) ("other holders: [" + ($badHolders -join ' | ') + "]")
        Test-Assert 'U2' 'Every team membership of every holder was read' ($teamFailHolders.Count -eq 0) ("roles with an unreadable team membership: [" + ($teamFailHolders -join ', ') + "]")
        Test-Assert 'U3' 'Spaarke Office Add In User holds no non-Read privilege on sprk_processingjob' ($targetHolders.Count -eq 0) ("[" + ($targetHolders -join ' | ') + "]")
        if ($Mode -eq 'apply' -and $failures.Count -gt 0) { Out-Line ''; Out-Line 'The after-diff, a divergent copy or an assertion failed: STOP, report, and decide whether to restore.' 'Red' }

    }
    Out-Line ''
    $verdict = if ($failures.Count -eq 0) { "RESULT: PASS ($Mode)" } else { "RESULT: FAIL ($Mode): $($failures.Count) problem(s)" }
    Out-Line $verdict $(if ($failures.Count -eq 0) { 'Green' } else { 'Red' })
    if ($projection) { Out-Line 'Nothing was changed in Dataverse. The assertions above are PROJECTED; re-run with -Apply, then -Verify, for the live result.' }
    if ($Mode -eq 'restore-dryrun') { Out-Line 'Nothing was changed in Dataverse. Re-run with -Restore -Apply to put the privileges back.' }
}
catch {
    $applyError = $_
    $msg = "RUN ERROR after $($removedCalls.Count) $(if ($Restore) { 'restore' } else { 'removal' })(s): $($_.Exception.Message)"
    Out-Line ''
    Out-Line $msg 'Red'
    $failures.Add($msg)
    Out-Line ("{0} made before the failure: {1}" -f $(if ($Restore) { 'Restores' } else { 'Removals' }), $(if ($removedCalls.Count) { (($removedCalls | ForEach-Object { "$($_.Role)/$($_.Privilege)" }) -join '; ') } else { 'none' })) 'Yellow'
    Out-Line "RESULT: FAIL ($Mode): $($failures.Count) problem(s). Run -Verify to read the live state." 'Red'
}
finally {
    # Always: the transcript and whatever was read so far, including the removals made before any failure.
    Write-RunEvidence
}
if ($applyError -or $failures.Count -gt 0) { exit 1 }
exit 0
