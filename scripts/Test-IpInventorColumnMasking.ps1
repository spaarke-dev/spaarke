<#
.SYNOPSIS
    spaarke-ip-module-r1 task 026 (NFR-04, task 014 notes 2026-12-08): proves the inventor column security with a NON-ADMIN test user, in dev.
.DESCRIPTION
    Shows both sides on one test inventor and one test inventor link (the six secured columns: four on the inventor, two on the link):
      1. the user holds the 'Spaarke IP User' role DIRECTLY and is not in the profile path: the six secured columns
         read EMPTY (the rows themselves are readable);
      2. the user joins the team 'Spaarke IP Users' (which is a member of the profile 'Spaarke IP Inventor Personal Data'):
         the same columns read their values.
    Then it undoes everything it did: the user leaves the team, loses the direct role, and the test row is deleted.

    DRY RUN BY DEFAULT: reads only, checks the preconditions and prints the plan. -Apply makes the dev writes (a role
    assignment, a team membership, one test inventor row). THE OWNER MUST APPROVE -Apply IN CHAT FIRST (task 026: adding a user
    to a team or a role is a dev write; it was NOT approved when this script was written). The user is the only identity
    changed; the two test rows are owned by that user (so a business-unit-scoped read is not what hides them) and are deleted again, and the script refuses a System Administrator (who reads every column).
.EXAMPLE
    pwsh scripts/Test-IpInventorColumnMasking.ps1                 # dry run: preconditions + plan
    pwsh scripts/Test-IpInventorColumnMasking.ps1 -Apply          # after the owner's OK: the proof, then the cleanup
#>
[CmdletBinding()]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string]$TestUserEmail = 'testuser1@spaarke.com',
    [string]$IpUserRoleName = 'Spaarke IP User',
    [string]$IpTeamName = 'Spaarke IP Users',
    [switch]$Apply
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$base = "$($EnvironmentUrl.TrimEnd('/'))/api/data/v9.2/"
$secured = 'sprk_nationality', 'sprk_residence', 'sprk_mailingaddress', 'sprk_employeeid', 'sprk_asfiledaddress', 'sprk_asfilednationality'

function Get-Headers { $t = az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv; if (-not $t) { throw 'az login first.' }; @{ Authorization = "Bearer $t"; Accept = 'application/json'; 'Content-Type' = 'application/json' } }
function Invoke-Dv([string]$Path, [string]$Method = 'GET', $Body = $null, [hashtable]$Extra = @{}) {
    $h = Get-Headers; foreach ($k in $Extra.Keys) { $h[$k] = $Extra[$k] }
    $p = @{ Uri = "$base$Path"; Method = $Method; Headers = $h }
    if ($null -ne $Body) { $p.Body = ($Body | ConvertTo-Json -Depth 5) }
    Invoke-RestMethod @p
}

# ── Preconditions (read only) ────────────────────────────────────────────────────────────────────────────────────
$user = @((Invoke-Dv "systemusers?`$select=systemuserid,fullname,isdisabled&`$filter=internalemailaddress eq '$TestUserEmail' and isdisabled eq false").value) | Select-Object -First 1
if (-not $user) { throw "No enabled user $TestUserEmail." }
$uid = ([string]$user.systemuserid).ToLower()
$roles = @((Invoke-Dv "systemusers($uid)/systemuserroles_association?`$select=name").value | ForEach-Object { $_.name })
if ($roles -contains 'System Administrator') { throw "$TestUserEmail is a System Administrator, who reads every column; pick a non-admin." }
if ($roles | Where-Object { $_ -like 'Spaarke IP*' }) { throw "$TestUserEmail already holds an IP role ($($roles -join ', ')); the proof needs a user who holds none." }
$team = @((Invoke-Dv "teams?`$select=teamid,name&`$filter=name eq '$IpTeamName'").value)
if ($team.Count -ne 1) { throw "Team '$IpTeamName' not found (or ambiguous)." }
$teamId = ([string]$team[0].teamid).ToLower()
if (@((Invoke-Dv "teams($teamId)/teammembership_association?`$select=systemuserid").value | Where-Object { ([string]$_.systemuserid).ToLower() -eq $uid }).Count -gt 0) { throw "$TestUserEmail is already in team '$IpTeamName'." }
$role = @((Invoke-Dv "roles?`$select=roleid,name,_parentrootroleid_value&`$filter=name eq '$IpUserRoleName'").value | Where-Object { -not $_._parentrootroleid_value -or $_._parentrootroleid_value -eq $_.roleid })
if ($role.Count -ne 1) { throw "Role '$IpUserRoleName' (root business unit) not found, or ambiguous." }
$roleId = ([string]$role[0].roleid).ToLower()
$set = (Invoke-Dv "EntityDefinitions(LogicalName='sprk_ipinventor')?`$select=EntitySetName").EntitySetName
$linkSet = (Invoke-Dv "EntityDefinitions(LogicalName='sprk_ipinventorlink')?`$select=EntitySetName").EntitySetName
foreach ($s in $set, $linkSet) { if ((Invoke-Dv "${s}?`$select=createdon&`$top=1&`$count=true").'@odata.count' -gt 0) { throw "$s already holds rows; the proof only runs on an empty table so it can delete what it wrote." } }

