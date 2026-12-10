#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Gives the ontology writer role ('Spaarke Ontology Service') the IP close grant at Global depth, so a non-routine IP close can be
    written with its Decision Record in one transaction (spaarke-ip-module-r1 task 023 criterion 4, uac-r2 option 1, 2026-12-09).
    Dry run by default. Adds only. -Apply records what it added; -Rollback takes off only what was recorded (uac-r2 review item 4, 2026-12-10,
    and round 3 K2, 2026-12-10).

.DESCRIPTION
    The BFF's PATCH /api/ip/rights/{id}/stage writes a non-routine close (abandoned, withdrawn, surrendered, stop prosecution) as the writer
    identity, after checking the caller's own rights as the caller. The writer's transaction updates the right (two lookups: stage and closed
    reason) and creates a Decision Record filed under the right and stamped with its family. Dataverse needs, on the writer's role:

        prvWritesprk_ipright                 the right's update
        prvAppendsprk_ipright                the update sets lookups on the right
        prvAppendTosprk_ipstage_ref          target of the stage lookup
        prvAppendTosprk_ipclosedreason_ref   target of the closed-reason lookup
        prvAppendTosprk_ipright              target of the Decision Record's sprk_regardingipright
        prvAppendTosprk_ipfamily             target of the Decision Record's family stamp

    prvAppendsprk_DecisionRecord (the record's own lookups) is already held and is not touched here. No Create, Delete, Assign, Share or Read
    on any IP table, and nothing on any other table. The source of truth is the role XML in
    src/dataverse/solutions/SpaarkeMaster/Roles/Spaarke Ontology Service.xml; tests/Spaarke.ArchTests/IpCloseWriterRoleGuardTests.cs pins
    the same six names (and checks this script lists them).

    MODES
      (default)  Dry run. Prints present, missing, wrong-depth, and any other IP table privilege the role holds. Zero writes.
      -Apply     Adds each missing privilege at Global (AddPrivilegesRole), then reads the role back and confirms each one, then
                 saves the GRANT RECORD (below). Removes NOTHING and changes no existing depth. A privilege the role already held is
                 not added and not recorded. Run only through uac-r2's gate with the owner's OK.
      -Verify    Read-only. Exit 0 when the role holds all six at Global AND no other IP table privilege; exit 1 otherwise.
      -Rollback  Dry run of the rollback: prints which privileges the record says -Apply added (and the role still holds), and which
                 held ones it did not add (kept). Zero writes.
      -Rollback -Apply
                 Removes only what the record says -Apply added and the role still holds at Global (RemovePrivilegeRole, one call
                 each), then reads the role back and confirms each is gone and nothing else changed. Privileges the role held before
                 -Apply are never touched. A grant privilege held at another depth stops the run before any write (it was not
                 granted by this script). Run only through uac-r2's gate with the owner's OK.
      -Rollback -IncludePreExisting
                 The explicit override: removes every one of the six held at Global, recorded or not. Needed when there is NO record
                 (the grant pre-dates this script's record, as the DEV grant of 2026-12-10 does). Without it, a rollback with no record
                 names the six as pre-existing or unrecorded and REFUSES (exit 1), dry run or not. Use it only when uac-r2 and the
                 owner agree the six were granted for this feature and nothing else depends on them.

    THE GRANT RECORD
      A small JSON file (not in the role, which has no description column to hold one, and not in the repo): by default
      <LocalApplicationData>/Spaarke/grant-records/ontology-writer-ip-close-grant.<org>.json, or -RecordPath. It names the environment,
      the role id and each privilege THIS script added (name, id, UTC time). -Apply writes it after the read-back and prints its
      path; -Rollback reads it, refuses one that names another environment or role, and drops the entries it removed. It is local to
      the machine that applied: a rollback from another machine has no record and so refuses without -IncludePreExisting (fail closed).

    WHAT IT CHECKS BEFORE WRITING
      - The environment is the one named (the org name is printed first).
      - Exactly one role named 'Spaarke Ontology Service' lives in the root business unit.
      - Each privilege is taken from entity METADATA and its name must equal the expected name. A mismatch stops the run.

.PARAMETER EnvironmentUrl
    Dataverse environment URL, e.g. https://spaarkedev1.crm.dynamics.com

.PARAMETER Apply
    Write mode. Without it the script never writes.

.PARAMETER WhatIf
    Forces a dry run even when -Apply is passed.

.PARAMETER Verify
    Read-only check with a pass/fail exit code. Cannot be combined with -Apply or -Rollback.

.PARAMETER Rollback
    Removes the grant privileges the record says -Apply added (dry run unless -Apply is also given). Same environment, role, metadata and
    depth checks as -Apply. With no record it refuses unless -IncludePreExisting is given.

.PARAMETER IncludePreExisting
    With -Rollback only: also removes the grant privileges -Apply did not add (held before it, or no record at all).

.PARAMETER RecordPath
    Where the grant record is read and written. Default: <LocalApplicationData>/Spaarke/grant-records/ontology-writer-ip-close-grant.<org>.json

.EXAMPLE
    .\Set-OntologyWriterIpCloseGrant.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com
    Dry run.

.EXAMPLE
    .\Set-OntologyWriterIpCloseGrant.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -Verify
    Exit 0 = the grant is exactly in place; exit 1 = a gap or an extra IP privilege (each is named).
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$EnvironmentUrl,

    [switch]$Apply,

    [switch]$WhatIf,

    [switch]$Verify,

    [switch]$Rollback,

    [switch]$IncludePreExisting,

    [string]$RecordPath
)

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
if ($Apply -and $Verify) { throw '-Apply and -Verify are separate modes; run -Apply first, then -Verify.' }
if ($Rollback -and $Verify) { throw '-Rollback and -Verify are separate modes; run -Rollback -Apply first, then -Verify (which then reports the six as missing).' }
if ($IncludePreExisting -and -not $Rollback) { throw '-IncludePreExisting applies to -Rollback only.' }
$IsDryRun = (-not $Apply.IsPresent) -or $WhatIf.IsPresent
$Api = "$EnvironmentUrl/api/data/v9.2"
$RoleName = 'Spaarke Ontology Service'
$Depth = 'Global'

# ── The grant (keep in step with IpCloseWriterRoleGuardTests.IpCloseGrant) ──────────────────────────────────────
$Grant = @(
    [pscustomobject]@{ Table = 'sprk_ipright';            Type = 'Write';    Name = 'prvWritesprk_ipright' }
    [pscustomobject]@{ Table = 'sprk_ipright';            Type = 'Append';   Name = 'prvAppendsprk_ipright' }
    [pscustomobject]@{ Table = 'sprk_ipright';            Type = 'AppendTo'; Name = 'prvAppendTosprk_ipright' }
    [pscustomobject]@{ Table = 'sprk_ipfamily';           Type = 'AppendTo'; Name = 'prvAppendTosprk_ipfamily' }
    [pscustomobject]@{ Table = 'sprk_ipstage_ref';        Type = 'AppendTo'; Name = 'prvAppendTosprk_ipstage_ref' }
    [pscustomobject]@{ Table = 'sprk_ipclosedreason_ref'; Type = 'AppendTo'; Name = 'prvAppendTosprk_ipclosedreason_ref' }
)

# ── Auth: the operator's own az CLI identity. No secrets in this script or the repo. ────────────────────────────
$token = az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv 2>$null
if (-not $token) { throw "No Dataverse token for $EnvironmentUrl. Run 'az login' and retry." }
$headers = @{
    Authorization      = "Bearer $token"
    Accept             = 'application/json'
    'OData-MaxVersion' = '4.0'
    'OData-Version'    = '4.0'
    'Content-Type'     = 'application/json; charset=utf-8'
    # Strong consistency: a read straight after a write must see it.
    'Consistency'      = 'Strong'
}
function Invoke-DvGet([string]$RelativePath) { Invoke-RestMethod -Uri "$Api/$RelativePath" -Headers $headers -Method Get }

$orgName = (Invoke-DvGet 'organizations?$select=name').value[0].name
Write-Host "Environment : $EnvironmentUrl (org '$orgName')"
Write-Host ("Mode        : {0}" -f $(if ($Verify) { 'VERIFY (read-only)' } elseif ($Rollback -and $IsDryRun) { 'ROLLBACK DRY RUN (no writes)' } elseif ($Rollback -and $IncludePreExisting) { 'ROLLBACK APPLY (removes the six held, recorded or not)' } elseif ($Rollback) { 'ROLLBACK APPLY (removes only what -Apply recorded)' } elseif ($IsDryRun) { 'DRY RUN (no writes)' } else { 'APPLY (adds only)' }))

# ── The root business unit and the role in it, each resolved to exactly one ──────────────────────────────────────
$roots = @((Invoke-DvGet 'businessunits?$select=businessunitid,name&$filter=_parentbusinessunitid_value eq null').value)
if ($roots.Count -ne 1) { throw "Expected exactly one root business unit; found $($roots.Count)." }
$buId = $roots[0].businessunitid
$roles = @((Invoke-DvGet "roles?`$select=roleid,name&`$filter=name eq '$RoleName' and _businessunitid_value eq $buId").value)
if ($roles.Count -ne 1) { throw "Expected exactly one role named '$RoleName' in the root business unit '$($roots[0].name)'; found $($roles.Count)." }
$roleId = $roles[0].roleid
Write-Host "Role        : $RoleName ($roleId) in root BU $($roots[0].name) ($buId)"

# ── The grant record: what -Apply added, so -Rollback removes only that ─────────────────────────────────────────
if (-not $RecordPath) {
    $safeOrg = $orgName -replace '[^A-Za-z0-9_.-]', '_'
    $RecordPath = Join-Path (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Spaarke/grant-records') "ontology-writer-ip-close-grant.$safeOrg.json"
}
function Read-GrantRecord {
    if (-not (Test-Path -LiteralPath $RecordPath)) { return $null }
    $r = Get-Content -LiteralPath $RecordPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($r.environmentUrl -ne $EnvironmentUrl -or $r.roleId -ne $roleId) {
        throw "The grant record at $RecordPath names environment $($r.environmentUrl) and role $($r.roleId), not $EnvironmentUrl and $roleId. It is not used; move it or pass -RecordPath."
    }
    $r
}
function Write-GrantRecord([object[]]$Added) {
    $json = [ordered]@{
        version = 1; environmentUrl = $EnvironmentUrl; orgName = $orgName; roleName = $RoleName; roleId = $roleId; depth = $Depth
        updatedUtc = [DateTime]::UtcNow.ToString('o'); added = @($Added)
    } | ConvertTo-Json -Depth 5
    try {
        $dir = Split-Path -Parent $RecordPath
        if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
        Set-Content -LiteralPath $RecordPath -Value $json -Encoding UTF8
    }
    catch {
        Write-Host "The record could NOT be saved to $RecordPath ($($_.Exception.Message)). Save this JSON there yourself, or the next -Rollback will refuse:" -ForegroundColor Red
        Write-Host $json
        throw
    }
}

# ── Each privilege from METADATA ─────────────────────────────────────────────────────────────────────────────────
$metadataCache = @{}
$wanted = foreach ($g in $Grant) {
    if (-not $metadataCache.ContainsKey($g.Table)) {
        $metadataCache[$g.Table] = @((Invoke-DvGet "EntityDefinitions(LogicalName='$($g.Table)')/Privileges").value)
    }
    $privs = @($metadataCache[$g.Table] | Where-Object { $_.PrivilegeType -eq $g.Type })
    if ($privs.Count -ne 1) { throw "Table '$($g.Table)': expected one $($g.Type) privilege in metadata, found $($privs.Count)." }
    if ($privs[0].Name -ne $g.Name) {
        throw "Table '$($g.Table)': metadata names its $($g.Type) privilege '$($privs[0].Name)', this script says '$($g.Name)'. Fix the script and the guard."
    }
    [pscustomobject]@{ Table = $g.Table; Name = $privs[0].Name; Id = $privs[0].PrivilegeId.ToString().ToLowerInvariant() }
}

# ── What the role holds now ──────────────────────────────────────────────────────────────────────────────────────
function Get-RolePrivileges { @((Invoke-DvGet "RetrieveRolePrivilegesRole(RoleId=@p)?@p=$roleId").RolePrivileges) }
$held = Get-RolePrivileges
$heldById = @{}
foreach ($h in $held) { $heldById[$h.PrivilegeId.ToString().ToLowerInvariant()] = $h }

$present = @(); $missing = @(); $wrongDepth = @()
foreach ($w in $wanted) {
    $h = $heldById[$w.Id]
    if ($null -eq $h) { $missing += $w }
    elseif ($h.Depth -ne $Depth) { $wrongDepth += [pscustomobject]@{ Name = $w.Name; Depth = $h.Depth } }
    else { $present += $w }
}
$wantedIds = @($wanted | ForEach-Object Id)
# Any other privilege on an IP table (sprk_ip*) is outside the grant uac-r2 accepted.
$otherIp = @($held | Where-Object {
        ($wantedIds -notcontains $_.PrivilegeId.ToString().ToLowerInvariant()) -and ($_.PrivilegeName -match '^prv(Create|Read|Write|Delete|Append|AppendTo|Assign|Share)sprk_ip')
    } | Sort-Object PrivilegeName)

Write-Host ''
Write-Host "Held now    : $($held.Count) privileges"
Write-Host "Present     : $($present.Count) of $($wanted.Count)  $(($present | ForEach-Object Name) -join ', ')"
foreach ($m in $missing) { Write-Host "MISSING     : $($m.Name)" -ForegroundColor Yellow }
foreach ($d in $wrongDepth) { Write-Host "WRONG DEPTH : $($d.Name) at $($d.Depth), expected $Depth" -ForegroundColor Red }
foreach ($o in $otherIp) { Write-Host "OUTSIDE     : $($o.PrivilegeName) ($($o.Depth)) - an IP privilege outside the grant; never removed here" -ForegroundColor Red }

# ── Verify ───────────────────────────────────────────────────────────────────────────────────────────────────────
if ($Verify) {
    if ($missing.Count -eq 0 -and $wrongDepth.Count -eq 0 -and $otherIp.Count -eq 0) {
        Write-Host "`nVERIFY PASS: the role holds exactly the IP close grant ($($wanted.Count) privileges at $Depth)." -ForegroundColor Green
        exit 0
    }
    Write-Host "`nVERIFY FAIL: missing $($missing.Count), wrong depth $($wrongDepth.Count), outside the grant $($otherIp.Count)." -ForegroundColor Red
    exit 1
}

if ($wrongDepth.Count -gt 0) { throw 'A grant privilege is held at another depth. This script does not change existing grants; that is an owner and uac-r2 decision.' }

# ── Rollback: remove only what -Apply recorded (those still held at Global), then read back ─────────────────────
if ($Rollback) {
    if ($present.Count -eq 0) { Write-Host "`nNothing to remove: the role holds none of the six." -ForegroundColor Green; exit 0 }

    $record = Read-GrantRecord
    $recordedIds = @(@($record.added) | Where-Object { $_ } | ForEach-Object { $_.id.ToString().ToLowerInvariant() })
    $recorded = @($present | Where-Object { $recordedIds -contains $_.Id })
    $unrecorded = @($present | Where-Object { $recordedIds -notcontains $_.Id })
    if ($record) { Write-Host "Record      : $RecordPath (updated $($record.updatedUtc); -Apply added $(@($record.added).Count))" }
    else { Write-Host "Record      : NONE at $RecordPath" -ForegroundColor Yellow }
    foreach ($u in $unrecorded) { Write-Host "UNRECORDED  : $($u.Name) at $Depth - pre-existing, or granted outside this script; -Apply did not add it" -ForegroundColor Yellow }

    if ($null -eq $record -and -not $IncludePreExisting) {
        Write-Host "`nROLLBACK REFUSED: there is no record of what -Apply added, so the $($unrecorded.Count) privilege(s) above are pre-existing or unrecorded and nothing is removed. To remove them anyway, re-run with -Rollback -IncludePreExisting once uac-r2 and the owner agree." -ForegroundColor Red
        exit 1
    }

    $toRemove = @(if ($IncludePreExisting) { $present } else { $recorded })
    if ($toRemove.Count -eq 0) {
        Write-Host "`nNothing to remove: none of the recorded additions is still held. Kept (not added by -Apply): $(($unrecorded | ForEach-Object Name) -join ', ')." -ForegroundColor Green
        exit 0
    }
    if ($IsDryRun) {
        Write-Host "`nROLLBACK DRY RUN: would remove $($toRemove.Count) privilege(s): $(($toRemove | ForEach-Object Name) -join ', ')." -ForegroundColor Cyan
        if (-not $IncludePreExisting -and $unrecorded.Count -gt 0) { Write-Host "Would keep $($unrecorded.Count) not added by -Apply: $(($unrecorded | ForEach-Object Name) -join ', ')." -ForegroundColor Cyan }
        Write-Host 'Re-run with -Rollback -Apply (uac-r2 gate, owner OK).' -ForegroundColor Cyan
        exit 0
    }

    foreach ($p in $toRemove) {
        Invoke-RestMethod -Method Post -Uri "$Api/roles($roleId)/Microsoft.Dynamics.CRM.RemovePrivilegeRole" -Headers $headers `
            -Body ([Text.Encoding]::UTF8.GetBytes((@{ Privilege = @{ '@odata.type' = 'Microsoft.Dynamics.CRM.privilege'; privilegeid = $p.Id } } | ConvertTo-Json -Depth 5))) | Out-Null
    }

    $after = Get-RolePrivileges
    $afterIds = @($after | ForEach-Object { $_.PrivilegeId.ToString().ToLowerInvariant() })
    $stillHeld = @($toRemove | Where-Object { $afterIds -contains $_.Id })
    if ($stillHeld.Count -gt 0) { throw "Read-back still shows: $(($stillHeld | ForEach-Object Name) -join ', '). The rollback did not complete." }

    # Nothing but what was asked may have changed: every other privilege held before is still held, and nothing new appeared.
    $removedIds = @($toRemove | ForEach-Object Id)
    $beforeOther = @($held | Where-Object { $removedIds -notcontains $_.PrivilegeId.ToString().ToLowerInvariant() } | ForEach-Object { $_.PrivilegeId.ToString().ToLowerInvariant() })
    $lost = @($held | Where-Object { ($beforeOther -contains $_.PrivilegeId.ToString().ToLowerInvariant()) -and ($afterIds -notcontains $_.PrivilegeId.ToString().ToLowerInvariant()) })
    $appeared = @($after | Where-Object { @($held | ForEach-Object { $_.PrivilegeId.ToString().ToLowerInvariant() }) -notcontains $_.PrivilegeId.ToString().ToLowerInvariant() })
    Write-Host "`nREMOVED and read back: $(($toRemove | ForEach-Object Name) -join ', ')" -ForegroundColor Green
    if (-not $IncludePreExisting -and $unrecorded.Count -gt 0) { Write-Host "KEPT (not added by -Apply): $(($unrecorded | ForEach-Object Name) -join ', ')" }
    if ($record) {
        # The record keeps only what is still granted by this script: drop what was just removed.
        Write-GrantRecord -Added @(@($record.added) | Where-Object { $_ -and $removedIds -notcontains $_.id.ToString().ToLowerInvariant() })
    }
    if ($lost.Count -gt 0 -or $appeared.Count -gt 0) {
        Write-Host "WARNING: other privileges changed: lost $(($lost | ForEach-Object PrivilegeName) -join ', '); appeared $(($appeared | ForEach-Object PrivilegeName) -join ', '). Report to uac-r2." -ForegroundColor Yellow
        exit 1
    }
    Write-Host 'Dataverse caches principal privileges. Re-run -Verify (it now reports the removed ones as MISSING) until stable across 3 polls.'
    exit 0
}

if ($missing.Count -eq 0) { Write-Host "`nNothing to add." -ForegroundColor Green; exit 0 }
if ($IsDryRun) {
    Write-Host "`nDRY RUN: would add $($missing.Count) privilege(s) at ${Depth}: $(($missing | ForEach-Object Name) -join ', '). Re-run with -Apply (uac-r2 gate, owner OK)." -ForegroundColor Cyan
    exit 0
}

# ── Apply: add only, then read back, then record ─────────────────────────────────────────────────────────────────
$priorRecord = Read-GrantRecord   # a record for another role or environment stops the run here, before any write
$body = @{
    Privileges = @($missing | ForEach-Object {
            @{ '@odata.type' = 'Microsoft.Dynamics.CRM.RolePrivilege'; Depth = $Depth; PrivilegeId = $_.Id; PrivilegeName = $_.Name; BusinessUnitId = $buId }
        })
} | ConvertTo-Json -Depth 5
Invoke-RestMethod -Method Post -Uri "$Api/roles($roleId)/Microsoft.Dynamics.CRM.AddPrivilegesRole" -Headers $headers `
    -Body ([Text.Encoding]::UTF8.GetBytes($body)) | Out-Null

$after = Get-RolePrivileges
$afterById = @{}
foreach ($a in $after) { $afterById[$a.PrivilegeId.ToString().ToLowerInvariant()] = $a }
$failed = @($missing | Where-Object { $null -eq $afterById[$_.Id] -or $afterById[$_.Id].Depth -ne $Depth })
if ($failed.Count -gt 0) { throw "Read-back did not show: $(($failed | ForEach-Object Name) -join ', '). The role was not changed as expected." }

$beforeIds = @($held | ForEach-Object { $_.PrivilegeId.ToString().ToLowerInvariant() })
$unrequested = @($after | Where-Object {
        $id = $_.PrivilegeId.ToString().ToLowerInvariant()
        ($beforeIds -notcontains $id) -and ($wantedIds -notcontains $id)
    })
Write-Host "`nADDED at $Depth and read back: $(($missing | ForEach-Object Name) -join ', ')" -ForegroundColor Green
$stamp = [DateTime]::UtcNow.ToString('o')
$addedNow = @($missing | ForEach-Object { [ordered]@{ name = $_.Name; id = $_.Id; addedUtc = $stamp } })
$addedBefore = @(@($priorRecord.added) | Where-Object { $_ -and ($addedNow | ForEach-Object { $_.id }) -notcontains $_.id.ToString().ToLowerInvariant() })
Write-GrantRecord -Added @($addedBefore + $addedNow)
Write-Host "RECORDED in $RecordPath (-Rollback removes only what is recorded there)." -ForegroundColor Green
$heldBefore = @($present | Where-Object { @(@($priorRecord.added) | Where-Object { $_ } | ForEach-Object { $_.id.ToString().ToLowerInvariant() }) -notcontains $_.Id })
if ($heldBefore.Count -gt 0) { Write-Host "Held before this run and NOT recorded (a rollback keeps them): $(($heldBefore | ForEach-Object Name) -join ', ')" }
if ($unrequested.Count -gt 0) {
    Write-Host "WARNING: the platform also added $($unrequested.Count) privilege(s) that were not requested: $(($unrequested | ForEach-Object PrivilegeName) -join ', '). Not removed here." -ForegroundColor Yellow
}
Write-Host 'Dataverse caches principal privileges. Re-run -Verify, and re-probe the close until it is stable across 3 polls.'
exit 0