Write-Host "Preconditions OK: $($user.fullname) ($uid) is enabled, not an administrator, holds [$($roles -join ', ')] and no IP role, and is not in '$IpTeamName'." -ForegroundColor Green
Write-Host 'Plan (writes only with -Apply, after the owner approves it in chat):' -ForegroundColor Cyan
@(
    "1. assign role '$IpUserRoleName' ($roleId) DIRECTLY to the user  -> read the row as the user: all six secured columns EMPTY, names present",
    "2. create ONE test inventor and ONE test inventor link (no right or family), both OWNED BY the test user so a business-unit-scoped read is not what hides them with values in the six secured columns",
    "3. add the user to team '$IpTeamName' ($teamId)                    -> read again: all six carry their values",
    "4. undo: remove the user from the team, remove the direct role, delete both rows, confirm both tables are empty again"
) | ForEach-Object { Write-Host "  $_" }
if (-not $Apply) { Write-Host 'DRY RUN: nothing was written.' -ForegroundColor Yellow; exit 0 }

# ── The proof ────────────────────────────────────────────────────────────────────────────────────────────────────
$results = [System.Collections.Generic.List[string]]::new(); $failed = $false; $step = 'start'; $id = $null; $linkId = $null; $roleAssigned = $false; $inTeam = $false
function Read-AsUser([string]$RowId, [string]$LinkRowId) {
    $inv = Invoke-Dv "$set($RowId)?`$select=sprk_name,$($secured[0..3] -join ',')" -Extra @{ MSCRMCallerID = $uid }
    $lnk = Invoke-Dv "$linkSet($LinkRowId)?`$select=sprk_name,$($secured[4..5] -join ',')" -Extra @{ MSCRMCallerID = $uid }
    [pscustomobject]@{
        Named  = [bool]($inv.PSObject.Properties['sprk_name'] -and $inv.sprk_name -and $lnk.PSObject.Properties['sprk_name'] -and $lnk.sprk_name)
        Filled = @($secured[0..3] | Where-Object { $inv.PSObject.Properties[$_] -and $inv.PSObject.Properties[$_].Value }).Count + @($secured[4..5] | Where-Object { $lnk.PSObject.Properties[$_] -and $lnk.PSObject.Properties[$_].Value }).Count
    }
}
try {
    $step = 'assign the role'
    Invoke-Dv "systemusers($uid)/systemuserroles_association/`$ref" 'POST' @{ '@odata.id' = "${base}roles($roleId)" } | Out-Null; $roleAssigned = $true
    Start-Sleep -Seconds 20   # the new owner must hold a read privilege on the table before a row can be assigned to them
    $step = 'create the test inventor'
    $r = Invoke-Dv $set 'POST' @{ sprk_name = 'IP026 MASK PROOF'; 'ownerid@odata.bind' = "/systemusers($uid)"; sprk_nationality = 'ZZ'; sprk_residence = 'ZZ'; sprk_mailingaddress = 'mask proof'; sprk_employeeid = 'MASK-026' } @{ Prefer = 'return=representation' }
    $id = $r.sprk_ipinventorid
    $step = 'create the test inventor link'
    $l = Invoke-Dv $linkSet 'POST' @{ sprk_name = 'IP026 MASK PROOF link'; 'ownerid@odata.bind' = "/systemusers($uid)"; 'sprk_InventorId@odata.bind' = "/$set($id)"; sprk_asfiledaddress = 'mask proof'; sprk_asfilednationality = 'ZZ' } @{ Prefer = 'return=representation' }
    $linkId = $l.sprk_ipinventorlinkid

    Start-Sleep -Seconds 20   # role and profile caches
    $step = 'read as the role holder'
    $a = Read-AsUser $id $linkId
    if ($a.Named -and $a.Filled -eq 0) { $results.Add('PASS  role holder outside the profile reads the row, with the secured columns empty') } else { $failed = $true; $results.Add("FAIL  role holder outside the profile: names present: $($a.Named), secured columns filled: $($a.Filled)") }

    $step = 'add to the team'
    Invoke-Dv "teams($teamId)/teammembership_association/`$ref" 'POST' @{ '@odata.id' = "${base}systemusers($uid)" } | Out-Null; $inTeam = $true
    Start-Sleep -Seconds 20
    $step = 'read as the team member'
    $b = Read-AsUser $id $linkId
    if ($b.Filled -eq 6) { $results.Add("PASS  member of '$IpTeamName' reads all six secured values") } else { $failed = $true; $results.Add("FAIL  team member reads $($b.Filled) of 6 secured values") }
}
catch { $failed = $true; $detail = if ($_.ErrorDetails -and $_.ErrorDetails.Message) { $_.ErrorDetails.Message.Substring(0, [Math]::Min(400, $_.ErrorDetails.Message.Length)) } else { $_.Exception.Message }; $results.Add("FAIL  stopped at step '$step': $detail") }
finally {
    if ($inTeam) { try { Invoke-Dv "teams($teamId)/teammembership_association($uid)/`$ref" 'DELETE' | Out-Null } catch { try { Invoke-Dv "teams($teamId)/teammembership_association/`$ref?`$id=${base}systemusers($uid)" 'DELETE' | Out-Null } catch { $failed = $true; $results.Add("FAIL  could not remove the user from the team: $($_.Exception.Message)") } } }
    if ($roleAssigned) { try { Invoke-Dv "systemusers($uid)/systemuserroles_association/`$ref?`$id=${base}roles($roleId)" 'DELETE' | Out-Null } catch { $failed = $true; $results.Add("FAIL  could not remove the role: $($_.Exception.Message)") } }
    if ($linkId) { try { Invoke-Dv "$linkSet($linkId)" 'DELETE' | Out-Null } catch { $failed = $true; $results.Add("FAIL  could not delete the test link: $($_.Exception.Message)") } }
    if ($id) { try { Invoke-Dv "$set($id)" 'DELETE' | Out-Null } catch { $failed = $true; $results.Add("FAIL  could not delete the test row: $($_.Exception.Message)") } }
    $left = ($set, $linkSet | ForEach-Object { (Invoke-Dv "${_}?`$select=createdon&`$top=1&`$count=true").'@odata.count' } | Measure-Object -Sum).Sum
    $rolesAfter = @((Invoke-Dv "systemusers($uid)/systemuserroles_association?`$select=name").value | ForEach-Object { $_.name })
    $teamAfter = @((Invoke-Dv "teams($teamId)/teammembership_association?`$select=systemuserid").value | Where-Object { ([string]$_.systemuserid).ToLower() -eq $uid }).Count
    if ($left -eq 0 -and $teamAfter -eq 0 -and -not ($rolesAfter | Where-Object { $_ -like 'Spaarke IP*' })) { $results.Add('PASS  undone: table empty, user out of the team, no IP role') } else { $failed = $true; $results.Add("FAIL  NOT FULLY UNDONE: rows=$left, in team=$teamAfter, roles=[$($rolesAfter -join ', ')]: undo by hand") }
}
$results | ForEach-Object { Write-Host "  $_" -ForegroundColor $(if ($_ -like 'FAIL*') { 'Red' } else { 'Green' }) }
if ($failed) { Write-Host 'MASKING PROOF FAIL' -ForegroundColor Red; exit 1 }
Write-Host 'MASKING PROOF PASS' -ForegroundColor Green
